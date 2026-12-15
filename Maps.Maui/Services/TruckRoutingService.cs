using System.Net.Http.Json;
using System.Text.Json;
using Maps.Maui.Models;
using Microsoft.Maui.Devices.Sensors;

namespace Maps.Maui.Services;

public sealed record RouteGuidanceStep(
    string Instruction, double Latitude, double Longitude, double DistanceFromStartMeters,
    string? RoadName = null, string? Lanes = null, string? Destination = null, int? RoundaboutExit = null);

public sealed record RouteSpeedLimit(double FromMeters, int Kmh);

public sealed record TruckRouteResult(
    IReadOnlyList<Location> Points, double DistanceMeters, double DurationSeconds, string Engine,
    string? Warning, IReadOnlyList<RouteGuidanceStep> Maneuvers, IReadOnlyList<RouteSpeedLimit> SpeedLimits);

/// <summary>Online truck-aware API first; installed PMGB package is the offline fallback.</summary>
public sealed class TruckRoutingService(
    MobileServerEndpointService endpoints,
    OfflineRoutingService offline,
    MobileApiClient api)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly TruckDimensionsRequest DefaultTruck = new(40, 4.0, 2.55, 16.5, 10, 5);

    public async Task<IReadOnlyList<GeocodeResult>> SearchAsync(string query, Location? near = null, CancellationToken token = default)
    {
        var suffix = near is null ? "" :
            $"&lat={near.Latitude.ToString(System.Globalization.CultureInfo.InvariantCulture)}&lon={near.Longitude.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            var url = endpoints.CreateUri($"api/geocode?q={Uri.EscapeDataString(query)}&limit=8{suffix}");
            var online = await http.GetFromJsonAsync<List<GeocodeResult>>(url, JsonOptions, token) ?? [];
            if (online.Count > 0) return online;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { }

        return await offline.SearchPlacesAsync(query,
            near is null ? null : new GeoCoordinate(near.Latitude, near.Longitude), token);
    }

    public async Task<TruckRouteResult> CalculateAsync(Location start, Location destination,
        bool hazmat = false, string? adrClass = null, string? goods = null, CancellationToken token = default)
    {
        var truck = DefaultTruck;
        try
        {
            var portal = await api.GetDriverPortalAsync(token);
            if (portal?.Trip?.TruckProfile is { } profile)
            {
                truck = new TruckDimensionsRequest(
                    (double)profile.GrossWeightTons,
                    (double)profile.HeightMeters,
                    (double)profile.WidthMeters,
                    (double)profile.LengthMeters,
                    profile.AxleLoadTons is { } axle ? (double)axle : 10,
                    profile.Axles > 0 ? profile.Axles : 5,
                    profile.IsHgv, profile.Commercial, profile.Hazmat, profile.Goods,
                    profile.AdrClass, profile.VehicleClass,
                    profile.MaxSpeedKmh is { } maxSpeed ? (double)maxSpeed : 90);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            // The route endpoint is public; use the documented 40 t fallback when
            // driver portal data cannot be loaded.
        }

        truck = truck with { Hazmat = truck.Hazmat || hazmat, AdrClass = adrClass ?? truck.AdrClass, Goods = goods ?? truck.Goods };
        var request = new TruckRouteRequest(
            new GeoCoordinate(start.Latitude, start.Longitude),
            new GeoCoordinate(destination.Latitude, destination.Longitude),
            "truck", true, truck);

        try
        {
            // The server route endpoint is AllowAnonymous; route calculation must also work
            // before login and when the access token expires.
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(150) };
            using var response = await http.PostAsJsonAsync(endpoints.CreateUri("api/routing/route"), request, JsonOptions, token);
            var body = await response.Content.ReadAsStringAsync(token);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException(body, null, response.StatusCode);

            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            var code = root.TryGetProperty("code", out var codeValue) ? codeValue.GetString() : null;
            if (!string.Equals(code, "Ok", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(root.TryGetProperty("message", out var messageValue)
                    ? messageValue.GetString() ?? "Server nije izračunao rutu."
                    : "Server nije izračunao rutu.");

            var diagnostics = root.TryGetProperty("diagnostics", out var diagnosticValue)
                ? diagnosticValue : default;
            var engine = diagnostics.ValueKind == JsonValueKind.Object &&
                         diagnostics.TryGetProperty("engine", out var engineValue)
                ? engineValue.GetString() ?? "Server routing"
                : "Server routing";
            if (string.Equals(engine, "EmergencyFallback", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Server je vratio samo pravu liniju, ne kamionsku rutu. Pokušavam lokalni offline graf.");

            var routes = root.GetProperty("routes");
            if (routes.GetArrayLength() == 0) throw new InvalidOperationException("Server nije pronašao kamionsku rutu.");
            var selected = root.TryGetProperty("selectedRouteIndex", out var index) ? index.GetInt32() : 0;
            var route = routes[Math.Clamp(selected, 0, routes.GetArrayLength() - 1)];
            var geometry = route.GetProperty("geometry");
            var coords = geometry.GetProperty("coordinates");
            var points = new List<Location>();
            foreach (var point in coords.EnumerateArray())
            {
                if (point.GetArrayLength() >= 2)
                    points.Add(new Location(point[1].GetDouble(), point[0].GetDouble()));
            }
            if (points.Count < 2) throw new InvalidDataException("Server je vratio neispravnu geometriju rute.");
            var maneuvers = new List<RouteGuidanceStep>();
            if (root.TryGetProperty("maneuvers", out var steps) && steps.ValueKind == JsonValueKind.Array)
            {
                foreach (var step in steps.EnumerateArray())
                {
                    var instruction = step.TryGetProperty("instruction", out var text) ? text.GetString() : null;
                    if (string.IsNullOrWhiteSpace(instruction)) continue;
                    maneuvers.Add(new RouteGuidanceStep(instruction,
                        step.TryGetProperty("latitude", out var lat) ? lat.GetDouble() : 0,
                        step.TryGetProperty("longitude", out var lon) ? lon.GetDouble() : 0,
                        step.TryGetProperty("distanceFromRouteStartMeters", out var along) ? along.GetDouble() : 0,
                        step.TryGetProperty("roadName", out var road) ? road.GetString() : null,
                        step.TryGetProperty("lanes", out var lanes) ? lanes.GetString() : null,
                        step.TryGetProperty("destination", out var destinationName) ? destinationName.GetString() : null,
                        step.TryGetProperty("roundaboutExit", out var exit) && exit.ValueKind == JsonValueKind.Number ? exit.GetInt32() : null));
                }
            }
            var speedLimits = new List<RouteSpeedLimit>();
            if (root.TryGetProperty("speedLimits", out var speedLimitArray) && speedLimitArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var span in speedLimitArray.EnumerateArray())
                {
                    if (span.TryGetProperty("fromMeters", out var from) &&
                        span.TryGetProperty("kmh", out var kmh) && kmh.GetInt32() > 0)
                        speedLimits.Add(new RouteSpeedLimit(from.GetDouble(), kmh.GetInt32()));
                }
            }
            var isTruckSafe = root.TryGetProperty("isTruckSafe", out var safeValue) &&
                safeValue.ValueKind == JsonValueKind.True;
            string? warning = null;
            if (!isTruckSafe)
            {
                warning = "Server nije potvrdio da je ruta bez ograničenja za izabrano vozilo. Proverite upozorenja pre polaska.";
                if (root.TryGetProperty("violations", out var violations) && violations.ValueKind == JsonValueKind.Array &&
                    violations.GetArrayLength() > 0)
                {
                    var details = violations.EnumerateArray().Take(3).Select(v =>
                    {
                        var name = v.TryGetProperty("name", out var n) ? n.GetString() : null;
                        var reason = v.TryGetProperty("reason", out var r) ? r.GetString() : null;
                        var type = v.TryGetProperty("type", out var t) ? t.GetString() : null;
                        return string.Join(" — ", new[] { name, reason, type }.Where(x => !string.IsNullOrWhiteSpace(x)));
                    }).Where(x => !string.IsNullOrWhiteSpace(x));
                    var summary = string.Join("; ", details);
                    if (summary.Length > 0) warning += " Ograničenja: " + summary + ".";
                }
            }
            return new TruckRouteResult(points,
                route.TryGetProperty("distance", out var distance) ? distance.GetDouble() : 0,
                route.TryGetProperty("duration", out var duration) ? duration.GetDouble() : 0,
                engine, warning, maneuvers, speedLimits);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            var offlineRoute = await offline.CalculateAsync(
                new GeoCoordinate(start.Latitude, start.Longitude),
                new GeoCoordinate(destination.Latitude, destination.Longitude),
                truck, token);
            if (offlineRoute is null) throw new InvalidOperationException(
                "Online server nije dostupan, a instalirani offline region ne pokriva celu rutu. Preuzmite odgovarajući region u Offline mapama.", ex);
            var warning = "Ruta je izračunata lokalno. Provera aktuelnih zatvaranja i ograničenja servera nije dostupna.";
            if (truck.Hazmat)
                warning += $" ADR/opasni teret{(truck.AdrClass is { Length: > 0 } adr ? $" klase {adr}" : string.Empty)} nije moguće validirati offline. Ne koristite ovu rutu za prevoz opasnog tereta bez online provere.";
            if (offlineRoute.Violations.Count > 0)
            {
                var examples = string.Join("; ", offlineRoute.Violations.Take(3)
                    .Select(v => $"{v.Road}: {v.Type} (limit {v.Limit:0.##})"));
                warning += $" PAŽNJA: graf je prijavio {offlineRoute.Violations.Count} mogućih prekoračenja dimenzija/težine. {examples}.";
            }

            return new TruckRouteResult(
                offlineRoute.Points.Select(p => new Location(p.Lat, p.Lon)).ToArray(),
                offlineRoute.DistanceMeters, offlineRoute.DurationSeconds, "Native offline CH router",
                warning,
                offlineRoute.Maneuvers.Select(m => new RouteGuidanceStep(
                    m.Instruction, m.Latitude, m.Longitude, m.DistanceFromStartMeters,
                    m.RoadName, m.Lanes, m.Destination, m.RoundaboutExit)).ToArray(),
                offlineRoute.SpeedLimits.Select(s => new RouteSpeedLimit(s.FromMeters, s.Kmh)).ToArray());
        }
    }
}

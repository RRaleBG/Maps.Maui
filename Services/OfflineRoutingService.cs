using Microsoft.Maui.Storage;
using System.Security.Cryptography;
using System.Net.Http.Json;
using System.Text.Json;
using Maps.Maui.Models;
using ProMapCargo.OfflineRouting;

namespace Maps.Maui.Services;

/// <summary>Native offline routing using the same PMGB graph bundle format as the server.</summary>
public sealed class OfflineRoutingService(MobileServerEndpointService endpoints)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    { PropertyNameCaseInsensitive = true };
    private readonly string _root = Path.Combine(FileSystem.AppDataDirectory, "offline-routing");
    private readonly string _manifestPath = Path.Combine(FileSystem.AppDataDirectory, "offline-routing", "manifest.json");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private OfflineRouter? _router;
    private string? _loadedId;
    private PlaceIndex? _placeIndex;
    private string? _loadedPlacesId;

    public async Task<IReadOnlyList<OfflineRoutingBundleCatalogItem>> GetCatalogAsync(CancellationToken token = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        return await http.GetFromJsonAsync<List<OfflineRoutingBundleCatalogItem>>(
            endpoints.CreateUri("api/offline-routing-bundles"), JsonOptions, token) ?? [];
    }

    public async Task<IReadOnlyList<InstalledOfflineRoutingBundle>> GetInstalledAsync(CancellationToken token = default)
    {
        if (!File.Exists(_manifestPath)) return [];
        try
        {
            await using var stream = File.OpenRead(_manifestPath);
            var manifest = await JsonSerializer.DeserializeAsync<OfflineRoutingManifest>(stream, JsonOptions, token);
            return (manifest?.Bundles ?? []).Where(x => File.Exists(x.GraphPath) && File.Exists(x.PlacesPath)).ToArray();
        }
        catch (JsonException) { return []; }
    }

    public async Task<InstalledOfflineRoutingBundle> InstallAsync(
        OfflineRoutingBundleCatalogItem package, IProgress<double>? progress = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        Directory.CreateDirectory(_root);
        var folder = Path.Combine(_root, SafeName(package.Id));
        Directory.CreateDirectory(folder);
        var graph = Path.Combine(folder, SafeName(package.GraphFileName));
        var places = Path.Combine(folder, SafeName(package.PlacesFileName));
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
        await DownloadAsync(http, endpoints.CreateUri(package.GraphDownloadUrl), graph, package.ChecksumSha256,
            new Progress<double>(p => progress?.Report(p * .85)), token);
        await DownloadAsync(http, endpoints.CreateUri(package.PlacesDownloadUrl), places, package.PlacesChecksumSha256,
            new Progress<double>(p => progress?.Report(.85 + p * .15)), token);

        var installed = new InstalledOfflineRoutingBundle(package.Id, package.DisplayName, package.Version, graph, places, DateTime.UtcNow);
        await _gate.WaitAsync(token);
        try
        {
            var all = (await GetInstalledAsync(token)).Where(x => !string.Equals(x.Id, package.Id, StringComparison.OrdinalIgnoreCase))
                .Append(installed).ToArray();
            var manifestTemp = _manifestPath + ".part";
            await File.WriteAllTextAsync(manifestTemp, JsonSerializer.Serialize(new OfflineRoutingManifest(all), JsonOptions), token);
            File.Move(manifestTemp, _manifestPath, true);
            _router = null;
            _loadedId = null;
            _placeIndex = null;
            _loadedPlacesId = null;
        }
        finally { _gate.Release(); }
        progress?.Report(1);
        return installed;
    }

    public async Task<bool> DeleteAsync(string packageId, CancellationToken token = default)
    {
        await _gate.WaitAsync(token);
        try
        {
            var installed = await GetInstalledAsync(token);
            var target = installed.FirstOrDefault(x => string.Equals(x.Id, packageId, StringComparison.OrdinalIgnoreCase));
            if (target is null) return false;
            foreach (var path in new[] { target.GraphPath, target.PlacesPath })
                if (File.Exists(path)) File.Delete(path);
            var remaining = installed.Where(x => !string.Equals(x.Id, packageId, StringComparison.OrdinalIgnoreCase)).ToArray();
            var temp = _manifestPath + ".part";
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(new OfflineRoutingManifest(remaining), JsonOptions), token);
            File.Move(temp, _manifestPath, true);
            _router = null;
            _loadedId = null;
            _placeIndex = null;
            _loadedPlacesId = null;
            return true;
        }
        catch (IOException) { return false; }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<GeocodeResult>> SearchPlacesAsync(
        string query, GeoCoordinate? near = null, CancellationToken token = default)
    {
        var installed = await GetInstalledAsync(token);
        if (installed.Count == 0) return [];

        var candidates = near is { } point
            ? installed.Where(x => Covers(x, point, point)).ToList()
            : [];
        if (candidates.Count == 0) candidates = installed.ToList();

        await _gate.WaitAsync(token);
        try
        {
            var results = new List<GeocodeResult>();
            foreach (var candidate in candidates)
            {
                if (_placeIndex is null || _loadedPlacesId != candidate.Id)
                {
                    await using var stream = new BufferedStream(File.OpenRead(candidate.PlacesPath), 1 << 18);
                    _placeIndex = await Task.Run(() => PlaceIndex.Read(stream), token);
                    _loadedPlacesId = candidate.Id;
                }

                var index = _placeIndex;
                var matches = await Task.Run(() => index.Search(query, 8, near?.Lat, near?.Lon), token);
                results.AddRange(matches.Select(match =>
                {
                    var entry = match.Entry;
                    var display = string.IsNullOrWhiteSpace(match.DisplayContext)
                        ? entry.Name : $"{entry.Name}, {match.DisplayContext}";
                    var distance = near is { } origin
                        ? FormatDistance(DistanceMeters(origin.Lat, origin.Lon, entry.Lat, entry.Lon))
                        : null;
                    return new GeocodeResult(entry.Lat, entry.Lon, display,
                        entry.Kind.ToString().ToLowerInvariant(), distance, match.ContextIgnored);
                }));
            }

            return results
                .GroupBy(x => (x.DisplayName, Lat: Math.Round(x.Lat, 5), Lon: Math.Round(x.Lon, 5)))
                .Select(g => g.First())
                .OrderBy(x => near is { } origin ? DistanceMeters(origin.Lat, origin.Lon, x.Lat, x.Lon) : 0)
                .Take(8)
                .ToArray();
        }
        finally { _gate.Release(); }
    }

    private static string FormatDistance(double meters)
        => meters >= 1000 ? $"{meters / 1000:0.#} km" : $"{meters:0} m";

    private static double DistanceMeters(double lat1, double lon1, double lat2, double lon2)
    {
        const double radius = 6371000;
        var dLat = (lat2 - lat1) * Math.PI / 180;
        var dLon = (lon2 - lon1) * Math.PI / 180;
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(lat1 * Math.PI / 180) * Math.Cos(lat2 * Math.PI / 180) *
                Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return radius * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    }

    public async Task<OfflineRoute?> CalculateAsync(GeoCoordinate start, GeoCoordinate destination,
        TruckDimensionsRequest? truck = null, CancellationToken token = default)
    {
        var installed = await GetInstalledAsync(token);
        if (installed.Count == 0) return null;
        var candidate = installed.FirstOrDefault(x => Covers(x, start, destination));
        if (candidate is null) return null;
        await _gate.WaitAsync(token);
        try
        {
            if (_router is null || _loadedId != candidate.Id)
            {
                await using var stream = new BufferedStream(File.OpenRead(candidate.GraphPath), 1 << 20);
                var graph = await Task.Run(() => GraphBundle.Read(stream), token);
                _router = new OfflineRouter(graph);
                _loadedId = candidate.Id;
            }

            var dimensions = truck is null
                ? new TruckDimensions(4.0, 2.55, 16.5, 40)
                : new TruckDimensions(truck.HeightMeters, truck.WidthMeters, truck.LengthMeters, truck.WeightTons);
            return await Task.Run(() => _router.Route(start.Lat, start.Lon, destination.Lat, destination.Lon, dimensions), token);
        }
        finally { _gate.Release(); }
    }

    private static bool Covers(InstalledOfflineRoutingBundle bundle, GeoCoordinate start, GeoCoordinate end)
    {
        try
        {
            using var stream = File.OpenRead(bundle.GraphPath);
            var h = GraphBundle.ReadHeader(stream);
            return h.Contains(start.Lat, start.Lon) && h.Contains(end.Lat, end.Lon);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException) { return false; }
    }

    private static async Task DownloadAsync(HttpClient http, Uri uri, string path, string? checksum,
        IProgress<double>? progress, CancellationToken token)
    {
        var temp = path + ".part";
        using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? 0L;
        await using (var source = await response.Content.ReadAsStreamAsync(token))
        await using (var target = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 131072, true))
        {
            var buffer = new byte[131072];
            long done = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, token)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), token);
                done += read;
                if (total > 0) progress?.Report((double)done / total);
            }
        }
        if (total > 0 && new FileInfo(temp).Length != total)
        {
            File.Delete(temp);
            throw new IOException($"Preuzimanje nije kompletirano: {Path.GetFileName(path)}.");
        }
        if (!string.IsNullOrWhiteSpace(checksum))
        {
            await using var file = File.OpenRead(temp);
            var actual = Convert.ToHexString(await SHA256.HashDataAsync(file, token));
            if (!actual.Equals(checksum, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(temp);
                throw new InvalidDataException($"SHA-256 provera paketa nije uspela: {Path.GetFileName(path)}.");
            }
        }
        File.Move(temp, path, true);
    }

    private static string SafeName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(value.Where(c => !invalid.Contains(c) && c != '/' && c != '\\').ToArray());
        if (string.IsNullOrWhiteSpace(safe) || safe is "." or "..") throw new InvalidDataException("Neispravan ID offline paketa.");
        return safe;
    }
}

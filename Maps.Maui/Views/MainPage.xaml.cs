using Microsoft.Maui.Media;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Storage;
using Microsoft.Maui.Devices.Sensors;
using System.Text.Json;
using System.Globalization;
using Maps.Maui.Models;
using Maps.Maui.Services;
using MapLibreNative.Maui.Handlers;

namespace Maps.Maui.Views;

public partial class MainPage : ContentPage
{
    private readonly MobileServerEndpointService _endpoints = new();
    private readonly MobileSessionStore _sessions = new();
    private readonly NativeGpsService _gps = new();
    private readonly GpsTelemetryService _telemetry;
    private readonly LiveConnectionService _live;
    private readonly MobileAuthClient _auth;
    private readonly MobileApiClient _api;
    private readonly ExpenseQueueService _expenses;
    private readonly DriverActionQueueService _driverActions;
    private readonly OfflineRoutingService _offline;
    private readonly OfflineMapService _offlineMaps;
    private readonly TruckRoutingService _routing;
    private TruckBanCalendar? _truckBanCalendar;
    private TruckBanSummaryService.Result? _truckBanSummary;
    private MobileLoginResponse? _session;
    private IReadOnlyList<RouteGuidanceStep> _guidanceSteps = [];
    private IReadOnlyList<RouteSpeedLimit> _speedLimits = [];
    private IReadOnlyList<Location> _routePoints = [];
    private int _nextGuidanceIndex;
    private int _lastAnnouncedManeuver = -1;
    private bool _arrivalAnnounced;
    private Location? _routeDestination;
    private int _offRouteCount;
    private bool _rerouting;
    private int _routeProgressIndex;
    private double _routeProgressMeters;
    private double[] _routeCumulativeMeters = [];
    private double _lastMapBearing;
    private bool _routeHazmat;
    private string? _routeAdrClass;
    private string? _routeGoods;
    private DateTimeOffset _lastFollowCameraAt = DateTimeOffset.MinValue;
    private bool _initialized;

    public MainPage()
    {
        InitializeComponent();
        VoiceGuidanceSwitch.Toggled += (_, args) =>
        {
            Preferences.Default.Set("promap_voice_guidance", args.Value);
            if (!args.Value) StopSpeech();
        };
        FollowGpsSwitch.Toggled += (_, args) =>
            Preferences.Default.Set("promap_follow_gps", args.Value);
        _auth = new MobileAuthClient(_endpoints);
        _api = new MobileApiClient(_endpoints, _sessions);
        _expenses = new ExpenseQueueService(_api, _sessions);
        _driverActions = new DriverActionQueueService(_api, _sessions);
        _telemetry = new GpsTelemetryService(_gps, _api, _sessions);
        _telemetry.StatusChanged += (_, _) => MainThread.BeginInvokeOnMainThread(() =>
            TelemetryStatusLabel.Text = _telemetry.StatusText);
        _offline = new OfflineRoutingService(_endpoints);
        _offlineMaps = new OfflineMapService(_endpoints);
        _routing = new TruckRoutingService(_endpoints, _offline, _api);
        _live = new LiveConnectionService(_endpoints, _sessions);
        ServerEntry.Text = _endpoints.BaseUrl;
        _gps.LocationChanged += OnLocationChanged;
        _live.NotificationReceived += (_, message) =>
            MainThread.BeginInvokeOnMainThread(() => StatusLabel.Text = message);
        CurrentPin.Location = new Location(44.8176, 20.4569);
        DestinationPin.Location = new Location(45.2551, 19.8335);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        VoiceGuidanceSwitch.IsToggled = Preferences.Default.Get("promap_voice_guidance", true);
        FollowGpsSwitch.IsToggled = Preferences.Default.Get("promap_follow_gps", true);
        if (_initialized) return;
        _initialized = true;
        await LoadLocalStyleAsync();
        try
        {
            _session = await _sessions.GetAsync();
            if (_session is null) return;

            // A valid refresh token must survive an app restart even when the short-lived
            // access token expired while the app was closed.
            if (_session.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(1) &&
                !string.IsNullOrWhiteSpace(_session.RefreshToken))
            {
                try
                {
                    _session = await _auth.RefreshAsync(_session.RefreshToken);
                    await _sessions.SaveAsync(_session);
                }
                catch (HttpRequestException ex) when (ex.StatusCode is
                    System.Net.HttpStatusCode.Unauthorized or
                    System.Net.HttpStatusCode.Forbidden or
                    System.Net.HttpStatusCode.BadRequest)
                {
                    await _sessions.ClearAsync();
                    _session = null;
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
                {
                    // Preserve the cached identity for offline map/navigation use.
                    // Authenticated requests will retry refresh when connectivity returns.
                    System.Diagnostics.Debug.WriteLine($"Session refresh deferred: {ex.Message}");
                }
            }
            else if (_session.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(1) &&
                     string.IsNullOrWhiteSpace(_session.RefreshToken))
            {
                await _sessions.ClearAsync();
                _session = null;
            }

            if (_session is not null) await ShowAppAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Session restore: {ex.Message}");
        }
    }

    private async Task LoadLocalStyleAsync()
    {
        try
        {
            var installed = await _offlineMaps.GetInstalledAsync();
            if (installed.Count > 0)
            {
                var nativeStyle = await _offlineMaps.BuildNativeStyleAsync(installed[0].Id);
                if (!string.IsNullOrWhiteSpace(nativeStyle))
                {
                    Map.StyleUrl = nativeStyle;
                    return;
                }
            }

            IReadOnlyList<MapPackageCatalogItem> catalog = [];
            try { catalog = await _offlineMaps.GetCatalogAsync(); }
            catch (Exception) { }

            var defaultMap = catalog.FirstOrDefault(x =>
                x.Id.Contains("europe", StringComparison.OrdinalIgnoreCase) ||
                x.FileName.Contains("europe", StringComparison.OrdinalIgnoreCase))
                ?? catalog.FirstOrDefault();

            if (defaultMap is not null)
            {
                Map.StyleUrl = await _offlineMaps.BuildOnlineStyleAsync(defaultMap);
                return;
            }

            await using var fallback = await FileSystem.OpenAppPackageFileAsync("map-style.json");
            using var reader = new StreamReader(fallback);
            Map.StyleUrl = await reader.ReadToEndAsync();
        }
        catch (Exception ex)
        {
            StatusLabel.Text = $"Mapa nije dostupna: {ex.Message}";
        }
    }

    private async void OnLoginClicked(object sender, EventArgs e)
    {
        LoginError.IsVisible = false;
        if (string.IsNullOrWhiteSpace(EmailEntry.Text) || string.IsNullOrWhiteSpace(PasswordEntry.Text))
        {
            ShowLoginError("Unesite e-mail adresu i lozinku.");
            return;
        }

        SetBusy(true);
        try
        {
            _session = await _auth.LoginAsync(EmailEntry.Text, PasswordEntry.Text);
            await _sessions.SaveAsync(_session);
            PasswordEntry.Text = string.Empty;
            await ShowAppAsync();
        }
        catch (Exception ex)
        {
            ShowLoginError(ex is TaskCanceledException
                ? "Server ne odgovara. Proverite adresu servera i internet vezu."
                : ex.Message);
        }
        finally { SetBusy(false); }
    }

    private async Task ShowAppAsync()
    {
        LoginPanel.IsVisible = false;
        AppPanel.IsVisible = true;
        WelcomeLabel.Text = _session?.User.DisplayName ?? "ProMap Cargo";
        NewTripButton.IsVisible = _session?.User.Roles?.Any(role =>
            role.Equals("Administrator", StringComparison.OrdinalIgnoreCase) ||
            role.Equals("Dispatcher", StringComparison.OrdinalIgnoreCase)) == true;
        ManageButton.IsVisible = NewTripButton.IsVisible;
        ExpensesButton.IsVisible = _session?.User.Roles?.Contains("Driver", StringComparer.OrdinalIgnoreCase) == true;
        DriverMessagesButton.IsVisible = ExpensesButton.IsVisible;
        Map.MyLocationEnabled = true;
        try
        {
            await _live.StartAsync();
            StatusLabel.Text = "Povezano · SignalR · Native MapLibre";
        }
        catch (Exception ex)
        {
            StatusLabel.Text = $"Offline režim · {ex.Message}";
        }

        _ = _expenses.SyncAsync();
        _ = _driverActions.SyncAsync();
        var roles = _session?.User.Roles ?? [];
        if (roles.Contains("Driver", StringComparer.OrdinalIgnoreCase))
        {
            var driverId = await _telemetry.StartFromDriverPortalAsync();
            if (driverId is { } id) await _live.JoinDriverAsync(id);
        }
        else if (roles.Contains("Administrator", StringComparer.OrdinalIgnoreCase) ||
                 roles.Contains("Dispatcher", StringComparer.OrdinalIgnoreCase))
        {
            await _live.JoinCompanyAsync();
        }

        await LoadDashboardAsync();
        await LoadTruckBansAsync();
    }

    private async Task LoadTruckBansAsync()
    {
        try
        {
            _truckBanCalendar = await _api.GetTruckBansAsync() ?? TruckBanSummaryService.LoadSaved();
            if (_truckBanCalendar is not null) TruckBanSummaryService.Save(_truckBanCalendar);
        }
        catch (Exception)
        {
            _truckBanCalendar = TruckBanSummaryService.LoadSaved();
        }

        var truckWeight = 40m;
        if (_session?.User.Roles?.Contains("Driver", StringComparer.OrdinalIgnoreCase) == true)
        {
            try
            {
                var portal = await _api.GetDriverPortalAsync();
                if (portal?.Trip?.TruckProfile is { GrossWeightTons: > 0 } profile)
                    truckWeight = profile.GrossWeightTons;
            }
            catch (Exception) { }
        }
        _truckBanSummary = TruckBanSummaryService.Build(_truckBanCalendar, DateTimeOffset.Now, truckWeight);
        TruckBanLabel.Text = _truckBanSummary.Summary;
        TruckBanLabel.TextColor = _truckBanSummary.ActiveNow ? Color.FromArgb("#FCA5A5") : Color.FromArgb("#A7C8BE");
    }

    private async void OnEesClicked(object sender, EventArgs e)
    {
        var fleetMode = _session?.User.Roles?.Any(role =>
            role.Equals("Administrator", StringComparison.OrdinalIgnoreCase) ||
            role.Equals("Dispatcher", StringComparison.OrdinalIgnoreCase)) == true;
        await Navigation.PushModalAsync(new NavigationPage(new EesPage(_api, fleetMode)));
    }

    private async void OnTruckBansClicked(object sender, EventArgs e)
    {
        _truckBanSummary ??= TruckBanSummaryService.Build(_truckBanCalendar ?? TruckBanSummaryService.LoadSaved(), DateTimeOffset.Now);
        await DisplayAlert($"Zabrane · {_truckBanSummary.Badge}", _truckBanSummary.Details, "Zatvori");
    }

    private async Task LoadDashboardAsync()
    {
        try
        {
            if (_session?.User.Roles?.Contains("Driver", StringComparer.OrdinalIgnoreCase) == true)
            {
                var portal = await _api.GetDriverPortalAsync();
                DashboardSummaryLabel.Text = portal?.Trip is { } trip
                    ? $"Tura {trip.TripNumber} · {trip.Route ?? "Ruta nije definisana"} · {trip.Status} · Napredak {trip.RouteProgressPercent:0}%"
                    : "Nema aktivne ture. Otvorite „Moje ture“ za pregled vozačkog portala.";
                return;
            }

            var summary = await _api.GetDashboardAsync();
            DashboardSummaryLabel.Text = summary is null ? "Operativni pregled nije dostupan." :
                $"Aktivne ture: {summary.ActiveTrips} · Vozila: {summary.ActiveVehicles} · Vozači: {summary.ActiveDrivers}\n" +
                $"Upozorenja: {summary.OpenAlerts} · Nalozi na čekanju: {summary.PendingOrders} · Danas: {summary.TodayRevenue:N2}";
        }
        catch (Exception ex)
        {
            DashboardSummaryLabel.Text = $"Operativni pregled: {ex.Message}";
        }
    }

    private async void OnCheckServerClicked(object sender, EventArgs e)
    {
        StatusLabel.Text = "Proveravam API server…";
        try
        {
            _ = await _api.GetTruckBansAsync();
            StatusLabel.Text = $"API dostupan · SignalR: {_live.State}";
            await DisplayAlert("Veza sa serverom", $"API odgovara.\n{_endpoints.BaseUrl}\nSignalR: {_live.State}", "U redu");
        }
        catch (Exception ex)
        {
            StatusLabel.Text = "API server nije dostupan.";
            await DisplayAlert("Veza sa serverom nije uspostavljena", $"{_endpoints.BaseUrl}\n\n{ex.GetType().Name}: {ex.Message}", "U redu");
        }
    }

    private void OnPanelToggleClicked(object sender, EventArgs e)
    {
        DashboardPanel.IsVisible = !DashboardPanel.IsVisible;
        PanelToggleButton.Text = DashboardPanel.IsVisible ? "Sakrij panel" : "Prikaži panel";
    }

    private async void OnSaveServerClicked(object sender, EventArgs e)
    {
        try
        {
            _endpoints.BaseUrl = ServerEntry.Text ?? string.Empty;
            LoginError.IsVisible = false;
            try
            {
                _ = await _api.GetTruckBansAsync();
                await DisplayAlert("ProMap Cargo", $"Server je dostupan. API adresa: {_endpoints.BaseUrl}", "U redu");
            }
            catch (Exception ex)
            {
                await DisplayAlert("Server nije dostupan", $"Adresa je sačuvana, ali API ne odgovara.\n{_endpoints.BaseUrl}\n\n{ex.Message}", "U redu");
            }
        }
        catch (ArgumentException ex) { ShowLoginError(ex.Message); }
    }

    private async void OnLogoutClicked(object sender, EventArgs e)
    {
        StopSpeech();
        _gps.Stop();
        _telemetry.Stop();
        await _live.StopAsync();
        await _sessions.ClearAsync();
        _session = null;
        AppPanel.IsVisible = false;
        LoginPanel.IsVisible = true;
        StatusLabel.Text = "Odjavljeni ste.";
    }

    private async void OnGpsClicked(object sender, EventArgs e)
    {
        try
        {
            GpsStatus.Text = "Pokretanje GPS-a…";
            var active = await _gps.StartAsync();
            GpsStatus.Text = active ? "GPS je aktivan" : "Dozvola za GPS nije odobrena";
            Map.MyLocationEnabled = active;
        }
        catch (Exception ex)
        {
            GpsStatus.Text = "GPS nije dostupan";
            StatusLabel.Text = ex.Message;
        }
    }

    private void OnHazmatToggled(object sender, ToggledEventArgs e)
    {
        AdrClassPicker.IsEnabled = e.Value;
        HazmatGoodsEntry.IsEnabled = e.Value;
        if (!e.Value)
        {
            AdrClassPicker.SelectedItem = null;
            HazmatGoodsEntry.Text = string.Empty;
        }
    }

    private async void OnCalculateRouteClicked(object sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(DestinationEntry.Text))
        {
            await DisplayAlert("Navigacija", "Unesite odredište.", "U redu");
            return;
        }
        try
        {
            var gpsStarted = _gps.IsRunning || await _gps.StartAsync();
            if (!gpsStarted) throw new InvalidOperationException("Dozvola za GPS nije odobrena.");
            var current = _gps.LastLocation ?? await Geolocation.Default.GetLocationAsync(
                new GeolocationRequest(GeolocationAccuracy.Best, TimeSpan.FromSeconds(10)));
            if (current is null) throw new InvalidOperationException("GPS lokacija nije dostupna.");
            Location? destination = null;
            if (TryParseCoordinates(DestinationEntry.Text, out var coordinate))
            {
                destination = coordinate;
            }
            else
            {
                var places = await _routing.SearchAsync(DestinationEntry.Text.Trim(), current);
                if (places.Count == 0)
                    throw new InvalidOperationException("Odredište nije pronađeno. Kada ste offline, preuzmite routing paket sa .places indeksom ili unesite koordinate.");
                var labels = places.Select(p => string.Join(" · ", new[] { p.DisplayName, p.DistanceText, p.Type }.Where(x => !string.IsNullOrWhiteSpace(x)))).ToArray();
                var choice = places.Count == 1 ? labels[0] :
                    await DisplayActionSheet("Izaberite odredište", "Otkaži", null, labels);
                var index = Array.IndexOf(labels, choice);
                if (index < 0) return;
                var selected = places[index];
                destination = new Location(selected.Lat, selected.Lon);
            }
            _routeHazmat = HazmatSwitch.IsToggled;
            _routeAdrClass = _routeHazmat ? AdrClassPicker.SelectedItem?.ToString() : null;
            _routeGoods = _routeHazmat ? HazmatGoodsEntry.Text?.Trim() : null;
            var route = await _routing.CalculateAsync(current, destination!, _routeHazmat, _routeAdrClass, _routeGoods);
            RouteLine.Geopath.Clear();
            foreach (var point in route.Points) RouteLine.Geopath.Add(point);
            FocusRoute(route.Points, route.DistanceMeters);
            CurrentPin.Location = current;
            DestinationPin.Location = destination!;
            _routeDestination = destination;
            _offRouteCount = 0;
            _guidanceSteps = route.Maneuvers;
            _speedLimits = route.SpeedLimits;
            _routePoints = route.Points;
            _routeProgressIndex = 0;
            _routeProgressMeters = 0;
            _routeCumulativeMeters = BuildRouteCumulativeDistances(_routePoints);
            _nextGuidanceIndex = 0;
            _lastAnnouncedManeuver = -1;
            _arrivalAnnounced = false;
            UpdateGuidance(current);
            UpdateSpeedLimit(current);
            if (_guidanceSteps.Count == 0)
            {
                GuidanceLabel.Text = "Ruta je izračunata. Detaljna manevarska uputstva nisu dostupna.";
                GuidanceRoadLabel.Text = string.Empty;
                GuidanceLaneLabel.Text = string.Empty;
            }
            StatusLabel.Text = $"{route.Engine} · {route.DistanceMeters / 1000:0.0} km · {route.DurationSeconds / 3600:0.0} h";
            if (!string.IsNullOrWhiteSpace(route.Warning))
                await DisplayAlert("Ruta", route.Warning, "U redu");
        }
        catch (Exception ex)
        {
            await DisplayAlert("Navigacija", ex.Message, "U redu");
        }
    }

    private static bool TryParseCoordinates(string value, out Location location)
    {
        location = new Location(0, 0);
        var parts = value.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length != 2 ||
            !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) ||
            !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var lon) ||
            lat is < -90 or > 90 || lon is < -180 or > 180)
            return false;
        location = new Location(lat, lon);
        return true;
    }

    private async void OnOfflineMapsClicked(object sender, EventArgs e)
    {
        try
        {
            var catalog = await _offline.GetCatalogAsync();
            if (catalog.Count == 0)
            {
                await DisplayAlert("Offline rutiranje", "Server trenutno nema objavljene offline routing pakete.", "U redu");
                return;
            }

            var installed = await _offline.GetInstalledAsync();
            var labels = catalog.Select(x => $"{x.DisplayName} · {(installed.Any(i => i.Id == x.Id) ? "Instalirano" : $"{(x.GraphSizeBytes + x.PlacesSizeBytes) / 1024d / 1024d:0} MB")}").ToArray();
            var choice = await DisplayActionSheet("Offline regioni za rutiranje", "Otkaži", null, labels);
            var index = Array.IndexOf(labels, choice);
            if (index < 0) return;

            if (installed.Any(i => i.Id == catalog[index].Id))
            {
                var action = await DisplayActionSheet(catalog[index].DisplayName, "Otkaži", null, "Zadrži", "Obriši");
                if (action == "Obriši")
                {
                    var deleted = await _offline.DeleteAsync(catalog[index].Id);
                    StatusLabel.Text = deleted
                        ? $"Offline routing paket {catalog[index].DisplayName} je obrisan."
                        : "Offline routing paket nije moguće obrisati dok se koristi ili je fajl zaključan.";
                }
                else if (action == "Zadrži")
                    StatusLabel.Text = $"Offline routing paket {catalog[index].DisplayName} je spreman za korišćenje.";
                return;
            }

            var sizeMb = (catalog[index].GraphSizeBytes + catalog[index].PlacesSizeBytes) / 1024d / 1024d;
            if (sizeMb > 512 && !await DisplayAlert("Veliki offline routing paket",
                $"Paket {catalog[index].DisplayName} zauzima približno {sizeMb:0} MB. Proverite slobodan prostor i koristite Wi-Fi. Nastaviti?",
                "Preuzmi", "Otkaži"))
                return;

            var progress = new Progress<double>(p => StatusLabel.Text = $"Preuzimanje {catalog[index].DisplayName}: {p:P0}");
            await _offline.InstallAsync(catalog[index], progress);
            await DisplayAlert("Offline rutiranje", $"{catalog[index].DisplayName} je instaliran. Rute se mogu računati bez interneta u pokrivenom regionu.", "U redu");
        }
        catch (Exception ex) { await DisplayAlert("Offline rutiranje", ex.Message, "U redu"); }
    }

    private async void OnOfflineMapClicked(object sender, EventArgs e)
    {
        try
        {
            var catalog = await _offlineMaps.GetCatalogAsync();
            if (catalog.Count == 0)
            {
                await DisplayAlert("Offline mapa", "Server trenutno nema objavljene PMTiles pakete.", "U redu");
                return;
            }

            var installed = await _offlineMaps.GetInstalledAsync();
            var labels = catalog.Select(x => $"{x.DisplayName} · {(installed.Any(i => i.Id == x.Id) ? "Instalirano" : $"{x.SizeBytes / 1024d / 1024d:0} MB")}").ToArray();
            var choice = await DisplayActionSheet("Offline mape (PMTiles)", "Otkaži", null, labels);
            var index = Array.IndexOf(labels, choice);
            if (index < 0) return;

            if (installed.Any(i => i.Id == catalog[index].Id))
            {
                var action = await DisplayActionSheet(catalog[index].DisplayName, "Otkaži", null, "Aktiviraj", "Obriši");
                if (action == "Obriši")
                {
                    var deleted = await _offlineMaps.DeleteAsync(catalog[index].Id);
                    if (!deleted)
                    {
                        await DisplayAlert("Offline mapa", "Paket nije moguće obrisati dok je fajl zaključan.", "U redu");
                        return;
                    }
                    await LoadLocalStyleAsync();
                    StatusLabel.Text = $"Offline mapa {catalog[index].DisplayName} je obrisana.";
                    return;
                }
                if (action != "Aktiviraj") return;
            }
            else
            {
                var sizeMb = catalog[index].SizeBytes / 1024d / 1024d;
                if (sizeMb > 512 && !await DisplayAlert("Veliki offline paket",
                    $"Paket {catalog[index].DisplayName} zauzima približno {sizeMb:0} MB. Preuzimanje može dugo trajati i trošiti mobilne podatke. Nastaviti?",
                    "Preuzmi", "Otkaži"))
                    return;
                var progress = new Progress<double>(p => StatusLabel.Text = $"Preuzimanje mape: {p:P0}");
                await _offlineMaps.InstallAsync(catalog[index], progress);
            }

            var style = await _offlineMaps.BuildNativeStyleAsync(catalog[index].Id);
            if (string.IsNullOrWhiteSpace(style)) throw new InvalidOperationException("Instalirani PMTiles fajl nije pronađen.");
            Map.StyleUrl = style;
            StatusLabel.Text = $"Offline mapa aktivna · {catalog[index].DisplayName}";
        }
        catch (Exception ex)
        {
            await DisplayAlert("Offline mapa", ex.Message, "U redu");
        }
    }

    private async void OnTripsClicked(object sender, EventArgs e)
    {
        if (_session?.User.Roles?.Contains("Driver", StringComparer.OrdinalIgnoreCase) == true)
        {
            var page = new DriverPortalPage(_api, _expenses, _driverActions, location =>
            {
                DestinationEntry.Text = $"{location.Latitude.ToString(CultureInfo.InvariantCulture)}, {location.Longitude.ToString(CultureInfo.InvariantCulture)}";
                StatusLabel.Text = "Stanica je postavljena kao odredište. Pokrenite izračunavanje rute.";
            });
            await Navigation.PushModalAsync(new NavigationPage(page));
            return;
        }
        await ShowApiListAsync("Moje ture", _api.GetTripsAsync);
    }

    private async void OnDriverMessagesClicked(object sender, EventArgs e)
    {
        await Navigation.PushModalAsync(new NavigationPage(new DriverMessagesPage(_api)));
    }

    private async void OnExpensesClicked(object sender, EventArgs e)
    {
        await Navigation.PushModalAsync(new NavigationPage(new ExpensesPage(_api, _expenses)));
    }

    private async void OnSettingsClicked(object sender, EventArgs e)
    {
        await Navigation.PushModalAsync(new NavigationPage(new SettingsPage(_endpoints)));
    }

    private async void OnManageClicked(object sender, EventArgs e)
    {
        var canUsers = _session?.User.Roles?.Contains("Administrator", StringComparer.OrdinalIgnoreCase) == true;
        await Navigation.PushModalAsync(new NavigationPage(new ManagePage(_api, canUsers)));
    }

    private async void OnNewTripClicked(object sender, EventArgs e)
    {
        await Navigation.PushModalAsync(new NavigationPage(new NewTripPage(_api, _routing, _gps)));
    }

    private async void OnOrdersClicked(object sender, EventArgs e)
        => await ShowApiListAsync("Nalozi", _api.GetOrdersAsync);

    private async Task ShowApiListAsync(string title, Func<CancellationToken, Task<JsonElement?>> load)
    {
        try
        {
            var result = await load(CancellationToken.None);
            var rows = result is null ? Array.Empty<NativeDataRow>() : NativeDataListPage.FromJson(result.Value);
            await Navigation.PushModalAsync(new NavigationPage(new NativeDataListPage(title, rows)));
        }
        catch (Exception ex)
        {
            await DisplayAlert(title, ex.Message, "Zatvori");
        }
    }

    private async void OnPrivateMessagesClicked(object sender, EventArgs e)
    {
        await Navigation.PushModalAsync(new NavigationPage(new PrivateMessagesPage(_api, _sessions, _live)));
    }

    private async void OnMessagesClicked(object sender, EventArgs e)
    {
        var dispatchMode = _session?.User.Roles?.Any(role =>
            role.Equals("Administrator", StringComparison.OrdinalIgnoreCase) ||
            role.Equals("Dispatcher", StringComparison.OrdinalIgnoreCase)) == true;
        await Navigation.PushModalAsync(new NavigationPage(new DispatchChatPage(_api, _live, dispatchMode)));
    }

    private async void OnNavigationClicked(object sender, EventArgs e)
    {
        try
        {
            var active = _gps.IsRunning || await _gps.StartAsync();
            Map.MyLocationEnabled = active;
            GpsStatus.Text = active ? "GPS je aktivan" : "GPS dozvola nije odobrena";
            StatusLabel.Text = "Native MapLibre · GPS · kamionska navigacija · glasovna uputstva";
        }
        catch (Exception ex)
        {
            await DisplayAlert("Navigacija", ex.Message, "U redu");
        }
    }

    private void OnMapTabClicked(object sender, EventArgs e)
        => StatusLabel.Text = "Native MapLibre mapa · OSM/CARTO tiles · GPS";

    private async void OnProfileClicked(object sender, EventArgs e)
    {
        if (_session?.User.Roles?.Contains("Driver", StringComparer.OrdinalIgnoreCase) == true)
        {
            await Navigation.PushModalAsync(new NavigationPage(new DriverProfilePage(_api)));
            return;
        }

        await DisplayAlert("Profil",
            $"{_session?.User.DisplayName}\n{_session?.User.Email}\n{string.Join(", ", _session?.User.Roles ?? [])}",
            "Zatvori");
    }

    private void OnLocationChanged(object? sender, Location location)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            Coordinates.Text = $"{location.Latitude:F6}, {location.Longitude:F6} · ±{location.Accuracy ?? 0:F0} m";
            GpsStatus.Text = "GPS signal primljen";
            if (_session?.User.Roles?.Contains("Driver", StringComparer.OrdinalIgnoreCase) == true)
                TelemetryStatusLabel.Text = _telemetry.StatusText;
            CurrentPin.Location = location;
            if (FollowGpsSwitch.IsToggled && DateTimeOffset.UtcNow - _lastFollowCameraAt >= TimeSpan.FromSeconds(2))
            {
                _lastFollowCameraAt = DateTimeOffset.UtcNow;
                if (Map.Handler is MapLibreMapHandler handler)
                {
                    if (location.Speed is >= 1.4 && location.Course is >= 0)
                        _lastMapBearing = location.Course.Value;
                    handler.Controller.FlyTo(location.Latitude, location.Longitude, 15,
                        bearing: _lastMapBearing, pitch: 0, durationMs: 800);
                }
            }
            UpdateRouteProgress(location);
            UpdateGuidance(location);
            UpdateSpeedLimit(location);
            if (location.Accuracy is null or <= 40)
                _ = CheckOffRouteAsync(location);
        });
    }

    private void FocusRoute(IReadOnlyList<Location> points, double distanceMeters)
    {
        if (points.Count == 0 || Map.Handler is not MapLibreMapHandler handler) return;
        var minLat = points.Min(p => p.Latitude);
        var maxLat = points.Max(p => p.Latitude);
        var minLon = points.Min(p => p.Longitude);
        var maxLon = points.Max(p => p.Longitude);
        var centerLat = (minLat + maxLat) / 2;
        var centerLon = (minLon + maxLon) / 2;
        var zoom = distanceMeters switch
        {
            > 700_000 => 5.8,
            > 350_000 => 6.7,
            > 180_000 => 7.5,
            > 80_000 => 8.5,
            > 30_000 => 9.5,
            _ => 11.0
        };
        handler.Controller.FlyTo(centerLat, centerLon, zoom, bearing: 0, pitch: 0, durationMs: 1000);
    }

    private async Task CheckOffRouteAsync(Location location)
    {
        if (_routeDestination is null || _routePoints.Count < 2 || _rerouting) return;

        if (location.Accuracy is > 40) return;

        var nearest = double.MaxValue;
        for (var i = Math.Max(0, _routeProgressIndex - 2); i < _routePoints.Count; i++)
        {
            var point = _routePoints[i];
            var distance = DistanceMeters(location.Latitude, location.Longitude, point.Latitude, point.Longitude);
            if (distance < nearest) nearest = distance;
        }

        if (nearest > 150) _offRouteCount++;
        else _offRouteCount = 0;
        if (_offRouteCount < 3) return;

        _rerouting = true;
        _offRouteCount = 0;
        StatusLabel.Text = "Van rute · tražim novu kamionsku rutu…";
        try
        {
            var route = await _routing.CalculateAsync(location, _routeDestination, _routeHazmat, _routeAdrClass, _routeGoods);
            _routePoints = route.Points;
            _routeProgressIndex = 0;
            _routeProgressMeters = 0;
            _routeCumulativeMeters = BuildRouteCumulativeDistances(_routePoints);
            _guidanceSteps = route.Maneuvers;
            _speedLimits = route.SpeedLimits;
            _nextGuidanceIndex = 0;
            _lastAnnouncedManeuver = -1;
            _arrivalAnnounced = false;
            RouteLine.Geopath.Clear();
            foreach (var point in route.Points) RouteLine.Geopath.Add(point);
            FocusRoute(route.Points, route.DistanceMeters);
            UpdateGuidance(location);
            UpdateSpeedLimit(location);
            StatusLabel.Text = $"Nova ruta · {route.Engine} · {route.DistanceMeters / 1000:0.0} km";
            if (!string.IsNullOrWhiteSpace(route.Warning))
                await DisplayAlert("Ponovno rutiranje", route.Warning, "U redu");
        }
        catch (Exception ex)
        {
            StatusLabel.Text = "Ponovno rutiranje nije uspelo.";
            await DisplayAlert("Navigacija", ex.Message, "U redu");
        }
        finally { _rerouting = false; }
    }

    private void UpdateRouteProgress(Location location)
    {
        if (_routePoints.Count < 2 || location.Accuracy is > 40) return;

        var first = Math.Max(0, _routeProgressIndex - 2);
        var nearestIndex = _routeProgressIndex;
        var nearestDistance = double.MaxValue;
        for (var i = first; i < _routePoints.Count; i++)
        {
            var point = _routePoints[i];
            var distance = DistanceMeters(location.Latitude, location.Longitude, point.Latitude, point.Longitude);
            if (distance < nearestDistance)
            {
                nearestDistance = distance;
                nearestIndex = i;
            }
        }

        // Keep progress monotonic: GPS drift must not move the active route segment backwards.
        _routeProgressIndex = Math.Max(_routeProgressIndex, nearestIndex);
        _routeProgressMeters = _routeProgressIndex < _routeCumulativeMeters.Length
            ? _routeCumulativeMeters[_routeProgressIndex]
            : 0;
    }

    private static double[] BuildRouteCumulativeDistances(IReadOnlyList<Location> points)
    {
        var cumulative = new double[points.Count];
        for (var i = 1; i < points.Count; i++)
            cumulative[i] = cumulative[i - 1] + DistanceMeters(
                points[i - 1].Latitude, points[i - 1].Longitude,
                points[i].Latitude, points[i].Longitude);
        return cumulative;
    }

    private void UpdateSpeedLimit(Location location)
    {
        if (_speedLimits.Count == 0 || _routePoints.Count < 2)
        {
            SpeedLimitLabel.Text = "Ograničenje brzine —";
            return;
        }

        var limit = _speedLimits.Where(s => s.FromMeters <= _routeProgressMeters)
            .OrderBy(s => s.FromMeters).LastOrDefault();
        if (limit is null)
        {
            SpeedLimitLabel.Text = "Ograničenje brzine —";
            return;
        }

        var speed = location.Speed is { } metersPerSecond and >= 0 ? metersPerSecond * 3.6 : (double?)null;
        SpeedLimitLabel.Text = speed is { } kmh
            ? $"Ograničenje {limit.Kmh} km/h · trenutno {kmh:0} km/h"
            : $"Ograničenje {limit.Kmh} km/h";
    }

    private void UpdateGuidance(Location location)
    {
        while (_nextGuidanceIndex < _guidanceSteps.Count)
        {
            var step = _guidanceSteps[_nextGuidanceIndex];
            var distance = DistanceMeters(location.Latitude, location.Longitude, step.Latitude, step.Longitude);
            if (distance > 35) break;
            _nextGuidanceIndex++;
        }

        if (_nextGuidanceIndex >= _guidanceSteps.Count)
        {
            if (_guidanceSteps.Count > 0)
            {
                GuidanceLabel.Text = "Stigli ste na odredište";
                GuidanceRoadLabel.Text = string.Empty;
                GuidanceLaneLabel.Text = string.Empty;
                if (!_arrivalAnnounced && VoiceGuidanceSwitch.IsToggled)
                    _ = SpeakGuidanceAsync("Stigli ste na odredište.");
                _arrivalAnnounced = true;
            }
            return;
        }

        var next = _guidanceSteps[_nextGuidanceIndex];
        if (_lastAnnouncedManeuver != _nextGuidanceIndex)
        {
            _lastAnnouncedManeuver = _nextGuidanceIndex;
            if (VoiceGuidanceSwitch.IsToggled)
                _ = SpeakGuidanceAsync(next.Instruction);
        }
        var meters = DistanceMeters(location.Latitude, location.Longitude, next.Latitude, next.Longitude);
        GuidanceLabel.Text = $"{next.Instruction} · {(meters >= 1000 ? $"{meters / 1000:0.0} km" : $"{meters:0} m")}";
        GuidanceRoadLabel.Text = next.RoadName ?? string.Empty;
        var laneText = string.IsNullOrWhiteSpace(next.Lanes) ? string.Empty :
            "Trake: " + string.Join(" · ", next.Lanes.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (!string.IsNullOrWhiteSpace(next.Destination))
            laneText += (laneText.Length > 0 ? " · " : string.Empty) + "Pravac: " + next.Destination;
        if (next.RoundaboutExit is { } exitNumber)
            laneText += (laneText.Length > 0 ? " · " : string.Empty) + $"Izlaz {exitNumber}";
        GuidanceLaneLabel.Text = laneText;
    }

    private async Task SpeakGuidanceAsync(string instruction)
    {
        var current = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _speechCancellation, current);
        previous?.Cancel();
        previous?.Dispose();
        try
        {
            await TextToSpeech.Default.SpeakAsync(instruction,
                new SpeechOptions { Volume = 1.0f, Pitch = 1.0f }, current.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Voice guidance: {ex.Message}");
        }
        finally
        {
            Interlocked.CompareExchange(ref _speechCancellation, null, current);
            current.Dispose();
        }
    }

    private void StopSpeech()
    {
        var current = Interlocked.Exchange(ref _speechCancellation, null);
        current?.Cancel();
        current?.Dispose();
    }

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

    private void ShowLoginError(string message)
    {
        LoginError.Text = message;
        LoginError.IsVisible = true;
    }

    private void SetBusy(bool busy)
    {
        LoginButton.IsEnabled = !busy;
        LoginButton.Text = busy ? "Prijavljivanje…" : "Prijavi se";
        LoginProgress.IsVisible = busy;
        LoginProgress.IsRunning = busy;
    }

    private static string FormatJson(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            var items = element.EnumerateArray()
                .Take(12)
                .Select((item, index) => $"{index + 1}. {Summarize(item)}");
            return $"Broj stavki: {element.GetArrayLength()}\n\n{string.Join("\n", items)}";
        }

        return JsonSerializer.Serialize(element, new JsonSerializerOptions { WriteIndented = true });
    }

    private static string Summarize(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object) return item.ToString();
        var parts = new List<string>();
        foreach (var property in item.EnumerateObject().Take(5))
            parts.Add($"{property.Name}: {property.Value.ToString()}");
        return string.Join(" · ", parts);
    }
}

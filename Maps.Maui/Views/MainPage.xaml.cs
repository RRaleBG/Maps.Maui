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
            if (_session is not null && _session.ExpiresAt > DateTimeOffset.UtcNow)
                await ShowAppAsync();
            else if (_session is not null)
                await _sessions.ClearAsync();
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

            var defaultMap = catalog.FirstOrDefault(x => x.Id.Contains("europe", StringComparison.OrdinalIgnoreCase) ||
                                                        x.FileName.Contains("europe", StringComparison.OrdinalIgnoreCase))
                             ?? catalog.FirstOrDefault();
            if (defaultMap is not null)
            {
                Map.StyleUrl = await _offlineMaps.BuildOnlineStyleAsync(defaultMap);
                return;
            }

            await using var fallback = await FileSystem.OpenAppPackageFileAsync("map-style.json");
            using var fallbackReader = new StreamReader(fallback);
            Map.StyleUrl = await fallbackReader.ReadToEndAsync();
        }
        catch (Exception ex)
        {
            StatusLabel.Text = $"Mapa nije dostupna: {ex.Message}";
        }
    }



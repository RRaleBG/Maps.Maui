using System.Text.Json;
using Maps.Maui.Models;
using Microsoft.Maui.Devices.Sensors;
using Microsoft.Maui.Networking;
using Microsoft.Maui.Storage;

namespace Maps.Maui.Services;

/// <summary>Queues and sends native GPS positions for an active driver trip.</summary>
public sealed class GpsTelemetryService
{
    private readonly NativeGpsService gps;
    private readonly MobileApiClient api;
    private readonly MobileSessionStore sessions;

    private const int MaxQueued = 720;
    private static readonly TimeSpan MovingInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan StandingInterval = TimeSpan.FromSeconds(60);
    private readonly string _queueRoot = Path.Combine(FileSystem.AppDataDirectory, "gps-queue");
    private string? _queuePath;
    private readonly object _sync = new();
    private List<GpsPositionRequest> _queue = [];
    private Guid? _vehicleId;
    private Guid? _tripId;
    private DateTimeOffset _lastQueuedAt = DateTimeOffset.MinValue;
    private Location? _lastQueuedLocation;
    private int _flushing;

    public string StatusText { get; private set; } = "GPS telemetrija nije aktivna.";
    public event EventHandler? StatusChanged;

    public GpsTelemetryService(NativeGpsService gps, MobileApiClient api, MobileSessionStore sessions)
    {
        this.gps = gps;
        this.api = api;
        this.sessions = sessions;
        gps.LocationChanged += OnLocationChanged;
        Connectivity.Current.ConnectivityChanged += (_, args) =>
        {
            if (args.NetworkAccess == NetworkAccess.Internet) _ = FlushAsync();
        };
    }

    public async Task<Guid?> StartFromDriverPortalAsync(CancellationToken token = default)
    {
        try
        {
            var session = await sessions.GetAsync();
            if (session is null) return null;
            _queuePath = Path.Combine(_queueRoot, $"{session.User.Id:N}.json");
            lock (_sync) _queue = LoadQueue(_queuePath);
            var portal = await api.GetDriverPortalAsync(token);
            var trip = portal?.Trip;
            var vehicleId = trip?.VehicleId ?? portal?.Driver?.CurrentVehicleId;
            var running = trip?.Status is "Active" or "Paused";
            await SetTripAsync(vehicleId, trip?.Id, running);
            _ = FlushAsync();
            return portal?.Driver?.Id;
        }
        catch (Exception ex)
        {
            StatusText = $"GPS telemetrija: {ex.Message}";
            StatusChanged?.Invoke(this, EventArgs.Empty);
            return null;
        }
    }

    public async Task SetTripAsync(Guid? vehicleId, Guid? tripId, bool running)
    {
        _vehicleId = vehicleId;
        _tripId = tripId;
        if (running && vehicleId is not null)
        {
            var started = await gps.StartAsync();
            StatusText = started ? "GPS lokacija se prikuplja za aktivnu turu." : "GPS dozvola nije odobrena.";
            _ = FlushAsync();
        }
        else
        {
            // Do not keep attributing new GPS fixes to a completed or unassigned trip.
            // The native GPS listener may still be needed by foreground navigation.
            _vehicleId = null;
            _tripId = null;
            StatusText = "Nema aktivne ture · GPS telemetrija je pauzirana.";
            _ = FlushAsync(); // Upload positions already queued for the previous active trip.
        }
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Stop(bool clearQueue = false)
    {
        _vehicleId = null;
        _tripId = null;
        if (clearQueue)
        {
            lock (_sync)
            {
                _queue.Clear();
                SaveQueue();
                _queuePath = null;
            }
        }
        StatusText = "GPS telemetrija je zaustavljena.";
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnLocationChanged(object? sender, Location location)
    {
        if (_vehicleId is not { } vehicleId) return;
        var now = DateTimeOffset.UtcNow;
        var speed = location.Speed is { } mps and >= 0 ? mps * 3.6 : (double?)null;
        var moved = _lastQueuedLocation is null ? double.MaxValue :
            Location.CalculateDistance(_lastQueuedLocation, location, DistanceUnits.Kilometers) * 1000;
        var interval = speed is > 3 || moved > 100 ? MovingInterval : StandingInterval;
        if (now - _lastQueuedAt < interval) return;
        _lastQueuedAt = now;
        _lastQueuedLocation = location;
        var position = new GpsPositionRequest(vehicleId, _tripId, location.Latitude, location.Longitude,
            location.Accuracy, speed, location.Course is >= 0 ? location.Course : null,
            location.Timestamp == default ? now : location.Timestamp);
        lock (_sync)
        {
            _queue.Add(position);
            if (_queue.Count > MaxQueued) _queue.RemoveRange(0, _queue.Count - MaxQueued);
            SaveQueue();
        }
        _ = FlushAsync();
    }

    public async Task FlushAsync()
    {
        if (Interlocked.Exchange(ref _flushing, 1) == 1) return;
        try
        {
            while (true)
            {
                GpsPositionRequest? next;
                lock (_sync)
                {
                    if (_queuePath is null) break;
                    next = _queue.FirstOrDefault();
                }
                if (next is null) break;
                try
                {
                    await api.SendGpsPositionAsync(next, CancellationToken.None);
                    lock (_sync) { _queue.Remove(next); SaveQueue(); }
                    StatusText = _queue.Count == 0 ? "GPS lokacija je sinhronizovana." : $"GPS pozicije na čekanju: {_queue.Count}";
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
                {
                    StatusText = $"Bez veze · GPS pozicije na čekanju: {_queue.Count}";
                    break;
                }
            }
        }
        finally
        {
            Interlocked.Exchange(ref _flushing, 0);
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static List<GpsPositionRequest> LoadQueue(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<List<GpsPositionRequest>>(File.ReadAllText(path)) ?? [] : []; }
        catch (Exception) { return []; }
    }

    private void SaveQueue()
    {
        if (_queuePath is null) return;
        Directory.CreateDirectory(_queueRoot);
        var temp = _queuePath + ".part";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(_queue));
            File.Move(temp, _queuePath, true);
        }
        catch (Exception)
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception) { }
        }
    }
}

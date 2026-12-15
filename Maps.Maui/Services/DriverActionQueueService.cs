using System.Text.Json;
using Maps.Maui.Services;
using Microsoft.Maui.Networking;
using Microsoft.Maui.Storage;

namespace Maps.Maui.Services;

public sealed record PendingDriverStopAction(Guid StopId, bool Arrive, DateTimeOffset At);

/// <summary>Queues stop arrival/completion timestamps while offline and replays them in order.</summary>
public sealed class DriverActionQueueService
{
    private readonly MobileApiClient _api;
    private readonly string _path = Path.Combine(FileSystem.AppDataDirectory, "pending-driver-actions.json");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public DriverActionQueueService(MobileApiClient api)
    {
        _api = api;
        Connectivity.Current.ConnectivityChanged += (_, args) =>
        {
            if (args.NetworkAccess == NetworkAccess.Internet) _ = SyncAsync();
        };
    }

    public int PendingCount => Load().Count;

    public async Task<bool> SubmitStopActionAsync(Guid stopId, bool arrive, CancellationToken token = default)
    {
        var action = new PendingDriverStopAction(stopId, arrive, DateTimeOffset.UtcNow);
        try
        {
            await _api.UpdateStopAsync(stopId, arrive, action.At, token);
            return true;
        }
        catch (HttpRequestException ex) when (ex.StatusCode is null ||
            ex.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden ||
            (ex.StatusCode is { } status && (int)status >= 500))
        {
            await EnqueueAsync(action, token);
            return false;
        }
        catch (TaskCanceledException) when (!token.IsCancellationRequested)
        {
            await EnqueueAsync(action, token);
            return false;
        }
    }

    public async Task<int> SyncAsync(CancellationToken token = default)
    {
        await _gate.WaitAsync(token);
        try
        {
            var actions = Load();
            var sent = 0;
            while (actions.Count > 0)
            {
                var action = actions[0];
                try
                {
                    await _api.UpdateStopAsync(action.StopId, action.Arrive, action.At, token);
                    actions.RemoveAt(0);
                    Save(actions);
                    sent++;
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
                {
                    break;
                }
            }
            return sent;
        }
        finally { _gate.Release(); }
    }

    private async Task EnqueueAsync(PendingDriverStopAction action, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            var actions = Load();
            actions.Add(action);
            Save(actions);
        }
        finally { _gate.Release(); }
    }

    private List<PendingDriverStopAction> Load()
    {
        try { return File.Exists(_path) ? JsonSerializer.Deserialize<List<PendingDriverStopAction>>(File.ReadAllText(_path), Options) ?? [] : []; }
        catch (JsonException) { return []; }
    }

    private void Save(List<PendingDriverStopAction> actions)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".part";
        File.WriteAllText(temp, JsonSerializer.Serialize(actions, Options));
        File.Move(temp, _path, true);
    }
}

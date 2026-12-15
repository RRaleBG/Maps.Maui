using System.Text.Json;
using Maps.Maui.Models;
using Microsoft.Maui.Networking;
using Microsoft.Maui.Storage;

namespace Maps.Maui.Services;

public sealed record PendingDriverStopAction(Guid StopId, bool Arrive, DateTimeOffset At);

/// <summary>Per-account stop-action queue with original timestamps and ordered replay.</summary>
public sealed class DriverActionQueueService
{
    private readonly MobileApiClient _api;
    private readonly MobileSessionStore _sessions;
    private readonly string _root = Path.Combine(FileSystem.AppDataDirectory, "pending-driver-actions");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public DriverActionQueueService(MobileApiClient api, MobileSessionStore sessions)
    {
        _api = api;
        _sessions = sessions;
        Connectivity.Current.ConnectivityChanged += (_, args) =>
        {
            if (args.NetworkAccess == NetworkAccess.Internet) _ = SyncIfSignedInAsync();
        };
    }

    public async Task<int> GetPendingCountAsync(CancellationToken token = default)
    {
        var path = await GetAccountPathAsync(token);
        return Load(path).Count;
    }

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

    private async Task SyncIfSignedInAsync()
    {
        try { await SyncAsync(); }
        catch (InvalidOperationException) { }
        catch (HttpRequestException) { }
    }

    public async Task<int> SyncAsync(CancellationToken token = default)
    {
        var path = await GetAccountPathAsync(token);
        await _gate.WaitAsync(token);
        try
        {
            var actions = Load(path);
            var sent = 0;
            while (actions.Count > 0)
            {
                var action = actions[0];
                try
                {
                    await _api.UpdateStopAsync(action.StopId, action.Arrive, action.At, token);
                    actions.RemoveAt(0);
                    Save(path, actions);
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
        var path = await GetAccountPathAsync(token);
        await _gate.WaitAsync(token);
        try
        {
            var actions = Load(path);
            actions.Add(action);
            Save(path, actions);
        }
        finally { _gate.Release(); }
    }

    private async Task<string> GetAccountPathAsync(CancellationToken token)
    {
        var session = await _sessions.GetAsync();
        if (session is null) throw new InvalidOperationException("Prijavite se da biste pristupili redu radnji vozača.");
        token.ThrowIfCancellationRequested();
        return Path.Combine(_root, session.User.Id.ToString("N") + ".json");
    }

    private static List<PendingDriverStopAction> Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<List<PendingDriverStopAction>>(File.ReadAllText(path), Options) ?? [] : []; }
        catch (JsonException) { return []; }
    }

    private static void Save(string path, List<PendingDriverStopAction> actions)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".part";
        File.WriteAllText(temp, JsonSerializer.Serialize(actions, Options));
        File.Move(temp, path, true);
    }
}

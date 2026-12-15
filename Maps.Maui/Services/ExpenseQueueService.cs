using System.Text.Json;
using Maps.Maui.Models;
using Microsoft.Maui.Networking;
using Microsoft.Maui.Storage;

namespace Maps.Maui.Services;

/// <summary>Persists driver expenses locally when the network is unavailable and retries on reconnect.</summary>
public sealed class ExpenseQueueService
{
    private readonly MobileApiClient _api;
    private readonly string _folder = Path.Combine(FileSystem.AppDataDirectory, "pending-expenses");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public ExpenseQueueService(MobileApiClient api)
    {
        _api = api;
        Connectivity.Current.ConnectivityChanged += (_, args) =>
        {
            if (args.NetworkAccess == NetworkAccess.Internet) _ = SyncAsync();
        };
    }

    public int PendingCount => Directory.Exists(_folder) ? Directory.GetFiles(_folder, "*.json").Length : 0;

    public IReadOnlyList<DriverExpenseDraft> GetPendingDrafts()
    {
        if (!Directory.Exists(_folder)) return [];
        var drafts = new List<DriverExpenseDraft>();
        foreach (var path in Directory.GetFiles(_folder, "*.json"))
        {
            try
            {
                var draft = JsonSerializer.Deserialize<DriverExpenseDraft>(File.ReadAllText(path), Options);
                if (draft is not null) drafts.Add(draft);
            }
            catch (Exception ex) when (ex is IOException or JsonException) { }
        }
        return drafts.OrderByDescending(x => x.IncurredAt).ToArray();
    }

    public async Task<bool> SubmitAsync(DriverExpenseDraft draft, CancellationToken token = default)
    {
        draft = draft with { ClientId = draft.ClientId ?? Guid.NewGuid() };
        try
        {
            await _api.AddTripCostAsync(draft, token);
            return true;
        }
        catch (HttpRequestException ex) when (ex.StatusCode is null || (ex.StatusCode is { } status && (int)status >= 500))
        {
            await QueueAsync(draft, token);
            return false;
        }
        catch (TaskCanceledException) when (!token.IsCancellationRequested)
        {
            await QueueAsync(draft, token);
            return false;
        }
    }

    public async Task<int> SyncAsync(CancellationToken token = default)
    {
        await _gate.WaitAsync(token);
        try
        {
            if (!Directory.Exists(_folder)) return 0;
            var sent = 0;
            foreach (var path in Directory.GetFiles(_folder, "*.json").OrderBy(x => x, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                DriverExpenseDraft? draft;
                try { draft = JsonSerializer.Deserialize<DriverExpenseDraft>(await File.ReadAllTextAsync(path, token), Options); }
                catch (JsonException) { continue; }
                if (draft is null) continue;
                try
                {
                    await _api.AddTripCostAsync(draft, token);
                    File.Delete(path);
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

    private async Task QueueAsync(DriverExpenseDraft draft, CancellationToken token)
    {
        Directory.CreateDirectory(_folder);
        var id = draft.ClientId ?? Guid.NewGuid();
        var stable = draft with { ClientId = id };
        var path = Path.Combine(_folder, $"{id:N}.json");
        var temp = path + ".part";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(stable, Options), token);
        File.Move(temp, path, true);
    }
}

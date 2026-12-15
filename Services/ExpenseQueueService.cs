using System.Text.Json;
using Maps.Maui.Models;
using Microsoft.Maui.Networking;
using Microsoft.Maui.Storage;

namespace Maps.Maui.Services;

/// <summary>Per-account offline expense queue; queued receipts are never replayed under another account.</summary>
public sealed class ExpenseQueueService
{
    private readonly MobileApiClient _api;
    private readonly MobileSessionStore _sessions;
    private readonly string _root = Path.Combine(FileSystem.AppDataDirectory, "pending-expenses");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public ExpenseQueueService(MobileApiClient api, MobileSessionStore sessions)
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
        var folder = await GetAccountFolderAsync(token);
        return Directory.Exists(folder) ? Directory.GetFiles(folder, "*.json").Length : 0;
    }

    public async Task<IReadOnlyList<DriverExpenseDraft>> GetPendingDraftsAsync(CancellationToken token = default)
    {
        var folder = await GetAccountFolderAsync(token);
        if (!Directory.Exists(folder)) return [];
        var drafts = new List<DriverExpenseDraft>();
        foreach (var path in Directory.GetFiles(folder, "*.json"))
        {
            try
            {
                var draft = JsonSerializer.Deserialize<DriverExpenseDraft>(await File.ReadAllTextAsync(path, token), Options);
                if (draft is not null) drafts.Add(draft);
            }
            catch (Exception ex) when (ex is IOException or JsonException) { }
        }
        return drafts.OrderByDescending(x => x.IncurredAt).ToArray();
    }

    public async Task<bool> SubmitAsync(DriverExpenseDraft draft, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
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

    private async Task SyncIfSignedInAsync()
    {
        try { await SyncAsync(); }
        catch (InvalidOperationException) { }
        catch (HttpRequestException) { }
    }

    public async Task<int> SyncAsync(CancellationToken token = default)
    {
        var folder = await GetAccountFolderAsync(token);
        await _gate.WaitAsync(token);
        try
        {
            if (!Directory.Exists(folder)) return 0;
            var sent = 0;
            foreach (var path in Directory.GetFiles(folder, "*.json").OrderBy(x => x, StringComparer.Ordinal))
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
        var folder = await GetAccountFolderAsync(token);
        Directory.CreateDirectory(folder);
        var id = draft.ClientId ?? Guid.NewGuid();
        var stable = draft with { ClientId = id };
        var path = Path.Combine(folder, $"{id:N}.json");
        var temp = path + ".part";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(stable, Options), token);
        File.Move(temp, path, true);
    }

    private async Task<string> GetAccountFolderAsync(CancellationToken token)
    {
        var session = await _sessions.GetAsync();
        if (session is null) throw new InvalidOperationException("Prijavite se da biste pristupili redu troškova.");
        token.ThrowIfCancellationRequested();
        return Path.Combine(_root, session.User.Id.ToString("N"));
    }
}

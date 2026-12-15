using Microsoft.Maui.Storage;
using System.Text.Json;
using Maps.Maui.Models;

namespace Maps.Maui.Services;

public sealed class MobileSessionStore
{
    private const string Key = "promap-cargo-native-session-v1";
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public async Task SaveAsync(MobileLoginResponse session)
        => await SecureStorage.Default.SetAsync(Key, JsonSerializer.Serialize(session, Options));

    public async Task<MobileLoginResponse?> GetAsync()
    {
        var json = await SecureStorage.Default.GetAsync(Key);
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<MobileLoginResponse>(json, Options); }
        catch (JsonException) { await ClearAsync(); return null; }
    }

    public Task ClearAsync()
    {
        SecureStorage.Default.Remove(Key);
        return Task.CompletedTask;
    }
}

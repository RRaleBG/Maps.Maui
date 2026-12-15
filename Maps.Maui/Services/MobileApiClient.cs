using System.Net.Http.Headers;
using System.Text.Json;
using System.Net.Http.Json;
using Maps.Maui.Models;

namespace Maps.Maui.Services;

public sealed class MobileApiClient(MobileServerEndpointService endpoints, MobileSessionStore sessions)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    { PropertyNameCaseInsensitive = true };
    private readonly MobileAuthClient _auth = new(endpoints);

    public async Task<T?> GetAsync<T>(string path, CancellationToken cancellationToken = default)
    {
        var session = await GetValidSessionAsync(cancellationToken);
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        using var response = await client.GetAsync(endpoints.CreateUri(path), cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(ReadError(body, response.ReasonPhrase), null, response.StatusCode);
        return JsonSerializer.Deserialize<T>(body, Options);
    }

    private async Task<Maps.Maui.Models.MobileLoginResponse> GetValidSessionAsync(CancellationToken token)
    {
        var session = await sessions.GetAsync() ?? throw new InvalidOperationException("Niste prijavljeni.");
        if (session.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1)) return session;
        if (string.IsNullOrWhiteSpace(session.RefreshToken))
            throw new InvalidOperationException("Sesija je istekla. Prijavite se ponovo.");
        try
        {
            var renewed = await _auth.RefreshAsync(session.RefreshToken, token);
            await sessions.SaveAsync(renewed);
            return renewed;
        }
        catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.BadRequest)
        {
            await sessions.ClearAsync();
            throw new InvalidOperationException("Sesija je istekla. Prijavite se ponovo.", ex);
        }
        catch (HttpRequestException)
        {
            return session; // Keep the cached session during a temporary network outage.
        }
        catch (TaskCanceledException) when (!token.IsCancellationRequested)
        {
            return session;
        }
    }

    public Task<DashboardSummary?> GetDashboardAsync(CancellationToken token = default)
        => GetAsync<DashboardSummary>("api/business/dashboard", token);

    public Task<DriverPortalSummary?> GetDriverPortalAsync(CancellationToken token = default)
        => GetAsync<DriverPortalSummary>("api/driver/portal", token);

    public async Task SendGpsPositionAsync(GpsPositionRequest position, CancellationToken token = default)
    {
        var session = await GetValidSessionAsync(token);
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        using var response = await client.PostAsJsonAsync(endpoints.CreateUri("api/navigation/gps"), position, Options, token);
        var body = await response.Content.ReadAsStringAsync(token);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(ReadError(body, response.ReasonPhrase), null, response.StatusCode);
    }

    public Task<JsonElement?> GetTripsAsync(CancellationToken token = default)
        => GetElementAsync("api/business/trips", token);

    public Task<JsonElement?> GetChatAsync(CancellationToken token = default)
        => GetElementAsync("api/chat/me", token);

    public Task<JsonElement?> SendChatAsync(string message, CancellationToken token = default)
        => PostElementAsync("api/chat/me", new { text = message }, token);

    public async Task MarkChatReadAsync(CancellationToken token = default)
    {
        await PostElementAsync("api/chat/me/read", new { }, token);
    }

    public Task<JsonElement?> GetOrdersAsync(CancellationToken token = default)
        => GetElementAsync("api/business/orders", token);

    private async Task<JsonElement?> GetElementAsync(string path, CancellationToken token)
    {
        var result = await GetAsync<JsonElement>(path, token);
        return result;
    }

    private async Task<JsonElement?> PostElementAsync<T>(string path, T payload, CancellationToken token)
    {
        var session = await GetValidSessionAsync(token);
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        using var response = await client.PostAsJsonAsync(endpoints.CreateUri(path), payload, Options, token);
        var body = await response.Content.ReadAsStringAsync(token);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(ReadError(body, response.ReasonPhrase), null, response.StatusCode);
        if (string.IsNullOrWhiteSpace(body)) return null;
        try { return JsonSerializer.Deserialize<JsonElement>(body, Options); }
        catch (JsonException) { return null; }
    }

    private static string ReadError(string body, string? fallback)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            foreach (var key in new[] { "message", "detail", "title" })
                if (json.RootElement.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String)
                    return value.GetString() ?? fallback ?? "Zahtev nije uspeo.";
        }
        catch (JsonException) { }
        return string.IsNullOrWhiteSpace(body) ? fallback ?? "Zahtev nije uspeo." : body[..Math.Min(body.Length, 240)];
    }
}

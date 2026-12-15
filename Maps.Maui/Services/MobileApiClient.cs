using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Maps.Maui.Services;

public sealed class MobileApiClient(MobileServerEndpointService endpoints, MobileSessionStore sessions)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    { PropertyNameCaseInsensitive = true };

    public async Task<T?> GetAsync<T>(string path, CancellationToken cancellationToken = default)
    {
        var session = await sessions.GetAsync();
        if (session is null) throw new InvalidOperationException("Niste prijavljeni.");
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        using var response = await client.GetAsync(endpoints.CreateUri(path), cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(ReadError(body, response.ReasonPhrase), null, response.StatusCode);
        return JsonSerializer.Deserialize<T>(body, Options);
    }

    public Task<JsonElement?> GetDashboardAsync(CancellationToken token = default)
        => GetElementAsync("api/business/dashboard", token);

    public Task<JsonElement?> GetTripsAsync(CancellationToken token = default)
        => GetElementAsync("api/business/trips", token);

    public Task<JsonElement?> GetOrdersAsync(CancellationToken token = default)
        => GetElementAsync("api/business/orders", token);

    private async Task<JsonElement?> GetElementAsync(string path, CancellationToken token)
    {
        var result = await GetAsync<JsonElement>(path, token);
        return result;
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

using System.Net.Http.Json;
using System.Text.Json;
using Maps.Maui.Models;

namespace Maps.Maui.Services;

public sealed class MobileAuthClient(MobileServerEndpointService endpoints)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    { PropertyNameCaseInsensitive = true };

    public Task<MobileLoginResponse> LoginAsync(string email, string password, CancellationToken token = default)
        => PostAsync("api/mobile-auth/login", new MobileLoginRequest(email.Trim(), password), token);

    public Task<MobileLoginResponse> RefreshAsync(string refreshToken, CancellationToken token = default)
        => PostAsync("api/mobile-auth/refresh", new MobileRefreshTokenRequest(refreshToken), token);

    private async Task<MobileLoginResponse> PostAsync<T>(string path, T payload, CancellationToken token)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        using var response = await http.PostAsJsonAsync(endpoints.CreateUri(path), payload, Options, token);
        var body = await response.Content.ReadAsStringAsync(token);
        if (!response.IsSuccessStatusCode)
        {
            var message = body;
            try
            {
                using var json = JsonDocument.Parse(body);
                foreach (var key in new[] { "message", "detail", "title" })
                    if (json.RootElement.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String)
                    { message = value.GetString() ?? body; break; }
            }
            catch (JsonException) { }
            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                message = "Sesija je istekla ili su podaci za prijavu neispravni.";
            throw new HttpRequestException(string.IsNullOrWhiteSpace(message) ? "Zahtev za autentifikaciju nije uspeo." : message,
                null, response.StatusCode);
        }

        return JsonSerializer.Deserialize<MobileLoginResponse>(body, Options)
            ?? throw new InvalidDataException("Server nije vratio podatke o sesiji.");
    }
}

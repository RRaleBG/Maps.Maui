using System.Net.Http.Json;
using System.Text.Json;
using Maps.Maui.Models;

namespace Maps.Maui.Services;

public sealed class MobileAuthClient(MobileServerEndpointService endpoints)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<MobileLoginResponse> LoginAsync(string email, string password, CancellationToken cancellationToken = default)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        using var response = await client.PostAsJsonAsync(
            endpoints.CreateUri("api/mobile-auth/login"),
            new MobileLoginRequest(email.Trim(), password), Options, cancellationToken);

        var payload = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var message = payload;
            try
            {
                using var json = JsonDocument.Parse(payload);
                foreach (var key in new[] { "message", "detail", "title" })
                    if (json.RootElement.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String)
                    { message = value.GetString() ?? payload; break; }
            }
            catch (JsonException) { }
            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                message = "Pogrešna e-pošta ili lozinka.";
            throw new HttpRequestException(string.IsNullOrWhiteSpace(message) ? "Prijava nije uspela." : message,
                null, response.StatusCode);
        }

        return JsonSerializer.Deserialize<MobileLoginResponse>(payload, Options)
            ?? throw new InvalidDataException("Server nije vratio podatke o prijavi.");
    }
}

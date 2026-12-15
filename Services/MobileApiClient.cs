using System.Net.Http.Headers;
using System.Text.Json;
using System.Net.Http.Json;
using Maps.Maui.Models;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Storage;

namespace Maps.Maui.Services;

public sealed class MobileApiClient(MobileServerEndpointService endpoints, MobileSessionStore sessions)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    { PropertyNameCaseInsensitive = true };
    private readonly MobileAuthClient _auth = new(endpoints);
    // Refresh tokens are single-use/rotating on the server. Serialize refreshes across
    // API and SignalR clients, then re-read secure storage after acquiring the gate.
    private static readonly SemaphoreSlim RefreshGate = new(1, 1);

    public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default)
        => (await GetValidSessionAsync(cancellationToken)).AccessToken;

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

        await RefreshGate.WaitAsync(token);
        try
        {
            // Another request (or SignalR reconnect) may have refreshed the token while
            // this request was waiting. Never submit an already-rotated refresh token.
            session = await sessions.GetAsync() ?? throw new InvalidOperationException("Niste prijavljeni.");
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
        finally
        {
            RefreshGate.Release();
        }
    }

    public async Task<TruckBanCalendar?> GetTruckBansAsync(CancellationToken token = default)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        return await client.GetFromJsonAsync<TruckBanCalendar>(endpoints.CreateUri("api/truck-bans"), Options, token);
    }

    public Task<DashboardSummary?> GetDashboardAsync(CancellationToken token = default)
        => GetAsync<DashboardSummary>("api/business/dashboard", token);

    public Task<DriverPortal?> GetDriverPortalAsync(CancellationToken token = default)
        => GetAsync<DriverPortal>("api/driver/portal", token);

    public Task<JsonElement?> GetDriverHistoryAsync(CancellationToken token = default)
        => GetElementAsync("api/driver/history", token);

    public Task<DriverTripHistory?> GetDriverHistoryDetailsAsync(CancellationToken token = default)
        => GetAsync<DriverTripHistory>("api/driver/history", token);

    public Task<DriverProfile?> GetDriverProfileAsync(CancellationToken token = default)
        => GetAsync<DriverProfile>("api/driver/profile", token);

    public Task<List<DriverMessage>?> GetDriverMessagesAsync(CancellationToken token = default)
        => GetAsync<List<DriverMessage>>("api/driver/messages", token);

    public Task<DriverProfile?> GetDriverProfileDetailsAsync(CancellationToken token = default)
        => GetAsync<DriverProfile>("api/driver/profile", token);

    public Task<EesDriverReport?> GetMyEesAsync(CancellationToken token = default)
        => GetAsync<EesDriverReport>("api/ees/me", token);

    public async Task<IReadOnlyList<EesDriverSummary>> GetEesDriversAsync(CancellationToken token = default)
        => await GetAsync<List<EesDriverSummary>>("api/ees/drivers", token) ?? [];

    public async Task AddMyEesStayAsync(DateOnly enteredOn, DateOnly? exitedOn, string? note, CancellationToken token = default)
        => await PostElementAsync("api/ees/me/stays", new { enteredOn, exitedOn, note }, token);

    public Task<JsonElement?> UpdateStopAsync(Guid stopId, bool arrive, DateTimeOffset? at = null, CancellationToken token = default)
        => PostElementAsync($"api/driver/stops/{stopId:D}/{(arrive ? "arrive" : "complete")}",
            new { at = at ?? DateTimeOffset.UtcNow }, token);

    public async Task SendDeliveryProofAsync(Guid stopId, IReadOnlyList<byte[]> photos, string? recipientName,
        DateTimeOffset at, CancellationToken token = default)
    {
        var session = await GetValidSessionAsync(token);
        using var content = new MultipartFormDataContent();
        for (var i = 0; i < photos.Count; i++)
        {
            var photo = new ByteArrayContent(photos[i]);
            photo.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
            content.Add(photo, "Photos", $"dokaz-{i + 1}.jpg");
        }
        if (!string.IsNullOrWhiteSpace(recipientName))
            content.Add(new StringContent(recipientName.Trim()), "RecipientName");
        content.Add(new StringContent(at.ToString("O")), "At");
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        using var response = await client.PostAsync(endpoints.CreateUri($"api/driver/stops/{stopId:D}/proof"), content, token);
        var body = await response.Content.ReadAsStringAsync(token);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(ReadError(body, response.ReasonPhrase), null, response.StatusCode);
    }

    public Task<JsonElement?> ToggleTripPauseAsync(CancellationToken token = default)
        => PostElementAsync("api/driver/pause", new { }, token);

    public Task<JsonElement?> StartTripAsync(Guid tripId, CancellationToken token = default)
        => PostElementAsync($"api/driver/trips/{tripId:D}/start", new { }, token);

    public Task<JsonElement?> ReportIncidentAsync(string message, string severity, CancellationToken token = default)
        => PostElementAsync("api/driver/incident", new { message, severity }, token);

    public Task<JsonElement?> AcceptDispatchedRouteAsync(Guid dispatchId, CancellationToken token = default)
        => PostElementAsync($"api/driver/routes/{dispatchId:D}/accept", new { }, token);

    public Task<JsonElement?> RejectDispatchedRouteAsync(Guid dispatchId, string? reason, CancellationToken token = default)
        => PostElementAsync($"api/driver/routes/{dispatchId:D}/reject", new { reason }, token);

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

    public async Task AddTripCostAsync(DriverExpenseDraft draft, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var session = await GetValidSessionAsync(token);
        using var content = new MultipartFormDataContent();
        content.Add(new StringContent(draft.Category), "Category");
        if (draft.TripId is { } tripId) content.Add(new StringContent(tripId.ToString()), "TripId");
        content.Add(new StringContent(draft.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture)), "Amount");
        content.Add(new StringContent(draft.IncurredAt.ToString("O")), "IncurredAt");
        if (!string.IsNullOrWhiteSpace(draft.Location)) content.Add(new StringContent(draft.Location), "Location");
        if (!string.IsNullOrWhiteSpace(draft.CountryCode)) content.Add(new StringContent(draft.CountryCode), "CountryCode");
        if (!string.IsNullOrWhiteSpace(draft.PaymentMethod)) content.Add(new StringContent(draft.PaymentMethod), "PaymentMethod");
        if (!string.IsNullOrWhiteSpace(draft.CardLabel)) content.Add(new StringContent(draft.CardLabel), "CardLabel");
        if (draft.Quantity is { } quantity) content.Add(new StringContent(quantity.ToString(System.Globalization.CultureInfo.InvariantCulture)), "Quantity");
        if (draft.UnitPrice is { } unitPrice) content.Add(new StringContent(unitPrice.ToString(System.Globalization.CultureInfo.InvariantCulture)), "UnitPrice");
        if (draft.OdometerKm is { } odometer) content.Add(new StringContent(odometer.ToString(System.Globalization.CultureInfo.InvariantCulture)), "OdometerKm");
        if (draft.VehicleId is { } vehicleId) content.Add(new StringContent(vehicleId.ToString()), "VehicleId");
        if (!string.IsNullOrWhiteSpace(draft.Notes)) content.Add(new StringContent(draft.Notes), "Notes");
        content.Add(new StringContent(draft.Currency), "Currency");
        content.Add(new StringContent((draft.ClientId ?? Guid.NewGuid()).ToString()), "ClientId");
        if (draft.ReceiptBytes is { Length: > 0 } bytes)
        {
            var receipt = new ByteArrayContent(bytes);
            if (!string.IsNullOrWhiteSpace(draft.ReceiptContentType))
                receipt.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(draft.ReceiptContentType);
            content.Add(receipt, "Receipt", draft.ReceiptFileName ?? "receipt.bin");
        }

        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        using var response = await client.PostAsync(endpoints.CreateUri("api/finance/costs"), content, token);
        var body = await response.Content.ReadAsStringAsync(token);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(ReadError(body, response.ReasonPhrase), null, response.StatusCode);
    }

    public Task<JsonElement?> GetTripsAsync(CancellationToken token = default)
        => GetElementAsync("api/business/trips", token);

    public Task<List<MessageContact>?> GetMessageContactsAsync(CancellationToken token = default)
        => GetAsync<List<MessageContact>>("api/messages/contacts", token);

    public Task<List<DirectMessage>?> GetDirectConversationAsync(Guid otherUserId, CancellationToken token = default)
        => GetAsync<List<DirectMessage>>($"api/messages/{otherUserId:D}", token);

    public async Task<DirectMessage?> SendDirectAsync(Guid recipientUserId, string text, CancellationToken token = default)
    {
        var result = await PostElementAsync($"api/messages/{recipientUserId:D}", new { text }, token);
        return result?.Deserialize<DirectMessage>(Options);
    }

    public Task<JsonElement?> MarkDirectReadAsync(Guid otherUserId, CancellationToken token = default)
        => PostElementAsync($"api/messages/{otherUserId:D}/read", new { }, token);

    public async Task<DirectMessage?> SendDirectFileAsync(Guid recipientUserId, string fileName,
        string contentType, byte[] bytes, string? text = null, CancellationToken token = default)
    {
        var session = await GetValidSessionAsync(token);
        using var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        content.Add(file, "file", fileName);
        if (!string.IsNullOrWhiteSpace(text)) content.Add(new StringContent(text), "text");
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        using var response = await client.PostAsync(endpoints.CreateUri($"api/messages/{recipientUserId:D}/file"), content, token);
        var body = await response.Content.ReadAsStringAsync(token);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(ReadError(body, response.ReasonPhrase), null, response.StatusCode);
        return JsonSerializer.Deserialize<DirectMessage>(body, Options);
    }

    public async Task<(byte[] Bytes, string ContentType)> DownloadDirectAttachmentAsync(Guid messageId, CancellationToken token = default)
    {
        var session = await GetValidSessionAsync(token);
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        using var response = await client.GetAsync(endpoints.CreateUri($"api/messages/attachments/{messageId:D}?download=true"),
            HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        var bytes = await response.Content.ReadAsByteArrayAsync(token);
        return (bytes, response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream");
    }

    public Task<JsonElement?> GetChatAsync(CancellationToken token = default)
        => GetElementAsync("api/chat/me", token);

    public Task<JsonElement?> SendChatAsync(string message, CancellationToken token = default)
        => PostElementAsync("api/chat/me", new { text = message }, token);

    public Task<JsonElement?> GetChatThreadsAsync(CancellationToken token = default)
        => GetElementAsync("api/chat/threads", token);

    public Task<JsonElement?> GetDriverConversationAsync(Guid driverId, CancellationToken token = default)
        => GetElementAsync($"api/chat/drivers/{driverId:D}", token);

    public Task<JsonElement?> SendToDriverAsync(Guid driverId, string message, CancellationToken token = default)
        => PostElementAsync($"api/chat/drivers/{driverId:D}", new { text = message }, token);

    public Task MarkDriverChatReadAsync(Guid driverId, CancellationToken token = default)
        => PostElementAsync($"api/chat/drivers/{driverId:D}/read", new { }, token);

    public async Task MarkChatReadAsync(CancellationToken token = default)
    {
        await PostElementAsync("api/chat/me/read", new { }, token);
    }

    public Task<JsonElement?> GetOrdersAsync(CancellationToken token = default)
        => GetElementAsync("api/business/orders", token);

    public Task<List<JsonElement>?> GetBusinessDriversAsync(CancellationToken token = default)
        => GetAsync<List<JsonElement>>("api/business/drivers", token);

    public Task<List<JsonElement>?> GetBusinessVehiclesAsync(CancellationToken token = default)
        => GetAsync<List<JsonElement>>("api/business/vehicles", token);

    public Task<JsonElement?> CreateTransportOrderAsync(object request, CancellationToken token = default)
        => PostElementAsync("api/business/orders", request, token);

    public async Task OpenStoredFileAsync(Guid fileId, string title, CancellationToken token = default)
    {
        var session = await GetValidSessionAsync(token);
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        using var response = await client.GetAsync(endpoints.CreateUri($"api/files/{fileId:D}"), token);
        var body = await response.Content.ReadAsByteArrayAsync(token);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(ReadError(System.Text.Encoding.UTF8.GetString(body), response.ReasonPhrase), null, response.StatusCode);
        var contentType = response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";
        var extension = contentType switch
        {
            "application/pdf" => ".pdf",
            "image/png" => ".png",
            "image/jpeg" => ".jpg",
            _ => ".bin"
        };
        var path = Path.Combine(FileSystem.CacheDirectory, $"promap-file-{fileId:N}{extension}");
        await File.WriteAllBytesAsync(path, body, token);
        await Launcher.Default.OpenAsync(new OpenFileRequest(title, new ReadOnlyFile(path, contentType)));
    }


    public Task<List<JsonElement>?> GetOperationsCostsAsync(CancellationToken token = default)
        => GetAsync<List<JsonElement>>("api/operations/costs", token);

    public Task<JsonElement?> GetAdminUsersAsync(CancellationToken token = default)
        => GetElementAsync("api/admin/users", token);

    public Task UpdateCostStatusAsync(Guid costId, string status, CancellationToken token = default)
        => PostElementAsync($"api/finance/costs/{costId:D}/status", new { status }, token);

    public Task ToggleUserActiveAsync(Guid userId, CancellationToken token = default)
        => PostElementAsync($"api/admin/users/{userId:D}/active", new { }, token);

    public Task ToggleUserLockAsync(Guid userId, CancellationToken token = default)
        => PostElementAsync($"api/admin/users/{userId:D}/lock", new { }, token);

    public Task SetUserRoleAsync(Guid userId, string role, bool assign, CancellationToken token = default)
        => PostElementAsync($"api/admin/users/{userId:D}/roles", new { role, assign }, token);

    public async Task PutJsonAsync(string path, object payload, CancellationToken token = default)
    {
        var session = await GetValidSessionAsync(token);
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        using var response = await client.PutAsJsonAsync(endpoints.CreateUri(path), payload, Options, token);
        var body = await response.Content.ReadAsStringAsync(token);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(ReadError(body, response.ReasonPhrase), null, response.StatusCode);
    }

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

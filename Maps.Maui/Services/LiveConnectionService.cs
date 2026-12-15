using Microsoft.AspNetCore.SignalR.Client;
using System.Text.Json;
using Maps.Maui.Models;

namespace Maps.Maui.Services;

/// <summary>SignalR connection to the NavigationHub used by the ProMap Cargo mobile client.</summary>
public sealed class LiveConnectionService(MobileServerEndpointService endpoints, MobileSessionStore sessions)
{
    private HubConnection? _connection;
    private readonly MobileAuthClient _auth = new(endpoints);
    private Guid? _driverId;
    private bool _joinCompany;
    public event EventHandler<string>? NotificationReceived;
    public event Action<DirectMessage>? DirectMessageReceived;
    public event Action<DirectMessagesRead>? DirectMessagesRead;
    public HubConnectionState State => _connection?.State ?? HubConnectionState.Disconnected;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_connection is { State: HubConnectionState.Connected or HubConnectionState.Connecting }) return;
        await StopAsync();
        _connection = new HubConnectionBuilder()
            .WithUrl(endpoints.CreateUri("hubs/navigation-telemetry"), options =>
                options.AccessTokenProvider = GetAccessTokenAsync)
            .WithAutomaticReconnect(new[]
                { TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30) })
            .Build();
        _connection.Reconnected += async _ => await JoinGroupsAsync();

        _connection.On<JsonElement>("userMessage", message =>
        {
            try
            {
                var direct = message.Deserialize<DirectMessage>();
                if (direct is not null) DirectMessageReceived?.Invoke(direct);
            }
            catch (JsonException) { }
            NotificationReceived?.Invoke(this, ReadMessage(message));
        });
        _connection.On<JsonElement>("userMessagesRead", message =>
        {
            try
            {
                var read = message.Deserialize<DirectMessagesRead>();
                if (read is not null) DirectMessagesRead?.Invoke(read);
            }
            catch (JsonException) { }
        });
        _connection.On<JsonElement>("chatMessage", message => NotificationReceived?.Invoke(this, ReadMessage(message)));
        await _connection.StartAsync(cancellationToken);
    }

    private async Task<string?> GetAccessTokenAsync()
    {
        var session = await sessions.GetAsync();
        if (session is null) return null;
        if (session.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1)) return session.AccessToken;
        if (string.IsNullOrWhiteSpace(session.RefreshToken)) return session.AccessToken;
        try
        {
            var renewed = await _auth.RefreshAsync(session.RefreshToken);
            await sessions.SaveAsync(renewed);
            return renewed.AccessToken;
        }
        catch (Exception) { return session.AccessToken; }
    }

    public async Task JoinDriverAsync(Guid driverId)
    {
        _driverId = driverId;
        _joinCompany = false;
        await JoinGroupsAsync();
    }

    public async Task JoinCompanyAsync()
    {
        _driverId = null;
        _joinCompany = true;
        await JoinGroupsAsync();
    }

    private async Task JoinGroupsAsync()
    {
        if (_connection?.State != HubConnectionState.Connected) return;
        if (_joinCompany) await _connection.InvokeAsync("JoinCompany");
        else if (_driverId is { } driverId) await _connection.InvokeAsync("JoinDriver", driverId);
    }

    private static string ReadMessage(JsonElement message)
    {
        foreach (var key in new[] { "text", "message", "preview" })
            if (message.ValueKind == JsonValueKind.Object &&
                message.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String)
                return value.GetString() ?? "Nova poruka";
        return "Primljena je nova poruka.";
    }

    public async Task StopAsync()
    {
        if (_connection is null) return;
        var old = _connection;
        _connection = null;
        _driverId = null;
        _joinCompany = false;
        await old.DisposeAsync();
    }
}

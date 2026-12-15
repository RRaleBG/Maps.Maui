using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Maui.Networking;
using System.Text.Json;
using Maps.Maui.Models;

namespace Maps.Maui.Services;

/// <summary>SignalR connection to the NavigationHub used by the ProMap Cargo native mobile client.</summary>
public sealed class LiveConnectionService
{
    private readonly MobileServerEndpointService _endpoints;
    private readonly MobileSessionStore _sessions;
    private readonly MobileAuthClient _auth;
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private HubConnection? _connection;
    private Guid? _driverId;
    private bool _joinCompany;

    public event EventHandler<string>? NotificationReceived;
    public event Action<DirectMessage>? DirectMessageReceived;
    public event Action<DirectMessagesRead>? DirectMessagesRead;
    public HubConnectionState State => _connection?.State ?? HubConnectionState.Disconnected;

    public LiveConnectionService(MobileServerEndpointService endpoints, MobileSessionStore sessions)
    {
        _endpoints = endpoints;
        _sessions = sessions;
        _auth = new MobileAuthClient(endpoints);
        Connectivity.Current.ConnectivityChanged += (_, args) =>
        {
            if (args.NetworkAccess == NetworkAccess.Internet)
                _ = EnsureConnectedAsync();
        };
    }

    private async Task EnsureConnectedAsync()
    {
        if (State is HubConnectionState.Connected or HubConnectionState.Connecting) return;
        if (await _sessions.GetAsync() is null) return;
        try
        {
            await StartAsync();
            await JoinGroupsAsync();
        }
        catch (Exception) { }
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _startGate.WaitAsync(cancellationToken);
        try
        {
            if (_connection is { State: HubConnectionState.Connected or HubConnectionState.Connecting })
                return;

            await DisposeConnectionAsync();
            var connection = new HubConnectionBuilder()
                .WithUrl(_endpoints.CreateUri("hubs/navigation-telemetry"), options =>
                    options.AccessTokenProvider = GetAccessTokenAsync)
                .WithAutomaticReconnect(new[]
                    { TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30) })
                .Build();

            _connection = connection;
            connection.Reconnected += async _ => await JoinGroupsAsync();
            connection.On<JsonElement>("userMessage", message =>
            {
                try
                {
                    var direct = message.Deserialize<DirectMessage>();
                    if (direct is not null) DirectMessageReceived?.Invoke(direct);
                }
                catch (JsonException) { }
                NotificationReceived?.Invoke(this, ReadMessage(message));
            });
            connection.On<JsonElement>("userMessagesRead", message =>
            {
                try
                {
                    var read = message.Deserialize<DirectMessagesRead>();
                    if (read is not null) DirectMessagesRead?.Invoke(read);
                }
                catch (JsonException) { }
            });
            connection.On<JsonElement>("chatMessage", message =>
                NotificationReceived?.Invoke(this, ReadMessage(message)));

            await connection.StartAsync(cancellationToken);
        }
        finally { _startGate.Release(); }
    }

    private async Task<string?> GetAccessTokenAsync()
    {
        var session = await _sessions.GetAsync();
        if (session is null) return null;
        if (session.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1)) return session.AccessToken;
        if (string.IsNullOrWhiteSpace(session.RefreshToken)) return session.AccessToken;
        try
        {
            var renewed = await _auth.RefreshAsync(session.RefreshToken);
            await _sessions.SaveAsync(renewed);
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
        await _startGate.WaitAsync();
        try
        {
            await DisposeConnectionAsync();
            _driverId = null;
            _joinCompany = false;
        }
        finally { _startGate.Release(); }
    }

    private async Task DisposeConnectionAsync()
    {
        if (_connection is null) return;
        var old = _connection;
        _connection = null;
        await old.DisposeAsync();
    }
}

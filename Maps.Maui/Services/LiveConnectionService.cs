using Microsoft.AspNetCore.SignalR.Client;

namespace Maps.Maui.Services;

/// <summary>SignalR connection to the same NavigationHub used by ProMap Cargo mobile.</summary>
public sealed class LiveConnectionService(MobileServerEndpointService endpoints, MobileSessionStore sessions)
{
    private HubConnection? _connection;
    public event EventHandler<string>? NotificationReceived;
    public HubConnectionState State => _connection?.State ?? HubConnectionState.Disconnected;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_connection is { State: HubConnectionState.Connected or HubConnectionState.Connecting }) return;
        await StopAsync();
        _connection = new HubConnectionBuilder()
            .WithUrl(endpoints.CreateUri("hubs/navigation-telemetry"), options =>
                options.AccessTokenProvider = async () => (await sessions.GetAsync())?.AccessToken)
            .WithAutomaticReconnect(new[]
                { TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30) })
            .Build();

        _connection.On<string>("notification", message => NotificationReceived?.Invoke(this, message));
        _connection.On<string>("chatMessage", message => NotificationReceived?.Invoke(this, message));
        await _connection.StartAsync(cancellationToken);
    }

    public async Task StopAsync()
    {
        if (_connection is null) return;
        var old = _connection;
        _connection = null;
        await old.DisposeAsync();
    }
}

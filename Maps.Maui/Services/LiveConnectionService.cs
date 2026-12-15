using Microsoft.AspNetCore.SignalR.Client;
using System.Text.Json;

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

        _connection.On<JsonElement>("userMessage", message => NotificationReceived?.Invoke(this, ReadMessage(message)));
        _connection.On<JsonElement>("chatMessage", message => NotificationReceived?.Invoke(this, ReadMessage(message)));
        await _connection.StartAsync(cancellationToken);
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
        await old.DisposeAsync();
    }
}

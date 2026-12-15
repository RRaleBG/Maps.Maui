using Microsoft.Maui.ApplicationModel;
using System.Text.Json;
using Maps.Maui.Services;

namespace Maps.Maui.Views;

/// <summary>Native driver-to-dispatch conversation backed by /api/chat/me.</summary>
public sealed class DispatchChatPage : ContentPage
{
    private readonly MobileApiClient _api;
    private readonly LiveConnectionService _live;
    private readonly bool _dispatchMode;
    private Guid? _selectedDriverId;
    private readonly VerticalStackLayout _messages = new() { Spacing = 8, Padding = new Thickness(12) };
    private readonly Entry _composer = new() { Placeholder = "Napišite poruku…", TextColor = Color.FromArgb("#F0FDF4"), PlaceholderColor = Color.FromArgb("#789B90") };
    private readonly Label _status = new() { TextColor = Color.FromArgb("#A7C8BE"), FontSize = 11 };

    public DispatchChatPage(MobileApiClient api, LiveConnectionService live, bool dispatchMode = false)
    {
        _api = api;
        _live = live;
        _dispatchMode = dispatchMode;
        Title = "Poruke · Dispečer";
        BackgroundColor = Color.FromArgb("#061B17");

        var refresh = new Button { Text = "Osveži", BackgroundColor = Color.FromArgb("#16483B"), TextColor = Color.FromArgb("#D1FAE5") };
        refresh.Clicked += async (_, _) => await LoadAsync();
        var send = new Button { Text = "Pošalji", BackgroundColor = Color.FromArgb("#10B981"), TextColor = Color.FromArgb("#03251C"), FontAttributes = FontAttributes.Bold };
        send.Clicked += async (_, _) => await SendAsync();

        var composer = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            ColumnSpacing = 8,
            Padding = new Thickness(12),
            Children = { _composer, send }
        };
        Grid.SetColumn(send, 1);

        var layout = new Grid
        {
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto) },
            Children =
            {
                new HorizontalStackLayout { Children = { new Label { Text = "Razgovor sa dispečerom", TextColor = Color.FromArgb("#F0FDF4"), FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center }, refresh } },
                new ScrollView { Content = _messages },
                new VerticalStackLayout { Children = { _status, composer }, Spacing = 4 }
            }
        };
        Grid.SetRow(layout.Children[1], 1);
        Grid.SetRow(layout.Children[2], 2);
        Content = layout;
        ToolbarItems.Add(new ToolbarItem("Osveži", null, async () => await LoadAsync()));
        if (_dispatchMode)
            ToolbarItems.Add(new ToolbarItem("Razgovori", null, async () => { _selectedDriverId = null; await LoadThreadsAsync(); }));
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _live.NotificationReceived += OnLiveMessage;
        await LoadAsync();
    }

    protected override void OnDisappearing()
    {
        _live.NotificationReceived -= OnLiveMessage;
        base.OnDisappearing();
    }

    private void OnLiveMessage(object? sender, string message)
        => MainThread.BeginInvokeOnMainThread(async () => await LoadAsync());

    private async Task LoadAsync()
    {
        if (_dispatchMode && _selectedDriverId is null)
        {
            await LoadThreadsAsync();
            return;
        }
        try
        {
            _status.Text = "Učitavanje poruka…";
            var result = _dispatchMode
                ? await _api.GetDriverConversationAsync(_selectedDriverId!.Value)
                : await _api.GetChatAsync();
            _messages.Children.Clear();
            var array = result is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty("messages", out var list)
                ? list : result ?? default;
            if (array.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in array.EnumerateArray())
                {
                    var text = item.TryGetProperty("text", out var body) ? body.GetString() : null;
                    var sender = item.TryGetProperty("senderName", out var name) ? name.GetString() : "Poruka";
                    var when = item.TryGetProperty("createdAt", out var date) && date.TryGetDateTimeOffset(out var at)
                        ? at.ToLocalTime().ToString("dd.MM. HH:mm") : string.Empty;
                    var bubble = new Border
                    {
                        BackgroundColor = Color.FromArgb("#102D26"),
                        Stroke = Color.FromArgb("#31594D"),
                        Padding = 12,
                        Content = new VerticalStackLayout
                        {
                            Spacing = 4,
                            Children =
                            {
                                new Label { Text = sender ?? "Poruka", FontAttributes = FontAttributes.Bold, FontSize = 12, TextColor = Color.FromArgb("#5EEAD4") },
                                new Label { Text = text ?? string.Empty, FontSize = 15, TextColor = Color.FromArgb("#F0FDF4") },
                                new Label { Text = when, FontSize = 10, TextColor = Color.FromArgb("#789B90"), HorizontalTextAlignment = TextAlignment.End }
                            }
                        }
                    };
                    _messages.Children.Add(bubble);
                }
            }
            if (_dispatchMode) await _api.MarkDriverChatReadAsync(_selectedDriverId!.Value);
            else await _api.MarkChatReadAsync();
            _status.Text = $"{_messages.Children.Count} poruka";
        }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    private async Task LoadThreadsAsync()
    {
        try
        {
            _status.Text = "Učitavanje razgovora…";
            _messages.Children.Clear();
            var result = await _api.GetChatThreadsAsync();
            if (result is { ValueKind: JsonValueKind.Array })
            {
                foreach (var thread in result.Value.EnumerateArray())
                {
                    if (!thread.TryGetProperty("driverId", out var idValue) || !Guid.TryParse(idValue.GetString(), out var driverId))
                        continue;
                    var name = thread.TryGetProperty("driverName", out var n) ? n.GetString() ?? "Vozač" : "Vozač";
                    var last = thread.TryGetProperty("lastText", out var t) ? t.GetString() ?? "Nema poruka" : "Nema poruka";
                    var unread = thread.TryGetProperty("unread", out var u) && u.ValueKind == JsonValueKind.Number ? u.GetInt32() : 0;
                    var button = new Button
                    {
                        Text = $"{name}{(unread > 0 ? $" · nepročitano {unread}" : string.Empty)}\n{last}",
                        BackgroundColor = Color.FromArgb("#102D26"),
                        TextColor = Color.FromArgb("#F0FDF4"),
                        BorderColor = Color.FromArgb("#31594D"),
                        BorderWidth = 1,
                        CornerRadius = 12,
                        HorizontalTextAlignment = TextAlignment.Start
                    };
                    button.Clicked += async (_, _) =>
                    {
                        _selectedDriverId = driverId;
                        Title = $"Dispečer · {name}";
                        await LoadAsync();
                    };
                    _messages.Children.Add(button);
                }
            }
            _status.Text = $"{_messages.Children.Count} razgovora";
        }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    private async Task SendAsync()
    {
        var text = _composer.Text?.Trim();
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            _composer.IsEnabled = false;
            if (_dispatchMode)
            {
                if (_selectedDriverId is null) throw new InvalidOperationException("Izaberite razgovor sa vozačem.");
                await _api.SendToDriverAsync(_selectedDriverId.Value, text);
            }
            else await _api.SendChatAsync(text);
            _composer.Text = string.Empty;
            await LoadAsync();
        }
        catch (Exception ex) { _status.Text = ex.Message; }
        finally { _composer.IsEnabled = true; }
    }
}

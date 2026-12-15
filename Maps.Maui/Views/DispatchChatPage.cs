using Microsoft.Maui.ApplicationModel;
using System.Text.Json;
using Maps.Maui.Services;

namespace Maps.Maui.Views;

/// <summary>Native driver-to-dispatch conversation backed by /api/chat/me.</summary>
public sealed class DispatchChatPage : ContentPage
{
    private readonly MobileApiClient _api;
    private readonly LiveConnectionService _live;
    private readonly VerticalStackLayout _messages = new() { Spacing = 8, Padding = new Thickness(12) };
    private readonly Entry _composer = new() { Placeholder = "Napišite poruku…", TextColor = Color.FromArgb("#F0FDF4"), PlaceholderColor = Color.FromArgb("#789B90") };
    private readonly Label _status = new() { TextColor = Color.FromArgb("#A7C8BE"), FontSize = 11 };

    public DispatchChatPage(MobileApiClient api, LiveConnectionService live)
    {
        _api = api;
        _live = live;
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
        try
        {
            _status.Text = "Učitavanje poruka…";
            var result = await _api.GetChatAsync();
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
            await _api.MarkChatReadAsync();
            _status.Text = $"{_messages.Children.Count} poruka";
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
            await _api.SendChatAsync(text);
            _composer.Text = string.Empty;
            await LoadAsync();
        }
        catch (Exception ex) { _status.Text = ex.Message; }
        finally { _composer.IsEnabled = true; }
    }
}

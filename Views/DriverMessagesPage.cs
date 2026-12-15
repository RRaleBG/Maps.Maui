using Maps.Maui.Models;
using Maps.Maui.Services;

namespace Maps.Maui.Views;

/// <summary>Driver alerts, incidents and dispatch route messages.</summary>
public sealed class DriverMessagesPage : ContentPage
{
    private readonly MobileApiClient _api;
    private readonly VerticalStackLayout _content = new() { Padding = 16, Spacing = 10 };
    private readonly Label _status = new() { TextColor = Color.FromArgb("#A7C8BE"), FontSize = 12 };

    public DriverMessagesPage(MobileApiClient api)
    {
        _api = api;
        Title = "Obaveštenja";
        BackgroundColor = Color.FromArgb("#061B17");
        ToolbarItems.Add(new ToolbarItem("Osveži", null, async () => await LoadAsync()));
        ToolbarItems.Add(new ToolbarItem("Zatvori", null, async () => await Navigation.PopModalAsync()));
        Content = new ScrollView { Content = _content };
    }

    protected override async void OnAppearing() { base.OnAppearing(); await LoadAsync(); }

    private async Task LoadAsync()
    {
        _content.Children.Clear();
        _content.Children.Add(_status);
        _status.Text = "Učitavanje obaveštenja…";
        try
        {
            var messages = await _api.GetDriverMessagesAsync() ?? [];
            foreach (var message in messages.OrderByDescending(x => x.CreatedAt))
            {
                var color = message.Severity?.ToLowerInvariant() switch
                {
                    "critical" or "high" => Color.FromArgb("#FCA5A5"),
                    "medium" => Color.FromArgb("#FDE68A"),
                    _ => Color.FromArgb("#5EEAD4")
                };
                var stack = new VerticalStackLayout { Spacing = 5 };
                stack.Children.Add(new Label { Text = $"{Kind(message.Kind)} · {message.CreatedAt.ToLocalTime():dd.MM.yyyy HH:mm}", TextColor = color, FontSize = 11, FontAttributes = FontAttributes.Bold });
                if (!string.IsNullOrWhiteSpace(message.TripNumber))
                    stack.Children.Add(new Label { Text = $"Tura {message.TripNumber}", TextColor = Color.FromArgb("#A7C8BE"), FontSize = 11 });
                stack.Children.Add(new Label { Text = message.Text, TextColor = Color.FromArgb("#F0FDF4"), FontSize = 14, LineBreakMode = LineBreakMode.WordWrap });
                if (!string.IsNullOrWhiteSpace(message.Status))
                    stack.Children.Add(new Label { Text = $"Status: {message.Status}", TextColor = Color.FromArgb("#A7C8BE"), FontSize = 10 });
                _content.Children.Add(new Border { BackgroundColor = Color.FromArgb("#102D26"), Stroke = Color.FromArgb("#31594D"), Padding = 12, Content = stack });
            }
            if (messages.Count == 0)
                _content.Children.Add(new Label { Text = "Nemate novih obaveštenja.", TextColor = Color.FromArgb("#A7C8BE") });
            _status.Text = $"{messages.Count} obaveštenja · {DateTime.Now:HH:mm}";
        }
        catch (Exception ex) { _status.Text = $"Obaveštenja nisu dostupna: {ex.Message}"; }
    }

    private static string Kind(string value) => value switch
    {
        "Route" => "Nova ruta od dispečera",
        "Incident" => "Prijava incidenta",
        "Alert" => "Upozorenje",
        _ => value
    };
}

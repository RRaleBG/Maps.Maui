using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Devices;
using Microsoft.Maui.Storage;
using Maps.Maui.Services;

namespace Maps.Maui.Views;

/// <summary>Native app settings: server endpoint, connectivity check and local navigation preferences.</summary>
public sealed class SettingsPage : ContentPage
{
    private readonly MobileServerEndpointService _endpoints;
    private readonly Entry _server = new() { Keyboard = Keyboard.Url, TextColor = Color.FromArgb("#F0FDF4"), PlaceholderColor = Color.FromArgb("#789B90"), BackgroundColor = Color.FromArgb("#102D26") };
    private readonly Switch _voice = new() { OnColor = Color.FromArgb("#10B981") };
    private readonly Switch _follow = new() { OnColor = Color.FromArgb("#10B981") };
    private readonly Label _status = new() { TextColor = Color.FromArgb("#A7C8BE"), FontSize = 12 };

    public SettingsPage(MobileServerEndpointService endpoints)
    {
        _endpoints = endpoints;
        Title = "Podešavanja";
        BackgroundColor = Color.FromArgb("#061B17");
        _server.Text = endpoints.BaseUrl;
        _voice.IsToggled = Preferences.Default.Get("promap_voice_guidance", true);
        _follow.IsToggled = Preferences.Default.Get("promap_follow_gps", true);
        _voice.Toggled += (_, e) => Preferences.Default.Set("promap_voice_guidance", e.Value);
        _follow.Toggled += (_, e) => Preferences.Default.Set("promap_follow_gps", e.Value);

        var layout = new VerticalStackLayout { Padding = 16, Spacing = 12 };
        layout.Children.Add(Heading("SERVER API"));
        layout.Children.Add(_server);
        layout.Children.Add(MakeButton("Sačuvaj adresu servera", SaveServerAsync));
        layout.Children.Add(MakeButton("Testiraj vezu", TestServerAsync));
        layout.Children.Add(_status);
        layout.Children.Add(Heading("NAVIGACIJA"));
        layout.Children.Add(SettingRow("Glasovna uputstva", _voice));
        layout.Children.Add(SettingRow("Prati vozilo na mapi", _follow));
        layout.Children.Add(Heading("APLIKACIJA"));
        layout.Children.Add(new Label
        {
            Text = $"ProMap Cargo {AppInfo.Current.VersionString} ({AppInfo.Current.BuildString})\n{DeviceInfo.Current.Manufacturer} {DeviceInfo.Current.Model} · {DeviceInfo.Current.Platform} {DeviceInfo.Current.VersionString}",
            TextColor = Color.FromArgb("#A7C8BE"), FontSize = 12
        });
        Content = new ScrollView { Content = layout };
        ToolbarItems.Add(new ToolbarItem("Zatvori", null, async () => await Navigation.PopModalAsync()));
    }

    private Task SaveServerAsync()
    {
        try
        {
            _endpoints.BaseUrl = _server.Text ?? string.Empty;
            _server.Text = _endpoints.BaseUrl;
            _status.Text = "Adresa servera je sačuvana na uređaju.";
        }
        catch (Exception ex) { _status.Text = ex.Message; }
        return Task.CompletedTask;
    }

    private async Task TestServerAsync()
    {
        try
        {
            try
            {
                _endpoints.BaseUrl = _server.Text ?? string.Empty;
                _server.Text = _endpoints.BaseUrl;
            }
            catch (Exception ex)
            {
                _status.Text = ex.Message;
                return;
            }
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
            var watch = System.Diagnostics.Stopwatch.StartNew();
            using var response = await client.GetAsync(_endpoints.CreateUri("api/map-packages"));
            _status.Text = response.IsSuccessStatusCode
                ? $"Server odgovara ({watch.ElapsedMilliseconds} ms)."
                : $"Server je odgovorio: HTTP {(int)response.StatusCode} {response.ReasonPhrase}";
        }
        catch (Exception ex) { _status.Text = $"Server nije dostupan: {ex.Message}"; }
    }

    private static Label Heading(string text) => new()
    {
        Text = text, TextColor = Color.FromArgb("#5EEAD4"), FontSize = 11,
        CharacterSpacing = 1.3, FontAttributes = FontAttributes.Bold,
        Margin = new Thickness(0, 8, 0, 0)
    };

    private static View SettingRow(string title, Switch toggle)
    {
        var row = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }, Padding = new Thickness(12, 4), BackgroundColor = Color.FromArgb("#102D26") };
        row.Children.Add(new Label { Text = title, TextColor = Color.FromArgb("#F0FDF4"), VerticalTextAlignment = TextAlignment.Center });
        row.Children.Add(toggle);
        Grid.SetColumn(toggle, 1);
        return row;
    }

    private static Button MakeButton(string title, Func<Task> action)
    {
        var button = new Button { Text = title, BackgroundColor = Color.FromArgb("#16483B"), TextColor = Color.FromArgb("#D1FAE5") };
        button.Clicked += async (_, _) => await action();
        return button;
    }
}

using System.Globalization;
using Maps.Maui.Models;
using Maps.Maui.Services;

namespace Maps.Maui.Views;

/// <summary>Driver trip history with completed-trip totals and earnings by currency.</summary>
public sealed class DriverHistoryPage : ContentPage
{
    private readonly MobileApiClient _api;
    private readonly VerticalStackLayout _content = new() { Padding = 16, Spacing = 10 };
    private readonly Label _status = new() { TextColor = Color.FromArgb("#A7C8BE"), FontSize = 12 };

    public DriverHistoryPage(MobileApiClient api)
    {
        _api = api;
        Title = "Istorija vožnji";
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
        _status.Text = "Učitavanje istorije…";
        try
        {
            var history = await _api.GetDriverHistoryDetailsAsync();
            if (history is null) throw new InvalidDataException("Server nije vratio istoriju.");
            AddCard("ZAVRŠENE TURE", history.Trips.ToString(CultureInfo.GetCultureInfo("sr-Latn-RS")));
            AddHeader("ZARADA");
            foreach (var earning in history.Earnings ?? [])
                AddCard(earning.Currency, $"{earning.Total:N2} · prosek {earning.Average:N2} · {earning.Trips} tura");
            AddHeader("TRENUTNE I PRETHODNE TURE");
            if (history.Items is not { Count: > 0 }) AddCard("Nema podataka", "Ture će se pojaviti nakon sinhronizacije.");
            foreach (var trip in history.Items ?? [])
            {
                var route = string.Join(" → ", new[] { trip.LoadingPlace, trip.UnloadingPlace }.Where(x => !string.IsNullOrWhiteSpace(x)));
                var period = $"{trip.StartedAt?.ToLocalTime().ToString("dd.MM.yyyy") ?? "—"} – {trip.CompletedAt?.ToLocalTime().ToString("dd.MM.yyyy") ?? (trip.InProgress ? "u toku" : "—")}";
                var detail = $"{period}\n{route}\n{string.Join(", ", trip.Countries ?? [])}" +
                    (trip.Earning is { } earning ? $"\nZarada: {earning:N2} {trip.Currency ?? "EUR"}" : string.Empty);
                AddCard(trip.TripNumber ?? trip.OrderNumber ?? "Tura", detail);
            }
            _status.Text = $"Osveženo {DateTime.Now:HH:mm}";
        }
        catch (Exception ex) { _status.Text = $"Istorija nije dostupna: {ex.Message}"; }
    }

    private void AddHeader(string title) => _content.Children.Add(new Label { Text = title, TextColor = Color.FromArgb("#5EEAD4"), FontSize = 11, CharacterSpacing = 1.2, FontAttributes = FontAttributes.Bold });
    private void AddCard(string title, string detail)
    {
        var stack = new VerticalStackLayout { Spacing = 4 };
        stack.Children.Add(new Label { Text = title, TextColor = Color.FromArgb("#5EEAD4"), FontSize = 12, FontAttributes = FontAttributes.Bold });
        stack.Children.Add(new Label { Text = detail, TextColor = Color.FromArgb("#F0FDF4"), FontSize = 13 });
        _content.Children.Add(new Border { BackgroundColor = Color.FromArgb("#102D26"), Stroke = Color.FromArgb("#31594D"), Padding = 12, Content = stack });
    }
}

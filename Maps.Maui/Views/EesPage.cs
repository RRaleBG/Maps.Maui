using System.Globalization;
using Maps.Maui.Models;
using Maps.Maui.Services;

namespace Maps.Maui.Views;

/// <summary>Native EES / Schengen 90-180 day overview for a driver or dispatch.</summary>
public sealed class EesPage : ContentPage
{
    private readonly MobileApiClient _api;
    private readonly bool _fleetMode;
    private readonly VerticalStackLayout _content = new() { Padding = 16, Spacing = 12 };
    private readonly Label _status = new() { TextColor = Color.FromArgb("#A7C8BE"), FontSize = 12 };

    public EesPage(MobileApiClient api, bool fleetMode)
    {
        _api = api;
        _fleetMode = fleetMode;
        Title = "EES · Šengen 90/180";
        BackgroundColor = Color.FromArgb("#061B17");
        var refresh = new Button { Text = "Osveži", BackgroundColor = Color.FromArgb("#16483B"), TextColor = Color.FromArgb("#D1FAE5") };
        refresh.Clicked += async (_, _) => await LoadAsync();
        _content.Children.Add(refresh);
        _content.Children.Add(_status);
        Content = new ScrollView { Content = _content };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _content.Children.Clear();
        _content.Children.Add(_status);
        _status.Text = "Učitavanje EES podataka…";
        try
        {
            if (_fleetMode)
            {
                var drivers = await _api.GetEesDriversAsync();
                foreach (var driver in drivers.OrderByDescending(x => x.Score).ThenBy(x => x.DriverName))
                {
                    var level = Level(driver.Level);
                    AddCard(driver.DriverName,
                        $"{driver.UsedDays}/90 dana iskorišćeno · preostalo {driver.RemainingDays} · skor {driver.Score}/100\n" +
                        (driver.InSchengenNow ? "Trenutno u Šengenu" : "Trenutno van Šengena") +
                        (driver.CanStayUntil is { } until ? $" · može ostati do {Format(until)}" : string.Empty),
                        level.Color);
                }
                _status.Text = $"Vozači: {drivers.Count} · osveženo {DateTime.Now:HH:mm}";
                return;
            }

            var report = await _api.GetMyEesAsync();
            if (report is null) throw new InvalidDataException("Server nije vratio EES izveštaj.");
            var status = report.Status;
            var level = Level(status.Level);
            AddCard(report.DriverName, $"{level.Label} · skor {status.Score}/100", level.Color);
            AddCard("Dani u Šengenu", $"{status.UsedDays} / 90 iskorišćeno\nPreostalo: {status.RemainingDays} dana",
                status.RemainingDays <= 0 ? Color.FromArgb("#FCA5A5") : Color.FromArgb("#5EEAD4"));
            AddCard("Trenutni status", status.InSchengenNow
                ? $"Nalazite se u Šengenu ({report.CurrentCountry ?? "država nije poznata"})."
                : $"Van Šengena{(report.CurrentCountry is { } country ? $" ({country})" : string.Empty)}.",
                Color.FromArgb("#A7C8BE"));
            AddCard("Dozvoljeni boravak", status.CanStayUntil is { } canStay
                ? $"Ako ostanete u Šengenu, dozvoljeni boravak traje do {Format(canStay)}."
                : "Danas nije moguć novi boravak u Šengenu.", Color.FromArgb("#A7C8BE"));
            if (status.NextEntryPossibleOn is { } next)
                AddCard("Sledeći ulazak", $"Ponovni ulazak moguć od {Format(next)}.", Color.FromArgb("#5EEAD4"));
            AddCard("Pokretni period 180 dana", $"{Format(status.WindowStart)} – {Format(status.Today)}\nDržave: {string.Join(", ", report.Countries)}",
                Color.FromArgb("#A7C8BE"));
            AddCard("Oslobađanje dana", status.FreesUp.Count == 0
                ? "U narednih 30 dana ne oslobađa se nijedan dan."
                : string.Join("\n", status.FreesUp.Take(8).Select(x => $"{Format(x.Date)} · preostalo {x.RemainingThatDay} dana")),
                Color.FromArgb("#A7C8BE"));

            AddHeader("EVIDENTIRANI BORAVCI");
            if (status.Periods.Count == 0) AddText("Nema evidentiranih perioda.");
            foreach (var period in status.Periods.OrderByDescending(x => x.From))
                AddText($"{Format(period.From)} – {Format(period.To)} · {period.Days} dana");
            AddHeader("RUČNO UNESENI BORAVCI");
            foreach (var stay in report.ManualStays.OrderByDescending(x => x.EnteredOn))
                AddText($"{Format(stay.EnteredOn)} – {(stay.ExitedOn is { } exit ? Format(exit) : "još traje")} · {stay.Note}");
            var add = new Button { Text = "Dodaj boravak", BackgroundColor = Color.FromArgb("#10B981"), TextColor = Color.FromArgb("#03251C") };
            add.Clicked += async (_, _) => await AddStayAsync();
            _content.Children.Add(add);
            _status.Text = $"Ažurirano {DateTime.Now:HH:mm} · proverite evidenciju graničnih prelazaka.";
        }
        catch (Exception ex)
        {
            _status.Text = $"EES nije dostupan: {ex.Message}";
        }
    }

    private async Task AddStayAsync()
    {
        var entered = await DisplayPromptAsync("Novi boravak", "Datum ulaska (yyyy-MM-dd):", "Dalje", "Otkaži", "2026-12-01", 10);
        if (string.IsNullOrWhiteSpace(entered)) return;
        if (!DateOnly.TryParseExact(entered, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var enteredOn))
        {
            await DisplayAlert("EES", "Datum ulaska mora biti u formatu yyyy-MM-dd.", "U redu");
            return;
        }
        var stillInside = await DisplayActionSheet("Da li ste još u Šengenu?", "Otkaži", null, "Da", "Ne");
        if (stillInside == "Otkaži" || string.IsNullOrWhiteSpace(stillInside)) return;
        DateOnly? exitedOn = null;
        if (stillInside == "Ne")
        {
            var exited = await DisplayPromptAsync("Novi boravak", "Datum izlaska (yyyy-MM-dd):", "Sačuvaj", "Otkaži", "2026-12-05", 10);
            if (string.IsNullOrWhiteSpace(exited)) return;
            if (!DateOnly.TryParseExact(exited, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) || parsed < enteredOn)
            {
                await DisplayAlert("EES", "Datum izlaska nije ispravan ili je pre datuma ulaska.", "U redu");
                return;
            }
            exitedOn = parsed;
        }
        var note = await DisplayPromptAsync("Napomena", "Granični prelaz ili dodatni detalji:", "Sačuvaj", "Preskoči", "Napomena", 240);
        try
        {
            await _api.AddMyEesStayAsync(enteredOn, exitedOn, note);
            await DisplayAlert("EES", "Boravak je evidentiran.", "U redu");
            await LoadAsync();
        }
        catch (Exception ex) { await DisplayAlert("EES", ex.Message, "Zatvori"); }
    }

    private void AddCard(string title, string detail, Color accent)
    {
        var stack = new VerticalStackLayout { Spacing = 5 };
        stack.Children.Add(new Label { Text = title.ToUpperInvariant(), FontSize = 10, CharacterSpacing = 1.2, TextColor = accent, FontAttributes = FontAttributes.Bold });
        stack.Children.Add(new Label { Text = detail, FontSize = 14, TextColor = Color.FromArgb("#F0FDF4"), LineBreakMode = LineBreakMode.WordWrap });
        _content.Children.Add(new Border { BackgroundColor = Color.FromArgb("#102D26"), Stroke = Color.FromArgb("#31594D"), Padding = 12, Content = stack });
    }

    private void AddHeader(string text)
        => _content.Children.Add(new Label { Text = text, FontSize = 11, CharacterSpacing = 1.2, TextColor = Color.FromArgb("#5EEAD4"), FontAttributes = FontAttributes.Bold });

    private void AddText(string text)
        => _content.Children.Add(new Label { Text = text, TextColor = Color.FromArgb("#D1FAE5"), FontSize = 13 });

    private static (string Label, Color Color) Level(string? value) => value switch
    {
        "Overstay" or "Critical" => ("PREKORAČENJE / KRITIČNO", Color.FromArgb("#FCA5A5")),
        "Warning" => ("PAŽNJA", Color.FromArgb("#FDE68A")),
        _ => ("U REDU", Color.FromArgb("#5EEAD4"))
    };

    private static string Format(DateOnly date) => date.ToString("dd.MM.yyyy.", CultureInfo.GetCultureInfo("sr-Latn-RS"));
}

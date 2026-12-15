using System.Globalization;
using Maps.Maui.Models;
using Maps.Maui.Services;

namespace Maps.Maui.Views;

/// <summary>Native driver identity, vehicle and document-expiry overview.</summary>
public sealed class DriverProfilePage : ContentPage
{
    private readonly MobileApiClient _api;
    private readonly VerticalStackLayout _content = new() { Padding = 16, Spacing = 12 };
    private readonly Label _status = new() { TextColor = Color.FromArgb("#A7C8BE"), FontSize = 12 };

    public DriverProfilePage(MobileApiClient api)
    {
        _api = api;
        Title = "Profil vozača";
        BackgroundColor = Color.FromArgb("#061B17");
        ToolbarItems.Add(new ToolbarItem("Osveži", null, async () => await LoadAsync()));
        ToolbarItems.Add(new ToolbarItem("Zatvori", null, async () => await Navigation.PopModalAsync()));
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
        _status.Text = "Učitavanje profila…";
        try
        {
            var profile = await _api.GetDriverProfileDetailsAsync();
            if (profile is null) throw new InvalidDataException("Server nije vratio profil.");
            AddCard(profile.FullName, string.Join(" · ", new[]
            {
                profile.EmployeeNumber is { Length: > 0 } number ? $"Br. {number}" : null,
                DriverStatus(profile.Status), profile.Phone, profile.Email
            }.Where(x => !string.IsNullOrWhiteSpace(x))));
            AddCard("RADNI UČINAK", $"Ukupno završenih tura: {profile.CompletedTrips}\nOvaj mesec: {profile.CompletedTripsThisMonth}" +
                (profile.HireDate is { } hire ? $"\nZaposlen od: {Format(hire)}" : string.Empty));
            if (profile.Vehicle is { } vehicle)
                AddCard("DODELJENO VOZILO", $"{vehicle.Registration} · {vehicle.Make} {vehicle.Model}\n" +
                    $"{vehicle.GrossWeightTons:0.#} t · visina {vehicle.HeightMeters:0.00} m · širina {vehicle.WidthMeters:0.00} m · dužina {vehicle.LengthMeters:0.0} m · {vehicle.Axles} osovina");
            AddHeader("DOKUMENTA I ROKOVI");
            AddDocument("Vozačka dozvola", Join(profile.LicenseNumber, profile.LicenseCategories), profile.LicenseExpiry);
            AddDocument("CPC / Kod 95", null, profile.Code95Expiry);
            AddDocument("Tahograf kartica", profile.TachographCardNumber, profile.TachographCardExpiry);
            AddDocument("Lekarsko uverenje", null, profile.MedicalExpiry);
            if (profile.AdrExpiry is { } adr) AddDocument("ADR sertifikat", null, adr);
            _status.Text = $"Profil osvežen {DateTime.Now:HH:mm}";
        }
        catch (Exception ex) { _status.Text = $"Profil nije dostupan: {ex.Message}"; }
    }

    private void AddDocument(string title, string? detail, DateOnly? expiry)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var days = expiry is { } date ? date.DayNumber - today.DayNumber : (int?)null;
        var status = days is null ? "Nema datuma" : days < 0 ? "ISTEKLO" : days <= 30 ? $"ISTIČE ZA {days} DANA" : "VAŽI";
        var color = days is null ? Color.FromArgb("#A7C8BE") : days < 0 ? Color.FromArgb("#FCA5A5") : days <= 30 ? Color.FromArgb("#FDE68A") : Color.FromArgb("#5EEAD4");
        AddCard(title, string.Join("\n", new[] { detail, expiry is { } d ? $"Važi do {Format(d)}" : null, status }.Where(x => !string.IsNullOrWhiteSpace(x))), color);
    }

    private void AddCard(string title, string detail, Color? accent = null)
    {
        var stack = new VerticalStackLayout { Spacing = 5 };
        stack.Children.Add(new Label { Text = title.ToUpperInvariant(), TextColor = accent ?? Color.FromArgb("#5EEAD4"), FontSize = 10, CharacterSpacing = 1.2, FontAttributes = FontAttributes.Bold });
        stack.Children.Add(new Label { Text = detail, TextColor = Color.FromArgb("#F0FDF4"), FontSize = 14, LineBreakMode = LineBreakMode.WordWrap });
        _content.Children.Add(new Border { BackgroundColor = Color.FromArgb("#102D26"), Stroke = Color.FromArgb("#31594D"), Padding = 12, Content = stack });
    }

    private void AddHeader(string title) => _content.Children.Add(new Label { Text = title, TextColor = Color.FromArgb("#5EEAD4"), FontSize = 11, CharacterSpacing = 1.2, FontAttributes = FontAttributes.Bold });
    private static string Format(DateOnly date) => date.ToString("dd.MM.yyyy.", CultureInfo.GetCultureInfo("sr-Latn-RS"));
    private static string? Join(params string?[] parts) { var value = string.Join(" · ", parts.Where(x => !string.IsNullOrWhiteSpace(x))); return value.Length == 0 ? null : value; }
    private static string? DriverStatus(string? status) => status switch
    {
        "Available" => "Slobodan", "OnTrip" or "Driving" => "Na turi", "Resting" or "OnBreak" => "Odmor",
        "OffDuty" => "Van smene", "Inactive" => "Neaktivan", _ => status
    };
}

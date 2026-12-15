using System.Text.Json;
using Maps.Maui.Models;
using Maps.Maui.Services;
using Microsoft.Maui.Storage;

namespace Maps.Maui.Views;

/// <summary>Native driver profile and document-expiry overview.</summary>
public sealed class DriverProfilePage : ContentPage
{
    private readonly MobileApiClient _api;
    private readonly VerticalStackLayout _content = new() { Spacing = 12, Padding = new Thickness(14) };
    private readonly Label _status = new() { TextColor = Color.FromArgb("#A7C8BE"), FontSize = 11 };
    private readonly string _cachePath = Path.Combine(FileSystem.AppDataDirectory, "driver-profile.json");
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public DriverProfilePage(MobileApiClient api)
    {
        _api = api;
        Title = "Profil vozača";
        BackgroundColor = Color.FromArgb("#061B17");
        Content = new ScrollView { Content = _content };
        ToolbarItems.Add(new ToolbarItem("Osveži", null, async () => await LoadAsync()));
        ToolbarItems.Add(new ToolbarItem("Zatvori", null, async () => await Navigation.PopModalAsync()));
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
        DriverProfile? profile = null;
        var offline = false;
        try
        {
            profile = await _api.GetDriverProfileAsync();
            if (profile is not null)
                await File.WriteAllTextAsync(_cachePath, JsonSerializer.Serialize(profile, Options));
        }
        catch (Exception) { }
        if (profile is null)
        {
            try
            {
                profile = File.Exists(_cachePath)
                    ? JsonSerializer.Deserialize<DriverProfile>(await File.ReadAllTextAsync(_cachePath), Options)
                    : null;
                offline = profile is not null;
            }
            catch (Exception ex) when (ex is IOException or JsonException) { }
        }

        if (profile is null)
        {
            _status.Text = "Profil nije dostupan. Povežite se sa serverom i pokušajte ponovo.";
            return;
        }

        AddSection(profile.FullName, $"Status: {profile.Status ?? "—"} · Zaposlen broj: {profile.EmployeeNumber ?? "—"}");
        AddSection("KONTAKT", $"Telefon: {profile.Phone ?? "—"}\nE-pošta: {profile.Email ?? "—"}\nZaposlen od: {profile.HireDate?.ToString("dd.MM.yyyy") ?? "—"}");
        AddSection("VOZAČKA DOZVOLA",
            $"Broj: {profile.LicenseNumber ?? "—"} · Kategorije: {profile.LicenseCategories ?? "—"}\n{DocumentStatus("Vozačka dozvola", profile.LicenseExpiry)}");
        AddSection("DOKUMENTA",
            $"{DocumentStatus("Kod 95", profile.Code95Expiry)}\n{DocumentStatus("ADR sertifikat", profile.AdrExpiry)}\n" +
            $"{DocumentStatus("Tahografska kartica", profile.TachographCardExpiry)}\n{DocumentStatus("Lekarsko uverenje", profile.MedicalExpiry)}");
        if (profile.Vehicle is { } vehicle)
            AddSection("DODELJENO VOZILO",
                $"{vehicle.Registration} · {vehicle.Make} {vehicle.Model}\n" +
                $"{vehicle.GrossWeightTons:0.#} t · {vehicle.HeightMeters:0.##} m · {vehicle.WidthMeters:0.##} m · {vehicle.LengthMeters:0.##} m · {vehicle.Axles} osovina");
        AddSection("RADNI UČINAK", $"Završene ture ukupno: {profile.CompletedTrips}\nZavršene ture ovog meseca: {profile.CompletedTripsThisMonth}");
        _status.Text = offline ? "Bez veze · prikazan je poslednji sačuvani profil." : $"Osveženo {DateTime.Now:HH:mm}";
    }

    private void AddSection(string title, string text)
    {
        var stack = new VerticalStackLayout { Spacing = 5 };
        stack.Children.Add(new Label { Text = title, FontSize = 11, CharacterSpacing = 1.2, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#5EEAD4") });
        stack.Children.Add(new Label { Text = text, FontSize = 14, TextColor = Color.FromArgb("#F0FDF4"), LineBreakMode = LineBreakMode.WordWrap });
        _content.Children.Add(new Border { BackgroundColor = Color.FromArgb("#102D26"), Stroke = Color.FromArgb("#31594D"), Padding = 12, Content = stack });
    }

    private static string DocumentStatus(string name, DateOnly? expiry)
    {
        if (expiry is null) return $"{name}: datum isteka nije unet";
        var days = expiry.Value.DayNumber - DateOnly.FromDateTime(DateTime.Today).DayNumber;
        var status = days < 0 ? "ISTEKAO" : days <= 30 ? $"ISTIČE ZA {days} DANA" : "VAŽI";
        return $"{name}: {expiry.Value:dd.MM.yyyy} · {status}";
    }
}

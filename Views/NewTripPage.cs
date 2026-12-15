using System.Globalization;
using System.Text.Json;
using Maps.Maui.Models;
using Maps.Maui.Services;
using Microsoft.Maui.Devices.Sensors;

namespace Maps.Maui.Views;

/// <summary>Native dispatcher form for creating a transport order and assigning a driver.</summary>
public sealed class NewTripPage : ContentPage
{
    private sealed record DriverOption(Guid? Id, string Label)
    {
        public override string ToString() => Label;
    }

    private readonly MobileApiClient _api;
    private readonly TruckRoutingService _routing;
    private readonly NativeGpsService _gps;
    private readonly Entry _customer = EntryField("Naziv kupca");
    private readonly Entry _orderNumber = EntryField("Broj naloga");
    private readonly Entry _cargo = EntryField("Opis tereta");
    private readonly Entry _price = EntryField("Cena prevoza", Keyboard.Numeric);
    private readonly Picker _currency = new() { Title = "Valuta", ItemsSource = new[] { "EUR", "RSD", "BAM", "MKD", "HUF", "PLN", "CHF" }, SelectedIndex = 0 };
    private readonly Picker _driver = new() { Title = "Dodeli vozača" };
    private readonly Entry _loadingSearch = EntryField("Adresa ili mesto utovara");
    private readonly Entry _unloadingSearch = EntryField("Adresa ili mesto istovara");
    private readonly DatePicker _loadingDate = new() { Date = DateTime.Today };
    private readonly TimePicker _loadingTime = new() { Time = new TimeSpan(8, 0, 0) };
    private readonly DatePicker _unloadingDate = new() { Date = DateTime.Today.AddDays(1) };
    private readonly TimePicker _unloadingTime = new() { Time = new TimeSpan(16, 0, 0) };
    private readonly Label _loadingChosen = new() { Text = "Mesto utovara nije izabrano", TextColor = Color.FromArgb("#A7C8BE"), FontSize = 12 };
    private readonly Label _unloadingChosen = new() { Text = "Mesto istovara nije izabrano", TextColor = Color.FromArgb("#A7C8BE"), FontSize = 12 };
    private readonly Label _status = new() { TextColor = Color.FromArgb("#FCA5A5"), FontSize = 12 };
    private GeocodeResult? _loading;
    private GeocodeResult? _unloading;
    private IReadOnlyList<DriverOption> _drivers = [];

    public NewTripPage(MobileApiClient api, TruckRoutingService routing, NativeGpsService gps)
    {
        _api = api;
        _routing = routing;
        _gps = gps;
        Title = "Nova tura";
        BackgroundColor = Color.FromArgb("#061B17");
        _orderNumber.Text = $"N-{DateTime.Now:yyMMdd-HHmm}";
        _driver.ItemsSource = new[] { new DriverOption(null, "Bez vozača — dodeliti kasnije") };
        _driver.ItemDisplayBinding = new Binding(nameof(DriverOption.Label));
        var layout = new VerticalStackLayout { Padding = 16, Spacing = 10 };
        layout.Children.Add(Heading("PODACI O NALOGU"));
        AddField(layout, "Kupac", _customer);
        AddField(layout, "Broj naloga", _orderNumber);
        AddField(layout, "Teret", _cargo);
        AddField(layout, "Cena", _price);
        AddField(layout, "Valuta", _currency);
        AddField(layout, "Vozač", _driver);
        layout.Children.Add(Heading("UTOVAR"));
        layout.Children.Add(_loadingSearch);
        layout.Children.Add(MakeButton("Pretraži utovar", async () => await SelectPlaceAsync(true)));
        layout.Children.Add(_loadingChosen);
        AddField(layout, "Datum utovara", _loadingDate);
        AddField(layout, "Vreme utovara", _loadingTime);
        layout.Children.Add(Heading("ISTOVAR"));
        layout.Children.Add(_unloadingSearch);
        layout.Children.Add(MakeButton("Pretraži istovar", async () => await SelectPlaceAsync(false)));
        layout.Children.Add(_unloadingChosen);
        AddField(layout, "Datum istovara", _unloadingDate);
        AddField(layout, "Vreme istovara", _unloadingTime);
        layout.Children.Add(_status);
        layout.Children.Add(MakeButton("Kreiraj turu", async () => await SubmitAsync()));
        Content = new ScrollView { Content = layout };
        ToolbarItems.Add(new ToolbarItem("Zatvori", null, async () => await Navigation.PopModalAsync()));
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await LoadDriversAsync();
    }

    private async Task LoadDriversAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var driversTask = _api.GetBusinessDriversAsync(timeout.Token);
            var vehiclesTask = _api.GetBusinessVehiclesAsync(timeout.Token);
            await Task.WhenAll(driversTask, vehiclesTask);
            var registrations = (vehiclesTask.Result ?? [])
                .Where(v => ReadGuid(v, "id") is not null)
                .GroupBy(v => ReadGuid(v, "id")!.Value)
                .ToDictionary(g => g.Key, g => ReadText(g.First(), "registration") ?? "vozilo");
            var options = (driversTask.Result ?? [])
                .Where(d => ReadGuid(d, "id") is not null &&
                    (!d.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.Number || status.GetInt32() == 0))
                .Select(d =>
                {
                    var id = ReadGuid(d, "id");
                    var vehicle = ReadGuid(d, "currentVehicleId") is { } vehicleId && registrations.TryGetValue(vehicleId, out var registration)
                        ? registration : "bez vozila";
                    return new DriverOption(id, $"{ReadText(d, "fullName") ?? "Vozač"} · {vehicle}");
                })
                .OrderBy(x => x.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
            _drivers = [new DriverOption(null, "Bez vozača — dodeliti kasnije"), .. options];
            _driver.ItemsSource = _drivers.ToList();
            _driver.SelectedIndex = options.Count == 1 ? 1 : 0;
        }
        catch (Exception ex)
        {
            _status.Text = $"Lista vozača nije učitana: {ex.Message}";
        }
    }

    private async Task SelectPlaceAsync(bool loading)
    {
        var entry = loading ? _loadingSearch : _unloadingSearch;
        if (string.IsNullOrWhiteSpace(entry.Text))
        {
            await DisplayAlert("Lokacija", "Unesite naziv mesta ili adresu.", "U redu");
            return;
        }
        try
        {
            var results = await _routing.SearchAsync(entry.Text.Trim(), _gps.LastLocation);
            if (results.Count == 0) throw new InvalidOperationException("Lokacija nije pronađena. Proverite internet ili unesite drugi naziv.");
            var labels = results.Select(x => $"{x.DisplayName}{(string.IsNullOrWhiteSpace(x.DistanceText) ? "" : $" · {x.DistanceText}")}").ToArray();
            var selectedLabel = results.Count == 1 ? labels[0] : await DisplayActionSheet("Izaberite lokaciju", "Otkaži", null, labels);
            var index = Array.IndexOf(labels, selectedLabel);
            if (index < 0) return;
            if (loading)
            {
                _loading = results[index];
                _loadingChosen.Text = "✓ " + _loading.DisplayName;
            }
            else
            {
                _unloading = results[index];
                _unloadingChosen.Text = "✓ " + _unloading.DisplayName;
            }
        }
        catch (Exception ex) { await DisplayAlert("Pretraga lokacije", ex.Message, "Zatvori"); }
    }

    private async Task SubmitAsync()
    {
        _status.Text = string.Empty;
        if (string.IsNullOrWhiteSpace(_customer.Text) || string.IsNullOrWhiteSpace(_orderNumber.Text))
        {
            _status.Text = "Unesite kupca i broj naloga.";
            return;
        }
        if (_loading is null || _unloading is null)
        {
            _status.Text = "Izaberite utovar i istovar iz rezultata pretrage.";
            return;
        }
        var loadingAt = new DateTimeOffset(DateTime.SpecifyKind(_loadingDate.Date!.Value + _loadingTime.Time, DateTimeKind.Local));
        var unloadingAt = new DateTimeOffset(DateTime.SpecifyKind(_unloadingDate.Date!.Value + _unloadingTime.Time, DateTimeKind.Local));
        if (unloadingAt <= loadingAt)
        {
            _status.Text = "Istovar mora biti posle utovara.";
            return;
        }
        decimal? price = null;
        if (!string.IsNullOrWhiteSpace(_price.Text))
        {
            if (!decimal.TryParse(_price.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var parsed) &&
                !decimal.TryParse(_price.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed) || parsed < 0)
            {
                _status.Text = "Cena nije ispravan broj.";
                return;
            }
            price = parsed;
        }
        var selectedDriver = _driver.SelectedItem as DriverOption;
        var request = new
        {
            orderNumber = _orderNumber.Text.Trim(),
            customerName = _customer.Text.Trim(),
            priority = "Normal",
            cargoDescription = string.IsNullOrWhiteSpace(_cargo.Text) ? null : _cargo.Text.Trim(),
            driverId = selectedDriver?.Id,
            transportPrice = price,
            currency = _currency.SelectedItem?.ToString() ?? "EUR",
            stops = new[]
            {
                Stop("Loading", _loading, loadingAt),
                Stop("Unloading", _unloading, unloadingAt)
            }
        };
        try
        {
            SetBusy(true);
            await _api.CreateTransportOrderAsync(request);
            await DisplayAlert("Nova tura", selectedDriver?.Id is null
                ? "Nalog je kreiran. Vozač može biti dodeljen naknadno."
                : $"Nalog je kreiran i dodeljen vozaču: {selectedDriver.Label}.", "U redu");
            await Navigation.PopModalAsync();
        }
        catch (Exception ex) { _status.Text = ex.Message; }
        finally { SetBusy(false); }
    }

    private void SetBusy(bool busy)
    {
        foreach (var button in FindButtons(Content))
            button.IsEnabled = !busy;
    }

    private static IEnumerable<Button> FindButtons(View? view)
    {
        if (view is Button button) yield return button;
        if (view is Layout layout)
            foreach (var child in layout.Children)
                foreach (var nested in FindButtons(child as View)) yield return nested;
        if (view is ScrollView scroll)
            foreach (var nested in FindButtons(scroll.Content)) yield return nested;
    }

    private static object Stop(string type, GeocodeResult place, DateTimeOffset plannedAt) => new
    {
        type,
        name = place.DisplayName,
        address = place.DisplayName,
        city = place.DisplayName,
        latitude = place.Lat,
        longitude = place.Lon,
        plannedAt,
        serviceMinutes = 0
    };

    private static Entry EntryField(string placeholder, Keyboard? keyboard = null)
        => new() { Placeholder = placeholder, Keyboard = keyboard ?? Keyboard.Text, TextColor = Color.FromArgb("#F0FDF4"), PlaceholderColor = Color.FromArgb("#789B90"), BackgroundColor = Color.FromArgb("#102D26") };

    private static Label Heading(string text)
        => new() { Text = text, TextColor = Color.FromArgb("#5EEAD4"), FontSize = 11, CharacterSpacing = 1.3, FontAttributes = FontAttributes.Bold, Margin = new Thickness(0, 8, 0, 0) };

    private static void AddField(Layout layout, string label, View control)
    {
        layout.Children.Add(new Label { Text = label, TextColor = Color.FromArgb("#A7C8BE"), FontSize = 11 });
        layout.Children.Add(control);
    }

    private static Button MakeButton(string text, Func<Task> action)
    {
        var button = new Button { Text = text, BackgroundColor = Color.FromArgb("#16483B"), TextColor = Color.FromArgb("#D1FAE5"), FontSize = 13 };
        button.Clicked += async (_, _) => await action();
        return button;
    }

    private static Guid? ReadGuid(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
           Guid.TryParse(value.GetString(), out var id) ? id : null;

    private static string? ReadText(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

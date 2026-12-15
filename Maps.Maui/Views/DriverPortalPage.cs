using Maps.Maui.Models;
using Maps.Maui.Services;
using Microsoft.Maui.Devices.Sensors;
using Microsoft.Maui.Storage;
using Microsoft.Maui.Media;
using System.Globalization;
using System.Text.Json;

namespace Maps.Maui.Views;

/// <summary>Native driver workspace: active trip, stops, EES and financial summary.</summary>
public sealed class DriverPortalPage : ContentPage
{
    private readonly MobileApiClient _api;
    private readonly ExpenseQueueService _expenses;
    private readonly DriverActionQueueService _driverActions;
    private readonly Action<Location>? _navigateTo;
    private readonly VerticalStackLayout _content = new() { Spacing = 12, Padding = new Thickness(14) };
    private readonly Label _status = new() { TextColor = Color.FromArgb("#A7C8BE"), FontSize = 11 };
    private readonly string _cachePath = Path.Combine(FileSystem.AppDataDirectory, "driver-portal.json");
    private static readonly JsonSerializerOptions CacheOptions = new(JsonSerializerDefaults.Web);

    public DriverPortalPage(MobileApiClient api, ExpenseQueueService expenses, DriverActionQueueService driverActions, Action<Location>? navigateTo = null)
    {
        _api = api;
        _expenses = expenses;
        _driverActions = driverActions;
        _navigateTo = navigateTo;
        Title = "Moja tura";
        BackgroundColor = Color.FromArgb("#061B17");
        Content = new ScrollView { Content = _content };
        ToolbarItems.Add(new ToolbarItem("Osveži", null, async () => await LoadAsync()));
        ToolbarItems.Add(new ToolbarItem("Zatvori", null, async () => await Navigation.PopModalAsync()));
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _ = _expenses.SyncAsync();
        _ = _driverActions.SyncAsync();
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            _status.Text = "Učitavanje podataka vozača…";
            _content.Children.Clear();
            _content.Children.Add(_status);
            DriverPortal? portal;
            var offline = false;
            try
            {
                portal = await _api.GetDriverPortalAsync();
                if (portal is not null)
                {
                    await File.WriteAllTextAsync(_cachePath, JsonSerializer.Serialize(portal, CacheOptions));
                }
            }
            catch (Exception)
            {
                portal = null;
            }

            if (portal is null)
            {
                try
                {
                    portal = File.Exists(_cachePath)
                        ? JsonSerializer.Deserialize<DriverPortal>(await File.ReadAllTextAsync(_cachePath), CacheOptions)
                        : null;
                    offline = portal is not null;
                }
                catch (Exception ex) when (ex is IOException or JsonException) { portal = null; }
            }
            if (portal is null) throw new InvalidDataException("Vozački portal nije dostupan, a nema sačuvanih offline podataka.");

            AddSection("VOZAČ", portal.Driver?.FullName ?? "Vozački nalog");
            if (portal.Trip is { } trip)
            {
                AddSection($"TURA {trip.TripNumber}", $"{trip.Route ?? "Ruta nije definisana"}\nStatus: {TripStatus(trip.Status)} · Napredak: {trip.RouteProgressPercent:0}%" +
                    (string.IsNullOrWhiteSpace(trip.Vehicle) ? string.Empty : $"\nVozilo: {trip.Vehicle}") +
                    (string.IsNullOrWhiteSpace(trip.Trailer) ? string.Empty : $" · Prikolica: {trip.Trailer}") +
                    (trip.PlannedArrivalAt is { } arrival ? $"\nPlanirani dolazak: {arrival.ToLocalTime():dd.MM.yyyy HH:mm}" : string.Empty));
                AddTripActions(trip);
            }
            else
            {
                AddSection("TRENUTNO NEMA TURE", "Dispečer još nije dodelio aktivnu ili planiranu turu.");
            }

            if (portal.PendingRoute is { } pending)
            {
                AddSection("NOVA RUTA OD DISPEČERA", $"Status: {pending.Status} · Primljena: {pending.CreatedAt.ToLocalTime():dd.MM.yyyy HH:mm}");
                var routeActions = new HorizontalStackLayout { Spacing = 8 };
                routeActions.Children.Add(MakeButton("Prihvati rutu", async () =>
                {
                    await _api.AcceptDispatchedRouteAsync(pending.Id);
                    await LoadAsync();
                }));
                routeActions.Children.Add(MakeButton("Odbij rutu", async () =>
                {
                    var reason = await DisplayPromptAsync("Odbijanje rute", "Razlog odbijanja:", "Pošalji", "Otkaži", "Razlog", 300);
                    if (reason is null) return;
                    await _api.RejectDispatchedRouteAsync(pending.Id, reason);
                    await LoadAsync();
                }));
                _content.Children.Add(routeActions);
            }

            AddSection("STANICE I ISPORUKE", "");
            foreach (var stop in (portal.Stops ?? []).OrderBy(s => s.Sequence))
                _content.Children.Add(BuildStopCard(stop));

            if (portal.EuStay is { } stay)
                AddSection("EU 90/180 · EES", $"{stay.StatusText}\nIskorišćeno: {stay.DaysUsed} dana · Preostalo: {stay.DaysRemaining} dana" +
                    $"\nPeriod: {stay.WindowStart:dd.MM.yyyy} – {stay.WindowEnd:dd.MM.yyyy}" +
                    (stay.CanStayUntil is { } until ? $"\nBoravak do: {until:dd.MM.yyyy}" : string.Empty) +
                    (stay.Level is { Length: > 0 } level ? $"\nNivo: {level}" : string.Empty) +
                    (stay.Score is { } score ? $" · EES rezultat: {score}" : string.Empty) +
                    (stay.Countries is { Count: > 0 } countries ? $"\nEvidentirane države: {string.Join(", ", countries)}" : string.Empty));

            if (portal.Financial is { } money)
                AddSection("FINANSIJE TURE", $"Budžet: {Amount(money.BudgetAmount, money.Currency)} · Potrošeno: {Amount(money.SpentAmount, money.Currency)}\n" +
                    $"Isplaćeno: {Amount(money.PaidOutAmount, money.Currency)} · Na čekanju: {Amount(money.PendingAmount, money.Currency)}");

            try
            {
                var messages = await _api.GetDriverMessagesAsync();
                if (messages is { Count: > 0 })
                    AddSection("OBAVEŠTENJA I PORUKE", string.Join("\n", messages.Take(8).Select(m =>
                        $"{m.CreatedAt.ToLocalTime():dd.MM HH:mm} · {m.Severity ?? m.Kind} · {m.Text}")));
            }
            catch (Exception) { }

            if (!string.IsNullOrWhiteSpace(portal.DispatchPhone))
                AddSection("DISPEČER", portal.DispatchPhone);
            if (!string.IsNullOrWhiteSpace(portal.Notes))
                AddSection("NAPOMENE DISPEČERA", portal.Notes);

            if (portal.DriverHistory is { Count: > 0 } driverHistory)
                AddSection("ISTORIJA VOZAČA", string.Join("\n", driverHistory.Take(5).Select(h =>
                    $"{h.TripNumber ?? h.OrderNumber ?? h.Id.ToString("N")[..8]} · {h.Route ?? "—"} · {TripStatus(h.Status)}")));

            if (portal.Trips is { Count: > 0 } trips)
            {
                AddSection("ISTORIJA TURA", string.Join("\n", trips.Take(8).Select(t =>
                    $"{t.TripNumber ?? t.Id.ToString("N")[..8]} · {TripStatus(t.Status ?? "")} · {t.Route ?? "—"}")));
            }

            if (portal.VehicleRepairs is { Count: > 0 } repairs)
                AddSection("SERVIS VOZILA", string.Join("\n", repairs.Take(5).Select(r =>
                    $"{r.OccurredAt.ToLocalTime():dd.MM.yyyy} · {r.Title ?? r.Kind ?? "Servis"} · {r.Status ?? "—"}")));

            var footer = new HorizontalStackLayout { Spacing = 8 };
            var history = MakeButton("Istorija vožnji", async () => await ShowHistoryAsync());
            var incident = MakeButton("Prijavi problem", async () => await ReportIncidentAsync());
            footer.Children.Add(history);
            footer.Children.Add(incident);
            _content.Children.Add(footer);
            _content.Children.Add(MakeButton("Novi trošak / račun", async () => await AddExpenseAsync(portal)));
            _status.Text = (offline ? "Bez veze · sačuvani podaci · " : $"Osveženo {DateTime.Now:HH:mm}") +
                (_expenses.PendingCount > 0 ? $" · Troškovi na čekanju: {_expenses.PendingCount}" : string.Empty) +
                (_driverActions.PendingCount > 0 ? $" · Radnje stanica na čekanju: {_driverActions.PendingCount}" : string.Empty);
        }
        catch (Exception ex)
        {
            _status.Text = ex.Message;
        }
    }

    private void AddTripActions(DriverPortalTrip trip)
    {
        var actions = new HorizontalStackLayout { Spacing = 8 };
        if (trip.Status.Equals("Planned", StringComparison.OrdinalIgnoreCase))
            actions.Children.Add(MakeButton("Započni turu", async () =>
            {
                await _api.StartTripAsync(trip.Id);
                await LoadAsync();
            }));
        if (trip.Status is "Active" or "Paused")
            actions.Children.Add(MakeButton(trip.Status == "Paused" ? "Nastavi vožnju" : "Pauza", async () =>
            {
                await _api.ToggleTripPauseAsync();
                await LoadAsync();
            }));
        _content.Children.Add(actions);
    }

    private View BuildStopCard(DriverPortalStop stop)
    {
        var location = string.Join(", ", new[] { stop.Address, stop.City, stop.CountryCode }.Where(x => !string.IsNullOrWhiteSpace(x)));
        var details = new VerticalStackLayout { Spacing = 4 };
        details.Children.Add(new Label
        {
            Text = $"{stop.Sequence}. {stop.Name}",
            FontSize = 15,
            FontAttributes = FontAttributes.Bold,
            TextColor = Color.FromArgb("#F0FDF4")
        });
        details.Children.Add(new Label
        {
            Text = $"{stop.Type} · {StopStatus(stop.Status)}",
            FontSize = 11,
            TextColor = Color.FromArgb("#5EEAD4")
        });
        if (!string.IsNullOrWhiteSpace(location))
            details.Children.Add(new Label { Text = location, FontSize = 12, TextColor = Color.FromArgb("#A7C8BE") });
        if (!string.IsNullOrWhiteSpace(stop.Notes))
            details.Children.Add(new Label { Text = stop.Notes, FontSize = 12, TextColor = Color.FromArgb("#A7C8BE") });

        var actions = new HorizontalStackLayout { Spacing = 8 };
        if (stop.Latitude is { } lat && stop.Longitude is { } lon)
            actions.Children.Add(MakeButton("Navigiraj", async () =>
            {
                _navigateTo?.Invoke(new Location(lat, lon));
                await Navigation.PopModalAsync();
            }));
        if (stop.Status.Equals("Pending", StringComparison.OrdinalIgnoreCase))
            actions.Children.Add(MakeButton("Stigao sam", async () =>
            {
                var sent = await _driverActions.SubmitStopActionAsync(stop.Id, arrive: true);
                if (!sent) await DisplayAlert("Stanica", "Dolazak je sačuvan na telefonu i biće sinhronizovan kada se veza vrati.", "U redu");
                await LoadAsync();
            }));
        if (stop.Status.Equals("Arrived", StringComparison.OrdinalIgnoreCase) &&
            stop.Type.Equals("Unloading", StringComparison.OrdinalIgnoreCase))
            actions.Children.Add(MakeButton("Dokaz isporuke", async () => await CaptureDeliveryProofAsync(stop.Id)));
        if (stop.Status.Equals("Arrived", StringComparison.OrdinalIgnoreCase))
            actions.Children.Add(MakeButton("Završi stanicu", async () =>
            {
                var sent = await _driverActions.SubmitStopActionAsync(stop.Id, arrive: false);
                if (!sent) await DisplayAlert("Stanica", "Završetak stanice je sačuvan na telefonu i biće sinhronizovan kada se veza vrati.", "U redu");
                await LoadAsync();
            }));
        details.Children.Add(actions);

        return new Border
        {
            BackgroundColor = Color.FromArgb("#102D26"),
            Stroke = Color.FromArgb("#31594D"),
            Padding = 12,
            Content = details
        };
    }

    private async Task CaptureDeliveryProofAsync(Guid stopId)
    {
        try
        {
            var photo = await MediaPicker.Default.CapturePhotoAsync();
            if (photo is null) return;
            await using var stream = await photo.OpenReadAsync();
            using var memory = new MemoryStream();
            var buffer = new byte[64 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length))) > 0)
            {
                if (memory.Length + read > 10 * 1024 * 1024)
                    throw new InvalidDataException("Fotografija ne sme biti veća od 10 MB.");
                await memory.WriteAsync(buffer.AsMemory(0, read));
            }
            var recipient = await DisplayPromptAsync("Dokaz isporuke", "Ime i prezime primaoca (opciono):",
                "Pošalji", "Otkaži", "Primalac", 120);
            if (recipient is null) return;
            await _api.SendDeliveryProofAsync(stopId, [memory.ToArray()], recipient, DateTimeOffset.UtcNow);
            await DisplayAlert("Dokaz isporuke", "Fotografija je poslata dispečeru.", "U redu");
            await LoadAsync();
        }
        catch (Exception ex) { await DisplayAlert("Dokaz isporuke", ex.Message, "Zatvori"); }
    }

    private async Task AddExpenseAsync(DriverPortal portal)
    {
        var categoryLabel = await DisplayActionSheet("Vrsta troška", "Otkaži", null,
            "Gorivo", "Putarina", "Parking", "Servis", "Ostalo");
        var category = categoryLabel switch
        {
            "Gorivo" => "Fuel",
            "Putarina" => "Toll",
            "Parking" => "Parking",
            "Servis" => "Maintenance",
            "Ostalo" => "Other",
            _ => null
        };
        if (category is null) return;

        var amountText = await DisplayPromptAsync("Novi trošak", "Iznos:", "Dalje", "Otkaži",
            "0,00", 24, Keyboard.Numeric);
        if (string.IsNullOrWhiteSpace(amountText)) return;
        if (!decimal.TryParse(amountText, NumberStyles.Number, CultureInfo.CurrentCulture, out var amount) &&
            !decimal.TryParse(amountText, NumberStyles.Number, CultureInfo.InvariantCulture, out amount))
        {
            await DisplayAlert("Trošak", "Unesite ispravan iznos.", "U redu");
            return;
        }
        if (amount <= 0)
        {
            await DisplayAlert("Trošak", "Iznos mora biti veći od nule.", "U redu");
            return;
        }

        var paymentLabel = await DisplayActionSheet("Način plaćanja", "Otkaži", null,
            "Gotovina", "Kartica za gorivo", "Kartica firme", "Drugo");
        var payment = paymentLabel switch
        {
            "Gotovina" => "cash",
            "Kartica za gorivo" => "fuel-card",
            "Kartica firme" => "company-card",
            "Drugo" => "other",
            _ => null
        };
        if (payment is null) return;

        decimal? quantity = null;
        if (category == "Fuel")
        {
            var quantityText = await DisplayPromptAsync("Količina goriva", "Broj litara:", "Dalje", "Preskoči", "Litara", 16, Keyboard.Numeric);
            if (!string.IsNullOrWhiteSpace(quantityText))
            {
                if (!decimal.TryParse(quantityText, NumberStyles.Number, CultureInfo.CurrentCulture, out var liters) &&
                    !decimal.TryParse(quantityText, NumberStyles.Number, CultureInfo.InvariantCulture, out liters))
                {
                    await DisplayAlert("Trošak", "Unesite ispravnu količinu litara.", "U redu");
                    return;
                }
                if (liters <= 0) return;
                quantity = liters;
            }
        }

        int? odometer = null;
        var odometerText = await DisplayPromptAsync("Kilometraža", "Stanje kilometara (opciono):", "Dalje", "Preskoči", "km", 10, Keyboard.Numeric);
        if (!string.IsNullOrWhiteSpace(odometerText))
        {
            if (!int.TryParse(odometerText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var km) || km < 0)
            {
                await DisplayAlert("Trošak", "Unesite ispravnu kilometražu.", "U redu");
                return;
            }
            odometer = km;
        }

        var location = await DisplayPromptAsync("Lokacija", "Gde je nastao trošak?", "Dalje", "Preskoči", "Mesto ili objekat", 120);
        var notes = await DisplayPromptAsync("Napomena", "Dodatni detalji (opciono):", "Dalje", "Preskoči", "Napomena", 250);
        var currency = await DisplayPromptAsync("Valuta", "ISO valuta (npr. EUR, RSD):", "Dalje", "Otkaži", "EUR", 3, Keyboard.Text, "EUR");
        if (string.IsNullOrWhiteSpace(currency)) return;
        currency = currency.Trim().ToUpperInvariant();
        if (currency.Length != 3 || !currency.All(char.IsLetter))
        {
            await DisplayAlert("Trošak", "Valuta mora biti ISO oznaka od tri slova.", "U redu");
            return;
        }

        byte[]? receiptBytes = null;
        string? receiptName = null;
        string? receiptType = null;
        var attach = await DisplayActionSheet("Račun ili fotografija", "Bez priloga", null, "Dodaj fajl");
        if (attach == "Dodaj fajl")
        {
            var file = await FilePicker.Default.PickAsync();
            if (file is not null)
            {
                var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
                if (extension is not (".jpg" or ".jpeg" or ".png" or ".pdf"))
                {
                    await DisplayAlert("Prilog", "Dozvoljeni su JPG, PNG i PDF fajlovi.", "U redu");
                    return;
                }
                await using var stream = await file.OpenReadAsync();
                using var memory = new MemoryStream();
                var buffer = new byte[64 * 1024];
                int read;
                while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length))) > 0)
                {
                    if (memory.Length + read > 10 * 1024 * 1024)
                    {
                        await DisplayAlert("Prilog", "Fajl ne sme biti veći od 10 MB.", "U redu");
                        return;
                    }
                    await memory.WriteAsync(buffer.AsMemory(0, read));
                }
                receiptBytes = memory.ToArray();
                receiptName = file.FileName;
                receiptType = extension == ".pdf" ? "application/pdf" :
                    extension == ".png" ? "image/png" : "image/jpeg";
            }
        }

        var draft = new DriverExpenseDraft(
            category, portal.Trip?.Id, amount, DateTimeOffset.Now, location,
            null, payment, null, quantity, null, odometer, portal.Trip?.VehicleId,
            notes, receiptBytes, receiptName, receiptType, currency, Guid.NewGuid());
        try
        {
            var sent = await _expenses.SubmitAsync(draft);
            await DisplayAlert("Trošak", sent
                ? "Trošak je poslat i evidentiran."
                : "Nema veze sa serverom. Trošak je sačuvan na telefonu i biće poslat kada se veza vrati.",
                "U redu");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            await DisplayAlert("Trošak", ex.Message, "Zatvori");
        }
    }

    private async Task ShowHistoryAsync()
    {
        try
        {
            var history = await _api.GetDriverHistoryAsync();
            IReadOnlyList<NativeDataRow> rows = [];
            if (history is { ValueKind: JsonValueKind.Object } historyObject &&
                historyObject.TryGetProperty("items", out var items))
                rows = NativeDataListPage.FromJson(items);
            else if (history is { } historyValue)
                rows = NativeDataListPage.FromJson(historyValue);
            await Navigation.PushModalAsync(new NavigationPage(new NativeDataListPage("Istorija vožnji", rows)));
        }
        catch (Exception ex) { await DisplayAlert("Istorija", ex.Message, "Zatvori"); }
    }

    private async Task ReportIncidentAsync()
    {
        var message = await DisplayPromptAsync("Prijava problema", "Opišite problem ili incident:", "Pošalji", "Otkaži", "Opis događaja", 500);
        if (string.IsNullOrWhiteSpace(message)) return;
        var severity = await DisplayActionSheet("Ozbiljnost", "Otkaži", null, "Low", "Medium", "High", "Critical");
        if (severity == "Otkaži" || string.IsNullOrWhiteSpace(severity)) return;
        try
        {
            await _api.ReportIncidentAsync(message, severity);
            await DisplayAlert("Prijava", "Incident je poslat dispečeru.", "U redu");
        }
        catch (Exception ex) { await DisplayAlert("Prijava", ex.Message, "Zatvori"); }
    }

    private void AddSection(string title, string body)
    {
        var stack = new VerticalStackLayout { Spacing = 5 };
        stack.Children.Add(new Label { Text = title, FontSize = 10, CharacterSpacing = 1.5, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#5EEAD4") });
        if (!string.IsNullOrWhiteSpace(body))
            stack.Children.Add(new Label { Text = body, FontSize = 14, TextColor = Color.FromArgb("#F0FDF4"), LineBreakMode = LineBreakMode.WordWrap });
        _content.Children.Add(new Border { BackgroundColor = Color.FromArgb("#102D26"), Stroke = Color.FromArgb("#31594D"), Padding = 12, Content = stack });
    }

    private static Button MakeButton(string text, Func<Task> action)
    {
        var button = new Button { Text = text, BackgroundColor = Color.FromArgb("#10B981"), TextColor = Color.FromArgb("#03251C"), FontSize = 12, Padding = new Thickness(12, 7) };
        button.Clicked += async (_, _) =>
        {
            button.IsEnabled = false;
            try { await action(); }
            finally { button.IsEnabled = true; }
        };
        return button;
    }

    private static string TripStatus(string status) => status switch
    {
        "Planned" => "Planirana",
        "Active" => "Aktivna",
        "Paused" => "Pauza",
        "Completed" => "Završena",
        "Cancelled" => "Otkazana",
        _ => status
    };

    private static string StopStatus(string status) => status switch
    {
        "Pending" => "Čeka dolazak",
        "Arrived" => "Stigli ste",
        "Completed" => "Završeno",
        "Skipped" => "Preskočeno",
        _ => status
    };

    private static string Amount(decimal? amount, string currency)
        => amount is null ? "—" : $"{amount.Value:N2} {currency}";
    private static string Amount(decimal amount, string currency) => $"{amount:N2} {currency}";
}

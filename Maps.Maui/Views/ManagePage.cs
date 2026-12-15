using System.Text.Json;
using Maps.Maui.Services;
using Microsoft.Maui.ApplicationModel.Communication;

namespace Maps.Maui.Views;

public sealed class ManagePage : ContentPage
{
    private sealed record Row(Guid Id, string Title, string Detail, string Badge, JsonElement Data);
    private readonly MobileApiClient _api;
    private readonly bool _canUsers;
    private readonly Picker _mode = new() { Title = "Izaberite oblast", ItemsSource = new[] { "Flota", "Vozači", "Finansije", "Korisnici" }, SelectedIndex = 0 };
    private readonly VerticalStackLayout _content = new() { Padding = 14, Spacing = 10 };
    private readonly Label _status = new() { TextColor = Color.FromArgb("#A7C8BE"), FontSize = 12 };
    private List<JsonElement> _vehicles = [];
    private List<JsonElement> _drivers = [];
    private List<string> _roles = [];

    public ManagePage(MobileApiClient api, bool canUsers)
    {
        _api = api;
        _canUsers = canUsers;
        _mode.ItemsSource = canUsers
            ? new[] { "Flota", "Vozači", "Finansije", "Korisnici" }
            : new[] { "Flota", "Vozači", "Finansije" };
        Title = "Upravljanje";
        BackgroundColor = Color.FromArgb("#061B17");
        _mode.SelectedIndexChanged += async (_, _) => await LoadAsync();
        ToolbarItems.Add(new ToolbarItem("Osveži", null, async () => await LoadAsync()));
        ToolbarItems.Add(new ToolbarItem("Zatvori", null, async () => await Navigation.PopModalAsync()));
        _content.Children.Add(_mode);
        _content.Children.Add(_status);
        Content = new ScrollView { Content = _content };
    }

    protected override async void OnAppearing() { base.OnAppearing(); await LoadAsync(); }

    private async Task LoadAsync()
    {
        _content.Children.Clear();
        _content.Children.Add(_mode);
        _content.Children.Add(_status);
        var mode = _mode.SelectedItem?.ToString() ?? "Flota";
        if (mode == "Korisnici" && !_canUsers) { _status.Text = "Samo administrator može upravljati korisnicima."; return; }
        _status.Text = "Učitavanje…";
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var items = mode switch
            {
                "Vozači" => await LoadDriversAsync(timeout.Token),
                "Finansije" => await LoadCostsAsync(timeout.Token),
                "Korisnici" => await LoadUsersAsync(timeout.Token),
                _ => await LoadFleetAsync(timeout.Token)
            };
            _status.Text = $"{items.Count} stavki · {DateTime.Now:HH:mm}";
            foreach (var item in items)
            {
                var button = new Button
                {
                    Text = $"{item.Title}\n{item.Detail}\n{item.Badge}",
                    HorizontalOptions = LayoutOptions.Fill,
                    BackgroundColor = Color.FromArgb("#102D26"),
                    TextColor = item.Badge is "Na čekanju" or "Zaključan" or "Neaktivan" ? Color.FromArgb("#FDE68A") : Color.FromArgb("#F0FDF4"),
                    BorderColor = Color.FromArgb("#31594D"), BorderWidth = 1, CornerRadius = 12,
                    Padding = 12, FontSize = 13, HorizontalTextAlignment = TextAlignment.Start
                };
                button.Clicked += async (_, _) => await ActAsync(mode, item);
                _content.Children.Add(button);
            }
        }
        catch (Exception ex) { _status.Text = $"Učitavanje nije uspelo: {ex.Message}"; }
    }

    private async Task<List<Row>> LoadFleetAsync(CancellationToken token)
    {
        await LoadFleetDataAsync(token);
        return _vehicles.Where(v => Number(v, "type") != 2).Select(v =>
        {
            var driver = _drivers.FirstOrDefault(d => ReadGuid(d, "id") == ReadGuid(v, "currentDriverId"));
            var trailer = _vehicles.FirstOrDefault(t => ReadGuid(t, "id") == ReadGuid(v, "trailerId"));
            return new Row(ReadGuid(v, "id") ?? Guid.Empty,
                $"{ReadText(v, "registration")} {ReadText(v, "name")}".Trim(),
                $"Vozač: {ReadText(driver, "fullName") ?? "bez vozača"} · Prikolica: {ReadText(trailer, "registration") ?? "bez prikolice"}",
                VehicleStatus(Number(v, "status")), v);
        }).ToList();
    }

    private async Task<List<Row>> LoadDriversAsync(CancellationToken token)
    {
        await LoadFleetDataAsync(token);
        return _drivers.Select(d =>
        {
            var vehicle = _vehicles.FirstOrDefault(v => ReadGuid(v, "id") == ReadGuid(d, "currentVehicleId"));
            return new Row(ReadGuid(d, "id") ?? Guid.Empty, ReadText(d, "fullName") ?? "Vozač",
                $"{ReadText(d, "phone") ?? "bez telefona"} · {ReadText(vehicle, "registration") ?? "bez vozila"}",
                DriverStatus(Number(d, "status")), d);
        }).ToList();
    }

    private async Task<List<Row>> LoadCostsAsync(CancellationToken token)
    {
        await LoadFleetDataAsync(token);
        var costs = await _api.GetOperationsCostsAsync(token) ?? [];
        return costs.Where(c => Number(c, "status") == 0).Select(c =>
        {
            var driver = _drivers.FirstOrDefault(d => ReadGuid(d, "id") == ReadGuid(c, "driverId"));
            var amount = c.TryGetProperty("amount", out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDecimal() : 0;
            var category = Number(c, "category") switch { 0 => "Gorivo", 1 => "Putarina", 2 => "Granica", 3 => "Parking", 4 => "Čekanje", 5 => "Trajekt", _ => "Trošak" };
            return new Row(ReadGuid(c, "id") ?? Guid.Empty, $"{category} · {amount:N2} {ReadText(c, "currency") ?? "EUR"}",
                $"{ReadText(driver, "fullName") ?? "Vozač"} · {ReadText(c, "notes") ?? "Bez napomene"}", "Na čekanju", c);
        }).ToList();
    }

    private async Task<List<Row>> LoadUsersAsync(CancellationToken token)
    {
        var response = await _api.GetAdminUsersAsync(token);
        if (response is not { ValueKind: JsonValueKind.Object } json) return [];
        _roles = json.TryGetProperty("roles", out var roles) && roles.ValueKind == JsonValueKind.Array
            ? roles.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList()
            : ["Administrator", "Dispatcher", "Driver", "Moderator"];
        return json.TryGetProperty("users", out var users) && users.ValueKind == JsonValueKind.Array
            ? users.EnumerateArray().Select(u =>
            {
                var id = ReadGuid(u, "id") ?? Guid.Empty;
                var userRoles = u.TryGetProperty("roles", out var r) && r.ValueKind == JsonValueKind.Array
                    ? string.Join(", ", r.EnumerateArray().Select(x => x.GetString()).Where(x => x is not null))
                    : "bez role";
                var active = IsTrue(u, "isActive");
                var locked = IsTrue(u, "isLocked");
                return new Row(id, ReadText(u, "displayName") ?? ReadText(u, "email") ?? "Nalog",
                    $"{ReadText(u, "email")} · {userRoles}", locked ? "Zaključan" : active ? "Aktivan" : "Neaktivan", u);
            }).ToList() : [];
    }

    private async Task LoadFleetDataAsync(CancellationToken token)
    {
        var vehiclesTask = _api.GetBusinessVehiclesAsync(token);
        var driversTask = _api.GetBusinessDriversAsync(token);
        await Task.WhenAll(vehiclesTask, driversTask);
        _vehicles = vehiclesTask.Result ?? [];
        _drivers = driversTask.Result ?? [];
    }

    private async Task ActAsync(string mode, Row row)
    {
        try
        {
            if (mode == "Vozači")
            {
                var phone = ReadText(row.Data, "phone");
                if (!string.IsNullOrWhiteSpace(phone) && PhoneDialer.Default.IsSupported) PhoneDialer.Default.Open(phone);
            }
            else if (mode == "Flota") await ChangeAssignmentAsync(row);
            else if (mode == "Finansije") await DecideCostAsync(row);
            else if (mode == "Korisnici") await ChangeUserAsync(row);
        }
        catch (Exception ex) { await DisplayAlert("Upravljanje", ex.Message, "Zatvori"); }
    }

    private async Task ChangeAssignmentAsync(Row vehicle)
    {
        var action = await DisplayActionSheet(vehicle.Title, "Otkaži", null, "Promeni vozača", "Promeni prikolicu");
        Guid? driverId = ReadGuid(vehicle.Data, "currentDriverId");
        Guid? trailerId = ReadGuid(vehicle.Data, "trailerId");
        if (action == "Promeni vozača")
        {
            var options = _drivers.Select(d => (Id: ReadGuid(d, "id"), Name: ReadText(d, "fullName") ?? "Vozač")).Where(x => x.Id is not null).ToList();
            var choice = await DisplayActionSheet("Izaberite vozača", "Otkaži", null, new[] { "Bez vozača" }.Concat(options.Select(x => x.Name)).ToArray());
            if (choice == "Otkaži" || string.IsNullOrWhiteSpace(choice)) return;
            driverId = choice == "Bez vozača" ? null : options.First(x => x.Name == choice).Id;
        }
        else if (action == "Promeni prikolicu")
        {
            var options = _vehicles.Where(v => Number(v, "type") == 2).Select(v => (Id: ReadGuid(v, "id"), Name: ReadText(v, "registration") ?? "Prikolica")).Where(x => x.Id is not null).ToList();
            var choice = await DisplayActionSheet("Izaberite prikolicu", "Otkaži", null, new[] { "Bez prikolice" }.Concat(options.Select(x => x.Name)).ToArray());
            if (choice == "Otkaži" || string.IsNullOrWhiteSpace(choice)) return;
            trailerId = choice == "Bez prikolice" ? null : options.First(x => x.Name == choice).Id;
        }
        else return;
        await _api.PutJsonAsync($"api/business/vehicles/{vehicle.Id:D}/assignment", new { driverId, trailerId });
        await LoadAsync();
    }

    private async Task DecideCostAsync(Row cost)
    {
        var receiptId = ReadGuid(cost.Data, "receiptFileId");
        var actions = receiptId is null ? new[] { "Odobri", "Odbij" } : new[] { "Pogledaj račun", "Odobri", "Odbij" };
        var choice = await DisplayActionSheet(cost.Title, "Otkaži", null, actions);
        if (choice == "Pogledaj račun" && receiptId is { } id) { await _api.OpenStoredFileAsync(id, "Račun"); return; }
        if (choice is not ("Odobri" or "Odbij")) return;
        await _api.UpdateCostStatusAsync(cost.Id, choice == "Odobri" ? "Approved" : "Rejected");
        await LoadAsync();
    }

    private async Task ChangeUserAsync(Row user)
    {
        var active = IsTrue(user.Data, "isActive");
        var locked = IsTrue(user.Data, "isLocked");
        var currentRoles = user.Data.TryGetProperty("roles", out var r) && r.ValueKind == JsonValueKind.Array
            ? r.EnumerateArray().Select(x => x.GetString() ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var actions = new List<string> { active ? "Deaktiviraj nalog" : "Aktiviraj nalog", locked ? "Otključaj nalog" : "Zaključaj nalog" };
        actions.AddRange(_roles.Select(role => currentRoles.Contains(role) ? $"Ukloni rolu: {role}" : $"Dodeli rolu: {role}"));
        var choice = await DisplayActionSheet(user.Title, "Otkaži", null, actions.ToArray());
        if (string.IsNullOrWhiteSpace(choice) || choice == "Otkaži") return;
        if (choice == actions[0]) await _api.ToggleUserActiveAsync(user.Id);
        else if (choice == actions[1]) await _api.ToggleUserLockAsync(user.Id);
        else
        {
            var roleIndex = actions.IndexOf(choice) - 2;
            if (roleIndex < 0) return;
            var role = _roles[roleIndex];
            await _api.SetUserRoleAsync(user.Id, role, !currentRoles.Contains(role));
        }
        await LoadAsync();
    }

    private static int Number(JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : -1;
    private static Guid? ReadGuid(JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String && Guid.TryParse(p.GetString(), out var id) ? id : null;
    private static string? ReadText(JsonElement? e, string key) => e is { ValueKind: JsonValueKind.Object } v && v.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
    private static bool IsTrue(JsonElement e, string key) => e.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.True;
    private static string VehicleStatus(int s) => s switch { 0 => "Aktivno", 1 => "Neaktivno", 2 => "Servis", 3 => "Van upotrebe", _ => "Status —" };
    private static string DriverStatus(int s) => s switch { 0 => "Aktivan", 1 => "Neaktivan", 2 => "Odmor", 3 => "Suspendovan", _ => "Status —" };
}

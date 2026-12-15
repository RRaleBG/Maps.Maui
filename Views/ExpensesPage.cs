using Maps.Maui.Models;
using Maps.Maui.Services;

namespace Maps.Maui.Views;

/// <summary>Native list of trip expenses, receipt links and locally queued submissions.</summary>
public sealed class ExpensesPage : ContentPage
{
    private readonly MobileApiClient _api;
    private readonly ExpenseQueueService _queue;
    private readonly VerticalStackLayout _content = new() { Padding = 16, Spacing = 10 };
    private readonly Label _status = new() { TextColor = Color.FromArgb("#A7C8BE"), FontSize = 12 };

    public ExpensesPage(MobileApiClient api, ExpenseQueueService queue)
    {
        _api = api;
        _queue = queue;
        Title = "Troškovi";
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
        _status.Text = "Učitavanje troškova…";
        try
        {
            _ = await _queue.SyncAsync();
            var portal = await _api.GetDriverPortalAsync();
            var costs = (portal?.Trips ?? [])
                .SelectMany(x => x.Costs ?? [])
                .Concat(portal?.Financial?.Costs ?? [])
                .GroupBy(x => x.Id).Select(x => x.First())
                .OrderByDescending(x => x.At).ToArray();
            var pending = await _queue.GetPendingDraftsAsync();
            AddCard("PREGLED", $"Evidentirano: {costs.Length} · Čeka slanje: {pending.Count}");
            if (pending.Count > 0)
            {
                AddHeader("NA ČEKANJU · SAČUVANO NA TELEFONU");
                foreach (var draft in pending)
                    AddCard(Category(draft.Category), $"{draft.Amount:N2} {draft.Currency} · {draft.IncurredAt.ToLocalTime():dd.MM.yyyy HH:mm}\n" +
                        string.Join(" · ", new[] { draft.Location, draft.Notes }.Where(x => !string.IsNullOrWhiteSpace(x))));
            }
            AddHeader("TROŠKOVI SA SERVERA");
            if (costs.Length == 0) AddCard("Nema troškova", "Evidentirani troškovi će se prikazati ovde.");
            foreach (var cost in costs)
            {
                var detail = $"{cost.Amount:N2} {cost.Currency} · {cost.At.ToLocalTime():dd.MM.yyyy HH:mm}\n" +
                    $"{Payment(cost.PaymentMethod, cost.CardLabel)} · {Status(cost.Status)}" +
                    (string.IsNullOrWhiteSpace(cost.Location) ? string.Empty : $"\n{cost.Location}") +
                    (string.IsNullOrWhiteSpace(cost.Notes) ? string.Empty : $"\n{cost.Notes}");
                var stack = new VerticalStackLayout { Spacing = 5 };
                stack.Children.Add(new Label { Text = Category(cost.Category), TextColor = Color.FromArgb("#5EEAD4"), FontSize = 11, FontAttributes = FontAttributes.Bold });
                stack.Children.Add(new Label { Text = detail, TextColor = Color.FromArgb("#F0FDF4"), FontSize = 13 });
                if (cost.ReceiptFileId is { } receiptId)
                {
                    var receipt = new Button { Text = "Otvori račun", BackgroundColor = Color.FromArgb("#16483B"), TextColor = Color.FromArgb("#D1FAE5"), FontSize = 12 };
                    receipt.Clicked += async (_, _) =>
                    {
                        try { await _api.OpenStoredFileAsync(receiptId, "Račun"); }
                        catch (Exception ex) { await DisplayAlert("Račun", ex.Message, "Zatvori"); }
                    };
                    stack.Children.Add(receipt);
                }
                _content.Children.Add(new Border { BackgroundColor = Color.FromArgb("#102D26"), Stroke = Color.FromArgb("#31594D"), Padding = 12, Content = stack });
            }
            _status.Text = $"Osveženo {DateTime.Now:HH:mm}";
        }
        catch (Exception ex) { _status.Text = $"Troškovi nisu učitani: {ex.Message}"; }
    }

    private void AddHeader(string text)
        => _content.Children.Add(new Label { Text = text, TextColor = Color.FromArgb("#5EEAD4"), FontSize = 11, CharacterSpacing = 1.2, FontAttributes = FontAttributes.Bold });

    private void AddCard(string title, string detail)
    {
        var stack = new VerticalStackLayout { Spacing = 4 };
        stack.Children.Add(new Label { Text = title, TextColor = Color.FromArgb("#5EEAD4"), FontAttributes = FontAttributes.Bold, FontSize = 12 });
        stack.Children.Add(new Label { Text = detail, TextColor = Color.FromArgb("#F0FDF4"), FontSize = 13 });
        _content.Children.Add(new Border { BackgroundColor = Color.FromArgb("#102D26"), Stroke = Color.FromArgb("#31594D"), Padding = 12, Content = stack });
    }

    private static string Category(string value) => value switch
    {
        "Fuel" => "Gorivo",
        "Toll" => "Putarina",
        "Parking" => "Parking",
        "Maintenance" => "Servis",
        "AdBlue" => "AdBlue",
        "Food" => "Hrana",
        "Accommodation" => "Smeštaj",
        "Border" => "Granica",
        "Ferry" => "Trajekt",
        "Waiting" => "Čekanje",
        _ => "Ostalo"
    };

    private static string Payment(string? method, string? card) =>
        (method switch { "cash" => "Gotovina", "fuel-card" => "Fuel kartica", "company-card" => "Službena kartica", _ => "Plaćanje nije navedeno" }) +
        (string.IsNullOrWhiteSpace(card) ? string.Empty : $" ({card})");

    private static string Status(string value) => value switch
    {
        "Approved" => "Odobreno",
        "Rejected" => "Odbijeno",
        "Paid" => "Isplaćeno",
        _ => "Na proveri"
    };
}

using System.Text.Json;

namespace Maps.Maui.Views;

public sealed record NativeDataRow(string Title, string Subtitle, string Details);

/// <summary>Reusable native list/detail page for trips, orders and operational records.</summary>
public sealed class NativeDataListPage : ContentPage
{
    private readonly IReadOnlyList<NativeDataRow> _rows;

    public NativeDataListPage(string title, IReadOnlyList<NativeDataRow> rows)
    {
        _rows = rows;
        Title = title;
        BackgroundColor = Color.FromArgb("#061B17");

        var heading = new Label
        {
            Text = title,
            FontSize = 25,
            FontAttributes = FontAttributes.Bold,
            TextColor = Color.FromArgb("#F0FDF4"),
            Margin = new Thickness(18, 18, 18, 6)
        };
        var count = new Label
        {
            Text = $"{rows.Count} stavki",
            FontSize = 12,
            TextColor = Color.FromArgb("#5EEAD4"),
            Margin = new Thickness(18, 0, 18, 12)
        };
        var list = new CollectionView
        {
            ItemsSource = _rows,
            SelectionMode = SelectionMode.Single,
            EmptyView = new Label
            {
                Text = "Nema dostupnih podataka.",
                TextColor = Color.FromArgb("#A7C8BE"),
                HorizontalTextAlignment = TextAlignment.Center,
                VerticalTextAlignment = TextAlignment.Center
            },
            ItemTemplate = new DataTemplate(() =>
            {
                var titleLabel = new Label { FontSize = 16, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#F0FDF4") };
                titleLabel.SetBinding(Label.TextProperty, nameof(NativeDataRow.Title));
                var subtitleLabel = new Label { FontSize = 12, TextColor = Color.FromArgb("#A7C8BE"), LineBreakMode = LineBreakMode.TailTruncation };
                subtitleLabel.SetBinding(Label.TextProperty, nameof(NativeDataRow.Subtitle));
                var stack = new VerticalStackLayout { Spacing = 5, Children = { titleLabel, subtitleLabel } };
                return new Border
                {
                    BackgroundColor = Color.FromArgb("#102D26"),
                    Stroke = Color.FromArgb("#31594D"),
                    Padding = new Thickness(14, 12),
                    Margin = new Thickness(14, 5),
                    Content = stack
                };
            })
        };
        list.SelectionChanged += async (_, args) =>
        {
            if (args.CurrentSelection.FirstOrDefault() is NativeDataRow selected)
                await DisplayAlert(selected.Title, selected.Details, "Zatvori");
            list.SelectedItem = null;
        };

        Content = new Grid
        {
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) },
            Children =
            {
                heading,
                count,
                list
            }
        };
        Grid.SetRow(count, 1);
        Grid.SetRow(list, 2);
    }

    public static IReadOnlyList<NativeDataRow> FromJson(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
            return element.EnumerateArray().Select((item, index) => CreateRow(item, index + 1)).ToArray();
        if (element.ValueKind == JsonValueKind.Object)
            return [CreateRow(element, 1)];
        return [];
    }

    private static NativeDataRow CreateRow(JsonElement item, int index)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            var value = item.ToString();
            return new NativeDataRow($"Stavka {index}", value, value);
        }

        var properties = item.EnumerateObject().ToArray();
        var title = FirstString(item, "tripNumber", "orderNumber", "number", "name", "title", "route", "id")
            ?? $"Stavka {index}";
        var subtitle = string.Join(" · ", properties
            .Where(p => !new[] { "id", "tripId", "orderId", "companyId" }.Contains(p.Name, StringComparer.OrdinalIgnoreCase))
            .Take(4)
            .Select(p => $"{p.Name}: {ShortValue(p.Value)}"));
        return new NativeDataRow(title, subtitle, JsonSerializer.Serialize(item, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static string? FirstString(JsonElement item, params string[] names)
    {
        foreach (var name in names)
        {
            if (!item.TryGetProperty(name, out var value)) continue;
            var text = ShortValue(value);
            if (!string.IsNullOrWhiteSpace(text)) return text;
        }
        return null;
    }

    private static string ShortValue(JsonElement value)
        => value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? string.Empty,
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.ToString(),
            JsonValueKind.Object => "Detalji",
            JsonValueKind.Array => $"{value.GetArrayLength()} stavki",
            _ => string.Empty
        };
}

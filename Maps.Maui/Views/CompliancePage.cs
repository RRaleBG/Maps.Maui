using Microsoft.Maui.Graphics;

namespace Maps.Maui.Views;

/// <summary>
/// Native entry point for Polish transport-monitoring workflows.
/// RMPD and SENT-GEO are intentionally separate because they have different
/// declarations, lifecycle events and PUESC integration contracts.
/// </summary>
public sealed class CompliancePage : ContentPage
{
    private static readonly Color Surface = Color.FromArgb("#102D26");
    private static readonly Color BorderColor = Color.FromArgb("#31594D");
    private static readonly Color Text = Color.FromArgb("#F0FDF4");
    private static readonly Color Muted = Color.FromArgb("#A7C8BE");
    private static readonly Color Accent = Color.FromArgb("#5EEAD4");
    private readonly bool _fleetMode;

    public CompliancePage(bool fleetMode)
    {
        _fleetMode = fleetMode;
        Title = "Poljska · SENT / RMPD";
        BackgroundColor = Color.FromArgb("#061B17");

        var content = new VerticalStackLayout { Padding = 16, Spacing = 14 };
        content.Children.Add(new Label
        {
            Text = "POLJSKA · USKLAĐENOST PREVOZA",
            TextColor = Accent,
            FontSize = 11,
            CharacterSpacing = 1.2,
            FontAttributes = FontAttributes.Bold
        });
        content.Children.Add(new Label
        {
            Text = fleetMode ? "Nadzor flote" : "Prijave i praćenje prevoza",
            TextColor = Text,
            FontSize = 24,
            FontAttributes = FontAttributes.Bold
        });
        content.Children.Add(new Label
        {
            Text = fleetMode
                ? "Pregled RMPD i SENT-GEO obaveza za vozila i aktivne transporte."
                : "Pregled prijava i obaveza koje se odnose na vašu dodeljenu turu.",
            TextColor = Muted,
            FontSize = 13
        });

        content.Children.Add(BuildModule(
            "RMPD",
            "Prijava međunarodnog drumskog prevoza",
            "Odvojeni tok za podatke o prevozniku, vozilu, vozaču, relaciji i referentnom broju prijave.",
            "RMPD integracija nije povezana sa serverom.",
            "RMPD"));
        content.Children.Add(BuildModule(
            "SENT-GEO",
            "Praćenje robe i geolokacije",
            "Odvojeni tok za SENT prijavu, identifikator robe, referentni broj i praćenje GPS događaja.",
            "SENT-GEO integracija nije povezana sa serverom.",
            "SENT-GEO"));

        var note = new Border
        {
            BackgroundColor = Color.FromArgb("#302D2414"),
            Stroke = Color.FromArgb("#8B6B36"),
            Padding = 13,
            Content = new VerticalStackLayout
            {
                Spacing = 6,
                Children =
                {
                    new Label { Text = "STATUS INTEGRACIJE", TextColor = Color.FromArgb("#FDE68A"), FontSize = 10, CharacterSpacing = 1, FontAttributes = FontAttributes.Bold },
                    new Label
                    {
                        Text = "Automatsko slanje, status prijave i PUESC referentni brojevi biće aktivirani kada ProMap Cargo server izloži potvrđene RMPD i SENT-GEO API ugovore. Aplikacija neće prikazivati prijavu kao poslatu bez potvrde servera.",
                        TextColor = Text,
                        FontSize = 12,
                        LineBreakMode = LineBreakMode.WordWrap
                    }
                }
            }
        };
        content.Children.Add(note);

        content.Children.Add(new Label
        {
            Text = "GPS izvor: postojeća native GPS telemetrija ProMap Cargo aplikacije. RMPD i SENT-GEO ostaju odvojeni procesi.",
            TextColor = Muted,
            FontSize = 11
        });

        Content = new ScrollView { Content = content };
        ToolbarItems.Add(new ToolbarItem("Zatvori", null, async () => await Navigation.PopModalAsync()));
    }

    private static View BuildModule(string code, string title, string description, string status, string tag)
    {
        var stack = new VerticalStackLayout { Spacing = 8 };
        stack.Children.Add(new Label
        {
            Text = code,
            TextColor = Accent,
            FontSize = 12,
            CharacterSpacing = 1.4,
            FontAttributes = FontAttributes.Bold
        });
        stack.Children.Add(new Label { Text = title, TextColor = Text, FontSize = 17, FontAttributes = FontAttributes.Bold });
        stack.Children.Add(new Label { Text = description, TextColor = Muted, FontSize = 12, LineBreakMode = LineBreakMode.WordWrap });
        stack.Children.Add(new Label { Text = status, TextColor = Color.FromArgb("#FDE68A"), FontSize = 11, FontAttributes = FontAttributes.Bold });
        return new Border { BackgroundColor = Surface, Stroke = BorderColor, Padding = 14, Content = stack };
    }
}

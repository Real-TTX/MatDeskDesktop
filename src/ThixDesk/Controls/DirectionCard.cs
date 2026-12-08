using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;

namespace ThixDesk.Controls;

/// <summary>Which way a connection goes, seen from THIS computer: <see cref="Incoming"/> somebody comes to this PC, <see cref="Outgoing"/> this PC goes to another one.</summary>
public enum Direction
{
    /// <summary>"Zugriff auf diesen PC erlauben": the other computer is the one that looks at this one.</summary>
    Incoming,

    /// <summary>"Anderen PC fernsteuern": this computer looks at (or steers) another one.</summary>
    Outgoing,
}

/// <summary>
/// A card of the start page that stands for ONE direction (docs/thixdesk-plan.md, step 10 D): its own tint (<see cref="Directions.ToneOf"/>: the incoming side is blue, the outgoing side the accent), its
/// own heading ("Zugriff auf diesen PC erlauben" / "Anderen PC fernsteuern") and a small strip that draws the way - "Anderer PC → Dieser PC" or "Dieser PC → Anderer PC" with the arrow between two monitors,
/// the end that is THIS computer outlined in the colour of the card. Nobody has to read to see which side is which. The tint is MatDesktop's (never a colour of its own), light and dark.
/// </summary>
public static class DirectionCard
{
    /// <summary>The heading of a direction: what the user does there.</summary>
    public static string Heading(Direction direction) => direction == Direction.Incoming ? "Zugriff auf diesen PC erlauben" : "Anderen PC fernsteuern";

    /// <summary>The words of the strip: where it starts and where it ends.</summary>
    public static (string From, string To) Ends(Direction direction) => direction == Direction.Incoming ? ("Anderer PC", "Dieser PC") : ("Dieser PC", "Anderer PC");

    /// <summary>The card: tinted head (icon, heading, the way, a line of what it is for), then the content. <paramref name="name"/> is what a screen reader says of it.</summary>
    public static Border Build(Direction direction, string subtitle, IEnumerable<Control> content, out Border head)
    {
        var tone = Directions.ToneOf(direction);
        var (from, to) = Ends(direction);
        var icon = Ui.IconTile(direction == Direction.Incoming ? "arrow-down" : "arrow-up", 44, 22, "Mat.Surface", Tones.Text(tone));
        var title = new TextBlock { Text = Heading(direction), FontSize = MatTokens.Type.FsXl, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        title.Use(TextBlock.ForegroundProperty, Tones.Text(tone));
        var way = Way(direction, tone, from, to);
        var note = new TextBlock { Text = subtitle, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Left };
        note.Use(TextBlock.ForegroundProperty, "Mat.Text");

        var heading = new DockPanel();
        heading.Children.Add(Ui.Docked(icon, Dock.Left));
        heading.Children.Add(new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Spacing = 6, Children = { title, way } });
        head = new Border { Padding = new Thickness(24, 18, 24, 16), Child = new StackPanel { Spacing = 10, Children = { heading, note } } };
        head.Use(Border.BackgroundProperty, Tones.Background(tone));
        AutomationProperties.SetName(head, Heading(direction));

        var body = new StackPanel { Margin = new Thickness(24, 20, 24, 24) };
        foreach (var control in content)
        {
            body.Children.Add(control);
        }

        var card = new Border { Child = new StackPanel { Children = { head, body } }, ClipToBounds = true, VerticalAlignment = VerticalAlignment.Top }.Themed("MatCard");
        card.Padding = new Thickness(0);
        card.Use(Border.BorderBrushProperty, Tones.Strong(tone));
        card.BorderThickness = new Thickness(1.5);
        return card;
    }

    // "[monitor] Anderer PC  →  [monitor] Dieser PC": the end that is this computer is the strong one.
    private static Control Way(Direction direction, Tone tone, string from, string to)
    {
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        strip.Children.Add(End("monitor", from, strong: direction == Direction.Outgoing, tone));
        var arrow = new MatIcon { Icon = "arrow-right", Size = 18, VerticalAlignment = VerticalAlignment.Center };
        arrow.Use(MatIcon.ForegroundProperty, Tones.Strong(tone));
        strip.Children.Add(arrow);
        strip.Children.Add(End("monitor", to, strong: direction == Direction.Incoming, tone));
        AutomationProperties.SetName(strip, $"{from} nach {to}");
        return strip;
    }

    private static Control End(string icon, string text, bool strong, Tone tone)
    {
        var label = new TextBlock { Text = text, FontSize = 12.5, FontWeight = strong ? FontWeight.SemiBold : FontWeight.Normal, VerticalAlignment = VerticalAlignment.Center };
        var glyph = new MatIcon { Icon = icon, Size = 15, VerticalAlignment = VerticalAlignment.Center };
        var pill = new Border
        {
            CornerRadius = new CornerRadius(999),
            Padding = new Thickness(9, 3, 11, 3),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { glyph, label } },
        };
        if (strong)
        {
            pill.Use(Border.BackgroundProperty, "Mat.Surface");
            pill.Use(Border.BorderBrushProperty, Tones.Strong(tone));
            pill.BorderThickness = new Thickness(1.5);
            label.Use(TextBlock.ForegroundProperty, Tones.Text(tone));
            glyph.Use(MatIcon.ForegroundProperty, Tones.Text(tone));
        }
        else
        {
            pill.BorderThickness = new Thickness(1.5);
            pill.Use(Border.BorderBrushProperty, "Mat.Border");
            label.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
            glyph.Use(MatIcon.ForegroundProperty, "Mat.TextMuted");
        }

        return pill;
    }
}

/// <summary>The tone of a direction (one place, so that the page, the tabs and the tests agree).</summary>
public static class Directions
{
    public static Tone ToneOf(Direction direction) => direction == Direction.Incoming ? Tone.Info : Tone.Accent;
}

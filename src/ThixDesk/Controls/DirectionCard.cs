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
    /// <summary>"Zugriff auf diesen PC": the other computer is the one that looks at this one.</summary>
    Incoming,

    /// <summary>"Anderen PC fernsteuern": this computer looks at (or steers) another one.</summary>
    Outgoing,
}

/// <summary>
/// A flat tile of the start page that stands for ONE direction (docs/thixdesk-plan.md, step 10 D; compact since the start page was rebuilt): its own tint (<see cref="Directions.ToneOf"/>: the incoming
/// side is blue, the outgoing side the accent) in the line around it and in its head, the arrow of the direction (↓ comes in, ↑ goes out; its tip and its name for a screen reader say the way, "Anderer PC
/// → Dieser PC" / "Dieser PC → Anderer PC"), the heading ("Zugriff auf diesen PC" / "Anderen PC fernsteuern") and, in the head, what belongs to it (a state, a switch, the server). The body holds two or three
/// short rows. Nobody has to read to see which side is which. The tint is MatDesktop's (never a colour of its own), light and dark.
/// </summary>
public static class DirectionCard
{
    /// <summary>The heading of a direction: what the user does there.</summary>
    public static string Heading(Direction direction) => direction == Direction.Incoming ? "Zugriff auf diesen PC" : "Anderen PC fernsteuern";

    /// <summary>The way of a direction: where it starts and where it ends.</summary>
    public static (string From, string To) Ends(Direction direction) => direction == Direction.Incoming ? ("Anderer PC", "Dieser PC") : ("Dieser PC", "Anderer PC");

    /// <summary>
    /// The tile: a tinted head (the arrow, the heading, <paramref name="beside"/> right after the heading - it wraps under it where the tile is narrow - and <paramref name="right"/> at the right end), then the
    /// rows of <paramref name="content"/>.
    /// </summary>
    public static Border Build(Direction direction, IEnumerable<Control> content, out Border head, Control? beside = null, Control? right = null)
    {
        var tone = Directions.ToneOf(direction);
        var (from, to) = Ends(direction);
        var arrow = Ui.IconTile(direction == Direction.Incoming ? "arrow-down" : "arrow-up", 28, 16, "Mat.Surface", Tones.Text(tone));
        arrow.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(arrow, $"{from} nach {to}");
        ToolTip.SetTip(arrow, $"{from} → {to}");
        var title = new TextBlock { Text = Heading(direction), FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        title.Use(TextBlock.ForegroundProperty, Tones.Text(tone));

        var middle = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        middle.Children.Add(new Border { Child = title, MinHeight = 30 });
        if (beside is not null)
        {
            beside.VerticalAlignment = VerticalAlignment.Center;
            middle.Children.Add(new Border { Child = beside, MinHeight = 30 });
        }

        // the heading at the left, what belongs to it at the right - under it where the tile is narrow
        var left = new DockPanel { Children = { Ui.Docked(arrow, Dock.Left), middle } };
        Control heading = right is null ? left : new SplitRow(left, right) { Gap = 10 };
        head = new Border { Padding = new Thickness(12, 4, 10, 4), MinHeight = 40, Child = heading };
        head.Use(Border.BackgroundProperty, Tones.Background(tone));
        AutomationProperties.SetName(head, Heading(direction));

        var body = new StackPanel { Margin = new Thickness(14, 8, 14, 10), Spacing = 6 };
        foreach (var control in content)
        {
            body.Children.Add(control);
        }

        var card = new Border { Child = new DockPanel { Children = { Ui.Docked(head, Dock.Top), body } }, ClipToBounds = true }.Themed("MatCard");
        card.Padding = new Thickness(0);
        card.Use(Border.BorderBrushProperty, Tones.Strong(tone));
        card.BorderThickness = new Thickness(1.5);
        return card;
    }
}

/// <summary>The tone of a direction (one place, so that the page, the tabs and the tests agree).</summary>
public static class Directions
{
    public static Tone ToneOf(Direction direction) => direction == Direction.Incoming ? Tone.Info : Tone.Accent;
}

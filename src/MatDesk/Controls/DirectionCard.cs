using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using MatDesk.Look;

namespace MatDesk.Controls;

/// <summary>Which way a connection goes, seen from THIS computer: <see cref="Incoming"/> somebody comes to this PC, <see cref="Outgoing"/> this PC goes to another one.</summary>
public enum Direction
{
    /// <summary>"Zugriff auf diesen PC": the other computer is the one that looks at this one.</summary>
    Incoming,

    /// <summary>"Anderen PC fernsteuern": this computer looks at (or steers) another one.</summary>
    Outgoing,
}

/// <summary>
/// A tile of the start page that stands for ONE direction (docs/matdesk-plan.md, step 10 D; compact since the start page was rebuilt, calm since the polish of 0.7): a card on the page with a soft
/// shadow (<see cref="DeskLook.Card"/>, no line around it), and in its head the mark of the direction - a rounded tile in the direction's own tint (<see cref="Directions.ToneOf"/>: the incoming side
/// blue, the outgoing side the accent) with the arrow of the way (↓ comes in, ↑ goes out; its tip and its name for a screen reader say the way, "Anderer PC → Dieser PC" / "Dieser PC → Anderer PC") -,
/// the heading ("Zugriff auf diesen PC" / "Anderen PC fernsteuern") and what belongs to it (a state, a switch, the server). The body holds two or three short rows. Nobody has to read to see which side
/// is which. The tint is MatDesktop's (never a colour of its own), light and dark.
/// </summary>
public static class DirectionCard
{
    /// <summary>The heading of a direction: what the user does there.</summary>
    public static string Heading(Direction direction) => direction == Direction.Incoming ? T("Zugriff auf diesen PC", "Access to this PC") : T("Anderen PC fernsteuern", "Control another PC");

    /// <summary>The way of a direction: where it starts and where it ends.</summary>
    public static (string From, string To) Ends(Direction direction) => direction == Direction.Incoming ? (T("Anderer PC", "Other PC"), T("Dieser PC", "This PC")) : (T("Dieser PC", "This PC"), T("Anderer PC", "Other PC"));

    /// <summary>
    /// The tile: a head in ONE line (the mark, the heading, <paramref name="beside"/> right after the heading - it gets the room that is left and its words end in "…" where that is too little - and
    /// <paramref name="right"/> at the right end), then the rows of <paramref name="content"/>. <paramref name="title"/> is the heading (a narrow tile sets it smaller, <see cref="SetNarrow"/>),
    /// <paramref name="mark"/> the tinted tile of the arrow.
    /// </summary>
    public static Border Build(Direction direction, IEnumerable<Control> content, out Border head, out TextBlock title, out Border mark, Control? beside = null, Control? right = null)
    {
        var tone = Directions.ToneOf(direction);
        var (from, to) = Ends(direction);
        var arrow = mark = Ui.IconTile(direction == Direction.Incoming ? "arrow-down" : "arrow-up", 30, 16, Tones.Background(tone), Tones.Text(tone));
        arrow.CornerRadius = new CornerRadius(9);
        arrow.VerticalAlignment = VerticalAlignment.Center;
        arrow.Margin = new Thickness(0, 0, 10, 0);
        AutomationProperties.SetName(arrow, F("{0} nach {1}", "{0} to {1}", from, to));
        ToolTip.SetTip(arrow, $"{from} → {to}");
        title = new TextBlock { Text = Heading(direction), FontSize = DeskLook.Type.Card, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        title.Use(TextBlock.ForegroundProperty, "Mat.Text");
        ToolTip.SetTip(title, Heading(direction));

        // the heading at the left, what belongs to it at the right: one line, whatever the width (what is beside the heading gives way first)
        var line = new DockPanel { MinHeight = 32 };
        if (right is not null)
        {
            right.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Add(Ui.Docked(new Border { Margin = new Thickness(10, 0, 0, 0), Child = right }, Dock.Right));
        }

        line.Children.Add(Ui.Docked(arrow, Dock.Left));
        if (beside is not null)
        {
            beside.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Add(Ui.Docked(title, Dock.Left));
            line.Children.Add(beside);
        }
        else
        {
            line.Children.Add(title);
        }

        head = new Border { Padding = new Thickness(16, 10, 14, 0), Child = line };
        head.Use(Border.BackgroundProperty, "Mat.Surface");
        AutomationProperties.SetName(head, Heading(direction));

        var body = new StackPanel { Margin = new Thickness(16, 8, 16, 10), Spacing = 6 };
        foreach (var control in content)
        {
            body.Children.Add(control);
        }

        var card = DeskLook.Card(new DockPanel { Children = { Ui.Docked(head, Dock.Top), body } }, new Thickness(0));
        head.CornerRadius = new CornerRadius(DeskLook.CardRadius, DeskLook.CardRadius, 0, 0);
        return card;
    }

    /// <summary>A narrow tile (its rows show their short forms) takes a smaller heading, so that the head stays in one line.</summary>
    public static void SetNarrow(TextBlock title, bool narrow)
    {
        title.FontSize = narrow ? MatTokens.Type.FsMd : DeskLook.Type.Card;
        title.Margin = new Thickness(0, 0, narrow ? 6 : 10, 0);
    }
}

/// <summary>The tone of a direction (one place, so that the page, the tabs and the tests agree).</summary>
public static class Directions
{
    public static Tone ToneOf(Direction direction) => direction == Direction.Incoming ? Tone.Info : Tone.Accent;
}

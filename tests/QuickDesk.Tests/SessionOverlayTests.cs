using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent.Overlay;
using QuickDesk.Business;
using ThixDesk.Share;

namespace QuickDesk.Tests;

/// <summary>
/// The red frame and the bar after step 12 (docs/thixdesk-plan.md, "Hinweis am PC"): Mat.Agent's <see cref="OverlayLayout"/> places them - the frame and the bar on the monitor the viewer sees
/// (the host's ViewedMonitor), at most 40 % of its width, a small hint with the same words on every other monitor -, laid out again when the monitors or the monitor that is seen change, not when
/// only the words change; the bar stays the window "Beenden" is on.
/// </summary>
public sealed class SessionOverlayTests
{
    // Two monitors: the primary 1920 x 1080 at 100 %, right of it 2560 x 1440 at 150 % (physical pixels).
    private static readonly OverlayRect Left = new(0, 0, 1920, 1080);
    private static readonly OverlayRect Right = new(1920, 0, 2560, 1440);

#pragma warning disable CS0618 // Avalonia marks the constructor of Screen as one for platforms: the tests are one.
    private static Screen ScreenOf(OverlayRect area, double scaling, bool primary)
    {
        var bounds = new PixelRect(area.X, area.Y, area.Width, area.Height);
        return new Screen(scaling, bounds, bounds, primary);
    }
#pragma warning restore CS0618

    private static (SessionOverlay Overlay, List<Screen> Screens, Func<int> Ends) Make()
    {
        var screens = new List<Screen> { ScreenOf(Left, 1.0, primary: true), ScreenOf(Right, 1.5, primary: false) };
        var ends = 0;
        var overlay = new SessionOverlay(() => screens, () => ends++);
        return (overlay, screens, () => ends);
    }

    private static OverlayPiece PieceOf(SessionOverlay overlay, OverlayPart part) => overlay.Pieces.Single(placed => placed.Piece.Part == part).Piece;

    [AvaloniaFact]
    public void TheFrameAndTheBarGoOnTheMonitorTheViewerSeesAndTheOthersGetAHint()
    {
        var (overlay, _, ends) = Make();
        overlay.Show("Max Mustermann", DeskModes.View, captured: Right);
        QuickDeskWindowTests.Settle();

        // Four edges and the bar on the right monitor, a hint on the left one; the bar is the last window.
        Assert.Equal(6, overlay.Windows.Count);
        Assert.All(new[] { OverlayPart.Top, OverlayPart.Bottom, OverlayPart.Left, OverlayPart.Right, OverlayPart.Bar }, part =>
            Assert.Equal(PieceOf(overlay, part).Area, PieceOf(overlay, part).Area.Intersect(Right)));
        var bar = PieceOf(overlay, OverlayPart.Bar);
        Assert.True(bar.Area.Width <= Right.Width * OverlayLayout.BarShare);
        Assert.Equal(1.5, bar.Scaling);
        Assert.Equal(OverlayLayout.Frame(1.5), PieceOf(overlay, OverlayPart.Top).Area.Height);
        var hint = PieceOf(overlay, OverlayPart.Hint);
        Assert.Equal(hint.Area, hint.Area.Intersect(Left));
        Assert.Same(overlay.Bar, overlay.Windows[^1]);

        // The hint says what the bar says; both follow the mode without a new layout.
        Assert.Equal("Max Mustermann sieht Ihren Bildschirm", overlay.BarText);
        Assert.Equal([overlay.BarText], overlay.HintTexts);
        var layouts = overlay.Layouts;
        overlay.Show("Max Mustermann", DeskModes.Control, captured: Right);
        Assert.Equal(layouts, overlay.Layouts);
        Assert.Equal("Max Mustermann steuert Ihren PC", overlay.BarText);
        Assert.Equal(["Max Mustermann steuert Ihren PC"], overlay.HintTexts);

        // The bar stays clickable: "Beenden" is on it.
        var end = QuickDeskWindowTests.FindButton(overlay.Bar!, "Beenden");
        end.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1, ends());
        overlay.Hide();
        Assert.Empty(overlay.Windows);
    }

    [AvaloniaFact]
    public void AnotherMonitorSeenOrAMonitorThatGoesLaysItOutAgain()
    {
        var (overlay, screens, _) = Make();
        overlay.Show("Anna", DeskModes.Control, captured: Right);
        var layouts = overlay.Layouts;

        // The viewer switches to the primary monitor: everything moves there.
        overlay.Show("Anna", DeskModes.Control, captured: Left);
        Assert.Equal(layouts + 1, overlay.Layouts);
        Assert.Equal(PieceOf(overlay, OverlayPart.Bar).Area, PieceOf(overlay, OverlayPart.Bar).Area.Intersect(Left));
        Assert.True(PieceOf(overlay, OverlayPart.Bar).Area.Width <= 900);
        Assert.Equal(PieceOf(overlay, OverlayPart.Hint).Area, PieceOf(overlay, OverlayPart.Hint).Area.Intersect(Right));

        // The right monitor is unplugged (the display events say so): laid out again, no hint left behind at the old place.
        screens.RemoveAt(1);
        overlay.Relayout();
        Assert.Equal(layouts + 2, overlay.Layouts);
        Assert.Equal(5, overlay.Windows.Count);
        Assert.DoesNotContain(overlay.Pieces, placed => placed.Piece.Part == OverlayPart.Hint);

        // Nothing changed: no new layout.
        overlay.Relayout();
        Assert.Equal(layouts + 2, overlay.Layouts);

        // A monitor turned down to 800 x 600: the bar is at most 40 % of it wide and 8 % (at least 32 px) high.
        screens[0] = ScreenOf(new OverlayRect(0, 0, 800, 600), 1.0, primary: true);
        overlay.Relayout();
        var bar = PieceOf(overlay, OverlayPart.Bar).Area;
        Assert.Equal((320, 48), (bar.Width, bar.Height));
        overlay.Hide();
    }

    [AvaloniaFact]
    public void WithoutAMonitorSeenTheFrameIsOnThePrimaryOne()
    {
        var (overlay, _, _) = Make();
        overlay.Show("Anna");
        Assert.Equal(PieceOf(overlay, OverlayPart.Bar).Area, PieceOf(overlay, OverlayPart.Bar).Area.Intersect(Left));
        overlay.Hide();

        // Nothing is relaid while nothing is shown.
        overlay.Relayout();
        Assert.False(overlay.IsShown);
    }

    // The bar is at most 40 % of its monitor (OverlayLayout.Bar): 768 DIP at 1920 x 1080 and 100 %, 614 at 125 %, 512 at 150 %, 546 at 1366 x 768. With "Nur noch ansehen lassen" up,
    // the text must keep to what the buttons and the switches leave (ending in "…"), and a click on a switch must reach it.
    [AvaloniaTheory]
    [InlineData(1920, 1080, 1.0, false)]
    [InlineData(1920, 1080, 1.25, true)]
    [InlineData(1920, 1080, 1.5, true)]
    [InlineData(1366, 768, 1.0, true)]
    public void TheTextOfANarrowBarLeavesTheSwitchesAndTheButtonsClickable(int width, int height, double scaling, bool compact)
    {
        var screens = new List<Screen> { ScreenOf(new OverlayRect(0, 0, width, height), scaling, primary: true) };
        var changes = new List<ShareSwitches>();
        var revokes = 0;
        var overlay = new SessionOverlay(() => screens, () => { }, changes.Add, revoke: () => revokes++);
        overlay.Show("Max Mustermann", DeskModes.Control);
        QuickDeskWindowTests.Settle();
        var bar = overlay.Bar!;
        bar.UpdateLayout();
        QuickDeskWindowTests.Save(bar, $"overlay-bar-{width}x{height}-{scaling * 100:0}");
        Assert.Equal(compact, overlay.IsCompact);
        Assert.True(overlay.RevokeButton!.IsVisible);

        var text = QuickDeskWindowTests.Descendants(bar).OfType<TextBlock>().Single(block => block.Text == "Max Mustermann steuert Ihren PC");
        var textArea = AreaIn(bar, text);
        var (clipboard, files, audio) = overlay.Switches;
        var end = QuickDeskWindowTests.FindButton(bar, "Beenden");
        foreach (var control in new Control[] { clipboard, files, audio, overlay.RevokeButton, end })
        {
            var area = AreaIn(bar, control);
            Assert.True(textArea.Right <= area.X, $"the text ends at {textArea.Right}, {control.GetType().Name} begins at {area.X} (bar {bar.Bounds.Width})");
            Assert.True(area.Right <= bar.Bounds.Width + 0.5, $"{control.GetType().Name} ends at {area.Right} of {bar.Bounds.Width}");
        }

        // There is room for words, not only for "…"; the buttons keep what they say for a screen reader.
        Assert.True(textArea.Width >= 120, $"the text has {textArea.Width}");
        Assert.Equal("Nur noch ansehen lassen", Avalonia.Automation.AutomationProperties.GetName(overlay.RevokeButton));

        // A click on the switch "Zwischenablage" reaches it; one on "Nur noch ansehen lassen" too.
        Click(bar, clipboard);
        Assert.Equal([new ShareSwitches(false, true, true)], changes);
        Click(bar, overlay.RevokeButton);
        Assert.Equal(1, revokes);
        overlay.Hide();
    }

    [AvaloniaFact]
    public void ALongTextOnAHintEndsInAnEllipsisInsideIt()
    {
        var (overlay, _, _) = Make();
        overlay.Show("Max Mustermann", DeskModes.View, controlRequested: true, captured: Right);
        QuickDeskWindowTests.Settle();
        var (window, _) = overlay.Pieces.Single(placed => placed.Piece.Part == OverlayPart.Hint);
        window.UpdateLayout();
        var label = QuickDeskWindowTests.Descendants(window).OfType<TextBlock>().Single(block => block.Text == "Max Mustermann sieht Ihren Bildschirm – Steuerung angefragt");
        QuickDeskWindowTests.Save(window, "overlay-hint");
        var area = AreaIn(window, label);
        Assert.True(area.X >= 0 && area.Right <= window.Bounds.Width, $"the label is at {area.X}..{area.Right} of {window.Bounds.Width}");
        Assert.True(label.TextLayout.TextLines[0].HasCollapsed);
        overlay.Hide();
    }

    private static Rect AreaIn(Visual root, Control control) =>
        new(control.TranslatePoint(new Point(0, 0), root)!.Value, control.Bounds.Size);

    private static void Click(Window window, Control control)
    {
        var area = AreaIn(window, control);
        var centre = new Point(area.X + (area.Width / 2), area.Y + (area.Height / 2));
        window.MouseDown(centre, Avalonia.Input.MouseButton.Left);
        window.MouseUp(centre, Avalonia.Input.MouseButton.Left);
        QuickDeskWindowTests.Settle();
    }

    [AvaloniaFact]
    public void QuickDeskPutsTheFrameOnTheMonitorTheHostSaysIsSeen()
    {
        var (window, host) = QuickDeskWindowTests.Open(QuickDeskWindowTests.Target);
        window.Render(QuickDeskWindowTests.Online(host, QuickDeskPhase.Watching, "Max Mustermann") with { ViewedMonitor = new OverlayRect(0, 0, 1280, 800) });
        QuickDeskWindowTests.Settle();
        var layouts = window.Overlay.Layouts;
        Assert.True(window.Overlay.IsShown);

        // The same monitor again (another state of the host): no new layout; another place of it: a new one.
        window.Render(QuickDeskWindowTests.Online(host, QuickDeskPhase.Watching, "Max Mustermann", "control") with { ViewedMonitor = new OverlayRect(0, 0, 1280, 800) });
        Assert.Equal(layouts, window.Overlay.Layouts);
        window.Render(QuickDeskWindowTests.Online(host, QuickDeskPhase.Watching, "Max Mustermann", "control") with { ViewedMonitor = new OverlayRect(0, 0, 1024, 768) });
        Assert.Equal(layouts + 1, window.Overlay.Layouts);
        window.Close();
    }
}

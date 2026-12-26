using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;
using MatDesk.Controls;
using MatDesk.Core.Business;
using Mat.Remote.Contracts.Desk;

namespace MatDesk.Sessions;

/// <summary>
/// The bar of a session, under the tabs of the main window or at the top of its own: at the left the state ("Verbunden"), the mode ("Nur ansehen" / "Steuern"), an anonymous session's time, and what can be asked
/// for ("Steuerung anfordern"); at the right the numbers and the tools as icons with their words as tips - monitors, "Zwischenablage", "Anzeige", "Text senden", USB, "Mehr" (Strg+Alt+Entf, permanent access, a
/// window of its own), "Vollbild", "Trennen". Its buttons
/// never take the keyboard: whoever types goes on typing on the other computer.
/// </summary>
public sealed partial class SessionView
{
    private readonly Border _barHost = new();
    private readonly StackPanel _left = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _tools = new() { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _who = new() { Orientation = Orientation.Horizontal, Spacing = 9, Margin = new Thickness(4, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Ellipse _whoDot = new() { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _more = Ui.Button("more-horizontal", T("Mehr", "More"));
    private readonly DockPanel _bar = new() { Margin = new Thickness(12, 7), LastChildFill = true };
    private bool _wordsHidden;
    private bool _stateIsQuiet;

    /// <summary>The bar of the session (tests), above the picture.</summary>
    internal Border BarHost => _barHost;

    /// <summary>The tools of the bar from left to right (tests).</summary>
    internal StackPanel Tools => _tools;

    /// <summary>"Mehr" and what is in it (tests).</summary>
    internal Button MoreButton => _more;

    /// <summary>"Strg+Alt+Entf" in "Mehr" (tests).</summary>
    internal Button SecureAttentionButton => _secureAttention;

    /// <summary>"Trennen" of the bar (tests).</summary>
    internal Button DisconnectButton => _disconnect;

    /// <summary>The words of the bar ("Steuerung anfordern", "Trennen") are hidden because it is narrow (tests); the other tools are icons always.</summary>
    internal bool ToolsCompact => _wordsHidden;

    /// <summary>Builds the bar; what comes back is the message about the mode (it shows over the picture).</summary>
    private Control BuildBar()
    {
        var (direction, badge, request, modeMessage) = BuildMode();
        _who.Children.Add(_whoDot);
        _who.Children.Add(direction);
        _direction.MaxWidth = 260;
        _left.Children.AddRange([_pill, badge, _limitBadge, _who, request]);

        // a session that is over has no mode any more: its card says why and how it goes on
        foreach (var way in new[] { _reconnect, _controlInstead })
        {
            way.PropertyChanged += (_, e) =>
            {
                if (e.Property == IsVisibleProperty)
                {
                    badge.IsVisible = !_reconnect.IsVisible && !_controlInstead.IsVisible;
                }
            };
        }

        var separator = new Border { Width = 1, Margin = new Thickness(6, 7) }.Use(Border.BackgroundProperty, "Mat.Border");
        _tools.Children.AddRange([BuildStatus(), BuildMonitors(), BuildShare(), BuildConnection(), BuildText(), BuildUsb(), BuildMore(), separator, _fullScreen, _disconnect]);
        var bar = _bar;
        bar.Children.Add(Ui.Docked(_tools, Dock.Right));
        bar.Children.Add(_left);
        _barHost.Child = bar;
        _barHost.BorderThickness = new Thickness(0, 0, 0, 1);
        _barHost.ZIndex = 1;
        _barHost.Use(Border.BackgroundProperty, "Mat.Surface").Use(Border.BorderBrushProperty, "Mat.Border");

        // the tools without lines: ghosts, "Trennen" with its word in the soft tint of danger
        Look.DeskLook.QuietTools(bar);
        foreach (var button in new[] { _share, _connection, _text, _usb, _more, _fullScreen })
        {
            IconOnly(button);
        }

        _disconnect.Themed(Look.DeskLook.DangerButton);
        _disconnect.Padding = new Thickness(14, 7);
        _disconnect.Margin = new Thickness(4, 0, 0, 0);
        ToolTip.SetTip(_disconnect, T("Trennen", "Disconnect"));
        AutomationProperties.SetName(_disconnect, T("Trennen", "Disconnect"));

        foreach (var button in Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(bar).OfType<Button>())
        {
            button.Focusable = false;
            if (button.Flyout is { } flyout)
            {
                if (flyout is PopupFlyoutBase card)
                {
                    // the card begins under the bar, not over its edge
                    card.VerticalOffset = 8;
                }

                flyout.Closed += (_, _) => Dispatcher.UIThread.Post(BackToThePicture);
            }
        }

        bar.SizeChanged += (_, e) => FitWords(e.NewSize.Width);
        foreach (var side in new[] { _left, _tools })
        {
            side.SizeChanged += (_, _) => FitWords(bar.Bounds.Width);
        }

        return modeMessage;
    }

    /// <summary>"Mehr": what is needed now and then, in words.</summary>
    private Button BuildMore()
    {
        var lines = new StackPanel { Spacing = 2, MinWidth = 260 };
        foreach (var line in new[] { _secureAttention, (Button)BuildPermanent(), _dock })
        {
            line.Themed("MatButton.Ghost");
            line.HorizontalAlignment = HorizontalAlignment.Stretch;
            line.HorizontalContentAlignment = HorizontalAlignment.Left;
            line.Click += (_, _) => _more.Flyout?.Hide();
            lines.Children.Add(line);
        }

        _more.Flyout = new Flyout { Content = lines, Placement = PlacementMode.BottomEdgeAlignedRight };
        return _more;
    }

    /// <summary>The snapshots: a session that runs, with a picture, numbers and two monitors (nothing connected) - call <see cref="PrepareSnapshot"/> first.</summary>
    internal void SnapshotRunning(string mode, byte[] bgrx, int width, int height)
    {
        _isConnected = true;
        CopyFrame(bgrx, width * 4, width, height);
        ApplyMode(new DeskModeChange(mode, DeskModeReasons.Start));
        ApplyCapabilities(new DeskCapabilities(true, true, true, 1L << 30, 20));
        ShowState(T("Verbunden", "Connected"), "check", Tone.Success, null);
        ShowMonitors(new DeskMonitorState([new DeskMonitor(0, "DISPLAY1", 1920, 1080, true, 0, 0), new DeskMonitor(1, "DISPLAY2", 1920, 1080, false, 1920, 0)], 0));
        StartStatus();
        _statusTimer.Interval = TimeSpan.FromHours(1);
        _framesChip.Text = "28 fps";
        _latencyChip.Text = "12 ms";
        _latencyChip.Tone("Mat.SuccessText");
        _statusDot.Use(Shape.FillProperty, "Mat.Success");
    }

    // The icon alone, its words as the tip and the name for screen readers.
    private static void IconOnly(Button button)
    {
        if (button.Content is not IconLabel label)
        {
            return;
        }

        label.IsTextVisible = false;
        label.IconSize = 18;
        button.Padding = new Thickness(9, 8);
        if (label.Text.Length == 0)
        {
            return;
        }

        if (ToolTip.GetTip(button) is null)
        {
            ToolTip.SetTip(button, label.Text);
        }

        if (string.IsNullOrEmpty(AutomationProperties.GetName(button)))
        {
            AutomationProperties.SetName(button, label.Text);
        }
    }

    // A card of the bar closed: the keyboard goes back to the other computer, unless something else took it.
    private void BackToThePicture()
    {
        if (IsEffectivelyVisible && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null or Avalonia.Controls.Button)
        {
            _surface.Focus();
        }
    }

    /// <summary>The state in the bar: what goes on or went wrong always shows, "Verbunden" only where there is room for it.</summary>
    private void ShowStateInBar(bool isQuiet)
    {
        _stateIsQuiet = isQuiet;
        _pill.IsVisible = true;
        FitWords(_bar.Bounds.Width);
    }

    // A narrow bar first gives up the words of "Steuerung anfordern" and "Trennen" (their icons stay), then "Verbunden". What the parts need is computed, never read from what shows just now: a
    // part that hides because of the room it took itself would come and go for ever.
    private void FitWords(double width)
    {
        if (width <= 0 || _requestControl.Content is not IconLabel request || _disconnect.Content is not IconLabel leave)
        {
            return;
        }

        var least = WidthOf(_left, _requestControl, _pill) + WidthOf(_tools, _disconnect) + IconButton + (_requestControl.IsVisible ? IconButton : 0);
        var state = PillEdges + WidthOfText(_pill.Text, _requestControl.FontFamily, FontWeight.SemiBold, MatTokens.Type.FsSm);
        var words = WordsOf(_disconnect, leave) + (_requestControl.IsVisible ? WordsOf(_requestControl, request) : 0);
        _pill.IsVisible = !_stateIsQuiet || least + state <= width;
        _wordsHidden = least + state + words > width;
        request.IsTextVisible = leave.IsTextVisible = !_wordsHidden;
    }

    private static double WordsOf(Button button, IconLabel label) => WidthOfText(label.Text, button.FontFamily, button.FontWeight, button.FontSize) + label.Spacing;

    private static double WidthOfText(string text, FontFamily family, FontWeight weight, double size)
    {
        using var words = new Avalonia.Media.TextFormatting.TextLayout(text, new Typeface(family, FontStyle.Normal, weight), size, null);
        return Math.Ceiling(words.Width);
    }

    // A horizontal stack measures its children without a limit: what they want, also where the bar is too narrow for them.
    private static double WidthOf(StackPanel panel, params Control[] without)
    {
        var shown = panel.Children.Where(child => child.IsVisible && !without.Contains(child)).ToList();
        return shown.Sum(child => child.DesiredSize.Width) + (shown.Count + without.Length) * panel.Spacing;
    }

    // A button of the bar with its icon alone, and what a pill has around its word.
    private const double IconButton = 52;
    private const double PillEdges = 50;
}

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
/// The one bar of a session, as the browser's viewer has it: at the left the mode ("Nur ansehen" / "Steuern"), an anonymous session's time, the state while it is not connected, and what can be asked
/// for ("Steuerung anfordern"); at the right the numbers and the tools as icons with their words as tips - monitors, "Zwischenablage", "Anzeige", "Text senden", USB, "Mehr" (Strg+Alt+Entf, permanent access, a
/// window of its own), "Vollbild", "Trennen". The window that shows the session takes the bar into its title bar (<see cref="TakeBar"/>); without one it stands above the picture. Its buttons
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
    private bool _wordsHidden;

    /// <summary>The bar of the session (tests): in the title bar of its window, or above the picture.</summary>
    internal Border BarHost => _barHost;

    /// <summary>The tools of the bar from left to right (tests).</summary>
    internal StackPanel Tools => _tools;

    /// <summary>"Mehr" and what is in it (tests).</summary>
    internal Button MoreButton => _more;

    /// <summary>"Strg+Alt+Entf" in "Mehr" (tests).</summary>
    internal Button SecureAttentionButton => _secureAttention;

    /// <summary>"Trennen" of the bar (tests).</summary>
    internal Button DisconnectButton => _disconnect;

    /// <summary>The words of the bar ("Steuerung anfordern") are hidden because it is narrow (tests); the tools are icons always.</summary>
    internal bool ToolsCompact => _wordsHidden;

    /// <summary>The room the bar wants with every word: the tabs of the main window leave it.</summary>
    internal double BarWidthWanted => Math.Ceiling(WidthWithoutWords + WidthOfWords) + 28;

    /// <summary>Something came into the bar or went: the tabs of the main window make room.</summary>
    internal event EventHandler? BarWidthChanged;

    /// <summary>Gives the bar to the title bar of a window; it stands above the picture no more.</summary>
    internal Border TakeBar()
    {
        _root.Children.Remove(_barHost);
        _barHost.BorderThickness = default;
        _barHost.BoxShadow = default;
        _barHost.Background = null;
        return _barHost;
    }

    /// <summary>Builds the bar; what comes back is the message about the mode (it shows over the picture).</summary>
    private Control BuildBar()
    {
        var (direction, badge, request, modeMessage) = BuildMode();
        _who.Children.Add(_whoDot);
        _who.Children.Add(direction);
        _direction.MaxWidth = 260;
        _left.Children.AddRange([_who, badge, _limitBadge, _pill, request]);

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
        var bar = new DockPanel { Margin = new Thickness(10, 6), LastChildFill = true };
        bar.Children.Add(Ui.Docked(_tools, Dock.Right));
        bar.Children.Add(_left);
        _barHost.Child = bar;
        _barHost.BorderThickness = new Thickness(0, 0, 0, 1);
        _barHost.ZIndex = 1;
        _barHost.Use(Border.BackgroundProperty, Look.DeskLook.BarBrush).Use(Border.BorderBrushProperty, "Mat.Border");

        // the tools without lines: ghosts, "Trennen" in the colour of danger
        Look.DeskLook.QuietTools(bar);
        foreach (var button in new[] { _share, _connection, _text, _usb, _more, _fullScreen, _disconnect })
        {
            IconOnly(button);
        }

        _disconnect.Themed("MatButton.Ghost").Use(TemplatedControl.ForegroundProperty, "Mat.DangerText");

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
            side.SizeChanged += (_, _) =>
            {
                FitWords(bar.Bounds.Width);
                BarWidthChanged?.Invoke(this, EventArgs.Empty);
            };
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

    // "Steuerung anfordern" gives its words up where the bar is too narrow for them. What the bar needs never depends on whether the words show just now: the tabs beside it give way by the same
    // number, and two controls that answer each other's last size would lay themselves out for ever.
    private void FitWords(double width)
    {
        if (width <= 0 || _requestControl.Content is not IconLabel label)
        {
            return;
        }

        _wordsHidden = WidthWithoutWords + WidthOfWords > width;
        label.IsTextVisible = !_wordsHidden;
    }

    private double WidthWithoutWords => WidthOf(_left, _requestControl) + (_requestControl.IsVisible ? RequestIcon : 0) + WidthOf(_tools, null);

    private double WidthOfWords
    {
        get
        {
            if (!_requestControl.IsVisible || _requestControl.Content is not IconLabel label)
            {
                return 0;
            }

            var typeface = new Typeface(_requestControl.FontFamily, FontStyle.Normal, _requestControl.FontWeight);
            using var words = new Avalonia.Media.TextFormatting.TextLayout(label.Text, typeface, _requestControl.FontSize, null);
            return Math.Ceiling(words.Width) + label.Spacing;
        }
    }

    // A horizontal stack measures its children without a limit: what they want, also where the bar is too narrow for them.
    private static double WidthOf(StackPanel panel, Control? without)
    {
        var shown = panel.Children.Where(child => child.IsVisible && child != without).ToList();
        return shown.Sum(child => child.DesiredSize.Width) + shown.Count * panel.Spacing;
    }

    // "Steuerung anfordern" as an icon: the icon and the button's edges.
    private const double RequestIcon = 52;
}

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Mat.Remote.Contracts.Desk;
using MatDesktop;
using MatDesk.Controls;
using MatDesk.Core.Business;

namespace MatDesk.Sessions;

/// <summary>
/// Step 12 of the plan (docs/matdesk-plan.md in Matgate, Desk-API "Bildschirm: Selbstansicht, Auflösung, Monitore") in the native viewer:
/// <list type="bullet">
/// <item><b>Selbstansicht:</b> every view has a random mark (<see cref="SelfMark"/>) that the window it is in carries in its title (<see cref="SessionWindow"/>, the main window for a tab:
/// <see cref="SessionHub"/>); the other computer looks for it among its windows. Found (<c>screen.self</c>), the viewer sits at that very PC: nothing of the mouse and the keys goes out, the picture
/// says why (<see cref="DeskScreenWords.SelfView"/>) and offers "Trotzdem steuern"; without a monitor chosen by the person another monitor than the one with the window is shown. Once found it stays
/// so for the view, also over "Neu verbinden".</item>
/// <item><b>Mehrere Monitore:</b> from two monitors on, a picker in the bar and in the full-screen bar ("1: 1920×1080 · Hauptbildschirm"), "Nächster Bildschirm" and Strg+Alt+Umschalt+→/←; the choice
/// is remembered per computer (<see cref="DeskMonitorChoices"/>) and the list follows the host (<c>screen.monitors</c>). "Alle Bildschirme" shows all of them side by side in one picture where the
/// host offers it.</item>
/// <item><b>Auflösung:</b> always the host's own (<see cref="DeskScreen.Resolution"/>); the picture is scaled here. Every move carries the picture size it was computed for (<c>w</c>/<c>h</c>).</item>
/// <item><b>Zeiger:</b> while nothing goes out (watching, a self view) the host's pointer is drawn into the picture where the host says (its hotspot minus the hotspot of the shape).</item>
/// </list>
/// </summary>
public sealed partial class SessionView
{
    private readonly string _selfMark = DeskScreen.NewSelfMark();
    private readonly Button _monitorPicker = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _monitorNext = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _fullMonitorPicker = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _fullMonitorNext = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _monitorBox = new() { Orientation = Orientation.Horizontal, Spacing = 0, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _fullMonitorBox = new() { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _selfHint = new();
    private readonly TextBlock _selfHintText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 520 };
    private readonly Button _selfControl = Ui.Button("keyboard", DeskScreenWords.SelfControl, "MatButton.Primary");
    private readonly Canvas _pointerLayer = new() { IsHitTestVisible = false };
    private readonly Image _pointerImage = new() { IsVisible = false, Stretch = Stretch.Fill };
    private DeskMonitorState _monitorState = DeskMonitorState.None;
    private DeskSelfView _selfView = DeskSelfView.None;
    private int? _selfAway;
    private DeskPointer? _remotePointer;
    private (Bitmap Shape, int HotX, int HotY)? _pointerShape;

    /// <summary>The mark the window of this session carries in its title while the view is open (the other computer looks for it: a self view).</summary>
    public string SelfMark => _selfMark;

    /// <summary>The monitors of the other computer as the picker shows them (tests).</summary>
    public DeskMonitorState MonitorState => _monitorState;

    /// <summary>The picker of the bar - a compact button ("1/2" with the monitor icon) whose menu lists the monitors - and its "Nächster Bildschirm" (tests).</summary>
    internal Button MonitorPicker => _monitorPicker;

    internal Button MonitorNextButton => _monitorNext;

    /// <summary>The same in the full-screen bar (tests).</summary>
    internal Button FullMonitorPicker => _fullMonitorPicker;

    /// <summary>The entries of a picker's menu (tests): the monitors ("1: 1920×1080 · Hauptbildschirm"), the one shown checked.</summary>
    internal static IReadOnlyList<MenuItem> MonitorEntries(Button picker) =>
        picker.Flyout is MenuFlyout menu ? [.. menu.Items.OfType<MenuItem>().Where(item => item.Tag is int)] : [];

    /// <summary>The menu of a picker is open (the full-screen bar stays while it is).</summary>
    private static bool IsOpen(Button picker) => picker.Flyout?.IsOpen == true;

    /// <summary>What a self view is known to be (tests).</summary>
    public DeskSelfView SelfViewState => _selfView;

    /// <summary>The hint "Sie sehen gerade den PC, an dem Sie sitzen …" on the picture and its "Trotzdem steuern" (tests).</summary>
    internal Border SelfHint => _selfHint;

    internal Button SelfControlButton => _selfControl;

    /// <summary>The host's pointer drawn into the picture (tests): shown while nothing goes out, where it is in the picture's pixels.</summary>
    internal Image RemotePointer => _pointerImage;

    /// <summary>Mouse and keys go to the other computer: steering, and not sitting at it.</summary>
    private bool SendsInput => !IsViewOnly && !_selfView.Locked;

    /// <summary>
    /// What the next connection knows: the mark, the monitor for this computer (step 14 A: its settings' monitor, else the one chosen here before), the self view so far, and the
    /// resolution, quality and picture of the computer's settings (the quality as the bar has it now).
    /// </summary>
    private DeskScreenOptions ScreenOptions() =>
        new(_selfMark, _wish.Monitor ?? DeskMonitorChoices.For(_target.ServerId, _target.DeskId), _selfView.Seen, _selfView.Overridden, _selfAway,
            _wish.Resolution, _quality, _wish.Picture);

    // ---- building -----------------------------------------------------------------------------------------------------------------

    private Control BuildMonitors()
    {
        Setup(_monitorPicker, _monitorNext);
        _monitorBox.Children.Add(_monitorPicker);
        _monitorBox.Children.Add(_monitorNext);
        _monitorBox.IsVisible = false;
        return _monitorBox;
    }

    private Control BuildFullMonitors()
    {
        Setup(_fullMonitorPicker, _fullMonitorNext);
        _fullMonitorBox.Children.Add(_fullMonitorPicker);
        _fullMonitorBox.Children.Add(_fullMonitorNext);
        _fullMonitorBox.IsVisible = false;
        return _fullMonitorBox;
    }

    private void Setup(Button picker, Button next)
    {
        picker.Content = new IconLabel { Icon = "desk-monitors" };
        picker.Padding = new Thickness(9, 8);
        next.Padding = new Thickness(4, 8);
        next.MinWidth = 0;
        AutomationProperties.SetName(picker, DeskScreenWords.Monitor);
        ToolTip.SetTip(picker, DeskScreenWords.MonitorTip);
        picker.Flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        next.Content = new IconLabel { Icon = "chevron-right" };
        AutomationProperties.SetName(next, DeskScreenWords.NextMonitor);
        ToolTip.SetTip(next, DeskScreenWords.NextMonitorTip);
        next.Click += (_, _) =>
        {
            NextMonitor(1);
            FocusScreen();
        };
    }

    private Control BuildSelfHint()
    {
        _selfHintText.Text = DeskScreenWords.SelfView;
        _selfHintText.Use(TextBlock.ForegroundProperty, "Mat.Text");
        ToolTip.SetTip(_selfControl, DeskScreenWords.SelfControlTip);
        AutomationProperties.SetName(_selfControl, DeskScreenWords.SelfControl);
        _selfControl.Click += (_, _) => ControlAnyway();
        var icon = new MatIcon { Icon = "monitor", Size = 22, VerticalAlignment = VerticalAlignment.Center };
        icon.Use(MatIcon.ForegroundProperty, Tones.Strong(Tone.Warning));
        var row = new DockPanel { LastChildFill = true };
        row.Children.Add(Ui.Docked(new Border { Margin = new Thickness(0, 0, 12, 0), Child = icon }, Dock.Left));
        row.Children.Add(Ui.Docked(new Border { Margin = new Thickness(12, 0, 0, 0), Child = _selfControl, VerticalAlignment = VerticalAlignment.Center }, Dock.Right));
        row.Children.Add(_selfHintText);
        _selfHint.Child = row;
        _selfHint.Padding = new Thickness(16, 12);
        _selfHint.Margin = new Thickness(16, 0, 16, 24);
        _selfHint.CornerRadius = new CornerRadius(12);
        _selfHint.BorderThickness = new Thickness(1);
        _selfHint.HorizontalAlignment = HorizontalAlignment.Center;
        _selfHint.VerticalAlignment = VerticalAlignment.Bottom;
        _selfHint.MaxWidth = 760;
        _selfHint.Use(Border.BackgroundProperty, "Mat.Surface");
        _selfHint.Use(Border.BorderBrushProperty, Tones.Strong(Tone.Warning));
        AutomationProperties.SetName(_selfHint, DeskScreenWords.SelfView);
        _selfHint.IsVisible = false;

        // What happens on the hint stays there: nothing goes on to the remote desktop.
        _selfHint.PointerPressed += (_, e) => e.Handled = true;
        _selfHint.PointerReleased += (_, e) => e.Handled = true;
        return _selfHint;
    }

    private Control BuildPointer()
    {
        _pointerLayer.Children.Add(_pointerImage);
        _surface.SizeChanged += (_, _) => PlacePointer();
        return _pointerLayer;
    }

    // ---- the connection says --------------------------------------------------------------------------------------------------------

    /// <summary>The monitors or the one shown changed (UI thread): the pickers follow, shown from two monitors on while the picture runs.</summary>
    private void ShowMonitors(DeskMonitorState state)
    {
        _monitorState = state;
        if (_backend?.SelfAwayMonitor is { } away)
        {
            _selfAway = away;
        }

        var shown = state.Monitors.FirstOrDefault(monitor => monitor.Index == state.Shown);
        var label = state.ShowsAll ? DeskScreenWords.AllMonitors : shown?.Label;
        var text = state.ShowsAll ? DeskScreenWords.AllMonitorsShort : shown is null ? "" : $"{state.Monitors.ToList().IndexOf(shown) + 1}/{state.Monitors.Count}";
        foreach (var picker in new[] { _monitorPicker, _fullMonitorPicker })
        {
            // Compact in the bar: the monitor icon and "1/2"; the whole names in the tip and the menu.
            picker.Content = new IconLabel { Icon = "desk-monitors", IconSize = 18, Text = text };
            AutomationProperties.SetName(picker, label is null ? DeskScreenWords.Monitor : $"{DeskScreenWords.Monitor}: {label}");
            ToolTip.SetTip(picker, label is null ? DeskScreenWords.MonitorTip : $"{DeskScreenWords.MonitorTip}: {label}");
            if (picker.Flyout is MenuFlyout menu && !IsOpen(picker))
            {
                menu.ItemsSource = MenuOf(state);
            }
        }

        UpdateMonitorBox();
    }

    // The menu of a picker: every monitor (the one shown checked), "Alle Bildschirme" where the host offers it, then "Nächster Bildschirm" with its keys.
    private List<Control> MenuOf(DeskMonitorState state)
    {
        var items = new List<Control>();
        var choices = state.Monitors.Select(monitor => (monitor.Index, monitor.Label));
        if (state.AllOffered || state.ShowsAll)
        {
            choices = choices.Append((ScreenFrames.AllMonitors, DeskScreenWords.AllMonitors));
        }

        foreach (var (index, header) in choices)
        {
            var item = new MenuItem
            {
                Header = header,
                Tag = index,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = index == state.Shown,
                GroupName = "monitors-" + _selfMark,
            };
            item.Click += (_, _) =>
            {
                Choose(index);
                FocusScreen();
            };
            items.Add(item);
        }

        items.Add(new Separator());
        var next = new MenuItem { Header = DeskScreenWords.NextMonitor, InputGesture = new KeyGesture(Avalonia.Input.Key.Right, KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift) };
        next.Click += (_, _) =>
        {
            NextMonitor(1);
            FocusScreen();
        };
        items.Add(next);
        return items;
    }

    private void UpdateMonitorBox()
    {
        var running = _isConnected && !_overlay.IsVisible;
        _monitorBox.IsVisible = _fullMonitorBox.IsVisible = running && _monitorState.Several;
    }

    /// <summary>The other computer found this session's window on the desktop it shows - or no longer (UI thread).</summary>
    private void ApplySelf(DeskSelfView self)
    {
        var wasLocked = _selfView.Locked;
        _selfView = self;
        if (self.Locked && !wasLocked)
        {
            _keysDown.Clear();
        }

        _selfHint.IsVisible = self.Locked && _isConnected;
        UpdateModeButtons();
        PlacePointer();
    }

    // "Trotzdem steuern": the person wants to steer the PC they sit at.
    private void ControlAnyway()
    {
        _backend?.ControlAnyway();
        _selfView = _selfView with { Overridden = true };
        _selfHint.IsVisible = false;
        UpdateModeButtons();
        _modeMessage.Show(DeskScreenWords.SelfControlled, InfoSeverity.Info);
        PlacePointer();
        FocusScreen();
    }

    // ---- the person chooses -----------------------------------------------------------------------------------------------------

    private void Choose(int index)
    {
        if (_backend is { } backend && backend.ChooseMonitor(index))
        {
            _selfAway = null;
            DeskMonitorChoices.Remember(_target.ServerId, _target.DeskId, index);
        }
    }

    /// <summary>"Nächster Bildschirm" (1) or the one before (-1); the choice is remembered for this computer.</summary>
    internal void NextMonitor(int step)
    {
        if (_backend?.NextMonitor(step) is { } index)
        {
            _selfAway = null;
            DeskMonitorChoices.Remember(_target.ServerId, _target.DeskId, index);
        }
    }

    // Strg+Alt+Umschalt+→/← (as in the browser): the next monitor - kept here, not sent to the other computer.
    private bool MonitorKey(KeyEventArgs e, bool down)
    {
        if (e.Key is not (Avalonia.Input.Key.Right or Avalonia.Input.Key.Left)
            || !e.KeyModifiers.HasFlag(KeyModifiers.Control) || !e.KeyModifiers.HasFlag(KeyModifiers.Alt) || !e.KeyModifiers.HasFlag(KeyModifiers.Shift)
            || !_monitorState.Several)
        {
            return false;
        }

        e.Handled = true;
        if (down)
        {
            NextMonitor(e.Key == Avalonia.Input.Key.Right ? 1 : -1);
        }

        return true;
    }

    // ---- the host's pointer -----------------------------------------------------------------------------------------------------------

    private void RememberPointerShape(Bitmap shape, int hotX, int hotY)
    {
        _pointerShape = (shape, hotX, hotY);
        _pointerImage.Source = shape;
        PlacePointer();
    }

    // The plain arrow (or a shape that could not be made): nothing of the old shape is drawn any more, at an old hotspot least of all.
    private void ForgetPointerShape()
    {
        _pointerShape = null;
        _pointerImage.Source = null;
        PlacePointer();
    }

    private void MovePointer(DeskPointer pointer)
    {
        _remotePointer = pointer;
        PlacePointer();
    }

    /// <summary>
    /// Draws the host's pointer into the picture while nothing goes out from here (watching, a self view): the local mouse is not the remote one then. Where: the hotspot the host reports
    /// (Mat.Agent 0.21 reports the hotspot, not the shape's corner) minus the shape's hotspot, scaled like the picture.
    /// </summary>
    private void PlacePointer()
    {
        if (SendsInput || !_isConnected || _remotePointer is not { Visible: true } pointer || _bitmap is null || _pointerShape is not { } shape)
        {
            _pointerImage.IsVisible = false;
            return;
        }

        var (width, height) = (_bitmap.PixelSize.Width, _bitmap.PixelSize.Height);
        var scale = Math.Min(_surface.Bounds.Width / width, _surface.Bounds.Height / height);
        if (scale <= 0 || double.IsNaN(scale) || double.IsInfinity(scale))
        {
            _pointerImage.IsVisible = false;
            return;
        }

        var offsetX = (_surface.Bounds.Width - width * scale) / 2;
        var offsetY = (_surface.Bounds.Height - height * scale) / 2;
        _pointerImage.Width = shape.Shape.PixelSize.Width * scale;
        _pointerImage.Height = shape.Shape.PixelSize.Height * scale;
        Canvas.SetLeft(_pointerImage, offsetX + ((pointer.X - shape.HotX) * scale));
        Canvas.SetTop(_pointerImage, offsetY + ((pointer.Y - shape.HotY) * scale));
        _pointerImage.IsVisible = true;
    }

    /// <summary>Where the host's pointer is drawn, in the picture's pixels (tests): the corner of the shape.</summary>
    internal Point? RemotePointerCorner
    {
        get
        {
            if (!_pointerImage.IsVisible || _bitmap is null)
            {
                return null;
            }

            var (width, height) = (_bitmap.PixelSize.Width, _bitmap.PixelSize.Height);
            var scale = Math.Min(_surface.Bounds.Width / width, _surface.Bounds.Height / height);
            var offsetX = (_surface.Bounds.Width - width * scale) / 2;
            var offsetY = (_surface.Bounds.Height - height * scale) / 2;
            return new Point(Math.Round((Canvas.GetLeft(_pointerImage) - offsetX) / scale), Math.Round((Canvas.GetTop(_pointerImage) - offsetY) / scale));
        }
    }

    /// <summary>The session ended: nothing of the picture's monitors or pointer is left over (the self view stays known for the view).</summary>
    private void ResetScreens()
    {
        _remotePointer = null;
        _pointerImage.IsVisible = false;
        _selfHint.IsVisible = false;
        UpdateMonitorBox();
    }
}

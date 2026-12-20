using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent.Desk;
using Matgate.Agent.Overlay;
using MatDesktop;

namespace MatDesk.Share;

/// <summary>
/// What the person sees while somebody watches: a red frame around the monitor the viewer sees and a bar on it - "Name sieht Ihren Bildschirm" with "Beenden" (QuickDesk: the whole
/// program; MatDesk: the session) - and a small hint on every other monitor. Where it all goes is Mat.Agent's <see cref="OverlayLayout"/> (docs/matdesk-plan.md, step 12 "Hinweis am PC"),
/// worked out from the monitors as they are NOW: laid out again whenever the monitors change (Avalonia's screens, Windows' display events, debounced) or the viewer looks at another
/// monitor (<see cref="Show"/> with another <c>captured</c> - the host's <c>ViewedMonitor</c>). On Windows every window is put exactly onto its physical pixels after it shows and after
/// every change of scale (<see cref="OverlayWindows.Place"/>: mixed DPI), and left out of screen captures (<see cref="OverlayWindows.ExcludeFromCapture"/>: the viewer must not see the
/// frame inside the frame - this changes nothing of what a click hits, the bar stays clickable). The frame is four thin windows (one per edge), so nothing but the edges is covered; the bar
/// and the hints are one window each. All of them stay on top, out of the task bar, refuse to be closed by the one who watches, and are taken down with the session.
/// </summary>
public sealed class SessionOverlay
{
    /// <summary>The width of the frame in device-independent pixels (clamped to 2-12 physical pixels by <see cref="OverlayLayout.Frame"/>).</summary>
    public const double Thickness = OverlayLayout.Thickness;

    /// <summary>The bar's wanted size in device-independent pixels; never wider than 40 % of its monitor nor higher than 8 % (<see cref="OverlayLayout.Bar"/>).</summary>
    public const double BarWidth = 900;

    public const double BarHeight = 58;

    /// <summary>A bar narrower than this (device-independent pixels) has "Beenden" and "Nur noch ansehen lassen" as icons only, so the text keeps its room.</summary>
    public const double CompactBelow = 700;

    /// <summary>step 13: the font size of the headline of an anonymous compact bar, which has a row of its own over the whole width (the bar can be 48 DIP high: 8 % of 600 px; 49 DIP at 1366x768, 125 %).</summary>
    public const double HeadlineSizeStacked = 12;

    /// <summary>step 13: the height of the buttons and switches under the headline's own row of an anonymous compact bar.</summary>
    public const double StackedButtonHeight = 28;

    /// <summary>How long a burst of display changes settles before the overlay is laid out again.</summary>
    internal static TimeSpan Settle { get; set; } = TimeSpan.FromMilliseconds(300);

    private readonly Func<IReadOnlyList<Screen>> _screens;
    private readonly Action _end;
    private readonly string _product;
    private readonly string _endDescription;
    private readonly List<Window> _windows = [];
    private readonly List<(Window Window, OverlayPiece Piece)> _placed = [];
    private readonly List<TextBlock> _hintTexts = [];
    private readonly Action<ShareSwitches>? _shareChanged;
    private readonly Action? _revoke;
    private readonly DispatcherTimer _relayout;
    private IDisposable? _watch;
    private Screens? _watchedScreens;
    private Button? _revokeButton;
    private MatIcon? _icon;
    private ToggleButton _clipboard = new();
    private ToggleButton _files = new();
    private ToggleButton _audio = new();
    private ToggleButton _usb = new();
    private Button? _usbButton;
    private IReadOnlyList<DeskUsbDevice> _usbDevices = [];
    private readonly Action<string>? _detachUsb;
    private ShareSwitches _share = ShareSwitches.All;
    private TextBlock? _text;
    private TextBlock? _headline;
    private TextBlock? _notice;
    private Window? _bar;
    private string _noticeText = "";
    private bool _setting;
    private bool _hiding;
    private string _mode = DeskModes.Control;
    private string _who = T("Jemand", "Someone");
    private bool _controlRequested;
    private OverlayRect? _captured;
    private string? _fingerprint;
    private bool _anonymous;
    private bool _builtAnonymous;
    private DateTimeOffset? _until;
    private readonly DispatcherTimer _countdown = new() { Interval = TimeSpan.FromSeconds(1) };

    /// <param name="screens">the screens of this computer</param>
    /// <param name="end">what "Beenden" does: ends QuickDesk altogether, or in MatDesk the session alone</param>
    /// <param name="shareChanged">the person switched clipboard, files or sound in the bar</param>
    /// <param name="product">the name of the windows ("QuickDesk", "MatDesk")</param>
    /// <param name="endDescription">what a screen reader says of "Beenden"</param>
    /// <param name="revoke">"Nur noch ansehen lassen": the person takes the control back, the session stays (null: no such button)</param>
    /// <param name="detachUsb">step 14 B: "Trennen" of a USB device of the support (its id; null: this program takes no USB devices - no switch, no line)</param>
    public SessionOverlay(
        Func<IReadOnlyList<Screen>> screens,
        Action end,
        Action<ShareSwitches>? shareChanged = null,
        string product = "QuickDesk",
        string? endDescription = null,
        Action? revoke = null,
        Action<string>? detachUsb = null)
    {
        _detachUsb = detachUsb;
        UsbOffered = detachUsb is not null;
        _revoke = revoke;
        _screens = screens;
        _end = end;
        _shareChanged = shareChanged;
        _product = product;
        _endDescription = endDescription ?? T("Sitzung beenden und QuickDesk schließen", "End the session and close QuickDesk");
        _relayout = new DispatcherTimer { Interval = Settle };
        _relayout.Tick += (_, _) =>
        {
            _relayout.Stop();
            Relayout();
        };
        _countdown.Tick += (_, _) => Tick();
    }

    /// <summary>The windows that are up (tests): the four edges, the hints on the other monitors, the bar last.</summary>
    public IReadOnlyList<Window> Windows => _windows;

    /// <summary>Every window with the part of the notice it is and the physical pixels it covers (tests).</summary>
    public IReadOnlyList<(Window Window, OverlayPiece Piece)> Pieces => _placed;

    /// <summary>The window of the bar (tests); null while nothing is shown.</summary>
    public Window? Bar => _bar;

    public bool IsShown => _windows.Count > 0;

    /// <summary>True when every window of the frame and the bar is still up (somebody may have closed one, with Alt+F4 for example: they refuse that, but it is checked, not assumed).</summary>
    public bool IsComplete => IsShown && _windows.All(window => window.IsVisible);

    /// <summary>How often the windows were put up anew (tests: a change of the monitors or of the monitor that is seen does it, a new text does not).</summary>
    public int Layouts { get; private set; }

    /// <summary>True when the bar shown is narrower than <see cref="CompactBelow"/>: its buttons are icons only (tests).</summary>
    public bool IsCompact { get; private set; }

    /// <summary>The button "Nur noch ansehen lassen" (tests); it shows only while the one who watches steers.</summary>
    public Button? RevokeButton => _revokeButton;

    /// <summary>What the bar says: "Anna sieht Ihren Bildschirm" or "Anna steuert Ihren PC" (and "Steuerung angefragt" while the watcher asked to steer).</summary>
    public static string Describe(string who, string mode, bool controlRequested) =>
        mode == DeskModes.View
            ? F("{0} sieht Ihren Bildschirm", "{0} is viewing your screen", who) + (controlRequested ? T(" – Steuerung angefragt", " – control requested") : "")
            : F("{0} steuert Ihren PC", "{0} is controlling your PC", who);

    /// <summary>
    /// The same for an anonymous viewer (step 13): the banner and the time that is left come FIRST - "ANONYME VERBINDUNG · noch 12:41 – Anonym steuert Ihren PC" (English banner, name and time on an
    /// English system) -, so a bar that has to cut the text with "…" still shows them. The name is always <see cref="AnonymousWords.Name"/>, never <paramref name="who"/>.
    /// </summary>
    public static string Describe(string who, string mode, bool controlRequested, bool anonymous, DateTimeOffset? until) =>
        anonymous ? $"{AnonymousWords.Headline(until)} – {Describe(AnonymousWords.Name, mode, controlRequested)}" : Describe(who, mode, controlRequested);

    /// <summary>The session shown is an anonymous one (step 13): the bar and the hints count down to its end every second.</summary>
    public bool IsAnonymous => _anonymous;

    /// <summary>The countdown runs (tests).</summary>
    public bool IsCounting => _countdown.IsEnabled;

    /// <summary>Puts the time that is left into the texts again (the countdown's tick; tests call it - headless no timer runs). Nothing is laid out anew.</summary>
    public void Tick()
    {
        if (IsShown && _anonymous)
        {
            ShowTexts();
        }
    }

    /// <summary>The text in the bar (tests).</summary>
    public string? BarText => _text is null ? null : (_headline is { IsVisible: true } headline ? headline.Text : "") + _text.Text;

    /// <summary>The texts of the hints on the other monitors (tests): they say the same as the bar.</summary>
    public IReadOnlyList<string?> HintTexts => [.. _hintTexts.Select(text => text.Text)];

    /// <summary>The line under it: what the support did last with the clipboard, the sound or files (tests).</summary>
    public string? NoticeText => _notice?.Text;

    /// <summary>The three switches of the bar (tests): clipboard, files, sound.</summary>
    public (ToggleButton Clipboard, ToggleButton Files, ToggleButton Audio) Switches => (_clipboard, _files, _audio);

    /// <summary>Step 14 B: this program takes USB devices (the host says so): the bar has the switch "USB-Geräte".</summary>
    public bool UsbOffered
    {
        get => _usbOffered;
        set
        {
            _usbOffered = value && _detachUsb is not null;
            _usb.IsVisible = _usbOffered;
        }
    }

    private bool _usbOffered;

    /// <summary>Step 14 B: the switch "USB-Geräte" (tests); in the bar only when this program takes USB devices.</summary>
    public ToggleButton UsbSwitch => _usb;

    /// <summary>Step 14 B: the button of the attached USB devices - "USB: SanDisk Stick von Anna Meier" -, its menu has "Trennen" per device (tests); visible while there are some.</summary>
    public Button? UsbButton => _usbButton;

    /// <summary>The lines of the USB devices ("USB: &lt;Name&gt; von &lt;Viewer&gt;").</summary>
    public IReadOnlyList<string> UsbLines => [.. _usbDevices.Select(UsbHostWords.Line)];

    /// <summary>
    /// The USB devices of the support at this PC (the host's <c>UsbDevices</c>): the button shows the first ("USB: SanDisk Stick von Anna Meier", "+1" for more) and its menu has "Trennen" for each.
    /// Nothing is laid out anew.
    /// </summary>
    public void ShowUsb(IReadOnlyList<DeskUsbDevice> devices)
    {
        _usbDevices = devices;
        ShowUsbButton();
    }

    private void ShowUsbButton()
    {
        if (_usbButton is null)
        {
            return;
        }

        var lines = UsbLines;
        _usbButton.IsVisible = lines.Count > 0;
        var label = lines.Count == 0 ? "" : lines[0] + (lines.Count > 1 ? $" +{lines.Count - 1}" : "");
        if (_usbButton.Content is StackPanel panel && panel.Children.OfType<TextBlock>().FirstOrDefault() is { } word)
        {
            word.Text = label;
        }

        ToolTip.SetTip(_usbButton, string.Join(Environment.NewLine, lines));
        AutomationProperties.SetName(_usbButton, label);
        var menu = new MenuFlyout();
        foreach (var device in _usbDevices)
        {
            var item = new MenuItem { Header = $"{UsbHostWords.Detach}: {UsbHostWords.Line(device)}", Icon = new MatIcon { Icon = "x", Size = 14 } };
            var id = device.Id;
            item.Click += (_, _) => _detachUsb?.Invoke(id);
            menu.Items.Add(item);
        }

        _usbButton.Flyout = menu;
    }

    /// <summary>The monitors as the layout takes them: physical pixels, scale, primary (one stand-in where there are none, as headless).</summary>
    public static IReadOnlyList<OverlayScreen> ScreensOf(IReadOnlyList<Screen> screens) =>
        screens.Count > 0
            ? [.. screens.Select(screen => new OverlayScreen(new OverlayRect(screen.Bounds.X, screen.Bounds.Y, screen.Bounds.Width, screen.Bounds.Height), screen.Scaling, screen.IsPrimary))]
            : [new OverlayScreen(new OverlayRect(0, 0, 1280, 800), 1.0, true)];

    /// <summary>The switches show what is allowed (the person may have switched in the window).</summary>
    public void ShowShare(ShareSwitches share)
    {
        _share = share;
        _setting = true;
        _clipboard.IsChecked = share.Clipboard;
        _files.IsChecked = share.Files;
        _audio.IsChecked = share.Audio;
        _usb.IsChecked = share.Usb;
        _setting = false;
    }

    /// <summary>What the support did, in a line under the text of the bar. It stays until the next one - and is gone with the session.</summary>
    public void ShowNotice(string text)
    {
        _noticeText = text;
        if (_notice is not null)
        {
            _notice.Text = text;
            _notice.IsVisible = text.Length > 0;
        }
    }

    // The switches of a bar are made with the bar (a window that was taken down keeps its controls).
    private ToggleButton Switch(string icon, string name, bool on)
    {
        var button = new ToggleButton { Content = new MatIcon { Icon = icon, Size = 16 }, IsChecked = on, Height = 32, MinHeight = 0, MinWidth = 36, VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(button, name + T(" – ein oder aus", " – on or off"));
        AutomationProperties.SetName(button, name);
        button.IsCheckedChanged += (_, _) =>
        {
            if (!_setting)
            {
                _shareChanged?.Invoke(new ShareSwitches(_clipboard.IsChecked == true, _files.IsChecked == true, _audio.IsChecked == true, _usb.IsChecked == true));
            }
        };
        return button;
    }

    /// <summary>
    /// Puts the frame and the bar up for <paramref name="who"/> - who <b>sees</b> (<see cref="DeskModes.View"/>) or <b>steers</b> (<see cref="DeskModes.Control"/>, the default) - around the monitor
    /// <paramref name="captured"/> (the host's <c>ViewedMonitor</c> in physical pixels; null: the primary one). Called again it changes only the texts and the button "Nur noch ansehen lassen" -
    /// unless the monitors or the monitor that is seen changed (<see cref="OverlayLayout.Fingerprint"/>): then everything is laid out anew.
    /// </summary>
    /// <param name="anonymous">step 13: the viewer has no account - the bar starts with "ANONYME VERBINDUNG" and names him <see cref="AnonymousWords.Name"/></param>
    /// <param name="until">when that session ends by itself (the host's <c>SessionUntil</c>): the bar counts down to it every second</param>
    public void Show(string who, string mode = DeskModes.Control, bool controlRequested = false, OverlayRect? captured = null, bool anonymous = false, DateTimeOffset? until = null)
    {
        _anonymous = anonymous;
        _until = anonymous ? until : null;
        if (_anonymous)
        {
            _countdown.Start();
        }
        else
        {
            _countdown.Stop();
        }

        _who = who;
        _mode = mode == DeskModes.View ? DeskModes.View : DeskModes.Control;
        _controlRequested = controlRequested;
        _captured = captured is { Width: > 0, Height: > 0 } ? captured : null;
        var screens = ScreensOf(_screens());
        if (IsShown && (!IsComplete || OverlayLayout.Fingerprint(screens, _captured) != _fingerprint || _anonymous != _builtAnonymous))
        {
            // a window of the frame went missing, a monitor came, went or changed, or the viewer looks at another one: put the whole thing up again (also a bar that becomes anonymous
            // or stops being so: "Nur noch ansehen lassen" is an icon then, and a compact bar has a row of its own for the headline)
            TakeDown();
        }

        if (IsShown)
        {
            ShowTexts();
            return;
        }

        Build(screens);
    }

    /// <summary>The monitors changed (or may have): laid out again when they really did. Nothing happens while nothing is shown.</summary>
    public void Relayout()
    {
        if (IsShown)
        {
            Show(_who, _mode, _controlRequested, _captured, _anonymous, _until);
        }
    }

    /// <summary>Takes the frame and the bar down.</summary>
    public void Hide()
    {
        _relayout.Stop();
        _countdown.Stop();
        _anonymous = false;
        _until = null;
        Interlocked.Exchange(ref _watch, null)?.Dispose();
        if (_watchedScreens is { } watched)
        {
            watched.Changed -= OnScreensChanged;
            _watchedScreens = null;
        }

        TakeDown();
        _noticeText = "";
    }

    private void TakeDown()
    {
        _hiding = true;
        try
        {
            foreach (var window in _windows)
            {
                window.Close();
            }
        }
        finally
        {
            _hiding = false;
        }

        _windows.Clear();
        _placed.Clear();
        _hintTexts.Clear();
        _text = null;
        _headline = null;
        _notice = null;
        _revokeButton = null;
        _usbButton = null;
        _icon = null;
        _bar = null;
        _fingerprint = null;
    }

    private void Build(IReadOnlyList<OverlayScreen> screens)
    {
        _fingerprint = OverlayLayout.Fingerprint(screens, _captured);
        var pieces = OverlayLayout.Plan(screens, _captured, hints: true, BarWidth, BarHeight);
        var text = Describe(_who, _mode, _controlRequested, _anonymous, _until);

        // The edges first, then the hints, the bar last (it is the one on top of everything, and tests find it there).
        foreach (var piece in pieces.Where(piece => piece.Part is OverlayPart.Top or OverlayPart.Bottom or OverlayPart.Left or OverlayPart.Right))
        {
            AddEdge(piece);
        }

        foreach (var piece in pieces.Where(piece => piece.Part == OverlayPart.Hint))
        {
            AddHint(piece, text);
        }

        if (pieces.FirstOrDefault(piece => piece.Part == OverlayPart.Bar) is { } bar)
        {
            AddBar(bar, text);
        }

        Layouts++;
        Watch();
    }

    // Told when the monitors change: Windows' display events (connected, removed, resolution) and Avalonia's screens (all systems) - both only start the settle timer.
    private void Watch()
    {
        _watch ??= OverlayWindows.WatchDisplays(() => Dispatcher.UIThread.Post(DisplaysChanged));
        if (_watchedScreens is null && _bar?.Screens is { } screens)
        {
            _watchedScreens = screens;
            screens.Changed += OnScreensChanged;
        }
    }

    private void OnScreensChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(DisplaysChanged);

    private void DisplaysChanged()
    {
        if (!IsShown)
        {
            return;
        }

        _relayout.Stop();
        _relayout.Interval = Settle;
        _relayout.Start();
    }

    // The bar's first line. An anonymous session (step 13): "ANONYME VERBINDUNG · noch 12:41 – " is a text of its own - docked left of the line in a wide bar, a row of its own over the
    // whole width in a compact one (AddBar) -, the rest ("Anonym steuert Ihren PC") ends in "…" where the bar is narrow: the banner and the time stay readable at every width. Together they
    // are the words of Describe.
    private void ShowBarText()
    {
        if (_text is null || _headline is null)
        {
            return;
        }

        _headline.IsVisible = _anonymous;
        _headline.Text = _anonymous ? AnonymousWords.Headline(_until) + " – " : "";
        _text.Text = _anonymous ? Describe(AnonymousWords.Name, _mode, _controlRequested) : Describe(_who, _mode, _controlRequested);
    }

    private void ShowTexts()
    {
        var text = Describe(_who, _mode, _controlRequested, _anonymous, _until);
        ShowBarText();

        foreach (var hint in _hintTexts)
        {
            hint.Text = text;
        }

        ShowMode();
    }

    // The icon and the button follow the mode: an eye while he only watches, a keyboard (and "Nur noch ansehen lassen") while he steers.
    private void ShowMode()
    {
        if (_icon is not null)
        {
            _icon.Icon = _mode == DeskModes.View ? "eye" : "keyboard";
        }

        if (_revokeButton is not null)
        {
            _revokeButton.IsVisible = _mode == DeskModes.Control && _revoke is not null;
        }
    }

    private Window NewOverlayWindow(OverlayPiece piece)
    {
        var area = piece.Area;
        var scaling = piece.Scaling > 0 ? piece.Scaling : 1;
        var window = new Window
        {
            SystemDecorations = SystemDecorations.None,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            CanResize = false,
            Focusable = false,
            Position = new PixelPoint(area.X, area.Y),
            Width = area.Width / scaling,
            Height = area.Height / scaling,
            MinWidth = 0,
            MinHeight = 0,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Title = _product,
        };
        // the frame, the bar and the hints in the full red of the light theme in both modes (the danger colour of dark mode is a pale pink: a frame that warns must not look soft)
        window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        window.Use(Window.BackgroundProperty, "Mat.Danger");

        // Whoever watches steers the mouse and the keys: the frame and the bar must not be closable by them (Alt+F4, the task bar). Only "Beenden" (the whole program) and Hide() take them down.
        window.Closing += (_, e) =>
        {
            // not on application shutdown or when Windows shuts down: those must go through
            if (!_hiding && e.CloseReason == WindowCloseReason.WindowClosing)
            {
                e.Cancel = true;
            }
        };

        // A window that lands on a monitor of another scale is resized by the toolkit (and by Windows): it goes back onto its pixels.
        window.ScalingChanged += (_, _) => Place(window, area);
        _windows.Add(window);
        _placed.Add((window, piece));
        return window;
    }

    // Shown, then put exactly onto its physical pixels and left out of captures (Windows; elsewhere and headless nothing happens).
    private static void ShowPlaced(Window window, OverlayRect area)
    {
        window.Show();
        Place(window, area);
        if (window.TryGetPlatformHandle()?.Handle is { } handle && handle != 0)
        {
            OverlayWindows.ExcludeFromCapture(handle);
        }
    }

    private static void Place(Window window, OverlayRect area)
    {
        if (window.TryGetPlatformHandle()?.Handle is { } handle && handle != 0)
        {
            OverlayWindows.Place(handle, area);
        }
    }

    private void AddEdge(OverlayPiece piece) => ShowPlaced(NewOverlayWindow(piece), piece.Area);

    // A monitor the viewer does not see: a small tag with the same words as the bar, so nobody misses that somebody is in.
    private void AddHint(OverlayPiece piece, string text)
    {
        var window = NewOverlayWindow(piece);
        var label = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        label.Use(TextBlock.ForegroundProperty, "Mat.OnDanger");
        var icon = new MatIcon { Icon = "eye", Size = 14, VerticalAlignment = VerticalAlignment.Center };
        icon.Use(MatIcon.ForegroundProperty, "Mat.OnDanger");
        // A DockPanel, not a horizontal StackPanel: the label gets the width that is left (the hint is small), so a long text ends in "…" instead of being cut off at the edge.
        DockPanel.SetDock(icon, Dock.Left);
        icon.Margin = new Thickness(0, 0, 6, 0);
        window.Content = new Border
        {
            Padding = new Thickness(8, 0),
            ClipToBounds = true,
            Child = new DockPanel { HorizontalAlignment = HorizontalAlignment.Center, LastChildFill = true, Children = { icon, label } },
        };
        AutomationProperties.SetName(window, text);
        _hintTexts.Add(label);
        ShowPlaced(window, piece.Area);
    }

    // The words of a button of ShareUi.Button hidden (kept in the tree: the automation name and the tests' search by them stay), its icon alone.
    private static void IconOnly(Button button)
    {
        if (button.Content is StackPanel panel)
        {
            foreach (var word in panel.Children.OfType<TextBlock>())
            {
                word.IsVisible = false;
            }
        }
    }

    private void AddBar(OverlayPiece piece, string text)
    {
        var window = NewOverlayWindow(piece);
        _bar = window;
        // the switches and buttons in the colours of the red bar (no accent on red)
        window.Styles.Add(MatDesk.Look.DeskLook.OnDangerStyles());
        _text = new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        _text.Use(TextBlock.ForegroundProperty, "Mat.OnDanger");
        // step 13: the banner and the time of an anonymous session - docked left of the rest of the line, so they are cut last
        _headline = new TextBlock { FontWeight = FontWeight.Bold, TextTrimming = TextTrimming.CharacterEllipsis, IsVisible = false };
        _headline.Use(TextBlock.ForegroundProperty, "Mat.OnDanger");
        DockPanel.SetDock(_headline, Dock.Left);
        _notice = new TextBlock { Text = _noticeText, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, IsVisible = _noticeText.Length > 0 };
        _notice.Use(TextBlock.ForegroundProperty, "Mat.OnDanger");
        var end = ShareUi.Button("power", T("Beenden", "End"), MatDesk.Look.DeskLook.OnDangerButton);
        end.Click += (_, _) => _end();
        _revokeButton = ShareUi.Button("eye", T("Nur noch ansehen lassen", "Switch to view only"), MatDesk.Look.DeskLook.OnDangerButton);
        _revokeButton.Click += (_, _) => _revoke?.Invoke();
        ToolTip.SetTip(_revokeButton, T("Nimmt Maus und Tastatur zurück – er sieht weiter zu, die Sitzung bleibt.", "Takes back the mouse and keyboard – they keep watching, the session stays."));
        AutomationProperties.SetName(end, _endDescription);

        // A narrow bar (40 % of a small or highly scaled monitor) has the two buttons as icons only - their words stay the tip and what a screen reader says - so the text keeps room.
        IsCompact = piece.Area.Width / (piece.Scaling > 0 ? piece.Scaling : 1) < CompactBelow;
        if (IsCompact)
        {
            IconOnly(end);
            ToolTip.SetTip(end, _endDescription);
            IconOnly(_revokeButton);
            ToolTip.SetTip(_revokeButton, T("Nur noch ansehen lassen: nimmt Maus und Tastatur zurück – er sieht weiter zu, die Sitzung bleibt.", "Switch to view only: takes back the mouse and keyboard – they keep watching, the session stays."));
        }
        else if (_anonymous)
        {
            // step 13: "ANONYME VERBINDUNG · noch 12:41" needs its room - "Nur noch ansehen lassen" is an icon (its words stay tip and automation name), "Beenden" keeps its word
            IconOnly(_revokeButton);
            ToolTip.SetTip(_revokeButton, T("Nur noch ansehen lassen: nimmt Maus und Tastatur zurück – er sieht weiter zu, die Sitzung bleibt.", "Switch to view only: takes back the mouse and keyboard – they keep watching, the session stays."));
        }

        var content = new DockPanel { Margin = new Thickness(16, 0, 8, 0), LastChildFill = true };
        DockPanel.SetDock(end, Dock.Right);
        content.Children.Add(end);
        _clipboard = Switch("clipboard", T("Zwischenablage", "Clipboard"), _share.Clipboard);
        _files = Switch("upload", T("Dateien empfangen", "Receive files"), _share.Files);
        _audio = Switch("bell", T("Ton", "Sound"), _share.Audio);
        _usb = Switch("plug", UsbHostWords.Switch, _share.Usb);
        _usb.IsVisible = _usbOffered;
        var switches = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(8, 0), VerticalAlignment = VerticalAlignment.Center, Children = { _clipboard, _files, _audio, _usb } };
        // step 14 B: the attached USB devices of the support - "USB: SanDisk Stick von Anna Meier", "Trennen" in its menu (an icon only in a compact bar)
        _usbButton = ShareUi.Button("plug", "", MatDesk.Look.DeskLook.OnDangerButton);
        _usbButton.Margin = new Thickness(0, 0, 6, 0);
        _usbButton.MaxWidth = IsCompact ? 48 : 260;
        if (IsCompact)
        {
            IconOnly(_usbButton);
        }

        DockPanel.SetDock(_usbButton, Dock.Right);
        content.Children.Add(_usbButton);
        ShowUsbButton();
        // every button of the bar as high as its switches
        foreach (var button in new Button[] { end, _revokeButton, _usbButton })
        {
            button.VerticalAlignment = VerticalAlignment.Center;
            button.Height = 32;
            button.MinHeight = 0;
        }

        _revokeButton.Margin = new Thickness(0, 0, 6, 0);
        DockPanel.SetDock(_revokeButton, Dock.Right);
        content.Children.Add(_revokeButton);
        DockPanel.SetDock(switches, Dock.Right);
        content.Children.Add(switches);
        // step 13: in a compact bar the switches and the buttons leave the line too little for "ANONYME VERBINDUNG · noch 12:41" (115 DIP of 266 at 409 DIP): the headline gets a row of its
        // own over the whole width of the bar, the rest of the line (the words, the notice, the switches and the buttons) goes under it - the banner and the time are never cut.
        var stacked = _anonymous && IsCompact;
        var line = stacked ? new DockPanel { LastChildFill = true, Children = { _text } } : new DockPanel { LastChildFill = true, Children = { _headline, _text } };
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { line, _notice } };
        ShowBarText();
        _icon = new MatIcon { Icon = "eye", Size = 18, VerticalAlignment = VerticalAlignment.Center };
        _icon.Use(MatIcon.ForegroundProperty, "Mat.OnDanger");
        // The icon and the text take what is left after the buttons and the switches (the last child of the DockPanel): a DockPanel again, so the text ends in "…" there and never runs
        // over the switches (a horizontal StackPanel would give it unlimited width - drawn over them and catching their clicks).
        DockPanel.SetDock(_icon, Dock.Left);
        _icon.Margin = new Thickness(0, 0, 10, 0);
        content.Children.Add(new DockPanel { ClipToBounds = true, LastChildFill = true, Children = { _icon, texts } });
        ShowMode();
        if (stacked)
        {
            _headline.FontSize = HeadlineSizeStacked;
            _headline.Margin = new Thickness(16, 1, 8, 0);
            DockPanel.SetDock(_headline, Dock.Top);

            // what is left under it can be 31 DIP high: the buttons and the switches a little lower, the words and the notice a little smaller
            foreach (var button in new Button[] { end, _revokeButton, _usbButton, _clipboard, _files, _audio, _usb })
            {
                button.MinHeight = 0;
                button.Height = StackedButtonHeight;
                button.Padding = new Thickness(6, 0);
                button.VerticalAlignment = VerticalAlignment.Center;
            }

            _text.FontSize = 12;
            _notice.FontSize = 11;
            window.Content = new Border { Child = new DockPanel { LastChildFill = true, Children = { _headline, content } } };
        }
        else
        {
            window.Content = new Border { Child = content };
        }

        _builtAnonymous = _anonymous;
        ShowPlaced(window, piece.Area);
    }
}

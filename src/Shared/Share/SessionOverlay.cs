using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Mat.Remote.Contracts.Desk;
using MatDesktop;

namespace ThixDesk.Share;

/// <summary>
/// What the person sees while somebody watches: a red frame around every screen and a bar on top - "Name sieht Ihren Bildschirm" with "Beenden", which closes
/// QuickDesk altogether. The frame is four thin windows (one per edge), so that nothing but the edges is covered and no window has to be click-through; the
/// bar is one more. All of them stay on top, out of the task bar, and are taken down with the session.
/// </summary>
public sealed class SessionOverlay
{
    /// <summary>The width of the frame in device-independent pixels.</summary>
    public const double Thickness = 6;

    private const double BarWidth = 900;
    private const double BarHeight = 58;

    private readonly Func<IReadOnlyList<Screen>> _screens;
    private readonly Action _end;
    private readonly string _product;
    private readonly string _endDescription;
    private readonly List<Window> _windows = [];
    private readonly Action<ShareSwitches>? _shareChanged;
    private readonly Action? _revoke;
    private Button? _revokeButton;
    private MatIcon? _icon;
    private ToggleButton _clipboard = new();
    private ToggleButton _files = new();
    private ToggleButton _audio = new();
    private ShareSwitches _share = ShareSwitches.All;
    private TextBlock? _text;
    private TextBlock? _notice;
    private string _noticeText = "";
    private bool _setting;
    private bool _hiding;
    private string _mode = DeskModes.Control;

    /// <param name="screens">the screens of this computer</param>
    /// <param name="end">what "Beenden" does: ends QuickDesk altogether, or in ThixDesk the session alone</param>
    /// <param name="shareChanged">the person switched clipboard, files or sound in the bar</param>
    /// <param name="product">the name of the windows ("QuickDesk", "ThixDesk")</param>
    /// <param name="endDescription">what a screen reader says of "Beenden"</param>
    /// <param name="revoke">"Nur noch ansehen lassen": the person takes the control back, the session stays (null: no such button)</param>
    public SessionOverlay(
        Func<IReadOnlyList<Screen>> screens,
        Action end,
        Action<ShareSwitches>? shareChanged = null,
        string product = "QuickDesk",
        string endDescription = "Sitzung beenden und QuickDesk schließen",
        Action? revoke = null)
    {
        _revoke = revoke;
        _screens = screens;
        _end = end;
        _shareChanged = shareChanged;
        _product = product;
        _endDescription = endDescription;
    }

    /// <summary>The windows that are up (tests): four per screen and the bar.</summary>
    public IReadOnlyList<Window> Windows => _windows;

    public bool IsShown => _windows.Count > 0;

    /// <summary>True when every window of the frame and the bar is still up (somebody may have closed one, with Alt+F4 for example: they refuse that, but it is checked, not assumed).</summary>
    public bool IsComplete => IsShown && _windows.All(window => window.IsVisible);

    /// <summary>The button "Nur noch ansehen lassen" (tests); it shows only while the one who watches steers.</summary>
    public Button? RevokeButton => _revokeButton;

    /// <summary>What the bar says: "Anna sieht Ihren Bildschirm" or "Anna steuert Ihren PC" (and "Steuerung angefragt" while the watcher asked to steer).</summary>
    public static string Describe(string who, string mode, bool controlRequested) =>
        mode == DeskModes.View
            ? $"{who} sieht Ihren Bildschirm" + (controlRequested ? " – Steuerung angefragt" : "")
            : $"{who} steuert Ihren PC";

    /// <summary>The text in the bar (tests).</summary>
    public string? BarText => _text?.Text;

    /// <summary>The line under it: what the support did last with the clipboard, the sound or files (tests).</summary>
    public string? NoticeText => _notice?.Text;

    /// <summary>The three switches of the bar (tests): clipboard, files, sound.</summary>
    public (ToggleButton Clipboard, ToggleButton Files, ToggleButton Audio) Switches => (_clipboard, _files, _audio);

    /// <summary>The switches show what is allowed (the person may have switched in the window).</summary>
    public void ShowShare(ShareSwitches share)
    {
        _share = share;
        _setting = true;
        _clipboard.IsChecked = share.Clipboard;
        _files.IsChecked = share.Files;
        _audio.IsChecked = share.Audio;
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
        var button = new ToggleButton { Content = new MatIcon { Icon = icon, Size = 16 }, IsChecked = on };
        ToolTip.SetTip(button, name + " – ein oder aus");
        AutomationProperties.SetName(button, name);
        button.IsCheckedChanged += (_, _) =>
        {
            if (!_setting)
            {
                _shareChanged?.Invoke(new ShareSwitches(_clipboard.IsChecked == true, _files.IsChecked == true, _audio.IsChecked == true));
            }
        };
        return button;
    }

    /// <summary>
    /// Puts the frame and the bar up for <paramref name="who"/> - who <b>sees</b> (<see cref="DeskModes.View"/>) or <b>steers</b> (<see cref="DeskModes.Control"/>, the default) -; a second call only changes the text
    /// and the button "Nur noch ansehen lassen".
    /// </summary>
    public void Show(string who, string mode = DeskModes.Control, bool controlRequested = false)
    {
        _mode = mode == DeskModes.View ? DeskModes.View : DeskModes.Control;
        var text = Describe(who, _mode, controlRequested);
        if (IsShown && !IsComplete)
        {
            // a window of the frame went missing: put the whole thing up again
            Hide();
        }

        if (IsShown)
        {
            if (_text is not null)
            {
                _text.Text = text;
            }

            ShowMode();
            return;
        }

        var screens = _screens();
        var rectangles = screens.Count > 0
            ? screens.Select(screen => (screen.Bounds, screen.Scaling, screen.IsPrimary)).ToList()
            : [(new PixelRect(0, 0, 1280, 800), 1.0, true)];
        foreach (var (bounds, scaling, primary) in rectangles)
        {
            var thickness = Math.Max(2, (int)Math.Round(Thickness * scaling));
            AddEdge(new PixelRect(bounds.X, bounds.Y, bounds.Width, thickness), scaling);
            AddEdge(new PixelRect(bounds.X, bounds.Bottom - thickness, bounds.Width, thickness), scaling);
            AddEdge(new PixelRect(bounds.X, bounds.Y + thickness, thickness, bounds.Height - (2 * thickness)), scaling);
            AddEdge(new PixelRect(bounds.Right - thickness, bounds.Y + thickness, thickness, bounds.Height - (2 * thickness)), scaling);
            if (primary || screens.Count == 0)
            {
                AddBar(bounds, scaling, text);
            }
        }

        if (_text is null && rectangles.Count > 0)
        {
            var first = rectangles[0];
            AddBar(first.Bounds, first.Scaling, text);
        }
    }

    /// <summary>Takes the frame and the bar down.</summary>
    public void Hide()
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
        _text = null;
        _notice = null;
        _revokeButton = null;
        _icon = null;
        _noticeText = "";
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

    private Window NewOverlayWindow(PixelRect area, double scaling)
    {
        var window = new Window
        {
            SystemDecorations = SystemDecorations.None,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            CanResize = false,
            Focusable = false,
            Position = area.Position,
            Width = area.Width / scaling,
            Height = area.Height / scaling,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Title = _product,
        };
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
        _windows.Add(window);
        return window;
    }

    private void AddEdge(PixelRect area, double scaling)
    {
        var window = NewOverlayWindow(area, scaling);
        window.MinWidth = 0;
        window.MinHeight = 0;
        window.Show();
    }

    private void AddBar(PixelRect screen, double scaling, string text)
    {
        var width = (int)Math.Round(BarWidth * scaling);
        var height = (int)Math.Round(BarHeight * scaling);
        var area = new PixelRect(screen.X + ((screen.Width - width) / 2), screen.Y + (int)Math.Round(Thickness * scaling), width, height);
        var window = NewOverlayWindow(area, scaling);
        _text = new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        _text.Use(TextBlock.ForegroundProperty, "Mat.OnDanger");
        _notice = new TextBlock { Text = _noticeText, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, IsVisible = _noticeText.Length > 0 };
        _notice.Use(TextBlock.ForegroundProperty, "Mat.OnDanger");
        var end = ShareUi.Button("power", "Beenden");
        end.Click += (_, _) => _end();
        _revokeButton = ShareUi.Button("eye", "Nur noch ansehen lassen");
        _revokeButton.Click += (_, _) => _revoke?.Invoke();
        ToolTip.SetTip(_revokeButton, "Nimmt Maus und Tastatur zurück – er sieht weiter zu, die Sitzung bleibt.");
        Avalonia.Automation.AutomationProperties.SetName(end, _endDescription);
        var content = new DockPanel { Margin = new Thickness(16, 0, 8, 0), LastChildFill = true };
        DockPanel.SetDock(end, Dock.Right);
        content.Children.Add(end);
        _clipboard = Switch("clipboard", "Zwischenablage", _share.Clipboard);
        _files = Switch("upload", "Dateien empfangen", _share.Files);
        _audio = Switch("volume", "Ton", _share.Audio);
        var switches = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(8, 0), VerticalAlignment = VerticalAlignment.Center, Children = { _clipboard, _files, _audio } };
        DockPanel.SetDock(_revokeButton, Dock.Right);
        content.Children.Add(_revokeButton);
        DockPanel.SetDock(switches, Dock.Right);
        content.Children.Add(switches);
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _text, _notice } };
        _icon = new MatIcon { Icon = "eye", Size = 18, VerticalAlignment = VerticalAlignment.Center };
        _icon.Use(MatIcon.ForegroundProperty, "Mat.OnDanger");
        content.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _icon, texts } });
        ShowMode();
        window.Content = new Border { Child = content };
        window.Show();
    }
}

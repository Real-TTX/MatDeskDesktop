using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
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

    private const double BarWidth = 600;
    private const double BarHeight = 46;

    private readonly Func<IReadOnlyList<Screen>> _screens;
    private readonly Action _end;
    private readonly string _product;
    private readonly string _endDescription;
    private readonly List<Window> _windows = [];
    private TextBlock? _text;
    private bool _hiding;

    /// <param name="screens">the screens of this computer</param>
    /// <param name="end">what "Beenden" does: ends QuickDesk altogether, or in ThixDesk the session alone</param>
    /// <param name="product">the name of the windows ("QuickDesk", "ThixDesk")</param>
    /// <param name="endDescription">what a screen reader says of "Beenden"</param>
    public SessionOverlay(Func<IReadOnlyList<Screen>> screens, Action end, string product = "QuickDesk", string endDescription = "Sitzung beenden und QuickDesk schließen")
    {
        _screens = screens;
        _end = end;
        _product = product;
        _endDescription = endDescription;
    }

    /// <summary>The windows that are up (tests): four per screen and the bar.</summary>
    public IReadOnlyList<Window> Windows => _windows;

    public bool IsShown => _windows.Count > 0;

    /// <summary>True when every window of the frame and the bar is still up (somebody may have closed one, with Alt+F4 for example: they refuse that, but it is checked, not assumed).</summary>
    public bool IsComplete => IsShown && _windows.All(window => window.IsVisible);

    /// <summary>The text in the bar (tests).</summary>
    public string? BarText => _text?.Text;

    /// <summary>Puts the frame and the bar up for <paramref name="who"/>; a second call only changes the text.</summary>
    public void Show(string who)
    {
        var text = $"{who} sieht Ihren Bildschirm";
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
        _text = new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        _text.Use(TextBlock.ForegroundProperty, "Mat.OnDanger");
        var end = ShareUi.Button("power", "Beenden");
        end.Click += (_, _) => _end();
        Avalonia.Automation.AutomationProperties.SetName(end, _endDescription);
        var content = new DockPanel { Margin = new Thickness(16, 0, 8, 0), LastChildFill = true };
        DockPanel.SetDock(end, Dock.Right);
        content.Children.Add(end);
        content.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { new MatIcon { Icon = "eye", Size = 18 }.Use(MatIcon.ForegroundProperty, "Mat.OnDanger"), _text } });
        window.Content = new Border { Child = content };
        window.Show();
    }
}

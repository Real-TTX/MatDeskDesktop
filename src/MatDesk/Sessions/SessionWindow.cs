using Avalonia;
using Avalonia.Controls;
using MatDesktop;
using MatDesk.Controls;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Sessions;

/// <summary>
/// A window of its own around one <see cref="SessionView"/>: when the settings say "Eigenes Fenster" or "Vollbild", when a tab was undocked, or
/// for full screen. Its title bar is the bar of the session (logo, name, tools; <see cref="SessionView.BarHost"/>) - in full screen it goes and the floating one comes. Closing it ends the session (after asking, when the setting says so); "Andocken" gives the session back to the main window.
/// </summary>
public sealed class SessionWindow : MatWindow
{
    /// <summary>The height of the one bar of a session, here and in the main window.</summary>
    public const double BarHeight = 52;

    private readonly MatTitleBar _titleBar = new() { Height = BarHeight };
    private readonly Border _barSlot = new();
    private readonly DockPanel _root = new();
    private bool _closeConfirmed;
    private bool _handedOver;

    internal SessionWindow(SessionView view)
    {
        View = view;
        // The title carries the view's mark (step 12): the other computer finds this window by it when it is this very PC.
        Title = TitleOf(view);
        view.StateChanged += (_, _) => Title = TitleOf(view);
        Icon = Ui.AppIcon;
        Width = 1280;
        Height = 800;
        MinWidth = 640;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        this.Use(BackgroundProperty, "Mat.Surface");
        view.IsDocked = false;
        view.MinimizeRequested += Minimize;
        UseOwnTitleBar(BarHeight);
        _titleBar.Logo = Ui.Logo;
        _titleBar.AppName = AppInfo.DisplayName;
        _titleBar.Use(BackgroundProperty, Look.DeskLook.BarBrush);
        OnlyLogo(_titleBar);
        _barSlot.Child = view.TakeBar();
        _titleBar.Center = _barSlot;
        _root.Children.Add(Ui.Docked(_titleBar, Dock.Top));
        _root.Children.Add(view);
        Content = _root;
    }

    /// <summary>A title bar with the logo alone at its left: the tabs or the name of the other computer follow at once.</summary>
    internal static void OnlyLogo(MatTitleBar bar)
    {
        bar.IsNameVisible = false;
        bar.BrandWidth = OperatingSystem.IsMacOS() ? 40 : 62;
    }

    /// <summary>The title bar with the bar of the session (tests).</summary>
    internal MatTitleBar TitleBar => _titleBar;

    private void Minimize(object? sender, EventArgs e) => WindowState = WindowState.Minimized;

    /// <summary>"Sie steuern MUELLER-PC – MatDesk · td…": the direction and the mark of the view (<see cref="SessionView.SelfMark"/>).</summary>
    internal static string TitleOf(SessionView view) => $"{view.DirectionText} – {AppInfo.DisplayName} · {view.SelfMark}";

    /// <summary>The session in this window.</summary>
    public SessionView View { get; }

    /// <summary>The open sessions that are in windows of their own (tests).</summary>
    public static IReadOnlyList<SessionWindow> OpenSessions => [.. SessionHub.Windows];

    /// <summary>Opens the session with a computer in a window of its own (tests, the end-to-end runs), whatever the settings say.</summary>
    public static SessionWindow Show(DeskTarget target) => SessionHub.OpenInWindow(target);

    public bool IsConnected => View.IsConnected;

    public bool HasPicture => View.HasPicture;

    public PixelSize PictureSize => View.PictureSize;

    public string StateText => View.StateText;

    public string? LastDrawError => View.LastDrawError;

    public int Draws => View.Draws;

    public int Misses => View.Misses;

    public void ToggleFullScreen()
    {
        WindowState = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty)
        {
            View.IsFullScreen = WindowState == WindowState.FullScreen;
            _titleBar.IsVisible = !View.IsFullScreen;
        }
    }

    /// <summary>The session goes elsewhere (docked): the window closes without ending it.</summary>
    internal void HandOver()
    {
        _handedOver = true;
        View.MinimizeRequested -= Minimize;
        View.IsFullScreen = false;
        _barSlot.Child = null;
        _root.Children.Remove(View);
        Content = null;
        Close();
    }

    /// <summary>The application ends: close without asking.</summary>
    internal void CloseNow()
    {
        _closeConfirmed = true;
        Close();
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_handedOver)
        {
            return;
        }

        // the person closes the window; the end of the program and of the computer asks nobody (a window that stays open would refuse it)
        if (!_closeConfirmed && e.CloseReason is not (WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown))
        {
            e.Cancel = true;
            if (await View.ConfirmCloseAsync())
            {
                _closeConfirmed = true;
                Close();
            }

            return;
        }

        SessionHub.Ended(View);
    }
}

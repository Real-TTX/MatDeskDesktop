using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;
using MatDesk.Controls;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Platform;
using MatDesk.Pages;
using MatDesk.Sessions;

namespace MatDesk;

/// <summary>
/// The main window: Start, Einstellungen and About in one window (DESK-03/04). The server form opens on top of the settings and "Zurück" (or
/// Esc) returns to where it was opened. Closing the window only hides it: MatDesk keeps running in the tray / menu bar (sessions stay
/// open). Keys: Ctrl/Cmd+1 the start page, +, the settings, +B fold the menu, Esc back.
/// </summary>
public partial class MainWindow : MatWindow
{
    private readonly StartPage _start = new();
    private readonly Lazy<SettingsPage> _settings = new(() => new SettingsPage());
    private readonly Lazy<AboutPage> _about = new(() => new AboutPage());
    private readonly ServerForm _serverForm = new();
    private readonly ProfileForm _profileForm = new();
    private readonly Stack<(Control Page, MatNavItem? Nav)> _history = new();
    private readonly DispatcherTimer _sizeTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly DispatcherTimer _sessionTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly MatNavItem _navStart;
    private readonly MatNavItem _navSettings;
    private readonly Dictionary<SessionView, Button> _sessionTabs = [];
    private readonly Button _pageTab;
    private SessionView? _shownSession;
    private bool _hasTabs;

    public MainWindow()
    {
        InitializeComponent();
        UseOwnTitleBar();
        var settings = SettingsService.Get();
        Width = settings.WindowWidth;
        Height = settings.WindowHeight;

        TitleBar.Logo = Ui.Logo;
        TitleBar.CloseRequested += (_, e) =>
        {
            e.Handled = true;
            Hide();
        };

        var command = Ui.CommandKey.Name;
        _navStart = new MatNavItem("home", "Start", $"{command}+1") { IsCurrent = true };
        _navSettings = new MatNavItem("settings", T("Einstellungen", "Settings"), $"{command}+,");
        Sidebar.Items.Add(_navStart);
        Sidebar.Settings = _navSettings;
        Sidebar.TitleBar = TitleBar;
        Sidebar.Version = AppInfo.Version;
        Sidebar.Channel = AppInfo.Channel;
        Sidebar.IsFolded = settings.IsSidebarCollapsed;
        Sidebar.FoldShortcut = $"{command}+B";
        Sidebar.ItemInvoked += (_, item) => OnNavInvoked(item);
        Sidebar.AboutRequested += (_, _) => ShowAbout();
        Sidebar.UpdateRequested += (_, _) => ShowAbout();
        Sidebar.FoldChanged += (_, folded) =>
        {
            SettingsService.Remember(current => current with { IsSidebarCollapsed = folded });
            ApplySidebar();
        };
        AddToMenuFoot();
        PageHost.Content = _start;

        _sizeTimer.Tick += (_, _) =>
        {
            _sizeTimer.Stop();
            if (WindowState == WindowState.Normal)
            {
                SettingsService.Remember(current => current with { WindowWidth = Width, WindowHeight = Height });
            }
        };
        Resized += (_, _) =>
        {
            _sizeTimer.Stop();
            _sizeTimer.Start();
        };

        _serverForm.Closed = message => Back(message, ShownMessage);
        _profileForm.Closed = message => Back(message, ShownMessage);

        SessionStatus.Click += (_, _) =>
        {
            if (SessionHub.OpenSessions.FirstOrDefault() is { } first)
            {
                SessionHub.Show(first);
            }
        };
        _pageTab = PageTab();
        Tabs.Children.Add(_pageTab);
        TabStrip.SizeChanged += (_, _) => FitTabs();
        BarSlot.SizeChanged += (_, _) => FitTabs();
        SessionHub.Main = this;
        SessionHub.Changed += (_, _) => Ui.Post(RefreshSessions);
        Closed += (_, _) =>
        {
            if (SessionHub.Main == this)
            {
                SessionHub.Main = null;
            }
        };
        _sessionTimer.Tick += (_, _) => RefreshSessions();
        _sessionTimer.Start();

        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        UpdateCoordinator.Checked += (_, _) => Ui.Post(ApplySidebar);
        SettingsService.Changed += (_, _) => Ui.Post(RefreshServerStatus);
        CloudSyncService.StatusChanged += (_, _) => Ui.Post(RefreshCloudStatus);
        ApplySidebar();
    }

    /// <summary>Set by App when the application ends: then the window really closes.</summary>
    public bool IsExiting { get; set; }

    public bool IsSidebarCollapsed => Sidebar.IsFolded;

    public Button SidebarToggle => Sidebar.FoldButton;

    /// <summary>The version at the foot of the menu (<c>Version 1.0.0 · release</c>, SETUP-07): it opens About.</summary>
    public Button VersionButton => Sidebar.VersionButton;

    public TextBlock ServerText { get; private set; } = null!;

    public TextBlock CloudText { get; private set; } = null!;

    public StartPage StartPage => _start;

    public SettingsPage SettingsPage => _settings.Value;

    public ServerForm ServerForm => _serverForm;

    public ProfileForm ProfileForm => _profileForm;

    public object? CurrentPage => PageHost.Content;

    private Button ServerStatus { get; set; } = null!;

    private Ellipse ServerDot { get; set; } = null!;

    private Button CloudStatus { get; set; } = null!;

    private Ellipse CloudDot { get; set; } = null!;

    public void ToggleSidebar() => Sidebar.IsFolded = !Sidebar.IsFolded;

    public MatNav Menu => Sidebar;

    /// <summary>Tray, second start, Dock: show the window in front.</summary>
    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        WindowActivation.BringToFront(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
    }

    // ---------------------------------------------------------------------------------------------------------------- sections

    public void ShowStart() => ShowSection(_navStart, _start);

    public void ShowSettings(string? tab = null)
    {
        ShowSection(_navSettings, _settings.Value);
        if (tab is not null)
        {
            _settings.Value.SelectTab(tab);
        }
    }

    public void ShowAbout() => ShowSection(null, _about.Value);

    // ---------------------------------------------------------------------------------------------------------------- pages on top

    /// <summary>The form of a server (null: a new one), on top of the page shown now.</summary>
    public void ShowServerForm(Guid? serverId)
    {
        _serverForm.Load(serverId);
        Push(_serverForm);
    }

    /// <summary>Step 14 A: the form of a profile of a server account (null: a new one), on top of the page shown now.</summary>
    public void ShowProfileForm(Guid serverId, Guid? profileId)
    {
        _profileForm.Load(serverId, profileId);
        Push(_profileForm);
    }

    /// <summary>Back to the page a form was opened from (the start page when there is none).</summary>
    public void GoBack()
    {
        if (_history.Count == 0)
        {
            ShowStart();
            return;
        }

        var (page, nav) = _history.Pop();
        Sidebar.Select(nav);
        PageHost.Content = page;
        ShowPage();
    }

    private void Back(string? message, Action<string, InfoSeverity> show)
    {
        GoBack();
        if (message is not null)
        {
            show(message, InfoSeverity.Success);
        }
    }

    // The message of a closed form goes to the page it came back to.
    private void ShownMessage(string text, InfoSeverity severity)
    {
        if (PageHost.Content == _settings.Value)
        {
            if (_settings.Value.IsProfilesTabShown)
            {
                _settings.Value.Profiles.ShowMessage(text, severity);
            }
            else
            {
                _settings.Value.Servers.ShowMessage(text, severity);
            }
        }
        else if (PageHost.Content == _start)
        {
            _start.ShowMessage(text, severity);
        }
    }

    private void ShowSection(MatNavItem? nav, Control page)
    {
        _history.Clear();
        Sidebar.Select(nav);
        PageHost.Content = page;
        ShowPage();
    }

    private void Push(Control page)
    {
        if (PageHost.Content is Control current && current != page)
        {
            _history.Push((current, Sidebar.Current));
        }

        PageHost.Content = page;
        ShowPage();
    }

    // ---------------------------------------------------------------------------------------------------------------- session tabs

    /// <summary>The session shown now (its tab is the chosen one), or null: the page.</summary>
    public SessionView? ShownSession => _shownSession;

    /// <summary>The tabs above the page: the page first, then one per docked session (tests).</summary>
    public IReadOnlyList<Button> SessionTabs => [.. Tabs.Children.OfType<Button>()];

    /// <summary>A session comes as a tab in the title bar (<see cref="SessionHub"/>) and is shown; its bar goes into the title bar too.</summary>
    public void AddSessionTab(SessionView view)
    {
        if (_sessionTabs.ContainsKey(view))
        {
            ShowSession(view);
            return;
        }

        view.IsVisible = false;
        view.TakeBar();
        Body.Children.Add(view);
        var tab = SessionTab(view);
        _sessionTabs[view] = tab;
        Tabs.Children.Add(tab);
        view.StateChanged += OnSessionStateChanged;
        view.BarWidthChanged += OnBarWidthChanged;
        ShowSession(view);
    }

    /// <summary>A session leaves its tab (closed, or into a window of its own).</summary>
    public void RemoveSessionTab(SessionView view)
    {
        if (!_sessionTabs.Remove(view, out var tab))
        {
            return;
        }

        view.StateChanged -= OnSessionStateChanged;
        view.BarWidthChanged -= OnBarWidthChanged;
        if (BarSlot.Child == view.BarHost)
        {
            BarSlot.Child = null;
        }

        Tabs.Children.Remove(tab);
        Body.Children.Remove(view);
        if (_shownSession == view)
        {
            ShowPage();
        }
        else
        {
            RefreshTabs();
        }
    }

    /// <summary>Shows a docked session (its tab chosen); the keyboard goes into it.</summary>
    public void ShowSession(SessionView view)
    {
        if (!_sessionTabs.ContainsKey(view))
        {
            return;
        }

        _shownSession = view;
        PageHost.IsVisible = false;
        foreach (var each in _sessionTabs.Keys)
        {
            each.IsVisible = each == view;
        }

        BarSlot.Child = view.BarHost;
        RefreshTabs();
        Dispatcher.UIThread.Post(view.FocusScreen);
    }

    /// <summary>Shows the page again (the first tab); the sessions go on behind it.</summary>
    public void ShowPage()
    {
        _shownSession = null;
        PageHost.IsVisible = true;
        foreach (var each in _sessionTabs.Keys)
        {
            each.IsVisible = false;
        }

        BarSlot.Child = null;
        RefreshTabs();
    }

    private void OnSessionStateChanged(object? sender, EventArgs e) => Ui.Post(RefreshTabs);

    /// <summary>
    /// With docked sessions the title bar is the one bar of the window: lower, in the quiet colour of the menu, only the logo of the program and then the tabs - at the same place on the page and in a
    /// session. Without one it is the title bar of every program again (its left part as wide as the menu).
    /// </summary>
    private void ApplyTitleBar()
    {
        var tabs = _sessionTabs.Count > 0;
        Sidebar.IsVisible = _shownSession is null;
        if (tabs == _hasTabs)
        {
            return;
        }

        _hasTabs = tabs;
        TabStrip.IsVisible = tabs;
        Sidebar.TitleBar = tabs ? null : TitleBar;
        TitleBar.Height = tabs ? SessionWindow.BarHeight : MatTitleBar.DefaultHeight;
        TitleBar.Use(BackgroundProperty, tabs ? Look.DeskLook.BarBrush : "Mat.Surface");
        UseOwnTitleBar(TitleBar.Height);
        if (tabs)
        {
            SessionWindow.OnlyLogo(TitleBar);
        }
        else
        {
            Sidebar.ApplyWindowWidth(Bounds.Width > 0 ? Bounds.Width : Width);
        }

        RefreshSessions();
    }

    /// <summary>The tabs take what the bar of the session leaves: their names get shorter first, then they scroll - at least one of them stays readable.</summary>
    private void FitTabs()
    {
        if (_sessionTabs.Count == 0 || TabStrip.Bounds.Width <= 0)
        {
            return;
        }

        var room = Math.Max(150, TabStrip.Bounds.Width - (_shownSession?.BarWidthWanted ?? 0));
        TabScroll.MaxWidth = room;
        var each = (room - _pageTab.Bounds.Width) / _sessionTabs.Count - TabWithoutName;
        foreach (var tab in _sessionTabs.Values)
        {
            ((SessionTabParts)tab.Tag!).Name.MaxWidth = Math.Clamp(each, 56, 200);
        }
    }

    private void OnBarWidthChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(FitTabs);

    // What a tab takes beside its name: the dot, the X, the spaces.
    private const double TabWithoutName = 71;

    /// <summary>The tabs show only while sessions are docked; the chosen one stands on a surface of its own.</summary>
    private void RefreshTabs()
    {
        ApplyTitleBar();
        FitTabs();
        Mark(_pageTab, _shownSession is null);
        foreach (var (view, tab) in _sessionTabs)
        {
            Mark(tab, view == _shownSession);
            if (tab.Tag is SessionTabParts parts)
            {
                parts.Dot.Use(Shape.FillProperty, !view.IsConnected ? "Mat.TextFaint" : view.IsViewOnly ? "Mat.Warning" : "Mat.Success");
            }

            ToolTip.SetTip(tab, $"{view.DirectionText} – {view.StateText}");
        }

        static void Mark(Button tab, bool chosen)
        {
            if (chosen)
            {
                tab.Use(BackgroundProperty, Look.DeskLook.TabBrush);
            }
            else
            {
                tab.ClearValue(BackgroundProperty);
            }

            tab.FontWeight = chosen ? FontWeight.SemiBold : FontWeight.Normal;
        }
    }

    /// <summary>The tab of the page: what the menu shows.</summary>
    private Button PageTab()
    {
        var tab = new Button { Padding = new Thickness(10, 7), CornerRadius = new CornerRadius(999), Focusable = false, Content = new IconLabel { Icon = "home" } }.Themed("MatButton.Ghost");
        AutomationProperties.SetName(tab, T("Start", "Start"));
        ToolTip.SetTip(tab, T("Start", "Start"));
        tab.Click += (_, _) => ShowPage();
        return tab;
    }

    private sealed record SessionTabParts(Ellipse Dot, TextBlock Name);

    /// <summary>A tab of a session: a dot (green: steering, amber: only watching, grey: not connected), the name of the other computer, the X that closes it (also the middle mouse button).</summary>
    private Button SessionTab(SessionView view)
    {
        var dot = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
        var close = new Button { Width = 24, Height = 24, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), CornerRadius = new CornerRadius(12), Focusable = false, Content = new MatIcon { Icon = "x", Size = 12 } }.Themed("MatButton.Icon");
        AutomationProperties.SetName(close, F("{0} schließen", "Close {0}", view.Target.Title));
        ToolTip.SetTip(close, T("Sitzung schließen", "Close session"));
        close.Click += async (_, e) =>
        {
            e.Handled = true;
            await SessionHub.CloseAsync(view);
        };

        var name = new TextBlock { Text = view.Target.Title, MaxWidth = 200, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { dot, name, close } };
        var tab = new Button { Height = 34, Padding = new Thickness(12, 0, 5, 0), CornerRadius = new CornerRadius(999), Focusable = false, Content = content, Tag = new SessionTabParts(dot, name) }.Themed("MatButton.Ghost");
        AutomationProperties.SetName(tab, view.Target.Title);
        tab.Click += (_, _) => ShowSession(view);
        tab.PointerReleased += async (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Middle)
            {
                e.Handled = true;
                await SessionHub.CloseAsync(view);
            }
        };
        return tab;
    }

    /// <summary>The person closes the window. Not so when MatDesk ends, and when the system logs off or restarts: a window that stays open would refuse that for the whole computer.</summary>
    internal static bool HidesInsteadOfClosing(WindowCloseReason reason, bool isExiting) =>
        !isExiting && reason is not (WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown);

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // The X (and Alt+F4) only hides: MatDesk keeps running in the tray / menu bar.
        if (HidesInsteadOfClosing(e.CloseReason, IsExiting))
        {
            e.Cancel = true;
            Hide();
        }

        base.OnClosing(e);
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        // A session shown in its tab gets every key (Ctrl+1, Esc … belong to the remote computer then).
        if (_shownSession is { } session && session.IsKeyboardFocusWithin)
        {
            return;
        }

        var withCommand = e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier);
        switch (e.Key)
        {
            case Key.D1 when withCommand:
                e.Handled = true;
                ShowStart();
                break;
            case Key.OemComma when withCommand:
                e.Handled = true;
                ShowSettings();
                break;
            case Key.B when withCommand:
                e.Handled = true;
                ToggleSidebar();
                break;
            case Key.Escape when OwnedWindows.Count == 0 && (_history.Count > 0 || PageHost.Content != _start):
                e.Handled = true;
                GoBack();
                break;
        }
    }

    private void OnNavInvoked(MatNavItem item)
    {
        if (item == _navSettings)
        {
            ShowSettings();
        }
        else
        {
            ShowStart();
        }
    }

    /// <summary>Sessions in windows of their own in the middle of the title bar ("2 Sitzungen offen"); docked ones are its tabs.</summary>
    private void RefreshSessions()
    {
        var open = SessionHub.OpenSessions;
        SessionStatus.IsVisible = open.Count > 0 && _sessionTabs.Count == 0;
        if (!SessionStatus.IsVisible)
        {
            return;
        }

        SessionText.Text = open.Count == 1 ? $"{open[0].DirectionText} · {open[0].StateText}" : F("{0} Sitzungen offen", "{0} sessions open", open.Count);
        SessionIcon.Icon = open.Count == 1 ? "monitor" : "layers";
        ToolTip.SetTip(SessionStatus, string.Join("\n", open.Select(view => $"{view.DirectionText} – {view.StateText}")));
    }

    /// <summary>The state of the default server and of MatCloud at the foot of the menu (above the version); a click opens their settings.</summary>
    private void AddToMenuFoot()
    {
        ServerDot = new Ellipse { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -1) };
        ServerText = new TextBlock { FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170 };
        ServerStatus = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 9,
                Children = { new Panel { Children = { new MatIcon { Icon = "server", Size = 18 }, ServerDot } }, ServerText },
            },
        }.Themed("MatButton.Ghost");
        ServerStatus.Click += (_, _) => ShowSettings(SettingsPage.ServersTab);
        CloudDot = new Ellipse { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -1) };
        CloudText = new TextBlock { FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170 };
        CloudStatus = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 9,
                Children = { new Panel { Children = { new MatIcon { Icon = "cloud", Size = 18 }, CloudDot } }, CloudText },
            },
        }.Themed("MatButton.Ghost");
        CloudStatus.Click += (_, _) => ShowSettings(SettingsPage.CloudTab);
        Sidebar.Foot = new StackPanel { Spacing = 4, Margin = new Thickness(0, 12, 0, 10), Children = { ServerStatus, CloudStatus } };
    }

    private void ApplySidebar()
    {
        var folded = IsSidebarCollapsed;
        ServerText.IsVisible = CloudText.IsVisible = !folded;
        CloudStatus.HorizontalContentAlignment = folded ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        ServerStatus.HorizontalContentAlignment = folded ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        Sidebar.UpdateVersion = UpdateService.LastResult is { IsUpdateAvailable: true, Manifest: { } manifest } ? manifest.Version : null;
        RefreshServerStatus();
        RefreshCloudStatus();
    }

    private void RefreshServerStatus()
    {
        var server = DeskServers.Default();
        (ServerText.Text, var dot) = server switch
        {
            null => (T("Server einrichten", "Set up a server"), (string?)null),
            { IsSignedIn: true } => (F("{0} · angemeldet", "{0} · signed in", server.Name), "Mat.Success"),
            _ => (F("{0} · nicht angemeldet", "{0} · not signed in", server.Name), "Mat.Warning"),
        };
        ServerDot.IsVisible = dot is not null;
        if (dot is not null)
        {
            ServerDot.Use(Shape.FillProperty, dot);
        }

        ToolTip.SetTip(ServerStatus, IsSidebarCollapsed ? ServerText.Text : T("Server: Einstellungen › Server", "Servers: Settings › Server"));
        AutomationProperties.SetName(ServerStatus, ServerText.Text);
    }

    private void RefreshCloudStatus()
    {
        var cloud = SettingsService.Get().Cloud;
        var status = CloudSyncService.Status;
        (CloudText.Text, var dot) = status.State switch
        {
            CloudState.Online => (F("Abgeglichen · {0}", "Synced · {0}", cloud.UserName), "Mat.Success"),
            CloudState.Syncing => (T("Gleiche ab …", "Syncing …"), "Mat.Accent"),
            CloudState.Connecting => (T("Verbinde …", "Connecting …"), "Mat.Accent"),
            CloudState.Offline => (T("MatCloud nicht erreichbar", "MatCloud not reachable"), "Mat.Warning"),
            CloudState.SignedOut => (T("Abgemeldet – neu anmelden", "Signed out – sign in again"), "Mat.Danger"),
            _ => cloud.IsConnected ? (T("MatCloud verbunden", "MatCloud connected"), "Mat.Success") : (T("Mit MatCloud verbinden", "Connect to MatCloud"), (string?)null),
        };
        CloudDot.IsVisible = dot is not null;
        if (dot is not null)
        {
            CloudDot.Use(Shape.FillProperty, dot);
        }

        var tip = status.LastSync is { } last ? F("{0} (zuletzt {1:T})", "{0} (last {1:T})", status.Message, last.ToLocalTime()) : status.Message;
        ToolTip.SetTip(CloudStatus, IsSidebarCollapsed ? $"{CloudText.Text}\n{tip}" : tip);
        AutomationProperties.SetName(CloudStatus, CloudText.Text);
    }
}

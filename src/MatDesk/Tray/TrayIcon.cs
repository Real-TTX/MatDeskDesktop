using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MatDesktop;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesk.Sessions;

namespace MatDesk.Tray;

/// <summary>
/// The icon in the notification area (Windows) or the menu bar (macOS), with MatDesktop's tray (TRAY-01 … TRAY-04): the menu in the
/// order of every Mat tray – "MatDesk 1.0.0", the state in words, "MatDesk öffnen", MatDesk's own items (the default server and
/// "Server verwalten …"), "Einstellungen …", "Log-Ordner öffnen", "Update installieren …" while one
/// waits, "Beenden". Windows: a left click opens the window, the right button the menu; macOS: every click opens the menu.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly App _app;
    private readonly MatTrayMenu _menu;
    private readonly MatTray _tray;

    // step 13: while an anonymous session is in, the tooltip and the menu line say the time that is left - refreshed every second (no host event comes that often)
    private readonly Avalonia.Threading.DispatcherTimer _countdown = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _updateAvailable;
    private bool _refreshPosted;

    public TrayIcon(App app)
    {
        _app = app;
        _menu = new MatTrayMenu(AppInfo.DisplayName, AppInfo.Version, () => _app.ExitApplication())
        {
            Open = () => _app.ShowMainWindow(),
            Settings = () => _app.ShowMainWindow(window => window.ShowSettings()),
            LogFolder = () => Ui.OpenExternal(AppPaths.LogDirectory),
        };
        _countdown.Tick += (_, _) => Tick();
        Update();
        _tray = new MatTray(app, _menu, Mark());
        _tray.MenuOpening += (_, _) => Update();
        SettingsService.Changed += OnChanged;
        ShareThisPc.Changed += OnShareChanged;
        MatDesk.Core.Platform.MacAccess.Changed += OnShareChanged;
    }

    /// <summary>The model of the menu (MatTray builds the menu from it).</summary>
    public MatTrayMenu Menu => _menu;

    /// <summary>The state of the tray: ready, or the open sessions in words (a state of MatDesk's own, TRAY-02).</summary>
    public static MatState State
    {
        get
        {
            var share = ShareThisPc.State;
            // Somebody sees this computer: the one state that must never be missed, red like the bar on the screen.
            if (share.Phase == SharePhase.Watching)
            {
                return MatState.Custom(share.IsViewing ? T("Jemand sieht deinen Bildschirm", "Someone is viewing your screen") : T("Jemand steuert deinen PC", "Someone is controlling your PC"), "--mat-danger", MatStateMark.Dot);
            }

            if (share.IsOn)
            {
                if (MatDesk.Core.Platform.MacAccess.State is { IsComplete: false })
                {
                    return MatState.Custom(T("Freigabe von macOS fehlt", "macOS permission missing"), "--mat-warning", MatStateMark.Ring);
                }

                return MatState.Custom(T("Dieser PC ist freigegeben", "This PC is shared"), "--mat-accent", MatStateMark.Dot);
            }

            var open = SessionHub.OpenSessions.Count;
            return open > 0
                ? MatState.Custom(open == 1 ? T("1 Sitzung offen", "1 session open") : F("{0} Sitzungen offen", "{0} sessions open", open), "--mat-accent", MatStateMark.Dot)
                : MatState.Running;
        }
    }

    /// <summary>The mark the tray icons are drawn from: the logo on Windows, the template image (black on transparent) on macOS.</summary>
    public static Bitmap Mark(bool? template = null) =>
        new(AssetLoader.Open(new Uri((template ?? OperatingSystem.IsMacOS()) ? "avares://MatDesk/Assets/tray-macos.png" : "avares://MatDesk/Assets/logo-64.png")));

    public void SetUpdateAvailable(bool available)
    {
        _updateAvailable = available;
        Refresh();
    }

    /// <summary>A notification of MatDesk's own (TRAY-04: only for what the user did not cause); a click opens the window.</summary>
    public void ShowNotification(string title, string text, bool isWarning = false, Action<MainWindow>? navigate = null) =>
        MatNotification.Show(title, text, isWarning, () => _app.ShowMainWindow(navigate));

    /// <summary>Whether the countdown of an anonymous session runs (tests).</summary>
    public bool IsCounting => _countdown.IsEnabled;

    /// <summary>The countdown's tick: the tooltip and the menu say the time that is left again; it stops once no anonymous session is in (tests call it - headless no timer runs).</summary>
    public void Tick()
    {
        if (!AnonymousInside())
        {
            _countdown.Stop();
            return;
        }

        Refresh();
    }

    public void Dispose()
    {
        _countdown.Stop();
        SettingsService.Changed -= OnChanged;
        ShareThisPc.Changed -= OnShareChanged;
        MatDesk.Core.Platform.MacAccess.Changed -= OnShareChanged;
        _tray.Dispose();
    }

    /// <summary>Something changed: the menu, the tooltip and (only when the state looks different) the icon follow; coalesced.</summary>
    private void OnChanged(object? sender, object? e)
    {
        if (_refreshPosted)
        {
            return;
        }

        _refreshPosted = true;
        Ui.Post(() =>
        {
            _refreshPosted = false;
            Refresh();
        });
    }

    private void Refresh()
    {
        Update();
        _tray.Refresh();
    }

    /// <summary>The model: the state, the default server, whether an update waits.</summary>
    private void Update()
    {
        if (AnonymousInside())
        {
            _countdown.Start();
        }
        else
        {
            _countdown.Stop();
        }

        _menu.State = State;
        _menu.TooltipText = ShareThisPc.State is { Phase: SharePhase.Watching } watching
            ? (watching.Anonymous ? MatDesk.Share.AnonymousWords.Headline(watching.Until) + " – " : "") + (watching.IsViewing ? T("Jemand sieht deinen Bildschirm", "Someone is viewing your screen") : T("Jemand steuert deinen PC", "Someone is controlling your PC"))
            : T("Fernwartung", "Remote support");
        _menu.InstallUpdate = _updateAvailable ? () => _app.ShowMainWindow(window => window.ShowSettings(Pages.SettingsPage.UpdatesTab)) : null;
        _menu.ClearOwn();

        var server = DeskServers.Default();
        _menu.AddOwn(server is null ? T("Noch kein Server", "No server yet") : F("Server: {0} ({1})", "Server: {0} ({1})", MenuName(server.Name), server.IsSignedIn ? T("angemeldet", "signed in") : T("nicht angemeldet", "not signed in")), null, enabled: false);
        _menu.AddOwn(T("Anderen PC fernsteuern …", "Control another PC …"), () => _app.ShowMainWindow(window => window.ShowStart()));
        _menu.AddOwn(ShareLine(), null, enabled: false);
        if (MatDesk.Core.Platform.MacAccess.State is { IsComplete: false })
        {
            _menu.AddOwn(MatDesk.Share.MacAccessCard.Heading + " …", () => _app.ShowMainWindow(window => window.ShowStart()));
        }

        if (UnattendedAccess.Current is { ServerRemovalPending: false } unattended)
        {
            _menu.AddOwn(F("Unbeaufsichtigter Zugriff: an ({0})", "Unattended access: on ({0})", Mat.Remote.Contracts.Desk.DeskApi.FormatId(unattended.DeskId)), null, enabled: false);
        }

        _menu.AddOwn(T("Diesen PC freigeben …", "Share this PC …"), () => _app.ShowMainWindow(window => window.ShowStart()));
        _menu.AddOwn(T("Server verwalten …", "Manage servers …"), () => _app.ShowMainWindow(window => window.ShowSettings(Pages.SettingsPage.ServersTab)));
    }

    /// <summary>The share as the menu says it: off, or on with the ID and what is going on.</summary>
    private static string ShareLine()
    {
        var share = ShareThisPc.State;
        return share.Phase switch
        {
            SharePhase.Off => T("Freigabe: aus", "Sharing: off"),
            SharePhase.Watching => share.IsViewing ? F("Freigabe: {0} sieht den Bildschirm", "Sharing: {0} is viewing the screen", Who(share)) : F("Freigabe: {0} steuert den PC", "Sharing: {0} is controlling the PC", Who(share)),
            SharePhase.Agent => F("Freigabe: über den unbeaufsichtigten Zugriff ({0})", "Sharing: through unattended access ({0})", share.FormattedId),
            SharePhase.Asking => share.Anonymous ? F("Freigabe: {0} – {1} fragt an", "Sharing: {0} – {1} is asking", MatDesk.Share.AnonymousWords.Banner, Who(share)) : F("Freigabe: {0} fragt an", "Sharing: {0} is asking", Who(share)),
            SharePhase.Failed => T("Freigabe: nicht möglich", "Sharing: not possible"),
            _ => share.DeskId is null ? T("Freigabe: verbinde …", "Sharing: connecting …") : F("Freigabe: an ({0})", "Sharing: on ({0})", share.FormattedId),
        };
    }

    // Step 13: an anonymous viewer is "Anonym" with the time that is left ("Anonym (noch 12:41)"; the countdown builds the menu again every second), never the name the server passed on.
    private static string Who(ShareState share) => MatDesk.Share.AnonymousWords.WhoWithTime(share.Viewer, share.Anonymous, share.Until);

    private void OnShareChanged() => Ui.Post(Refresh);

    private static bool AnonymousInside() => ShareThisPc.State is { Phase: SharePhase.Watching, Anonymous: true };

    private static string MenuName(string name) => name.Length <= 36 ? name : name[..35] + "…";
}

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
    }

    /// <summary>The model of the menu (MatTray builds the menu from it).</summary>
    public MatTrayMenu Menu => _menu;

    /// <summary>The state of the tray: ready, or the open sessions in words (a state of MatDesk's own, TRAY-02).</summary>
    public static MatState State
    {
        get
        {
            var share = ShareThisPc.State;
            // Somebody sees this computer: the one state that must never be missed, red like the frame on the screen.
            if (share.Phase == SharePhase.Watching)
            {
                return MatState.Custom(share.IsViewing ? "Jemand sieht deinen Bildschirm" : "Jemand steuert deinen PC", "--mat-danger", MatStateMark.Dot);
            }

            if (share.IsOn)
            {
                return MatState.Custom("Dieser PC ist freigegeben", "--mat-accent", MatStateMark.Dot);
            }

            var open = SessionHub.OpenSessions.Count;
            return open > 0
                ? MatState.Custom(open == 1 ? "1 Sitzung offen" : $"{open} Sitzungen offen", "--mat-accent", MatStateMark.Dot)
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
            ? (watching.Anonymous ? MatDesk.Share.AnonymousWords.Headline(watching.Until) + " – " : "") + (watching.IsViewing ? "Jemand sieht deinen Bildschirm" : "Jemand steuert deinen PC")
            : "Fernwartung";
        _menu.InstallUpdate = _updateAvailable ? () => _app.ShowMainWindow(window => window.ShowSettings(Pages.SettingsPage.UpdatesTab)) : null;
        _menu.ClearOwn();

        var server = DeskServers.Default();
        _menu.AddOwn(server is null ? "Noch kein Server" : $"Server: {MenuName(server.Name)} ({(server.IsSignedIn ? "angemeldet" : "nicht angemeldet")})", null, enabled: false);
        _menu.AddOwn("Anderen PC fernsteuern …", () => _app.ShowMainWindow(window => window.ShowStart()));
        _menu.AddOwn(ShareLine(), null, enabled: false);
        if (UnattendedAccess.Current is { ServerRemovalPending: false } unattended)
        {
            _menu.AddOwn($"Unbeaufsichtigter Zugriff: an ({Mat.Remote.Contracts.Desk.DeskApi.FormatId(unattended.DeskId)})", null, enabled: false);
        }

        _menu.AddOwn("Diesen PC freigeben …", () => _app.ShowMainWindow(window => window.ShowStart()));
        _menu.AddOwn("Server verwalten …", () => _app.ShowMainWindow(window => window.ShowSettings(Pages.SettingsPage.ServersTab)));
    }

    /// <summary>The share as the menu says it: off, or on with the ID and what is going on.</summary>
    private static string ShareLine()
    {
        var share = ShareThisPc.State;
        return share.Phase switch
        {
            SharePhase.Off => "Freigabe: aus",
            SharePhase.Watching => share.IsViewing ? $"Freigabe: {Who(share)} sieht den Bildschirm" : $"Freigabe: {Who(share)} steuert den PC",
            SharePhase.Agent => $"Freigabe: über den unbeaufsichtigten Zugriff ({share.FormattedId})",
            SharePhase.Asking => share.Anonymous ? $"Freigabe: {MatDesk.Share.AnonymousWords.Banner} – {Who(share)} fragt an" : $"Freigabe: {Who(share)} fragt an",
            SharePhase.Failed => "Freigabe: nicht möglich",
            _ => share.DeskId is null ? "Freigabe: verbinde …" : $"Freigabe: an ({share.FormattedId})",
        };
    }

    // Step 13: an anonymous viewer is "Anonym" with the time that is left ("Anonym (noch 12:41)"; the countdown builds the menu again every second), never the name the server passed on.
    private static string Who(ShareState share) => MatDesk.Share.AnonymousWords.WhoWithTime(share.Viewer, share.Anonymous, share.Until);

    private void OnShareChanged() => Ui.Post(Refresh);

    private static bool AnonymousInside() => ShareThisPc.State is { Phase: SharePhase.Watching, Anonymous: true };

    private static string MenuName(string name) => name.Length <= 36 ? name : name[..35] + "…";
}

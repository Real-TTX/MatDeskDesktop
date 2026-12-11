using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MatDesktop;
using ThixDesk.Core.Business;
using ThixDesk.Core.Infrastructure;
using ThixDesk.Sessions;

namespace ThixDesk.Tray;

/// <summary>
/// The icon in the notification area (Windows) or the menu bar (macOS), with MatDesktop's tray (TRAY-01 … TRAY-04): the menu in the
/// order of every Mat tray – "ThixDesk 1.0.0", the state in words, "ThixDesk öffnen", ThixDesk's own items (the default server and
/// "Server verwalten …"), "Einstellungen …", "Log-Ordner öffnen", "Update installieren …" while one
/// waits, "Beenden". Windows: a left click opens the window, the right button the menu; macOS: every click opens the menu.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly App _app;
    private readonly MatTrayMenu _menu;
    private readonly MatTray _tray;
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
        Update();
        _tray = new MatTray(app, _menu, Mark());
        _tray.MenuOpening += (_, _) => Update();
        SettingsService.Changed += OnChanged;
        ShareThisPc.Changed += OnShareChanged;
    }

    /// <summary>The model of the menu (MatTray builds the menu from it).</summary>
    public MatTrayMenu Menu => _menu;

    /// <summary>The state of the tray: ready, or the open sessions in words (a state of ThixDesk's own, TRAY-02).</summary>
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
        new(AssetLoader.Open(new Uri((template ?? OperatingSystem.IsMacOS()) ? "avares://ThixDesk/Assets/tray-macos.png" : "avares://ThixDesk/Assets/logo-64.png")));

    public void SetUpdateAvailable(bool available)
    {
        _updateAvailable = available;
        Refresh();
    }

    /// <summary>A notification of ThixDesk's own (TRAY-04: only for what the user did not cause); a click opens the window.</summary>
    public void ShowNotification(string title, string text, bool isWarning = false, Action<MainWindow>? navigate = null) =>
        MatNotification.Show(title, text, isWarning, () => _app.ShowMainWindow(navigate));

    public void Dispose()
    {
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
        _menu.State = State;
        _menu.TooltipText = ShareThisPc.State is { Phase: SharePhase.Watching } watching ? (watching.IsViewing ? "Jemand sieht deinen Bildschirm" : "Jemand steuert deinen PC") : "Fernwartung";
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
            SharePhase.Watching => share.IsViewing ? $"Freigabe: {share.Viewer} sieht den Bildschirm" : $"Freigabe: {share.Viewer} steuert den PC",
            SharePhase.Agent => $"Freigabe: über den unbeaufsichtigten Zugriff ({share.FormattedId})",
            SharePhase.Asking => $"Freigabe: {share.Viewer} fragt an",
            SharePhase.Failed => "Freigabe: nicht möglich",
            _ => share.DeskId is null ? "Freigabe: verbinde …" : $"Freigabe: an ({share.FormattedId})",
        };
    }

    private void OnShareChanged() => Ui.Post(Refresh);

    private static string MenuName(string name) => name.Length <= 36 ? name : name[..35] + "…";
}

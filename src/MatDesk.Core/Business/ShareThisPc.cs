using Matgate.Agent.Desk;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Core.Business;

/// <summary>Where "Diesen PC freigeben" is, for the page, the tray and the windows of the question and the bar.</summary>
public enum SharePhase
{
    /// <summary>The switch is off: nothing runs, nobody can see anything.</summary>
    Off,

    /// <summary>Asking the server for an ID.</summary>
    Connecting,

    /// <summary>Online: ID and password can be told to the supporter.</summary>
    Online,

    /// <summary>Somebody asks to see the screen: the question is on the screen.</summary>
    Asking,

    /// <summary>The person said yes: somebody sees the screen (red bar).</summary>
    Watching,

    /// <summary>The connection broke; the ID is kept for two minutes and MatDesk tries again.</summary>
    Reconnecting,

    /// <summary>The server will not have this computer (<see cref="ShareState.Problem"/> says why).</summary>
    Failed,

    /// <summary>
    /// The installed agent of "Unbeaufsichtigter Zugriff" is connected with this computer's ID: no second host is registered (it would have the same ID), the page shows the agent's ID and
    /// state. When the agent goes away, the host takes over.
    /// </summary>
    Agent,
}

/// <summary>What the page shows of the share. <see cref="Viewer"/> is who asks or watches (cleaned by the host), <see cref="Password"/> is empty while off.</summary>
public sealed record ShareState(SharePhase Phase, Guid? ServerId, string ServerName, string ServerAddress, string? DeskId, string Password, string? Viewer, string? Problem)
{
    public static ShareState Off { get; } = new(SharePhase.Off, null, "", "", null, "", null, null);

    /// <summary>What the one who watches may do besides looking and steering (the page and the red bar show the switches).</summary>
    public ShareAllowance Allowed { get; init; } = ShareAllowance.All;

    /// <summary>The mode of the one who watches: "view" (looks only) or "control" (steers); null when nobody is let in.</summary>
    public string? ViewerMode { get; init; }

    /// <summary>What is asked of the person right now: "view" or "control" (the first question of a session), or "control" again as the request of a watcher to steer (<see cref="AskedKind"/>); null when nothing is asked.</summary>
    public string? AskedMode { get; init; }

    /// <summary>The question on the screen is the first one of a session (<see cref="DeskRequestKind.Access"/>) or the request of a watcher to steer now (<see cref="DeskRequestKind.ControlRequest"/>).</summary>
    public DeskRequestKind? AskedKind { get; init; }

    /// <summary>The watcher asked to steer and the question is open.</summary>
    public bool ControlRequested { get; init; }

    /// <summary>The ID is this PC's fixed one (the server gave it by the key of this PC and keeps it) - the same at every start.</summary>
    public bool IdIsFixed { get; init; }

    /// <summary>How many days without use the server keeps the fixed ID (90).</summary>
    public int? IdKeptDays { get; init; }

    /// <summary>The PC's fixed ID is held right now (another program, another user of this PC, the installed agent): this start got a random ID that is good for this start only (<see cref="IdIsFixed"/> is false).</summary>
    public bool FixedIdBusy { get; init; }

    /// <summary>The monitor the one who watches sees, in physical pixels (the host's <c>DeskHost.ViewedMonitor</c>; step 12): the red bar goes there. Null while nobody watches.</summary>
    public Matgate.Agent.Overlay.OverlayRect? ViewedMonitor { get; init; }

    /// <summary>
    /// Step 13: the one who asks or watches has no account (an anonymous connection: the password and the question always, at most 15 minutes). The question, the red bar, the page and the
    /// tray say "ANONYME VERBINDUNG" and name him "Anonym" - never <see cref="Viewer"/>.
    /// </summary>
    public bool Anonymous { get; init; }

    /// <summary>Step 13: when the anonymous session that was let in ends by itself (the host's <c>SessionUntil</c>); null while nobody watches or without a limit.</summary>
    public DateTimeOffset? Until { get; init; }

    /// <summary>Step 14 B: the USB devices of the one who steers at this PC (asked, the driver being installed, attached) - "USB: <Name> von <Viewer>" with "Trennen" in the red bar.</summary>
    public IReadOnlyList<DeskUsbDevice> UsbDevices { get; init; } = [];

    /// <summary>Step 14 B: this host takes USB devices (Windows, with the question of <see cref="ShareThisPc.AskUsb"/>): the page and the bar show the switch "USB-Geräte".</summary>
    public bool UsbOffered { get; init; }

    /// <summary>"View": somebody is let in and only watches; the person can let them steer again only by a request, and can take the control back with <see cref="ShareThisPc.RevokeControlAsync"/>.</summary>
    public bool IsViewing => ViewerMode == DeskModes.View;

    /// <summary>Somebody is let in and may steer (<see cref="ShareThisPc.RevokeControlAsync"/> takes it back).</summary>
    public bool IsSteered => Phase == SharePhase.Watching && ViewerMode != DeskModes.View;

    /// <summary>"123 456 789".</summary>
    public string FormattedId => DeskId is null ? "" : DeskApi.FormatId(DeskId);

    public bool IsOn => Phase != SharePhase.Off;
}

/// <summary>
/// "Diesen PC freigeben" - attended (docs/matdesk-plan.md, step 9.3a): MatDesk shows this computer's Desk-ID and a password and lets somebody in only after the person at the
/// screen said yes to THAT access. It is the host of QuickDesk (<see cref="DeskHost"/> of Mat.Agent; the handshake, the three tries, the lock and the "one viewer at a time"
/// are its) behind the server of the user's choice, and it exists only while MatDesk runs and the switch is on: closing MatDesk ends it, nothing is installed, no port is opened.
/// The question is asked through <see cref="Ask"/> (the app's window), and a session in progress shows the red bar (<see cref="State"/> is <see cref="SharePhase.Watching"/>).
/// Who asked, from which server, and how the person answered goes into the log - never the password.
/// </summary>
public static class ShareThisPc
{
    private static readonly object Gate = new();
    private static Running? _running;
    private static ShareState? _waiting;
    private static CancellationTokenSource? _retry;

    /// <summary>The state, the ID or the password changed (any thread).</summary>
    public static event Action? Changed;

    /// <summary>The one who watches used the clipboard or the sound, or sent a file (any thread): the red bar and the page say so - nothing of it happens unnoticed.</summary>
    public static event Action<DeskNotice>? Notice;

    /// <summary>
    /// The question to the person at the screen ("Max Mustermann möchte Ihren Bildschirm sehen"): the app shows it and answers true for "Zulassen". Nothing set: nobody is let in. It is
    /// called from the host's thread; a late "yes" after the viewer left is thrown away by the host.
    /// </summary>
    public static Func<DeskRequest, Task<bool>>? Ask { get; set; }

    /// <summary>
    /// Step 14 B: the question before a USB device of the one who steers is attached ("Anna Meier möchte das USB-Gerät „Stick“ … anschließen.", default "Ablehnen"; the app's <c>UsbDialog</c>). Nothing set: no.
    /// The host takes USB devices only on Windows (usbip-win2; its driver is installed after that yes with the user account control) - or where a test gives its own attacher (<see cref="UsbAttacherForTests"/>).
    /// </summary>
    public static Func<DeskUsbRequest, CancellationToken, Task<bool>>? AskUsb { get; set; }

    /// <summary>Tests: what attaches a USB device (a fake controller; nothing real is installed or attached).</summary>
    internal static IUsbAttacher? UsbAttacherForTests { get; set; }

    /// <summary>Where the checked usbip-win2 installer is kept (the data folder).</summary>
    public static string UsbDownloadFolder => Path.Combine(AppPaths.DataDirectory, "usbip");

    private static async Task<bool> ConfirmUsbAsync(DeskUsbRequest request, CancellationToken cancellationToken)
    {
        Log.Info($"Share this PC: {request.Viewer} offers the USB device {request.Vid:x4}:{request.Pid:x4} \"{request.Name}\".");
        var yes = AskUsb is { } ask && await ask(request, cancellationToken);
        Log.Info($"Share this PC: USB device {request.Vid:x4}:{request.Pid:x4} {(yes ? "allowed" : "declined")}.");
        return yes;
    }

    /// <summary>Step 14 B: "Trennen" of one USB device of the one who steers. False when there is none.</summary>
    public static async Task<bool> DetachUsbAsync(string id)
    {
        Running? running;
        lock (Gate)
        {
            running = _running;
        }

        return running is not null && await running.Host.DetachUsbAsync(id);
    }

    /// <summary>Tests: how soon a failed try is made again, and which password is given.</summary>
    internal static TimeSpan? RetryDelayForTests { get; set; }

    internal static Func<string>? PasswordForTests { get; set; }

    public static ShareState State
    {
        get
        {
            Running? running;
            ShareState? waiting;
            lock (Gate)
            {
                running = _running;
                waiting = _waiting;
            }

            return running?.State() ?? waiting ?? ShareState.Off with { Allowed = Allowed };
        }
    }

    /// <summary>
    /// The pictures of the documentation (the snapshot command) show the share in a state of the sample - ID, password, who is let in - without a server and a host behind it; null takes it away again. Does nothing
    /// while a real host runs.
    /// </summary>
    public static void UseSampleState(ShareState? state)
    {
        lock (Gate)
        {
            if (_running is not null)
            {
                return;
            }

            _waiting = state;
        }

        Changed?.Invoke();
    }

    /// <summary>One use of the clipboard, the sound or a file, with the time and who watched: the page lists the last few (nothing happens unnoticed).</summary>
    public sealed record ShareNoticeEntry(DateTime Time, DeskNotice Notice, string? Viewer)
    {
        /// <summary>Step 13: the one who watched had no account (the page names him "Anonym", never <see cref="Viewer"/>).</summary>
        public bool Anonymous { get; init; }
    }

    private static readonly List<ShareNoticeEntry> Recent = [];

    /// <summary>The last five uses, oldest first; they are kept until the share is switched off.</summary>
    public static IReadOnlyList<ShareNoticeEntry> RecentNotices
    {
        get
        {
            lock (Gate)
            {
                return [.. Recent];
            }
        }
    }

    private static void Remember(DeskNotice notice, string? viewer, bool anonymous)
    {
        lock (Gate)
        {
            Recent.Add(new ShareNoticeEntry(AppClock.UtcNow.LocalDateTime, notice, viewer) { Anonymous = anonymous });
            if (Recent.Count > 5)
            {
                Recent.RemoveAt(0);
            }
        }
    }

    /// <summary>What the one who watches may do besides looking and steering (remembered; on to begin with).</summary>
    public static ShareAllowance Allowed => SettingsService.Get().ShareAllowed;

    /// <summary>The person switches the clipboard, files, the sound or USB devices (null: unchanged) - also while somebody watches: what is no longer allowed ends at once. Remembered.</summary>
    public static void SetAllowed(bool? clipboard = null, bool? files = null, bool? audio = null, bool? usb = null)
    {
        SettingsService.UpdateShare(settings => settings with
        {
            ShareAllowed = new ShareAllowance(clipboard ?? settings.ShareAllowed.Clipboard, files ?? settings.ShareAllowed.Files, audio ?? settings.ShareAllowed.Audio, usb ?? settings.ShareAllowed.Usb),
        });
        Running? running;
        lock (Gate)
        {
            running = _running;
        }

        running?.Host.Policy.Set(clipboard, files, audio, usb);
        Changed?.Invoke();
    }

    public static bool IsOn => State.IsOn;

    /// <summary>
    /// Switches the share on for a server: ID and password appear when the server has given them. A server that is set to "nur mit Einladung" needs the user's sign-in: MatDesk then makes
    /// an invitation of its own for this computer (the supporter is the user themselves; the question stays). The switch is remembered, so that MatDesk shares again at its next start.
    /// </summary>
    public static async Task StartAsync(Guid serverId, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureSharingAllowed();
        AccessPolicy.EnsureConfigurationEditable();
        var account = DeskServers.Require(serverId);
        lock (Gate)
        {
            if (_waiting is { Phase: SharePhase.Agent })
            {
                throw new BusinessException(T("Dieser PC ist schon freigegeben (über den unbeaufsichtigten Zugriff).", "This PC is already shared (through the unattended access)."));
            }
        }

        // The installed agent of this PC is connected with the PC's ID: it is shown instead of a second host (which the server would turn away with 409).
        var agent = await AgentHoldingTheIdAsync(account, cancellationToken);
        var running = agent is null ? await PrepareAsync(account, cancellationToken) : null;
        SettingsService.UpdateShare(settings => settings with { ShareThisPc = true, ShareServerId = serverId });
        if (running is not null)
        {
            Begin(running);
        }
        else
        {
            WatchAgent(account, agent!);
        }
    }

    /// <summary>
    /// MatDesk starts and the switch was on: shares again. A problem (server gone, signed out, a policy) is logged and shown as the state - the switch stays as the user left it,
    /// so that a server that is down for a minute does not turn the sharing off for good.
    /// </summary>
    public static async Task ResumeAsync(CancellationToken cancellationToken = default)
    {
        var settings = SettingsService.Get();
        if (!settings.ShareThisPc || IsOn)
        {
            return;
        }

        try
        {
            if (AccessPolicy.IsSharingDisabled)
            {
                SettingsService.UpdateShare(current => current with { ShareThisPc = false });
                Log.Info("Share this PC: switched off by the policy DisableSharing.");
                return;
            }

            var account = (settings.ShareServerId is { } id ? DeskServers.Find(id) : null) ?? DeskServers.Default();
            if (account is null)
            {
                SettingsService.UpdateShare(current => current with { ShareThisPc = false });
                return;
            }

            try
            {
                if (await AgentHoldingTheIdAsync(account, cancellationToken) is { } agent)
                {
                    WatchAgent(account, agent);
                    return;
                }

                Begin(await PrepareAsync(account, cancellationToken));
            }
            catch (BusinessException exception)
            {
                // The server is not there yet (MatDesk started with the computer, before the network) or is down: the switch stays on, the page says why, and MatDesk tries again.
                Log.Warning($"Share this PC could not start again: {exception.Message}");
                WaitForServer(account, exception.Message);
            }
        }
        catch (BusinessException exception)
        {
            Log.Warning($"Share this PC could not start again: {exception.Message}");
        }
    }

    /// <summary>
    /// The switch is on but the server cannot be reached (or an invitation could not be made): the state is "Reconnecting" with the reason and the share is tried again - after
    /// <see cref="RetryDelayForTests"/> or 30 seconds, then longer up to five minutes - until it works, the person switches it off, or MatDesk ends.
    /// </summary>
    private static void WaitForServer(DeskServerAccount account, string problem)
    {
        CancellationTokenSource retry;
        lock (Gate)
        {
            _retry?.Cancel();
            retry = _retry = new CancellationTokenSource();
            _waiting = new ShareState(SharePhase.Reconnecting, account.Id, account.Name, ServerAddress(account.ServerUrl), null, "", null, problem) { Allowed = Allowed };
        }

        Changed?.Invoke();
        _ = Task.Run(async () =>
        {
            var delay = RetryDelayForTests ?? TimeSpan.FromSeconds(30);
            while (!retry.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(delay, retry.Token);
                    var current = DeskServers.Find(account.Id);
                    if (current is null || !SettingsService.Get().ShareThisPc)
                    {
                        return;
                    }

                    if (await AgentHoldingTheIdAsync(current, retry.Token) is { } agent)
                    {
                        WatchAgent(current, agent);
                        return;
                    }

                    var running = await PrepareAsync(current, retry.Token);
                    lock (Gate)
                    {
                        if (retry.IsCancellationRequested)
                        {
                            return;
                        }

                        _waiting = null;
                        _retry = null;
                    }

                    Begin(running);
                    return;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (BusinessException exception)
                {
                    Log.Warning($"Share this PC: still no server: {exception.Message}");
                    lock (Gate)
                    {
                        if (_waiting is not null)
                        {
                            _waiting = _waiting with { Problem = exception.Message };
                        }
                    }

                    Changed?.Invoke();
                    delay = RetryDelayForTests ?? TimeSpan.FromSeconds(Math.Min(300, delay.TotalSeconds * 2));
                }
            }
        });
    }

    /// <summary>The user switches it off: the host stops (a session in progress ends), the bar goes, and the switch is off for the next start too.</summary>
    public static void Stop()
    {
        SettingsService.UpdateShare(settings => settings with { ShareThisPc = false });
        End();
    }

    /// <summary>MatDesk ends: sharing ends with it, the switch stays as it was.</summary>
    public static void StopForExit() => End();

    /// <summary>A new password: the one before opens nothing any more. A session in progress stays.</summary>
    public static void NewPassword()
    {
        Running? running;
        lock (Gate)
        {
            running = _running;
        }

        running?.Host.NewPassword();
    }

    /// <summary>The person at the screen ends the session in progress ("Beenden" in the red bar): the viewer is cut off, sharing goes on and the next one is asked again.</summary>
    public static async Task EndSessionAsync()
    {
        Running? running;
        lock (Gate)
        {
            running = _running;
        }

        if (running is not null)
        {
            Log.Info($"Share this PC: the session of {running.LastViewer ?? "?"} was ended at this computer.");
            await running.Host.EndSessionAsync();
        }
    }

    /// <summary>
    /// The person takes the control back ("Nur noch ansehen lassen"): the one who watches sees on, can no longer steer, and the session stays. They may ask again - the person decides every time.
    /// False when nobody is let in or the session does not steer.
    /// </summary>
    public static async Task<bool> RevokeControlAsync()
    {
        Running? running;
        lock (Gate)
        {
            running = _running;
        }

        if (running is null || !await running.Host.RevokeControlAsync())
        {
            return false;
        }

        Log.Info($"Share this PC: the control of {running.LastViewer ?? "?"} was taken back at this computer (the session goes on, watching).");
        Changed?.Invoke();
        return true;
    }

    // ---- the installed agent of this PC ----

    /// <summary>
    /// The unattended access of this PC on this server, when its agent is connected right now (the server says so): it holds this PC's ID. Null: no unattended access on this server, the agent is off, or the
    /// server could not be asked (then a host is tried - and if the server says <c>id_in_use</c> after all, the host takes a random ID for this start: <see cref="ShareState.FixedIdBusy"/>).
    /// </summary>
    private static async Task<UnattendedAccessState?> AgentHoldingTheIdAsync(DeskServerAccount account, CancellationToken cancellationToken)
    {
        if (UnattendedAccess.Current is not { ServerRemovalPending: false } agent || agent.ServerId != account.Id || !account.IsSignedIn)
        {
            return null;
        }

        var status = await UnattendedAccess.StatusAsync(askServer: true, cancellationToken);
        return status.Online == true ? agent : null;
    }

    /// <summary>
    /// The agent holds the ID: no host, the state is "Agent" with the agent's ID. Every twenty seconds the server is asked whether the agent is still there; when it is gone (switched off, PC
    /// service stopped) the host takes over with the same ID. A server that cannot be asked leaves it as it is.
    /// </summary>
    private static void WatchAgent(DeskServerAccount account, UnattendedAccessState agent)
    {
        CancellationTokenSource watch;
        lock (Gate)
        {
            _retry?.Cancel();
            watch = _retry = new CancellationTokenSource();
            _waiting = new ShareState(SharePhase.Agent, account.Id, account.Name, ServerAddress(account.ServerUrl), agent.DeskId, "", null, null)
            {
                Allowed = Allowed,
                IdIsFixed = true,
                IdKeptDays = (int)DeskApi.IdKeepTime.TotalDays,
            };
        }

        Log.Info($"Share this PC: the agent of the unattended access holds this computer's ID {agent.DeskId} on {account.ServerUrl} - no second host.");
        Changed?.Invoke();
        _ = Task.Run(async () =>
        {
            var delay = RetryDelayForTests ?? TimeSpan.FromSeconds(20);
            while (!watch.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(delay, watch.Token);
                    if (!SettingsService.Get().ShareThisPc || DeskServers.Find(account.Id) is not { } current)
                    {
                        return;
                    }

                    if (UnattendedAccess.Current is { ServerRemovalPending: false } still && still.ServerId == current.Id)
                    {
                        var status = await UnattendedAccess.StatusAsync(askServer: true, watch.Token);
                        if (status.Online != false)
                        {
                            continue;
                        }
                    }

                    // The agent is gone: this program is the host of the PC's ID now.
                    var running = await PrepareAsync(current, watch.Token);
                    lock (Gate)
                    {
                        if (watch.IsCancellationRequested)
                        {
                            return;
                        }

                        _waiting = null;
                        _retry = null;
                    }

                    Log.Info("Share this PC: the agent is gone - this program takes the ID over.");
                    Begin(running);
                    return;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (BusinessException exception)
                {
                    Log.Warning($"Share this PC: the host could not take over from the agent yet: {exception.Message}");
                }
            }
        });
    }

    /// <summary>
    /// The unattended access was switched on or off: a share that runs as a host while the agent now holds the same ID (or the other way round) is made again, so that there is one holder of the ID.
    /// A session in progress is left alone (the server then keeps the host and the agent apart).
    /// </summary>
    public static void AgentChanged()
    {
        Running? running;
        ShareState? waiting;
        lock (Gate)
        {
            running = _running;
            waiting = _waiting;
        }

        if (!SettingsService.Get().ShareThisPc || (running is null && waiting?.Phase != SharePhase.Agent) || running?.State().Viewer is not null)
        {
            return;
        }

        End();
        _ = ResumeAsync();
    }

    private static async Task<Running> PrepareAsync(DeskServerAccount account, CancellationToken cancellationToken)
    {
        lock (Gate)
        {
            if (_running is not null)
            {
                throw new BusinessException(T("Dieser PC ist schon freigegeben.", "This PC is already shared."));
            }
        }

        var check = await DeskServers.CheckAsync(account.ServerUrl, cancellationToken);
        if (check.Info is not { } info)
        {
            throw new BusinessException(check.Message);
        }

        if (!info.QuickDesk || info.QuickDeskMode == DeskApi.QuickOff)
        {
            throw new BusinessException(F("„{0}“ erlaubt es nicht, dass sich ein PC selbst anmeldet (QuickDesk ist dort ausgeschaltet) – dieser PC kann dort nicht freigegeben werden.", "“{0}” doesn’t let a PC register itself (QuickDesk is turned off there) – this PC can’t be shared there.", account.Name));
        }

        string? invite = null;
        if (info.QuickDeskMode == DeskApi.QuickInvite)
        {
            // The server only takes hosts with an invitation: the user makes one for this computer (they are the supporter, and for their own invitation there is no password - the question stays).
            if (!account.IsSignedIn)
            {
                throw new BusinessException(F("„{0}“ nimmt nur PCs mit einer Einladung an – bitte erst dort anmelden (Einstellungen › Server).", "“{0}” only accepts PCs with an invitation – please sign in there first (Settings › Server).", account.Name));
            }

            // The one made before is used again while it lasts (the server keeps one for a week): not a new one at every start. One that the server no longer knows is replaced (RenewInviteAsync).
            var kept = SettingsService.Get().ShareInvite;
            if (kept is not null && kept.ServerId == account.Id && AppClock.UtcNow - kept.Created < InviteKeptFor)
            {
                invite = kept.Code;
            }
            else
            {
                invite = (await DeskClient.CreateInviteAsync(account.Id, InviteNote(), cancellationToken)).Code;
                var made = new ShareInvite(account.Id, invite, AppClock.UtcNow);
                SettingsService.UpdateShare(settings => settings with { ShareInvite = made });
            }
        }

        return new Running(account, invite);
    }

    /// <summary>The server forgets an invitation after seven days; MatDesk makes a new one a day earlier.</summary>
    private static readonly TimeSpan InviteKeptFor = TimeSpan.FromDays(6);

    /// <summary>
    /// The server no longer knows the invitation of this computer (it ran out, or somebody deleted it): a new one is made and the share starts again - the person did not switch anything off
    /// and should not have to find out that it stopped.
    /// </summary>
    private static async Task RenewInviteAsync(Running old)
    {
        lock (Gate)
        {
            if (_running != old)
            {
                return;
            }

            _running = null;
        }

        old.Stop();
        SettingsService.UpdateShare(settings => settings with { ShareInvite = null });
        var account = DeskServers.Find(old.ServerId);
        if (account is null)
        {
            Changed?.Invoke();
            return;
        }

        Log.Info("Share this PC: the invitation of this computer ran out - making a new one.");
        try
        {
            Begin(await PrepareAsync(account, CancellationToken.None));
        }
        catch (BusinessException exception)
        {
            Log.Warning($"Share this PC: a new invitation could not be made: {exception.Message}");
            WaitForServer(account, exception.Message);
        }
    }

    /// <summary>The note of this computer's own invitation: a computer's name can be long (a Mac's host name often is), and the server takes 80 characters.</summary>
    internal static string InviteNote()
    {
        const string prefix = "Diesen PC freigeben: ";
        var name = AppInfo.MachineName;
        return prefix + (name.Length > 80 - prefix.Length ? name[..(80 - prefix.Length)] : name);
    }

    private static void Begin(Running running)
    {
        lock (Gate)
        {
            if (_running is not null)
            {
                return;
            }

            _running = running;
        }

        running.Start();
        Changed?.Invoke();
    }

    private static void End()
    {
        Running? running;
        lock (Gate)
        {
            running = _running;
            _running = null;
            _waiting = null;
            _retry?.Cancel();
            _retry = null;
            Recent.Clear();
        }

        running?.Stop();
        Changed?.Invoke();
    }

    /// <summary>The host of one run of the switch.</summary>
    private sealed class Running
    {
        private readonly DeskServerAccount _account;
        private readonly CancellationTokenSource _stop = new();
        private readonly object _gate = new();
        private readonly bool _invited;
        private bool _accepted;
        private bool _renewing;
        private string? _lastViewer;
        private (string Mode, DeskRequestKind Kind, bool Anonymous)? _asked;
        private bool _lastAnonymous;

        public Running(DeskServerAccount account, string? invite)
        {
            _account = account;
            _invited = invite is not null;
            var allowed = SettingsService.Get().ShareAllowed;
            Host = new DeskHost(new DeskHostOptions
            {
                AllowClipboard = allowed.Clipboard,
                AllowFiles = allowed.Files,
                AllowAudio = allowed.Audio,
                AllowUsb = allowed.Usb,
                Server = new Uri(account.ServerUrl),
                Invite = invite,
                Name = AppInfo.MachineName,
                Screen = HostScreen.For(AppInfo.MachineName),
                Version = AppInfo.Version,
                Confirm = ConfirmAsync,
                Log = text => System.Diagnostics.Debug.WriteLine("Share this PC: " + text),
                RetryDelay = RetryDelayForTests ?? TimeSpan.FromSeconds(1),
                NewPassword = PasswordForTests,
                // Step 13: anonymous viewers (no account, always the password and the question, at most 15 minutes) - the windows show them as such: "ANONYME VERBINDUNG" in the
                // question (AccessDialog), the name "Anonym" and the countdown to SessionUntil in the red bar, the page and the tray (ShareState.Anonymous/Until).
                AllowAnonymous = true,
                // Step 14 B: USB devices of the one who steers - only with the question (UsbDialog, one per device) and on Windows (or with a test's attacher); the driver (usbip-win2, pinned and
                // checked by the core) is installed only after that yes, with the user account control.
                ConfirmUsb = OperatingSystem.IsWindows() || UsbAttacherForTests is not null ? ConfirmUsbAsync : null,
                InstallUsbDriver = (installer, cancellationToken) => UsbipWin2.RunInstallerAsync(installer, elevate: true, cancellationToken, text => Log.Info("Share this PC: " + text)),
                UsbDownloadFolder = UsbDownloadFolder,
                UsbAttacher = UsbAttacherForTests,
            });
            Host.Changed += OnHostChanged;
            Host.Policy.Changed += () => ShareThisPc.Changed?.Invoke();
            Host.Notice += notice =>
            {
                Remember(notice, LastViewer, LastAnonymous);
                ShareThisPc.Notice?.Invoke(notice);
                ShareThisPc.Changed?.Invoke();
            };
        }

        public DeskHost Host { get; }

        public Guid ServerId => _account.Id;

        public string? LastViewer
        {
            get
            {
                lock (_gate)
                {
                    return _lastViewer;
                }
            }
        }

        public bool LastAnonymous
        {
            get
            {
                lock (_gate)
                {
                    return _lastAnonymous;
                }
            }
        }

        public void Start()
        {
            Log.Info($"Share this PC: on, through {_account.ServerUrl}.");
            _ = Task.Run(async () =>
            {
                try
                {
                    await Host.RunAsync(_stop.Token);
                }
                finally
                {
                    ShareThisPc.Changed?.Invoke();
                }
            });
        }

        public void Stop()
        {
            _stop.Cancel();
            _ = Host.EndSessionAsync();
            Log.Info("Share this PC: off.");
        }

        public ShareState State()
        {
            var viewer = Host.Viewer;
            bool accepted;
            (string Mode, DeskRequestKind Kind, bool Anonymous)? asked;
            lock (_gate)
            {
                accepted = _accepted;
                asked = _asked;
            }

            var phase = Host.State switch
            {
                DeskState.Starting => SharePhase.Connecting,
                DeskState.Online when Host.DeskId is null => SharePhase.Connecting,
                DeskState.Online when viewer is null => SharePhase.Online,
                DeskState.Online => accepted ? SharePhase.Watching : SharePhase.Asking,
                DeskState.Reconnecting => SharePhase.Reconnecting,
                DeskState.Failed => SharePhase.Failed,
                _ => SharePhase.Off,
            };
            var asking = phase == SharePhase.Asking || asked is { Kind: DeskRequestKind.ControlRequest };
            return new ShareState(phase, _account.Id, _account.Name, ServerAddress(_account.ServerUrl), Host.DeskId, Host.Password, viewer, ProblemText(Host.Problem))
            {
                Allowed = new ShareAllowance(Host.Policy.Clipboard, Host.Policy.Files, Host.Policy.Audio, Host.Policy.Usb),
                ViewerMode = phase == SharePhase.Watching ? Host.ViewerMode ?? DeskModes.Control : null,
                AskedMode = asking ? asked?.Mode : null,
                AskedKind = asking ? asked?.Kind : null,
                ControlRequested = Host.ControlRequested || asked is { Kind: DeskRequestKind.ControlRequest },
                IdIsFixed = Host.IdIsFixed,
                IdKeptDays = Host.IdKeptDays,
                FixedIdBusy = Host.FixedIdBusy,
                ViewedMonitor = Host.ViewedMonitor is { } viewed ? new Matgate.Agent.Overlay.OverlayRect(viewed.Left, viewed.Top, viewed.Width, viewed.Height) : null,
                Anonymous = viewer is not null && (Host.ViewerAnonymous || asked is { Anonymous: true }),
                Until = phase == SharePhase.Watching ? Host.SessionUntil : null,
                UsbDevices = Host.UsbDevices,
                UsbOffered = Host.Usb.Offered,
            };
        }

        private async Task<bool> ConfirmAsync(DeskRequest request)
        {
            lock (_gate)
            {
                _lastViewer = request.Viewer;
                _asked = (request.Mode, request.Kind, request.Anonymous);
                _lastAnonymous = request.Anonymous;
            }

            ShareThisPc.Changed?.Invoke();
            try
            {
                return await AskPersonAsync(request);
            }
            finally
            {
                lock (_gate)
                {
                    _asked = null;
                }

                ShareThisPc.Changed?.Invoke();
            }
        }

        private async Task<bool> AskPersonAsync(DeskRequest request)
        {
            if (request.Kind == DeskRequestKind.ControlRequest)
            {
                // The viewer is let in already and only watches: it asks to steer now. The answer is no unless the person says yes.
                Log.Info($"Share this PC: {request.Viewer} asks to steer now.");
                var steer = Ask;
                var allowed = steer is not null && await steer(request) && !request.Cancelled.IsCancellationRequested;
                Log.Info($"Share this PC: {request.Viewer} was {(allowed ? "given the control" : request.Cancelled.IsCancellationRequested ? "gone" : "not given the control")}.");
                return allowed;
            }

            Log.Info($"Share this PC: {request.Viewer}{(request.Anonymous ? " (anonymous, no account)" : "")} (through {request.Server}) asks to {(request.Mode == DeskModes.View ? "watch" : "steer")} the screen.");
            var ask = Ask;
            var yes = ask is not null && await ask(request);
            if (yes && !request.Cancelled.IsCancellationRequested)
            {
                lock (_gate)
                {
                    _accepted = true;
                }

                Log.Info($"Share this PC: {request.Viewer} was let in ({(request.Mode == DeskModes.View ? "watching" : "steering")}).");
                ShareThisPc.Changed?.Invoke();
                return true;
            }

            Log.Info($"Share this PC: {request.Viewer} was not let in ({(request.Cancelled.IsCancellationRequested ? "gone" : "declined")}).");
            return false;
        }

        private void OnHostChanged()
        {
            if (_invited && Host.State == DeskState.Failed && Host.Problem == "invite_unknown" && !_renewing)
            {
                _renewing = true;
                _ = Task.Run(() => RenewInviteAsync(this));
            }

            if (Host.Viewer is null)
            {
                bool wasWatching;
                lock (_gate)
                {
                    wasWatching = _accepted;
                    _accepted = false;
                }

                if (wasWatching)
                {
                    Log.Info($"Share this PC: the session of {LastViewer ?? "?"} ended.");
                }
            }

            ShareThisPc.Changed?.Invoke();
        }
    }

    /// <summary>The host and port of a server, as shown next to the ID (no path, no scheme).</summary>
    private static string ServerAddress(string serverUrl) =>
        Uri.TryCreate(serverUrl, UriKind.Absolute, out var uri) ? (uri.IsDefaultPort ? uri.IdnHost : $"{uri.IdnHost}:{uri.Port}") : serverUrl;

    /// <summary>What to say under the ID when the PC's fixed ID is held by another connection (<c>409 id_in_use</c>) and this start took a random one (<see cref="ShareState.FixedIdBusy"/>).</summary>
    public static string FixedIdBusyText => T("Die feste ID dieses PCs ist gerade belegt (anderes Programm, anderer Benutzer oder der installierte Agent) – diese ID gilt nur für diesen Start.", "This PC’s fixed ID is in use right now (another program, another user or the installed agent) – this ID only applies to this start.");

    /// <summary>The server's word for why it turned this computer away, in the person's words.</summary>
    internal static string? ProblemText(string? problem) => problem switch
    {
        null or "" => null,
        "quickdesk_off" => T("Der Server erlaubt es nicht, dass sich ein PC selbst anmeldet (QuickDesk ist dort ausgeschaltet).", "The server doesn’t let a PC register itself (QuickDesk is turned off there)."),
        "invite_required" => T("Der Server nimmt nur PCs mit einer Einladung an.", "The server only accepts PCs with an invitation."),
        "invite_unknown" => T("Die Einladung dieses PCs ist abgelaufen oder dem Server unbekannt.", "This PC’s invitation has expired or is unknown to the server."),
        QuickErrors.BadPcKey => T("Der Server hat den Schlüssel dieses PCs nicht angenommen; die App versucht es weiter.", "The server didn’t accept this PC’s key; the app keeps trying."),
        _ => problem,
    };
}

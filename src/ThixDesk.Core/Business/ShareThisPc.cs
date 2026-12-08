using Matgate.Agent.Desk;
using Mat.Remote.Contracts.Desk;
using ThixDesk.Core.Infrastructure;
using ThixDesk.Core.Models;

namespace ThixDesk.Core.Business;

/// <summary>Where "Diesen PC freigeben" is, for the page, the tray and the windows of the question and the frame.</summary>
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

    /// <summary>The person said yes: somebody sees the screen (red frame and bar).</summary>
    Watching,

    /// <summary>The connection broke; the ID is kept for two minutes and ThixDesk tries again.</summary>
    Reconnecting,

    /// <summary>The server will not have this computer (<see cref="ShareState.Problem"/> says why).</summary>
    Failed,
}

/// <summary>What the page shows of the share. <see cref="Viewer"/> is who asks or watches (cleaned by the host), <see cref="Password"/> is empty while off.</summary>
public sealed record ShareState(SharePhase Phase, Guid? ServerId, string ServerName, string ServerAddress, string? DeskId, string Password, string? Viewer, string? Problem)
{
    public static ShareState Off { get; } = new(SharePhase.Off, null, "", "", null, "", null, null);

    /// <summary>"123 456 789".</summary>
    public string FormattedId => DeskId is null ? "" : DeskApi.FormatId(DeskId);

    public bool IsOn => Phase != SharePhase.Off;
}

/// <summary>
/// "Diesen PC freigeben" - attended (docs/thixdesk-plan.md, step 9.3a): ThixDesk shows this computer's Desk-ID and a password and lets somebody in only after the person at the
/// screen said yes to THAT access. It is the host of QuickDesk (<see cref="DeskHost"/> of Mat.Agent; the handshake, the three tries, the lock and the "one viewer at a time"
/// are its) behind the server of the user's choice, and it exists only while ThixDesk runs and the switch is on: closing ThixDesk ends it, nothing is installed, no port is opened.
/// The question is asked through <see cref="Ask"/> (the app's window), and a session in progress shows the red frame and bar (<see cref="State"/> is <see cref="SharePhase.Watching"/>).
/// Who asked, from which server, and how the person answered goes into the log - never the password.
/// </summary>
public static class ShareThisPc
{
    private static readonly object Gate = new();
    private static Running? _running;

    /// <summary>The state, the ID or the password changed (any thread).</summary>
    public static event Action? Changed;

    /// <summary>
    /// The question to the person at the screen ("Max Mustermann möchte Ihren Bildschirm sehen"): the app shows it and answers true for "Zulassen". Nothing set: nobody is let in. It is
    /// called from the host's thread; a late "yes" after the viewer left is thrown away by the host.
    /// </summary>
    public static Func<DeskRequest, Task<bool>>? Ask { get; set; }

    /// <summary>Tests: how soon a failed try is made again, and which password is given.</summary>
    internal static TimeSpan? RetryDelayForTests { get; set; }

    internal static Func<string>? PasswordForTests { get; set; }

    public static ShareState State
    {
        get
        {
            Running? running;
            lock (Gate)
            {
                running = _running;
            }

            return running is null ? ShareState.Off : running.State();
        }
    }

    public static bool IsOn => State.IsOn;

    /// <summary>
    /// Switches the share on for a server: ID and password appear when the server has given them. A server that is set to "nur mit Einladung" needs the user's sign-in: ThixDesk then makes
    /// an invitation of its own for this computer (the supporter is the user themselves; the question stays). The switch is remembered, so that ThixDesk shares again at its next start.
    /// </summary>
    public static async Task StartAsync(Guid serverId, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureSharingAllowed();
        AccessPolicy.EnsureConfigurationEditable();
        var account = DeskServers.Require(serverId);
        var running = await PrepareAsync(account, cancellationToken);
        SettingsService.UpdateShare(settings => settings with { ShareThisPc = true, ShareServerId = serverId });
        Begin(running);
    }

    /// <summary>
    /// ThixDesk starts and the switch was on: shares again. A problem (server gone, signed out, a policy) is logged and shown as the state - the switch stays as the user left it,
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

            Begin(await PrepareAsync(account, cancellationToken));
        }
        catch (BusinessException exception)
        {
            Log.Warning($"Share this PC could not start again: {exception.Message}");
        }
    }

    /// <summary>The user switches it off: the host stops (a session in progress ends), the frame goes, and the switch is off for the next start too.</summary>
    public static void Stop()
    {
        SettingsService.UpdateShare(settings => settings with { ShareThisPc = false });
        End();
    }

    /// <summary>ThixDesk ends: sharing ends with it, the switch stays as it was.</summary>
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

    private static async Task<Running> PrepareAsync(DeskServerAccount account, CancellationToken cancellationToken)
    {
        if (IsOn)
        {
            throw new BusinessException("Dieser PC ist schon freigegeben.");
        }

        var check = await DeskServers.CheckAsync(account.ServerUrl, cancellationToken);
        if (check.Info is not { } info)
        {
            throw new BusinessException(check.Message);
        }

        if (!info.QuickDesk || info.QuickDeskMode == DeskApi.QuickOff)
        {
            throw new BusinessException($"„{account.Name}“ erlaubt es nicht, dass sich ein PC selbst anmeldet (QuickDesk ist dort ausgeschaltet) – dieser PC kann dort nicht freigegeben werden.");
        }

        string? invite = null;
        if (info.QuickDeskMode == DeskApi.QuickInvite)
        {
            // The server only takes hosts with an invitation: the user makes one for this computer (they are the supporter, and for their own invitation there is no password - the question stays).
            if (!account.IsSignedIn)
            {
                throw new BusinessException($"„{account.Name}“ nimmt nur PCs mit einer Einladung an – bitte erst dort anmelden (Einstellungen › Server).");
            }

            invite = (await DeskClient.CreateInviteAsync(account.Id, InviteNote(), cancellationToken)).Code;
        }

        return new Running(account, invite);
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
        private bool _accepted;
        private string? _lastViewer;

        public Running(DeskServerAccount account, string? invite)
        {
            _account = account;
            Host = new DeskHost(new DeskHostOptions
            {
                Server = new Uri(account.ServerUrl),
                Invite = invite,
                Name = AppInfo.MachineName,
                Version = AppInfo.Version,
                Confirm = ConfirmAsync,
                Log = text => System.Diagnostics.Debug.WriteLine("Share this PC: " + text),
                RetryDelay = RetryDelayForTests ?? TimeSpan.FromSeconds(1),
                NewPassword = PasswordForTests,
            });
            Host.Changed += OnHostChanged;
        }

        public DeskHost Host { get; }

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
            lock (_gate)
            {
                accepted = _accepted;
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
            return new ShareState(phase, _account.Id, _account.Name, ServerAddress(_account.ServerUrl), Host.DeskId, Host.Password, viewer, ProblemText(Host.Problem));
        }

        private async Task<bool> ConfirmAsync(DeskRequest request)
        {
            lock (_gate)
            {
                _lastViewer = request.Viewer;
            }

            Log.Info($"Share this PC: {request.Viewer} (through {request.Server}) asks to see the screen.");
            var ask = Ask;
            var yes = ask is not null && await ask(request);
            if (yes && !request.Cancelled.IsCancellationRequested)
            {
                lock (_gate)
                {
                    _accepted = true;
                }

                Log.Info($"Share this PC: {request.Viewer} was let in.");
                ShareThisPc.Changed?.Invoke();
                return true;
            }

            Log.Info($"Share this PC: {request.Viewer} was not let in ({(request.Cancelled.IsCancellationRequested ? "gone" : "declined")}).");
            return false;
        }

        private void OnHostChanged()
        {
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

    /// <summary>The server's word for why it turned this computer away, in the person's words.</summary>
    internal static string? ProblemText(string? problem) => problem switch
    {
        null or "" => null,
        "quickdesk_off" => "Der Server erlaubt es nicht, dass sich ein PC selbst anmeldet (QuickDesk ist dort ausgeschaltet).",
        "invite_required" => "Der Server nimmt nur PCs mit einer Einladung an.",
        "invite_unknown" => "Die Einladung dieses PCs ist abgelaufen oder dem Server unbekannt.",
        _ => problem,
    };
}

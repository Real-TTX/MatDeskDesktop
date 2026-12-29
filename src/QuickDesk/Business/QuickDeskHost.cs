using Mat.Remote.Contracts.Desk;
using Matgate.Agent.Desk;
using Matgate.Agent.Install;
using MatDesk.Core.Business;

namespace QuickDesk.Business;

/// <summary>What the windows need of the host (a fake in the tests of the windows).</summary>
public interface IQuickDeskHost
{
    QuickDeskState State { get; }

    /// <summary>The state changed; raised on any thread.</summary>
    event Action? Changed;

    /// <summary>Connects (and keeps connecting) until <see cref="Stop"/>.</summary>
    void Start();

    /// <summary>A new password: the one before opens nothing any more.</summary>
    void NewPassword();

    /// <summary>What the person lets the support do besides looking and steering; changes (<see cref="SetShare"/>) raise <see cref="Changed"/>.</summary>
    QuickDeskShare Share { get; }

    /// <summary>Switches the clipboard, files, sound or USB devices (null: unchanged) - also while somebody watches: what is no longer allowed ends at once.</summary>
    void SetShare(bool? clipboard = null, bool? files = null, bool? audio = null, bool? usb = null);

    /// <summary>Step 14 B: "Trennen" of one USB device of the support (<see cref="DeskUsbDevice.Id"/>). False when there is none of that id.</summary>
    Task<bool> DetachUsbAsync(string id);

    /// <summary>The person takes the control back ("Nur noch ansehen lassen"): the one who watches sees on, the session stays. False when nobody steers.</summary>
    Task<bool> RevokeControlAsync();

    /// <summary>The support used the clipboard or the sound, or sent a file; raised on any thread.</summary>
    event Action<DeskNotice>? Notice;

    void Stop();
}

/// <summary>
/// QuickDesk's host: Mat.Agent's <see cref="DeskHost"/> for the server of the file name, with the question to the person as a callback, and what the window
/// needs of it as one <see cref="QuickDeskState"/>. The server's own name is asked once (<c>/app/api/desk/info</c>) and only shown as what the server CALLS itself, cleaned
/// (length, no control or formatting characters): the name in a file or from a server can be made by anybody, so the window shows the address large and the name small.
/// </summary>
public sealed class QuickDeskHost : IQuickDeskHost
{
    private readonly QuickDeskName _target;
    private readonly Func<DeskRequest, Task<bool>> _ask;
    private readonly DeskHost _host;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private string _serverName;
    private bool _accepted;
    private bool _started;
    private (string Mode, DeskRequestKind Kind, bool Anonymous)? _asked;
    private readonly string _machineName;
    private readonly string _version;
    private readonly QuickLinkHandler? _linkHandler;

    /// <param name="target">the server, the invitation and the support's name, from the file name or typed</param>
    /// <param name="ask">asks the person at the screen; true = Zulassen</param>
    /// <param name="retryDelay">tests: how soon a failed try is made again</param>
    /// <param name="newPassword">tests: the password to give</param>
    public QuickDeskHost(QuickDeskName target, Func<DeskRequest, Task<bool>> ask, string? machineName = null, string? version = null, TimeSpan? retryDelay = null, Func<string>? newPassword = null,
        Func<DeskPermanentRequest, Task<bool>>? confirmPermanent = null, Func<DeskPermanentGrant, CancellationToken, Task<DeskPermanentResult>>? installPermanent = null,
        Func<DeskUsbRequest, CancellationToken, Task<bool>>? confirmUsb = null, IUsbAttacher? usbAttacher = null)
    {
        _target = target;
        _ask = ask;
        _serverName = QuickDeskName.CleanDisplayName(target.Name) ?? "";
        var hostOptions = new DeskHostOptions
        {
            Server = target.Server,
            // step 16: a permanent link goes as the invitation and QuickLinkHandler moves it into QuickRequest.Link (DeskHost knows only Invite)
            Invite = target.Code,
            HttpHandler = target.Link is { } link ? _linkHandler = new QuickLinkHandler(link) : null,
            Name = machineName ?? Environment.MachineName,
            Screen = HostScreen.For(machineName ?? Environment.MachineName),
            Version = version ?? QuickDeskInfo.Version,
            Confirm = ConfirmAsync,
            Log = text => System.Diagnostics.Debug.WriteLine("QuickDesk: " + text),
            RetryDelay = retryDelay ?? TimeSpan.FromSeconds(1),
            NewPassword = newPassword,
            // "Dauerhafter Zugriff": offered only with a dialog of its own (a program without one does not say "permanent" in its hello, and no supporter can offer it)
            ConfirmPermanent = confirmPermanent,
            InstallPermanent = confirmPermanent is null ? null : installPermanent ?? InstallAsync,
            // Step 13: anonymous viewers (no account, the password and the question always, at most 15 minutes) - the window shows them as such: "ANONYME VERBINDUNG" in the question
            // (AccessDialog), the name "Anonym" and the countdown to SessionUntil in the window and the red bar (QuickDeskState.Anonymous/Until).
            AllowAnonymous = true,
            // Step 14 B: USB devices of the supporter - only with the question of its own (UsbDialog, one per device, default "Ablehnen"); the driver (usbip-win2, pinned and checked by the core) is
            // installed only after that yes, with the user account control (no administrator rights otherwise). QuickDesk keeps nothing: the installer is fetched into the temp folder.
            ConfirmUsb = confirmUsb,
            InstallUsbDriver = confirmUsb is null ? null : (installer, cancellationToken) => UsbipWin2.RunInstallerAsync(installer, elevate: true, cancellationToken, text => System.Diagnostics.Debug.WriteLine("QuickDesk: " + text)),
            UsbDownloadFolder = Path.Combine(Path.GetTempPath(), "QuickDesk-usbip"),
            UsbAttacher = usbAttacher,
        };
        _machineName = hostOptions.Name;
        _version = hostOptions.Version;
        _host = new DeskHost(hostOptions);
        _host.Changed += OnHostChanged;
        _host.Policy.Changed += () => Changed?.Invoke();
        _host.Notice += notice => Notice?.Invoke(notice);
    }

    public event Action? Changed;

    public event Action<DeskNotice>? Notice;

    public QuickDeskShare Share => new(_host.Policy.Clipboard, _host.Policy.Files, _host.Policy.Audio, _host.Policy.Usb);

    public void SetShare(bool? clipboard = null, bool? files = null, bool? audio = null, bool? usb = null) => _host.Policy.Set(clipboard, files, audio, usb);

    public Task<bool> DetachUsbAsync(string id) => _host.DetachUsbAsync(id);

    public async Task<bool> RevokeControlAsync()
    {
        var revoked = await _host.RevokeControlAsync();
        Changed?.Invoke();
        return revoked;
    }

    public QuickDeskState State
    {
        get
        {
            var viewer = _host.Viewer;
            var phase = _host.State switch
            {
                DeskState.Starting => QuickDeskPhase.Connecting,
                DeskState.Online when _host.DeskId is null => QuickDeskPhase.Connecting,
                DeskState.Online when viewer is null => QuickDeskPhase.Online,
                DeskState.Online => Accepted ? QuickDeskPhase.Watching : QuickDeskPhase.Asking,
                DeskState.Reconnecting => QuickDeskPhase.Reconnecting,
                DeskState.Failed => QuickDeskPhase.Failed,
                _ => QuickDeskPhase.Stopped,
            };
            string name;
            (string Mode, DeskRequestKind Kind, bool Anonymous)? asked;
            lock (_gate)
            {
                name = _serverName;
                asked = _asked;
            }

            var asking = phase == QuickDeskPhase.Asking || asked is { Kind: DeskRequestKind.ControlRequest };

            return new QuickDeskState(
                phase,
                name,
                QuickDeskInfo.AddressOf(_target.Server),
                _host.DeskId,
                _host.Password,
                viewer,
                QuickDeskInfo.ProblemText(_host.Problem, phase, link: _target.Link is not null),
                _target.Code is not null)
            {
                Share = Share,
                ViewerMode = phase == QuickDeskPhase.Watching ? _host.ViewerMode ?? DeskModes.Control : null,
                AskedMode = asking ? asked?.Mode : null,
                AskedKind = asking ? asked?.Kind : null,
                ControlRequested = _host.ControlRequested || asked is { Kind: DeskRequestKind.ControlRequest },
                IdIsFixed = _host.IdIsFixed,
                IdKeptDays = _host.IdKeptDays,
                FixedIdBusy = _host.FixedIdBusy,
                ViewedMonitor = _host.ViewedMonitor is { } viewed ? new Matgate.Agent.Overlay.OverlayRect(viewed.Left, viewed.Top, viewed.Width, viewed.Height) : null,
                Permanent = _host.Permanent is { Step: not DeskPermanentStep.Idle } permanent ? new QuickDeskPermanent(permanent.Step, permanent.Supporter, permanent.Result) : null,
                Anonymous = viewer is not null && (_host.ViewerAnonymous || asked is { Anonymous: true }),
                Until = phase == QuickDeskPhase.Watching ? _host.SessionUntil : null,
                UsbDevices = _host.UsbDevices,
                UsbOffered = _host.Usb.Offered,
            };
        }
    }

    private bool Accepted
    {
        get
        {
            lock (_gate)
            {
                return _accepted;
            }
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_started)
            {
                return;
            }

            _started = true;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await _host.RunAsync(_stop.Token);
                _linkHandler?.Dispose();
            }
            finally
            {
                Changed?.Invoke();
            }
        });
        if (_target.Name is null)
        {
            _ = Task.Run(LookUpNameAsync);
        }
    }

    public void NewPassword() => _host.NewPassword();

    public void Stop() => _stop.Cancel();

    private async Task<bool> ConfirmAsync(DeskRequest request)
    {
        lock (_gate)
        {
            _asked = (request.Mode, request.Kind, request.Anonymous);
        }

        Changed?.Invoke();
        bool yes;
        try
        {
            yes = await _ask(request);
        }
        finally
        {
            lock (_gate)
            {
                _asked = null;
            }
        }

        if (request.Kind == DeskRequestKind.ControlRequest)
        {
            // The viewer is let in already and only watches: yes gives the control, anything else - the question run out included - leaves it as it is.
            Changed?.Invoke();
            return yes && !request.Cancelled.IsCancellationRequested;
        }

        if (yes && !request.Cancelled.IsCancellationRequested)
        {
            lock (_gate)
            {
                _accepted = true;
            }

            Changed?.Invoke();
            return true;
        }

        return false;
    }

    private void OnHostChanged()
    {
        if (_host.Viewer is null)
        {
            lock (_gate)
            {
                _accepted = false;
            }
        }

        Changed?.Invoke();
    }


    /// <summary>
    /// The installer after the person's yes and the server's permit: the shared way of Mat.Agent (<see cref="PermanentInstaller"/> - loads the agent from <c>agent-latest</c>, checked, and starts its setup with administrator rights: Windows' user
    /// account control, macOS' password window; the permit is in a file only this user reads, never on a command line). QuickDesk keeps nothing: the loaded agent and the file are in a folder of the temp directory that goes
    /// when the installation is over. A declined question for rights is "cancelled" and nothing was set up.
    /// </summary>
    private async Task<DeskPermanentResult> InstallAsync(DeskPermanentGrant grant, CancellationToken cancellationToken)
    {
        var folder = Path.Combine(Path.GetTempPath(), "QuickDesk-agent-" + Guid.NewGuid().ToString("N")[..12]);
        try
        {
            return await PermanentInstaller.InstallAsync(_target.Server, grant, folder, "QuickDesk/" + UserAgentToken(_version), text => System.Diagnostics.Debug.WriteLine("QuickDesk: " + text), cancellationToken, _machineName);
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // the folder of a program that is still held goes with the temp directory
            }
        }
    }

    private static string UserAgentToken(string version)
    {
        var token = new string(version.Select(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_' ? character : '-').ToArray()).Trim('-');
        return token.Length > 0 ? token : "unknown";
    }

    private async Task LookUpNameAsync()
    {
        var info = await QuickDeskInfo.LookUpAsync(_target.Server, _stop.Token);
        if (QuickDeskName.CleanDisplayName(info?.Name) is { } claimed)
        {
            lock (_gate)
            {
                _serverName = claimed;
            }

            Changed?.Invoke();
        }
    }
}

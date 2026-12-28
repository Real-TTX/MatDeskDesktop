using System.Buffers.Binary;
using System.Net;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using Matgate.Display;
using Matgate.Display.Video;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Core.Business;

/// <summary>Where a session is on its way to the picture.</summary>
public enum DeskPhase
{
    /// <summary>The socket to the server is being opened.</summary>
    Connecting,

    /// <summary>The server is reached; the other computer has been greeted and has not answered yet.</summary>
    Greeting,

    /// <summary>The other computer wants the session password.</summary>
    PasswordNeeded,

    /// <summary>The password (if one was asked for) is sent: the person at the other computer is asked "Zulassen?".</summary>
    WaitingForConfirmation,

    /// <summary>The person said yes; the picture is being opened.</summary>
    Opening,

    /// <summary>The picture runs.</summary>
    Open,
}

/// <summary>The other computer (or the server) refused the session; <see cref="Reason"/> is one of <see cref="DeskDeniedReasons"/>.</summary>
public sealed class DeskDeniedException(string reason, string message) : Exception(message)
{
    public string Reason { get; } = reason;

    /// <summary>The person at the other computer said no (as opposed to a wrong password, a busy or a vanished computer).</summary>
    public bool IsDeclined => Reason == DeskDeniedReasons.Declined;

    /// <summary>The other computer cannot be watched without steering (an older program): "Nur ansehen" is not possible, "Steuern" is.</summary>
    public bool IsViewUnsupported => Reason == DeskDeniedReasons.ViewUnsupported;
}

/// <summary>What the other computer asks for: the password of its session; <paramref name="Failed"/> after a wrong one.</summary>
public sealed record DeskPasswordPrompt(bool Failed, int? AttemptsLeft);

/// <summary>What <see cref="DeskScreen"/> asks of the app that shows the session.</summary>
public sealed class DeskScreenCallbacks
{
    /// <summary>The password of the session, typed by the user; null when the user gave up.</summary>
    public required Func<DeskPasswordPrompt, CancellationToken, Task<string?>> AskPassword { get; init; }

    /// <summary>The session moved on (any thread).</summary>
    public Action<DeskPhase>? PhaseChanged { get; init; }

    /// <summary>The first picture of the session is there (any thread, once): until then the session is open but shows nothing - a phone sends its picture only after its person shared the screen.</summary>
    public Action? PictureStarted { get; init; }

    /// <summary>What the other computer allows besides the picture changed (any thread): it said so when the picture opened, or its person switched something.</summary>
    public Action<DeskCapabilities>? CapabilitiesChanged { get; init; }

    /// <summary>The mode of the session is known or changed (any thread): it started, the person at the other computer gave or took the control, or a request was answered.</summary>
    public Action<DeskModeChange>? ModeChanged { get; init; }

    /// <summary>Where an offer of permanent access is (any thread): the question is at the PC, the person said yes or no, the agent is being installed, it is done or failed (step 11 B).</summary>
    public Action<DeskPermanentState>? PermanentChanged { get; init; }

    /// <summary>Step 17 C: the person at the other device sent a text (any thread; the same id again: it is known already).</summary>
    public Action<DeskText>? TextReceived { get; init; }

    /// <summary>Step 17 C: what became of a text sent with <see cref="DeskScreen.SendText"/> (any thread).</summary>
    public Action<DeskTextAnswer>? TextAnswered { get; init; }

    /// <summary>The monitors of the other computer or the one shown changed (any thread; step 12): <c>screen.ready</c>, <c>screen.monitor</c>, <c>screen.monitors</c>.</summary>
    public Action<DeskMonitorState>? MonitorsChanged { get; init; }

    /// <summary>The other computer found (or no longer finds) this session's window on the desktop it shows - the viewer sits at the very PC (any thread; step 12, <c>screen.self</c>).</summary>
    public Action<DeskSelfView>? SelfViewChanged { get; init; }

    /// <summary>Where the other computer's pointer is - its hotspot, in the picture's pixels - and whether it shows (any thread; <c>screen.pointer</c>).</summary>
    public Action<DeskPointer>? PointerMoved { get; init; }

    /// <summary>Step 13: an anonymous session said until when it runs (<c>desk.accepted { until }</c>; any thread) - the view counts down to it.</summary>
    public Action<DateTimeOffset>? LimitChanged { get; init; }

    /// <summary>Step 14 B: the session's USB devices or whether it may offer any changed (any thread) - the "USB" button follows <see cref="DeskScreen.UsbAvailability"/> and <see cref="DeskScreen.Usb"/>.</summary>
    public Action? UsbChanged { get; init; }

    /// <summary>Step 14 B: the steered PC answered about a device, in a sentence (asked, attached, declined, blocked with the reason, detached; any thread).</summary>
    public Action<string>? UsbMessage { get; init; }
}

/// <summary>
/// A computer shown through a desk server (Desk-API v1): <c>/app/api/desk/&lt;id&gt;/screen</c>, the screen wire of Matgate (frames of a 4-byte
/// header length, a JSON header and a payload). It is an <see cref="IScreenBackend"/> like the engine's own RDP and VNC clients, so the
/// session window does not know the difference. <see cref="ConnectAsync"/> runs the handshake with the other computer - <c>desk.hello</c>,
/// its <c>desk.auth</c>, the user's <c>desk.password</c>, then the question at that computer - and returns when the picture opens; a refusal
/// is a <see cref="DeskDeniedException"/>. The picture is "tiles" (<see cref="ScreenTiles"/>: rectangles that changed, BGRX in zlib) or, when
/// the server carries it and Cisco's decoder is there, "h264" (<see cref="H264Codec"/>: Annex B in <c>screen.video</c>, decoded here by OpenH264); each
/// picture is acknowledged, which paces the other computer. The other computer says which one it really makes (<c>screen.monitor</c> "picture"). Mouse and keys go as <c>screen.input</c> in the engine's own form.
/// </summary>
public sealed partial class DeskScreen : IScreenBackend, IScreenMeter
{
    /// <summary>The largest message accepted: a whole 4096 x 2304 screen that did not compress at all.</summary>
    private const int MaxMessageBytes = 48 * 1024 * 1024;

    /// <summary>One piece of a file on its way to the other computer.</summary>
    private const int TransferPiece = 128 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Failed pictures in a row after which the session goes back to tiles (the other computer is asked for a key frame meanwhile).</summary>
    private const int DecodeFailuresBeforeTiles = 8;

    private readonly string _serverUrl;
    private readonly int _fitWidth;
    private readonly int _fitHeight;
    private readonly string? _h264Library;
    private readonly string? _token;
    private readonly DeskTarget _target;
    private string _session;
    private readonly IScreenHost _host;
    private readonly DeskScreenCallbacks _callbacks;
    private readonly SemaphoreSlim _sending = new(1, 1);
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<string?> _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _stop = new();
    private readonly object _frameGate = new();

    private WebSocket? _socket;
    private Task? _reading;
    private long _received;
    private byte[]? _pixels;
    private int _width;
    private int _height;

    // All monitors in one picture (ScreenFrames.AllMonitors): its size on the other computer. The frame then has the size of the pictures that arrive - a desktop of several monitors can be
    // larger than any video, and nothing is gained by stretching it here before the window makes it small again.
    private (int Width, int Height)? _wholeDesktop;
    private bool _askedBefore;
    private string _picture = DeskApi.PictureTiles;
    private string? _pictureNote;
    private OpenH264Decoder? _decoder;
    private readonly BgrxPicture _decoded = new();
    private int _decodeFailures;
    private long _lastKeyRequest;
    private DeskCapabilities _capabilities = DeskCapabilities.None;
    private IReadOnlyList<string>? _serverFeatures;
    private bool _soundWanted;
    private bool _soundSent;
    private readonly SemaphoreSlim _sendingFiles = new(1, 1);
    private PendingTransfer? _transfer;
    private string _mode;
    private bool _hostViewOnlyLearned;
    private readonly string _resolution;
    private readonly string? _pictureWish;
    private string _quality;

    private DeskScreen(string serverUrl, int fitWidth, int fitHeight, string? h264Library, string? token, DeskTarget target, string session, IScreenHost host, DeskScreenCallbacks callbacks, DeskScreenOptions options)
    {
        _selfMark = ScreenFrames.IsMark(options.SelfMark) ? options.SelfMark : null;
        _chosenMonitor = options.ChosenMonitor is >= 0 or ScreenFrames.AllMonitors ? options.ChosenMonitor : null;
        _openMonitor = _chosenMonitor is not null ? _chosenMonitor : options.SelfAwayMonitor is >= 0 ? options.SelfAwayMonitor : null;
        _selfTarget = options.SelfAwayMonitor is >= 0 ? options.SelfAwayMonitor : null;
        _selfSeen = options.SelfSeen;
        _selfOverride = options.SelfOverride;
        _serverUrl = serverUrl;
        _fitWidth = fitWidth;
        _fitHeight = fitHeight;
        _h264Library = h264Library;
        _resolution = DeskConnectionChoices.SocketResolution(options.Resolution);
        _quality = options.Quality is { } quality && DeskConnectionChoices.Qualities.Contains(quality) ? quality : "auto";
        _pictureWish = options.Picture;
        _token = token;
        _target = target;
        _session = session;
        _host = host;
        _callbacks = callbacks;
        _mode = target.Mode == DeskModes.View ? DeskModes.View : DeskModes.Control;
    }

    /// <summary>
    /// The session with a computer on a server this computer is signed in to, sized for the window (ignored by the "tiles" picture).
    /// <paramref name="h264Library"/>: the decoder library of <see cref="H264Codec.PrepareAsync"/>; with it the session asks for H.264 when the server
    /// carries it and the library opens - otherwise (null, an older server, a refused library) for tiles.
    /// <paramref name="options"/>: the mark in this session's window title, the monitor the person chose for this computer, what is known of a self view from the session before (step 12).
    /// </summary>
    /// <remarks>An anonymous target (<see cref="DeskTarget.Anonymous"/>, step 13) needs no sign-in: <see cref="ConnectAsync"/> asks the server for the session (a new one per connect).</remarks>
    public static DeskScreen For(DeskTarget target, int fitWidth, int fitHeight, IScreenHost host, DeskScreenCallbacks callbacks, string? h264Library = null, DeskScreenOptions? options = null)
    {
        var session = "d" + Guid.NewGuid().ToString("N");
        if (target.Anonymous)
        {
            var server = DeskServers.Find(target.ServerId) ?? throw new BusinessException(T("Diesen Server gibt es nicht mehr.", "This server no longer exists."));
            return new DeskScreen(server.ServerUrl, fitWidth, fitHeight, h264Library, null, target, session, host, callbacks, options ?? DeskScreenOptions.None);
        }

        var (account, token) = DeskServers.RequireSignedIn(target.ServerId);
        return new DeskScreen(account.ServerUrl, fitWidth, fitHeight, h264Library, token, target, session, host, callbacks, options ?? DeskScreenOptions.None);
    }

    /// <summary>
    /// The socket's address. The resolution is always "native" (MatDesk never asks the other computer to change its resolution; the picture is scaled here); <paramref name="monitor"/> only
    /// when one is wanted (without it the host shows its primary monitor), <paramref name="selfMark"/> only when it is a valid mark (<see cref="ScreenFrames.IsMark"/>).
    /// </summary>
    internal static Uri ScreenUri(string serverUrl, string deskId, string session, int fitWidth, int fitHeight, string picture = DeskApi.PictureTiles, int? monitor = null, string? selfMark = null, string resolution = Resolution, string? quality = null) =>
        ServerSocket.WebSocketAddress(serverUrl, DeskApi.ScreenPath(deskId), ScreenQuery(session, fitWidth, fitHeight, picture, monitor, selfMark, resolution, quality));

    /// <summary>
    /// Step 13: the socket of an anonymous session - the relay address the server answered (<c>wss://server1.desk.matcloud.info/r/&lt;session&gt;</c>, or the server's own <c>/r/&lt;session&gt;</c>)
    /// with the ticket in the query (no Authorization header) and the usual query of the screen.
    /// </summary>
    internal static Uri RelayUri(string relay, string ticket, string session, int fitWidth, int fitHeight, string picture = DeskApi.PictureTiles, int? monitor = null, string? selfMark = null, string resolution = Resolution, string? quality = null) =>
        new UriBuilder(relay) { Query = $"ticket={Uri.EscapeDataString(ticket)}&" + ScreenQuery(session, fitWidth, fitHeight, picture, monitor, selfMark, resolution, quality) }.Uri;

    private static string ScreenQuery(string session, int fitWidth, int fitHeight, string picture, int? monitor, string? selfMark, string resolution, string? quality) =>
        $"session={Uri.EscapeDataString(session)}&picture={picture}&fitWidth={Math.Max(0, fitWidth)}&fitHeight={Math.Max(0, fitHeight)}&resolution={Uri.EscapeDataString(DeskConnectionChoices.SocketResolution(resolution))}"
        + (quality is null ? "" : $"&quality={DeskConnectionChoices.HostQuality(quality)}")
        + (monitor is >= 0 or ScreenFrames.AllMonitors ? $"&monitor={monitor}" : "")
        + (ScreenFrames.IsMark(selfMark) ? $"&{ScreenFrames.SelfMark}={Uri.EscapeDataString(selfMark!)}" : "");

    /// <summary>Step 14 A: the picture quality wished now (auto/high/balanced/low; the session bar's choice, at the start the computer's setting).</summary>
    public string Quality => _quality;

    /// <summary>Step 14 A: the resolution asked for (<c>native</c> unless the computer's settings say <c>auto</c> or a size).</summary>
    public string AskedResolution => _resolution;

    // The socket carries the quality only when it is not the host's default, so an address without settings stays as it was.
    private string? QualityForSocket => _quality == "auto" ? null : _quality;

    /// <summary>
    /// Step 14 A: another picture quality in the running session (the session bar): <c>screen.config { quality }</c> with the value the host understands
    /// (<see cref="DeskConnectionChoices.HostQuality"/>). Also before the picture runs: it then goes with the socket's address.
    /// </summary>
    public void SetQuality(string quality)
    {
        if (!DeskConnectionChoices.Qualities.Contains(quality) || quality == _quality)
        {
            return;
        }

        _quality = quality;
        if (_socket is not null)
        {
            Post("screen.config", new JsonObject { ["quality"] = DeskConnectionChoices.HostQuality(quality) });
        }
    }

    /// <summary>Step 13: the session runs without a sign-in (at most 15 minutes, always with the password).</summary>
    public bool IsAnonymous => _target.Anonymous;

    /// <summary>Step 13: when the session ends by itself (<c>desk.accepted { until }</c> of an anonymous one); null without a limit or before the other PC said yes.</summary>
    public DateTimeOffset? Until { get; private set; }

    /// <summary>
    /// Why the other side ended the session, as its code (<c>screen.ended { reason }</c>): <see cref="ScreenEnded.TimeLimit"/> (an anonymous session ran 15 minutes - connect anew),
    /// <see cref="ScreenEnded.Admin"/> (an administrator ended it), ...; null while it runs or when it ended any other way.
    /// </summary>
    public string? EndReason { get; private set; }

    /// <summary>The picture format that comes now: <see cref="DeskApi.PictureH264"/> or <see cref="DeskApi.PictureTiles"/> (what was asked for until the other computer says).</summary>
    public string PictureFormat => _picture;

    /// <summary>The picture format for the status bar: "H.264" or "Kacheln".</summary>
    public string PictureName => _picture switch
    {
        DeskApi.PictureH264 => "H.264",
        DeskApi.PicturePyrowave => "PyroWave",
        _ => T("Kacheln", "Tiles"),
    };

    /// <summary>The format in words, with the decoder or what kept H.264 away ("Kacheln (verlustfrei)", "H.264 (OpenH264 2.7.0 von Cisco)").</summary>
    public string PictureText => _picture switch
    {
        DeskApi.PicturePyrowave => F("PyroWave {0}, direkt im LAN", "PyroWave {0}, direct in the local network", Pyrowave.LibraryVersion) + (DirectPeer is { } peer ? F(" mit {0}", " with {0}", peer) : ""),
        DeskApi.PictureH264 => F("H.264 (OpenH264 {0} von Cisco)", "H.264 (OpenH264 {0} by Cisco)", _decoder?.Version ?? OpenH264Binary.Version) + LanSuffix,
        _ => T("Kacheln (verlustfrei)", "Tiles (lossless)") + (_pictureNote is null ? "" : $" – {_pictureNote}") + LanSuffix,
    };

    // Step 15: why the session is not on PyroWave although it was asked for.
    private string LanSuffix => WantsLan && _lanNote is { } note ? $" – PyroWave: {note}" : "";

    /// <summary>Where the session is on its way to the picture.</summary>
    public DeskPhase Phase { get; private set; } = DeskPhase.Connecting;

    /// <summary>A picture arrived in this session (<see cref="DeskPhase.Open"/> alone only says that the other computer opened its screen).</summary>
    public bool HasPicture => Volatile.Read(ref _pictures) == 1;

    private int _pictures;

    // A part of the picture changed; the first one is reported.
    private void Drew(int x, int y, int width, int height)
    {
        _host.Dirty(x, y, width, height);
        if (Interlocked.Exchange(ref _pictures, 1) == 0)
        {
            _callbacks.PictureStarted?.Invoke();
        }
    }

    /// <summary>
    /// The mode that counts for this session: <see cref="DeskModes.View"/> (picture and sound only - nothing that this computer sends reaches the other one) or <see cref="DeskModes.Control"/>.
    /// What was wanted until the other computer says (<c>desk.accepted</c> carries the mode that counts; <c>desk.mode</c> changes it).
    /// </summary>
    public string Mode => _mode;

    /// <summary>The session only watches: mouse, keys, Strg+Alt+Entf, the clipboard and files do not leave this computer.</summary>
    public bool IsViewOnly => _mode == DeskModes.View;

    /// <summary>
    /// Step 17: the host can only be watched - the list said so (<see cref="DeskTarget.HostViewOnly"/>) or the server answered a request for control with "unsupported" (<see cref="DeskHosts.ShowsViewOnly"/>).
    /// <see cref="RequestControl"/> sends nothing then.
    /// </summary>
    public bool HostViewOnly => _target.HostViewOnly || _hostViewOnlyLearned;

    /// <summary>Bytes of the server's messages (the picture comes compressed).</summary>
    public long BytesReceived => Interlocked.Read(ref _received);

    /// <summary>The round trip to the server; the way on to the other computer is the server's.</summary>
    public TimeSpan? RoundTrip => ServerSocket.RoundTripOf(_socket);

    public string Name => _target.Title;

    /// <summary>What the other computer allows besides the picture - and the server carries: clipboard, sound, files. None until the other computer says.</summary>
    public DeskCapabilities Capabilities => _capabilities;

    /// <summary>Pictures go through the clipboard (as PNG) when the clipboard is allowed.</summary>
    public bool ClipImages => _capabilities.Clipboard;

    /// <summary>Files on the other computer's clipboard are never offered (the desk wire cannot read them); files go the other way, see <see cref="SendFilesAsync"/>.</summary>
    public bool ClipFiles => false;

    public bool Sound => _capabilities.Audio;

    public int ColorDepth => 0;

    public bool QualityColours => false;

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        SetPhase(DeskPhase.Connecting);

        // Asked while the socket is being opened.
        var features = ServerFeaturesAsync(cancellationToken);
        if (_target.WantsView && await WaitForFeaturesAsync(features, cancellationToken) is { } carried && !carried.Contains(DeskApi.FeatureViewMode))
        {
            // Said before anything is opened or asked: a server that does not know the modes would let a watcher steer.
            throw new DeskDeniedException(DeskDeniedReasons.ViewUnsupported, DeskModeWords.ServerHasNoViewMode(_target.ServerName));
        }

        var picture = await ChoosePictureAsync(features, cancellationToken);
        Uri uri;
        if (_target.Anonymous)
        {
            // Step 13: no sign-in - the server gives the session, the address of its socket (a relay node or the server itself) and a ticket that is good once, for a minute.
            var anonymous = await DeskClient.AnonymousAsync(_target.ServerId, _target.DeskId, _target.Mode, cancellationToken);
            _session = anonymous.Session;
            uri = RelayUri(anonymous.Relay, anonymous.Ticket, _session, _fitWidth, _fitHeight, picture, _openMonitor, _selfMark, _resolution, QualityForSocket);
        }
        else
        {
            uri = ScreenUri(_serverUrl, _target.DeskId, _session, _fitWidth, _fitHeight, picture, _openMonitor, _selfMark, _resolution, QualityForSocket);
        }

        try
        {
            _socket = await ServerSocket.ConnectAsync(uri, _token, cancellationToken);
        }
        catch (ServerSocketException exception)
        {
            if (_target.Anonymous)
            {
                // the ticket is the only thing that counts here: a 401 is a used or old ticket, never a sign-out
                throw new BusinessException(DeskAnonymousWords.SocketRefusal(exception.Status, _target.ServerName));
            }

            if (exception.Status == HttpStatusCode.Unauthorized)
            {
                DeskServers.MarkSignedOut(_target.ServerId);
            }

            throw new BusinessException(RefusalText(exception.Status));
        }

        // Asked since before the socket opened; what has not come by now is not waited for (the host tells what it allows itself).
        _serverFeatures = await WaitForFeaturesAsync(features, cancellationToken);
        _reading = Task.Run(ReadAsync, CancellationToken.None);
        SetPhase(DeskPhase.Greeting);
        // An anonymous viewer is "Anonym" to the host (the server or the node puts that in anyway - never a name the viewer chose).
        var hello = _target.Anonymous
            ? new DeskHello(_session, Viewer: DeskApi.AnonymousViewer, Mode: HelloMode()) { Anonymous = true }
            : new DeskHello(_session, Mode: HelloMode()) { Text = true };
        await SendAsync(DeskOps.Hello, ToData(hello));
        using var registration = cancellationToken.Register(() => _ready.TrySetCanceled(cancellationToken));
        await _ready.Task;
    }

    /// <summary>How long the connection waits for the server's info (a server that answers slowly gets tiles instead of a failed session).</summary>
    internal static TimeSpan FeaturesWait { get; set; } = TimeSpan.FromSeconds(5);

    private bool _featuresGaveUp;

    private async Task<IReadOnlyList<string>?> WaitForFeaturesAsync(Task<IReadOnlyList<string>?> features, CancellationToken cancellationToken)
    {
        if (_featuresGaveUp)
        {
            return null;
        }

        try
        {
            return await features.WaitAsync(FeaturesWait, cancellationToken);
        }
        catch (TimeoutException)
        {
            _featuresGaveUp = true;
            return null;
        }
    }

    // H.264 only when the decoder library opens AND the server says it carries the picture (an older one does not list it: tiles).
    private async Task<string> ChoosePictureAsync(Task<IReadOnlyList<string>?> features, CancellationToken cancellationToken)
    {
        if (_h264Library is null)
        {
            return DeskApi.PictureTiles;
        }

        if (_pictureWish == DeskApi.PictureTiles)
        {
            // step 14 A: the settings of this computer ask for the lossless tiles
            _pictureNote = T("für diesen Computer eingestellt", "set for this computer");
            return DeskApi.PictureTiles;
        }

        var carried = await WaitForFeaturesAsync(features, cancellationToken);
        if (carried is null || !carried.Contains(DeskApi.FeatureH264))
        {
            _pictureNote = _featuresGaveUp ? T("der Server hat nicht rechtzeitig geantwortet", "the server did not answer in time") : T("der Server bietet H.264 nicht an", "the server does not offer H.264");
            return DeskApi.PictureTiles;
        }

        var library = _h264Library;
        var decoder = await Task.Run(() => H264Codec.Open(library, out _), cancellationToken);
        if (decoder is null)
        {
            _pictureNote = T("der H.264-Decoder ließ sich nicht öffnen", "the H.264 decoder could not be opened");
            return DeskApi.PictureTiles;
        }

        _decoder = decoder;
        _picture = DeskApi.PictureH264;
        return DeskApi.PictureH264;
    }

    public async Task<string?> RunAsync(CancellationToken cancellationToken)
    {
        using var registration = cancellationToken.Register(() => _ended.TrySetResult(null));
        var reason = await _ended.Task;
        if (cancellationToken.IsCancellationRequested)
        {
            await SendAsync("screen.close", []);
        }

        return reason;
    }

    public bool WithFrame(FrameReader reader)
    {
        lock (_frameGate)
        {
            if (_pixels is null)
            {
                return false;
            }

            reader(_pixels, _width * 4, _width, _height);
            return true;
        }
    }

    public void Input(JsonObject data)
    {
        if (IsViewOnly || IsSelfLocked || UsbQuestionOpen || !MoveMayGo(data))
        {
            return;
        }

        Post("screen.input", data);
    }

    public void Resize(int width, int height)
    {
        // The "tiles" picture is the other computer's screen as it is.
    }

    /// <summary>
    /// The clipboard of this computer to the other one: <c>screen.clip.set</c> (text) or a picture as <c>screen.clip.begin / chunk / end</c>
    /// (<c>kind: image</c>, PNG). Only when the other computer allows the clipboard - it drops it otherwise anyway.
    /// </summary>
    public void Clip(string op, JsonObject data, ReadOnlyMemory<byte> payload)
    {
        if (_capabilities.Clipboard && !IsViewOnly)
        {
            Post(op, data, payload);
        }
    }

    public Task<ClipPiece> ClipReadAsync(string token, int index, long offset, CancellationToken cancellationToken) =>
        Task.FromException<ClipPiece>(new ScreenException(T("Dateien aus der Zwischenablage des anderen PCs gibt es in Desk-Sitzungen nicht.", "Files from the other PC’s clipboard are not available in Desk sessions.")));

    public void SecureAttention()
    {
        if (!IsViewOnly && !IsSelfLocked)
        {
            Post("screen.sas", []);
        }
    }

    /// <summary>
    /// The other computer's sound (16-bit PCM, 48 kHz stereo) on or off. It is only asked for when the other computer allows sound; when it
    /// allows it later (or again), a wish that was made before is sent then.
    /// </summary>
    public void SoundEnabled(bool on)
    {
        _soundWanted = on;
        SendSoundWish();
    }

    private void SendSoundWish()
    {
        var wanted = _soundWanted && _capabilities.Audio;
        if (wanted == _soundSent)
        {
            return;
        }

        _soundSent = wanted;
        Post("screen.audio", new JsonObject { ["on"] = wanted, ["codec"] = "pcm" });
    }

    /// <summary>
    /// Sends files to the Downloads folder of the other computer: <c>screen.clip.begin</c> with <c>to: downloads</c>, the pieces, <c>screen.clip.end</c>.
    /// The other computer saves them under plain names (never over a file that is there) and says so; its person sees every one. Returns the
    /// names as they were saved. One transfer at a time; folders are not sent. Throws <see cref="BusinessException"/> with what to tell the user.
    /// </summary>
    public async Task<IReadOnlyList<string>> SendFilesAsync(IReadOnlyList<string> paths, IProgress<DeskTransferProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (IsViewOnly)
        {
            throw new BusinessException(DeskModeWords.NoFilesWhileViewing);
        }

        var capabilities = _capabilities;
        if (!capabilities.Files)
        {
            throw new BusinessException(T("Dieser PC nimmt keine Dateien an.", "This PC does not accept files."));
        }

        if (paths.Count == 0)
        {
            return [];
        }

        if (paths.Count > capabilities.MaxFiles)
        {
            throw new BusinessException(F("Es lassen sich höchstens {0} Dateien auf einmal senden.", "At most {0} files can be sent at once.", capabilities.MaxFiles));
        }

        var files = new List<FileInfo>();
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                throw new BusinessException(F("„{0}“ ist ein Ordner – Ordner lassen sich nicht senden (bitte Dateien wählen oder den Ordner packen).",
                    "“{0}” is a folder – folders cannot be sent (please choose files or zip the folder).", Path.GetFileName(path.TrimEnd('/', '\\'))));
            }

            var file = new FileInfo(path);
            if (!file.Exists)
            {
                throw new BusinessException(F("„{0}“ gibt es nicht mehr.", "“{0}” no longer exists.", file.Name));
            }

            if (file.Length > capabilities.MaxFileBytes)
            {
                throw new BusinessException(F("„{0}“ ist zu groß (höchstens {1} je Datei).", "“{0}” is too large (at most {1} per file).", file.Name, FormatSize(capabilities.MaxFileBytes)));
            }

            files.Add(file);
        }

        if (!_sendingFiles.Wait(0, CancellationToken.None))
        {
            throw new BusinessException(T("Es läuft schon eine Übertragung – bitte warten, bis sie fertig ist.", "A transfer is already running – please wait until it has finished."));
        }

        var transfer = new PendingTransfer(Guid.NewGuid().ToString("N"), files.Count);
        _transfer = transfer;
        try
        {
            await SendAsync("screen.clip.begin", new JsonObject
            {
                ["id"] = transfer.Id,
                ["to"] = DeskSessionOps.ToDownloads,
                ["files"] = new JsonArray([.. files.Select(file => (JsonNode)new JsonObject { ["name"] = file.Name, ["size"] = file.Length })]),
            });
            for (var index = 0; index < files.Count; index++)
            {
                await SendFileAsync(transfer, index, files[index], progress, cancellationToken);
            }

            await SendAsync("screen.clip.end", new JsonObject { ["id"] = transfer.Id });
            transfer.EndSent = true;
            return await transfer.Done.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        }
        catch (TimeoutException)
        {
            throw new BusinessException(T("Der andere PC hat den Empfang nicht bestätigt.", "The other PC did not confirm receipt."));
        }
        finally
        {
            // Whatever stopped the transfer, the other computer drops what is incomplete (it holds hidden parts only) - and it is told now.
            if (!transfer.EndSent && !transfer.Done.Task.IsCompleted)
            {
                await SendAsync("screen.clip.end", new JsonObject { ["id"] = transfer.Id });
            }

            if (ReferenceEquals(_transfer, transfer))
            {
                _transfer = null;
            }

            _sendingFiles.Release();
        }
    }

    private async Task SendFileAsync(PendingTransfer transfer, int index, FileInfo file, IProgress<DeskTransferProgress>? progress, CancellationToken cancellationToken)
    {
        var total = file.Length;
        await using var input = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, useAsync: true);
        var buffer = new byte[TransferPiece];
        long sent = 0;
        progress?.Report(new DeskTransferProgress(index, transfer.FileCount, file.Name, 0, total));
        while (sent < total)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_ended.Task.IsCompleted && !transfer.Done.Task.IsCompleted)
            {
                throw new BusinessException(T("Die Sitzung ist beendet – die Dateien sind nicht angekommen.", "The session has ended – the files did not arrive."));
            }

            if (transfer.Done.Task.IsCompleted)
            {
                // The other computer said no (or yes) already: nothing more to send.
                await transfer.Done.Task;
                return;
            }

            var read = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, total - sent)), cancellationToken);
            if (read == 0)
            {
                throw new BusinessException(F("„{0}“ hat sich beim Senden verändert.", "“{0}” changed while it was being sent.", file.Name));
            }

            // The write can block for good when the other side has stopped reading (the socket's buffers are full: smaller ones on macOS than elsewhere): the end of the session or the
            // answer of the host must not wait for it.
            var chunk = SendAsync("screen.clip.chunk", new JsonObject { ["id"] = transfer.Id, ["index"] = index, ["offset"] = sent }, buffer.AsMemory(0, read));
            var first = await Task.WhenAny(chunk, _ended.Task, transfer.Done.Task);
            if (first != chunk)
            {
                if (_ended.Task.IsCompleted && !transfer.Done.Task.IsCompleted)
                {
                    throw new BusinessException(T("Die Sitzung ist beendet – die Dateien sind nicht angekommen.", "The session has ended – the files did not arrive."));
                }

                await transfer.Done.Task;
                return;
            }

            await chunk;
            sent += read;
            progress?.Report(new DeskTransferProgress(index, transfer.FileCount, file.Name, sent, total));
        }
    }

    /// <summary>What a refusal of the other computer means for the user (the reasons of <see cref="DeskFileRefusals"/>).</summary>
    public static string FileRefusalText(string? reason, string? message) => reason switch
    {
        DeskFileRefusals.Off => T("Der andere PC nimmt gerade keine Dateien an – dort ist es abgeschaltet.", "The other PC is not accepting files right now – it is switched off there."),
        DeskFileRefusals.TooLarge => T("Eine Datei ist für den anderen PC zu groß.", "A file is too large for the other PC."),
        DeskFileRefusals.TooMany => T("Das sind für den anderen PC zu viele Dateien auf einmal.", "These are too many files at once for the other PC."),
        DeskFileRefusals.Failed => T("Der andere PC konnte die Datei nicht speichern", "The other PC could not save the file") + (message is { Length: > 0 } ? $" ({message})." : "."),
        _ => T("Der andere PC hat die Datei nicht angenommen", "The other PC did not accept the file") + (message is { Length: > 0 } ? $" ({message})." : "."),
    };

    private static string FormatSize(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.#} GB" : $"{bytes / (double)(1L << 20):0.#} MB";

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _ready.TrySetCanceled();
        _ended.TrySetResult(null);
        if (_socket is { } socket)
        {
            try
            {
                if (socket.State == WebSocketState.Open)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", timeout.Token);
                }
            }
            catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or ObjectDisposedException)
            {
            }

            if (_reading is { } reading)
            {
                await Task.WhenAny(reading, Task.Delay(TimeSpan.FromSeconds(3)));
            }

            socket.Dispose();
        }

        EndLan();
        Interlocked.Exchange(ref _decoder, null)?.Dispose();
        if (_usb is { } usb)
        {
            usb.EndAll();
            await usb.DisposeAsync();
        }
    }

    // ---- the server's messages ----

    private async Task ReadAsync()
    {
        string? reason = F("„{0}“ hat die Sitzung beendet.", "“{0}” ended the session.", _target.ServerName);
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var message = await ReceiveAsync(_socket!, _stop.Token);
                if (message is null)
                {
                    break;
                }

                Interlocked.Add(ref _received, message.Value.Length);
                var (op, data, payload) = DeskWire.Decode(message.Value);
                switch (op)
                {
                    case ScreenEnded.Op:
                        EndReason = Text(data, "reason");
                        reason = EndReason == ScreenEnded.TimeLimit
                            ? DeskAnonymousWords.TimeLimitEnded
                            : Text(data, "message") ?? EndReason switch
                            {
                                "taken" => T("Die Sitzung wird jetzt an anderer Stelle angezeigt.", "The session is now shown somewhere else."),
                                ScreenEnded.Admin => F("Ein Administrator von „{0}“ hat die Sitzung beendet.", "An administrator of “{0}” ended the session.", _target.ServerName),
                                _ => null,
                            };
                        goto ended;
                    case "screen.error":
                        reason = Text(data, "message") ?? F("„{0}“ konnte die Sitzung nicht öffnen.", "“{0}” could not open the session.", _target.ServerName);
                        _ready.TrySetException(new ScreenException(reason));
                        goto ended;
                    case DeskOps.Denied:
                        var denied = Text(data, "reason") ?? DeskDeniedReasons.Declined;
                        _ready.TrySetException(new DeskDeniedException(denied, DeniedText(denied)));
                        reason = DeniedText(denied);
                        goto ended;
                }

                Handle(op, data, payload);
            }
        }
        catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or InvalidDataException or JsonException or ObjectDisposedException)
        {
            if (!_stop.IsCancellationRequested)
            {
                Log.Warning($"Desk session {_target.DeskId}: {exception.GetType().Name}: {exception.Message}");
                reason = F("Die Verbindung zu „{0}“ ist abgerissen.", "The connection to “{0}” was lost.", _target.ServerName);
            }
        }

    ended:
        EndUsb();
        EndLan();
        EndTexts();
        _transfer?.Done.TrySetException(new BusinessException(T("Die Sitzung ist beendet – die Dateien sind nicht angekommen.", "The session has ended – the files did not arrive.")));
        _ready.TrySetException(new ScreenException(reason ?? F("„{0}“ hat die Sitzung beendet.", "“{0}” ended the session.", _target.ServerName)));
        _ended.TrySetResult(reason);
    }

    private void Handle(string op, JsonObject data, ReadOnlyMemory<byte> payload)
    {
        switch (op)
        {
            case DeskOps.Auth:
                _ = AnswerAuthAsync(data);
                break;
            case DeskOps.Accepted:
                if (!AcceptMode(Text(data, "mode")))
                {
                    break;
                }

                // Step 13: an anonymous session says until when it runs (the host's yes + 15 minutes, never later than the relay's own limit).
                if (Text(data, "until") is { } until && DateTimeOffset.TryParse(until, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var end))
                {
                    Until = end;
                    _callbacks.LimitChanged?.Invoke(end);
                }

                SetPhase(DeskPhase.Opening);
                break;
            case DeskOps.Permanent:
                ApplyPermanent(data);
                break;
            case DeskOps.Text:
                TextCame(data);
                break;
            case DeskOps.TextState:
                TextAnswered(data);
                break;
            case DeskOps.Mode:
                ApplyMode(Text(data, "mode"), Text(data, "reason") ?? "");
                break;
            case "screen.ready":
                SizeFrame(data);

                SetPhase(DeskPhase.Open);
                _ready.TrySetResult();
                _callbacks.UsbChanged?.Invoke();
                Ready(data);
                StartLan();
                break;
            case "screen.monitor":
                SizeFrame(data);

                ApplyPicture(Text(data, "picture"));
                MonitorShown(data);
                break;
            case ScreenFrames.MonitorsEvent:
                MonitorsListed(data);
                break;
            case ScreenFrames.SelfEvent:
                Self(data[ScreenFrames.SelfView] is JsonValue self && self.TryGetValue<bool>(out var seen) && seen, data[ScreenFrames.ViewerMonitor] is JsonValue ? Number(data, ScreenFrames.ViewerMonitor) : null, data["monitor"] is JsonValue ? Number(data, "monitor") : null);
                break;
            case "screen.video":
                Video(data, payload);
                break;
            case ScreenTiles.Op:
                if (Tile(data, payload) is { } changed)
                {
                    Drew(changed.X, changed.Y, changed.Width, changed.Height);
                }

                Post("screen.ack", new JsonObject { ["seq"] = data["seq"]?.GetValue<long>() ?? 0 });
                break;
            case "screen.cursor":
                if (Text(data, "format") == "rgba")
                {
                    var (width, height) = (Number(data, "width"), Number(data, "height"));
                    if (width > 0 && height > 0 && payload.Length >= width * height * 4)
                    {
                        _host.Cursor(Number(data, "x"), Number(data, "y"), width, height, payload.Span[..(width * height * 4)]);
                    }
                }
                else if (Text(data, "format") is null or "png" && payload.Length > 0 && CursorPng.TryDecode(payload.Span, out var shapeWidth, out var shapeHeight, out var shape))
                {
                    // Mat.Agent (the desk host: agent, "Diesen PC freigeben", QuickDesk) sends the shape as a PNG without a format and the hotspot as x/y - as the browser's viewer takes it.
                    _host.Cursor(Number(data, "x"), Number(data, "y"), shapeWidth, shapeHeight, shape);
                }
                else
                {
                    // "default", no shape, or one that cannot be read: the plain arrow
                    _host.CursorDefault();
                }

                break;
            case "screen.pointer":
                _host.CursorHidden(data["visible"]?.GetValue<bool>() == false);
                Pointer(data);
                break;
            case "screen.status":
                _host.Status(Text(data, "state") ?? "", Text(data, "message"));
                break;
            case DeskLanOps.Offer:
                LanOffer(data);
                break;
            case DeskLanOps.State:
                LanState(data);
                break;
            case DeskSessionOps.Features:
                ApplyFeatures(data);
                ApplyUsbFeature(data);
                break;
            case DeskUsbOps.State:
            case DeskUsbOps.Data:
            case DeskUsbOps.Ack:
            case DeskUsbOps.Detach:
                HandleUsb(op, data, payload);
                break;
            case "screen.clip" when _capabilities.Clipboard:
            case "screen.clip.done" when _capabilities.Clipboard:
                _host.Event(op, data, payload);
                break;
            case "screen.audio" when _soundSent && _capabilities.Audio:
                if (Text(data, "codec") is null or "pcm")
                {
                    _host.Audio(payload.Span, SoundRate, SoundChannels);
                }

                break;
            case DeskSessionOps.FileDone:
            case DeskSessionOps.FileFailed:
                FinishTransfer(op, data);
                break;
        }
    }

    // The other computer says whether it wants the password. After a wrong one it asks again (AttemptsLeft); it never says anything
    // about the question to the person - that answer is desk.accepted or desk.denied.
    private async Task AnswerAuthAsync(JsonObject data)
    {
        try
        {
            var required = data["passwordRequired"]?.GetValue<bool>() == true;
            if (!required)
            {
                SetPhase(DeskPhase.WaitingForConfirmation);
                return;
            }

            var attemptsLeft = data["attemptsLeft"] is JsonValue left && left.TryGetValue<int>(out var number) ? number : (int?)null;
            var failed = _askedBefore;
            _askedBefore = true;
            SetPhase(DeskPhase.PasswordNeeded);
            var password = await _callbacks.AskPassword(new DeskPasswordPrompt(failed, attemptsLeft), _stop.Token);
            if (password is null)
            {
                _ready.TrySetCanceled();
                _ended.TrySetResult(null);
                return;
            }

            SetPhase(DeskPhase.WaitingForConfirmation);
            await SendAsync(DeskOps.Password, ToData(new DeskPassword(_session, password)));
        }
        catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException or JsonException)
        {
            _ready.TrySetCanceled();
        }
    }

    // ---- the mode: watching or steering ----

    // What goes into the hello: the mode that is wanted, when the server carries the modes (or may - it is not known); a server that lists none gets no mode and no change in its handshake.
    private string? HelloMode()
    {
        if (_serverFeatures is not null && !_serverFeatures.Contains(DeskApi.FeatureViewMode))
        {
            return null;
        }

        return _target.WantsView ? DeskModes.View : DeskModes.Control;
    }

    // desk.accepted: the mode that counts. A session that was asked for watching must NOT run as steering (a server or host that does not know the modes says nothing or "control"): it is refused, the
    // other computer is left alone. False: the session does not go on.
    private bool AcceptMode(string? mode)
    {
        if (_target.WantsView && mode != DeskModes.View)
        {
            _ready.TrySetException(new DeskDeniedException(DeskDeniedReasons.ViewUnsupported, DeskModeWords.HostCannotView));
            _ended.TrySetResult(DeskModeWords.HostCannotView);
            return false;
        }

        _mode = mode is null ? DeskModes.Control : DeskModes.Normalize(mode);
        _callbacks.ModeChanged?.Invoke(new DeskModeChange(_mode, DeskModeReasons.Start));
        return true;
    }

    /// <summary>
    /// "Dauerhaften Zugriff anbieten" (step 11 B): in the running, accepted session with a QuickDesk host the supporter offers permanent access (<c>desk.offerPermanent</c>). The server checks what it can know and the
    /// host's person decides in a dialog of their own; how it goes comes back as <see cref="DeskScreenCallbacks.PermanentChanged"/> (<c>desk.permanent</c>). False: the session is not open (nothing was sent).
    /// </summary>
    public bool OfferPermanent()
    {
        // never from an anonymous session (step 13: the server and the host refuse it as well)
        if (Phase != DeskPhase.Open || _target.Anonymous)
        {
            return false;
        }

        Post(DeskOps.OfferPermanent, ToData(new DeskOfferPermanent(_session)));
        return true;
    }

    // desk.permanent: where the offer is (asked, granted, registered, done, declined, timeout, failed, refused).
    private void ApplyPermanent(JsonObject data)
    {
        var state = Text(data, "state");
        if (string.IsNullOrEmpty(state))
        {
            return;
        }

        _callbacks.PermanentChanged?.Invoke(new DeskPermanentState(_session, state, Text(data, "reason"), Text(data, "deskId")));
    }

    // desk.mode: the session's mode changed or a request was answered. An answer that is not a change ("declined": still view) is reported all the same, so the page can say it.
    private void ApplyMode(string? mode, string reason)
    {
        var next = DeskModes.Normalize(mode);
        _mode = next;
        var change = new DeskModeChange(next, reason);
        _hostViewOnlyLearned |= DeskHosts.ShowsViewOnly(change);
        _callbacks.ModeChanged?.Invoke(change);
        _callbacks.UsbChanged?.Invoke();
    }

    /// <summary>
    /// "Steuerung anfordern": the session watches and asks to steer now (<c>desk.requestControl</c>). The person at the other computer is asked again; the answer comes as <c>desk.mode</c>
    /// (<see cref="DeskModeChange"/>: granted, declined, timeout, unsupported, notallowed). False: the session does not watch (or is not open), nothing was sent.
    /// </summary>
    public bool RequestControl()
    {
        // step 17: a host that can only be watched is never asked (the server would answer "unsupported" itself)
        if (!IsViewOnly || Phase != DeskPhase.Open || !DeskHosts.CanRequestControl(HostViewOnly))
        {
            return false;
        }

        Post(DeskOps.RequestControl, ToData(new DeskControlRequest(_session)));
        return true;
    }

    // ---- what the other computer allows besides the picture ----

    /// <summary>The sound of the other computer on the wire: 16-bit PCM, 48 kHz, stereo (Mat.Agent's streamer).</summary>
    private const int SoundRate = 48000;
    private const int SoundChannels = 2;

    // What the server says it carries (/app/api/desk/info). A server that cannot be asked, or lists nothing, is believed to carry it: the other
    // computer's own word (desk.features) is what counts, the server only takes things away.
    private async Task<IReadOnlyList<string>?> ServerFeaturesAsync(CancellationToken cancellationToken)
    {
        try
        {
            var account = DeskServers.Find(_target.ServerId);
            if (account is null)
            {
                return null;
            }

            var check = await DeskServers.CheckAsync(account.ServerUrl, cancellationToken);
            return check.Info?.Features is { Count: > 0 } features ? features : null;
        }
        catch (Exception exception) when (exception is BusinessException or HttpRequestException)
        {
            return null;
        }
    }

    private bool ServerCarries(string feature) => _serverFeatures is null || _serverFeatures.Contains(feature);

    /// <summary>The server LISTS this feature in its info (unlike <see cref="ServerCarries"/>, an unknown answer is no): for what only a server that says so can do (<c>quickdesk-unattended</c>).</summary>
    public bool ServerLists(string feature) => _serverFeatures?.Contains(feature) == true;

    // The other computer says what it allows (when the picture opens, and whenever its person switches something).
    private void ApplyFeatures(JsonObject data)
    {
        DeskSessionFeatures? features;
        try
        {
            features = data.Deserialize<DeskSessionFeatures>(DeskApi.Json);
        }
        catch (JsonException)
        {
            return;
        }

        if (features is null)
        {
            return;
        }

        var capabilities = new DeskCapabilities(
            features.Clipboard && ServerCarries(DeskApi.FeatureClipboard),
            features.Files && ServerCarries(DeskApi.FeatureFiles),
            features.Audio && ServerCarries(DeskApi.FeatureAudio),
            Math.Max(0, features.MaxFileBytes),
            Math.Max(0, features.MaxFiles),
            // an unknown answer of the server is no: an older one passes the host's word on, but no text
            features.Text && !_target.Anonymous && ServerLists(DeskApi.FeatureText));
        if (capabilities == _capabilities)
        {
            return;
        }

        _capabilities = capabilities;
        if (!capabilities.Files)
        {
            // Switched off at the other computer: what is being sent stops now (it has dropped what arrived), instead of going on for nothing.
            _transfer?.Done.TrySetException(new BusinessException(FileRefusalText(DeskFileRefusals.Off, null)));
        }

        if (!capabilities.Audio)
        {
            // The other computer stopped the sound (or never had it): what was asked for is over; the wish stays for when it is allowed again.
            _soundSent = false;
        }

        _callbacks.CapabilitiesChanged?.Invoke(capabilities);
        SendSoundWish();
    }

    private void FinishTransfer(string op, JsonObject data)
    {
        if (_transfer is not { } transfer || Text(data, "id") != transfer.Id)
        {
            return;
        }

        if (op == DeskSessionOps.FileDone)
        {
            var names = data["files"] is JsonArray files ? files.OfType<JsonObject>().Select(file => Text(file, "name") ?? "").Where(name => name.Length > 0).ToList() : [];
            transfer.Done.TrySetResult(names);
            return;
        }

        transfer.Done.TrySetException(new BusinessException(FileRefusalText(Text(data, "reason"), Text(data, "message"))));
    }

    private sealed class PendingTransfer(string id, int fileCount)
    {
        public string Id { get; } = id;

        public int FileCount { get; } = fileCount;

        public bool EndSent { get; set; }

        public TaskCompletionSource<IReadOnlyList<string>> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private void SetPhase(DeskPhase phase)
    {
        Phase = phase;
        _callbacks.PhaseChanged?.Invoke(phase);
    }

    // A piece of the screen into the picture; returns where it went.
    private (int X, int Y, int Width, int Height)? Tile(JsonObject data, ReadOnlyMemory<byte> payload)
    {
        if (Text(data, "format") != ScreenTiles.Format)
        {
            return null;
        }

        var (x, y, width, height) = (Number(data, "x"), Number(data, "y"), Number(data, "width"), Number(data, "height"));
        var (screenWidth, screenHeight) = (Number(data, "screenWidth"), Number(data, "screenHeight"));
        lock (_frameGate)
        {
            if (screenWidth != _width || screenHeight != _height)
            {
                Allocate(screenWidth, screenHeight);
            }

            if (_pixels is null || width <= 0 || height <= 0 || x < 0 || y < 0 || x + width > _width || y + height > _height)
            {
                return null;
            }

            byte[] rows;
            try
            {
                rows = ScreenTiles.Unpack(payload.Span, width, height);
            }
            catch (InvalidDataException exception)
            {
                Log.Warning($"Desk session {_target.DeskId}: a tile was dropped: {exception.Message}");
                return null;
            }

            var row = width * 4;
            for (var line = 0; line < height; line++)
            {
                rows.AsSpan(line * row, row).CopyTo(_pixels.AsSpan((y + line) * _width * 4 + x * 4, row));
            }
        }

        return (x, y, width, height);
    }

    // The other computer says which picture it makes. Asked for H.264 and told tiles: it has no encoder - the decoder is not needed.
    private void ApplyPicture(string? made)
    {
        if (made is not (DeskApi.PictureTiles or DeskApi.PictureH264 or DeskApi.PicturePyrowave) || made == _picture)
        {
            return;
        }

        // Step 15: PyroWave on the direct connection, and back from it - the H.264 decoder stays for the way back.
        if (made == DeskApi.PicturePyrowave || _picture == DeskApi.PicturePyrowave)
        {
            _picture = made == DeskApi.PictureH264 && _decoder is null ? DeskApi.PictureTiles : made;
            return;
        }

        if (made == DeskApi.PictureTiles)
        {
            _pictureNote ??= T("der andere PC hat keinen H.264-Encoder", "the other PC has no H.264 encoder");
            LeaveH264();
        }

        _picture = made;
    }

    private void LeaveH264()
    {
        var decoder = Interlocked.Exchange(ref _decoder, null);
        decoder?.Dispose();
        _picture = DeskApi.PictureTiles;
    }

    // A picture of the video: decoded, put into the frame, acknowledged (also when it failed - the other computer waits for that).
    private void Video(JsonObject data, ReadOnlyMemory<byte> payload)
    {
        var sequence = data["seq"]?.GetValue<long>() ?? 0;
        if (_decoder is { } decoder)
        {
            switch (decoder.Decode(payload.Span, _decoded))
            {
                case H264Result.Picture:
                    _decodeFailures = 0;
                    _picture = DeskApi.PictureH264;
                    var (width, height) = Place(_decoded);
                    if (width > 0)
                    {
                        Drew(0, 0, width, height);
                    }

                    break;
                case H264Result.Failed:
                    DecodeFailed();
                    break;
            }
        }

        Post("screen.ack", new JsonObject { ["seq"] = sequence });
    }

    // The decoded picture into the frame the session draws and steers: the size of the other computer's screen (the mouse moves in it); a video
    // the host made smaller (it halves a screen wider than 2560) is stretched to it.
    private (int Width, int Height) Place(BgrxPicture decoded)
    {
        lock (_frameGate)
        {
            if (_pixels is null || _wholeDesktop is not null)
            {
                Allocate(decoded.Width, decoded.Height);
            }

            if (_pixels is null)
            {
                return (0, 0);
            }

            if (decoded.Width == _width && decoded.Height == _height)
            {
                Buffer.BlockCopy(decoded.Pixels, 0, _pixels, 0, _pixels.Length);
            }
            else
            {
                Stretch(decoded, _pixels, _width, _height);
            }

            return (_width, _height);
        }
    }

    private static void Stretch(BgrxPicture from, byte[] to, int width, int height)
    {
        var source = MemoryMarshal.Cast<byte, uint>(from.Pixels.AsSpan());
        var target = MemoryMarshal.Cast<byte, uint>(to.AsSpan());
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice((int)((long)y * from.Height / height) * from.Width, from.Width);
            var line = target.Slice(y * width, width);
            for (var x = 0; x < width; x++)
            {
                line[x] = row[(int)((long)x * from.Width / width)];
            }
        }
    }

    // The picture could not be decoded (it does not start at a key frame, a reference is missing): a key frame is asked for, at most twice a
    // second; when it goes on, the session goes back to tiles for good.
    private void DecodeFailed()
    {
        _decodeFailures++;
        if (_decodeFailures >= DecodeFailuresBeforeTiles)
        {
            Log.Warning($"Desk session {_target.DeskId}: {_decodeFailures} pictures in a row could not be decoded - back to tiles.");
            _pictureNote = T("das H.264-Bild ließ sich nicht dekodieren", "the H.264 picture could not be decoded");
            LeaveH264();
            Post("screen.config", new JsonObject { ["picture"] = DeskApi.PictureTiles });
            return;
        }

        var now = Environment.TickCount64;
        if (now - _lastKeyRequest >= 500)
        {
            _lastKeyRequest = now;
            Post("screen.key", []);
        }
    }

    // screen.ready, screen.monitor: the frame has the size of the monitor shown (the mouse moves in it); with all monitors that of the video the other computer says it makes of them.
    private void SizeFrame(JsonObject data)
    {
        var (width, height) = (Number(data, "width"), Number(data, "height"));
        lock (_frameGate)
        {
            _wholeDesktop = data["monitor"] is JsonValue && Number(data, "monitor") == ScreenFrames.AllMonitors && width > 0 && height > 0 ? (width, height) : null;
            if (_wholeDesktop is not null && Number(data, "videoWidth") is > 0 and var videoWidth && Number(data, "videoHeight") is > 0 and var videoHeight)
            {
                (width, height) = (videoWidth, videoHeight);
            }

            Allocate(width, height);
        }
    }

    // A point the other computer says in its picture, in the frame here: another one only where all monitors arrive smaller than they are.
    private (int X, int Y) InPicture(int x, int y)
    {
        lock (_frameGate)
        {
            return _wholeDesktop is { } whole && _pixels is not null ? ((int)((long)x * _width / whole.Width), (int)((long)y * _height / whole.Height)) : (x, y);
        }
    }

    private void Allocate(int width, int height)
    {
        if (width <= 0 || height <= 0 || width > 8192 || height > 8192 || (width == _width && height == _height && _pixels is not null))
        {
            return;
        }

        _pixels = new byte[width * height * 4];
        _width = width;
        _height = height;
    }

    private void Post(string op, JsonObject data, ReadOnlyMemory<byte> payload = default) => _ = SendAsync(op, data, payload);

    private async Task SendAsync(string op, JsonObject data, ReadOnlyMemory<byte> payload = default)
    {
        if (SendDirect(op, data, payload))
        {
            return;
        }

        if (_socket is not { State: WebSocketState.Open } socket)
        {
            return;
        }

        var message = DeskWire.Encode(op, data, payload.Span);
        try
        {
            await _sending.WaitAsync(_stop.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            await socket.SendAsync(message, WebSocketMessageType.Binary, endOfMessage: true, _stop.Token);
        }
        catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            _sending.Release();
        }
    }

    private static async Task<ReadOnlyMemory<byte>?> ReceiveAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            message.Write(buffer, 0, result.Count);
            if (message.Length > MaxMessageBytes)
            {
                throw new InvalidDataException("Message too large.");
            }

            if (result.EndOfMessage)
            {
                return message.GetBuffer().AsMemory(0, (int)message.Length);
            }
        }
    }

    private static JsonObject ToData<T>(T message) => JsonSerializer.SerializeToNode(message, DeskApi.Json)!.AsObject();

    private string RefusalText(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized => F("Dieser Computer ist bei „{0}“ nicht mehr angemeldet – bitte neu anmelden (Einstellungen › Server).",
            "This computer is no longer signed in to “{0}” – please sign in again (Settings › Server).", _target.ServerName),
        HttpStatusCode.Forbidden => F("Du darfst den PC {0} auf „{1}“ nicht steuern.", "You may not control the PC {0} on “{1}”.", _target.FormattedId, _target.ServerName),
        HttpStatusCode.NotFound => F("Die ID {0} gibt es auf „{1}“ nicht (mehr). Ist der andere PC noch mit dem Server verbunden?",
            "The ID {0} does not exist (any more) on “{1}”. Is the other PC still connected to the server?", _target.FormattedId, _target.ServerName),
        HttpStatusCode.BadGateway => F("„{0}“ erreicht den PC {1} gerade nicht.", "“{0}” cannot reach the PC {1} right now.", _target.ServerName, _target.FormattedId),
        HttpStatusCode.TooManyRequests => F("„{0}“ nimmt gerade keine weitere Verbindung an – bitte gleich noch einmal.", "“{0}” is not accepting another connection right now – please try again shortly.", _target.ServerName),
        0 => F("„{0}“ ist nicht erreichbar.", "“{0}” cannot be reached.", _target.ServerName),
        _ => F("„{0}“ hat die Verbindung abgelehnt ({1}).", "“{0}” refused the connection ({1}).", _target.ServerName, (int)status),
    };

    /// <summary>What a reason of <see cref="DeskDeniedReasons"/> means for the user.</summary>
    public static string DeniedText(string reason) => reason switch
    {
        DeskDeniedReasons.Password => T("Das Kennwort war falsch. Nach drei Fehlversuchen sperrt der andere PC für 30 Sekunden.", "The password was wrong. After three failed attempts the other PC locks for 30 seconds."),
        DeskDeniedReasons.Declined => T("Der Zugriff wurde am anderen PC abgelehnt.", "Access was declined on the other PC."),
        DeskDeniedReasons.Busy => T("Dieser PC wird gerade von jemand anderem gesteuert.", "This PC is being controlled by someone else right now."),
        DeskDeniedReasons.Gone => T("Der andere PC ist nicht mehr mit dem Server verbunden.", "The other PC is no longer connected to the server."),
        DeskDeniedReasons.Timeout => T("Am anderen PC hat niemand geantwortet.", "Nobody answered on the other PC."),
        DeskDeniedReasons.ViewUnsupported => DeskModeWords.HostCannotView,
        _ => T("Der Zugriff wurde abgelehnt.", "Access was declined."),
    };

    private static int Number(JsonObject data, string name) =>
        data[name] is JsonValue value && value.TryGetValue<double>(out var number) && double.IsFinite(number) ? (int)Math.Clamp(number, int.MinValue, int.MaxValue) : 0;

    private static string? Text(JsonObject data, string name) =>
        data[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}

/// <summary>
/// What a session may do besides the picture: what the other computer allows (it said so) and the server carries. <c>Clipboard</c>: text and pictures
/// both ways; <c>Files</c>: this computer may send files to the Downloads folder of the other one (at most <c>MaxFiles</c>, <c>MaxFileBytes</c> each);
/// <c>Audio</c>: the other computer's sound; <c>Text</c>: a text for the person there and back (step 17 C, a phone).
/// </summary>
public sealed record DeskCapabilities(bool Clipboard, bool Files, bool Audio, long MaxFileBytes, int MaxFiles, bool Text = false)
{
    /// <summary>Nothing - until the other computer says.</summary>
    public static readonly DeskCapabilities None = new(false, false, false, 0, 0);
}

/// <summary>How far a transfer of files is: the file (<c>Index</c> of <c>Count</c>) and its bytes.</summary>
public sealed record DeskTransferProgress(int Index, int Count, string Name, long Sent, long Total);

/// <summary>The screen wire of the server (Matgate's AgentWire): a 4-byte header length, a JSON header (kind, op, data), the payload.</summary>
internal static class DeskWire
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static byte[] Encode(string op, JsonObject data, ReadOnlySpan<byte> payload = default, string kind = "evt")
    {
        var header = JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["kind"] = kind, ["op"] = op, ["data"] = data }, Json);
        var message = new byte[4 + header.Length + payload.Length];
        BinaryPrimitives.WriteInt32BigEndian(message, header.Length);
        header.CopyTo(message, 4);
        payload.CopyTo(message.AsSpan(4 + header.Length));
        return message;
    }

    public static (string Op, JsonObject Data, ReadOnlyMemory<byte> Payload) Decode(ReadOnlyMemory<byte> message)
    {
        if (message.Length < 4)
        {
            throw new InvalidDataException("Message too short.");
        }

        var headerLength = BinaryPrimitives.ReadInt32BigEndian(message.Span);
        if (headerLength < 2 || headerLength > message.Length - 4)
        {
            throw new InvalidDataException("Invalid header length.");
        }

        var header = JsonNode.Parse(message.Span.Slice(4, headerLength)) as JsonObject ?? throw new InvalidDataException("No header.");
        var data = header["data"] as JsonObject ?? [];
        header.Remove("data");
        return (header["op"]?.GetValue<string>() ?? "", data, message[(4 + headerLength)..]);
    }
}

/// <summary>The mode of a session at some moment and why (<see cref="DeskModeReasons"/>: start, granted, revoked, declined, timeout, unsupported, notallowed).</summary>
public sealed record DeskModeChange(string Mode, string Reason)
{
    public bool IsView => Mode == DeskModes.View;
}

/// <summary>What the viewer says about the modes, in the words of the user (German and English).</summary>
public static class DeskModeWords
{
    public static string HostCannotView => T("Dieser PC kann „Nur ansehen“ nicht (sein Programm ist zu alt, um den Modus zu halten). Sie können ihn nur steuern – oder die Person dort bitten, das Programm zu erneuern.",
        "This PC cannot do “View only” (its program is too old to keep the mode). You can only control it – or ask the person there to update the program.");

    public static string NoFilesWhileViewing => T("Im Modus „Nur ansehen“ lassen sich keine Dateien senden.", "Files cannot be sent in “View only” mode.");

    public static string ServerHasNoViewMode(string server) =>
        F("„{0}“ kennt „Nur ansehen“ nicht (der Server ist zu alt). Verbinden Sie stattdessen mit „Steuern“ oder erneuern Sie den Server.",
            "“{0}” does not know “View only” (the server is too old). Connect with “Control” instead or update the server.", server);

    /// <summary>"Sie sehen X" / "Sie steuern X" - the direction of a session that goes out from this computer.</summary>
    public static string Outgoing(string mode, string name) => mode == DeskModes.View ? F("Sie sehen {0}", "You are viewing {0}", name) : F("Sie steuern {0}", "You are controlling {0}", name);

    /// <summary>The badge: "Nur ansehen" or "Steuern".</summary>
    public static string Badge(string mode) => mode == DeskModes.View ? T("Nur ansehen", "View only") : T("Steuern", "Control");

    /// <summary>What to tell the user about an answer or a change of mode (null: nothing to say, the badge says it).</summary>
    public static string? Message(DeskModeChange change, string name) => change.Reason switch
    {
        DeskModeReasons.Granted => F("{0} hat die Steuerung erlaubt – Sie steuern jetzt.", "{0} allowed control – you are controlling now.", name),
        DeskModeReasons.Revoked => F("{0} hat die Steuerung zurückgenommen – Sie sehen nur noch zu. Die Verbindung bleibt.", "{0} took control back – you are only watching now. The connection stays.", name),
        DeskModeReasons.Declined => F("{0} hat die Steuerung abgelehnt. Sie sehen weiter zu.", "{0} declined control. You keep watching.", name),
        DeskModeReasons.Timeout => F("{0} hat nicht rechtzeitig geantwortet. Sie sehen weiter zu – Sie können es noch einmal versuchen.", "{0} did not answer in time. You keep watching – you can try again.", name),
        // step 17: the server answers so for a host that can only be watched (QuickDesk on an iPhone or iPad) - a plain sentence, not an error
        DeskModeReasons.Unsupported => DeskHosts.OnlyView,
        DeskModeReasons.NotAllowed => T("Sie dürfen diesen PC nur ansehen, nicht steuern.", "You may only view this PC, not control it."),
        _ => null,
    };
}

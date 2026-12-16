using System.Text.Json;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent;
using Matgate.Agent.Desk;
using Matgate.Display.Video;
using MatDesk.Core.Infrastructure;

namespace MatDesk.Core.Business;

/// <summary>
/// Step 15 (docs/thixdesk-plan.md in Matgate): PyroWave over a direct connection in the local network. When the computer's settings ask for the picture "pyrowave"
/// (<see cref="DeskScreenOptions.Picture"/>), the session opens as before (H.264 or tiles over the server) and, once the picture runs, asks the host for the direct
/// connection (<c>screen.lan.request</c>): this computer listens (a port for this session, a certificate made now, a token) and dials what the host offers. When one
/// of the two stands, the host sends its pictures as PyroWave on it - and only there -, and this computer sends its acknowledgements, key requests and input on it
/// (<see cref="DeskLanOps.DirectFromViewer"/>); everything else stays on the server. When it ends, the host goes back to H.264/tiles over the server by itself.
/// </summary>
public sealed partial class DeskScreen
{
    /// <summary>How long the session waits for the host's offer (an older host never answers).</summary>
    internal static TimeSpan LanOfferWait { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>The listener of this computer for one session (tests: one on 127.0.0.1, or none).</summary>
    internal static Func<DeskLanListener?> OpenLanListener { get; set; } = () => DeskLanListener.Open();

    /// <summary>Whether PyroWave runs here (tests: without a graphics card).</summary>
    internal static Func<string?> PyrowaveProblem { get; set; } = () =>
        Pyrowave.HasBuild ? Pyrowave.UnavailableReason : T("auf einem Mac mit Intel-Prozessor gibt es PyroWave nicht", "PyroWave is not available on a Mac with an Intel processor");

    private readonly BgrxPicture _waved = new();
    private readonly object _lanGate = new();
    private DeskLanListener? _lanListener;
    private DeskLanConnection? _lan;
    private PyrowaveDecoder? _wave;
    private string? _lanNote;
    private int _lanAsked;
    private long _lanReceived;

    /// <summary>The settings of this computer asked for PyroWave in the local network.</summary>
    public bool WantsLan => _pictureWish == DeskApi.PicturePyrowave;

    /// <summary>The pictures come directly (the direct connection stands and the host said so).</summary>
    public bool IsDirect => _lan is { IsOpen: true } && _picture == DeskApi.PicturePyrowave;

    /// <summary>Where the direct connection goes (the other computer's address), null without one.</summary>
    public string? DirectPeer => _lan is { IsOpen: true } lan ? lan.Remote : null;

    /// <summary>Why the session has no direct connection although it was asked for, in words; null when it stands, is not wanted, or is being set up.</summary>
    public string? LanNote => _lanNote;

    /// <summary>Bytes of the direct connection.</summary>
    public long BytesDirect => Interlocked.Read(ref _lanReceived);

    // After screen.ready: ask for the direct connection when the settings want it and the server carries it (an anonymous session never).
    private void StartLan()
    {
        if (!WantsLan || Interlocked.Exchange(ref _lanAsked, 1) == 1)
        {
            return;
        }

        if (_target.Anonymous)
        {
            _lanNote = DeskLanWords.Reason(DeskLanReasons.Anonymous);
            return;
        }

        if (!ServerLists(DeskApi.FeatureLan))
        {
            _lanNote = DeskLanWords.ServerWithout;
            return;
        }

        _ = Task.Run(RequestLanAsync);
    }

    private async Task RequestLanAsync()
    {
        try
        {
            if (PyrowaveProblem() is { } problem)
            {
                _lanNote = DeskLanWords.NotHere(problem);
                return;
            }

            var listener = OpenLanListener();
            lock (_lanGate)
            {
                _lanListener = listener;
            }

            _lanNote = DeskLanWords.Connecting;
            await SendAsync(DeskLanOps.Request, ToData(new DeskLanRequest(_session, listener?.Endpoint, _quality)));
            await Task.Delay(LanOfferWait, _stop.Token);
            if (_lan is null && _lanNote == DeskLanWords.Connecting)
            {
                // No offer, no state: a host before step 15.
                _lanNote = DeskLanWords.HostWithout;
                CloseLanListener();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Warning($"Desk session {_target.DeskId}: the direct connection did not start - {exception.Message}");
            _lanNote = DeskLanWords.Reason(DeskLanReasons.Lost);
        }
    }

    // screen.lan.offer: where the host listens (or nothing: it dials this computer). Both at once; the first that stands wins.
    private void LanOffer(JsonObject data)
    {
        DeskLanOffer? offer;
        try
        {
            offer = data.Deserialize<DeskLanOffer>(DeskApi.Json);
        }
        catch (JsonException)
        {
            return;
        }

        if (offer is null || offer.Session != _session || _lan is not null)
        {
            return;
        }

        var theirs = offer.Listen is { } endpoint && endpoint.Problem() is null ? endpoint : null;
        _ = Task.Run(async () =>
        {
            DeskLanListener? mine;
            lock (_lanGate)
            {
                mine = _lanListener;
            }

            var connection = await DeskLan.ConnectAsync(mine, theirs, _session, _stop.Token);
            CloseLanListener();
            if (connection is null)
            {
                // The host says it too (unavailable / unreachable); this line counts until then.
                _lanNote ??= DeskLanWords.Reason(DeskLanReasons.Unreachable);
                return;
            }

            lock (_lanGate)
            {
                if (_stop.IsCancellationRequested || _lan is not null)
                {
                    connection.Dispose();
                    return;
                }

                _lan = connection;
            }

            Log.Info($"Desk session {_target.DeskId}: direct connection with {connection.Remote}");
            await ReceiveLanAsync(connection);
        });
    }

    // screen.lan.state: connecting / direct / ended / unavailable.
    private void LanState(JsonObject data)
    {
        var state = Text(data, "state");
        var reason = Text(data, "reason");
        switch (state)
        {
            case DeskLanStates.Direct:
                _lanNote = null;
                break;
            case DeskLanStates.Ended or DeskLanStates.Unavailable:
                _lanNote = DeskLanWords.Reason(reason);
                CloseLanListener();
                CloseLan();
                break;
        }
    }

    // The pictures on the direct connection.
    private async Task ReceiveLanAsync(DeskLanConnection connection)
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var frame = await connection.ReceiveAsync(_stop.Token);
                if (frame is null)
                {
                    break;
                }

                Interlocked.Add(ref _lanReceived, frame.Payload.Length + 64);
                if (frame.Op == "screen.video" && frame.Text("picture") == DeskApi.PicturePyrowave && frame.Data is { } data)
                {
                    WaveVideo(data, frame.Payload);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or JsonException or OperationCanceledException or ObjectDisposedException)
        {
        }

        if (!_stop.IsCancellationRequested && ReferenceEquals(_lan, connection))
        {
            _lanNote = DeskLanWords.Reason(DeskLanReasons.Lost);
        }

        CloseLan();
    }

    // One picture of PyroWave: decoded, put into the frame, acknowledged on the direct connection.
    private void WaveVideo(JsonObject data, ReadOnlyMemory<byte> payload)
    {
        var sequence = data["seq"] is JsonValue value && value.TryGetValue<long>(out var number) ? number : 0;
        var (width, height) = (Number(data, "width"), Number(data, "height"));
        if (width > 0 && height > 0 && width % 2 == 0 && height % 2 == 0 && width <= 8192 && height <= 8192)
        {
            try
            {
                if (_wave is not { } wave || wave.Width != width || wave.Height != height)
                {
                    _wave?.Dispose();
                    _wave = wave = new PyrowaveDecoder(width, height);
                }

                if (wave.Decode(payload.Span, _waved))
                {
                    _picture = DeskApi.PicturePyrowave;
                    var (placedWidth, placedHeight) = Place(_waved);
                    if (placedWidth > 0)
                    {
                        _host.Dirty(0, 0, placedWidth, placedHeight);
                    }
                }
            }
            catch (InvalidOperationException exception)
            {
                Log.Warning($"Desk session {_target.DeskId}: PyroWave - {exception.Message}");
            }
        }

        Post("screen.ack", new JsonObject { ["seq"] = sequence });
    }

    // What goes on the direct connection while it stands (acknowledgements, key requests, input); false = the server's way.
    private bool SendDirect(string op, JsonObject data, ReadOnlyMemory<byte> payload)
    {
        if (!DeskLanOps.DirectFromViewer(op) || _lan is not { IsOpen: true } lan)
        {
            return false;
        }

        var frame = new AgentFrame { Kind = "evt", Op = op, Data = (JsonObject)data.DeepClone(), Payload = payload };
        frame.Data["session"] = _session;
        _ = SendLanAsync(lan, frame);
        return true;
    }

    private async Task SendLanAsync(DeskLanConnection lan, AgentFrame frame)
    {
        try
        {
            await lan.SendAsync(frame, _stop.Token);
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or OperationCanceledException or InvalidDataException or NotSupportedException)
        {
            CloseLan();
        }
    }

    private void CloseLan()
    {
        DeskLanConnection? lan;
        lock (_lanGate)
        {
            lan = _lan;
            _lan = null;
        }

        lan?.Dispose();
    }

    private void CloseLanListener()
    {
        DeskLanListener? listener;
        lock (_lanGate)
        {
            listener = _lanListener;
            _lanListener = null;
        }

        listener?.Dispose();
    }

    private void EndLan()
    {
        CloseLanListener();
        CloseLan();
        Interlocked.Exchange(ref _wave, null)?.Dispose();
    }
}

/// <summary>The words of the direct connection (step 15).</summary>
public static class DeskLanWords
{
    public static string Connecting => T("Direktverbindung im LAN wird aufgebaut …", "Setting up the direct connection in the local network …");

    public static string ServerWithout => T("der Server kennt die Direktverbindung im LAN nicht", "the server does not know the direct connection in the local network");

    public static string HostWithout => T("das Programm am anderen PC kennt die Direktverbindung im LAN nicht", "the program on the other PC does not know the direct connection in the local network");

    public static string NotHere(string problem) => F("PyroWave läuft auf diesem PC nicht ({0})", "PyroWave does not run on this PC ({0})", problem);

    public static string Reason(string? reason) => reason switch
    {
        DeskLanReasons.Codec => T("PyroWave läuft am anderen PC nicht (keine passende Grafikkarte)", "PyroWave does not run on the other PC (no suitable graphics card)"),
        DeskLanReasons.Platform => T("das System des anderen PCs kann PyroWave noch nicht", "the other PC’s system cannot do PyroWave yet"),
        DeskLanReasons.NoAddress => T("kein gemeinsames lokales Netz gefunden", "no shared local network found"),
        DeskLanReasons.Unreachable => T("die PCs erreichen sich im lokalen Netz nicht (anderes Netz oder eine Firewall)", "the PCs cannot reach each other in the local network (another network or a firewall)"),
        DeskLanReasons.Anonymous => T("nicht in anonymen Sitzungen", "not in anonymous sessions"),
        DeskLanReasons.Off => T("am anderen PC ausgeschaltet", "switched off on the other PC"),
        DeskLanReasons.Viewer => T("beendet", "ended"),
        DeskLanReasons.Busy => T("am anderen PC läuft schon eine Direktverbindung", "a direct connection is already running on the other PC"),
        DeskLanReasons.Lost => T("die Direktverbindung ist abgerissen", "the direct connection was lost"),
        _ => T("die Direktverbindung kam nicht zustande", "the direct connection could not be made"),
    };
}

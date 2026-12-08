using System.Buffers.Binary;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using Matgate.Display;
using ThixDesk.Core.Infrastructure;
using ThixDesk.Core.Models;

namespace ThixDesk.Core.Business;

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
}

/// <summary>
/// A computer shown through a desk server (Desk-API v1): <c>/app/api/desk/&lt;id&gt;/screen</c>, the screen wire of Matgate (frames of a 4-byte
/// header length, a JSON header and a payload). It is an <see cref="IScreenBackend"/> like the engine's own RDP and VNC clients, so the
/// session window does not know the difference. <see cref="ConnectAsync"/> runs the handshake with the other computer - <c>desk.hello</c>,
/// its <c>desk.auth</c>, the user's <c>desk.password</c>, then the question at that computer - and returns when the picture opens; a refusal
/// is a <see cref="DeskDeniedException"/>. The picture is "tiles" (<see cref="ScreenTiles"/>: rectangles that changed, BGRX in zlib),
/// each acknowledged, which paces the other computer. Mouse and keys go as <c>screen.input</c> in the engine's own form.
/// </summary>
public sealed class DeskScreen : IScreenBackend, IScreenMeter
{
    /// <summary>The largest message accepted: a whole 4096 x 2304 screen that did not compress at all.</summary>
    private const int MaxMessageBytes = 48 * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Uri _uri;
    private readonly string _token;
    private readonly DeskTarget _target;
    private readonly string _session;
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
    private bool _askedBefore;

    private DeskScreen(Uri uri, string token, DeskTarget target, string session, IScreenHost host, DeskScreenCallbacks callbacks)
    {
        _uri = uri;
        _token = token;
        _target = target;
        _session = session;
        _host = host;
        _callbacks = callbacks;
    }

    /// <summary>The session with a computer on a server this computer is signed in to, sized for the window (ignored by the "tiles" picture).</summary>
    public static DeskScreen For(DeskTarget target, int fitWidth, int fitHeight, IScreenHost host, DeskScreenCallbacks callbacks)
    {
        var (account, token) = DeskServers.RequireSignedIn(target.ServerId);
        var session = "d" + Guid.NewGuid().ToString("N");
        var uri = ScreenUri(account.ServerUrl, target.DeskId, session, fitWidth, fitHeight);
        return new DeskScreen(uri, token, target, session, host, callbacks);
    }

    internal static Uri ScreenUri(string serverUrl, string deskId, string session, int fitWidth, int fitHeight) =>
        ServerSocket.WebSocketAddress(serverUrl, DeskApi.ScreenPath(deskId),
            $"session={Uri.EscapeDataString(session)}&picture={DeskApi.PictureTiles}&fitWidth={Math.Max(0, fitWidth)}&fitHeight={Math.Max(0, fitHeight)}");

    /// <summary>Where the session is on its way to the picture.</summary>
    public DeskPhase Phase { get; private set; } = DeskPhase.Connecting;

    /// <summary>Bytes of the server's messages (the picture comes compressed).</summary>
    public long BytesReceived => Interlocked.Read(ref _received);

    /// <summary>The round trip to the server; the way on to the other computer is the server's.</summary>
    public TimeSpan? RoundTrip => ServerSocket.RoundTripOf(_socket);

    public string Name => _target.Title;

    public bool ClipImages => false;

    public bool ClipFiles => false;

    public bool Sound => false;

    public int ColorDepth => 0;

    public bool QualityColours => false;

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        SetPhase(DeskPhase.Connecting);
        try
        {
            _socket = await ServerSocket.ConnectAsync(_uri, _token, cancellationToken);
        }
        catch (ServerSocketException exception)
        {
            if (exception.Status == HttpStatusCode.Unauthorized)
            {
                DeskServers.MarkSignedOut(_target.ServerId);
            }

            throw new BusinessException(RefusalText(exception.Status));
        }

        _reading = Task.Run(ReadAsync, CancellationToken.None);
        SetPhase(DeskPhase.Greeting);
        await SendAsync(DeskOps.Hello, ToData(new DeskHello(_session)));
        using var registration = cancellationToken.Register(() => _ready.TrySetCanceled(cancellationToken));
        await _ready.Task;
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

    public void Input(JsonObject data) => Post("screen.input", data);

    public void Resize(int width, int height)
    {
        // The "tiles" picture is the other computer's screen as it is.
    }

    public void Clip(string op, JsonObject data, ReadOnlyMemory<byte> payload)
    {
        // The clipboard of a desk session comes with a later version of ThixDesk (docs/thixdesk-plan.md, step 9).
    }

    public Task<ClipPiece> ClipReadAsync(string token, int index, long offset, CancellationToken cancellationToken) =>
        Task.FromException<ClipPiece>(new ScreenException("Die Zwischenablage gibt es in Desk-Sitzungen noch nicht."));

    public void SecureAttention() => Post("screen.sas", []);

    public void SoundEnabled(bool on)
    {
        // Sound comes with a later version of ThixDesk (docs/thixdesk-plan.md, step 9).
    }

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
    }

    // ---- the server's messages ----

    private async Task ReadAsync()
    {
        string? reason = $"„{_target.ServerName}“ hat die Sitzung beendet.";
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
                    case "screen.ended":
                        reason = Text(data, "message") ?? (Text(data, "reason") == "taken" ? "Die Sitzung wird jetzt an anderer Stelle angezeigt." : null);
                        goto ended;
                    case "screen.error":
                        reason = Text(data, "message") ?? $"„{_target.ServerName}“ konnte die Sitzung nicht öffnen.";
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
                reason = $"Die Verbindung zu „{_target.ServerName}“ ist abgerissen.";
            }
        }

    ended:
        _ready.TrySetException(new ScreenException(reason ?? $"„{_target.ServerName}“ hat die Sitzung beendet."));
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
                SetPhase(DeskPhase.Opening);
                break;
            case "screen.ready":
                lock (_frameGate)
                {
                    Allocate(Number(data, "width"), Number(data, "height"));
                }

                SetPhase(DeskPhase.Open);
                _ready.TrySetResult();
                break;
            case "screen.monitor":
                lock (_frameGate)
                {
                    Allocate(Number(data, "width"), Number(data, "height"));
                }

                break;
            case ScreenTiles.Op:
                if (Tile(data, payload) is { } changed)
                {
                    _host.Dirty(changed.X, changed.Y, changed.Width, changed.Height);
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
                else
                {
                    _host.CursorDefault();
                }

                break;
            case "screen.pointer":
                _host.CursorHidden(data["visible"]?.GetValue<bool>() == false);
                break;
            case "screen.status":
                _host.Status(Text(data, "state") ?? "", Text(data, "message"));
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

    private void Post(string op, JsonObject data) => _ = SendAsync(op, data);

    private async Task SendAsync(string op, JsonObject data)
    {
        if (_socket is not { State: WebSocketState.Open } socket)
        {
            return;
        }

        var message = DeskWire.Encode(op, data);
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
        HttpStatusCode.Unauthorized => $"Dieser Computer ist bei „{_target.ServerName}“ nicht mehr angemeldet – bitte neu anmelden (Einstellungen › Server).",
        HttpStatusCode.Forbidden => $"Du darfst den PC {_target.FormattedId} auf „{_target.ServerName}“ nicht steuern.",
        HttpStatusCode.NotFound => $"Die ID {_target.FormattedId} gibt es auf „{_target.ServerName}“ nicht (mehr). Ist der andere PC noch mit dem Server verbunden?",
        HttpStatusCode.BadGateway => $"„{_target.ServerName}“ erreicht den PC {_target.FormattedId} gerade nicht.",
        HttpStatusCode.TooManyRequests => $"„{_target.ServerName}“ nimmt gerade keine weitere Verbindung an – bitte gleich noch einmal.",
        0 => $"„{_target.ServerName}“ ist nicht erreichbar.",
        _ => $"„{_target.ServerName}“ hat die Verbindung abgelehnt ({(int)status}).",
    };

    /// <summary>What a reason of <see cref="DeskDeniedReasons"/> means for the user.</summary>
    public static string DeniedText(string reason) => reason switch
    {
        DeskDeniedReasons.Password => "Das Kennwort war falsch. Nach drei Fehlversuchen sperrt der andere PC für 30 Sekunden.",
        DeskDeniedReasons.Declined => "Der Zugriff wurde am anderen PC abgelehnt.",
        DeskDeniedReasons.Busy => "Dieser PC wird gerade von jemand anderem gesteuert.",
        DeskDeniedReasons.Gone => "Der andere PC ist nicht mehr mit dem Server verbunden.",
        DeskDeniedReasons.Timeout => "Am anderen PC hat niemand geantwortet.",
        _ => "Der Zugriff wurde abgelehnt.",
    };

    private static int Number(JsonObject data, string name) =>
        data[name] is JsonValue value && value.TryGetValue<double>(out var number) && double.IsFinite(number) ? (int)Math.Clamp(number, int.MinValue, int.MaxValue) : 0;

    private static string? Text(JsonObject data, string name) =>
        data[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}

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

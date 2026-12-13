using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Infrastructure;

namespace MatDesk.Core.Business.Usb;

/// <summary>
/// One device of the viewer on its way to the steered PC (step 14 B): the bytes between the PC's virtual host controller (they come as <c>screen.usb.data</c> of the session) and usbipd on
/// this PC (a TCP connection to 127.0.0.1:3240, opened on the PC's first data). The same wire rules as the host's side (Mat.Agent's <c>DeskUsb</c>): <c>seq</c> without gaps from 0 in each
/// direction, a frame at most <see cref="DeskUsbLimits.MaxChunk"/> (sent in pieces of <see cref="ChunkBytes"/>), at most <see cref="Window"/> bytes unacknowledged per direction - an
/// ack (<c>screen.usb.ack</c>) once the bytes are written to usbipd. The PC may import the ONE device that was offered: its first message must be <c>OP_REQ_IMPORT</c> of the offered bus id
/// (an <c>OP_REQ_DEVLIST</c> - all shared devices of this PC - or another bus id ends it before anything reaches usbipd). Whoever breaks a rule ends the bridge (<see cref="Ended"/>).
/// </summary>
public sealed class UsbViewerBridge : IAsyncDisposable
{
    public const int OpReqImport = 0x8003;
    public const int ImportRequestBytes = 40;

    private readonly string _id;
    private readonly string _busId;
    private readonly Func<string, JsonObject, ReadOnlyMemory<byte>, Task> _send;
    private readonly Func<string> _session;
    private readonly Func<CancellationToken, Task<Stream>> _connect;
    private readonly Channel<byte[]> _toUsbipd = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    private readonly SemaphoreSlim _windowOpened = new(0);
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private readonly byte[] _import = new byte[ImportRequestBytes];
    private int _importHave;
    private Stream? _stream;
    private Task? _writing;
    private Task? _reading;
    private long _fromHostSeq;
    private long _fromHostUnacked;
    private long _toHostSeq;
    private long _toHostInFlight;
    private int _ended;

    /// <param name="session">the session of the frames (the server routes by it)</param>
    /// <param name="send">sends one frame of the session (op, data, payload) - in order: the caller awaits it before the next</param>
    /// <param name="connect">opens the connection to usbipd (null: TCP to 127.0.0.1:<see cref="UsbipdWin.Port"/>); tests give their own</param>
    public UsbViewerBridge(Func<string> session, string id, string busId, Func<string, JsonObject, ReadOnlyMemory<byte>, Task> send, Func<CancellationToken, Task<Stream>>? connect = null)
    {
        _session = session;
        _id = id;
        _busId = busId;
        _send = send;
        _connect = connect ?? ConnectUsbipdAsync;
        _writing = Task.Run(WriteLoopAsync);
    }

    /// <summary>A frame of the data from usbipd, at most (≤ <see cref="DeskUsbLimits.MaxChunk"/>; smaller, so that a picture of the screen does not wait long behind it).</summary>
    public int ChunkBytes { get; init; } = 64 * 1024;

    public int Window { get; init; } = DeskUsbLimits.Window;

    /// <summary>Bytes from the PC written to usbipd, and from usbipd sent to the PC.</summary>
    public long BytesIn { get; private set; }

    public long BytesOut { get; private set; }

    /// <summary>The connection to usbipd is open (the PC asked for the device).</summary>
    public bool IsConnected => _stream is not null;

    /// <summary>The bridge ended by itself: a <see cref="DeskUsbReasons"/> word (<c>error</c>, <c>unplugged</c>) and a sentence for the log. Raised once, on any thread.</summary>
    public event Action<string, string>? Ended;

    public bool IsEnded => Volatile.Read(ref _ended) != 0;

    /// <summary>The PC's <c>screen.usb.data</c> (called in the order the frames came).</summary>
    public void FromHost(long seq, ReadOnlyMemory<byte> payload)
    {
        if (IsEnded)
        {
            return;
        }

        bool fits;
        lock (_gate)
        {
            fits = seq == _fromHostSeq && payload.Length is > 0 and <= DeskUsbLimits.MaxChunk && _fromHostUnacked + payload.Length <= Window;
            if (fits)
            {
                _fromHostSeq++;
                _fromHostUnacked += payload.Length;
            }
        }

        if (!fits || !_toUsbipd.Writer.TryWrite(payload.ToArray()))
        {
            End(DeskUsbReasons.Error, $"the PC's data broke the rules (seq {seq}, {payload.Length} bytes)");
        }
    }

    /// <summary>The PC's <c>screen.usb.ack</c>: it took this many bytes of ours off the wire.</summary>
    public void Ack(long bytes)
    {
        if (IsEnded)
        {
            return;
        }

        bool fits;
        lock (_gate)
        {
            fits = bytes > 0 && bytes <= _toHostInFlight;
            if (fits)
            {
                _toHostInFlight -= bytes;
            }
        }

        if (!fits)
        {
            End(DeskUsbReasons.Error, $"the PC acknowledged {bytes} bytes that were not in flight");
            return;
        }

        _windowOpened.Release();
    }

    /// <summary>Stops the bridge without telling anybody (the device ended: the PC said so, the viewer detached it, the session is over).</summary>
    public void Close() => Stop();

    public async ValueTask DisposeAsync()
    {
        Stop();
        foreach (var task in new[] { _writing, _reading })
        {
            if (task is not null)
            {
                await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(2)));
            }
        }

        _stop.Dispose();
    }

    private static async Task<Stream> ConnectUsbipdAsync(CancellationToken cancellationToken)
    {
        var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        try
        {
            await client.ConnectAsync(IPAddress.Loopback, UsbipdWin.Port, cancellationToken);
            return client.GetStream();
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    // The PC's bytes to usbipd: first the import request is checked (held until it is whole), then the connection opens and everything goes through - acknowledged once written.
    private async Task WriteLoopAsync()
    {
        var stop = _stop.Token;
        try
        {
            await foreach (var payload in _toUsbipd.Reader.ReadAllAsync(stop))
            {
                var rest = payload.AsMemory();
                if (_stream is null)
                {
                    var take = Math.Min(ImportRequestBytes - _importHave, rest.Length);
                    rest[..take].CopyTo(_import.AsMemory(_importHave));
                    _importHave += take;
                    rest = rest[take..];
                    if (_importHave == ImportRequestBytes)
                    {
                        if (CheckImport(_import) is { } wrong)
                        {
                            End(DeskUsbReasons.Error, wrong);
                            return;
                        }

                        var stream = await _connect(stop);
                        lock (_gate)
                        {
                            _stream = stream;
                        }

                        await stream.WriteAsync(_import, stop);
                        _reading = Task.Run(ReadLoopAsync, CancellationToken.None);
                    }
                }

                if (rest.Length > 0)
                {
                    if (_stream is null)
                    {
                        End(DeskUsbReasons.Error, "the PC sent more than the import request before it was whole");
                        return;
                    }

                    await _stream.WriteAsync(rest, stop);
                }

                lock (_gate)
                {
                    _fromHostUnacked -= payload.Length;
                    BytesIn += payload.Length;
                }

                await _send(DeskUsbOps.Ack, new JsonObject { ["session"] = _session(), ["id"] = _id, ["bytes"] = (long)payload.Length }, default);
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
        {
            if (!stop.IsCancellationRequested)
            {
                End(DeskUsbReasons.Error, "usbipd: " + exception.Message);
            }
        }
    }

    // usbipd's bytes to the PC, in frames within the window.
    private async Task ReadLoopAsync()
    {
        var stop = _stop.Token;
        var buffer = new byte[ChunkBytes];
        try
        {
            while (true)
            {
                var read = await _stream!.ReadAsync(buffer, stop);
                if (read == 0)
                {
                    // usbipd let go of the device (unplugged here, unbound, its service stopped)
                    End(DeskUsbReasons.Unplugged, "usbipd closed the connection");
                    return;
                }

                long seq;
                while (true)
                {
                    lock (_gate)
                    {
                        if (_toHostInFlight + read <= Window)
                        {
                            _toHostInFlight += read;
                            seq = _toHostSeq++;
                            BytesOut += read;
                            break;
                        }
                    }

                    await _windowOpened.WaitAsync(stop);
                }

                await _send(DeskUsbOps.Data, new JsonObject { ["session"] = _session(), ["id"] = _id, ["seq"] = seq }, buffer.AsMemory(0, read).ToArray());
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
        {
            if (!stop.IsCancellationRequested)
            {
                End(DeskUsbReasons.Error, "usbipd: " + exception.Message);
            }
        }
    }

    /// <summary>Null when <paramref name="request"/> is <c>OP_REQ_IMPORT</c> of <paramref name="busId"/>, else why not (for the log).</summary>
    public static string? CheckImport(ReadOnlySpan<byte> request, string busId)
    {
        if (request.Length < ImportRequestBytes)
        {
            return "the import request is too short";
        }

        var code = BinaryPrimitives.ReadUInt16BigEndian(request[2..]);
        if (code != OpReqImport)
        {
            return $"the PC asked for 0x{code:x4} instead of importing the device (a device list is never given)";
        }

        if (BinaryPrimitives.ReadUInt32BigEndian(request[4..]) != 0)
        {
            return "the import request has a status";
        }

        var field = request.Slice(8, 32);
        var end = field.IndexOf((byte)0);
        var asked = Encoding.ASCII.GetString(end < 0 ? field : field[..end]);
        return asked == busId ? null : $"the PC asked for bus id \"{asked}\", not the offered {busId}";
    }

    private string? CheckImport(byte[] request) => CheckImport(request, _busId);

    private void End(string reason, string why)
    {
        if (Interlocked.Exchange(ref _ended, 1) != 0)
        {
            return;
        }

        Log.Warning($"USB {_id}: {why}.");
        StopTransport();
        Ended?.Invoke(reason, why);
    }

    private void Stop()
    {
        Interlocked.Exchange(ref _ended, 1);
        StopTransport();
    }

    private void StopTransport()
    {
        try
        {
            _stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        _toUsbipd.Writer.TryComplete();
        _windowOpened.Release();
        try
        {
            _stream?.Dispose();
        }
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException)
        {
        }
    }
}

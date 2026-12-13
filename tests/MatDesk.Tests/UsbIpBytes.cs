using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MatDesk.Tests;

/// <summary>USB/IP messages built by hand (https://docs.kernel.org/usb/usbip_protocol.html) - what a virtual host controller and usbipd say to each other (as Matgate's DeskHost.Tests build them).</summary>
internal static class UsbIpBytes
{
    public static byte[] ImportRequest(string busId, int code = 0x8003)
    {
        var bytes = new byte[40];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, 0x0111);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), (ushort)code);
        Encoding.ASCII.GetBytes(busId).CopyTo(bytes, 8);
        return bytes;
    }

    public static byte[] ImportReply(string busId, int vid = 0x0781, int pid = 0x5567, int deviceClass = 0)
    {
        var bytes = new byte[320];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, 0x0111);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), 0x0003);
        Encoding.ASCII.GetBytes("/sys/devices/pci0000:00/usb1/" + busId).CopyTo(bytes, 8);
        Encoding.ASCII.GetBytes(busId).CopyTo(bytes, 8 + 256);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(296), 1);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(300), 2);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(304), 3);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(308), (ushort)vid);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(310), (ushort)pid);
        bytes[314] = (byte)deviceClass;
        bytes[317] = 1;
        bytes[318] = 1;
        bytes[319] = 1;
        return bytes;
    }

    public static byte[] Submit(uint seqnum, bool @in, int endpoint, int length, byte[]? setup = null, byte[]? data = null)
    {
        var header = Header(1, seqnum, @in ? 1u : 0u, (uint)endpoint);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(24), length);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(32), -1);
        (setup ?? new byte[8]).CopyTo(header, 40);
        return [.. header, .. data ?? []];
    }

    public static byte[] Return(uint seqnum, byte[]? data = null)
    {
        var header = Header(3, seqnum, 0, 0);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(24), data?.Length ?? 0);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(32), -1);
        return [.. header, .. data ?? []];
    }

    private static byte[] Header(uint command, uint seqnum, uint direction, uint endpoint)
    {
        var header = new byte[48];
        BinaryPrimitives.WriteUInt32BigEndian(header, command);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), seqnum);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8), 0x00010002);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(12), direction);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(16), endpoint);
        return header;
    }

    // GET_DESCRIPTOR(DEVICE) for 18 bytes
    public static byte[] GetDevice => [0x80, 0x06, 0x00, 0x01, 0x00, 0x00, 18, 0];

    public static byte[] Pattern(int length, int seed = 0) => [.. Enumerable.Range(0, length).Select(index => (byte)((index * 7 + seed) & 0xFF))];
}

/// <summary>usbipd on the viewer's PC as the bridge meets it: a TCP port on 127.0.0.1 that takes one connection, reads the import request and answers it with the device.</summary>
internal sealed class FakeUsbipd : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly TaskCompletionSource<NetworkStream> _accepted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TcpClient? _client;

    public FakeUsbipd(int deviceClass = 0)
    {
        DeviceClass = deviceClass;
        _listener.Start();
        _ = AcceptAsync();
    }

    public int DeviceClass { get; }

    public int Connections { get; private set; }

    public string? AskedBusId { get; private set; }

    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    /// <summary>What the bridge uses to reach it.</summary>
    public async Task<Stream> ConnectAsync(CancellationToken cancellationToken)
    {
        var client = new TcpClient { NoDelay = true };
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)_listener.LocalEndpoint).Port, cancellationToken);
        return client.GetStream();
    }

    private async Task AcceptAsync()
    {
        try
        {
            _client = await _listener.AcceptTcpClientAsync();
            Connections++;
            var stream = _client.GetStream();
            var request = new byte[40];
            await stream.ReadExactlyAsync(request);
            var end = Array.IndexOf(request, (byte)0, 8);
            AskedBusId = Encoding.ASCII.GetString(request, 8, (end < 0 ? 40 : end) - 8);
            await stream.WriteAsync(UsbIpBytes.ImportReply(AskedBusId, deviceClass: DeviceClass));
            _accepted.TrySetResult(stream);
        }
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException)
        {
            _accepted.TrySetException(exception);
        }
    }

    public Task<NetworkStream> Stream => _accepted.Task.WaitAsync(Wait);

    public async Task<byte[]> ReadAsync(int count)
    {
        var bytes = new byte[count];
        using var timeout = new CancellationTokenSource(Wait);
        await (await Stream).ReadExactlyAsync(bytes, timeout.Token);
        return bytes;
    }

    public async Task WriteAsync(byte[] bytes) => await (await Stream).WriteAsync(bytes);

    public void Dispose()
    {
        _client?.Dispose();
        _listener.Stop();
    }
}

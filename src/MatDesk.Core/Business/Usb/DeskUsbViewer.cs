using System.Text.Json;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Core.Business.Usb;

/// <summary>A device this session offered to the steered PC, with where it is (<see cref="DeskUsbStates"/>; <see cref="Offered"/> until the PC answers) and why (<see cref="DeskUsbReasons"/>).</summary>
public sealed record DeskUsbOffered(string Id, string BusId, string Name, int Vid, int Pid, string State, string? Reason)
{
    /// <summary>Not answered yet ("angeboten …").</summary>
    public const string Offered = "offered";

    public string VidPid => $"{Vid:x4}:{Pid:x4}";

    /// <summary>Still on its way or attached: "Trennen" applies, the bus id cannot be offered again.</summary>
    public bool IsActive => State is Offered or DeskUsbStates.Asked or DeskUsbStates.Installing or DeskUsbStates.Attached;

    /// <summary>The state in a word or two for the device's row.</summary>
    public string ShortText => UsbWords.Short(State);

    /// <summary>The state in a sentence (null: nothing to say).</summary>
    public string? Text => State == Offered ? null : UsbWords.State(State, Reason, Name);
}

/// <summary>
/// The viewer's USB devices of ONE session (step 14 B): <see cref="OfferAsync"/> sends <c>screen.usb.offer</c>, the PC's <c>screen.usb.state</c> moves the device on (asked, installing,
/// attached - or denied, blocked, detached, which end it), its first <c>screen.usb.data</c> opens the bridge to usbipd (<see cref="UsbViewerBridge"/>). The PC never sends
/// <c>screen.usb.detach</c> of its own - its end is a state; "Trennen" here sends one (<see cref="DetachAsync"/>). A <c>blocked</c> for a reason that holds for the whole session (USB off,
/// the PC's system, no driver, "Nur ansehen", anonymous) ends offering for this session (<see cref="SessionRefusal"/>; the PC's next <c>screen.desk.features { usb: true }</c> lifts it).
/// </summary>
public sealed class DeskUsbViewer : IAsyncDisposable
{
    private static readonly string[] SessionReasons = [DeskUsbReasons.Off, DeskUsbReasons.Platform, DeskUsbReasons.NoDriver, DeskUsbReasons.ViewOnly, DeskUsbReasons.Anonymous];

    private readonly Func<string> _session;
    private readonly Func<string, JsonObject, ReadOnlyMemory<byte>, Task> _send;
    private readonly Func<CancellationToken, Task<Stream>>? _connect;
    private readonly object _gate = new();
    private readonly List<DeskUsbOffered> _devices = [];
    private readonly Dictionary<string, UsbViewerBridge> _bridges = [];
    private string? _sessionRefusal;

    /// <param name="session">the session's id (the frames carry it)</param>
    /// <param name="send">sends a frame of the session and returns when it is out (the session's sender: frames go in order)</param>
    /// <param name="connect">opens the connection to usbipd (tests: a fake usbipd); null = 127.0.0.1:3240</param>
    public DeskUsbViewer(Func<string> session, Func<string, JsonObject, ReadOnlyMemory<byte>, Task> send, Func<CancellationToken, Task<Stream>>? connect = null)
    {
        _session = session;
        _send = send;
        _connect = connect;
    }

    /// <summary>A device was offered, moved on or ended (any thread).</summary>
    public event Action? Changed;

    /// <summary>Something to tell the person (the PC's answer in a sentence; any thread).</summary>
    public event Action<string>? Message;

    /// <summary>A device ended (denied, blocked, detached - here or at the PC): the caller may give the bus id back (unbind). Any thread.</summary>
    public event Action<DeskUsbOffered>? DeviceEnded;

    /// <summary>Tests: the bridges' frame size and window.</summary>
    internal int ChunkBytes { get; init; } = 64 * 1024;

    internal int Window { get; init; } = DeskUsbLimits.Window;

    public IReadOnlyList<DeskUsbOffered> Devices
    {
        get
        {
            lock (_gate)
            {
                return [.. _devices];
            }
        }
    }

    /// <summary>A question about one of this session's devices is open at the PC (asked, installing): the PC holds mouse and keys back meanwhile, and takes no second offer (busy).</summary>
    public bool QuestionOpen
    {
        get
        {
            lock (_gate)
            {
                return _devices.Any(device => device.State is DeskUsbOffered.Offered or DeskUsbStates.Asked or DeskUsbStates.Installing);
            }
        }
    }

    /// <summary>The PC refused USB for this session (a <see cref="DeskUsbReasons"/> word): nothing more is offered.</summary>
    public string? SessionRefusal
    {
        get
        {
            lock (_gate)
            {
                return _sessionRefusal;
            }
        }
    }

    /// <summary>The PC said again that USB goes (<c>screen.desk.features { usb: true }</c>): a refusal for the session is over.</summary>
    public void HostAllows()
    {
        lock (_gate)
        {
            if (_sessionRefusal is null)
            {
                return;
            }

            _sessionRefusal = null;
        }

        Changed?.Invoke();
    }

    /// <summary>A new id of an offer: "u" + 15 hex characters (8-32 of [A-Za-z0-9-]).</summary>
    public static string NewId() => "u" + Guid.NewGuid().ToString("N")[..15];

    /// <summary>
    /// Offers <paramref name="device"/> (bound at usbipd before: the PC imports it from there) to the PC: <c>screen.usb.offer {session, id, busId, vid, pid, class, name, serial?}</c>.
    /// <see cref="BusinessException"/> when it cannot be offered here (refused for the session, already offered, four at once, a device the PC refuses anyway).
    /// </summary>
    public async Task<DeskUsbOffered> OfferAsync(UsbDeviceInfo device)
    {
        DeskUsbOffered offered;
        lock (_gate)
        {
            if (_sessionRefusal is { } refusal)
            {
                throw new BusinessException(UsbWords.BlockedText(refusal) ?? UsbWords.HostHasNoUsb);
            }

            if (device.BlockedReason is { } blocked)
            {
                throw new BusinessException(blocked);
            }

            if (_devices.Any(known => known.IsActive && known.BusId == device.BusId))
            {
                throw new BusinessException(UsbWords.BlockedText(DeskUsbReasons.Busy)!);
            }

            if (_devices.Any(known => known.State is DeskUsbOffered.Offered or DeskUsbStates.Asked or DeskUsbStates.Installing))
            {
                // the PC takes one question at a time (it would answer "busy")
                throw new BusinessException(UsbWords.OneAtATime);
            }

            if (_devices.Count(known => known.IsActive) >= DeskUsbLimits.MaxDevices)
            {
                throw new BusinessException(UsbWords.BlockedText(DeskUsbReasons.Limit)!);
            }

            offered = new DeskUsbOffered(NewId(), device.BusId, device.Name, device.Vid, device.Pid, DeskUsbOffered.Offered, null);
            _devices.RemoveAll(known => !known.IsActive && known.BusId == device.BusId);
            _devices.Add(offered);
        }

        var offer = new DeskUsbOffer(_session(), offered.Id, device.BusId, device.Vid, device.Pid, device.OfferClass, device.Name, Serial: device.Serial);
        Log.Info($"USB offered: {device.VidPid} \"{device.Name}\" ({device.BusId}) as {offered.Id}.");
        Changed?.Invoke();
        await _send(DeskUsbOps.Offer, JsonSerializer.SerializeToNode(offer, DeskApi.Json)!.AsObject(), default);
        return offered;
    }

    /// <summary>"Trennen": the PC is told (<c>screen.usb.detach { reason: viewer }</c>) and the bridge stops. Its answer (<c>detached/viewer</c>) only confirms it.</summary>
    public async Task DetachAsync(string id)
    {
        if (Find(id) is not { IsActive: true } device)
        {
            return;
        }

        await _send(DeskUsbOps.Detach, new JsonObject { ["session"] = _session(), ["id"] = id, ["reason"] = DeskUsbReasons.Viewer }, default);
        Finish(device, DeskUsbStates.Detached, DeskUsbReasons.Viewer);
    }

    /// <summary>The session is over (or its socket is gone): every bridge stops, every active device counts as detached (the PC detaches them on its own).</summary>
    public void EndAll()
    {
        List<DeskUsbOffered> active;
        lock (_gate)
        {
            active = [.. _devices.Where(device => device.IsActive)];
        }

        foreach (var device in active)
        {
            Finish(device, DeskUsbStates.Detached, DeskUsbReasons.Ended);
        }
    }

    /// <summary>One of the PC's <c>screen.usb.*</c> frames (in the order they came: <c>screen.usb.data</c> must stay in order).</summary>
    public void Handle(string op, JsonObject data, ReadOnlyMemory<byte> payload)
    {
        var id = Text(data, "id");
        if (id is null || Find(id) is not { } device)
        {
            return;
        }

        switch (op)
        {
            case DeskUsbOps.State:
                State(device, Text(data, "state"), Text(data, "reason"));
                break;
            case DeskUsbOps.Data when device.IsActive:
                var seq = data["seq"] is JsonValue value && value.TryGetValue<long>(out var number) ? number : -1;
                Bridge(device).FromHost(seq, payload);
                break;
            case DeskUsbOps.Ack when device.IsActive:
                var bytes = data["bytes"] is JsonValue ack && ack.TryGetValue<long>(out var count) ? count : 0;
                if (Existing(id) is { } bridge)
                {
                    bridge.Ack(bytes);
                }
                else
                {
                    _ = EndByViewerAsync(device, DeskUsbReasons.Error, "an ack before any data");
                }

                break;
            case DeskUsbOps.Detach:
                // not sent by today's hosts (their end is a state), taken all the same
                Finish(device, DeskUsbStates.Detached, Text(data, "reason") ?? DeskUsbReasons.Customer);
                break;
        }
    }

    private void State(DeskUsbOffered device, string? state, string? reason)
    {
        switch (state)
        {
            case DeskUsbStates.Asked or DeskUsbStates.Installing or DeskUsbStates.Attached when device.IsActive:
                Update(device, device with { State = state, Reason = null });
                break;
            case DeskUsbStates.Denied or DeskUsbStates.Blocked or DeskUsbStates.Detached:
                if (state == DeskUsbStates.Blocked && SessionReasons.Contains(reason))
                {
                    lock (_gate)
                    {
                        _sessionRefusal = reason;
                    }
                }

                Finish(device, state, reason);
                return;
            default:
                return;
        }

        if (UsbWords.State(state, reason, device.Name) is { } text)
        {
            Message?.Invoke(text);
        }
    }

    private UsbViewerBridge Bridge(DeskUsbOffered device)
    {
        lock (_gate)
        {
            if (_bridges.TryGetValue(device.Id, out var known))
            {
                return known;
            }

            var bridge = new UsbViewerBridge(_session, device.Id, device.BusId, _send, _connect) { ChunkBytes = ChunkBytes, Window = Window };
            bridge.Ended += (reason, why) => _ = EndByViewerAsync(device, reason, why);
            _bridges[device.Id] = bridge;
            return bridge;
        }
    }

    private UsbViewerBridge? Existing(string id)
    {
        lock (_gate)
        {
            return _bridges.GetValueOrDefault(id);
        }
    }

    // The bridge broke (usbipd went away, the PC broke a rule): the PC is told, the device ends here.
    private async Task EndByViewerAsync(DeskUsbOffered device, string reason, string why)
    {
        if (Find(device.Id) is not { IsActive: true })
        {
            return;
        }

        Log.Info($"USB {device.Id} ended here: {why}.");
        Finish(device, DeskUsbStates.Detached, reason);
        try
        {
            await _send(DeskUsbOps.Detach, new JsonObject { ["session"] = _session(), ["id"] = device.Id, ["reason"] = reason }, default);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or ObjectDisposedException)
        {
        }
    }

    private void Finish(DeskUsbOffered device, string state, string? reason)
    {
        UsbViewerBridge? bridge;
        DeskUsbOffered ended;
        lock (_gate)
        {
            var index = _devices.FindIndex(known => known.Id == device.Id);
            if (index < 0 || !_devices[index].IsActive)
            {
                return;
            }

            ended = _devices[index] with { State = state, Reason = reason };
            _devices[index] = ended;
            _bridges.Remove(device.Id, out bridge);
        }

        bridge?.Close();
        if (bridge is not null)
        {
            Log.Info($"USB {device.Id} \"{device.Name}\": {bridge.BytesIn} bytes in, {bridge.BytesOut} bytes out ({state} {reason}).");
        }

        Changed?.Invoke();
        if (UsbWords.State(state, reason, device.Name) is { } text)
        {
            Message?.Invoke(text);
        }

        DeviceEnded?.Invoke(ended);
    }

    private void Update(DeskUsbOffered device, DeskUsbOffered changed)
    {
        lock (_gate)
        {
            var index = _devices.FindIndex(known => known.Id == device.Id);
            if (index < 0)
            {
                return;
            }

            _devices[index] = changed;
        }

        Changed?.Invoke();
    }

    private DeskUsbOffered? Find(string id)
    {
        lock (_gate)
        {
            return _devices.FirstOrDefault(device => device.Id == id);
        }
    }

    private static string? Text(JsonObject data, string name) => data[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    public async ValueTask DisposeAsync()
    {
        List<UsbViewerBridge> bridges;
        lock (_gate)
        {
            bridges = [.. _bridges.Values];
            _bridges.Clear();
        }

        foreach (var bridge in bridges)
        {
            await bridge.DisposeAsync();
        }
    }
}

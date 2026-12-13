using System.Net.Sockets;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent;
using Matgate.Agent.Desk;
using MatDesk.Core.Business.Usb;
using MatDesk.Core.Models;
using static MatDesk.Tests.UsbIpBytes;

namespace MatDesk.Tests;

/// <summary>
/// Step 14 B: the viewer's bridge (<see cref="DeskUsbViewer"/>, <see cref="UsbViewerBridge"/>) against the host's real core - Mat.Agent's <see cref="DeskUsb"/> in this process, with a fake virtual
/// host controller that connects to the host's loopback port as usbip-win2 does - and a fake usbipd on the viewer's side. Nothing installs, binds or attaches anything real.
/// </summary>
public sealed class UsbBridgeTests : IAsyncDisposable
{
    private const string Session = "d-usb-session";
    private const string Bus = "1-2";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private readonly FakeUsbipd _usbipd;
    private readonly FakeController _controller = new();
    private readonly List<DeskUsbRequest> _questions = [];
    private readonly List<string> _messages = [];
    private readonly List<(string Op, JsonObject Data)> _toHost = [];
    private readonly Func<AgentFrame, Task> _hostSend;
    private TaskCompletionSource<bool> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public UsbBridgeTests() : this(64 * 1024)
    {
    }

    private UsbBridgeTests(int window, int deviceClass = 0, string? refusal = null)
    {
        _usbipd = new FakeUsbipd(deviceClass);
        Refusal = refusal;
        Host = new DeskUsb(_controller, Ask) { Window = window, ChunkBytes = 16 * 1024, PeerCheck = LoopbackPeerCheck.Anyone };
        Viewer = new DeskUsbViewer(() => Session, ToHostAsync, _usbipd.ConnectAsync) { Window = window, ChunkBytes = 16 * 1024 };
        Viewer.Message += text =>
        {
            lock (_messages)
            {
                _messages.Add(text);
            }
        };
        _hostSend = frame =>
        {
            Viewer.Handle(frame.Op, frame.Data ?? [], frame.Payload);
            return Task.CompletedTask;
        };
    }

    private DeskUsb Host { get; }

    private DeskUsbViewer Viewer { get; }

    private string? Refusal { get; set; }

    private static UsbDeviceInfo Stick => new(Bus, 0x0781, 0x5567, "SanDisk Stick", UsbShareState.Shared) { Classes = [new UsbClassCode(0x08, 0x06, 0x50)], Serial = "4C530001" };

    private async Task ToHostAsync(string op, JsonObject data, ReadOnlyMemory<byte> payload)
    {
        lock (_toHost)
        {
            _toHost.Add((op, (JsonObject)data.DeepClone()));
        }

        await Host.EventAsync(new AgentFrame { Kind = "evt", Op = op, Data = data, Payload = payload.ToArray() }, Session, "Anna Meier", _hostSend, Refusal);
    }

    private Task<bool> Ask(DeskUsbRequest request, CancellationToken cancellationToken)
    {
        lock (_questions)
        {
            _questions.Add(request);
        }

        return _answer.Task;
    }

    private static async Task WaitFor(Func<bool> condition, string what)
    {
        for (var until = DateTime.UtcNow + Wait; !condition(); await Task.Delay(10))
        {
            if (DateTime.UtcNow > until)
            {
                throw new TimeoutException("Not reached: " + what);
            }
        }
    }

    private string StateOf(string id) => Viewer.Devices.Single(device => device.Id == id).State;

    private List<string> SentOps()
    {
        lock (_toHost)
        {
            return [.. _toHost.Select(frame => frame.Op)];
        }
    }

    private async Task<DeskUsbOffered> AttachedAsync()
    {
        var offered = await Viewer.OfferAsync(Stick);
        await WaitFor(() => _questions.Count == 1, "the question at the PC");
        _answer.SetResult(true);
        await WaitFor(() => StateOf(offered.Id) == DeskUsbStates.Attached, "attached");
        return offered;
    }

    [Fact]
    public async Task AnOfferIsAskedAtThePcThenTheImportGoesToUsbipdAndTheDeviceIsAttached()
    {
        UsbWords.Language = "de";
        var offered = await Viewer.OfferAsync(Stick);

        // the offer as the host's core reads it
        var offer = _toHost.Single(frame => frame.Op == DeskUsbOps.Offer).Data;
        Assert.Equal(Session, offer["session"]!.GetValue<string>());
        Assert.Equal(offered.Id, offer["id"]!.GetValue<string>());
        Assert.True(DeskUsb.IsValidId(offered.Id));
        Assert.Equal(Bus, offer["busId"]!.GetValue<string>());
        Assert.Equal(0x0781, offer["vid"]!.GetValue<int>());
        Assert.Equal(0x5567, offer["pid"]!.GetValue<int>());
        Assert.Equal(0x08, offer["class"]!.GetValue<int>());
        Assert.Equal("SanDisk Stick", offer["name"]!.GetValue<string>());
        Assert.Equal("4C530001", offer["serial"]!.GetValue<string>());

        await WaitFor(() => _questions.Count == 1, "the question");
        Assert.Equal(DeskUsbStates.Asked, StateOf(offered.Id));
        Assert.Equal("storage", _questions[0].Kind);
        Assert.False(_questions[0].MaybeInput);
        Assert.Equal(0, _usbipd.Connections);

        _answer.SetResult(true);
        await WaitFor(() => StateOf(offered.Id) == DeskUsbStates.Attached, "attached");
        Assert.Equal(Bus, _usbipd.AskedBusId);
        Assert.Equal(1, _usbipd.Connections);
        Assert.NotNull(_controller.ImportReply);
        Assert.Contains("„SanDisk Stick“ ist am PC angeschlossen.", _messages);
        Assert.Single(Host.Devices);
    }

    [Fact]
    public async Task TransfersGoBothWaysInOrderWithinTheWindow()
    {
        var offered = await AttachedAsync();

        // a control transfer: GET_DESCRIPTOR(DEVICE), 18 bytes back
        await _controller.SendAsync(Submit(1, @in: true, endpoint: 0, length: 18, setup: GetDevice));
        Assert.Equal(Submit(1, true, 0, 18, GetDevice), await _usbipd.ReadAsync(48));
        // a real device descriptor: the host core checks it (DEVICE, step 14 review)
        byte[] descriptor = [18, 1, 0x00, 0x02, 0, 0, 0, 64, 0x81, 0x07, 0x67, 0x55, 0x00, 0x01, 1, 2, 3, 1];
        await _usbipd.WriteAsync(Return(1, descriptor));
        Assert.Equal(Return(1, descriptor), await _controller.ReadAsync(48 + 18));

        // 1 MB out to the device: 16 windows of 64 KB, each frame at most 16 KB - only goes through when the viewer acknowledges what it wrote
        var bulkOut = Pattern(1024 * 1024, 3);
        var sending = _controller.SendAsync(Submit(2, @in: false, endpoint: 2, length: bulkOut.Length, data: bulkOut));
        Assert.Equal(Submit(2, false, 2, bulkOut.Length, data: bulkOut), await _usbipd.ReadAsync(48 + bulkOut.Length));
        await sending;
        await _usbipd.WriteAsync(Return(2));
        Assert.Equal(Return(2), await _controller.ReadAsync(48));

        // 512 KB in from the device: the host acknowledges, the viewer waits for it
        await _controller.SendAsync(Submit(3, @in: true, endpoint: 1, length: 512 * 1024));
        await _usbipd.ReadAsync(48);
        var bulkIn = Pattern(512 * 1024, 5);
        await _usbipd.WriteAsync(Return(3, bulkIn));
        Assert.Equal(Return(3, bulkIn), await _controller.ReadAsync(48 + bulkIn.Length));

        // the host's frames to the viewer and the viewer's to the host each ran 0, 1, 2, ... (the host's core ends a device whose seq has a gap) and never more than a frame
        var seqs = _toHost.Where(frame => frame.Op == DeskUsbOps.Data).Select(frame => frame.Data["seq"]!.GetValue<long>()).ToList();
        Assert.Equal(Enumerable.Range(0, seqs.Count).Select(index => (long)index), seqs);
        Assert.True(seqs.Count >= 32, "512 KB in pieces of 16 KB");
        Assert.Contains(DeskUsbOps.Ack, SentOps());
        Assert.Equal(DeskUsbStates.Attached, StateOf(offered.Id));
    }

    [Fact]
    public async Task TheViewerDetachesItsDeviceAndThePcUnplugsIt()
    {
        var offered = await AttachedAsync();

        await Viewer.DetachAsync(offered.Id);

        var detach = _toHost.Single(frame => frame.Op == DeskUsbOps.Detach).Data;
        Assert.Equal(DeskUsbReasons.Viewer, detach["reason"]!.GetValue<string>());
        Assert.Equal(DeskUsbStates.Detached, StateOf(offered.Id));
        await WaitFor(() => _controller.Unplugged.Count == 1, "the PC unplugged it");
        await WaitFor(() => Host.Devices.Count == 0, "no device left at the PC");
        Assert.False(Viewer.Devices.Single().IsActive);
    }

    [Fact]
    public async Task TheEndOfTheSessionDetachesEverything()
    {
        var offered = await AttachedAsync();

        await Host.EndSessionAsync(Session, DeskUsbReasons.Ended);

        await WaitFor(() => StateOf(offered.Id) == DeskUsbStates.Detached, "detached");
        Assert.Equal(DeskUsbReasons.Ended, Viewer.Devices.Single().Reason);
        await WaitFor(() => _controller.Unplugged.Count == 1, "unplugged");

        // and the viewer's own end of the session (its socket is gone) leaves nothing active
        var viewer = new DeskUsbViewer(() => Session, (_, _, _) => Task.CompletedTask);
        await viewer.OfferAsync(Stick);
        viewer.EndAll();
        Assert.All(viewer.Devices, device => Assert.False(device.IsActive));
    }

    [Fact]
    public async Task APcThatAsksForAnotherBusIdNeverReachesUsbipd()
    {
        _controller.AskFor = "3-1";
        var offered = await Viewer.OfferAsync(Stick);
        await WaitFor(() => _questions.Count == 1, "the question");
        _answer.SetResult(true);

        await WaitFor(() => StateOf(offered.Id) == DeskUsbStates.Detached, "ended by the viewer");
        Assert.Equal(DeskUsbReasons.Error, Viewer.Devices.Single().Reason);
        Assert.Equal(0, _usbipd.Connections);
        Assert.Contains(_toHost, frame => frame.Op == DeskUsbOps.Detach && frame.Data["reason"]!.GetValue<string>() == DeskUsbReasons.Error);
        await WaitFor(() => Host.Devices.Count == 0, "the PC let go of it");
    }

    [Fact]
    public void OnlyTheImportOfTheOfferedBusIdPasses()
    {
        Assert.Null(UsbViewerBridge.CheckImport(ImportRequest("1-2"), "1-2"));
        Assert.NotNull(UsbViewerBridge.CheckImport(ImportRequest("1-3"), "1-2"));
        Assert.NotNull(UsbViewerBridge.CheckImport(ImportRequest("1-2.1"), "1-2"));
        // OP_REQ_DEVLIST would list every device this PC shares
        Assert.NotNull(UsbViewerBridge.CheckImport(ImportRequest("1-2", code: 0x8005), "1-2"));
        Assert.NotNull(UsbViewerBridge.CheckImport(ImportRequest("1-2")[..20], "1-2"));
    }

    [Fact]
    public async Task DataThatBreaksTheRulesEndsTheDevice()
    {
        var sent = new List<(string Op, JsonObject Data)>();
        var viewer = new DeskUsbViewer(() => Session, (op, data, _) =>
        {
            lock (sent)
            {
                sent.Add((op, data));
            }

            return Task.CompletedTask;
        }, _usbipd.ConnectAsync) { Window = 1000 };
        var offered = await viewer.OfferAsync(Stick);
        viewer.Handle(DeskUsbOps.State, new JsonObject { ["id"] = offered.Id, ["state"] = DeskUsbStates.Asked }, default);

        // seq 1 before seq 0
        viewer.Handle(DeskUsbOps.Data, new JsonObject { ["id"] = offered.Id, ["seq"] = 1 }, new byte[10]);
        await WaitFor(() => viewer.Devices.Single().State == DeskUsbStates.Detached, "ended");
        Assert.Contains(sent, frame => frame.Op == DeskUsbOps.Detach);

        // beyond the window
        var second = await viewer.OfferAsync(Stick with { BusId = "1-3" });
        viewer.Handle(DeskUsbOps.Data, new JsonObject { ["id"] = second.Id, ["seq"] = 0 }, new byte[1001]);
        await WaitFor(() => viewer.Devices.Single(device => device.Id == second.Id).State == DeskUsbStates.Detached, "ended");

        // an ack of bytes that were never sent
        var third = await viewer.OfferAsync(Stick with { BusId = "1-4" });
        viewer.Handle(DeskUsbOps.Data, new JsonObject { ["id"] = third.Id, ["seq"] = 0 }, ImportRequest("1-4"));
        viewer.Handle(DeskUsbOps.Ack, new JsonObject { ["id"] = third.Id, ["bytes"] = 100000 }, default);
        await WaitFor(() => viewer.Devices.Single(device => device.Id == third.Id).State == DeskUsbStates.Detached, "ended");
        Assert.Equal(DeskUsbReasons.Error, viewer.Devices.Single(device => device.Id == third.Id).Reason);
    }

    [Fact]
    public async Task ADeclinedDeviceEndsAndCanBeOfferedAgain()
    {
        UsbWords.Language = "de";
        var offered = await Viewer.OfferAsync(Stick);
        await WaitFor(() => _questions.Count == 1, "the question");
        _answer.SetResult(false);

        await WaitFor(() => StateOf(offered.Id) == DeskUsbStates.Denied, "denied");
        Assert.Contains("Die Person am PC hat „SanDisk Stick“ abgelehnt.", _messages);
        Assert.Equal(0, _usbipd.Connections);

        _answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var again = await Viewer.OfferAsync(Stick);
        Assert.NotEqual(offered.Id, again.Id);
        Assert.Single(Viewer.Devices);

        // a second no: the PC takes no more offers in this session (limit) - said, never retried
        await WaitFor(() => _questions.Count == 2, "the second question");
        _answer.SetResult(false);
        await WaitFor(() => StateOf(again.Id) == DeskUsbStates.Denied, "denied again");
        var third = await Viewer.OfferAsync(Stick with { BusId = "1-3" });
        await WaitFor(() => StateOf(third.Id) == DeskUsbStates.Blocked, "blocked");
        Assert.Equal(DeskUsbReasons.Limit, Viewer.Devices.Single(device => device.Id == third.Id).Reason);
        Assert.Contains("„SanDisk Stick“ lässt sich nicht an den PC weiterleiten. In dieser Sitzung geht kein weiteres USB-Gerät (vier angeschlossen oder zweimal abgelehnt).", _messages);
        Assert.Equal(2, _questions.Count);
    }

    [Fact]
    public async Task ADeviceWithAHidInterfaceIsOfferedAsHid()
    {
        var key = Stick with { Classes = [new UsbClassCode(0x00, 0, 0), new UsbClassCode(0x0B, 0, 0), new UsbClassCode(0x03, 0, 0)] };
        var offered = await Viewer.OfferAsync(key);
        Assert.Equal(DeskUsbClasses.Hid, _toHost.Single(frame => frame.Op == DeskUsbOps.Offer).Data["class"]!.GetValue<int>());
        await WaitFor(() => _questions.Count == 1, "the question");
        Assert.True(_questions[0].MaybeInput);
        Assert.Equal("hid", _questions[0].Kind);
        Assert.Equal(DeskUsbStates.Asked, StateOf(offered.Id));

        // without classes Windows' name decides
        Assert.Equal(DeskUsbClasses.Hid, new UsbDeviceInfo("1-5", 0x1050, 0x0407, "USB-Eingabegerät", UsbShareState.Shared).OfferClass);
        Assert.Equal(0, new UsbDeviceInfo("1-5", 0x0781, 0x5567, "USB-Massenspeichergerät", UsbShareState.Shared).OfferClass);
    }

    [Fact]
    public async Task AHostThatRefusesUsbForTheSessionEndsOffering()
    {
        UsbWords.Language = "de";
        Refusal = DeskUsbReasons.ViewOnly;
        var offered = await Viewer.OfferAsync(Stick);

        await WaitFor(() => StateOf(offered.Id) == DeskUsbStates.Blocked, "blocked");
        Assert.Equal(DeskUsbReasons.ViewOnly, Viewer.SessionRefusal);
        var refused = await Assert.ThrowsAsync<BusinessException>(() => Viewer.OfferAsync(Stick with { BusId = "1-3" }));
        Assert.Equal("USB-Geräte gibt es nur im Modus „Steuern“.", refused.Message);

        // the PC says USB goes again (control given back): offering goes again
        Viewer.HostAllows();
        Assert.Null(Viewer.SessionRefusal);
    }

    [Fact]
    public async Task ADeviceTheHostBlocksByItsClassEndsOnlyThatDevice()
    {
        await using var test = new UsbBridgeTests(64 * 1024, deviceClass: 0x09);
        var offered = await test.Viewer.OfferAsync(Stick);
        await WaitFor(() => test._questions.Count == 1, "the question");
        test._answer.SetResult(true);

        await WaitFor(() => test.StateOf(offered.Id) == DeskUsbStates.Blocked, "blocked by the PC");
        Assert.Equal(DeskUsbReasons.Class, test.Viewer.Devices.Single().Reason);
        Assert.Null(test.Viewer.SessionRefusal);
    }

    [Fact]
    public async Task FourDevicesAtMostAndNeverOneTwiceOrOneThePcRefusesAnyway()
    {
        var viewer = new DeskUsbViewer(() => Session, (_, _, _) => Task.CompletedTask);
        for (var index = 1; index <= DeskUsbLimits.MaxDevices; index++)
        {
            var offered = await viewer.OfferAsync(Stick with { BusId = "1-" + index });

            // one question at a time: the next waits until the PC answered about this one
            Assert.True(viewer.QuestionOpen);
            var waiting = await Assert.ThrowsAsync<BusinessException>(() => viewer.OfferAsync(Stick with { BusId = "1-8" }));
            Assert.Equal(UsbWords.OneAtATime, waiting.Message);
            viewer.Handle(DeskUsbOps.State, new JsonObject { ["id"] = offered.Id, ["state"] = DeskUsbStates.Asked }, default);
            Assert.True(viewer.QuestionOpen);
            viewer.Handle(DeskUsbOps.State, new JsonObject { ["id"] = offered.Id, ["state"] = DeskUsbStates.Attached }, default);
            Assert.False(viewer.QuestionOpen);
        }

        await Assert.ThrowsAsync<BusinessException>(() => viewer.OfferAsync(Stick with { BusId = "1-9" }));
        await Assert.ThrowsAsync<BusinessException>(() => viewer.OfferAsync(Stick with { BusId = "1-1" }));
        var keyboard = Stick with { BusId = "2-1", Classes = [new UsbClassCode(0x03, 0x01, 0x01)] };
        await Assert.ThrowsAsync<BusinessException>(() => new DeskUsbViewer(() => Session, (_, _, _) => Task.CompletedTask).OfferAsync(keyboard));
    }

    public async ValueTask DisposeAsync()
    {
        UsbWords.Language = null;
        await Host.EndAllAsync(DeskUsbReasons.Ended);
        Viewer.EndAll();
        await Viewer.DisposeAsync();
        _controller.Dispose();
        _usbipd.Dispose();
    }

    // The virtual host controller as usbip-win2 is: it connects to the bridge's port, asks for the bus id (or another one: AskFor), and is plugged in once the import was answered.
    private sealed class FakeController : IUsbAttacher, IDisposable
    {
        private TcpClient? _client;
        private NetworkStream? _stream;

        public bool Platform => true;

        public bool Available => true;

        public bool CanInstall => false;

        public string? AskFor { get; set; }

        public byte[]? ImportReply { get; private set; }

        public List<int> Unplugged { get; } = [];

        public Task<bool> InstallAsync(CancellationToken cancellationToken) => Task.FromResult(false);

        public async Task<int> AttachAsync(int tcpPort, string busId, CancellationToken cancellationToken)
        {
            _client = new TcpClient { NoDelay = true };
            await _client.ConnectAsync("127.0.0.1", tcpPort, cancellationToken);
            _stream = _client.GetStream();
            await _stream.WriteAsync(ImportRequest(AskFor ?? busId), cancellationToken);
            var reply = new byte[320];
            try
            {
                await _stream.ReadExactlyAsync(reply, cancellationToken);
            }
            catch (EndOfStreamException)
            {
                throw new UsbAttachException("The connection closed during the import.");
            }

            ImportReply = reply;
            return 7;
        }

        public Task DetachAsync(int? port, int tcpPort, string busId)
        {
            lock (Unplugged)
            {
                if (port is { } plugged)
                {
                    Unplugged.Add(plugged);
                }
            }

            return Task.CompletedTask;
        }

        public Task SendAsync(byte[] bytes) => _stream!.WriteAsync(bytes).AsTask();

        public async Task<byte[]> ReadAsync(int count)
        {
            var bytes = new byte[count];
            using var timeout = new CancellationTokenSource(Wait);
            await _stream!.ReadExactlyAsync(bytes, timeout.Token);
            return bytes;
        }

        public void Dispose() => _client?.Dispose();
    }
}

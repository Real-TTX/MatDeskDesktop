using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business;
using MatDesk.Core.Business.Usb;
using MatDesk.Core.Models;

namespace MatDesk.Tests;

/// <summary>
/// Step 14 B, the viewer's usbipd-win: what its command line prints (<c>usbipd state</c>, <c>usbipd list</c>, <c>--version</c>), the pinned MSI and the elevated install/bind/unbind through a fake
/// runner (nothing real is run, installed or bound), the devices of a session (bind once, unbind at the end, auto offer by the rules), and the session's "may offer" rule against the fake host.
/// </summary>
public sealed class UsbipdTests : IDisposable
{
    // what usbipd-win 5.3.0's "state" prints (Usbipd.Automation.State, WriteIndented, PascalCase)
    private const string StateJson = """
        {
          "Devices": [
            {
              "BusId": "1-2",
              "ClientIPAddress": null,
              "Description": "USB-Massenspeichergerät",
              "InstanceId": "USB\\VID_0781&PID_5567\\4C530001231103116233",
              "IsForced": false,
              "PersistedGuid": null,
              "StubInstanceId": null
            },
            {
              "BusId": "1-4",
              "ClientIPAddress": null,
              "Description": "USB-Eingabegerät, HID-Tastatur",
              "InstanceId": "USB\\VID_046D&PID_C52B\\6&2A8B3C1&0&4",
              "IsForced": false,
              "PersistedGuid": "c1b0c7bb-cc52-4a8e-9a2f-5d0f1f0b7c11",
              "StubInstanceId": null
            },
            {
              "BusId": "2-1.3",
              "ClientIPAddress": "127.0.0.1",
              "Description": "Prolific USB-to-Serial Comm Port (COM5)",
              "InstanceId": "USB\\VID_067B&PID_2303\\5&1B2C3D&0&3",
              "IsForced": false,
              "PersistedGuid": "0d8f1c41-6c09-4f75-9d84-2a7f8c3b2e01",
              "StubInstanceId": "USB\\Vid_80EE&Pid_CAFE\\5&1B2C3D&0&3"
            },
            {
              "BusId": null,
              "ClientIPAddress": null,
              "Description": "Bound, not plugged in",
              "InstanceId": "USB\\VID_1050&PID_0407\\0001",
              "IsForced": false,
              "PersistedGuid": "6d0b7b6e-0000-4000-8000-000000000001",
              "StubInstanceId": null
            }
          ]
        }
        """;

    // what its "list" prints
    private const string ListText = """
        Connected:
        BUSID  VID:PID    DEVICE                                                        STATE
        1-2    0781:5567  USB-Massenspeichergerät                                       Not shared
        1-4    046d:c52b  USB-Eingabegerät, HID-Tastatur                                Shared
        1-7    1050:0407  USB-Eingabegerät, Microsoft Usbccid Smartcard Reader (WUDF)   Shared (forced)
        2-1.3  067b:2303  Prolific USB-to-Serial Comm Port (COM5)                       Attached
        3-1    04f2:b6dd  Integrated Camera, Kamera                                     Not shared

        Persisted:
        GUID                                  DEVICE
        6d0b7b6e-0000-4000-8000-000000000001  Bound, not plugged in

        """;

    private readonly TestData _data = new();
    private readonly FakeRunner _runner = new();

    public UsbipdTests()
    {
        UsbWords.Language = "de";
        var program = Path.Combine(_data.Folder, "usbipd-win", "usbipd.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(program)!);
        File.WriteAllBytes(program, [0x4D, 0x5A]);
        UsbipdWin.ProgramForTests = program;
        UsbipdWin.RunnerForTests = _runner;
        UsbipdWin.PackageForTests = UsbipdWin.Packages[0];
    }

    public void Dispose()
    {
        UsbWords.Language = null;
        UsbipdWin.ResetForTests();
        _data.Dispose();
    }

    [Fact]
    public void ThePinnedMsisAreTheReleasesFiles()
    {
        Assert.Equal("5.3.0", UsbipdWin.Version);
        var x64 = UsbipdWin.For(System.Runtime.InteropServices.Architecture.X64)!;
        Assert.Equal("https://github.com/dorssel/usbipd-win/releases/download/v5.3.0/usbipd-win_5.3.0_x64.msi", x64.Url);
        Assert.Equal(4501504, x64.Bytes);
        Assert.Equal("1c984914aec944de19b64eff232421439629699f8138e3ddc29301175bc6d938", x64.Sha256);
        var arm64 = UsbipdWin.For(System.Runtime.InteropServices.Architecture.Arm64)!;
        Assert.Equal("usbipd-win_5.3.0_arm64.msi", arm64.FileName);
        Assert.Equal(4448256, arm64.Bytes);
        Assert.Equal("efd7c4eb99b144c1623e616064a7b262f83d0994b0d7fde16c95d4b07528b24d", arm64.Sha256);
        Assert.Null(UsbipdWin.For(System.Runtime.InteropServices.Architecture.X86));
        Assert.Contains("GPL", UsbipdWin.Notice);
        Assert.Contains("https://github.com/dorssel/usbipd-win", UsbipdWin.Notice);
    }

    [Fact]
    public void TheStateJsonGivesBusIdsVidPidNamesSerialsAndTheState()
    {
        var devices = UsbipdWin.ParseState(StateJson)!;

        Assert.Equal(["1-2", "1-4", "2-1.3"], devices.Select(device => device.BusId));
        var stick = devices[0];
        Assert.Equal((0x0781, 0x5567), (stick.Vid, stick.Pid));
        Assert.Equal("0781:5567", stick.VidPid);
        Assert.Equal("USB-Massenspeichergerät", stick.Name);
        Assert.Equal(UsbShareState.NotShared, stick.State);
        Assert.Equal("4C530001231103116233", stick.Serial);
        Assert.Equal(UsbShareState.Shared, devices[1].State);
        Assert.Null(devices[1].Serial); // made up by Windows ("&")
        Assert.Equal(UsbShareState.Attached, devices[2].State);
        Assert.Null(UsbipdWin.ParseState("Connected:"));
        Assert.Null(UsbipdWin.ParseState("[]"));
    }

    [Fact]
    public void TheListTableGivesTheSameAndLeavesThePersistedPartOut()
    {
        var devices = UsbipdWin.ParseList(ListText.Replace("\n", "\r\n"));

        Assert.Equal(["1-2", "1-4", "1-7", "2-1.3", "3-1"], devices.Select(device => device.BusId));
        Assert.Equal("USB-Eingabegerät, Microsoft Usbccid Smartcard Reader (WUDF)", devices[2].Name);
        Assert.Equal([UsbShareState.NotShared, UsbShareState.Shared, UsbShareState.Shared, UsbShareState.Attached, UsbShareState.NotShared], devices.Select(device => device.State));
        Assert.Equal((0x046D, 0xC52B), (devices[1].Vid, devices[1].Pid));
    }

    [Fact]
    public void WhatThePcRefusesAnywayIsMarkedByClassOrElseByName()
    {
        Assert.Equal([new UsbClassCode(3, 1, 1), new UsbClassCode(3, 1, -1), new UsbClassCode(3, -1, -1)],
            UsbClassProbe.FromCompatibleIds(["USB\\Class_03&SubClass_01&Prot_01", "USB\\Class_03&SubClass_01", "USB\\Class_03", "USB\\COMPOSITE"]));

        string? Blocked(params UsbClassCode[] classes) => UsbClassProbe.BlockedReason(classes, "Gerät");
        Assert.Equal(UsbWords.BlockedKeyboard, Blocked(new UsbClassCode(0x03, 0x01, 0x01)));
        Assert.Equal(UsbWords.BlockedKeyboard, Blocked(new UsbClassCode(0x00, 0, 0), new UsbClassCode(0x03, 0x01, 0x02)));
        Assert.Equal(UsbWords.BlockedHub, Blocked(new UsbClassCode(0x09, 0, 0)));
        Assert.Equal(UsbWords.BlockedCamera, Blocked(new UsbClassCode(0x0E, 1, 0)));
        Assert.Equal(UsbWords.BlockedAudio, Blocked(new UsbClassCode(0x01, 1, 0)));
        Assert.Null(Blocked(new UsbClassCode(0x03, 0x00, 0x00))); // a security key: offered, the PC's question says it can act as an input device
        Assert.Null(Blocked(new UsbClassCode(0x08, 0x06, 0x50)));
        Assert.Equal(UsbWords.BlockedKeyboard, UsbClassProbe.BlockedReason([], "USB-Eingabegerät, HID-Tastatur"));
        Assert.Equal(UsbWords.BlockedCamera, UsbClassProbe.BlockedReason([], "Integrated Camera"));
        Assert.Null(UsbClassProbe.BlockedReason([], "USB-Massenspeichergerät"));

        var key = new UsbDeviceInfo("1-7", 0x1050, 0x0407, "YubiKey", UsbShareState.Shared) { Classes = [new(0x00, 0, 0), new(0x03, 0, 0), new(0x0B, 0, 0)] };
        Assert.Equal(DeskUsbClasses.Hid, key.OfferClass);
        Assert.False(key.IsBlocked);
        Assert.Equal(0x0B, (key with { Classes = [new(0x00, 0, 0), new(0x0B, 0, 0)] }).OfferClass);
    }

    [Fact]
    public async Task TheListComesFromStateElseFromListWithTheClassesOfTheProbe()
    {
        _runner.Answers["state"] = (0, StateJson);
        var probe = new FakeProbe { ["1-2"] = [new(0x08, 6, 0x50)] };
        var devices = await UsbipdWin.ListAsync(probe);
        Assert.Equal(3, devices.Count);
        Assert.Equal("storage", DeskUsbClasses.Kind(devices[0].OfferClass));
        Assert.Equal(UsbWords.BlockedKeyboard, devices[1].BlockedReason);
        Assert.Equal(["state"], _runner.Plain.Select(call => call.Arguments[0]));

        // an older usbipd without "state"
        _runner.Plain.Clear();
        _runner.Answers["state"] = (2, "Unrecognized command");
        _runner.Answers["list"] = (0, ListText);
        devices = await UsbipdWin.ListAsync(probe);
        Assert.Equal(5, devices.Count);
        Assert.Equal(["state", "list"], _runner.Plain.Select(call => call.Arguments[0]));
        Assert.Empty(_runner.Elevated);
    }

    [Fact]
    public async Task TheStatusSaysWhetherAndWhichVersionIsInstalled()
    {
        _runner.Answers["--version"] = (0, "5.3.0-12+Branch.master.Sha.4f3c2a1\r\n");
        Assert.Equal(new UsbipdStatus(UsbipdState.Installed, "5.3.0"), await UsbipdWin.StatusAsync());

        File.Delete(UsbipdWin.ProgramPath);
        Assert.Equal(UsbipdState.Missing, (await UsbipdWin.StatusAsync()).State);
        await Assert.ThrowsAsync<BusinessException>(() => UsbipdWin.ListAsync(new FakeProbe()));

        UsbipdWin.PackageForTests = null;
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UsbipdState.Unsupported, (await UsbipdWin.StatusAsync()).State);
        }
    }

    [Fact]
    public async Task SettingItUpFetchesTheCheckedMsiAndRunsMsiexecElevated()
    {
        File.Delete(UsbipdWin.ProgramPath);
        var msi = new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 1, 2, 3, 4, 5 };
        UsbipdWin.PackageForTests = new UsbipdPackage("5.3.0", System.Runtime.InteropServices.Architecture.X64, "https://github.example/usbipd-win_5.3.0_x64.msi", msi.Length,
            Convert.ToHexStringLower(SHA256.HashData(msi)));
        var handler = new FileHandler(msi);
        UsbipdWin.HandlerForTests = handler;
        _runner.OnElevated = _ => File.WriteAllBytes(UsbipdWin.ProgramPath, [0x4D, 0x5A]);

        await UsbipdWin.InstallAsync();

        var call = Assert.Single(_runner.Elevated);
        Assert.EndsWith("msiexec.exe", call.Program, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["/i", Path.Combine(UsbipdWin.DownloadDirectory, "usbipd-win_5.3.0_x64.msi"), "/qn", "/norestart"], call.Arguments);
        Assert.Equal(1, handler.Calls);

        // the MSI is kept: a second setup does not fetch it again
        await UsbipdWin.InstallAsync();
        Assert.Equal(1, handler.Calls);

        // a changed file is never run
        File.Delete(Path.Combine(UsbipdWin.DownloadDirectory, "usbipd-win_5.3.0_x64.msi"));
        handler.Body = [.. msi.Reverse()];
        _runner.Elevated.Clear();
        await Assert.ThrowsAsync<BusinessException>(() => UsbipdWin.InstallAsync());
        Assert.Empty(_runner.Elevated);

        // the question for rights declined
        handler.Body = msi;
        _runner.ElevatedCode = null;
        var declined = await Assert.ThrowsAsync<BusinessException>(() => UsbipdWin.InstallAsync());
        Assert.Contains("abgelehnt", declined.Message);
    }

    [Fact]
    public async Task BindingAndUnbindingRunUsbipdElevatedWithTheBusId()
    {
        Assert.True(await UsbipdWin.BindAsync("1-2"));
        Assert.True(await UsbipdWin.UnbindAsync("1-2"));
        Assert.Equal([["bind", "--busid", "1-2"], ["unbind", "--busid", "1-2"]], _runner.Elevated.Select(call => call.Arguments));
        Assert.All(_runner.Elevated, call => Assert.Equal(UsbipdWin.ProgramPath, call.Program));
        await Assert.ThrowsAsync<BusinessException>(() => UsbipdWin.BindAsync("1-2 & calc"));

        _runner.ElevatedCode = null;
        Assert.False(await UsbipdWin.BindAsync("1-2"));
        _runner.ElevatedCode = 1;
        await Assert.ThrowsAsync<BusinessException>(() => UsbipdWin.BindAsync("1-2"));
    }

    // ---- a session

    private static readonly UsbDeviceInfo NotShared = new("1-2", 0x0781, 0x5567, "SanDisk Stick", UsbShareState.NotShared) { Serial = "4C53", Classes = [new(0x08, 6, 0x50)] };

    private static async Task<(DeskTests.UsbSession Session, UsbSessionDevices Devices)> OpenAsync(FakeDeskScreenServer screens, IReadOnlyList<string>? serverFeatures = null, bool? hostUsb = true)
    {
        DeskScreen.UsbOnAnySystemForTests = true;
        var session = await DeskTests.OpenUsbSessionAsync(screens, serverFeatures ?? [.. DeskApi.Features, DeskApi.FeatureUsb], hostUsb);
        return (session, new UsbSessionDevices(session.Screen, session.Target));
    }

    [Fact]
    public async Task ASessionOffersWhenTheServerListsUsbAndTheHostDidNotSayNo()
    {
        using var screens = FakeDeskScreenServer.Install();
        var (session, _) = await OpenAsync(screens);
        await using (session)
        {
            Assert.True(session.Screen.UsbAvailability.Available);

            await session.Features(usb: false, reason: DeskUsbReasons.Off);
            await session.WaitForAsync(() => !session.Screen.UsbAvailability.Available);
            Assert.Equal("Die USB-Weiterleitung ist am PC oder am Server ausgeschaltet.", session.Screen.UsbAvailability.Why);
            await Assert.ThrowsAsync<BusinessException>(() => session.Screen.OfferUsbAsync(NotShared));

            await session.Features(usb: true, reason: DeskUsbReasons.Installable);
            await session.WaitForAsync(() => session.Screen.UsbAvailability.Available);
        }

        // a host before step 14 never says: offered all the same (it answers "blocked")
        using var older = FakeDeskScreenServer.Install();
        var (silent, _) = await OpenAsync(older, hostUsb: null);
        await using (silent)
        {
            Assert.Null(silent.Screen.HostUsb);
            Assert.True(silent.Screen.UsbAvailability.Available);
        }

        // a server that does not list "usb"
        using var plain = FakeDeskScreenServer.Install();
        var (noServer, _) = await OpenAsync(plain, serverFeatures: DeskApi.Features);
        await using (noServer)
        {
            Assert.Equal(UsbWords.ServerHasNoUsb, noServer.Screen.UsbAvailability.Why);
        }
    }

    [Fact]
    public async Task AttachingBindsOnceOffersOnTheSocketAndTheEndUnbindsWhatThisSessionBound()
    {
        using var screens = FakeDeskScreenServer.Install();
        var (session, devices) = await OpenAsync(screens);
        await using (session)
        {
            var offered = await devices.AttachAsync(NotShared);
            var offer = await session.NextAsync(DeskUsbOps.Offer);
            Assert.Equal(offered.Id, offer["id"]!.GetValue<string>());
            Assert.Equal(session.Id, offer["session"]!.GetValue<string>());
            Assert.Equal("1-2", offer["busId"]!.GetValue<string>());
            Assert.Equal(["bind", "--busid", "1-2"], Assert.Single(_runner.Elevated).Arguments);
            Assert.Equal(["1-2"], devices.BoundHere);

            // the PC answers
            await session.Send(DeskUsbOps.State, new JsonObject { ["session"] = session.Id, ["id"] = offered.Id, ["state"] = DeskUsbStates.Attached, ["name"] = "SanDisk Stick" });
            await session.WaitForAsync(() => session.Screen.Usb.Devices.Single().State == DeskUsbStates.Attached);
            Assert.Contains("„SanDisk Stick“ ist am PC angeschlossen.", session.Messages);

            // "Trennen"
            await session.Screen.DetachUsbAsync(offered.Id);
            var detach = await session.NextAsync(DeskUsbOps.Detach);
            Assert.Equal(DeskUsbReasons.Viewer, detach["reason"]!.GetValue<string>());

            // a device usbipd shares already is not bound again (nor unbound at the end)
            await devices.AttachAsync(NotShared with { BusId = "1-3", State = UsbShareState.Shared });
            Assert.Single(_runner.Elevated);

            await devices.ReleaseAsync();
            Assert.Equal(["unbind", "--busid", "1-2"], _runner.Elevated[^1].Arguments);
            Assert.Empty(devices.BoundHere);
        }
    }

    [Fact]
    public async Task ADeclinedBindOffersNothing()
    {
        using var screens = FakeDeskScreenServer.Install();
        var (session, devices) = await OpenAsync(screens);
        await using (session)
        {
            _runner.ElevatedCode = null;
            var error = await Assert.ThrowsAsync<BusinessException>(() => devices.AttachAsync(NotShared));
            Assert.Equal(UsbWords.BindDeclined, error.Message);
            Assert.Empty(session.Screen.Usb.Devices);
            Assert.Empty(devices.BoundHere);
        }
    }

    [Fact]
    public async Task RulesMarkedAutoAreOfferedOnceWithoutAClick()
    {
        using var screens = FakeDeskScreenServer.Install();
        var (session, devices) = await OpenAsync(screens);
        await using (session)
        {
            DeskUsbRules.Provider = new Rules([new DeskUsbRule(0x0781, 0x5567, Auto: true), new DeskUsbRule(0x067B, 0x2303), new DeskUsbRule(0x046D, 0xC52B, Auto: true)]);
            var list = new[]
            {
                NotShared,
                new UsbDeviceInfo("1-5", 0x067B, 0x2303, "Serial", UsbShareState.Shared),
                new UsbDeviceInfo("1-4", 0x046D, 0xC52B, "Keyboard", UsbShareState.Shared) { Classes = [new(3, 1, 1)] },
            };

            var offered = await devices.AutoOfferAsync(list);

            // the stick only: the serial adapter is not "Auto", the keyboard is refused anyway
            Assert.Equal(["1-2"], offered.Select(device => device.BusId));
            Assert.Equal("1-2", (await session.NextAsync(DeskUsbOps.Offer))["busId"]!.GetValue<string>());
            Assert.Empty(await devices.AutoOfferAsync(list));
        }

        // without rules (the default until step 14 A fills them) nothing is offered
        DeskUsbRules.Provider = new NoRules();
        using var again = FakeDeskScreenServer.Install();
        var (second, none) = await OpenAsync(again);
        await using (second)
        {
            Assert.Empty(await none.AutoOfferAsync([NotShared]));
        }
    }

    [Fact]
    public async Task WatchingOrAnonymousSessionsOfferNothing()
    {
        using var screens = FakeDeskScreenServer.Install();
        var (session, _) = await OpenAsync(screens);
        await using (session)
        {
            await session.Send(DeskOps.Mode, new JsonObject { ["session"] = session.Id, ["mode"] = DeskModes.View, ["reason"] = DeskModeReasons.Revoked });
            await session.WaitForAsync(() => !session.Screen.UsbAvailability.Available);
            Assert.Equal("USB-Geräte gibt es nur im Modus „Steuern“.", session.Screen.UsbAvailability.Why);
        }
    }

    private sealed class NoRules : IDeskUsbRules
    {
        public IReadOnlyList<DeskUsbRule> For(DeskTarget target) => [];
    }

    private sealed class Rules(IReadOnlyList<DeskUsbRule> rules) : IDeskUsbRules
    {
        public IReadOnlyList<DeskUsbRule> For(DeskTarget target) => rules;
    }

    private sealed class FakeProbe : Dictionary<string, IReadOnlyList<UsbClassCode>>, IUsbClassProbe
    {
        public IReadOnlyList<UsbClassCode> Classes(UsbDeviceInfo device) => TryGetValue(device.BusId, out var classes) ? classes : [];
    }

    private sealed class FileHandler(byte[] body) : HttpMessageHandler
    {
        public byte[] Body { get; set; } = body;

        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Body) });
        }
    }

    internal sealed class FakeRunner : IUsbipdRunner
    {
        public Dictionary<string, (int Code, string Output)> Answers { get; } = [];

        public List<(string Program, string[] Arguments)> Plain { get; } = [];

        public List<(string Program, string[] Arguments)> Elevated { get; } = [];

        public int? ElevatedCode { get; set; } = 0;

        public Action<string[]>? OnElevated { get; set; }

        public Task<(int Code, string Output)> RunAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            Plain.Add((program, [.. arguments]));
            return Task.FromResult(Answers.TryGetValue(arguments[0], out var answer) ? answer : (1, ""));
        }

        public Task<int?> RunElevatedAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            Elevated.Add((program, [.. arguments]));
            if (ElevatedCode == 0)
            {
                OnElevated?.Invoke([.. arguments]);
            }

            return Task.FromResult(ElevatedCode);
        }
    }
}

public sealed partial class DeskTests
{
    /// <summary>An open session for the USB tests (step 14 B): the server's features as given, the host's word on USB (null: an older host that never says).</summary>
    internal sealed class UsbSession(DeskScreen screen, WebSocket far, string id, DeskTarget target, List<string> messages) : IAsyncDisposable
    {
        public DeskScreen Screen { get; } = screen;

        public WebSocket Far { get; } = far;

        public string Id { get; } = id;

        public DeskTarget Target { get; } = target;

        public List<string> Messages { get; } = messages;

        public Task Send(string op, JsonObject data) => FakeDeskScreenServer.Send(Far, op, data);

        public Task Features(bool? usb, string? reason = null)
        {
            var data = JsonSerializer.SerializeToNode(new DeskSessionFeatures(Id, true, true, false, 1000, 5), DeskApi.Json)!.AsObject();
            data.Remove("usb");
            data.Remove("usbReason");
            if (usb is { } said)
            {
                data["usb"] = said;
                data["usbReason"] = reason;
            }

            return Send(DeskSessionOps.Features, data);
        }

        /// <summary>The next frame of <paramref name="op"/> the session sent (others are passed over).</summary>
        public async Task<JsonObject> NextAsync(string op)
        {
            while (true)
            {
                var (got, data, _) = await FakeDeskScreenServer.ReceiveAny(Far).WaitAsync(TimeSpan.FromSeconds(10));
                if (got == op)
                {
                    return data;
                }
            }
        }

        public async Task WaitForAsync(Func<bool> condition)
        {
            for (var until = DateTime.UtcNow.AddSeconds(5); !condition(); await Task.Delay(10))
            {
                if (DateTime.UtcNow > until)
                {
                    throw new TimeoutException("The condition did not come true.");
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            DeskScreen.UsbOnAnySystemForTests = false;
            await Screen.DisposeAsync();
        }
    }

    internal static async Task<UsbSession> OpenUsbSessionAsync(FakeDeskScreenServer screenServer, IReadOnlyList<string> serverFeatures, bool? hostUsb)
    {
        var fake = new FakeDeskServer { Info = new DeskInfo(1, DeskApi.KindMatDesk, "MatDesk Labor", "0.6.0", true, serverFeatures) };
        // a second session of the same test reuses the signed-in account (with the server's new features)
        DeskServers.HandlerForTests = () => fake;
        var account = DeskServers.Accounts().FirstOrDefault(known => known.ServerUrl == Server && known.IsSignedIn) ?? await SignedInAsync(fake);
        var (callbacks, _, _) = Callbacks(_ => null);
        var messages = new List<string>();
        var target = TargetOf(account);
        var screen = DeskScreen.For(target, 0, 0, new RecordingHost(), new DeskScreenCallbacks
        {
            AskPassword = callbacks.AskPassword,
            PhaseChanged = callbacks.PhaseChanged,
            UsbMessage = text =>
            {
                lock (messages)
                {
                    messages.Add(text);
                }
            },
        });
        var connecting = screen.ConnectAsync(CancellationToken.None);
        var far = await screenServer.Far;
        var hello = await FakeDeskScreenServer.Receive(far);
        var id = hello.Data["session"]!.GetValue<string>();
        await FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["session"] = id, ["passwordRequired"] = false });
        await FakeDeskScreenServer.Send(far, DeskOps.Accepted, new() { ["session"] = id, ["mode"] = DeskModes.Control });
        await FakeDeskScreenServer.Send(far, "screen.ready", new() { ["width"] = 4, ["height"] = 2 });
        await connecting.WaitAsync(TimeSpan.FromSeconds(5));
        var session = new UsbSession(screen, far, id, target, messages);
        await session.Features(hostUsb);
        if (hostUsb is not null)
        {
            await session.WaitForAsync(() => screen.HostUsb == hostUsb);
        }
        else
        {
            await session.WaitForAsync(() => screen.Capabilities.Clipboard);
        }

        return session;
    }
}

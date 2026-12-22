using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business;
using MatDesk.Core.Models;

namespace MatDesk.Tests;

/// <summary>
/// The mode of a session (docs/matdesk-plan.md, step 10 B): "Nur ansehen" goes to the other computer in the hello, and then NOTHING of this computer reaches it - the viewer does not send it, whatever the
/// window asks for; "Steuerung anfordern" asks the person there; control that is given or taken back changes what goes; a server or host that does not know the modes is never trusted with a watcher.
/// </summary>
public sealed partial class DeskTests
{
    private sealed class ModeSession(DeskScreen screen, WebSocket far, List<DeskModeChange> changes, string id, Task connecting) : IAsyncDisposable
    {
        public DeskScreen Screen { get; } = screen;

        public WebSocket Far { get; } = far;

        public List<DeskModeChange> Changes { get; } = changes;

        public string Id { get; } = id;

        public Task Connecting { get; } = connecting;

        /// <summary>How often the session reported its first picture.</summary>
        public required Func<int> PicturesStarted { get; init; }

        public ValueTask DisposeAsync() => Screen.DisposeAsync();

        public Task Mode(string mode, string reason) =>
            FakeDeskScreenServer.Send(Far, DeskOps.Mode, new() { ["session"] = Id, ["mode"] = mode, ["reason"] = reason });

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
    }

    // A session that is wanted in a mode: the hello is read (and handed back), the host asks for no password and says yes with the mode the test chooses (null: no mode, as an older host does).
    private static async Task<(ModeSession Session, JsonObject Hello)> OpenInModeAsync(DeskServerAccount account, FakeDeskScreenServer screenServer, string wanted, string? accepted, Func<DeskTarget, DeskTarget>? shape = null)
    {
        var changes = new List<DeskModeChange>();
        var started = 0;
        var (callbacks, _, _) = Callbacks(_ => null);
        var target = TargetOf(account) with { Mode = wanted };
        var screen = DeskScreen.For(shape is null ? target : shape(target), 0, 0, new RecordingHost(), new DeskScreenCallbacks
        {
            AskPassword = callbacks.AskPassword,
            PhaseChanged = callbacks.PhaseChanged,
            ModeChanged = changes.Add,
            PictureStarted = () => Interlocked.Increment(ref started),
        });
        var connecting = screen.ConnectAsync(CancellationToken.None);
        var far = await screenServer.Far;
        var hello = await FakeDeskScreenServer.Receive(far);
        var id = hello.Data["session"]!.GetValue<string>();
        await FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["session"] = id, ["passwordRequired"] = false });
        var accept = new JsonObject { ["session"] = id };
        if (accepted is not null)
        {
            accept["mode"] = accepted;
        }

        await FakeDeskScreenServer.Send(far, DeskOps.Accepted, accept);
        if (accepted == wanted || (accepted is null && wanted == DeskModes.Control))
        {
            await FakeDeskScreenServer.Send(far, "screen.ready", new() { ["width"] = 4, ["height"] = 2 });
        }

        return (new ModeSession(screen, far, changes, id, connecting) { PicturesStarted = () => Volatile.Read(ref started) }, hello.Data);
    }

    private static JsonObject Move() => new() { ["t"] = "m", ["x"] = 1, ["y"] = 1 };

    [Fact]
    public async Task AWatchingSessionSendsTheModeInTheHelloAndNothingThatReachesTheOtherComputer()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        var (session, hello) = await OpenInModeAsync(await SignedInAsync(new FakeDeskServer()), screenServer, DeskModes.View, accepted: DeskModes.View);
        await using var _ = session;
        await session.Connecting.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(DeskModes.View, hello["mode"]!.GetValue<string>());
        Assert.Equal((DeskModes.View, true), (session.Screen.Mode, session.Screen.IsViewOnly));
        Assert.Equal([new DeskModeChange(DeskModes.View, DeskModeReasons.Start)], session.Changes);

        // The host allows the clipboard and files - and still nothing of this computer goes while it only watches.
        await FakeDeskScreenServer.Send(session.Far, DeskSessionOps.Features, JsonSerializer.SerializeToNode(new DeskSessionFeatures(session.Id, true, true, false, 1000, 5), DeskApi.Json)!.AsObject());
        await session.WaitForAsync(() => session.Screen.Capabilities.Clipboard && session.Screen.Capabilities.Files);

        // Mouse, keys, Strg+Alt+Entf, the clipboard, a file: none of it is sent. (The first message the far end sees is the request below - proof that nothing came before it.)
        session.Screen.Input(Move());
        session.Screen.SecureAttention();
        session.Screen.Clip("screen.clip.set", new JsonObject { ["paste"] = false }, "geheim"u8.ToArray());
        var file = Path.Combine(data.Folder, "x.txt");
        await File.WriteAllTextAsync(file, "x");
        var refused = await Assert.ThrowsAsync<BusinessException>(() => session.Screen.SendFilesAsync([file]));
        Assert.Equal(DeskModeWords.NoFilesWhileViewing, refused.Message);
        Assert.True(session.Screen.RequestControl());

        var next = await FakeDeskScreenServer.Receive(session.Far);
        Assert.Equal(DeskOps.RequestControl, next.Op);
        Assert.Equal(session.Id, next.Data["session"]!.GetValue<string>());
    }

    [Fact]
    public async Task ControlThatIsGivenChangesWhatGoesAndControlThatIsTakenBackStopsItAgainTheSessionStays()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        var (session, _) = await OpenInModeAsync(await SignedInAsync(new FakeDeskServer()), screenServer, DeskModes.View, accepted: DeskModes.View);
        await using var _ = session;
        await session.Connecting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(session.Screen.RequestControl());
        Assert.Equal(DeskOps.RequestControl, (await FakeDeskScreenServer.Receive(session.Far)).Op);

        // The person says yes: steering - the mouse goes now.
        await session.Mode(DeskModes.Control, DeskModeReasons.Granted);
        await session.WaitForAsync(() => session.Screen.Mode == DeskModes.Control);
        Assert.False(session.Screen.IsViewOnly);
        Assert.False(session.Screen.RequestControl(), "a session that steers has nothing to ask for");
        session.Screen.Input(Move());
        var moved = await FakeDeskScreenServer.Receive(session.Far);
        Assert.Equal(("screen.input", "m"), (moved.Op, moved.Data["t"]!.GetValue<string>()));

        // The person takes it back: watching again, the session is still there, and the mouse stays here.
        await session.Mode(DeskModes.View, DeskModeReasons.Revoked);
        await session.WaitForAsync(() => session.Screen.Mode == DeskModes.View);
        session.Screen.Input(Move());
        session.Screen.SecureAttention();
        Assert.True(session.Screen.RequestControl());
        Assert.Equal(DeskOps.RequestControl, (await FakeDeskScreenServer.Receive(session.Far)).Op);
        Assert.Equal(
            [(DeskModes.View, "start"), (DeskModes.Control, "granted"), (DeskModes.View, "revoked")],
            session.Changes.Select(change => (change.Mode, change.Reason)));
    }

    [Fact]
    public async Task ARefusedRequestLeavesItWatchingAndIsToldInWords()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        var (session, _) = await OpenInModeAsync(await SignedInAsync(new FakeDeskServer()), screenServer, DeskModes.View, accepted: DeskModes.View);
        await using var _ = session;
        await session.Connecting.WaitAsync(TimeSpan.FromSeconds(5));

        foreach (var reason in new[] { DeskModeReasons.Declined, DeskModeReasons.Timeout, DeskModeReasons.Unsupported, DeskModeReasons.NotAllowed })
        {
            await session.Mode(DeskModes.View, reason);
        }

        await session.WaitForAsync(() => session.Changes.Count == 5);
        Assert.Equal(DeskModes.View, session.Screen.Mode);
        var words = session.Changes.Skip(1).Select(change => DeskModeWords.Message(change, "MUELLER-PC")).ToList();
        Assert.Equal("MUELLER-PC hat die Steuerung abgelehnt. Sie sehen weiter zu.", words[0]);
        Assert.Contains("nicht rechtzeitig geantwortet", words[1]);
        // step 17: the server says "unsupported" for a host that can only be watched - a plain sentence, no error
        Assert.Equal("Dieses Gerät kann man nur ansehen.", words[2]);
        Assert.Equal("Sie dürfen diesen PC nur ansehen, nicht steuern.", words[3]);
        Assert.Contains("hat die Steuerung zurückgenommen", DeskModeWords.Message(new DeskModeChange(DeskModes.View, DeskModeReasons.Revoked), "MUELLER-PC"));
        Assert.Contains("hat die Steuerung erlaubt", DeskModeWords.Message(new DeskModeChange(DeskModes.Control, DeskModeReasons.Granted), "MUELLER-PC"));
        Assert.Null(DeskModeWords.Message(new DeskModeChange(DeskModes.View, DeskModeReasons.Start), "MUELLER-PC"));
        Assert.Equal("Sie sehen MUELLER-PC", DeskModeWords.Outgoing(DeskModes.View, "MUELLER-PC"));
        Assert.Equal("Sie steuern MUELLER-PC", DeskModeWords.Outgoing(DeskModes.Control, "MUELLER-PC"));
    }

    [Fact]
    public async Task ASessionThatWasWantedForWatchingNeverRunsAsSteeringWhateverTheHostOrTheServerSays()
    {
        using var data = new TestData();

        // The host (or a server that does not know the modes) accepts without a mode - or in control: a watcher must not be turned into a steerer.
        var account = await SignedInAsync(new FakeDeskServer());
        foreach (var accepted in new string?[] { null, DeskModes.Control })
        {
            using var screenServer = FakeDeskScreenServer.Install();
            var (session, _) = await OpenInModeAsync(account, screenServer, DeskModes.View, accepted);
            await using var _ = session;
            var denied = await Assert.ThrowsAsync<DeskDeniedException>(() => session.Connecting.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.True(denied.IsViewUnsupported);
            Assert.Equal(DeskModeWords.HostCannotView, denied.Message);
            Assert.NotEqual(DeskPhase.Open, session.Screen.Phase);
            session.Screen.Input(Move());
        }
    }

    [Fact]
    public async Task AHostThatCannotWatchIsSaidInWordsWithTheWayOut()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        var account = await SignedInAsync(new FakeDeskServer());
        var (callbacks, _, _) = Callbacks(_ => null);
        await using var screen = DeskScreen.For(TargetOf(account) with { Mode = DeskModes.View }, 0, 0, new RecordingHost(), callbacks);
        var connecting = screen.ConnectAsync(CancellationToken.None);
        var far = await screenServer.Far;
        var hello = await FakeDeskScreenServer.Receive(far);

        // The server asks no older host for "view": it answers itself (docs/matdesk-plan.md).
        await FakeDeskScreenServer.Send(far, DeskOps.Denied, new() { ["session"] = hello.Data["session"]!.GetValue<string>(), ["reason"] = DeskDeniedReasons.ViewUnsupported });

        var denied = await Assert.ThrowsAsync<DeskDeniedException>(() => connecting.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(denied.IsViewUnsupported);
        Assert.False(denied.IsDeclined);
        Assert.Contains("„Nur ansehen“ nicht", denied.Message);
        Assert.Contains("nur steuern", denied.Message);
    }

    [Fact]
    public async Task AServerThatDoesNotKnowTheModesIsNeverAskedToWatchAndGetsNoModeForSteering()
    {
        using var data = new TestData();
        var old = new FakeDeskServer { Info = new DeskInfo(1, DeskApi.KindMatgate, "Matgate Labor", "0.66.0", true, [DeskApi.FeatureScreen, DeskApi.FeatureClipboard]) };
        var account = await SignedInAsync(old);
        var (callbacks, _, _) = Callbacks(_ => null);

        // "Nur ansehen" is refused before anything is sent: a server that does not know the modes would let a watcher steer.
        await using (var watching = DeskScreen.For(TargetOf(account) with { Mode = DeskModes.View }, 0, 0, new RecordingHost(), callbacks))
        {
            var denied = await Assert.ThrowsAsync<DeskDeniedException>(() => watching.ConnectAsync(CancellationToken.None));
            Assert.True(denied.IsViewUnsupported);
            Assert.Contains("kennt „Nur ansehen“ nicht", denied.Message);
        }

        // Steering goes on as it always did: the hello has no mode.
        using var screenServer = FakeDeskScreenServer.Install();
        await using var steering = DeskScreen.For(TargetOf(account), 0, 0, new RecordingHost(), callbacks);
        var connecting = steering.ConnectAsync(CancellationToken.None);
        var far = await screenServer.Far;
        var hello = await FakeDeskScreenServer.Receive(far);
        Assert.False(hello.Data.ContainsKey("mode"));
        Assert.Equal(DeskModes.Control, steering.Mode);
        _ = connecting;
    }

    [Fact]
    public async Task SteeringSaysSoInTheHelloWhenTheServerCarriesTheModes()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        var (session, hello) = await OpenInModeAsync(await SignedInAsync(new FakeDeskServer()), screenServer, DeskModes.Control, accepted: null);
        await using var _ = session;
        await session.Connecting.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(DeskModes.Control, hello["mode"]!.GetValue<string>());
        Assert.Equal(DeskModes.Control, session.Screen.Mode);
        session.Screen.Input(Move());
        Assert.Equal("screen.input", (await FakeDeskScreenServer.Receive(session.Far)).Op);
        Assert.False(session.Screen.RequestControl());
    }

    [Fact]
    public void TheTargetCarriesTheWantedModeAndTheSessionsDirectionIsSaidInWords()
    {
        var target = new DeskTarget(Guid.Empty, "S", "482915307", "MUELLER-PC");
        Assert.Equal((DeskModes.Control, false), (target.Mode, target.WantsView));
        var watching = target with { Mode = DeskModes.View };
        Assert.True(watching.WantsView);
        Assert.Equal("Nur ansehen", DeskModeWords.Badge(DeskModes.View));
        Assert.Equal("Steuern", DeskModeWords.Badge(DeskModes.Control));
    }

    [Fact]
    public async Task TheKeyOfThisPcGoesWithTheDeviceOfTheUnattendedAccess()
    {
        using var data = new TestData();
        var fake = new FakeDeskServer();
        var account = await SignedInAsync(fake);

        await DeskClient.RegisterDeviceAsync(account.Id, "ANNA-PC", "windows", null, null);

        // computed from this PC's machine id and the server's origin - the same code as QuickDesk's, nothing written to a disk
        var request = Assert.Single(fake.DeviceRequests);
        Assert.Equal(PcKey.Compute(TestMachine.Id, new Uri(account.ServerUrl)), request.PcKey);
        Assert.Equal(PcKey.Length, request.PcKey!.Length);

        // no machine id, no key: the device gets a random ID as before
        DeskClient.PcKeyForTests = _ => null;
        try
        {
            await DeskClient.RegisterDeviceAsync(account.Id, "ANNA-PC", "windows", null, null);
            Assert.Null(fake.DeviceRequests[1].PcKey);
        }
        finally
        {
            DeskClient.PcKeyForTests = null;
        }
    }
}

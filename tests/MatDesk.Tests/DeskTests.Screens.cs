using System.Net.WebSockets;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Tests;

/// <summary>
/// Step 12 of the plan (docs/matdesk-plan.md, Desk-API "Bildschirm: Selbstansicht, Auflösung, Monitore") in the native viewer, against the fake host as Mat.Agent 0.7 speaks: the address asks for the
/// native resolution, the mark and the chosen monitor; the mark is said again after screen.ready; moves carry w/h and wait while another monitor is asked for; a self view locks the input
/// (until "Trotzdem steuern") and shows another monitor; the monitor list follows the host; the pointer's place goes to the view.
/// </summary>
public sealed partial class DeskTests
{
    private const string Mark = "tdtestmark0001";

    private sealed class ScreenSession(DeskScreen screen, WebSocket far, string id, List<DeskMonitorState> monitors, List<DeskSelfView> selves, List<DeskPointer> pointers, RecordingHost host) : IAsyncDisposable
    {
        public DeskScreen Screen { get; } = screen;

        public WebSocket Far { get; } = far;

        public string Id { get; } = id;

        public List<DeskMonitorState> MonitorStates { get; } = monitors;

        public List<DeskSelfView> Selves { get; } = selves;

        public List<DeskPointer> Pointers { get; } = pointers;

        public RecordingHost Host { get; } = host;

        public ValueTask DisposeAsync() => Screen.DisposeAsync();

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

        /// <summary>The next message the host gets - also the mark's screen.config.</summary>
        public async Task<(string Op, JsonObject Data)> NextAsync()
        {
            var (op, data, _) = await FakeDeskScreenServer.ReceiveAny(Far);
            return (op, data);
        }

        public Task<(string Op, JsonObject Data)> NextOfAsync(string op) => NextOfAsync(op, _ => true);

        /// <summary>The next message of that kind (other kinds before it are passed over).</summary>
        public async Task<(string Op, JsonObject Data)> NextOfAsync(string op, Func<JsonObject, bool> match)
        {
            for (var tries = 0; tries < 30; tries++)
            {
                var next = await NextAsync();
                if (next.Op == op && match(next.Data))
                {
                    return next;
                }
            }

            throw new Xunit.Sdk.XunitException($"no {op} reached the host");
        }
    }

    private static JsonArray TwoMonitors() => FakeDeskScreenServer.Monitors(
        FakeDeskScreenServer.Monitor(0, 1920, 1080, primary: true),
        FakeDeskScreenServer.Monitor(1, 1280, 1024, primary: false, left: -1280));

    // An open session whose host has the monitors the test gives; the hello is read, the host asks for no password and says yes.
    private static async Task<ScreenSession> OpenScreensAsync(FakeDeskScreenServer screenServer, DeskScreenOptions? options, JsonArray? monitors, int shown = 0, int width = 1920, int height = 1080, string mode = DeskModes.Control, DeskServerAccount? account = null, string? h264Library = null, bool allMonitors = false)
    {
        account ??= await SignedInAsync(new FakeDeskServer());
        var (callbacks, _, _) = Callbacks(_ => null);
        var states = new List<DeskMonitorState>();
        var selves = new List<DeskSelfView>();
        var pointers = new List<DeskPointer>();
        var host = new RecordingHost();
        var screen = DeskScreen.For(TargetOf(account) with { Mode = mode }, 1280, 720, host, new DeskScreenCallbacks
        {
            AskPassword = callbacks.AskPassword,
            PhaseChanged = callbacks.PhaseChanged,
            MonitorsChanged = state => { lock (states) { states.Add(state); } },
            SelfViewChanged = self => { lock (selves) { selves.Add(self); } },
            PointerMoved = pointer => { lock (pointers) { pointers.Add(pointer); } },
        }, h264Library, options: options);
        var connecting = screen.ConnectAsync(CancellationToken.None);
        var far = await screenServer.Far;
        var hello = await FakeDeskScreenServer.ReceiveAny(far);
        var id = hello.Data["session"]!.GetValue<string>();
        await FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["session"] = id, ["passwordRequired"] = false });
        await FakeDeskScreenServer.Send(far, DeskOps.Accepted, new() { ["session"] = id, ["mode"] = mode });
        await FakeDeskScreenServer.Ready(far, width, height, shown, monitors, allMonitors);
        await connecting.WaitAsync(TimeSpan.FromSeconds(5));
        return new ScreenSession(screen, far, id, states, selves, pointers, host);
    }

    private static JsonObject MoveAt(int x, int y) => new() { ["t"] = "m", ["x"] = (double)x, ["y"] = (double)y };

    [Fact]
    public async Task TheAddressAsksForTheNativeResolutionAndCarriesTheMarkAndTheChosenMonitor()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenScreensAsync(screenServer, new DeskScreenOptions(Mark, ChosenMonitor: 1), TwoMonitors(), shown: 1);
        var query = LoopbackCallback.ParseQuery(screenServer.Asked!.Query.TrimStart('?'));
        Assert.Equal("native", query["resolution"]);
        Assert.Equal("1", query["monitor"]);
        Assert.Equal(Mark, query[ScreenFrames.SelfMark]);
        Assert.Equal(Mark, session.Screen.SelfMark);
        Assert.Equal(1, session.Screen.ChosenMonitor);
    }

    [Fact]
    public async Task WithoutAMarkOrAChoiceTheAddressNamesNeitherAndNeverAsksForAuto()
    {
        Assert.False(ScreenFrames.IsMark("bad mark"));
        var uri = DeskScreen.ScreenUri("https://matgate.test", "482915307", "d1", 1280, 720, DeskApi.PictureTiles, monitor: null, selfMark: "bad mark");
        var query = LoopbackCallback.ParseQuery(uri.Query.TrimStart('?'));
        Assert.Equal("native", query["resolution"]);
        Assert.False(query.ContainsKey("monitor"));
        Assert.False(query.ContainsKey(ScreenFrames.SelfMark));
        Assert.DoesNotContain("auto", uri.Query, StringComparison.Ordinal);

        // A new mark is a valid one, and two are not the same.
        var (first, second) = (DeskScreen.NewSelfMark(), DeskScreen.NewSelfMark());
        Assert.True(ScreenFrames.IsMark(first));
        Assert.NotEqual(first, second);
    }

    [Fact]
    public async Task AfterTheReadyTheMarkIsSaidAgainAndThePrimaryIsAskedForWhenTheHostShowsAnother()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();

        // An older host or server opened the first monitor a graphics card lists, which is not the primary one.
        var monitors = FakeDeskScreenServer.Monitors(
            FakeDeskScreenServer.Monitor(0, 1920, 1080, primary: true),
            FakeDeskScreenServer.Monitor(1, 2560, 1440, primary: false, left: 1920));
        monitors[0]!["primary"] = false;
        monitors[1]!["primary"] = true;
        await using var session = await OpenScreensAsync(screenServer, new DeskScreenOptions(Mark), monitors, shown: 0);
        var said = await session.NextAsync();
        Assert.Equal(("screen.config", Mark), (said.Op, said.Data[ScreenFrames.SelfMark]!.GetValue<string>()));
        var asked = await session.NextAsync();
        Assert.Equal(("screen.config", 1), (asked.Op, asked.Data["monitor"]!.GetValue<int>()));

        // The picker sees both, the primary labelled.
        await session.WaitForAsync(() => session.Screen.Monitors.Several);
        Assert.Equal(new[] { "1: 1920×1080", "2: 2560×1440 · Hauptbildschirm" }, session.Screen.Monitors.Monitors.Select(monitor => monitor.Label));
        Assert.Equal(0, session.Screen.Monitors.Shown);
    }

    [Fact]
    public async Task MovesCarryThePictureSizeAndWaitWhileAnotherMonitorIsAsked()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenScreensAsync(screenServer, null, TwoMonitors());

        // A move without a size gets the size of the picture; one with a size keeps it (the view computed it for the picture it showed).
        session.Screen.Input(MoveAt(10, 20));
        var move = (await session.NextOfAsync("screen.input")).Data;
        Assert.Equal((10, 20, 1920, 1080), (move["x"]!.GetValue<int>(), move["y"]!.GetValue<int>(), move[ScreenFrames.MoveWidth]!.GetValue<int>(), move[ScreenFrames.MoveHeight]!.GetValue<int>()));
        session.Screen.Input(new JsonObject { ["t"] = "m", ["x"] = 5.0, ["y"] = 6.0, ["w"] = 800.0, ["h"] = 600.0 });
        move = (await session.NextOfAsync("screen.input")).Data;
        Assert.Equal((800, 600), (move["w"]!.GetValue<int>(), move["h"]!.GetValue<int>()));

        // The person chooses the other monitor: asked for, and moves wait until the host shows it.
        Assert.True(session.Screen.ChooseMonitor(1));
        Assert.Equal(1, (await session.NextOfAsync("screen.config")).Data["monitor"]!.GetValue<int>());
        session.Screen.Input(MoveAt(1, 1));
        session.Screen.Input(new JsonObject { ["t"] = "b", ["b"] = 0.0, ["d"] = true });
        Assert.Equal("b", (await session.NextOfAsync("screen.input")).Data["t"]!.GetValue<string>());
        await FakeDeskScreenServer.Shown(session.Far, 1, 1280, 1024);
        await session.WaitForAsync(() => session.Screen.Monitors.Shown == 1);
        session.Screen.Input(MoveAt(7, 8));
        move = (await session.NextOfAsync("screen.input")).Data;
        Assert.Equal((7, 1280, 1024), (move["x"]!.GetValue<int>(), move["w"]!.GetValue<int>(), move["h"]!.GetValue<int>()));
        Assert.Equal(1, session.Screen.ChosenMonitor);

        // An index the host does not have is no choice.
        Assert.False(session.Screen.ChooseMonitor(5));
    }

    [Fact]
    public async Task AMoveWaitsAtMostAMomentWhenTheHostNeverSaysTheNewMonitor()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        var before = DeskScreen.MonitorSwitchHold;
        DeskScreen.MonitorSwitchHold = TimeSpan.FromMilliseconds(200);
        try
        {
            await using var session = await OpenScreensAsync(screenServer, null, TwoMonitors());
            Assert.True(session.Screen.ChooseMonitor(1));
            session.Screen.Input(MoveAt(1, 1));
            await Task.Delay(300);
            session.Screen.Input(MoveAt(2, 2));
            Assert.Equal(2, (await session.NextOfAsync("screen.input")).Data["x"]!.GetValue<int>());
        }
        finally
        {
            DeskScreen.MonitorSwitchHold = before;
        }
    }

    [Fact]
    public async Task ASelfViewLocksTheInputShowsAnotherMonitorAndTrotzdemSteuernLetsItGo()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenScreensAsync(screenServer, new DeskScreenOptions(Mark), TwoMonitors());
        Assert.Equal(Mark, (await session.NextOfAsync("screen.config")).Data[ScreenFrames.SelfMark]!.GetValue<string>());

        // The host finds this session's window on monitor 0, the one shown: what is held is let go, then nothing goes out, and the other monitor is asked for.
        await FakeDeskScreenServer.Self(session.Far, selfView: true, viewerMonitor: 0, monitor: 0);
        var release = await session.NextAsync();
        Assert.Equal(("screen.input", "r"), (release.Op, release.Data["t"]!.GetValue<string>()));
        Assert.Equal(1, (await session.NextOfAsync("screen.config")).Data["monitor"]!.GetValue<int>());
        await session.WaitForAsync(() => session.Selves.Count > 0);
        Assert.True(session.Screen.IsSelfLocked);
        Assert.Equal(new DeskSelfView(true, true, 0, false), session.Selves[^1]);
        Assert.Equal(1, session.Screen.SelfAwayMonitor);
        Assert.Null(session.Screen.ChosenMonitor);

        session.Screen.Input(MoveAt(3, 3));
        session.Screen.Input(new JsonObject { ["t"] = "k", ["s"] = 30.0, ["d"] = true });
        session.Screen.SecureAttention();

        // The window goes behind another one for a moment: once seen it stays a self view.
        await FakeDeskScreenServer.Self(session.Far, selfView: false, viewerMonitor: -1, monitor: 1);
        await session.WaitForAsync(() => session.Selves.Count > 1);
        Assert.True(session.Screen.IsSelfLocked);
        Assert.False(session.Selves[^1].Now);

        // "Trotzdem steuern": from now on it goes. The first input that reaches the host is this one - nothing of the locked time came through.
        session.Screen.ControlAnyway();
        Assert.False(session.Screen.IsSelfLocked);
        Assert.True(session.Selves[^1].Overridden);
        await FakeDeskScreenServer.Shown(session.Far, 1, 1280, 1024);
        await session.WaitForAsync(() => session.Screen.Monitors.Shown == 1);
        session.Screen.Input(MoveAt(9, 9));
        var first = await session.NextOfAsync("screen.input");
        Assert.Equal(9, first.Data["x"]!.GetValue<int>());
    }

    [Fact]
    public async Task ASelfViewSaidInTheMonitorMessageLocksAndAMonitorThatComesLaterIsShownInstead()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenScreensAsync(screenServer, new DeskScreenOptions(Mark), FakeDeskScreenServer.Monitors(FakeDeskScreenServer.Monitor(0, 1920, 1080, primary: true)));

        // One monitor only: nothing else to show - the lock all the same.
        await FakeDeskScreenServer.Shown(session.Far, 0, 1920, 1080, selfView: true);
        await session.WaitForAsync(() => session.Screen.IsSelfLocked);
        Assert.Equal("r", (await session.NextOfAsync("screen.input")).Data["t"]!.GetValue<string>());

        // The list grows (a monitor was plugged in): the other one is shown - the viewer's window is on 0 per the last screen.self.
        await FakeDeskScreenServer.Self(session.Far, selfView: true, viewerMonitor: 0, monitor: 0);
        await FakeDeskScreenServer.MonitorsChanged(session.Far, 0, TwoMonitors());
        Assert.Equal(1, (await session.NextOfAsync("screen.config", config => config["monitor"] is not null)).Data["monitor"]!.GetValue<int>());
        await session.WaitForAsync(() => session.MonitorStates.Any(state => state.Several));
    }

    [Fact]
    public async Task AMonitorThePersonChoseIsNotLeftForASelfViewAndANewSocketKnowsTheSelfView()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        DeskServerAccount account;
        await using (var session = await OpenScreensAsync(screenServer, new DeskScreenOptions(Mark, ChosenMonitor: 0), TwoMonitors()))
        {
            account = DeskServers.Accounts().Single(candidate => candidate.IsSignedIn);
            await FakeDeskScreenServer.Self(session.Far, selfView: true, viewerMonitor: 0, monitor: 0);
            await session.WaitForAsync(() => session.Screen.IsSelfLocked);
            Assert.Null(session.Screen.SelfAwayMonitor);

            // Nothing but the mark and the release went out: a move after "Trotzdem steuern" is the next.
            session.Screen.ControlAnyway();
            session.Screen.Input(MoveAt(4, 4));
            var next = await session.NextOfAsync("screen.input", input => input["t"]!.GetValue<string>() == "m");
            Assert.Equal(4, next.Data["x"]!.GetValue<int>());
        }

        // The view connects again with what it learnt: locked from the first moment, the other monitor asked for in the open.
        using var again = FakeDeskScreenServer.Install();
        await using var second = await OpenScreensAsync(again, new DeskScreenOptions(Mark, SelfSeen: true, SelfAwayMonitor: 1), TwoMonitors(), shown: 1, account: account);
        Assert.Equal("1", LoopbackCallback.ParseQuery(again.Asked!.Query.TrimStart('?'))["monitor"]);
        Assert.True(second.Screen.IsSelfLocked);
    }

    [Fact]
    public async Task TheListFollowsTheHostAndNextMonitorGoesRound()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenScreensAsync(screenServer, null, TwoMonitors());
        await session.WaitForAsync(() => session.MonitorStates.Count > 0);
        Assert.Equal(0, session.MonitorStates[^1].Shown);

        // A third monitor came; the host says the list.
        var three = TwoMonitors();
        three.Add(FakeDeskScreenServer.Monitor(2, 1920, 1200, primary: false, left: 1920));
        await FakeDeskScreenServer.MonitorsChanged(session.Far, 0, three);
        await session.WaitForAsync(() => session.Screen.Monitors.Monitors.Count == 3);

        Assert.Equal(1, session.Screen.NextMonitor(1));
        Assert.Equal(1, (await session.NextOfAsync("screen.config")).Data["monitor"]!.GetValue<int>());
        await FakeDeskScreenServer.Shown(session.Far, 1, 1280, 1024);
        await session.WaitForAsync(() => session.Screen.Monitors.Shown == 1);
        Assert.Equal(0, session.Screen.NextMonitor(-1));
        await FakeDeskScreenServer.Shown(session.Far, 0, 1920, 1080);
        await session.WaitForAsync(() => session.Screen.Monitors.Shown == 0);
        Assert.Equal(2, session.Screen.NextMonitor(-1));

        // A screen.monitor without the list changes the size of the one shown; the Windows session it is of is kept.
        await FakeDeskScreenServer.Shown(session.Far, 2, 1600, 900, sessionKind: ScreenFrames.SessionRdp);
        await session.WaitForAsync(() => session.Screen.Monitors.Shown == 2);
        Assert.Equal("3: 1600×900", session.Screen.Monitors.Monitors[2].Label);
        Assert.Equal(ScreenFrames.SessionRdp, session.Screen.SessionKind);
    }

    private static async Task<int> AskedMonitorAsync(ScreenSession session) =>
        (await session.NextOfAsync("screen.config", data => data["monitor"] is JsonValue)).Data["monitor"]!.GetValue<int>();

    [Fact]
    public async Task AllMonitorsAreChosenLikeOneWhereTheHostOffersThem()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenScreensAsync(screenServer, null, TwoMonitors(), allMonitors: true);
        await session.WaitForAsync(() => session.Screen.Monitors.AllOffered);
        Assert.False(session.Screen.Monitors.ShowsAll);
        Assert.True(session.Screen.ChooseMonitor(ScreenFrames.AllMonitors));
        Assert.Equal(ScreenFrames.AllMonitors, await AskedMonitorAsync(session));
        Assert.Equal(ScreenFrames.AllMonitors, session.Screen.ChosenMonitor);
        await FakeDeskScreenServer.ShownAll(session.Far, 3200, 1080, TwoMonitors());
        await session.WaitForAsync(() => session.Screen.Monitors.ShowsAll);

        // The mouse moves in the whole picture.
        session.Screen.Input(MoveAt(3000, 500));
        var move = (await session.NextOfAsync("screen.input")).Data;
        Assert.Equal((3000d, 3200d, 1080d), (move["x"]!.GetValue<double>(), move[ScreenFrames.MoveWidth]!.GetValue<double>(), move[ScreenFrames.MoveHeight]!.GetValue<double>()));

        // From all to a single one: the first, or the last.
        Assert.Equal(1, session.Screen.NextMonitor(-1));
        Assert.Equal(1, await AskedMonitorAsync(session));
        await FakeDeskScreenServer.ShownAll(session.Far, 3200, 1080, TwoMonitors());
        await session.WaitForAsync(() => session.Screen.Monitors.ShowsAll);
        Assert.Equal(0, session.Screen.NextMonitor(1));

        // One monitor left: nothing to put together.
        await FakeDeskScreenServer.MonitorsChanged(session.Far, 0, FakeDeskScreenServer.Monitors(FakeDeskScreenServer.Monitor(0, 1920, 1080, primary: true)));
        await session.WaitForAsync(() => session.Screen.Monitors.Monitors.Count == 1);
        Assert.False(session.Screen.Monitors.AllOffered);
        Assert.False(session.Screen.ChooseMonitor(ScreenFrames.AllMonitors));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AllMonitorsRememberedGoWithTheAddressAndAreAskedForAgainOnlyWhereOffered(bool offered)
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        // The host shows the primary one: a server between did not pass "all" on, or the host does not know it.
        await using var session = await OpenScreensAsync(screenServer, new DeskScreenOptions(Mark, ChosenMonitor: ScreenFrames.AllMonitors), TwoMonitors(), allMonitors: offered);
        Assert.Equal("-2", LoopbackCallback.ParseQuery(screenServer.Asked!.Query.TrimStart('?'))["monitor"]);
        if (offered)
        {
            Assert.Equal(ScreenFrames.AllMonitors, await AskedMonitorAsync(session));
            return;
        }

        // Nothing is asked for: the first message that reaches the host after the mark is this move.
        session.Screen.Input(MoveAt(5, 5));
        (string Op, JsonObject Data) next;
        do
        {
            next = await session.NextAsync();
            Assert.Null(next.Data["monitor"]);
        }
        while (next.Op != "screen.input");
        Assert.False(session.Screen.ChooseMonitor(ScreenFrames.AllMonitors));
    }

    [Fact]
    public async Task AllMonitorsWiderThanAVideoKeepTheVideosSizeAndThePointerIsInIt()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        var three = FakeDeskScreenServer.Monitors(FakeDeskScreenServer.Monitor(0, 3840, 2160, primary: true), FakeDeskScreenServer.Monitor(1, 3840, 2160, false, 3840), FakeDeskScreenServer.Monitor(2, 3840, 2160, false, -3840));
        await using var session = await OpenScreensAsync(screenServer, null, three, width: 3840, height: 2160, allMonitors: true);
        await FakeDeskScreenServer.ShownAll(session.Far, 11520, 2160, (JsonArray)three.DeepClone(), 4096, 768);
        await session.WaitForAsync(() => session.Screen.Monitors.ShowsAll);
        Assert.True(session.Screen.WithFrame((_, _, width, height) => Assert.Equal((4096, 768), (width, height))));

        await FakeDeskScreenServer.Send(session.Far, "screen.pointer", new() { ["x"] = 5760, ["y"] = 1080, ["visible"] = true });
        await session.WaitForAsync(() => session.Pointers.Count == 1);
        Assert.Equal(new DeskPointer(2048, 384, true), session.Pointers[0]);

        // A single monitor again: its own size, the pointer as it is said.
        await FakeDeskScreenServer.Shown(session.Far, 0, 3840, 2160, (JsonArray)three.DeepClone());
        await session.WaitForAsync(() => session.Screen.Monitors.Shown == 0);
        await FakeDeskScreenServer.Send(session.Far, "screen.pointer", new() { ["x"] = 100, ["y"] = 50, ["visible"] = true });
        await session.WaitForAsync(() => session.Pointers.Count == 2);
        Assert.Equal(new DeskPointer(100, 50, true), session.Pointers[1]);
    }

    [Fact]
    public async Task ThePointersPlaceGoesToTheView()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenScreensAsync(screenServer, null, TwoMonitors(), mode: DeskModes.View);
        await FakeDeskScreenServer.Send(session.Far, "screen.pointer", new() { ["x"] = 100, ["y"] = 50, ["visible"] = true });
        await FakeDeskScreenServer.Send(session.Far, "screen.pointer", new() { ["x"] = 101, ["y"] = 51, ["visible"] = false });
        await session.WaitForAsync(() => session.Pointers.Count == 2);
        Assert.Equal(new[] { new DeskPointer(100, 50, true), new DeskPointer(101, 51, false) }, session.Pointers);
    }

    [Fact]
    public async Task MatAgentsPngShapeWithoutAFormatReachesTheViewAndDefaultForgetsIt()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenScreensAsync(screenServer, null, TwoMonitors(), mode: DeskModes.View);
        var pixels = CursorShape.Pattern(12, 20);

        // As Mat.Agent sends it (agent 0.21, "Diesen PC freigeben", QuickDesk): a PNG, the hotspot as x/y - no format, width or height.
        await FakeDeskScreenServer.Send(session.Far, "screen.cursor", new() { ["x"] = 3, ["y"] = 5 }, CursorShape.Png(pixels, 12, 20));
        // Matgate's RDP session: RGBA with its size.
        await FakeDeskScreenServer.Send(session.Far, "screen.cursor", new() { ["format"] = "rgba", ["x"] = 1, ["y"] = 1, ["width"] = 2, ["height"] = 1 }, [1, 2, 3, 4, 5, 6, 7, 8]);
        // The plain arrow, and a payload that is no PNG: both the arrow.
        await FakeDeskScreenServer.Send(session.Far, "screen.cursor", new() { ["format"] = "default" });
        await FakeDeskScreenServer.Send(session.Far, "screen.cursor", new() { ["x"] = 0, ["y"] = 0 }, [1, 2, 3]);
        await session.WaitForAsync(() => { lock (session.Host.Cursors) { return session.Host.Cursors.Count == 4; } });
        var cursors = session.Host.Cursors;
        Assert.Equal((3, 5, 12, 20), (cursors[0].HotX, cursors[0].HotY, cursors[0].Width, cursors[0].Height));
        Assert.Equal(pixels, cursors[0].Rgba);
        Assert.Equal((1, 1, 2, 1), (cursors[1].HotX, cursors[1].HotY, cursors[1].Width, cursors[1].Height));
        Assert.Null(cursors[2].Rgba);
        Assert.Null(cursors[3].Rgba);
    }

    [Fact]
    public void ThePngReaderTakesEveryFilterAndRefusesWhatItCannotRead()
    {
        var pixels = CursorShape.Pattern(9, 11);
        Assert.True(CursorPng.TryDecode(CursorShape.Png(pixels, 9, 11, mixedFilters: true), out var width, out var height, out var rgba));
        Assert.Equal((9, 11), (width, height));
        Assert.Equal(pixels, rgba);

        var png = CursorShape.Png(pixels, 9, 11);
        Assert.False(CursorPng.TryDecode(png.AsSpan(0, png.Length / 2), out _, out _, out _));
        Assert.False(CursorPng.TryDecode([.. png.Take(8), .. new byte[40]], out _, out _, out _));
        Assert.False(CursorPng.TryDecode(CursorShape.Png(CursorShape.Pattern(CursorPng.MaxSide + 1, 1), CursorPng.MaxSide + 1, 1), out _, out _, out _));
    }

    [Fact]
    public void TheChosenMonitorIsRememberedPerComputer()
    {
        using var data = new TestData();
        var server = Guid.NewGuid();
        Assert.Null(DeskMonitorChoices.For(server, "482915307"));
        DeskMonitorChoices.Remember(server, "482915307", 1);
        DeskMonitorChoices.Remember(server, "111222333", 0);
        DeskMonitorChoices.Remember(server, "482915307", 2);
        Assert.Equal(2, DeskMonitorChoices.For(server, "482915307"));
        Assert.Equal(0, DeskMonitorChoices.For(server, "111222333"));
        Assert.Null(DeskMonitorChoices.For(Guid.NewGuid(), "482915307"));
        Assert.Equal(2, SettingsService.Get().MonitorChoices.Count);
        DeskMonitorChoices.Remember(server, "482915307", ScreenFrames.AllMonitors);
        Assert.Equal(ScreenFrames.AllMonitors, DeskMonitorChoices.For(server, "482915307"));
        DeskMonitorChoices.Remember(server, "111222333", -1);
        Assert.Null(DeskMonitorChoices.For(server, "111222333"));

        // Remembered by the app like the window size: also under a locked configuration.
        SettingsService.Remember(settings => settings);
    }
}

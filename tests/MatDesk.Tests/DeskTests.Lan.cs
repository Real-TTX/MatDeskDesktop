using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent;
using Matgate.Agent.Desk;
using Matgate.Display.Video;
using MatDesk.Core.Business;

namespace MatDesk.Tests;

/// <summary>
/// Step 15 (docs/thixdesk-plan.md in Matgate): PyroWave over a direct connection in the local network, the viewer's side - against the fake host, on 127.0.0.1
/// (<see cref="DeskLanAddresses.AllowLoopback"/>), so no firewall asks. The picture itself needs a graphics card: where PyroWave runs, the fake host encodes a real
/// picture; elsewhere it sends one the decoder cannot open, and the session still acknowledges it on the direct connection.
/// </summary>
public sealed partial class DeskTests
{
    private static void LanOnLoopback()
    {
        DeskLanAddresses.AllowLoopback = true;
        DeskScreen.OpenLanListener = () => DeskLanListener.Open(["127.0.0.1"], IPAddress.Loopback);
        DeskScreen.PyrowaveProblem = () => null;
    }

    private static Task SendMonitor(WebSocket far, string session, string picture, int width = 1280, int height = 720) =>
        FakeDeskScreenServer.Send(far, "screen.monitor", new JsonObject
        {
            ["session"] = session,
            ["monitor"] = 0,
            ["width"] = width,
            ["height"] = height,
            ["videoWidth"] = width,
            ["videoHeight"] = height,
            ["picture"] = picture,
        });

    [Fact]
    public async Task PyrowaveInTheSettingsAsksForTheDirectConnectionAndThePicturesAndInputGoThere()
    {
        using var data = new TestData();
        LanOnLoopback();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenScreensAsync(screenServer, new DeskScreenOptions(Picture: DeskApi.PicturePyrowave, Quality: "balanced"), null, width: 1280, height: 720);
        Assert.True(session.Screen.WantsLan);

        // The request: this computer listens and says where; the host gets the quality the bar has.
        var (_, asked) = await session.NextOfAsync(DeskLanOps.Request);
        var request = asked.Deserialize<DeskLanRequest>(DeskApi.Json)!;
        Assert.Equal(session.Id, request.Session);
        Assert.Equal("balanced", request.Quality);
        Assert.NotNull(request.Listen);
        Assert.Null(request.Listen!.Problem());

        // The host (QuickDesk: it does not listen) offers nothing and dials.
        await FakeDeskScreenServer.Send(session.Far, DeskLanOps.Offer, new JsonObject { ["session"] = session.Id });
        using var host = await DeskLan.DialAsync(request.Listen, session.Id, CancellationToken.None);
        Assert.NotNull(host);
        await FakeDeskScreenServer.Send(session.Far, DeskLanOps.State, new JsonObject { ["session"] = session.Id, ["state"] = DeskLanStates.Direct });
        await SendMonitor(session.Far, session.Id, DeskApi.PicturePyrowave);
        await session.WaitForAsync(() => session.Screen.IsDirect);
        Assert.Equal("PyroWave", session.Screen.PictureName);
        Assert.Contains("direkt im LAN mit 127.0.0.1", session.Screen.PictureText, StringComparison.Ordinal);

        // A picture on the direct connection: decoded where PyroWave runs, acknowledged on the direct connection either way.
        byte[] payload;
        if (Pyrowave.Available)
        {
            using var encoder = new PyrowaveEncoder(1280, 720);
            var nv12 = new byte[1280 * 720 * 3 / 2];
            Array.Fill(nv12, (byte)120);
            payload = encoder.Encode(nv12, Pyrowave.BytesPerPicture(1280, 720, 200_000_000, 60));
        }
        else
        {
            payload = [4, 0, 0, 0, 1, 2, 3, 4];
        }

        var dirtyBefore = session.Host.Dirty.Count;
        await host!.SendAsync(new AgentFrame
        {
            Kind = "evt",
            Op = "screen.video",
            Data = new JsonObject { ["session"] = session.Id, ["seq"] = 7L, ["key"] = true, ["width"] = 1280, ["height"] = 720, ["picture"] = DeskApi.PicturePyrowave },
            Payload = payload,
        });
        var ack = await host.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("screen.ack", ack!.Op);
        Assert.Equal(7, ack.Long("seq"));
        Assert.Equal(session.Id, ack.Text("session"));
        if (Pyrowave.Available)
        {
            await session.WaitForAsync(() => session.Host.Dirty.Count > dirtyBefore);
        }

        // Input goes on the direct connection too, not over the server.
        session.Screen.Input(MoveAt(10, 20));
        var input = await host.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("screen.input", input!.Op);
        Assert.Equal(10, (int)input.Data!["x"]!.GetValue<double>());

        // The host's side ends it: back to the server's picture, the reason in words.
        host.Dispose();
        await FakeDeskScreenServer.Send(session.Far, DeskLanOps.State, new JsonObject { ["session"] = session.Id, ["state"] = DeskLanStates.Ended, ["reason"] = DeskLanReasons.Lost });
        await SendMonitor(session.Far, session.Id, DeskApi.PictureH264);
        await session.WaitForAsync(() => !session.Screen.IsDirect && session.Screen.PictureFormat != DeskApi.PicturePyrowave);
        Assert.Equal(DeskLanWords.Reason(DeskLanReasons.Lost), session.Screen.LanNote);
        Assert.Contains("PyroWave: die Direktverbindung ist abgerissen", session.Screen.PictureText, StringComparison.Ordinal);

        // Input over the server again.
        session.Screen.Input(MoveAt(30, 40));
        var (_, again) = await session.NextOfAsync("screen.input");
        Assert.Equal(30, (int)again["x"]!.GetValue<double>());
    }

    [Fact]
    public async Task TheHostCanBeDialedAndARefusalIsSaidInWords()
    {
        using var data = new TestData();
        LanOnLoopback();
        DeskScreen.OpenLanListener = () => null; // this computer does not listen: it dials the host
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenScreensAsync(screenServer, new DeskScreenOptions(Picture: DeskApi.PicturePyrowave), null, width: 1280, height: 720);
        var (_, asked) = await session.NextOfAsync(DeskLanOps.Request);
        Assert.Null(asked["listen"]);

        using var listener = DeskLanListener.Open(["127.0.0.1"], IPAddress.Loopback)!;
        var accepting = listener.AcceptAsync(session.Id, CancellationToken.None);
        await FakeDeskScreenServer.Send(session.Far, DeskLanOps.Offer, JsonSerializer.SerializeToNode(new DeskLanOffer(session.Id, listener.Endpoint), DeskApi.Json)!.AsObject());
        using var connection = await accepting.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(connection);
        await session.WaitForAsync(() => session.Screen.DirectPeer is not null);

        // The codec does not run at the host: it says so; the connection goes, the words stay.
        await FakeDeskScreenServer.Send(session.Far, DeskLanOps.State, new JsonObject { ["session"] = session.Id, ["state"] = DeskLanStates.Unavailable, ["reason"] = DeskLanReasons.Codec });
        await session.WaitForAsync(() => session.Screen.DirectPeer is null);
        Assert.Equal(DeskLanWords.Reason(DeskLanReasons.Codec), session.Screen.LanNote);
    }

    [Fact]
    public async Task WithoutTheWishNothingIsAskedAndInputGoesOverTheServer()
    {
        using var data = new TestData();
        LanOnLoopback();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var plain = await OpenScreensAsync(screenServer, new DeskScreenOptions(Picture: DeskApi.PictureH264), null);
        Assert.False(plain.Screen.WantsLan);
        plain.Screen.Input(MoveAt(1, 1));
        var (op, _) = await plain.NextOfAsync("screen.input");
        Assert.Equal("screen.input", op);
        Assert.Null(plain.Screen.LanNote);
    }

    [Fact]
    public async Task AnOlderHostThatNeverAnswersEndsInWords()
    {
        using var data = new TestData();
        LanOnLoopback();
        DeskScreen.LanOfferWait = TimeSpan.FromMilliseconds(300);
        try
        {
            using var screenServer = FakeDeskScreenServer.Install();
            await using var older = await OpenScreensAsync(screenServer, new DeskScreenOptions(Picture: DeskApi.PicturePyrowave), null);
            await older.NextOfAsync(DeskLanOps.Request);
            await older.WaitForAsync(() => older.Screen.LanNote == DeskLanWords.HostWithout);
        }
        finally
        {
            DeskScreen.LanOfferWait = TimeSpan.FromSeconds(15);
        }
    }

    [Fact]
    public async Task AServerWithoutLanIsNotEvenAsked()
    {
        using var data = new TestData();
        LanOnLoopback();
        using var screenServer = FakeDeskScreenServer.Install();
        var server = new FakeDeskServer { Info = new DeskInfo(1, DeskApi.KindMatgate, "Alt", "0.80.0", true, [.. DeskApi.Features.Where(feature => feature != DeskApi.FeatureLan)]) };
        await using var old = await OpenScreensAsync(screenServer, new DeskScreenOptions(Picture: DeskApi.PicturePyrowave), null, account: await SignedInAsync(server));
        await old.WaitForAsync(() => old.Screen.LanNote == DeskLanWords.ServerWithout);
    }
}

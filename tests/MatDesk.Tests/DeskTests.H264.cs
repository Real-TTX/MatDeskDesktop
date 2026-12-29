using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using Matgate.Display.Video;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Tests;

/// <summary>
/// H.264 in the viewer (docs/matdesk-plan.md, step 9.1): the session asks for <c>picture=h264</c> when the decoder is there and the server carries it, decodes
/// <c>screen.video</c> with Cisco's OpenH264, and falls back to tiles. The streams are made by hand (<see cref="H264PcmStream"/>: raw samples, so the pixels
/// are known); the decoder library is Cisco's own binary, fetched once into the temp folder (these tests need the network the first time, and fail without it).
/// </summary>
public sealed partial class DeskTests
{
    private static readonly SemaphoreSlim LibraryGate = new(1, 1);

    private static async Task<string> DecoderAsync()
    {
        if (Environment.GetEnvironmentVariable("MATGATE_OPENH264_DECODER") is { Length: > 0 } given)
        {
            return given;
        }

        await LibraryGate.WaitAsync();
        try
        {
            return await OpenH264Binary.EnsureAsync(Path.Combine(Path.GetTempPath(), "matdesk-tests-openh264"));
        }
        finally
        {
            LibraryGate.Release();
        }
    }

    // Grey picture, luma growing to the right, chroma neutral.
    private static (byte[] Y, byte[] U, byte[] V) Grey(int width, int height, int offset = 0)
    {
        var y = new byte[width * height];
        for (var row = 0; row < height; row++)
        {
            for (var column = 0; column < width; column++)
            {
                y[row * width + column] = (byte)(40 + offset + column * 4 % 150);
            }
        }

        var chroma = new byte[width / 2 * (height / 2)];
        Array.Fill(chroma, (byte)128);
        return (y, chroma, chroma);
    }

    private static byte ExpectedGrey(byte luma) => (byte)Math.Round((luma - 16) * 255.0 / 219);

    private static JsonObject Video(long sequence, bool key, int width, int height) =>
        new() { ["seq"] = sequence, ["key"] = key, ["width"] = width, ["height"] = height };

    [FactNotOnLinux("Cisco's H.264 library is not loaded on Linux yet: the picture comes as tiles")]
    public async Task WithTheDecoderAndAServerThatCarriesItTheSessionAsksForH264AndShowsTheVideo()
    {
        var library = await DecoderAsync();
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        const int width = 64;
        const int height = 32;
        await using var session = await OpenAsync(
            new FakeDeskServer(), screenServer, h264Library: library, width: width, height: height,
            monitor: new() { ["width"] = width, ["height"] = height, ["videoWidth"] = width, ["videoHeight"] = height, ["picture"] = DeskApi.PictureH264 });

        var query = LoopbackCallback.ParseQuery(screenServer.Asked!.Query.TrimStart('?'));
        Assert.Equal("h264", query["picture"]);
        Assert.Equal(DeskApi.PictureH264, session.Screen.PictureFormat);
        Assert.Equal("H.264", session.Screen.PictureName);
        Assert.StartsWith("H.264 (OpenH264 2.", session.Screen.PictureText, StringComparison.Ordinal);

        // A key picture: decoded into the frame, the whole of it drawn, acknowledged.
        var stream = new H264PcmStream(width, height);
        var (y, u, v) = Grey(width, height);
        await FakeDeskScreenServer.Send(session.Far, "screen.video", Video(1, true, width, height), stream.KeyPicture(y, u, v));
        Assert.Equal(("screen.ack", 1L), await AckAsync(session.Far));
        Assert.Equal((0, 0, width, height), session.Host.Dirty.Last());
        byte[]? frame = null;
        Assert.True(session.Screen.WithFrame((bgrx, stride, w, h) => frame = bgrx.Slice(0, stride).ToArray()));
        for (var column = 0; column < width; column++)
        {
            var expected = ExpectedGrey(y[column]);
            Assert.InRange(Math.Abs(frame![column * 4 + 1] - expected), 0, 2);
            Assert.Equal(255, frame[column * 4 + 3]);
        }

        // A following picture changes one macroblock.
        var (y2, u2, v2) = Grey(width, height, 60);
        await FakeDeskScreenServer.Send(session.Far, "screen.video", Video(2, false, width, height), stream.Changed([1], y2, u2, v2));
        Assert.Equal(("screen.ack", 2L), await AckAsync(session.Far));
        Assert.True(session.Screen.WithFrame((bgrx, stride, w, h) => frame = bgrx.Slice(0, stride).ToArray()));
        Assert.InRange(Math.Abs(frame![0 * 4 + 1] - ExpectedGrey(y[0])), 0, 2);
        Assert.InRange(Math.Abs(frame[16 * 4 + 1] - ExpectedGrey(y2[16])), 0, 2);
        Assert.True(session.Screen.BytesReceived > 0);
        Assert.Equal(DeskApi.PictureH264, session.Screen.PictureFormat);
    }

    [FactNotOnLinux("Cisco's H.264 library is not loaded on Linux yet: the picture comes as tiles")]
    public async Task AVideoThatTheHostMadeSmallerIsStretchedToTheScreenTheMouseMovesIn()
    {
        var library = await DecoderAsync();
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenAsync(
            new FakeDeskServer(), screenServer, h264Library: library, width: 64, height: 32,
            monitor: new() { ["width"] = 64, ["height"] = 32, ["videoWidth"] = 32, ["videoHeight"] = 16, ["picture"] = DeskApi.PictureH264 });

        var (y, u, v) = Grey(32, 16);
        await FakeDeskScreenServer.Send(session.Far, "screen.video", Video(1, true, 32, 16), new H264PcmStream(32, 16).KeyPicture(y, u, v));
        Assert.Equal(("screen.ack", 1L), await AckAsync(session.Far));

        Assert.Equal((0, 0, 64, 32), session.Host.Dirty.Last());
        byte[]? frame = null;
        Assert.True(session.Screen.WithFrame((bgrx, stride, w, h) =>
        {
            Assert.Equal((64, 32), (w, h));
            frame = bgrx.Slice(0, stride).ToArray();
        }));
        // Two pixels of the screen for each pixel of the video.
        Assert.Equal(frame![10 * 4], frame[11 * 4]);
        Assert.InRange(Math.Abs(frame[40 * 4 + 1] - ExpectedGrey(y[20])), 0, 2);
    }


    [Fact]
    public async Task AServerThatDoesNotListH264GetsTilesEvenWithTheDecoder()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        var fake = new FakeDeskServer { Info = new DeskInfo(1, DeskApi.KindMatgate, "Matgate alt", "0.67.0", true, [DeskApi.FeatureScreen, DeskApi.FeatureClipboard]) };

        // The library is never opened for such a server: any path will do.
        await using var session = await OpenAsync(fake, screenServer, h264Library: "does-not-exist.dll");

        Assert.Equal("tiles", LoopbackCallback.ParseQuery(screenServer.Asked!.Query.TrimStart('?'))["picture"]);
        Assert.Equal(DeskApi.PictureTiles, session.Screen.PictureFormat);
        Assert.Contains("der Server bietet H.264 nicht an", session.Screen.PictureText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AServerThatAnswersItsInfoTooSlowlyGetsTilesAndTheSessionStillOpens()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        var before = DeskScreen.FeaturesWait;
        DeskScreen.FeaturesWait = TimeSpan.FromMilliseconds(200);
        try
        {
            // The library is never opened: the info does not come in time.
            await using var session = await OpenAsync(new FakeDeskServer(), screenServer, h264Library: "does-not-exist.dll", slowInfo: TimeSpan.FromSeconds(30));

            Assert.Equal("tiles", LoopbackCallback.ParseQuery(screenServer.Asked!.Query.TrimStart('?'))["picture"]);
            Assert.Equal(DeskApi.PictureTiles, session.Screen.PictureFormat);
            Assert.Contains("nicht rechtzeitig", session.Screen.PictureText, StringComparison.Ordinal);
        }
        finally
        {
            DeskScreen.FeaturesWait = before;
        }
    }

    [Fact]
    public async Task ALibraryThatDoesNotOpenIsNoReasonToFailTheSessionItGetsTiles()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        var broken = Path.Combine(data.Folder, "openh264.dll");
        File.WriteAllText(broken, "not a library");

        await using var session = await OpenAsync(new FakeDeskServer(), screenServer, h264Library: broken);

        Assert.Equal("tiles", LoopbackCallback.ParseQuery(screenServer.Asked!.Query.TrimStart('?'))["picture"]);
        Assert.Equal("Kacheln", session.Screen.PictureName);
        Assert.Contains("Decoder ließ sich nicht öffnen", session.Screen.PictureText, StringComparison.Ordinal);
        Assert.Equal(H264State.Failed, H264Codec.State);
    }

    [Fact]
    public async Task WithoutADecoderTheSessionAsksForTilesAsBefore()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenAsync(new FakeDeskServer(), screenServer);

        Assert.Equal("tiles", LoopbackCallback.ParseQuery(screenServer.Asked!.Query.TrimStart('?'))["picture"]);
        Assert.Equal("Kacheln (verlustfrei)", session.Screen.PictureText);
    }

    [FactNotOnLinux("Cisco's H.264 library is not loaded on Linux yet: the picture comes as tiles")]
    public async Task AHostWithoutAnH264EncoderSaysTilesAndTheDecoderIsLetGo()
    {
        var library = await DecoderAsync();
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenAsync(new FakeDeskServer(), screenServer, h264Library: library);
        Assert.Equal(DeskApi.PictureH264, session.Screen.PictureFormat);

        // The monitor event says which picture the host really makes.
        await FakeDeskScreenServer.Send(session.Far, "screen.monitor", new() { ["width"] = 4, ["height"] = 2, ["picture"] = DeskApi.PictureTiles });
        await session.WaitForAsync(() => session.Screen.PictureFormat == DeskApi.PictureTiles);
        Assert.Contains("keinen H.264-Encoder", session.Screen.PictureText, StringComparison.Ordinal);

        // Tiles are drawn as always.
        var pixels = new byte[] { 1, 2, 3, 0, 4, 5, 6, 0 };
        await FakeDeskScreenServer.Send(
            session.Far, ScreenTiles.Op,
            new() { ["seq"] = 7, ["format"] = ScreenTiles.Format, ["x"] = 1, ["y"] = 1, ["width"] = 2, ["height"] = 1, ["screenWidth"] = 4, ["screenHeight"] = 2 },
            ScreenTiles.Pack(pixels, 8, 0, 0, 2, 1));
        Assert.Equal(("screen.ack", 7L), await AckAsync(session.Far));
        Assert.Equal((1, 1, 2, 1), session.Host.Dirty.Single());
    }

    [FactNotOnLinux("Cisco's H.264 library is not loaded on Linux yet: the picture comes as tiles")]
    public async Task PicturesThatCannotBeDecodedAskForAKeyFrameAndThenGoBackToTiles()
    {
        var library = await DecoderAsync();
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenAsync(new FakeDeskServer(), screenServer, h264Library: library, width: 64, height: 32);

        // Not a key frame, not even H.264: each one is acknowledged (the host waits for that), the first asks for a key frame.
        var noise = new byte[400];
        new Random(5).NextBytes(noise);
        await FakeDeskScreenServer.Send(session.Far, "screen.video", Video(1, false, 64, 32), noise);
        var messages = new List<string>();
        for (var count = 0; count < 2; count++)
        {
            messages.Add((await FakeDeskScreenServer.Receive(session.Far)).Op);
        }

        Assert.Equal(["screen.ack", "screen.key"], messages.Order());
        Assert.Equal(DeskApi.PictureH264, session.Screen.PictureFormat);

        // And when it goes on: the session tells the host to make tiles, and says why.
        for (var sequence = 2; sequence <= 8; sequence++)
        {
            await FakeDeskScreenServer.Send(session.Far, "screen.video", Video(sequence, false, 64, 32), noise);
        }

        JsonObject? config = null;
        for (var count = 0; count < 20 && config is null; count++)
        {
            var (op, body) = await FakeDeskScreenServer.Receive(session.Far);
            if (op == "screen.config")
            {
                config = body;
            }
        }

        Assert.Equal(DeskApi.PictureTiles, config!["picture"]!.GetValue<string>());
        Assert.Equal(DeskApi.PictureTiles, session.Screen.PictureFormat);
        Assert.Contains("nicht dekodieren", session.Screen.PictureText, StringComparison.Ordinal);
    }

    // ---- the decoder as a business service

    [Fact]
    public async Task TheDecoderIsFetchedOnceTheFirstTimeAndNotWhileSwitchedOff()
    {
        using var data = new TestData();
        var fetches = 0;
        var made = Path.Combine(data.Folder, "codecs", "fake.dll");
        H264Codec.FetchForTests = (folder, _) =>
        {
            fetches++;
            Directory.CreateDirectory(folder);
            File.WriteAllText(made, "x");
            return Task.FromResult(made);
        };

        Assert.Equal(H264State.NotFetched, H264Codec.State);
        Assert.True(H264Codec.NeedsFetch);
        Assert.Equal(made, await H264Codec.PrepareAsync(CancellationToken.None));
        Assert.Equal(1, fetches);

        // Switched off: no fetch, no library.
        SettingsService.Update(settings => settings with { SessionH264 = false });
        Assert.Equal(H264State.Off, H264Codec.State);
        Assert.Null(await H264Codec.PrepareAsync(CancellationToken.None));
        Assert.Equal(1, fetches);
        Assert.False(H264Codec.NeedsFetch);
    }

    [Fact]
    public async Task AFailedFetchGivesTilesWithAReasonAndIsNotTriedAgainAtOnce()
    {
        using var data = new TestData();
        var tries = 0;
        H264Codec.FetchForTests = (_, _) =>
        {
            tries++;
            throw new HttpRequestException("Ciscos Server ist nicht erreichbar");
        };

        Assert.Null(await H264Codec.PrepareAsync(CancellationToken.None));
        Assert.Equal(H264State.Failed, H264Codec.State);
        Assert.Contains("nicht erreichbar", H264Codec.Problem, StringComparison.Ordinal);
        Assert.Contains("nicht erreichbar", H264Codec.StateText, StringComparison.Ordinal);

        // The next sessions do not wait for the network again.
        Assert.Null(await H264Codec.PrepareAsync(CancellationToken.None));
        Assert.Equal(1, tries);
    }

    [Fact]
    public void TheNoticeAndTheLicenceAreCiscosWords()
    {
        Assert.Equal("OpenH264 Video Codec provided by Cisco Systems, Inc.", H264Codec.Notice);
        Assert.Contains(H264Codec.Notice, H264Codec.LicenseText, StringComparison.Ordinal);
        Assert.StartsWith("https://", H264Codec.LicenseAddress, StringComparison.Ordinal);
    }

    [Fact]
    public void H264IsOnByDefaultAndTheSettingIsKept()
    {
        using var data = new TestData();
        Assert.True(new AppSettings().SessionH264);
        Assert.True(SettingsService.Get().SessionH264);
        SettingsService.Update(settings => settings with { SessionH264 = false });
        Assert.False(SettingsService.Get().SessionH264);
    }
}

using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using ThixDesk.Core.Business;
using ThixDesk.Core.Infrastructure;
using ThixDesk.Core.Models;

namespace ThixDesk.Tests;

/// <summary>Clipboard, sound and files in a desk session (docs/thixdesk-plan.md, step 9.2 and 9.5): the fake plays the host as Mat.Agent's DeskGate does.</summary>
public sealed partial class DeskTests
{
    private sealed class OpenSession(DeskScreen screen, WebSocket far, RecordingHost host, List<DeskCapabilities> changes, string id) : IAsyncDisposable
    {
        public DeskScreen Screen { get; } = screen;

        public WebSocket Far { get; } = far;

        public RecordingHost Host { get; } = host;

        public List<DeskCapabilities> Changes { get; } = changes;

        public string Id { get; } = id;

        public ValueTask DisposeAsync() => Screen.DisposeAsync();

        /// <summary>The host says what it allows (as DeskGate does when the screen opens and when its person switches something).</summary>
        public Task Features(bool clipboard, bool files, bool audio, long maxFileBytes = 2L << 30, int maxFiles = 100) =>
            FakeDeskScreenServer.Send(Far, DeskSessionOps.Features, JsonSerializer.SerializeToNode(new DeskSessionFeatures(Id, clipboard, files, audio, maxFileBytes, maxFiles), DeskApi.Json)!.AsObject());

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

    // A session that is open: no password, the person said yes, the picture is there; the host's word on what it allows comes when the test sends it.
    private static async Task<OpenSession> OpenAsync(FakeDeskServer fake, FakeDeskScreenServer screenServer, Action<RecordingHost>? prepare = null, string? h264Library = null, int width = 4, int height = 2, JsonObject? monitor = null, TimeSpan? slowInfo = null)
    {
        var account = await SignedInAsync(fake);
        if (slowInfo is { } slow)
        {
            fake.InfoDelay = slow;
        }

        var changes = new List<DeskCapabilities>();
        var (callbacks, _, _) = Callbacks(_ => null);
        var host = new RecordingHost();
        prepare?.Invoke(host);
        var screen = DeskScreen.For(TargetOf(account), 0, 0, host, new DeskScreenCallbacks
        {
            AskPassword = callbacks.AskPassword,
            PhaseChanged = callbacks.PhaseChanged,
            CapabilitiesChanged = changes.Add,
        }, h264Library);
        var connecting = screen.ConnectAsync(CancellationToken.None);
        var far = await screenServer.Far;
        var hello = await FakeDeskScreenServer.Receive(far);
        var id = hello.Data["session"]!.GetValue<string>();
        await FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["session"] = id, ["passwordRequired"] = false });
        await FakeDeskScreenServer.Send(far, DeskOps.Accepted, new() { ["session"] = id });
        await FakeDeskScreenServer.Send(far, "screen.ready", new() { ["width"] = width, ["height"] = height });
        if (monitor is not null)
        {
            await FakeDeskScreenServer.Send(far, "screen.monitor", monitor);
        }

        await connecting.WaitAsync(TimeSpan.FromSeconds(5));
        return new OpenSession(screen, far, host, changes, id);
    }

    [Fact]
    public async Task WhatTheHostAllowsIsWhatTheSessionCanDoAndItFollowsTheHostsPerson()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenAsync(new FakeDeskServer(), screenServer);

        // Nothing is allowed until the host says so (an older host never does).
        Assert.Equal(DeskCapabilities.None, session.Screen.Capabilities);
        Assert.False(session.Screen.ClipImages);
        Assert.False(session.Screen.Sound);

        await session.Features(clipboard: true, files: true, audio: false, maxFileBytes: 1000, maxFiles: 5);
        await session.WaitForAsync(() => session.Changes.Count == 1);
        Assert.Equal(new DeskCapabilities(true, true, false, 1000, 5), session.Screen.Capabilities);
        Assert.True(session.Screen.ClipImages);
        Assert.False(session.Screen.Sound);

        // The person at the host switches the clipboard off.
        await session.Features(clipboard: false, files: true, audio: false, maxFileBytes: 1000, maxFiles: 5);
        await session.WaitForAsync(() => session.Changes.Count == 2);
        Assert.False(session.Screen.Capabilities.Clipboard);
    }

    [Fact]
    public async Task AServerThatDoesNotCarryAFeatureTakesItAwayWhateverTheHostSays()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        var fake = new FakeDeskServer { Info = new DeskInfo(1, DeskApi.KindMatDesk, "MatDesk Labor", "0.1.0", true, [DeskApi.FeatureScreen, DeskApi.FeatureClipboard]) };
        await using var session = await OpenAsync(fake, screenServer);

        await session.Features(clipboard: true, files: true, audio: true);
        await session.WaitForAsync(() => session.Changes.Count == 1);

        Assert.Equal(new DeskCapabilities(true, false, false, 2L << 30, 100), session.Screen.Capabilities);
    }

    [Fact]
    public async Task TheClipboardGoesBothWaysOnlyWhileTheHostAllowsIt()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenAsync(new FakeDeskServer(), screenServer);

        // Not allowed yet: nothing is sent, nothing is taken.
        session.Screen.Clip("screen.clip.set", new JsonObject { ["paste"] = false }, "no"u8.ToArray());
        await FakeDeskScreenServer.Send(session.Far, "screen.clip", new() { ["session"] = session.Id, ["kind"] = "text" }, "ignored"u8.ToArray());
        await FakeDeskScreenServer.Send(session.Far, "screen.status", new() { ["state"] = "x", ["message"] = "marker" });
        await session.WaitForAsync(() => session.Host.Events.Count == 0 && session.Screen.BytesReceived > 0);

        await session.Features(clipboard: true, files: false, audio: false);
        await session.WaitForAsync(() => session.Changes.Count == 1);

        // This computer's text to the host.
        session.Screen.Clip("screen.clip.set", new JsonObject { ["paste"] = false }, "Hallo"u8.ToArray());
        var (op, sent, payload) = await FakeDeskScreenServer.ReceiveWithPayload(session.Far);
        Assert.Equal(("screen.clip.set", false, "Hallo"), (op, sent["paste"]!.GetValue<bool>(), System.Text.Encoding.UTF8.GetString(payload)));

        // The host's text to this computer - and a picture. Files of the host's clipboard are not passed on as files here (the host never sends them).
        await FakeDeskScreenServer.Send(session.Far, "screen.clip", new() { ["session"] = session.Id, ["kind"] = "text" }, "Servus"u8.ToArray());
        await FakeDeskScreenServer.Send(session.Far, "screen.clip", new() { ["session"] = session.Id, ["kind"] = "image" }, [1, 2, 3]);
        await session.WaitForAsync(() => session.Host.Events.Count == 2);
        Assert.Equal(("screen.clip", "text", "Servus"), (session.Host.Events[0].Op, session.Host.Events[0].Data["kind"]!.GetValue<string>(), System.Text.Encoding.UTF8.GetString(session.Host.Events[0].Payload)));
        Assert.Equal([1, 2, 3], session.Host.Events[1].Payload);

        // Switched off again at the host: this computer stops sending.
        await session.Features(clipboard: false, files: false, audio: false);
        await session.WaitForAsync(() => session.Changes.Count == 2);
        session.Screen.Clip("screen.clip.set", new JsonObject { ["paste"] = false }, "again"u8.ToArray());
        await FakeDeskScreenServer.Send(session.Far, "screen.clip", new() { ["session"] = session.Id, ["kind"] = "text" }, "late"u8.ToArray());
        await FakeDeskScreenServer.Send(session.Far, "screen.status", new() { ["state"] = "x" });
        await Task.Delay(100);
        Assert.Equal(2, session.Host.Events.Count);
    }

    [Fact]
    public async Task TheSoundIsAskedForOnlyWhenTheHostAllowsItAndPlaysAsPcm()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenAsync(new FakeDeskServer(), screenServer);

        // The wish comes first (a session opens with its switch on): nothing goes to a host that has not said it allows sound.
        session.Screen.SoundEnabled(true);
        await session.Features(clipboard: false, files: false, audio: true);

        // Now it is asked for - as a JSON boolean (the agent fails on a number) and as PCM.
        var (op, data1, _) = await FakeDeskScreenServer.ReceiveWithPayload(session.Far);
        Assert.Equal(("screen.audio", true, "pcm"), (op, data1["on"]!.GetValue<bool>(), data1["codec"]!.GetValue<string>()));
        Assert.Equal(JsonValueKind.True, data1["on"]!.GetValueKind());

        await FakeDeskScreenServer.Send(session.Far, "screen.audio", new() { ["session"] = session.Id, ["codec"] = "pcm" }, new byte[960 * 4]);
        await session.WaitForAsync(() => session.Host.Played.Count == 1);
        Assert.Equal((960 * 4, 48000, 2), (session.Host.Played[0].Pcm.Length, session.Host.Played[0].Rate, session.Host.Played[0].Channels));

        // Opus is not decoded here; it would not have been asked for.
        await FakeDeskScreenServer.Send(session.Far, "screen.audio", new() { ["session"] = session.Id, ["codec"] = "opus" }, new byte[100]);

        // Off again by the user.
        session.Screen.SoundEnabled(false);
        var off = await FakeDeskScreenServer.Receive(session.Far);
        Assert.Equal(("screen.audio", false), (off.Op, off.Data["on"]!.GetValue<bool>()));
        await FakeDeskScreenServer.Send(session.Far, "screen.audio", new() { ["session"] = session.Id, ["codec"] = "pcm" }, new byte[960 * 4]);
        await FakeDeskScreenServer.Send(session.Far, "screen.status", new() { ["state"] = "x" });
        await Task.Delay(100);
        Assert.Single(session.Host.Played);
    }

    [Fact]
    public async Task WhenTheHostSwitchesTheSoundOffAndOnAgainTheWishIsSentAgain()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenAsync(new FakeDeskServer(), screenServer);
        await session.Features(clipboard: false, files: false, audio: true);
        session.Screen.SoundEnabled(true);
        Assert.True((await FakeDeskScreenServer.Receive(session.Far)).Data["on"]!.GetValue<bool>());

        await session.Features(clipboard: false, files: false, audio: false);
        await session.WaitForAsync(() => !session.Screen.Capabilities.Audio);
        await session.Features(clipboard: false, files: false, audio: true);

        var again = await FakeDeskScreenServer.Receive(session.Far);
        Assert.Equal(("screen.audio", true), (again.Op, again.Data["on"]!.GetValue<bool>()));
    }

    // ---- files

    private static string TempFile(string name, byte[] bytes)
    {
        var path = Path.Combine(TestData.Current.Folder, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>The host's side of a transfer: reads begin, the pieces and end, then answers like DeskGate.</summary>
    private static async Task<(JsonObject Begin, List<byte[]> Pieces)> HostReceivesAsync(OpenSession session, bool answer = true)
    {
        var begin = await FakeDeskScreenServer.ReceiveWithPayload(session.Far);
        Assert.Equal("screen.clip.begin", begin.Op);
        var pieces = new List<byte[]>();
        while (true)
        {
            var next = await FakeDeskScreenServer.ReceiveWithPayload(session.Far);
            if (next.Op == "screen.clip.end")
            {
                Assert.Equal(begin.Data["id"]!.GetValue<string>(), next.Data["id"]!.GetValue<string>());
                break;
            }

            Assert.Equal("screen.clip.chunk", next.Op);
            pieces.Add(next.Payload);
        }

        if (answer)
        {
            var files = new JsonArray([.. begin.Data["files"]!.AsArray().Select(file => (JsonNode)new JsonObject { ["name"] = file!["name"]!.GetValue<string>(), ["size"] = file["size"]!.GetValue<long>() })]);
            await FakeDeskScreenServer.Send(session.Far, DeskSessionOps.FileDone, new() { ["session"] = session.Id, ["id"] = begin.Data["id"]!.GetValue<string>(), ["files"] = files });
        }

        return (begin.Data, pieces);
    }

    [Fact]
    public async Task FilesGoToTheDownloadsFolderOfTheHostInPiecesAndTheHostConfirmsThem()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenAsync(new FakeDeskServer(), screenServer);
        await session.Features(clipboard: false, files: true, audio: false);
        await session.WaitForAsync(() => session.Screen.Capabilities.Files);
        var big = new byte[300_000];
        new Random(7).NextBytes(big);
        var first = TempFile("report.pdf", big);
        var second = TempFile("empty.txt", []);
        var steps = new List<DeskTransferProgress>();

        var sending = session.Screen.SendFilesAsync([first, second], new SyncProgress(steps.Add));
        var (begin, pieces) = await HostReceivesAsync(session);
        var saved = await sending.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(DeskSessionOps.ToDownloads, begin["to"]!.GetValue<string>());
        Assert.Equal([("report.pdf", 300_000L), ("empty.txt", 0L)], begin["files"]!.AsArray().Select(file => (file!["name"]!.GetValue<string>(), file["size"]!.GetValue<long>())));
        Assert.Equal(big, pieces.SelectMany(piece => piece).ToArray());
        Assert.True(pieces.Count >= 3);
        Assert.Equal(["report.pdf", "empty.txt"], saved);
        Assert.Equal((300_000L, 300_000L), (steps[^1].Sent == 0 ? steps[^2].Sent : steps[^1].Sent, steps.Where(step => step.Index == 0).Max(step => step.Total)));
    }

    private sealed class SyncProgress(Action<DeskTransferProgress> report) : IProgress<DeskTransferProgress>
    {
        public void Report(DeskTransferProgress value) => report(value);
    }

    [Fact]
    public async Task ASavedFileKeepsTheNameTheHostGaveIt()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenAsync(new FakeDeskServer(), screenServer);
        await session.Features(clipboard: false, files: true, audio: false);
        await session.WaitForAsync(() => session.Screen.Capabilities.Files);

        var sending = session.Screen.SendFilesAsync([TempFile("a.txt", [1, 2, 3])]);
        var begin = await FakeDeskScreenServer.ReceiveWithPayload(session.Far);
        await FakeDeskScreenServer.ReceiveWithPayload(session.Far);
        await FakeDeskScreenServer.ReceiveWithPayload(session.Far);
        await FakeDeskScreenServer.Send(session.Far, DeskSessionOps.FileDone, new()
        {
            ["session"] = session.Id,
            ["id"] = begin.Data["id"]!.GetValue<string>(),
            ["files"] = new JsonArray(new JsonObject { ["name"] = "a (2).txt", ["size"] = 3 }),
        });

        Assert.Equal(["a (2).txt"], await sending.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task FilesAreRefusedHereBeforeAnythingIsSentWhenTheHostDoesNotTakeThem()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenAsync(new FakeDeskServer(), screenServer);
        var file = TempFile("a.txt", [1]);
        var folder = Path.Combine(TestData.Current.Folder, "Ordner");
        Directory.CreateDirectory(folder);

        var notAllowed = await Assert.ThrowsAsync<BusinessException>(() => session.Screen.SendFilesAsync([file]));
        Assert.Contains("nimmt keine Dateien an", notAllowed.Message, StringComparison.Ordinal);

        await session.Features(clipboard: false, files: true, audio: false, maxFileBytes: 10, maxFiles: 2);
        await session.WaitForAsync(() => session.Screen.Capabilities.Files);
        var isFolder = await Assert.ThrowsAsync<BusinessException>(() => session.Screen.SendFilesAsync([folder]));
        Assert.Contains("ist ein Ordner", isFolder.Message, StringComparison.Ordinal);
        var tooLarge = await Assert.ThrowsAsync<BusinessException>(() => session.Screen.SendFilesAsync([TempFile("big.bin", new byte[11])]));
        Assert.Contains("zu groß", tooLarge.Message, StringComparison.Ordinal);
        var tooMany = await Assert.ThrowsAsync<BusinessException>(() => session.Screen.SendFilesAsync([file, file, file]));
        Assert.Contains("höchstens 2 Dateien", tooMany.Message, StringComparison.Ordinal);
        var gone = await Assert.ThrowsAsync<BusinessException>(() => session.Screen.SendFilesAsync([Path.Combine(TestData.Current.Folder, "nicht-da.txt")]));
        Assert.Contains("gibt es nicht mehr", gone.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARefusalOfTheHostBecomesAMessageForTheUserAndStopsTheSending()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenAsync(new FakeDeskServer(), screenServer);
        await session.Features(clipboard: false, files: true, audio: false);
        await session.WaitForAsync(() => session.Screen.Capabilities.Files);

        var sending = session.Screen.SendFilesAsync([TempFile("big.bin", new byte[5_000_000])]);
        var begin = await FakeDeskScreenServer.ReceiveWithPayload(session.Far);
        // The person at the host switched files off just now.
        await FakeDeskScreenServer.Send(session.Far, DeskSessionOps.FileFailed, new() { ["session"] = session.Id, ["id"] = begin.Data["id"]!.GetValue<string>(), ["reason"] = DeskFileRefusals.Off, ["message"] = "off" });

        var failure = await Assert.ThrowsAsync<BusinessException>(() => sending.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Contains("abgeschaltet", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACancelledTransferTellsTheHostToDropWhatArrived()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenAsync(new FakeDeskServer(), screenServer);
        await session.Features(clipboard: false, files: true, audio: false);
        await session.WaitForAsync(() => session.Screen.Capabilities.Files);
        using var cancel = new CancellationTokenSource();

        var sending = session.Screen.SendFilesAsync([TempFile("big.bin", new byte[2_000_000])], new SyncProgress(step =>
        {
            if (step.Sent > 0)
            {
                cancel.Cancel();
            }
        }), cancel.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
        // begin, at least one piece, then the end that makes the host drop the incomplete files.
        var ops = new List<string>();
        while (ops.LastOrDefault() != "screen.clip.end")
        {
            ops.Add((await FakeDeskScreenServer.Receive(session.Far)).Op);
        }

        Assert.Equal("screen.clip.begin", ops[0]);
        Assert.True(ops.Count < 20);

        // The next transfer is possible again.
        var next = session.Screen.SendFilesAsync([TempFile("a.txt", [1])]);
        await HostReceivesAsync(session);
        Assert.Equal(["a.txt"], await next.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task WhenTheHostSwitchesFilesOffDuringATransferTheSendingStopsAtOnce()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenAsync(new FakeDeskServer(), screenServer);
        await session.Features(clipboard: false, files: true, audio: false);
        await session.WaitForAsync(() => session.Screen.Capabilities.Files);

        var sending = session.Screen.SendFilesAsync([TempFile("big.bin", new byte[5_000_000])]);
        await FakeDeskScreenServer.ReceiveWithPayload(session.Far);
        // The host keeps reading, so that the sender is never held up by a full socket.
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    await FakeDeskScreenServer.ReceiveWithPayload(session.Far);
                }
            }
            catch (Exception)
            {
            }
        });
        // Only the features arrive (no screen.file.failed): the viewer ends the transfer itself.
        await session.Features(clipboard: false, files: false, audio: false);

        var failure = await Assert.ThrowsAsync<BusinessException>(() => sending.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Contains("abgeschaltet", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEndedSessionFailsTheTransferInsteadOfWaiting()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenAsync(new FakeDeskServer(), screenServer);
        await session.Features(clipboard: false, files: true, audio: false);
        await session.WaitForAsync(() => session.Screen.Capabilities.Files);

        var sending = session.Screen.SendFilesAsync([TempFile("big.bin", new byte[5_000_000])]);
        await FakeDeskScreenServer.ReceiveWithPayload(session.Far);
        await FakeDeskScreenServer.Send(session.Far, "screen.ended", new() { ["message"] = "Ende." });

        var failure = await Assert.ThrowsAsync<BusinessException>(() => sending.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Contains("Sitzung ist beendet", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(DeskFileRefusals.Off, "abgeschaltet")]
    [InlineData(DeskFileRefusals.TooLarge, "zu groß")]
    [InlineData(DeskFileRefusals.TooMany, "zu viele")]
    [InlineData(DeskFileRefusals.Failed, "nicht speichern")]
    [InlineData(DeskFileRefusals.Invalid, "nicht angenommen")]
    public void ARefusalIsToldInWords(string reason, string expected)
    {
        Assert.Contains(expected, DeskScreen.FileRefusalText(reason, null), StringComparison.Ordinal);
    }
}

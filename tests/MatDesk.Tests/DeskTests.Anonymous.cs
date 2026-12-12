using System.Net;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Tests;

/// <summary>
/// Step 13 (docs/thixdesk-plan.md, "Anonym verbinden"): a viewer WITHOUT a sign-in asks the server for the session (<c>POST /api/desk/anonymous</c>, no token), connects to the relay address of the
/// answer with the ticket in the query and no Authorization header, is "Anonym" in its hello, always gives the password, learns until when the session runs and why it ended (<c>time_limit</c>);
/// every refusal is said in words, a refused ticket never signs anybody out, and every connect is a new session.
/// </summary>
public sealed partial class DeskTests
{
    private static DeskServerAccount AnonymousServer(FakeDeskServer fake)
    {
        fake.Info = fake.Info! with { Features = [.. DeskApi.Features, DeskApi.FeatureAnonymous] };
        return Add(fake);
    }

    [Fact]
    public async Task AnAnonymousSessionIsAskedForWithoutATokenAndRunsOverTheRelayWithTheTicket()
    {
        using var data = new TestData();
        var fake = new FakeDeskServer();
        var account = AnonymousServer(fake);
        Assert.False(account.IsSignedIn);
        using var screenServer = FakeDeskScreenServer.Install();
        var (callbacks, phases, prompts) = Callbacks(_ => "xk7p2q");
        var limits = new List<DateTimeOffset>();
        var withLimit = new DeskScreenCallbacks { AskPassword = callbacks.AskPassword, PhaseChanged = callbacks.PhaseChanged, LimitChanged = limits.Add };

        // no sign-in needed for an anonymous target
        await using var screen = DeskScreen.For(TargetOf(account) with { Anonymous = true }, 1280, 720, new RecordingHost(), withLimit);
        Assert.True(screen.IsAnonymous);
        var connecting = screen.ConnectAsync(CancellationToken.None);
        var far = await screenServer.Far;

        // The server was asked without a token, for this id and the mode.
        var (request, authorization) = Assert.Single(fake.AnonymousRequests);
        Assert.Null(authorization);
        Assert.Equal(("482915307", DeskModes.Control), (request!.DeskId, request.Mode));

        // The socket: the relay address of the answer, the ticket in the query, the usual screen query, NO token.
        var session = "a" + 1.ToString("x32");
        var asked = screenServer.Asked!;
        Assert.Equal($"wss://server1.desk.example.net/r/{session}", asked.GetLeftPart(UriPartial.Path));
        var query = LoopbackCallback.ParseQuery(asked.Query.TrimStart('?'));
        Assert.Equal("ticket-1.sig", query["ticket"]);
        Assert.Equal(("tiles", session, "1280", "720", DeskScreen.Resolution), (query["picture"], query["session"], query["fitWidth"], query["fitHeight"], query["resolution"]));
        Assert.Null(screenServer.Token);

        // The hello: the server's session, "Anonym", anonymous.
        var hello = await FakeDeskScreenServer.Receive(far);
        Assert.Equal(DeskOps.Hello, hello.Op);
        Assert.Equal(session, hello.Data["session"]!.GetValue<string>());
        Assert.Equal(DeskApi.AnonymousViewer, hello.Data["viewer"]!.GetValue<string>());
        Assert.True(hello.Data["anonymous"]!.GetValue<bool>());

        // Always the password; then the yes says until when the session runs.
        await FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["session"] = session, ["passwordRequired"] = true });
        var password = await FakeDeskScreenServer.Receive(far);
        Assert.Equal((DeskOps.Password, "xk7p2q"), (password.Op, password.Data["password"]!.GetValue<string>()));
        Assert.Single(prompts);
        var until = new DateTimeOffset(2026, 12, 12, 15, 14, 41, TimeSpan.Zero);
        await FakeDeskScreenServer.Send(far, DeskOps.Accepted, new() { ["session"] = session, ["mode"] = DeskModes.Control, ["until"] = until.ToString("O") });
        await FakeDeskScreenServer.Send(far, "screen.ready", new() { ["width"] = 4, ["height"] = 2 });
        await connecting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(until, screen.Until);
        Assert.Equal(until, Assert.Single(limits));
        Assert.Equal(DeskPhase.Open, phases[^1]);

        // Never an offer of permanent access from an anonymous session.
        Assert.False(screen.OfferPermanent());

        // 15 minutes later: the end with its reason - the code and the words.
        var running = screen.RunAsync(CancellationToken.None);
        await FakeDeskScreenServer.Send(far, ScreenEnded.Op, new() { ["session"] = session, ["reason"] = ScreenEnded.TimeLimit });
        Assert.Equal(DeskAnonymousWords.TimeLimitEnded, await running.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(ScreenEnded.TimeLimit, screen.EndReason);

        // Nothing of it touched the (missing) sign-in.
        Assert.False(DeskServers.Find(account.Id)!.IsSignedIn);
    }

    [Fact]
    public async Task ARefusedTicketNeverSignsOutAndEveryConnectAsksANewSession()
    {
        using var data = new TestData();
        var fake = new FakeDeskServer();
        var account = await SignedInAsync(fake);
        fake.Info = fake.Info! with { Features = [.. DeskApi.Features, DeskApi.FeatureAnonymous] };
        using var screenServer = FakeDeskScreenServer.Install();
        screenServer.Refuse = HttpStatusCode.Unauthorized;
        var target = TargetOf(account) with { Anonymous = true };

        for (var attempt = 1; attempt <= 2; attempt++)
        {
            await using var screen = DeskScreen.For(target, 0, 0, new RecordingHost(), Callbacks(_ => null).Callbacks);
            var refused = await Assert.ThrowsAsync<BusinessException>(() => screen.ConnectAsync(CancellationToken.None));
            Assert.Equal(DeskAnonymousWords.SocketRefusal(HttpStatusCode.Unauthorized, account.Name), refused.Message);
        }

        // two sessions, two tickets, never a token - and the account is still signed in (a 401 of a ticket is no sign-out)
        Assert.Equal(2, fake.AnonymousRequests.Count);
        Assert.Equal(["ticket-1.sig", "ticket-2.sig"], screenServer.AskedAll.Select(asked => LoopbackCallback.ParseQuery(asked.Uri.Query.TrimStart('?'))["ticket"]));
        Assert.All(screenServer.AskedAll, asked => Assert.Null(asked.Token));
        Assert.True(DeskServers.Find(account.Id)!.IsSignedIn);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, AnonymousErrors.UnknownId, "Kein Computer mit dieser ID ist gerade online.")]
    [InlineData(HttpStatusCode.Forbidden, AnonymousErrors.Off, "„Support“ lässt keine anonymen Verbindungen zu – melde dich an, dann kannst du verbinden.")]
    [InlineData(HttpStatusCode.Forbidden, AnonymousErrors.NotAnonymous, "Dieser Computer ist ein Gerät des unbeaufsichtigten Zugriffs – dafür musst du bei „Support“ angemeldet sein.")]
    [InlineData(HttpStatusCode.Forbidden, AnonymousErrors.HostTooOld, "Das Programm am anderen PC ist zu alt für anonyme Verbindungen.")]
    [InlineData(HttpStatusCode.Conflict, AnonymousErrors.Busy, "Mit diesem Computer ist gerade schon jemand verbunden.")]
    [InlineData(HttpStatusCode.TooManyRequests, AnonymousErrors.TooMany, "Zu viele Verbindungsversuche in kurzer Zeit – bitte in ein paar Minuten noch einmal.")]
    [InlineData(HttpStatusCode.TooManyRequests, null, "Zu viele Verbindungsversuche in kurzer Zeit – bitte in ein paar Minuten noch einmal.")]
    [InlineData(HttpStatusCode.NotFound, null, "„Support“ kennt keine anonymen Verbindungen.")]
    [InlineData(HttpStatusCode.InternalServerError, "something", "„Support“ hat die anonyme Verbindung abgelehnt (500).")]
    public async Task EveryRefusalOfAnAnonymousSessionIsSaidInWords(HttpStatusCode status, string? error, string expected)
    {
        using var data = new TestData();
        var fake = new FakeDeskServer { AnonymousRefusal = (status, error) };
        var account = AnonymousServer(fake);
        using var screenServer = FakeDeskScreenServer.Install();

        var asked = await Assert.ThrowsAsync<BusinessException>(() => DeskClient.AnonymousAsync(account.Id, "482915307", DeskModes.View));
        Assert.Equal(expected, asked.Message);
        Assert.Equal(DeskModes.View, fake.AnonymousRequests[0].Request!.Mode);

        // the session says the same, and no socket is opened
        await using var screen = DeskScreen.For(TargetOf(account) with { Anonymous = true }, 0, 0, new RecordingHost(), Callbacks(_ => null).Callbacks);
        var refused = await Assert.ThrowsAsync<BusinessException>(() => screen.ConnectAsync(CancellationToken.None));
        Assert.Equal(expected, refused.Message);
        Assert.Null(screenServer.Asked);
    }

    [Fact]
    public async Task AnUnreachableServerOrAnAnswerWithoutARelayIsSaidInWords()
    {
        using var data = new TestData();
        var fake = new FakeDeskServer();
        var account = AnonymousServer(fake);

        fake.RelayBase = "https://not-a-socket.example.net";
        var bad = await Assert.ThrowsAsync<BusinessException>(() => DeskClient.AnonymousAsync(account.Id, "482915307", DeskModes.Control));
        Assert.Equal("„Support“ hat keine brauchbare Sitzung geliefert.", bad.Message);

        fake.Unreachable = true;
        var away = await Assert.ThrowsAsync<BusinessException>(() => DeskClient.AnonymousAsync(account.Id, "482915307", DeskModes.Control));
        Assert.Equal($"Der Server ist unter {Server} nicht erreichbar.", away.Message);
        await Assert.ThrowsAsync<BusinessException>(() => DeskClient.AnonymousAsync(Guid.NewGuid(), "482915307", DeskModes.Control));
    }

    [Fact]
    public async Task ASessionEndedByAnAdministratorSaysSoAndKeepsItsReason()
    {
        using var data = new TestData();
        var fake = new FakeDeskServer();
        var account = AnonymousServer(fake);
        using var screenServer = FakeDeskScreenServer.Install();
        await using var screen = DeskScreen.For(TargetOf(account) with { Anonymous = true }, 0, 0, new RecordingHost(), Callbacks(_ => null).Callbacks);
        var connecting = screen.ConnectAsync(CancellationToken.None);
        var far = await screenServer.Far;
        var session = (await FakeDeskScreenServer.Receive(far)).Data["session"]!.GetValue<string>();
        await FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["session"] = session, ["passwordRequired"] = false });
        await FakeDeskScreenServer.Send(far, DeskOps.Accepted, new() { ["session"] = session });
        await FakeDeskScreenServer.Send(far, "screen.ready", new() { ["width"] = 4, ["height"] = 2 });
        await connecting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(screen.Until);

        var running = screen.RunAsync(CancellationToken.None);
        await FakeDeskScreenServer.Send(far, ScreenEnded.Op, new() { ["session"] = session, ["reason"] = ScreenEnded.Admin });
        Assert.Equal("Ein Administrator von „Support“ hat die Sitzung beendet.", await running.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(ScreenEnded.Admin, screen.EndReason);
    }

    [Fact]
    public void ThePillAndTheWordsOfTheViewerCountDown()
    {
        var now = new DateTimeOffset(2026, 12, 12, 15, 0, 0, TimeSpan.Zero);
        Assert.Equal("Anonym", DeskAnonymousWords.Pill(null, now));
        Assert.Equal("Anonym · noch 15:00", DeskAnonymousWords.Pill(now.AddMinutes(15), now));
        Assert.Equal("Anonym · noch 12:41", DeskAnonymousWords.Pill(now.AddMinutes(12).AddSeconds(40.3), now));
        Assert.Equal("Anonym · noch 0:00", DeskAnonymousWords.Pill(now.AddSeconds(-3), now));
        Assert.Contains("keine anonymen Verbindungen", DeskAnonymousWords.NotSignedIn("Support", serverAllowsAnonymous: false, isDevice: false), StringComparison.Ordinal);
        Assert.Contains("braucht immer eine Anmeldung", DeskAnonymousWords.NotSignedIn("Support", serverAllowsAnonymous: true, isDevice: true), StringComparison.Ordinal);
    }
}

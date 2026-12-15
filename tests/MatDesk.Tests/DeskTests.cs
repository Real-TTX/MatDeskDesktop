using System.Net;
using System.Net.WebSockets;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Tests;

/// <summary>
/// MatDesk against a desk server (Desk-API v1) as a fake: finding a server (<c>/app/api/desk/info</c>), the sign-in in the browser with PKCE,
/// the waiting sessions, the invitations, and the screen socket with its handshake - the fake plays Matgate's side.
/// </summary>
public sealed partial class DeskTests
{
    internal const string Server = "https://matgate.test";

    internal static DeskServerAccount Add(FakeDeskServer? server = null, string name = "Support")
    {
        if (server is not null)
        {
            DeskServers.HandlerForTests = () => server;
        }

        return DeskServers.SaveAsync(new DeskServerAccount { Name = name, ServerUrl = Server }).GetAwaiter().GetResult();
    }

    // The browser: reads the question's address, "allows" and goes back to MatDesk's address on this computer.
    internal static Action<string> Browser(FakeDeskServer server, Func<IReadOnlyDictionary<string, string>, string>? answer = null) => url =>
    {
        var query = LoopbackCallback.ParseQuery(new Uri(url).Query.TrimStart('?'));
        Assert.Equal("thixdesk", query["client_id"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal(AppInfo.MachineName, query["device"]);
        Assert.StartsWith(Server + "/app/authorize?", url, StringComparison.Ordinal);
        server.Challenge = query["code_challenge"];
        var back = query["redirect_uri"] + "?" + (answer?.Invoke(query) ?? $"code={server.Code}&state={Uri.EscapeDataString(query["state"])}");
        _ = Task.Run(async () =>
        {
            using var http = new HttpClient();
            var page = await http.GetStringAsync(back);
            Assert.Contains("Fertig", page, StringComparison.Ordinal);
        });
    };

    // ---- finding a server ----

    [Fact]
    public async Task AServerThatSpeaksTheDeskApiBecomesAnAccountWithItsOwnNameAndKind()
    {
        using var data = new TestData();
        var fake = new FakeDeskServer { Info = new DeskInfo(1, DeskApi.KindMatDesk, "MatDesk Büro", "0.1.0", true, DeskApi.Features) { QuickDeskMode = DeskApi.QuickInvite } };
        DeskServers.HandlerForTests = () => fake;

        var account = await DeskServers.SaveAsync(new DeskServerAccount { ServerUrl = "matgate.test/" });

        Assert.Equal((Server, "MatDesk Büro", DeskApi.KindMatDesk, "0.1.0", DeskApi.QuickInvite), (account.ServerUrl, account.Name, account.Kind, account.Version, account.QuickDeskMode));
        Assert.NotNull(account.LastChecked);
        Assert.Equal(account.Id, Assert.Single(DeskServers.Accounts()).Id);

        // The first one is the default; a name of the user's own stays.
        Assert.Equal(account.Id, DeskServers.Default()!.Id);
        var second = await DeskServers.SaveAsync(new DeskServerAccount { Name = "Labor", ServerUrl = "https://zwei.test" });
        Assert.Equal("Labor", second.Name);
        Assert.Equal(account.Id, DeskServers.Default()!.Id);
        DeskServers.SetDefault(second.Id);
        Assert.Equal(second.Id, DeskServers.Default()!.Id);
        DeskServers.Delete(second.Id);
        Assert.Equal(account.Id, DeskServers.Default()!.Id);
    }

    [Fact]
    public async Task AServerWithoutApiOneIsRefusedWithAMessageThatSaysWhy()
    {
        using var data = new TestData();
        var fake = new FakeDeskServer { Info = new DeskInfo(0, DeskApi.KindMatgate, "Alt", "0.50.0", false, []) };
        DeskServers.HandlerForTests = () => fake;

        var tooOld = await Assert.ThrowsAsync<BusinessException>(() => DeskServers.SaveAsync(new DeskServerAccount { ServerUrl = Server }));
        Assert.Equal(nameof(DeskServerAccount.ServerUrl), tooOld.Field);
        Assert.Contains("Desk-API 0", tooOld.Message, StringComparison.Ordinal);
        Assert.Contains("mindestens Version 1", tooOld.Message, StringComparison.Ordinal);

        fake.Info = null;
        var unknown = await Assert.ThrowsAsync<BusinessException>(() => DeskServers.SaveAsync(new DeskServerAccount { ServerUrl = Server }));
        Assert.Contains("antwortet kein Desk-Server", unknown.Message, StringComparison.Ordinal);

        fake.InfoText = "<html>Willkommen</html>";
        var web = await Assert.ThrowsAsync<BusinessException>(() => DeskServers.SaveAsync(new DeskServerAccount { ServerUrl = Server }));
        Assert.Contains("antwortet kein Desk-Server", web.Message, StringComparison.Ordinal);

        fake.Unreachable = true;
        var gone = await Assert.ThrowsAsync<BusinessException>(() => DeskServers.SaveAsync(new DeskServerAccount { ServerUrl = Server }));
        Assert.Contains("nicht erreichbar", gone.Message, StringComparison.Ordinal);
        Assert.Empty(DeskServers.Accounts());
    }

    [Fact]
    public async Task TheAddressIsNormalisedAndOnlyHttpsOrThisComputerCounts()
    {
        using var data = new TestData();
        Assert.Equal("https://desk.example.com", DeskServers.NormalizeServerUrl(" desk.example.com/ "));
        Assert.Equal("https://desk.example.com/desk", DeskServers.NormalizeServerUrl("https://desk.example.com/desk/"));
        Assert.Equal("http://127.0.0.1:7093", DeskServers.NormalizeServerUrl("http://127.0.0.1:7093"));
        Assert.Equal("http://localhost:7093", DeskServers.NormalizeServerUrl("http://localhost:7093/"));
        Assert.Throws<BusinessException>(() => DeskServers.NormalizeServerUrl("http://desk.example.com"));
        Assert.Throws<BusinessException>(() => DeskServers.NormalizeServerUrl("ftp://desk.example.com"));
        Assert.Throws<BusinessException>(() => DeskServers.NormalizeServerUrl("   "));

        // The same address twice: once is enough.
        var fake = new FakeDeskServer();
        Add(fake);
        var twice = await Assert.ThrowsAsync<BusinessException>(() => DeskServers.SaveAsync(new DeskServerAccount { ServerUrl = "MATGATE.test" }));
        Assert.Contains("schon eingerichtet", twice.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APolicyThatLocksTheConfigurationOrTheServersStopsChanges()
    {
        using var data = new TestData();
        DeskServers.HandlerForTests = () => new FakeDeskServer();
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableServers");
        await Assert.ThrowsAsync<BusinessException>(() => DeskServers.SaveAsync(new DeskServerAccount { ServerUrl = Server }));
        AccessPolicy.UsePolicyReaderForTests(name => name == "LockConfiguration");
        await Assert.ThrowsAsync<BusinessException>(() => DeskServers.SaveAsync(new DeskServerAccount { ServerUrl = Server }));
    }

    // ---- sign-in ----

    [Fact]
    public async Task SignInGoesThroughTheBrowserAndKeepsTheTokenProtected()
    {
        using var data = new TestData();
        var fake = new FakeDeskServer();
        var account = Add(fake);

        var signedIn = await DeskServers.SignInAsync(account.Id, Browser(fake));

        Assert.True(signedIn.IsSignedIn);
        Assert.Equal((FakeDeskServer.DeviceId, "anna", "Anna Schmidt"), (signedIn.DeviceId!.Value, signedIn.UserName, signedIn.DisplayName));
        Assert.Equal(FakeDeskServer.Token, DeskServers.ReadToken(signedIn));
        Assert.DoesNotContain(FakeDeskServer.Token, File.ReadAllText(AppPaths.SettingsFile));

        await DeskServers.SignOutAsync(account.Id);
        Assert.Equal(1, fake.LogoutCalls);
        Assert.False(DeskServers.Find(account.Id)!.IsSignedIn);
        Assert.Null(DeskServers.ReadToken(DeskServers.Find(account.Id)!));
    }

    [Fact]
    public async Task ACancelledOrForeignAnswerSignsNobodyIn()
    {
        using var data = new TestData();
        var fake = new FakeDeskServer();
        var account = Add(fake);

        var denied = await Assert.ThrowsAsync<BusinessException>(() => DeskServers.SignInAsync(account.Id,
            Browser(fake, query => $"error=access_denied&state={Uri.EscapeDataString(query["state"])}")));
        Assert.Contains("abgebrochen", denied.Message, StringComparison.Ordinal);

        var foreign = await Assert.ThrowsAsync<BusinessException>(() => DeskServers.SignInAsync(account.Id,
            Browser(fake, _ => $"code={fake.Code}&state=someone-elses")));
        Assert.Contains("passt nicht", foreign.Message, StringComparison.Ordinal);

        var wrongCode = await Assert.ThrowsAsync<BusinessException>(() => DeskServers.SignInAsync(account.Id,
            Browser(fake, query => $"code=not-the-code&state={Uri.EscapeDataString(query["state"])}")));
        Assert.Contains("nicht angenommen", wrongCode.Message, StringComparison.Ordinal);
        Assert.False(DeskServers.Find(account.Id)!.IsSignedIn);
    }

    [Fact]
    public async Task AnotherAddressEndsTheSignIn()
    {
        using var data = new TestData();
        var fake = new FakeDeskServer();
        var account = Add(fake);
        await DeskServers.SignInAsync(account.Id, Browser(fake));

        var moved = await DeskServers.SaveAsync(DeskServers.Find(account.Id)! with { ServerUrl = "https://anderswo.test" });

        Assert.False(moved.IsSignedIn);
        Assert.Null(DeskServers.ReadToken(moved));
    }

    // ---- sessions and invitations ----

    [Fact]
    public async Task TheWaitingSessionsComeNewestFirstWithTheTokenOfTheAccount()
    {
        using var data = new TestData();
        var fake = new FakeDeskServer();
        var account = Add(fake);
        await DeskServers.SignInAsync(account.Id, Browser(fake));

        var sessions = await DeskClient.SessionsAsync(account.Id);

        Assert.Equal(["482915307", "905312674", "731640258"], sessions.Select(entry => entry.DeskId));
        Assert.True(sessions.Single(entry => entry.DeskId == "905312674").Busy);
        Assert.Equal("K7Q2", sessions[0].Invite);
        Assert.Equal("Bearer " + FakeDeskServer.Token, fake.Authorizations.Last());
    }

    [Fact]
    public async Task AnInvitationCarriesItsNoteAndNamesTheDownloads()
    {
        using var data = new TestData();
        var fake = new FakeDeskServer();
        var account = Add(fake);
        var signedIn = await DeskServers.SignInAsync(account.Id, Browser(fake));

        var invite = await DeskClient.CreateInviteAsync(account.Id, "  Frau Müller ");

        Assert.Equal("K7Q2", invite.Code);
        Assert.Equal("Frau Müller", Assert.Single(fake.Invites)!.Note);
        Assert.Equal(Server + "/desk/quick/K7Q2/windows", DeskClient.DownloadAddress(signedIn, invite, "windows"));
        Assert.Equal(Server + "/desk/quick/K7Q2/macos", DeskClient.DownloadAddress(signedIn, invite, "macos"));
        await Assert.ThrowsAsync<BusinessException>(() => DeskClient.CreateInviteAsync(account.Id, new string('x', 81)));

        // No note: none is sent.
        await DeskClient.CreateInviteAsync(account.Id, "   ");
        Assert.Null(fake.Invites[1]!.Note);

        // Step 16: no design unless one is named (the app has no list of designs: the server takes the organisation's default); a named one goes as designId.
        Assert.All(fake.Invites, request => Assert.Null(request!.DesignId));
        await DeskClient.CreateInviteAsync(account.Id, "Frau Müller", designId: "schule");
        Assert.Equal("schule", fake.Invites[2]!.DesignId);
    }

    [Theory]
    [InlineData("address_not_https", "https-Adresse")]
    [InlineData("address_too_long", "zu lang")]
    [InlineData("unknown_design", "kennt dieses Design nicht")]
    [InlineData("something_else", "abgelehnt (400)")]
    public async Task AnInvitationTheServerRefusesIsToldInWords(string error, string expected)
    {
        using var data = new TestData();
        var fake = new FakeDeskServer { InviteError = error };
        var account = Add(fake);
        await DeskServers.SignInAsync(account.Id, Browser(fake));

        var refused = await Assert.ThrowsAsync<BusinessException>(() => DeskClient.CreateInviteAsync(account.Id, "Frau Müller"));

        Assert.Contains(expected, refused.Message);
    }


    [Fact]
    public async Task TheProgramOfAnInvitationIsLoadedUnderTheNameTheServerGaveItAndWithoutTheToken()
    {
        using var data = new TestData();
        var fake = new FakeDeskServer();
        var account = Add(fake);
        await DeskServers.SignInAsync(account.Id, Browser(fake));
        var invite = await DeskClient.CreateInviteAsync(account.Id, "Frau Müller");
        var folder = Path.Combine(Path.GetTempPath(), "matdesk-download-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = await DeskClient.DownloadQuickDeskAsync(account.Id, invite, "windows", folder);

            Assert.Equal(Path.Combine(folder, fake.QuickDeskFileName), path);
            Assert.Equal(fake.QuickDeskFile, await File.ReadAllBytesAsync(path));
            Assert.Equal(["/desk/quick/K7Q2/windows", "Authorization: "], fake.Downloads);
            // The name carries the server and the invitation: QuickDesk reads them from there.
            Assert.True(QuickDeskName.TryParse(Path.GetFileName(path), out var name));
            Assert.Equal(("matgate.test", "K7Q2"), (name!.Server.Host, name.Invite));
            Assert.Empty(Directory.GetFiles(folder, "*.part"));

            // Again: the same file is replaced, no copy beside it.
            fake.QuickDeskFile = [1, 2, 3];
            await DeskClient.DownloadQuickDeskAsync(account.Id, invite, "macos-x64", folder);
            Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(path));
            Assert.Single(Directory.GetFiles(folder));
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "kennt diese Einladung")]
    [InlineData(HttpStatusCode.Forbidden, "ausgeschaltet")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "im Moment nicht")]
    [InlineData(HttpStatusCode.BadGateway, "nicht geliefert (502)")]
    public async Task ADownloadTheServerRefusesIsToldInWords(HttpStatusCode status, string expected)
    {
        using var data = new TestData();
        var fake = new FakeDeskServer { QuickDeskStatus = status };
        var account = Add(fake);
        await DeskServers.SignInAsync(account.Id, Browser(fake));
        var invite = await DeskClient.CreateInviteAsync(account.Id, null);

        var refused = await Assert.ThrowsAsync<BusinessException>(() => DeskClient.DownloadQuickDeskAsync(account.Id, invite, "windows", Path.Combine(Path.GetTempPath(), "matdesk-never")));

        Assert.Contains(expected, refused.Message);
        Assert.False(Directory.Exists(Path.Combine(Path.GetTempPath(), "matdesk-never")));
    }

    [Theory]
    [InlineData("Setup.exe")]
    [InlineData("quickdesk.exe")]
    public async Task AFileThatIsNoQuickDeskProgramIsNotSaved(string name)
    {
        using var data = new TestData();
        var fake = new FakeDeskServer { QuickDeskFileName = name };
        var account = Add(fake);
        await DeskServers.SignInAsync(account.Id, Browser(fake));
        var invite = await DeskClient.CreateInviteAsync(account.Id, null);
        var folder = Path.Combine(Path.GetTempPath(), "matdesk-never-2");

        await Assert.ThrowsAsync<BusinessException>(() => DeskClient.DownloadQuickDeskAsync(account.Id, invite, "windows", folder));

        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task Step16TheDesignsForAnInvitationAreReadCleanedAndASignOutIsNoticed()
    {
        using var data = new TestData();
        var fake = new FakeDeskServer();
        var account = Add(fake);
        await DeskServers.SignInAsync(account.Id, Browser(fake));

        // none: an empty list
        Assert.Empty(await DeskClient.DesignsAsync(account.Id));

        // the default first, names cleaned, a bad id and a second entry of the same id left out
        fake.Designs =
        [
            new("schule", "Schule", false),
            new("haupt", "Hauptmarke‮", true),
            new("../x", "Böse", false),
            new("schule", "Doppelt", false),
        ];
        var designs = await DeskClient.DesignsAsync(account.Id);
        Assert.Equal(new[] { ("haupt", "Hauptmarke", true), ("schule", "Schule", false) }, designs.Select(design => (design.Id, design.Name, design.IsDefault)));
        Assert.Equal("Hauptmarke (Standard)", DeskQueueWords.DesignOption(designs[0]));
        Assert.Equal("QuickDesk erscheint im Design „Schule“. Designs und Dauer-Links pflegen Sie im Browser.", DeskQueueWords.DesignLine(designs[1]));
        Assert.Equal(DeskQueueWords.DefaultDesign, DeskQueueWords.DesignLine(null));

        // signed out on the server: said in words, and the account is signed out here
        fake.TokenValid = false;
        var signedOut = await Assert.ThrowsAsync<BusinessException>(() => DeskClient.DesignsAsync(account.Id));
        Assert.Contains("nicht mehr angemeldet", signedOut.Message, StringComparison.Ordinal);
        Assert.False(DeskServers.Find(account.Id)!.IsSignedIn);
    }

    [Fact]
    public async Task ASignedOutDeviceIsNoticedAndTheNextUseAsksToSignInAgain()
    {
        using var data = new TestData();
        var fake = new FakeDeskServer();
        var account = Add(fake);
        await DeskServers.SignInAsync(account.Id, Browser(fake));

        // Signed out on the server (Konto › Geräte): the token no longer counts there.
        fake.TokenValid = false;
        var signedOut = await Assert.ThrowsAsync<BusinessException>(() => DeskClient.SessionsAsync(account.Id));
        Assert.Contains("nicht mehr angemeldet", signedOut.Message, StringComparison.Ordinal);
        Assert.False(DeskServers.Find(account.Id)!.IsSignedIn);
        var again = await Assert.ThrowsAsync<BusinessException>(() => DeskClient.SessionsAsync(account.Id));
        Assert.Contains("nicht angemeldet", again.Message, StringComparison.Ordinal);

        fake.Unreachable = true;
        var unreachable = await Assert.ThrowsAsync<BusinessException>(() => DeskClient.CreateInviteAsync(Guid.NewGuid(), null));
        Assert.Contains("gibt es nicht mehr", unreachable.Message, StringComparison.Ordinal);
    }

    // ---- the screen socket ----

    internal static async Task<DeskServerAccount> SignedInAsync(FakeDeskServer fake)
    {
        var account = Add(fake);
        return await DeskServers.SignInAsync(account.Id, Browser(fake));
    }

    private static DeskTarget TargetOf(DeskServerAccount account) => new(account.Id, account.Name, "482915307", "MUELLER-PC");

    private static (DeskScreenCallbacks Callbacks, List<DeskPhase> Phases, List<DeskPasswordPrompt> Prompts) Callbacks(Func<DeskPasswordPrompt, string?> password)
    {
        var phases = new List<DeskPhase>();
        var prompts = new List<DeskPasswordPrompt>();
        var callbacks = new DeskScreenCallbacks
        {
            AskPassword = (prompt, _) =>
            {
                prompts.Add(prompt);
                return Task.FromResult(password(prompt));
            },
            PhaseChanged = phase => phases.Add(phase),
        };
        return (callbacks, phases, prompts);
    }

    [Fact]
    public async Task TheScreenAsksTheHostForItsPasswordThenForTheAnswerOfThePersonAndShowsTheTiles()
    {
        using var data = new TestData();
        var fake = new FakeDeskServer();
        var account = await SignedInAsync(fake);
        using var screenServer = FakeDeskScreenServer.Install();
        var (callbacks, phases, prompts) = Callbacks(prompt => prompt.Failed ? "xk7p2q" : "falsch");
        var host = new RecordingHost();

        await using var screen = DeskScreen.For(TargetOf(account), 1280, 720, host, callbacks);
        var connecting = screen.ConnectAsync(CancellationToken.None);
        var far = await screenServer.Far;

        // The address: the desk id, a session, the picture "tiles".
        var asked = screenServer.Asked!;
        Assert.Equal("wss://matgate.test/app/api/desk/482915307/screen", asked.GetLeftPart(UriPartial.Path));
        var query = LoopbackCallback.ParseQuery(asked.Query.TrimStart('?'));
        Assert.Equal("tiles", query["picture"]);
        Assert.StartsWith("d", query["session"], StringComparison.Ordinal);
        Assert.Equal(("1280", "720"), (query["fitWidth"], query["fitHeight"]));
        Assert.Equal(FakeDeskServer.Token, screenServer.Token);

        // The viewer starts: desk.hello with the session.
        var hello = await FakeDeskScreenServer.Receive(far);
        Assert.Equal(DeskOps.Hello, hello.Op);
        Assert.Equal(query["session"], hello.Data["session"]!.GetValue<string>());

        // The host wants a password: a wrong one first, the host says so (two tries left), the right one follows.
        await FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["session"] = query["session"], ["passwordRequired"] = true });
        var first = await FakeDeskScreenServer.Receive(far);
        Assert.Equal((DeskOps.Password, "falsch"), (first.Op, first.Data["password"]!.GetValue<string>()));
        await FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["session"] = query["session"], ["passwordRequired"] = true, ["attemptsLeft"] = 2 });
        var second = await FakeDeskScreenServer.Receive(far);
        Assert.Equal((DeskOps.Password, "xk7p2q"), (second.Op, second.Data["password"]!.GetValue<string>()));
        Assert.Equal([false, true], prompts.Select(prompt => prompt.Failed));
        Assert.Equal(2, prompts[1].AttemptsLeft);

        // The person at the host says yes; the screen opens.
        await FakeDeskScreenServer.Send(far, DeskOps.Accepted, new() { ["session"] = query["session"] });
        await FakeDeskScreenServer.Send(far, "screen.ready", new() { ["width"] = 4, ["height"] = 2 });
        await connecting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(DeskPhase.Open, screen.Phase);
        Assert.Equal(
            [DeskPhase.Connecting, DeskPhase.Greeting, DeskPhase.PasswordNeeded, DeskPhase.WaitingForConfirmation, DeskPhase.PasswordNeeded, DeskPhase.WaitingForConfirmation, DeskPhase.Opening, DeskPhase.Open],
            phases);

        // A piece of the screen: 2 x 1 pixels at (1, 1).
        var pixels = new byte[] { 1, 2, 3, 0, 4, 5, 6, 0 };
        var packed = ScreenTiles.Pack(pixels, 8, 0, 0, 2, 1);
        await FakeDeskScreenServer.Send(far, ScreenTiles.Op, new() { ["seq"] = 7, ["format"] = ScreenTiles.Format, ["x"] = 1, ["y"] = 1, ["width"] = 2, ["height"] = 1, ["screenWidth"] = 4, ["screenHeight"] = 2 }, packed);
        var ack = await FakeDeskScreenServer.Receive(far);
        Assert.Equal(("screen.ack", 7L), (ack.Op, ack.Data["seq"]!.GetValue<long>()));
        Assert.Equal((1, 1, 2, 1), host.Dirty.Single());
        byte[]? frame = null;
        Assert.True(screen.WithFrame((bgrx, stride, width, height) => frame = bgrx.Slice(stride + 4, 8).ToArray()));
        Assert.Equal(pixels, frame);
        Assert.True(screen.BytesReceived > 0);

        // A tile that does not hold what it says is dropped, not drawn.
        await FakeDeskScreenServer.Send(far, ScreenTiles.Op, new() { ["seq"] = 8, ["format"] = ScreenTiles.Format, ["x"] = 0, ["y"] = 0, ["width"] = 2, ["height"] = 1, ["screenWidth"] = 4, ["screenHeight"] = 2 }, [1, 2, 3]);
        Assert.Equal(("screen.ack", 8L), await AckAsync(far));
        Assert.Single(host.Dirty);

        // Mouse and keys go as screen.input, Strg+Alt+Entf as screen.sas.
        screen.Input(new() { ["t"] = "k", ["s"] = 30 });
        var input = await FakeDeskScreenServer.Receive(far);
        Assert.Equal(("screen.input", 30), (input.Op, input.Data["s"]!.GetValue<int>()));
        screen.SecureAttention();
        Assert.Equal("screen.sas", (await FakeDeskScreenServer.Receive(far)).Op);

        var running = screen.RunAsync(CancellationToken.None);
        await FakeDeskScreenServer.Send(far, "screen.ended", new() { ["message"] = "Der andere PC hat die Sitzung beendet." });
        Assert.Equal("Der andere PC hat die Sitzung beendet.", await running.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    private static async Task<(string, long)> AckAsync(WebSocket far)
    {
        var message = await FakeDeskScreenServer.Receive(far);
        return (message.Op, message.Data["seq"]!.GetValue<long>());
    }

    [Fact]
    public async Task WithoutAPasswordTheViewerWaitsForTheAnswerOfThePerson()
    {
        using var data = new TestData();
        var account = await SignedInAsync(new FakeDeskServer());
        using var screenServer = FakeDeskScreenServer.Install();
        var (callbacks, phases, prompts) = Callbacks(_ => throw new InvalidOperationException("no password was asked for"));

        await using var screen = DeskScreen.For(TargetOf(account), 0, 0, new RecordingHost(), callbacks);
        var connecting = screen.ConnectAsync(CancellationToken.None);
        var far = await screenServer.Far;
        await FakeDeskScreenServer.Receive(far);

        // An invitation of this very supporter: no password, but the question at the host stays.
        await FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["passwordRequired"] = false });
        for (var until = DateTime.UtcNow.AddSeconds(5); phases.Last() != DeskPhase.WaitingForConfirmation && DateTime.UtcNow < until;)
        {
            await Task.Delay(10);
        }

        Assert.Equal(DeskPhase.WaitingForConfirmation, phases.Last());
        Assert.Empty(prompts);
        await FakeDeskScreenServer.Send(far, DeskOps.Accepted, new());
        await FakeDeskScreenServer.Send(far, "screen.ready", new() { ["width"] = 2, ["height"] = 2 });
        await connecting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(DeskPhase.Open, screen.Phase);
    }

    [Theory]
    [InlineData(DeskDeniedReasons.Declined, "abgelehnt")]
    [InlineData(DeskDeniedReasons.Password, "Kennwort war falsch")]
    [InlineData(DeskDeniedReasons.Busy, "gerade von jemand anderem")]
    [InlineData(DeskDeniedReasons.Gone, "nicht mehr mit dem Server verbunden")]
    [InlineData(DeskDeniedReasons.Timeout, "niemand geantwortet")]
    public async Task ARefusalOfTheHostBecomesTheExceptionWithItsReason(string reason, string words)
    {
        using var data = new TestData();
        var account = await SignedInAsync(new FakeDeskServer());
        using var screenServer = FakeDeskScreenServer.Install();
        var (callbacks, _, _) = Callbacks(_ => "x");

        await using var screen = DeskScreen.For(TargetOf(account), 0, 0, new RecordingHost(), callbacks);
        var connecting = screen.ConnectAsync(CancellationToken.None);
        var far = await screenServer.Far;
        await FakeDeskScreenServer.Receive(far);
        await FakeDeskScreenServer.Send(far, DeskOps.Denied, new() { ["reason"] = reason });

        var denied = await Assert.ThrowsAsync<DeskDeniedException>(() => connecting.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(reason, denied.Reason);
        Assert.Equal(reason == DeskDeniedReasons.Declined, denied.IsDeclined);
        Assert.Contains(words, denied.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GivingUpAtThePasswordEndsTheConnectionWithoutAnError()
    {
        using var data = new TestData();
        var account = await SignedInAsync(new FakeDeskServer());
        using var screenServer = FakeDeskScreenServer.Install();
        var (callbacks, _, prompts) = Callbacks(_ => null);

        await using var screen = DeskScreen.For(TargetOf(account), 0, 0, new RecordingHost(), callbacks);
        var connecting = screen.ConnectAsync(CancellationToken.None);
        var far = await screenServer.Far;
        await FakeDeskScreenServer.Receive(far);
        await FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["passwordRequired"] = true });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connecting.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Single(prompts);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "gibt es auf")]
    [InlineData(HttpStatusCode.Forbidden, "nicht steuern")]
    [InlineData(HttpStatusCode.BadGateway, "erreicht den PC")]
    [InlineData(HttpStatusCode.Unauthorized, "nicht mehr angemeldet")]
    public async Task AServerThatRefusesTheSocketIsExplainedAtTheDeskId(HttpStatusCode status, string words)
    {
        using var data = new TestData();
        var account = await SignedInAsync(new FakeDeskServer());
        using var screenServer = FakeDeskScreenServer.Install();
        screenServer.Refuse = status;
        var (callbacks, _, _) = Callbacks(_ => "x");

        await using var screen = DeskScreen.For(TargetOf(account), 0, 0, new RecordingHost(), callbacks);
        var refused = await Assert.ThrowsAsync<BusinessException>(() => screen.ConnectAsync(CancellationToken.None));

        Assert.Contains(words, refused.Message, StringComparison.Ordinal);
        if (status != HttpStatusCode.Unauthorized)
        {
            Assert.Contains("482 915 307", refused.Message, StringComparison.Ordinal);
        }

        Assert.Equal(status != HttpStatusCode.Unauthorized, DeskServers.Find(account.Id)!.IsSignedIn);
    }

    [Fact]
    public void ASessionNeedsAnAccountThatIsSignedIn()
    {
        using var data = new TestData();
        var account = Add(new FakeDeskServer());

        var notSignedIn = Assert.Throws<BusinessException>(() => DeskScreen.For(new DeskTarget(account.Id, account.Name, "482915307", ""), 0, 0, new RecordingHost(), Callbacks(_ => null).Callbacks));
        Assert.Contains("nicht angemeldet", notSignedIn.Message, StringComparison.Ordinal);
        Assert.Throws<BusinessException>(() => DeskScreen.For(new DeskTarget(Guid.NewGuid(), "x", "482915307", ""), 0, 0, new RecordingHost(), Callbacks(_ => null).Callbacks));
    }

    [Fact]
    public void ADeskIdIsTypedWithSpacesAndShownInGroups()
    {
        Assert.Equal("482915307", DeskApi.ParseId("482 915 307"));
        Assert.Equal("482915307", DeskApi.ParseId(" 482-915-307 "));
        Assert.Null(DeskApi.ParseId("48291530"));
        Assert.Null(DeskApi.ParseId("48291530a"));
        Assert.Equal("482 915 307", new DeskTarget(Guid.Empty, "S", "482915307", "").FormattedId);
        Assert.Equal("482 915 307", new DeskTarget(Guid.Empty, "S", "482915307", "").Title);
        Assert.Equal("MUELLER-PC", new DeskTarget(Guid.Empty, "S", "482915307", "MUELLER-PC").Title);
    }

    private sealed class RecordingHost : Matgate.Display.IScreenHost
    {
        public List<(int X, int Y, int Width, int Height)> Dirty { get; } = [];

        void Matgate.Display.IScreenHost.Dirty(int x, int y, int width, int height) => Dirty.Add((x, y, width, height));

        // Every shape the screen hands on (null Rgba: the plain arrow).
        public List<(int HotX, int HotY, int Width, int Height, byte[]? Rgba)> Cursors { get; } = [];

        public void Cursor(int hotX, int hotY, int width, int height, ReadOnlySpan<byte> rgba)
        {
            lock (Cursors)
            {
                Cursors.Add((hotX, hotY, width, height, rgba.ToArray()));
            }
        }

        public void CursorHidden(bool hidden)
        {
        }

        public void CursorDefault()
        {
            lock (Cursors)
            {
                Cursors.Add((0, 0, 0, 0, null));
            }
        }

        public List<(string Op, JsonObject Data, byte[] Payload)> Events { get; } = [];

        public List<(byte[] Pcm, int Rate, int Channels)> Played { get; } = [];

        public void Event(string op, JsonObject data, ReadOnlyMemory<byte> payload = default) => Events.Add((op, data, payload.ToArray()));

        public void Status(string state, string? message = null)
        {
        }

        public Task<Matgate.Display.ScreenCredentials?> AskAsync(string[] need, string userName, string domain, bool failed, CancellationToken cancellationToken) =>
            Task.FromResult<Matgate.Display.ScreenCredentials?>(null);

        public void Audio(ReadOnlySpan<byte> pcm, int rate, int channels) => Played.Add((pcm.ToArray(), rate, channels));

        public (int Width, int Height) WantedSize() => (0, 0);

        public void Log(string message)
        {
        }
    }
}

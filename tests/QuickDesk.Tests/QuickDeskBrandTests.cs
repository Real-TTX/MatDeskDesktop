using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business;
using MatDesk.Share;
using MatDesktop;
using Matgate.Agent.Desk;
using QuickDesk.Business;
using QuickDesk.Windows;
using static QuickDesk.Tests.QuickDeskWindowTests;

namespace QuickDesk.Tests;

/// <summary>
/// Step 16 C (docs/thixdesk-plan.md, "QuickDesk holt das Design zur Laufzeit"): a QuickDesk of a permanent link registers with it; the design of the invitation or link comes from the server
/// where it lists "brand" (at most 3 s before the window, else later), is kept for a start without the server and held to its rules again; a broken design, a 404 or a logo that is not a small PNG
/// is the normal look. A design changes the look and adds texts - the fixed warnings stay.
/// </summary>
public sealed class QuickDeskBrandTests : IDisposable
{
    private const string LinkCode = "K7Q2M8PX4R";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "QuickDesk-brand-tests-" + Guid.NewGuid().ToString("N")[..8]);

    public QuickDeskBrandTests()
    {
        QuickDeskBrand.FolderForTests = _folder;
    }

    public void Dispose()
    {
        QuickDeskBrand.FolderForTests = null;
        Ui.OpenExternalForTests = null;
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    internal static DeskBrand Design(int version = 3) => new("muster-it", version, "Muster IT‮ GmbH")
    {
        Accent = new DeskBrandAccent("#0E7C86", "#4FD1C5"),
        Welcome = "Willkommen bei Muster IT! Wir helfen Ihnen gleich weiter.",
        Note = "Bitte halten Sie Ihre Kundennummer bereit.\n\nUnsere Zeiten: Mo–Fr 8–18 Uhr.",
        Contact = new DeskBrandContact("+49 30 123 456", "support@muster-it.example", "https://muster-it.example/hilfe"),
        QuestionNote = "Unsere Mitarbeiter nennen Ihnen am Telefon immer ihren Namen.",
        Logo = DeskApi.BrandLogoPath("muster-it", version),
        Organisation = "Muster IT GmbH",
    };

    internal static readonly byte[] Logo = TestPng.Make(256, 256, (0x0E, 0x7C, 0x86));

    private static async Task<FakeDeskHostServer> BrandServerAsync()
    {
        var server = await FakeDeskHostServer.StartAsync();
        server.ListsBrand = true;
        server.Brand = Design();
        server.Logo = Logo;
        return server;
    }

    private static QuickDeskName LinkTarget(FakeDeskHostServer server) => QuickDeskName.Create(server.Address, null, null, LinkCode);

    private static async Task Until(Func<bool> condition, string what, bool pump = false)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Not true in time: " + what);
            }

            if (pump)
            {
                Settle();
            }

            await Task.Delay(10);
        }
    }

    // ---- the name and the registration

    [Fact]
    public async Task AQuickDeskOfAPermanentLinkRegistersWithTheLinkNotAsAnInvitation()
    {
        await using var server = await FakeDeskHostServer.StartAsync();
        server.InviteOnly = true;
        var host = new QuickDeskHost(LinkTarget(server), _ => Task.FromResult(false), "ANNA-PC", "1.2.3", TimeSpan.FromMilliseconds(20), () => "Abc234");
        host.Start();
        try
        {
            await Until(() => host.State.Phase == QuickDeskPhase.Online, "online");
            var registration = Assert.Single(server.Registrations);
            Assert.Equal(LinkCode, registration.Link);
            Assert.Null(registration.Invite);
            // the support sees it in the queue: nothing to name
            Assert.True(host.State.Invited);
        }
        finally
        {
            host.Stop();
        }

        // an invitation still goes as one
        var invited = new QuickDeskHost(QuickDeskName.Create(server.Address, "K7Q2", null), _ => Task.FromResult(false), "ANNA-PC", "1.2.3", TimeSpan.FromMilliseconds(20));
        invited.Start();
        try
        {
            await Until(() => server.Registrations.Count == 2, "the second registration");
            Assert.Equal("K7Q2", server.Registrations[1].Invite);
            Assert.Null(server.Registrations[1].Link);
        }
        finally
        {
            invited.Stop();
        }
    }

    [Fact]
    public void TheWordsOfAnUnknownLinkAndABlockedOrganisation()
    {
        Assert.StartsWith("Dieser Link ist unbekannt oder abgeschaltet.", QuickDeskInfo.ProblemText("invite_unknown", QuickDeskPhase.Failed, link: true));
        Assert.StartsWith("Die Einladung ist unbekannt", QuickDeskInfo.ProblemText("invite_unknown", QuickDeskPhase.Failed));
        Assert.StartsWith("Der Betreiber dieses Servers hat diesen Zugang gesperrt.", QuickDeskInfo.ProblemText(QuickErrors.OrganisationBlocked, QuickDeskPhase.Failed));
        Assert.Equal(LinkCode, Program.ReadTarget(["--server", "https://desk.example.com", "--link", LinkCode])!.Link);
    }

    // ---- loading the design

    [Fact]
    public async Task TheDesignAndItsLogoComeFromTheServerCleanedAgain()
    {
        await using var server = await BrandServerAsync();
        var data = await QuickDeskBrand.LoadAsync(LinkTarget(server), CancellationToken.None);

        Assert.NotNull(data);
        Assert.Equal(new[] { LinkCode }, server.BrandRequests);
        Assert.Equal(new[] { "muster-it/3.png" }, server.LogoRequests);
        // the bidi override of the name is gone (DeskBrand.Clean on the client too)
        Assert.Equal("Muster IT GmbH", data!.Brand.Name);
        Assert.Equal(("#0E7C86", "#4FD1C5"), (data.Brand.Accent!.Light, data.Brand.Accent.Dark));
        Assert.Equal(Logo, data.Logo);

        // an invitation's code is asked for the same way
        var invited = await QuickDeskBrand.LoadAsync(QuickDeskName.Create(server.Address, "K7Q2", null), CancellationToken.None);
        Assert.NotNull(invited);
        Assert.Equal("K7Q2", server.BrandRequests[^1]);

        // no code: nothing asked
        Assert.Null(await QuickDeskBrand.LoadAsync(QuickDeskName.Create(server.Address, null, null), CancellationToken.None));
        Assert.Equal(2, server.BrandRequests.Count);
    }

    [Fact]
    public async Task AServerWithoutBrandIsNotAskedForADesign()
    {
        await using var server = await BrandServerAsync();
        server.ListsBrand = false;
        Assert.Null(await QuickDeskBrand.LoadAsync(LinkTarget(server), CancellationToken.None));
        Assert.Empty(server.BrandRequests);
    }

    public static IEnumerable<object?[]> Broken() =>
    [
        ["404", null, null],
        ["broken json", "{\"designId\": \"muster-it\", \"version\": ", null],
        ["not a design", "{\"designId\": \"../x\", \"version\": 1, \"name\": \"X\"}", null],
        ["logo too big", null, TestPng.Make(256, 256, (1, 2, 3)).Concat(new byte[DeskBrandLimits.LogoMaxBytes]).ToArray()],
        ["logo not a png", null, "GIF89a not a picture at all, but long enough to be read"u8.ToArray()],
        ["logo too large in pixels", null, TestPng.Make(1024, 8, (1, 2, 3), round: false)],
    ];

    [Theory]
    [MemberData(nameof(Broken))]
    public async Task A404ABrokenDesignOrALogoThatIsNotASmallPngIsTheNormalLook(string what, string? text, byte[]? logo)
    {
        await using var server = await BrandServerAsync();
        if (what == "404")
        {
            server.Brand = null;
        }

        server.BrandText = text;
        if (logo is not null)
        {
            server.Logo = logo;
        }

        Assert.Null(await QuickDeskBrand.LoadAsync(LinkTarget(server), CancellationToken.None));
        Assert.False(Directory.Exists(_folder) && Directory.GetFiles(_folder).Length > 0, what + ": something was kept");
    }

    [Fact]
    public void TheLogoIsCheckedBeforeItIsDecoded()
    {
        Assert.True(QuickDeskBrand.IsAcceptableLogo(Logo));
        Assert.True(QuickDeskBrand.IsAcceptableLogo(TestPng.Make(1, 1, (0, 0, 0))));
        Assert.False(QuickDeskBrand.IsAcceptableLogo(TestPng.Make(257, 10, (0, 0, 0), round: false)));
        Assert.False(QuickDeskBrand.IsAcceptableLogo(Logo.AsSpan(0, 20)));
        var wrongFirstChunk = Logo.ToArray();
        wrongFirstChunk[12] = (byte)'X';
        Assert.False(QuickDeskBrand.IsAcceptableLogo(wrongFirstChunk));
        Assert.False(QuickDeskBrand.IsAcceptableLogo([.. Logo, .. new byte[DeskBrandLimits.LogoMaxBytes]]));
    }

    [Fact]
    public async Task TheLastDesignIsKeptForAStartWithoutTheServerAndGoesWithA404()
    {
        var server = await BrandServerAsync();
        var target = LinkTarget(server);
        Assert.NotNull(await QuickDeskBrand.LoadAsync(target, CancellationToken.None));

        // kept as data only, under a hash: neither the address nor the code in the folder's names
        var files = Directory.GetFiles(_folder).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(2, files.Count);
        Assert.All(files, name => Assert.DoesNotContain(LinkCode, name!, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(files, name => name!.EndsWith(".png", StringComparison.Ordinal));

        // a server that knows the code no more (404): the normal look, and the kept design goes
        server.Brand = null;
        Assert.Null(await QuickDeskBrand.LoadAsync(target, CancellationToken.None));
        Assert.Null(QuickDeskBrand.Kept(target.Server, LinkCode));
        Assert.Empty(Directory.GetFiles(_folder));

        // known again, then the server is gone: the kept design, with its logo
        server.Brand = Design();
        Assert.NotNull(await QuickDeskBrand.LoadAsync(target, CancellationToken.None));
        await server.DisposeAsync();
        var offline = await QuickDeskBrand.LoadAsync(target, CancellationToken.None);
        Assert.NotNull(offline);
        Assert.Equal("Muster IT GmbH", offline!.Brand.Name);
        Assert.Equal(Logo, offline.Logo);

        // kept designs that were not used for a long time go at a start
        Assert.Equal(0, QuickDeskBrand.RemoveStale(QuickDeskBrand.KeptFor));
        Assert.Equal(2, QuickDeskBrand.RemoveStale(QuickDeskBrand.KeptFor, DateTime.UtcNow.AddDays(31)));
        Assert.Null(QuickDeskBrand.Kept(target.Server, LinkCode));
    }

    [Fact]
    public async Task AKeptDesignThatWasTamperedWithIsHeldToTheRulesAgain()
    {
        await using var server = await BrandServerAsync();
        var target = LinkTarget(server);
        Assert.NotNull(await QuickDeskBrand.LoadAsync(target, CancellationToken.None));
        var json = Directory.GetFiles(_folder, "*.json").Single();
        File.WriteAllText(json, File.ReadAllText(json).Replace("https://muster-it.example/hilfe", "javascript:alert(1)", StringComparison.Ordinal).Replace("Muster IT GmbH", "Muster IT‮ GmbH", StringComparison.Ordinal));
        File.WriteAllBytes(Path.ChangeExtension(json, ".png"), "not a png"u8.ToArray());

        var kept = QuickDeskBrand.Kept(target.Server, LinkCode);
        Assert.NotNull(kept);
        Assert.Null(kept!.Brand.Contact!.Web);
        Assert.Equal("Muster IT GmbH", kept.Brand.Name);
        Assert.Null(kept.Logo);
    }

    // ---- the window

    [AvaloniaFact]
    public async Task TheWindowShowsTheDesignAndTheFixedPartsStay()
    {
        await using var server = await BrandServerAsync();
        var data = await QuickDeskBrand.LoadAsync(LinkTarget(server), CancellationToken.None);
        var opened = new List<string>();
        Ui.OpenExternalForTests = opened.Add;
        var (window, host) = Open(Target);
        try
        {
            window.Render(Online(host));
            Assert.Equal(("QuickDesk", "QuickDesk", ""), (window.Title, window.HeadName, window.PoweredBy));
            var before = Accent(window, ThemeVariant.Light);

            window.ApplyBrand(data);
            Settle();

            // the head, the title, the texts
            Assert.Equal("Muster IT GmbH", window.HeadName);
            Assert.True(window.ShowsBrandLogo);
            Assert.Equal("Muster IT GmbH – QuickDesk", window.Title);
            Assert.Equal("Willkommen bei Muster IT! Wir helfen Ihnen gleich weiter.", window.WelcomeText);
            Assert.Equal("Bitte halten Sie Ihre Kundennummer bereit.\n\nUnsere Zeiten: Mo–Fr 8–18 Uhr.", window.BrandNoteText);

            // the accent per mode
            Assert.Equal(MatTheme.ToColor(MatPalette.For("#0E7C86", dark: false).Accent), Accent(window, ThemeVariant.Light));
            Assert.Equal(MatTheme.ToColor(MatPalette.For("#4FD1C5", dark: true).Accent), Accent(window, ThemeVariant.Dark));
            Assert.NotEqual(before, Accent(window, ThemeVariant.Light));

            // the contact buttons open tel:, mailto: and the https address through the one way out
            Assert.Equal(new[] { "Anrufen: +49 30 123 456", "E-Mail: support@muster-it.example", "Website: https://muster-it.example/hilfe" },
                window.ContactButtons.Select(button => Avalonia.Automation.AutomationProperties.GetName(button)).ToArray());
            foreach (var button in window.ContactButtons)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }

            Assert.Equal(new[] { "tel:+4930123456", "mailto:support@muster-it.example", "https://muster-it.example/hilfe" }, opened);

            // what no design changes: the server's address over everything, "Bereitgestellt mit MatDesk", the promise
            Assert.Equal(("Sie sind verbunden mit", "desk.rltx.de"), (window.ServerLabelText, window.ServerHostText));
            Assert.Equal("Bereitgestellt mit MatDesk", window.PoweredBy);
            Assert.Contains(QuickDeskWindow.PromiseText, AllTexts(window));

            // the red bar and "ANONYME VERBINDUNG" as always
            window.Render(Online(host, QuickDeskPhase.Watching, "Microsoft Support", DeskModes.Control) with { Anonymous = true, Until = DateTimeOffset.UtcNow.AddMinutes(10) });
            Settle();
            Assert.True(window.Overlay.IsShown);
            Assert.StartsWith(AnonymousWords.Banner, window.Overlay.BarText);
            Assert.StartsWith(AnonymousWords.Banner, window.StatusText);
            window.Render(Online(host));

            // back to the normal look (another address, a design that is gone)
            window.ApplyBrand(null);
            Settle();
            Assert.Equal(("QuickDesk", "QuickDesk", "", "", ""), (window.Title, window.HeadName, window.WelcomeText, window.BrandNoteText, window.PoweredBy));
            Assert.False(window.ShowsBrandLogo);
            Assert.Empty(window.ContactButtons);
            Assert.Equal(before, Accent(window, ThemeVariant.Light));
        }
        finally
        {
            window.ApplyBrand(null);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheDesignsNoteStandsUnderTheFixedSentenceOfTheQuestionWhoseDefaultStaysAblehnen()
    {
        var (window, host) = Open(Target);
        try
        {
            window.Render(Online(host));
            window.ApplyBrand(new QuickDeskBrandData(Design(), Logo));
            using var cancel = new CancellationTokenSource();
            var answer = window.AskAsync(new DeskRequest("Max Mustermann", "Muster IT", true, cancel.Token) { Mode = DeskModes.Control });
            Settle();

            var dialog = window.Dialog!;
            var plain = new AccessDialog(new DeskRequest("Max Mustermann", "Muster IT", true, CancellationToken.None) { Mode = DeskModes.Control }, "desk.rltx.de");
            // the fixed sentence is the same as without a design; the note comes right after it
            Assert.Equal(plain.Body, dialog.Body);
            Assert.Equal(plain.Question, dialog.Question);
            Assert.Null(plain.QuestionNote);
            Assert.Equal("Unsere Mitarbeiter nennen Ihnen am Telefon immer ihren Namen.", dialog.QuestionNote);
            var lines = dialog.PersonLines;
            Assert.Equal(lines.ToList().IndexOf(dialog.Body) + 1, lines.ToList().IndexOf(dialog.QuestionNote!));
            Assert.True(dialog.DeclineButton.IsDefault);
            Assert.True(dialog.DeclineButton.IsCancel);
            Assert.False(dialog.AllowButton.IsDefault);
            plain.Close();
            SaveBranded(dialog, "question-branded-light");

            dialog.DeclineButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle();
            Assert.False(await answer.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally
        {
            window.ApplyBrand(null);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ASlowServerLetsTheWindowComeWithoutTheDesignWhichFollowsWhenItArrives()
    {
        await using var server = await BrandServerAsync();
        server.BrandDelay = TimeSpan.FromSeconds(1.5);
        var target = LinkTarget(server);
        var started = DateTime.UtcNow;
        var loading = QuickDeskBrand.Begin(target, TimeSpan.FromMilliseconds(200));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(1.2), "the start waited for the slow server");
        Assert.False(loading.IsCompleted);

        var (window, _) = Open(target);
        try
        {
            window.UseBrand(loading);
            Settle();
            Assert.Equal("QuickDesk", window.HeadName);

            await Until(() => window.HeadName == "Muster IT GmbH", "the design after it arrived", pump: true);
            Assert.Equal("Muster IT GmbH – QuickDesk", window.Title);
        }
        finally
        {
            window.ApplyBrand(null);
            window.Close();
        }

        // the default wait of the program is three seconds
        Assert.Equal(TimeSpan.FromSeconds(3), QuickDeskBrand.StartWait);

        // a quick server: the design is there before the window
        server.BrandDelay = TimeSpan.Zero;
        var quick = QuickDeskBrand.Begin(target, QuickDeskBrand.StartWait);
        Assert.True(quick.IsCompletedSuccessfully);
        Assert.NotNull(quick.Result);
    }

    [AvaloniaFact]
    public void TheBrandedWindowInLightAndDark()
    {
        var (window, host) = Open(QuickDeskName.Create(new Uri("https://desk.matcloud.info"), null, null, LinkCode));
        try
        {
            window.Render(Online(host) with { ServerName = "MatDesk", ServerAddress = "desk.matcloud.info" });
            window.ApplyBrand(new QuickDeskBrandData(Design(), Logo));
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                Application.Current!.RequestedThemeVariant = theme;
                Settle();
                Assert.Equal("Muster IT GmbH", window.HeadName);
                SaveBranded(window, $"branded-{theme}");
            }
        }
        finally
        {
            Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
            window.ApplyBrand(null);
            window.Close();
        }
    }

    private static void SaveBranded(Window window, string name) => Save(window, name);

    private static Color Accent(Control control, ThemeVariant theme) =>
        control.TryFindResource("Mat.Accent.Color", theme, out var value) && value is Color colour ? colour : throw new InvalidOperationException("no accent");

    private static List<string> AllTexts(Control root) =>
        [.. Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<TextBlock>().Select(block => block.Text ?? "")];
}

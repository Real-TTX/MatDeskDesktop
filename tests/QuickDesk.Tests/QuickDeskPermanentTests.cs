using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent.Desk;
using Matgate.Agent.Install;
using QuickDesk.Business;
using QuickDesk.Windows;
using MatDesk.Core.Business;

namespace QuickDesk.Tests;

/// <summary>
/// "Dauerhafter Zugriff aus QuickDesk" on the customer's PC (docs/matdesk-plan.md, step 11 B): the question "Dauerhaften Zugriff erlauben?" with what it means and how to remove it (default "Ablehnen"), nothing without the
/// yes, the installer only after the yes of exactly that offer and with the one-time permit in a file (never on a command line), a declined question for administrator rights leaves nothing behind, and the window says where it is.
/// </summary>
public sealed class QuickDeskPermanentTests
{
    private static string ThemeName() => Avalonia.Application.Current!.RequestedThemeVariant == Avalonia.Styling.ThemeVariant.Dark ? "dark" : "light";

    private static async Task Until(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Not true in time: " + what);
            await Task.Delay(10);
        }
    }

    /// <summary>A host with a question and an installer of the test; a session is let in (the offer counts only in an accepted session).</summary>
    private static async Task<QuickDeskHost> OnlineHostAsync(FakeDeskHostServer server, Func<DeskPermanentRequest, Task<bool>>? confirm, Func<DeskPermanentGrant, CancellationToken, Task<DeskPermanentResult>>? install)
    {
        var host = new QuickDeskHost(QuickDeskName.Create(server.Address, "K7Q2", null), _ => Task.FromResult(true), "ANNA-PC", "1.2.3", TimeSpan.FromMilliseconds(20), () => "Abc234", confirm, install);
        host.Start();
        await Until(() => host.State.Phase == QuickDeskPhase.Online, "online");
        await server.HelloAsync("s1", inviteOwner: true);
        Assert.Equal(DeskOps.Accepted, (await server.NextAnswerAsync())!.Op);
        await Until(() => host.State.Phase == QuickDeskPhase.Watching, "watching");
        return host;
    }

    [Fact]
    public async Task WithoutAYesNothingIsInstalledNoMatterWhatTheServerSends()
    {
        await using var server = await FakeDeskHostServer.StartAsync();
        var installs = new List<DeskPermanentGrant>();
        var asked = new List<DeskPermanentRequest>();
        var host = await OnlineHostAsync(server, request =>
        {
            asked.Add(request);
            return Task.FromResult(false);
        }, (grant, _) =>
        {
            installs.Add(grant);
            return Task.FromResult(new DeskPermanentResult(true));
        });

        await server.OfferPermanentAsync("s1", "offer0001", supporter: "Anna Schmidt");
        var reply = await server.NextAnswerAsync();
        Assert.Equal((DeskOps.PermanentReply, false), (reply!.Op, reply.Data!["allow"]!.GetValue<bool>()));
        Assert.Equal("offer0001", reply.Text("offer"));
        Assert.Equal(("Anna Schmidt", "Support Schmoldt IT"), (asked.Single().Supporter, asked.Single().Server));

        // a permit that comes anyway (a server that lies, a replayed frame) is not executed
        await server.PermitAsync("s1", "offer0001", DeskApi.PermitPrefix + new string('A', 43));
        await Task.Delay(300);
        Assert.Empty(installs);
        Assert.Null(host.State.Permanent);
        host.Stop();
    }

    [Fact]
    public async Task TheYesLeadsToTheInstallerAndTheWindowsStateAndTheServerHearsHowItEnded()
    {
        await using var server = await FakeDeskHostServer.StartAsync();
        DeskPermanentGrant? installed = null;
        var host = await OnlineHostAsync(server, _ => Task.FromResult(true), async (grant, _) =>
        {
            installed = grant;
            await Task.Delay(100);
            return new DeskPermanentResult(true);
        });

        // the name of the supporter is cleaned: a control character and the right-to-left override do not reach the dialog
        await server.OfferPermanentAsync("s1", "offer0002", supporter: "Anna‮ Schmidt\u0007", server: "Support Schmoldt IT");
        var reply = await server.NextAnswerAsync();
        Assert.True(reply!.Data!["allow"]!.GetValue<bool>());
        var permit = DeskApi.PermitPrefix + new string('B', 43);
        await server.PermitAsync("s1", "offer0002", permit);

        var result = await server.NextAnswerAsync();
        Assert.Equal((DeskOps.PermitResult, true), (result!.Op, result.Data!["ok"]!.GetValue<bool>()));
        Assert.Equal(("offer0002", "s1"), (result.Text("offer"), result.Text("session")));
        Assert.Equal((permit, "Anna Schmidt", 600), (installed!.Permit, installed.Supporter, installed.ExpiresIn));
        await Until(() => host.State.Permanent is { Step: DeskPermanentStep.Done }, "done");
        Assert.Equal("Anna Schmidt", host.State.Permanent!.Supporter);

        // the same permit again is not run a second time
        await server.PermitAsync("s1", "offer0002", permit);
        await Task.Delay(300);
        host.Stop();
    }

    [Fact]
    public async Task TheSupporterLeavingClosesTheQuestionAndAYesAfterThatCountsForNothing()
    {
        await using var server = await FakeDeskHostServer.StartAsync();
        var installs = 0;
        var answer = new TaskCompletionSource<bool>();
        DeskPermanentRequest? seen = null;
        var host = await OnlineHostAsync(server, request =>
        {
            seen = request;
            return answer.Task;
        }, (_, _) =>
        {
            installs++;
            return Task.FromResult(new DeskPermanentResult(true));
        });

        await server.OfferPermanentAsync("s1", "offer0003");
        await Until(() => host.State.Permanent is { Step: DeskPermanentStep.Asking }, "asking");
        await server.CancelPermanentAsync("s1", "offer0003");
        await Until(() => seen is { Cancelled.IsCancellationRequested: true }, "the question is withdrawn");
        answer.SetResult(true);
        await Until(() => host.State.Permanent is null, "idle again");
        await server.PermitAsync("s1", "offer0003", DeskApi.PermitPrefix + new string('C', 43));
        await Task.Delay(300);
        Assert.Equal(0, installs);
        host.Stop();
    }

    // The release agent-latest as a fake: a manifest and a program with the sha256 the manifest says.
    private sealed class FakeRelease : HttpMessageHandler
    {
        public byte[] Program { get; } = Encoding.ASCII.GetBytes("MZ-the-agent-program");

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var platform = AgentPackage.Platform!;
            if (path.EndsWith("/" + AgentPackage.ManifestName(platform), StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { version = "0.20.0.5", sha256 = Convert.ToHexString(SHA256.HashData(Program)), size = Program.Length }), Encoding.UTF8, "application/json"),
                });
            }

            return Task.FromResult(path.EndsWith("/" + AgentPackage.ProgramName(platform), StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Program) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task TheDefaultInstallerRunsTheSetupWithThePermitInAFileAndAnsweringNoToTheRightsQuestionLeavesNothing()
    {
        await using var server = await FakeDeskHostServer.StartAsync();
        AgentPackage.HandlerForTests = () => new FakeRelease();
        var runs = new List<(string[] Arguments, string? Permit)>();
        var decline = false;
        ElevatedAgent.RunnerForTests = (_, arguments, _) =>
        {
            var file = arguments.ToList().IndexOf("--permit-file") is var index and >= 0 ? arguments[index + 1] : null;
            runs.Add(([.. arguments], file is null ? null : File.ReadAllText(file)));
            return decline ? Task.FromException<int>(new AgentElevationDeclinedException(ElevatedAgent.DeclinedText)) : Task.FromResult(ElevatedAgent.SetupOk);
        };
        try
        {
            var host = await OnlineHostAsync(server, _ => Task.FromResult(true), install: null);

            await server.OfferPermanentAsync("s1", "offer0004", supporter: "Anna Schmidt");
            Assert.True((await server.NextAnswerAsync())!.Data!["allow"]!.GetValue<bool>());
            var permit = DeskApi.PermitPrefix + new string('D', 43);
            await server.PermitAsync("s1", "offer0004", permit);
            var done = await server.NextAnswerAsync();
            Assert.True(done!.Data!["ok"]!.GetValue<bool>());

            // the setup was started with the program's own arguments - the permit only in the file, not on the command line
            var run = Assert.Single(runs);
            Assert.Equal(permit, run.Permit);
            Assert.DoesNotContain(permit, string.Join(' ', run.Arguments), StringComparison.Ordinal);
            Assert.Equal(["setup", "--desk"], run.Arguments.Take(2));
            Assert.Equal("quickdesk", run.Arguments[run.Arguments.ToList().IndexOf("--origin") + 1]);
            Assert.Equal("Anna Schmidt", run.Arguments[run.Arguments.ToList().IndexOf("--supporter") + 1]);
            Assert.Equal("ANNA-PC", run.Arguments[run.Arguments.ToList().IndexOf("--name") + 1]);

            // the next offer: the question for administrator rights is declined - "cancelled", nothing left
            decline = true;
            await server.OfferPermanentAsync("s1", "offer0005", supporter: "Anna Schmidt");
            Assert.True((await server.NextAnswerAsync())!.Data!["allow"]!.GetValue<bool>());
            await server.PermitAsync("s1", "offer0005", DeskApi.PermitPrefix + new string('E', 43));
            var cancelled = await server.NextAnswerAsync();
            Assert.Equal((false, DeskPermanentResult.Cancelled), (cancelled!.Data!["ok"]!.GetValue<bool>(), cancelled.Text("reason")));
            await Until(() => host.State.Permanent is { Step: DeskPermanentStep.Failed }, "failed");
            Assert.Contains("Administratorrechten", host.State.Permanent!.Result!.Message, StringComparison.Ordinal);
            host.Stop();
        }
        finally
        {
            AgentPackage.HandlerForTests = null;
            ElevatedAgent.RunnerForTests = null;
        }

        Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), "QuickDesk-agent-*"));
    }

    [AvaloniaFact]
    public async Task TheQuestionSaysWhoWhatAndHowToRemoveItAndTheDefaultIsNo()
    {
        foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            Avalonia.Application.Current!.RequestedThemeVariant = theme;
            var (window, host) = QuickDeskWindowTests.Open(QuickDeskWindowTests.Target);
            window.Render(QuickDeskWindowTests.Online(host, QuickDeskPhase.Watching, "Anna Schmidt"));
            using var cancel = new CancellationTokenSource();
    
            var answer = window.AskPermanentAsync(new DeskPermanentRequest("Anna Schmidt", "Support Schmoldt IT", cancel.Token));
            QuickDeskWindowTests.Settle();
    
            var dialog = window.PermanentQuestion!;
            Assert.NotNull(dialog);
            Assert.True(dialog.Topmost);
            Assert.Equal("Dauerhaften Zugriff erlauben?", dialog.Question);
            var text = QuickDeskWindowTests.FindText(dialog);
            Assert.Contains("Anna Schmidt", text, StringComparison.Ordinal);
            Assert.Contains("über desk.rltx.de (nennt sich „Support Schmoldt IT“)", text, StringComparison.Ordinal);
            Assert.Contains("künftig ohne Nachfrage", dialog.Body, StringComparison.Ordinal);
            Assert.Contains("auch wenn QuickDesk nicht läuft", dialog.Body, StringComparison.Ordinal);
            Assert.Contains("Matgate Agent", dialog.Body, StringComparison.Ordinal);
            Assert.Contains("rote Leiste oben", dialog.Body, StringComparison.Ordinal);
            Assert.Contains("Einstellungen › Apps › „Matgate Agent – Fernwartung durch Anna Schmidt (Support Schmoldt IT)“ deinstallieren", dialog.Body, StringComparison.Ordinal);
            Assert.Contains("„Fernwartung entfernen (Matgate Agent)“ im Ordner Programme", dialog.Body, StringComparison.Ordinal);
            // "Ablehnen" is what Enter and Escape do; "Erlauben" is never the default
            Assert.True(dialog.DeclineButton.IsDefault && dialog.DeclineButton.IsCancel);
            Assert.False(dialog.AllowButton.IsDefault);
            Assert.False(answer.IsCompleted);
            QuickDeskWindowTests.Save(dialog, "permanent-question-" + ThemeName());
    
            dialog.AllowButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            QuickDeskWindowTests.Settle();
            Assert.True(await answer.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Null(window.PermanentQuestion);
            window.Close();
        }
        Avalonia.Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
    }

    [AvaloniaFact]
    public async Task TheQuestionNamesTheExistingRemoteMaintenanceItWouldReplaceAndAYesCoversIt()
    {
        var (window, host) = QuickDeskWindowTests.Open(QuickDeskWindowTests.Target);
        window.Render(QuickDeskWindowTests.Online(host, QuickDeskPhase.Watching, "Anna Schmidt"));
        using var cancel = new CancellationTokenSource();

        var answer = window.AskPermanentAsync(new DeskPermanentRequest("Anna Schmidt", "Support Schmoldt IT", cancel.Token, "Berta Meier (Matgate)"));
        QuickDeskWindowTests.Settle();

        var dialog = window.PermanentQuestion!;
        Assert.Equal("Berta Meier (Matgate)", dialog.Replaces);
        Assert.Contains("Dies ersetzt die bestehende Fernwartung durch Berta Meier (Matgate).", dialog.Body, StringComparison.Ordinal);
        Assert.Contains("künftig ohne Nachfrage", dialog.Body, StringComparison.Ordinal);
        // still "Ablehnen" by default: the yes is the customer's and covers the replacement
        Assert.True(dialog.DeclineButton.IsDefault && dialog.DeclineButton.IsCancel);
        Assert.False(dialog.AllowButton.IsDefault);
        QuickDeskWindowTests.Save(dialog, "permanent-question-replaces-light");
        dialog.AllowButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        QuickDeskWindowTests.Settle();
        Assert.True(await answer.WaitAsync(TimeSpan.FromSeconds(5)));

        // nothing is replaced: no sentence about it
        var plain = window.AskPermanentAsync(new DeskPermanentRequest("Anna Schmidt", "Support Schmoldt IT", cancel.Token));
        QuickDeskWindowTests.Settle();
        Assert.Null(window.PermanentQuestion!.Replaces);
        Assert.DoesNotContain("ersetzt", window.PermanentQuestion.Body, StringComparison.Ordinal);
        window.PermanentQuestion.DeclineButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        QuickDeskWindowTests.Settle();
        Assert.False(await plain.WaitAsync(TimeSpan.FromSeconds(5)));
        window.Close();
    }

    [AvaloniaFact]
    public async Task DecliningClosingAndTheSupporterLeavingAreAllNo()
    {
        var (window, host) = QuickDeskWindowTests.Open(QuickDeskWindowTests.Target);
        window.Render(QuickDeskWindowTests.Online(host, QuickDeskPhase.Watching, "Anna"));
        using var cancel = new CancellationTokenSource();

        var declined = window.AskPermanentAsync(new DeskPermanentRequest("Anna", "Support", cancel.Token));
        QuickDeskWindowTests.Settle();
        window.PermanentQuestion!.DeclineButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        QuickDeskWindowTests.Settle();
        Assert.False(await declined.WaitAsync(TimeSpan.FromSeconds(5)));

        var closed = window.AskPermanentAsync(new DeskPermanentRequest("Anna", "Support", cancel.Token));
        QuickDeskWindowTests.Settle();
        window.PermanentQuestion!.Close();
        QuickDeskWindowTests.Settle();
        Assert.False(await closed.WaitAsync(TimeSpan.FromSeconds(5)));

        using var left = new CancellationTokenSource();
        var withdrawn = window.AskPermanentAsync(new DeskPermanentRequest("Anna", "Support", left.Token));
        QuickDeskWindowTests.Settle();
        Assert.NotNull(window.PermanentQuestion);
        left.Cancel();
        QuickDeskWindowTests.Settle();
        Assert.False(await withdrawn.WaitAsync(TimeSpan.FromSeconds(5)));
        window.Close();
    }

    [AvaloniaFact]
    public void TheNamesInTheQuestionAreCleanedAndTheWindowStaysWhileTheInstallerRuns()
    {
        foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            Avalonia.Application.Current!.RequestedThemeVariant = theme;
            var (window, host) = QuickDeskWindowTests.Open(QuickDeskWindowTests.Target);
            window.Render(QuickDeskWindowTests.Online(host));
            Assert.False(window.PermanentCard.IsVisible);
    
            host.State = host.State with { Permanent = new QuickDeskPermanent(DeskPermanentStep.Installing, "Anna Schmidt", null) };
            window.Render(host.State);
            Assert.True(window.PermanentCard.IsVisible);
            Assert.Contains("wird eingerichtet", window.PermanentTitle, StringComparison.Ordinal);
            Assert.Contains("Rückfrage nach Administratorrechten", window.PermanentText, StringComparison.Ordinal);
            Assert.False(window.QuitButton.IsEnabled);
            QuickDeskWindowTests.Save(window, "permanent-installing-" + ThemeName());
    
            // closing the window does not leave a setup nobody can see: it stays while the installer runs
            window.Close();
            QuickDeskWindowTests.Settle();
            Assert.Equal(0, host.Stops);
    
            host.State = host.State with { Permanent = new QuickDeskPermanent(DeskPermanentStep.Done, "Anna Schmidt", new DeskPermanentResult(true)) };
            window.Render(host.State);
            Assert.Contains("ist eingerichtet", window.PermanentTitle, StringComparison.Ordinal);
            Assert.Contains("Anna Schmidt kann diesen PC künftig ohne Nachfrage erreichen", window.PermanentText, StringComparison.Ordinal);
            Assert.Contains("Entfernen:", window.PermanentText, StringComparison.Ordinal);
            Assert.True(window.QuitButton.IsEnabled);
            QuickDeskWindowTests.Save(window, "permanent-done-" + ThemeName());
    
            host.State = host.State with { Permanent = new QuickDeskPermanent(DeskPermanentStep.Failed, null, new DeskPermanentResult(false, DeskPermanentResult.Cancelled, ElevatedAgent.DeclinedText)) };
            window.Render(host.State);
            Assert.Contains("nicht eingerichtet", window.PermanentTitle, StringComparison.Ordinal);
            Assert.Contains("Es ist nichts zurückgeblieben.", window.PermanentText, StringComparison.Ordinal);
            window.Close();
            QuickDeskWindowTests.Settle();
            Assert.Equal(1, host.Stops);
        }
        Avalonia.Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
    }

    [Fact]
    public void TheSentenceNamesTheSupporterAndTheServerInTheProgramEntry()
    {
        var pieces = PermanentDialog.Sentence("Anna Schmidt", "Support Schmoldt IT");
        Assert.Contains(pieces, piece => piece.Bold && piece.Text == "künftig ohne Nachfrage");
        Assert.Contains(pieces, piece => piece.Bold && piece.Text == "auch wenn QuickDesk nicht läuft");
        Assert.Contains("„Matgate Agent – Fernwartung durch Anna Schmidt (Support Schmoldt IT)“", string.Concat(pieces.Select(piece => piece.Text)), StringComparison.Ordinal);
    }
}

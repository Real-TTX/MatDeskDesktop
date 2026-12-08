using Matgate.Agent.Desk;
using Mat.Remote.Contracts.Desk;
using ThixDesk.Core.Business;
using ThixDesk.Core.Infrastructure;
using ThixDesk.Core.Models;

namespace ThixDesk.Tests;

/// <summary>
/// "Diesen PC freigeben" (attended): the host of QuickDesk behind the server of the user's choice - ID and password, the question before every access, who may ask
/// (the password, or the user's own invitation), what happens when the person says no, when the switch goes off and when ThixDesk starts again.
/// </summary>
public sealed partial class ShareThisPcTests
{
    private static async Task Until(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Not true in time: " + what);
            }

            await Task.Delay(10);
        }
    }

    private static async Task<DeskServerAccount> AccountAsync(FakeShareServer server, bool signedIn = false)
    {
        var account = await DeskServers.SaveAsync(new DeskServerAccount { Name = "Büro", ServerUrl = server.Address.ToString().TrimEnd('/') });
        if (!signedIn)
        {
            return account;
        }

        var protectedToken = TokenStore.Save(account.Id.ToString("D"), FakeShareServer.UserToken, SecretKind.Server);
        SettingsService.UpdateServers(settings => settings with
        {
            Servers = [.. settings.Servers.Select(item => item.Id == account.Id ? item with { DeviceId = Guid.NewGuid(), ProtectedToken = protectedToken, UserName = "anna", DisplayName = "Anna" } : item)],
        });
        return DeskServers.Require(account.Id);
    }

    private static void Quick()
    {
        ShareThisPc.RetryDelayForTests = TimeSpan.FromMilliseconds(20);
        ShareThisPc.PasswordForTests = () => "Abc234";
    }

    [Fact]
    public async Task ItShowsTheIdAndThePasswordAndRegistersThisComputerWithoutAnInvitation()
    {
        using var data = new TestData();
        Quick();
        await using var server = await FakeShareServer.StartAsync();
        var account = await AccountAsync(server);
        Assert.Equal(SharePhase.Off, ShareThisPc.State.Phase);

        await ShareThisPc.StartAsync(account.Id);
        await server.HostAsync();
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online");

        var state = ShareThisPc.State;
        Assert.Equal(("123456789", "123 456 789", "Abc234", account.Id), (state.DeskId, state.FormattedId, state.Password, state.ServerId));
        Assert.Equal($"127.0.0.1:{server.Address.Port}", state.ServerAddress);
        var registration = Assert.Single(server.Registrations);
        Assert.Equal((AppInfo.MachineName, null), (registration.Name, registration.Invite));
        Assert.Equal(AppInfo.Version, registration.Version);
        // The switch is remembered for the next start.
        Assert.Equal((true, account.Id), (SettingsService.Get().ShareThisPc, SettingsService.Get().ShareServerId));
    }

    [Fact]
    public async Task NobodyIsLetInWithoutTheQuestionAndTheAnswerYesLetsThemIn()
    {
        using var data = new TestData();
        Quick();
        var asked = new List<DeskRequest>();
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ShareThisPc.Ask = request =>
        {
            asked.Add(request);
            return answer.Task;
        };
        await using var server = await FakeShareServer.StartAsync();
        await ShareThisPc.StartAsync((await AccountAsync(server)).Id);
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online");

        await server.HelloAsync("s1", viewer: "Max Mustermann", server: "Büro");
        var auth = await server.NextAnswerAsync();
        Assert.Equal((DeskOps.Auth, true), (auth!.Op, auth.Bool("passwordRequired")));
        Assert.Empty(asked);

        // A wrong password is asked again and never reaches the person.
        await server.PasswordAsync("s1", "wrong1");
        Assert.Equal(2, (await server.NextAnswerAsync())!.Int("attemptsLeft"));
        Assert.Empty(asked);

        await server.PasswordAsync("s1", "Abc234");
        await Until(() => asked.Count == 1, "the question");
        Assert.Equal(("Max Mustermann", "Büro", false), (asked[0].Viewer, asked[0].Server, asked[0].Invited));
        Assert.Equal((SharePhase.Asking, "Max Mustermann"), (ShareThisPc.State.Phase, ShareThisPc.State.Viewer));

        answer.SetResult(true);
        Assert.Equal(DeskOps.Accepted, (await server.NextAnswerAsync())!.Op);
        Assert.Equal(SharePhase.Watching, ShareThisPc.State.Phase);

        // The viewer goes: back to online, free for the next.
        await server.ByeAsync("s1");
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online again");
    }

    [Fact]
    public async Task SayingNoOrBeingAskedByNobodyIsNoAndNothingOpens()
    {
        using var data = new TestData();
        Quick();
        ShareThisPc.Ask = _ => Task.FromResult(false);
        await using var server = await FakeShareServer.StartAsync();
        await ShareThisPc.StartAsync((await AccountAsync(server)).Id);
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online");

        await server.HelloAsync("s1");
        await server.NextAnswerAsync();
        await server.PasswordAsync("s1", "Abc234");
        var denied = await server.NextAnswerAsync();
        Assert.Equal((DeskOps.Denied, DeskDeniedReasons.Declined), (denied!.Op, denied.Text("reason")));
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online again");

        // Nobody to ask (no window): the same.
        ShareThisPc.Ask = null;
        await server.HelloAsync("s2");
        await server.NextAnswerAsync();
        await server.PasswordAsync("s2", "Abc234");
        Assert.Equal(DeskDeniedReasons.Declined, (await server.NextAnswerAsync())!.Text("reason"));
    }

    [Fact]
    public async Task TheUsersOwnInvitationNeedsNoPasswordButTheQuestionStays()
    {
        using var data = new TestData();
        Quick();
        var asked = new List<DeskRequest>();
        ShareThisPc.Ask = request =>
        {
            asked.Add(request);
            return Task.FromResult(true);
        };
        await using var server = await FakeShareServer.StartAsync();
        server.Mode = DeskApi.QuickInvite;
        var account = await AccountAsync(server, signedIn: true);

        // A server that takes only hosts with an invitation: ThixDesk makes one for this computer.
        await ShareThisPc.StartAsync(account.Id);
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online");
        Assert.Equal(ShareThisPc.InviteNote(), Assert.Single(server.Invites).Note);
        Assert.StartsWith("Diesen PC freigeben: ", ShareThisPc.InviteNote());
        Assert.Equal("K7Q2", Assert.Single(server.Registrations).Invite);

        await server.HelloAsync("s1", viewer: "Anna", inviteOwner: true);
        Assert.Equal(DeskOps.Accepted, (await server.NextAnswerAsync())!.Op);
        Assert.Equal(("Anna", true), (asked.Single().Viewer, asked.Single().Invited));
    }

    [Fact]
    public void TheNoteOfTheInvitationFitsTheServersLimitWhateverTheComputerIsCalled()
    {
        using var data = new TestData();
        AppInfo.Pin("1.0.0", machineName: new string('M', 120));

        try
        {
            Assert.Equal(80, ShareThisPc.InviteNote().Length);
        }
        finally
        {
            AppInfo.Pin(null);
        }
    }

    [Fact]
    public async Task AServerThatTakesOnlyInvitedHostsNeedsTheSignInAndAServerWithoutQuickDeskCannotShare()
    {
        using var data = new TestData();
        Quick();
        await using var server = await FakeShareServer.StartAsync();
        server.Mode = DeskApi.QuickInvite;
        var account = await AccountAsync(server);

        var notSignedIn = await Assert.ThrowsAsync<BusinessException>(() => ShareThisPc.StartAsync(account.Id));
        Assert.Contains("erst dort anmelden", notSignedIn.Message, StringComparison.Ordinal);

        server.Mode = DeskApi.QuickOff;
        var off = await Assert.ThrowsAsync<BusinessException>(() => ShareThisPc.StartAsync(account.Id));
        Assert.Contains("QuickDesk ist dort ausgeschaltet", off.Message, StringComparison.Ordinal);

        Assert.False(SettingsService.Get().ShareThisPc);
        Assert.Equal(SharePhase.Off, ShareThisPc.State.Phase);
        Assert.Empty(server.Registrations);
    }

    [Fact]
    public async Task SwitchingOffStopsTheHostAndTheSwitchStaysOffForTheNextStart()
    {
        using var data = new TestData();
        Quick();
        await using var server = await FakeShareServer.StartAsync();
        var account = await AccountAsync(server);
        await ShareThisPc.StartAsync(account.Id);
        var socket = await server.HostAsync();
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online");

        ShareThisPc.Stop();

        Assert.Equal(SharePhase.Off, ShareThisPc.State.Phase);
        Assert.False(SettingsService.Get().ShareThisPc);
        await Until(() => socket.State != System.Net.WebSockets.WebSocketState.Open, "the socket closed");
        await ShareThisPc.ResumeAsync();
        Assert.Equal(SharePhase.Off, ShareThisPc.State.Phase);
    }

    [Fact]
    public async Task ClosingThixDeskEndsTheShareButKeepsTheSwitchAndTheNextStartSharesAgain()
    {
        using var data = new TestData();
        Quick();
        await using var server = await FakeShareServer.StartAsync();
        var account = await AccountAsync(server);
        await ShareThisPc.StartAsync(account.Id);
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online");

        ShareThisPc.StopForExit();
        Assert.Equal(SharePhase.Off, ShareThisPc.State.Phase);
        Assert.True(SettingsService.Get().ShareThisPc);

        server.ForgetHost();
        await ShareThisPc.ResumeAsync();
        await server.HostAsync();
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online again");
        Assert.Equal(2, server.Registrations.Count);
    }

    [Fact]
    public async Task ASwitchThatWasOnAndWhoseServerIsGoneStaysOnButSaysNothingOfTheServer()
    {
        using var data = new TestData();
        Quick();
        SettingsService.UpdateShare(settings => settings with { ShareThisPc = true });

        await ShareThisPc.ResumeAsync();

        // No server any more: nothing to share through, the switch is off (nothing is left that could be on).
        Assert.False(SettingsService.Get().ShareThisPc);
        Assert.Equal(SharePhase.Off, ShareThisPc.State.Phase);
    }

    [Fact]
    public async Task ANewPasswordIsGivenAndThePersonCanEndTheSessionWhichLeavesTheShareOnline()
    {
        using var data = new TestData();
        ShareThisPc.RetryDelayForTests = TimeSpan.FromMilliseconds(20);
        var passwords = new Queue<string>(["Abc234", "Xyz789"]);
        ShareThisPc.PasswordForTests = () => passwords.Dequeue();
        ShareThisPc.Ask = _ => Task.FromResult(true);
        await using var server = await FakeShareServer.StartAsync();
        await ShareThisPc.StartAsync((await AccountAsync(server)).Id);
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online");
        Assert.Equal("Abc234", ShareThisPc.State.Password);

        ShareThisPc.NewPassword();
        Assert.Equal("Xyz789", ShareThisPc.State.Password);

        await server.HelloAsync("s1");
        await server.NextAnswerAsync();
        await server.PasswordAsync("s1", "Xyz789");
        Assert.Equal(DeskOps.Accepted, (await server.NextAnswerAsync())!.Op);
        Assert.Equal(SharePhase.Watching, ShareThisPc.State.Phase);

        await ShareThisPc.EndSessionAsync();

        Assert.Equal(SharePhase.Online, ShareThisPc.State.Phase);
        Assert.Null(ShareThisPc.State.Viewer);
    }

    [Fact]
    public async Task AnAdministratorCanSwitchSharingOffAndTheConfigurationLockHoldsIt()
    {
        using var data = new TestData();
        Quick();
        await using var server = await FakeShareServer.StartAsync();
        var account = await AccountAsync(server);

        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableSharing");
        var disabled = await Assert.ThrowsAsync<BusinessException>(() => ShareThisPc.StartAsync(account.Id));
        Assert.Contains("DisableSharing", disabled.Message, StringComparison.Ordinal);

        AccessPolicy.UsePolicyReaderForTests(name => name == "LockConfiguration");
        var locked = await Assert.ThrowsAsync<BusinessException>(() => ShareThisPc.StartAsync(account.Id));
        Assert.Contains("LockConfiguration", locked.Message, StringComparison.Ordinal);

        Assert.Empty(server.Registrations);
        Assert.Equal(SharePhase.Off, ShareThisPc.State.Phase);
    }

    [Fact]
    public async Task ItIsLoggedWhoAskedAndHowThePersonAnsweredButNeverThePassword()
    {
        using var data = new TestData();
        Quick();
        ShareThisPc.Ask = _ => Task.FromResult(true);
        await using var server = await FakeShareServer.StartAsync();
        await ShareThisPc.StartAsync((await AccountAsync(server)).Id);
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online");
        await server.HelloAsync("s1", viewer: "Max Mustermann");
        await server.NextAnswerAsync();
        await server.PasswordAsync("s1", "Abc234");
        await server.NextAnswerAsync();
        ShareThisPc.Stop();

        var log = string.Join('\n', Directory.GetFiles(AppPaths.LogDirectory).Select(File.ReadAllText));
        Assert.Contains("Max Mustermann", log, StringComparison.Ordinal);
        Assert.Contains("was let in", log, StringComparison.Ordinal);
        Assert.Contains("Share this PC: off", log, StringComparison.Ordinal);
        Assert.DoesNotContain("Abc234", log, StringComparison.Ordinal);
    }
}

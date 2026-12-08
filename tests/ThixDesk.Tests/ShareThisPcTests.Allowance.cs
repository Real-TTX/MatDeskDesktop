using System.Text.Json.Nodes;
using Matgate.Agent.Desk;
using Mat.Remote.Contracts.Desk;
using ThixDesk.Core.Business;
using ThixDesk.Core.Models;

namespace ThixDesk.Tests;

/// <summary>"Diesen PC freigeben": what the one who watches may do besides looking (and that every use is shown), a server that is not there at the start, and the invitation of this computer.</summary>
public sealed partial class ShareThisPcTests
{
    [Fact]
    public async Task TheSwitchesForClipboardFilesAndSoundStartOnAreRememberedAndReachTheHost()
    {
        using var data = new TestData();
        Quick();
        await using var server = await FakeShareServer.StartAsync();
        var account = await AccountAsync(server);
        Assert.Equal(ShareAllowance.All, ShareThisPc.State.Allowed);
        await ShareThisPc.StartAsync(account.Id);
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online");
        Assert.Equal(ShareAllowance.All, ShareThisPc.State.Allowed);
        var changes = 0;
        ShareThisPc.Changed += () => changes++;

        ShareThisPc.SetAllowed(files: false, audio: false);

        Assert.Equal(new ShareAllowance(true, false, false), ShareThisPc.State.Allowed);
        Assert.Equal(new ShareAllowance(true, false, false), SettingsService.Get().ShareAllowed);
        Assert.True(changes > 0);

        // The next start shares with what the person chose, not with everything on again.
        ShareThisPc.StopForExit();
        server.ForgetHost();
        await ShareThisPc.ResumeAsync();
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online again");
        Assert.Equal(new ShareAllowance(true, false, false), ShareThisPc.State.Allowed);
    }

    [Fact]
    public async Task EveryUseByTheViewerIsToldToThePersonAndAFileIsRefusedWhenFilesAreOff()
    {
        using var data = new TestData();
        Quick();
        ShareThisPc.Ask = _ => Task.FromResult(true);
        var told = new List<DeskNotice>();
        ShareThisPc.Notice += told.Add;
        await using var server = await FakeShareServer.StartAsync();
        await ShareThisPc.StartAsync((await AccountAsync(server)).Id);
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online");
        ShareThisPc.SetAllowed(files: false);
        await server.HelloAsync("s1", viewer: "Max Mustermann");
        await server.NextAnswerAsync();
        await server.PasswordAsync("s1", "Abc234");
        Assert.Equal(DeskOps.Accepted, (await server.NextAnswerAsync())!.Op);

        await server.SendAsync("screen.clip.begin", new JsonObject
        {
            ["session"] = "s1",
            ["id"] = "t1",
            ["to"] = "downloads",
            ["files"] = new JsonArray(new JsonObject { ["name"] = "a.txt", ["size"] = 1 }),
        });

        await Until(() => ShareThisPc.RecentNotices.Count == 1, "the notice");
        var entry = ShareThisPc.RecentNotices.Single();
        Assert.Equal((DeskNoticeKind.FileRefused, "Max Mustermann"), (entry.Notice.Kind, entry.Viewer));
        Assert.Equal(DeskNoticeKind.FileRefused, Assert.Single(told).Kind);
        // Gone with the share.
        ShareThisPc.Stop();
        Assert.Empty(ShareThisPc.RecentNotices);
    }

    [Fact]
    public async Task AServerThatIsNotThereAtTheStartKeepsTheSwitchOnSaysWhyAndSharesAsSoonAsItIsThere()
    {
        using var data = new TestData();
        Quick();
        await using var server = await FakeShareServer.StartAsync();
        var account = await AccountAsync(server);
        SettingsService.UpdateShare(settings => settings with { ShareThisPc = true, ShareServerId = account.Id });
        server.Reachable = false;

        await ShareThisPc.ResumeAsync();

        var waiting = ShareThisPc.State;
        Assert.Equal((SharePhase.Reconnecting, null, true), (waiting.Phase, waiting.DeskId, waiting.IsOn));
        Assert.False(string.IsNullOrEmpty(waiting.Problem));
        Assert.True(SettingsService.Get().ShareThisPc);
        Assert.Empty(server.Registrations);

        server.Reachable = true;
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online once the server is there");
        Assert.Equal("123456789", ShareThisPc.State.DeskId);
    }

    [Fact]
    public async Task SwitchingOffWhileWaitingForTheServerEndsTheWaiting()
    {
        using var data = new TestData();
        Quick();
        await using var server = await FakeShareServer.StartAsync();
        var account = await AccountAsync(server);
        SettingsService.UpdateShare(settings => settings with { ShareThisPc = true, ShareServerId = account.Id });
        server.Reachable = false;
        await ShareThisPc.ResumeAsync();
        Assert.Equal(SharePhase.Reconnecting, ShareThisPc.State.Phase);

        ShareThisPc.Stop();
        server.Reachable = true;
        await Task.Delay(300);

        Assert.Equal(SharePhase.Off, ShareThisPc.State.Phase);
        Assert.Empty(server.Registrations);
    }

    [Fact]
    public async Task TheInvitationOfThisComputerIsKeptAndNotMadeAnewAtEveryStartAndAnOldOneIsReplaced()
    {
        using var data = new TestData();
        Quick();
        await using var server = await FakeShareServer.StartAsync();
        server.Mode = DeskApi.QuickInvite;
        var account = await AccountAsync(server, signedIn: true);

        await ShareThisPc.StartAsync(account.Id);
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online");
        ShareThisPc.StopForExit();
        server.ForgetHost();
        await ShareThisPc.ResumeAsync();
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online again");

        // One invitation for two starts.
        Assert.Single(server.Invites);
        Assert.Equal(["K7Q2", "K7Q2"], server.Registrations.Select(registration => registration.Invite));

        // A week later it is not used any more: a new one.
        ShareThisPc.StopForExit();
        server.ForgetHost();
        SettingsService.UpdateShare(settings => settings with { ShareInvite = settings.ShareInvite! with { Created = ThixDesk.Core.Infrastructure.AppClock.UtcNow - TimeSpan.FromDays(7) } });
        await ShareThisPc.ResumeAsync();
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online with a new invitation");
        Assert.Equal(2, server.Invites.Count);
        Assert.Equal("K7Q3", server.Registrations[^1].Invite);
    }

    [Fact]
    public async Task AnInvitationTheServerNoLongerKnowsIsReplacedByItselfAndTheShareGoesOn()
    {
        using var data = new TestData();
        Quick();
        await using var server = await FakeShareServer.StartAsync();
        server.Mode = DeskApi.QuickInvite;
        var account = await AccountAsync(server, signedIn: true);
        await ShareThisPc.StartAsync(account.Id);
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online");
        ShareThisPc.StopForExit();
        server.ForgetHost();

        // The server forgot it (it ran out, or somebody deleted it) while ThixDesk was away.
        server.KnownInvites.Clear();
        await ShareThisPc.ResumeAsync();

        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online with a new invitation");
        Assert.Equal(2, server.Invites.Count);
        Assert.Equal("K7Q3", server.Registrations[^1].Invite);
        Assert.True(SettingsService.Get().ShareThisPc);
    }
}

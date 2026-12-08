using System.Runtime.CompilerServices;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent.Desk;
using ThixDesk.Core.Business;
using ThixDesk.Core.Infrastructure;
using ThixDesk.Core.Models;

namespace ThixDesk.Tests;

/// <summary>Every test of this program has the same machine id (the key of the PC then is the same wherever they run, and none reads the registry).</summary>
internal static class TestMachine
{
    public const string Id = "thixdesk-tests-machine-id";

    [ModuleInitializer]
    internal static void Pin() => Environment.SetEnvironmentVariable(PcKey.MachineIdVariable, Id);
}

/// <summary>
/// "Diesen PC freigeben", step 10 of the plan: the question names the mode, a watcher is let in as a watcher and may ask to steer (a question of its own, default no), the person can take the control
/// back and the session stays; the PC's key goes with the registration and the ID is shown as the PC's own; a second program with the same ID is waited out in words - and the installed agent
/// of this PC, when it holds the ID, is shown instead of a second host.
/// </summary>
public sealed partial class ShareThisPcTests
{
    [Fact]
    public async Task TheQuestionNamesTheModeAWatcherIsLetInAsAWatcherAndMayAskToSteer()
    {
        using var data = new TestData();
        Quick();
        var asked = new List<DeskRequest>();
        var states = new List<ShareState>();
        var answers = new Queue<bool>([true, true]);
        ShareThisPc.Ask = request =>
        {
            asked.Add(request);
            states.Add(ShareThisPc.State);
            return Task.FromResult(answers.Dequeue());
        };
        await using var server = await FakeShareServer.StartAsync();
        await ShareThisPc.StartAsync((await AccountAsync(server)).Id);
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online");

        // He wants to WATCH: the question says so, he is let in watching.
        await server.HelloAsync("s1", inviteOwner: true, mode: DeskModes.View);
        var accepted = await server.NextAnswerAsync();
        Assert.Equal((DeskOps.Accepted, DeskModes.View), (accepted!.Op, accepted.Text("mode")));
        Assert.Equal((DeskModes.View, DeskRequestKind.Access), (asked[0].Mode, asked[0].Kind));
        Assert.Equal((SharePhase.Asking, DeskModes.View, DeskRequestKind.Access), (states[0].Phase, states[0].AskedMode, states[0].AskedKind));
        await Until(() => ShareThisPc.State.Phase == SharePhase.Watching, "watching");
        var watching = ShareThisPc.State;
        Assert.Equal((DeskModes.View, true, false, null), (watching.ViewerMode, watching.IsViewing, watching.IsSteered, watching.AskedMode));

        // Nothing to take back from somebody who only watches.
        Assert.False(await ShareThisPc.RevokeControlAsync());

        // He asks to steer: the person is asked again - as a request, while he is already in - and says yes.
        await server.RequestControlAsync("s1");
        var granted = await server.NextAnswerAsync();
        Assert.Equal(("desk.mode", DeskModes.Control, "granted"), (granted!.Op, granted.Text("mode"), granted.Text("reason")));
        Assert.Equal((DeskModes.Control, DeskRequestKind.ControlRequest), (asked[1].Mode, asked[1].Kind));
        Assert.Equal((SharePhase.Watching, DeskRequestKind.ControlRequest, true), (states[1].Phase, states[1].AskedKind, states[1].ControlRequested));
        await Until(() => ShareThisPc.State.IsSteered, "steering");

        // The person takes the control back: same session, watching again.
        Assert.True(await ShareThisPc.RevokeControlAsync());
        var revoked = await server.NextAnswerAsync();
        Assert.Equal(("desk.mode", DeskModes.View, "revoked"), (revoked!.Op, revoked.Text("mode"), revoked.Text("reason")));
        var after = ShareThisPc.State;
        Assert.Equal((SharePhase.Watching, "Max Mustermann", true), (after.Phase, after.Viewer, after.IsViewing));
    }

    [Fact]
    public async Task ARequestToSteerThatIsRefusedLeavesTheWatcherWatchingAndAnAccessThatIsDeclinedLetsNobodyIn()
    {
        using var data = new TestData();
        Quick();
        ShareThisPc.Ask = request => Task.FromResult(request.Kind == DeskRequestKind.Access && request.Mode == DeskModes.View);
        await using var server = await FakeShareServer.StartAsync();
        await ShareThisPc.StartAsync((await AccountAsync(server)).Id);
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online");

        await server.HelloAsync("s1", inviteOwner: true, mode: DeskModes.View);
        Assert.Equal(DeskOps.Accepted, (await server.NextAnswerAsync())!.Op);
        await server.RequestControlAsync("s1");

        var declined = await server.NextAnswerAsync();
        Assert.Equal(("desk.mode", DeskModes.View, "declined"), (declined!.Op, declined.Text("mode"), declined.Text("reason")));
        Assert.True(ShareThisPc.State.IsViewing);
        Assert.False(ShareThisPc.State.IsSteered);
        await server.ByeAsync("s1");
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online again");

        // He wants to steer at once: this person only lets watchers in - no.
        await server.HelloAsync("s2", inviteOwner: true, mode: DeskModes.Control);
        var denied = await server.NextAnswerAsync();
        Assert.Equal(("desk.denied", "declined"), (denied!.Op, denied.Text("reason")));
        Assert.Equal(SharePhase.Online, ShareThisPc.State.Phase);
    }

    [Fact]
    public async Task TheKeyOfThisPcGoesWithTheRegistrationAndTheIdIsTheFixedOneOfThisPc()
    {
        using var data = new TestData();
        Quick();
        await using var server = await FakeShareServer.StartAsync();
        server.PcId = true;
        var account = await AccountAsync(server);

        await ShareThisPc.StartAsync(account.Id);
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online");

        var registration = Assert.Single(server.Registrations);
        Assert.Equal(PcKey.Compute(TestMachine.Id, new Uri(account.ServerUrl)), registration.PcKey);
        Assert.Equal(PcKey.Length, registration.PcKey!.Length);
        var state = ShareThisPc.State;
        Assert.True(state.IdIsFixed);
        Assert.Equal(90, state.IdKeptDays);

        // switched off and on again (and so at every start): the same key, so the server gives the same ID
        ShareThisPc.Stop();
        await ShareThisPc.StartAsync(account.Id);
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online again");
        Assert.Equal(registration.PcKey, server.Registrations[1].PcKey);
        Assert.Equal("123 456 789", ShareThisPc.State.FormattedId);
    }

    [Fact]
    public async Task AnIdThatIsRandomForThisRunIsNotShownAsFixed()
    {
        using var data = new TestData();
        Quick();
        await using var server = await FakeShareServer.StartAsync();
        server.PcId = false;

        await ShareThisPc.StartAsync((await AccountAsync(server)).Id);
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online");

        Assert.False(ShareThisPc.State.IdIsFixed);
    }

    [Fact]
    public async Task ASecondProgramOfThisPcHoldsTheFixedIdTheShareIsOnlineAtOnceWithARandomIdForThisStart()
    {
        using var data = new TestData();
        Quick();
        await using var server = await FakeShareServer.StartAsync();
        server.PcId = true;
        server.IdInUseFor = 3;

        await ShareThisPc.StartAsync((await AccountAsync(server)).Id);

        // No waiting: the host asks again without the key and is online with an ID that is good for this start only.
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online with a random ID");
        var state = ShareThisPc.State;
        Assert.True(state.FixedIdBusy);
        Assert.False(state.IdIsFixed);
        Assert.Null(state.IdKeptDays);
        Assert.Null(state.Problem);
        Assert.Equal("123 456 789", state.FormattedId);
        Assert.Equal(2, server.Registrations.Count);
        Assert.NotNull(server.Registrations[0].PcKey);
        Assert.Null(server.Registrations[1].PcKey);
        Assert.Contains("gerade belegt", ShareThisPc.FixedIdBusyText);
        Assert.Contains("nur für diesen Start", ShareThisPc.FixedIdBusyText);
    }

    [Fact]
    public async Task AFixedIdThatIsFreeIsNotReportedAsBusy()
    {
        using var data = new TestData();
        Quick();
        await using var server = await FakeShareServer.StartAsync();
        server.PcId = true;

        await ShareThisPc.StartAsync((await AccountAsync(server)).Id);
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online");

        Assert.True(ShareThisPc.State.IdIsFixed);
        Assert.False(ShareThisPc.State.FixedIdBusy);
    }

    private static UnattendedAccessState Agent(DeskServerAccount account) =>
        new() { ServerId = account.Id, DeskId = "246813579", Name = AppInfo.MachineName, Assigned = DeviceAssignment.User, AgentVersion = "0.19.0", InstalledAt = DateTimeOffset.UtcNow };

    [Fact]
    public async Task TheInstalledAgentOfThisPcHoldsTheIdNoSecondHostIsRegisteredAndTheHostTakesOverWhenTheAgentGoes()
    {
        using var data = new TestData();
        Quick();
        await using var server = await FakeShareServer.StartAsync();
        var account = await AccountAsync(server, signedIn: true);
        var agent = Agent(account);
        SettingsService.UpdateShare(settings => settings with { Unattended = agent });
        server.Devices.Add(new DeviceEntry(agent.DeskId, agent.Name, "windows", Online: true, DeviceAssignment.User, null));

        await ShareThisPc.StartAsync(account.Id);

        // The agent is connected: its ID and state are shown, nothing is registered with the server a second time.
        var state = ShareThisPc.State;
        Assert.Equal((SharePhase.Agent, "246813579", ""), (state.Phase, state.DeskId, state.Password));
        Assert.True(state.IsOn);
        Assert.Empty(server.Registrations);
        Assert.True(SettingsService.Get().ShareThisPc);
        await Assert.ThrowsAsync<BusinessException>(() => ShareThisPc.StartAsync(account.Id));

        // The agent goes away (its service stopped): this program is the host of the ID now.
        server.Devices.Clear();
        server.Devices.Add(new DeviceEntry(agent.DeskId, agent.Name, "windows", Online: false, DeviceAssignment.User, null));
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "the host took over");
        Assert.Single(server.Registrations);
        Assert.Equal("Abc234", ShareThisPc.State.Password);
    }

    [Fact]
    public async Task SwitchingTheUnattendedAccessOnOrOffMakesTheShareHoldTheIdOnceAgain()
    {
        using var data = new TestData();
        Quick();
        await using var server = await FakeShareServer.StartAsync();
        var account = await AccountAsync(server, signedIn: true);
        await ShareThisPc.StartAsync(account.Id);
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online as a host");
        Assert.Single(server.Registrations);

        // The agent is set up and connects with the PC's ID: the host steps aside.
        var agent = Agent(account);
        SettingsService.UpdateShare(settings => settings with { Unattended = agent });
        server.Devices.Add(new DeviceEntry(agent.DeskId, agent.Name, "windows", Online: true, DeviceAssignment.User, null));
        ShareThisPc.AgentChanged();
        await Until(() => ShareThisPc.State.Phase == SharePhase.Agent, "the agent holds the ID");
        Assert.Equal("246813579", ShareThisPc.State.DeskId);

        // The unattended access is switched off: the host registers again.
        SettingsService.UpdateShare(settings => settings with { Unattended = null });
        server.Devices.Clear();
        ShareThisPc.AgentChanged();
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online as a host again");
        Assert.Equal(2, server.Registrations.Count);
    }

    [Fact]
    public async Task ASessionInProgressIsNotCutByAChangeOfTheUnattendedAccess()
    {
        using var data = new TestData();
        Quick();
        ShareThisPc.Ask = _ => Task.FromResult(true);
        await using var server = await FakeShareServer.StartAsync();
        var account = await AccountAsync(server, signedIn: true);
        await ShareThisPc.StartAsync(account.Id);
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online");
        await server.HelloAsync("s1", inviteOwner: true, mode: DeskModes.View);
        Assert.Equal(DeskOps.Accepted, (await server.NextAnswerAsync())!.Op);
        await Until(() => ShareThisPc.State.Phase == SharePhase.Watching, "watching");

        var agent = Agent(account);
        SettingsService.UpdateShare(settings => settings with { Unattended = agent });
        server.Devices.Add(new DeviceEntry(agent.DeskId, agent.Name, "windows", Online: true, DeviceAssignment.User, null));
        ShareThisPc.AgentChanged();
        await Task.Delay(150);

        Assert.Equal(SharePhase.Watching, ShareThisPc.State.Phase);
        Assert.Equal("Max Mustermann", ShareThisPc.State.Viewer);
    }
}

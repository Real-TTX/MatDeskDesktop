using System.Runtime.CompilerServices;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent.Desk;
using QuickDesk.Business;
using ThixDesk.Core.Business;

namespace QuickDesk.Tests;

/// <summary>Every test of this program has the same machine id, so that the key of the PC (<see cref="PcKey"/>) is the same wherever they run - and none of them reads the registry.</summary>
internal static class TestMachine
{
    public const string Id = "quickdesk-tests-machine-id";

    [ModuleInitializer]
    internal static void Pin() => Environment.SetEnvironmentVariable(PcKey.MachineIdVariable, Id);
}

/// <summary>
/// QuickDesk's host against the fake server, for step 10: the key of the PC goes with the registration and the ID the server gives is shown as the PC's own, a second program of the same PC (409 id_in_use) is
/// waited out in words, the question names the mode, a watcher can ask to steer and the person can take the control back - the session stays.
/// </summary>
public sealed class QuickDeskHostModeTests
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

    private static QuickDeskHost HostFor(FakeDeskHostServer server, Func<DeskRequest, Task<bool>> ask) =>
        new(QuickDeskName.Create(server.Address, "K7Q2", null), ask, "ANNA-PC", "1.2.3", TimeSpan.FromMilliseconds(20), () => "Abc234");

    [Fact]
    public async Task TheKeyOfThisPcGoesWithTheRegistrationAndANewStartShowsTheSameId()
    {
        await using var server = await FakeDeskHostServer.StartAsync();
        server.PcId = true;
        var expected = PcKey.Compute(TestMachine.Id, server.Address);
        Assert.Equal(PcKey.Length, expected!.Length);

        var host = HostFor(server, _ => Task.FromResult(false));
        host.Start();
        await Until(() => host.State.Phase == QuickDeskPhase.Online, "online");

        // the key is a hash of the machine id and the server: no ID, no name of the PC in it, nothing written to a disk
        Assert.Equal(expected, Assert.Single(server.Registrations).PcKey);
        Assert.True(host.State.IdIsFixed);
        Assert.Equal(90, host.State.IdKeptDays);
        Assert.Equal("123456789", host.State.DeskId);
        host.Stop();

        // the next start (a new program, the same PC) sends the same key
        var again = HostFor(server, _ => Task.FromResult(false));
        again.Start();
        await Until(() => again.State.Phase == QuickDeskPhase.Online, "online again");
        Assert.Equal(2, server.Registrations.Count);
        Assert.Equal(server.Registrations[0].PcKey, server.Registrations[1].PcKey);
        Assert.Equal(host.State.DeskId, again.State.DeskId);
        again.Stop();
    }

    [Fact]
    public async Task AnIdThatIsRandomForThisRunIsNotShownAsThePcs()
    {
        await using var server = await FakeDeskHostServer.StartAsync();
        server.PcId = false;
        var host = HostFor(server, _ => Task.FromResult(false));

        host.Start();
        await Until(() => host.State.Phase == QuickDeskPhase.Online, "online");

        Assert.False(host.State.IdIsFixed);
        host.Stop();
    }

    [Fact]
    public async Task AnotherProgramOfThisPcHoldsTheIdQuickDeskSaysSoAndKeepsTrying()
    {
        await using var server = await FakeDeskHostServer.StartAsync();
        server.PcId = true;
        server.IdInUseFor = 3;
        var host = HostFor(server, _ => Task.FromResult(false));

        host.Start();
        await Until(() => server.Registrations.Count >= 2, "tries again");

        // while the other holds it: connecting, with the reason in words - not failed, not online
        Assert.Equal(QuickDeskPhase.Connecting, host.State.Phase);
        Assert.Contains("bereits mit diesem Server verbunden", host.State.Problem);
        Assert.Contains("versucht es weiter", host.State.Problem);

        // the other is gone: the same ID, online
        await Until(() => host.State.Phase == QuickDeskPhase.Online, "online after the other went");
        Assert.True(server.Registrations.Count >= 4);
        Assert.Null(host.State.Problem);
        host.Stop();
    }

    [Fact]
    public async Task TheQuestionNamesTheModeAndWatchingIsTheStateOfTheSessionUntilControlIsAskedFor()
    {
        await using var server = await FakeDeskHostServer.StartAsync();
        var asked = new List<DeskRequest>();
        var host = HostFor(server, request =>
        {
            asked.Add(request);
            return Task.FromResult(true);
        });
        host.Start();
        await Until(() => host.State.Phase == QuickDeskPhase.Online, "online");

        // He wants to WATCH: the question says so and the host accepts in that mode.
        await server.HelloAsync("s1", inviteOwner: true, mode: DeskModes.View);
        var accepted = await server.NextAnswerAsync();
        Assert.Equal("desk.accepted", accepted!.Op);
        Assert.Equal(DeskModes.View, accepted.Text("mode"));
        var first = Assert.Single(asked);
        Assert.Equal((DeskModes.View, DeskRequestKind.Access), (first.Mode, first.Kind));
        await Until(() => host.State.Phase == QuickDeskPhase.Watching, "watching");
        Assert.Equal(DeskModes.View, host.State.ViewerMode);

        // he asks to steer: the person is asked again - a question of its own - and says yes
        await server.RequestControlAsync("s1");
        var granted = await server.NextAnswerAsync();
        Assert.Equal(("desk.mode", DeskModes.Control, "granted"), (granted!.Op, granted.Text("mode"), granted.Text("reason")));
        Assert.Equal((DeskModes.Control, DeskRequestKind.ControlRequest), (asked[1].Mode, asked[1].Kind));
        await Until(() => host.State.ViewerMode == DeskModes.Control, "steering");

        // the person takes the control back: still the same session, watching only
        Assert.True(await host.RevokeControlAsync());
        var revoked = await server.NextAnswerAsync();
        Assert.Equal(("desk.mode", DeskModes.View, "revoked"), (revoked!.Op, revoked.Text("mode"), revoked.Text("reason")));
        Assert.Equal(DeskModes.View, host.State.ViewerMode);
        Assert.Equal(QuickDeskPhase.Watching, host.State.Phase);
        Assert.Equal("Max Mustermann", host.State.Viewer);

        // and there is nothing to take back from a watcher
        Assert.False(await host.RevokeControlAsync());
        host.Stop();
    }

    [Fact]
    public async Task ARequestToSteerThatIsRefusedLeavesTheSessionWatchingAndNeverSteering()
    {
        await using var server = await FakeDeskHostServer.StartAsync();
        var host = HostFor(server, request => Task.FromResult(request.Kind == DeskRequestKind.Access));
        host.Start();
        await Until(() => host.State.Phase == QuickDeskPhase.Online, "online");
        await server.HelloAsync("s1", inviteOwner: true, mode: DeskModes.View);
        Assert.Equal("desk.accepted", (await server.NextAnswerAsync())!.Op);

        await server.RequestControlAsync("s1");

        var declined = await server.NextAnswerAsync();
        Assert.Equal(("desk.mode", DeskModes.View, "declined"), (declined!.Op, declined.Text("mode"), declined.Text("reason")));
        Assert.Equal(DeskModes.View, host.State.ViewerMode);
        host.Stop();
    }
}

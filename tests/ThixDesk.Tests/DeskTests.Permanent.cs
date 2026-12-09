using System.Net.WebSockets;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using ThixDesk.Core.Business;
using ThixDesk.Core.Models;

namespace ThixDesk.Tests;

/// <summary>"Dauerhaften Zugriff anbieten" (step 11 B), the supporter's side: the offer goes only in a running session, it carries nothing but the session, and every state the server reports reaches the window in words.</summary>
public sealed partial class DeskTests
{
    private static async Task<(DeskScreen Screen, WebSocket Far, string Id, List<DeskPermanentState> States)> OpenForOfferAsync(DeskServerAccount account, FakeDeskScreenServer screenServer, string? hostKind = "quick")
    {
        var states = new List<DeskPermanentState>();
        var (callbacks, _, _) = Callbacks(_ => null);
        var screen = DeskScreen.For(TargetOf(account) with { HostKind = hostKind }, 0, 0, new RecordingHost(), new DeskScreenCallbacks
        {
            AskPassword = callbacks.AskPassword,
            PhaseChanged = callbacks.PhaseChanged,
            PermanentChanged = states.Add,
        });
        var connecting = screen.ConnectAsync(CancellationToken.None);
        var far = await screenServer.Far;
        var hello = await FakeDeskScreenServer.Receive(far);
        var id = hello.Data["session"]!.GetValue<string>();
        await FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["session"] = id, ["passwordRequired"] = false });
        await FakeDeskScreenServer.Send(far, DeskOps.Accepted, new() { ["session"] = id, ["mode"] = DeskModes.Control });
        await FakeDeskScreenServer.Send(far, "screen.ready", new() { ["width"] = 4, ["height"] = 2 });
        await connecting.WaitAsync(TimeSpan.FromSeconds(5));
        return (screen, far, id, states);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var until = DateTime.UtcNow.AddSeconds(5); !condition(); await Task.Delay(10))
        {
            Assert.True(DateTime.UtcNow < until, "The condition did not come true.");
        }
    }

    [Fact]
    public async Task TheOfferGoesAsDeskOfferPermanentWithTheSessionOnly()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        var (screen, far, id, _) = await OpenForOfferAsync(await SignedInAsync(new FakeDeskServer()), screenServer);
        await using var _ = screen;

        Assert.True(screen.OfferPermanent());

        var message = await FakeDeskScreenServer.Receive(far);
        Assert.Equal(DeskOps.OfferPermanent, message.Op);
        Assert.Equal(id, message.Data["session"]!.GetValue<string>());
        Assert.Equal(["session"], message.Data.Select(property => property.Key).ToArray());
    }

    [Fact]
    public async Task TheOfferIsNotMadeBeforeTheSessionIsOpen()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        var account = await SignedInAsync(new FakeDeskServer());
        var (callbacks, _, _) = Callbacks(_ => null);
        await using var screen = DeskScreen.For(TargetOf(account), 0, 0, new RecordingHost(), callbacks);

        Assert.False(screen.OfferPermanent());
    }

    [Fact]
    public async Task EveryStateOfTheOfferReachesTheCallbackAndHasItsWords()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        var (screen, far, id, states) = await OpenForOfferAsync(await SignedInAsync(new FakeDeskServer()), screenServer);
        await using var _ = screen;

        foreach (var (state, reason, deskId) in new (string, string?, string?)[]
                 {
                     ("asked", null, null), ("granted", null, null), ("registered", null, "246813579"), ("done", null, "246813579"), ("declined", null, null), ("timeout", null, null),
                     ("failed", "cancelled", null), ("refused", "limit", null), ("refused", "pause", null),
                 })
        {
            var data2 = new JsonObject { ["session"] = id, ["state"] = state };
            if (reason is not null)
            {
                data2["reason"] = reason;
            }

            if (deskId is not null)
            {
                data2["deskId"] = deskId;
            }

            await FakeDeskScreenServer.Send(far, DeskOps.Permanent, data2);
        }

        await WaitUntilAsync(() => states.Count == 9);
        Assert.Equal(["asked", "granted", "registered", "done", "declined", "timeout", "failed", "refused", "refused"], states.Select(state => state.State));
        Assert.Equal("246813579", states[2].DeskId);
        Assert.All(states, state => Assert.NotEmpty(DeskPermanentWords.Of(state)));
        Assert.Contains("Meine Computer", DeskPermanentWords.Of(states[3]), StringComparison.Ordinal);
        Assert.Equal("Der Kunde hat abgelehnt.", DeskPermanentWords.Of(states[4]));
        Assert.Contains("Es ist nichts zurückgeblieben", DeskPermanentWords.Of(states[6]), StringComparison.Ordinal);
        Assert.Equal([true, true, true, false, false, false, false, false, false], states.Select(state => DeskPermanentWords.IsOpen(state.State)));
        Assert.Equal([false, false, false, false, true, true, true, true, true], states.Select(state => DeskPermanentWords.IsBad(state.State)));
    }

    [Fact]
    public async Task AnOfferCanBeMadeInAWatchingSessionToo()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        var (session, _) = await OpenInModeAsync(await SignedInAsync(new FakeDeskServer()), screenServer, DeskModes.View, accepted: DeskModes.View);
        await using var _ = session;
        await session.Connecting.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(session.Screen.OfferPermanent());
        Assert.Equal(DeskOps.OfferPermanent, (await FakeDeskScreenServer.Receive(session.Far)).Op);
    }

    [Fact]
    public async Task TheServerListsTheFeatureOnlyWhenItSaysSo()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        var fake = new FakeDeskServer { Info = new DeskInfo(1, DeskApi.KindMatgate, "M", "0.72.0", true, [.. DeskApi.Features, DeskApi.FeatureUnattended, DeskApi.FeatureQuickDeskUnattended]) };
        var (screen, _, _, _) = await OpenForOfferAsync(await SignedInAsync(fake), screenServer);
        await using var _ = screen;
        Assert.True(screen.ServerLists(DeskApi.FeatureQuickDeskUnattended));
        Assert.True(screen.ServerLists(DeskApi.FeatureH264));
        Assert.False(screen.ServerLists("quickdesk-unattended-or-so"));
    }
}

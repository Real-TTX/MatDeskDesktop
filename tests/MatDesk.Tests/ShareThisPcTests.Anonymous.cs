using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent.Desk;
using MatDesk.Core.Business;

namespace MatDesk.Tests;

/// <summary>
/// "Diesen PC freigeben", step 13: the share takes anonymous viewers (the host says "anonymous" in its hello - MatDesk's windows show them as such), always asks the password, knows while it asks and
/// while it runs that the viewer has no account and until when the session runs, and ends it itself after its limit; what the viewer does is noted as anonymous.
/// </summary>
public sealed partial class ShareThisPcTests
{
    [Fact]
    public async Task AnAnonymousViewerIsAskedForThePasswordShownAsAnonymousAndEndedAfterItsLimit()
    {
        using var data = new TestData();
        Quick();
        var asked = new List<DeskRequest>();
        var states = new List<ShareState>();
        ShareThisPc.Ask = request =>
        {
            asked.Add(request);
            states.Add(ShareThisPc.State);
            return Task.FromResult(true);
        };
        await using var server = await FakeShareServer.StartAsync();
        await ShareThisPc.StartAsync((await AccountAsync(server)).Id);
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "online");

        // as the server sends it: "Anonym", anonymous, the limit (2 s here)
        var started = DateTimeOffset.UtcNow;
        await server.SendAsync(DeskOps.Hello, new JsonObject { ["session"] = "a1", ["viewer"] = DeskApi.AnonymousViewer, ["server"] = "Büro", ["inviteOwner"] = false, ["anonymous"] = true, ["limit"] = 2 });
        var auth = await server.NextAnswerAsync();
        Assert.Equal((DeskOps.Auth, true), (auth!.Op, auth.Bool("passwordRequired")));
        await server.PasswordAsync("a1", "Abc234");
        var accepted = await server.NextAnswerAsync();
        Assert.Equal(DeskOps.Accepted, accepted!.Op);
        Assert.NotNull(accepted.Text("until"));

        var request = Assert.Single(asked);
        Assert.True(request.Anonymous);
        Assert.Equal((SharePhase.Asking, true), (states[0].Phase, states[0].Anonymous));
        Assert.Null(states[0].Until);

        await Until(() => ShareThisPc.State.Phase == SharePhase.Watching, "watching");
        var watching = ShareThisPc.State;
        Assert.True(watching.Anonymous);
        Assert.InRange(watching.Until!.Value, started, DateTimeOffset.UtcNow.AddSeconds(3));

        // the limit is up: the host ends it itself
        await Until(() => ShareThisPc.State.Phase == SharePhase.Online, "the session ended after its limit");
        Assert.False(ShareThisPc.State.Anonymous);
        Assert.Null(ShareThisPc.State.Until);
    }
}

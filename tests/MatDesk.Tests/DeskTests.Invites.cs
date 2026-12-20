using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business;
using Xunit;

namespace MatDesk.Tests;

/// <summary>The user's valid invitations (feature "invites"): listed newest first, one taken back; a server without the feature is not asked.</summary>
public sealed partial class DeskTests
{
    [Fact]
    public async Task The_valid_invitations_are_listed_and_one_is_deleted_by_its_code()
    {
        using var data = new TestData();
        var fake = new FakeDeskServer();
        var account = Add(fake);
        await DeskServers.SignInAsync(account.Id, Browser(fake));
        fake.ValidInvites.Add(new InviteResponse("AAAA", "Alt", DateTimeOffset.UtcNow.AddDays(1), new Dictionary<string, string>()) { Created = DateTimeOffset.UtcNow.AddDays(-6) });
        fake.ValidInvites.Add(new InviteResponse("BBBB", null, DateTimeOffset.UtcNow.AddDays(6), new Dictionary<string, string>()) { Created = DateTimeOffset.UtcNow.AddDays(-1) });

        var listed = await DeskClient.InvitesAsync(account.Id);

        Assert.Equal(["BBBB", "AAAA"], listed.Select(invite => invite.Code));
        Assert.Equal("Bearer " + FakeDeskServer.Token, fake.Authorizations.Last());

        Assert.True(await DeskClient.DeleteInviteAsync(account.Id, " aaaa "));
        Assert.Equal("aaaa", fake.DeletedInvites.Last());
        Assert.Equal(["BBBB"], (await DeskClient.InvitesAsync(account.Id)).Select(invite => invite.Code));
        // gone already (run out, deleted elsewhere): false, no error
        Assert.False(await DeskClient.DeleteInviteAsync(account.Id, "AAAA"));
        Assert.False(await DeskClient.DeleteInviteAsync(account.Id, " - "));
    }

    [Fact]
    public async Task A_server_without_the_feature_invites_is_not_asked_for_the_list()
    {
        using var data = new TestData();
        var fake = new FakeDeskServer();
        fake.Info = fake.Info! with { Features = [.. DeskApi.Features.Where(feature => feature != DeskApi.FeatureInvites)] };
        var account = Add(fake);
        await DeskServers.SignInAsync(account.Id, Browser(fake));
        fake.ValidInvites.Add(new InviteResponse("AAAA", null, DateTimeOffset.UtcNow.AddDays(1), new Dictionary<string, string>()));
        var calls = fake.Authorizations.Count;

        Assert.Empty(await DeskClient.InvitesAsync(account.Id));
        Assert.Equal(calls, fake.Authorizations.Count);
    }
}

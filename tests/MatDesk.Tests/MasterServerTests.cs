using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business;
using MatDesk.Core.Models;

namespace MatDesk.Tests;

/// <summary>
/// The built-in master server (desk.matcloud.info; before step 13 desk.thixapps.de, an account of that address is moved in place): added at the start without the network, an account with its address that is there already IS the master, the default rules,
/// it cannot be removed and its address cannot be changed, every policy keeps it. The master is a stand-in address served by <see cref="FakeDeskServer"/> - no test reaches the real one.
/// </summary>
public sealed class MasterServerTests : IDisposable
{
    internal const string StandIn = "https://desk.example.net";

    /// <summary>The stand-in of the address the master had before (desk.thixapps.de); TestData sets it.</summary>
    internal const string FormerStandIn = "https://old-desk.example.net";

    private readonly TestData _data = new();
    private readonly FakeDeskServer _fake = new();

    public MasterServerTests()
    {
        DeskServers.HandlerForTests = () => _fake;
        DeskServers.MasterAddress = StandIn;
    }

    public void Dispose() => _data.Dispose();

    [Fact]
    public void TheRealMasterIsDeskMatcloudInfoWithAFixedId()
    {
        Assert.Equal("https://desk.matcloud.info", DeskServers.MasterUrl);
        Assert.Equal(QuickDeskName.MasterUrl, DeskServers.MasterUrl);
        Assert.Equal(Guid.Parse("4d3a7c51-6e2b-4f0d-9a1c-de5c0de5a001"), DeskServers.MasterId);
    }

    [Fact]
    public void AFreshStartAddsTheMasterWithoutTheNetworkAndMakesItTheDefault()
    {
        _fake.Info = null; // nothing answers: adding it does not ask

        var master = DeskServers.EnsureMaster();

        var account = Assert.Single(DeskServers.Accounts());
        Assert.Equal(master!.Id, account.Id);
        Assert.Equal((DeskServers.MasterId, "desk.example.net", StandIn, DeskApi.KindMatDesk, DeskApi.QuickInvite), (account.Id, account.Name, account.ServerUrl, account.Kind, account.QuickDeskMode));
        Assert.Equal(DeskServers.MasterAddedStamp, account.UpdateDate);
        Assert.False(account.IsSignedIn);
        Assert.True(DeskServers.IsMaster(account));
        Assert.Equal(account.Id, DeskServers.Default()!.Id);
        Assert.Equal(account.Id, SettingsService.Get().DefaultServerId);

        // the next start: the same one, nothing written again
        var saves = 0;
        void Count(object? sender, AppSettings settings) => saves++;
        SettingsService.Changed += Count;
        DeskServers.EnsureMaster();
        Assert.Single(DeskServers.Accounts());
        SettingsService.Changed -= Count;
        Assert.Equal(0, saves);
    }

    [Fact]
    public async Task AnAccountWithTheMastersAddressIsTheMasterAndNoSecondOneIsAdded()
    {
        DeskServers.MasterAddress = null; // typed in by hand before this version
        var typed = await DeskServers.SaveAsync(new DeskServerAccount { Name = "Mein Support", ServerUrl = "desk.example.net/" });
        DeskServers.MasterAddress = StandIn;

        DeskServers.EnsureMaster();

        var account = Assert.Single(DeskServers.Accounts());
        Assert.Equal(typed.Id, account.Id);
        Assert.Equal("Mein Support", account.Name);
        Assert.True(DeskServers.IsMaster(account));
        Assert.Equal(typed.Id, DeskServers.Master()!.Id);
    }

    [Fact]
    public async Task AChosenDefaultStaysAndOneThatPointsNowhereBecomesTheMaster()
    {
        DeskServers.MasterAddress = null;
        var office = await DeskServers.SaveAsync(new DeskServerAccount { Name = "Büro", ServerUrl = "https://matgate.example.test" });
        Assert.Equal(office.Id, SettingsService.Get().DefaultServerId);
        DeskServers.MasterAddress = StandIn;

        DeskServers.EnsureMaster();
        Assert.Equal(2, DeskServers.Accounts().Count);
        Assert.Equal(office.Id, DeskServers.Default()!.Id);

        SettingsService.UpdateServers(settings => settings with { DefaultServerId = Guid.NewGuid() });
        DeskServers.EnsureMaster();
        Assert.Equal(DeskServers.MasterId, SettingsService.Get().DefaultServerId);

        SettingsService.UpdateServers(settings => settings with { DefaultServerId = null });
        DeskServers.EnsureMaster();
        Assert.Equal(DeskServers.MasterId, SettingsService.Get().DefaultServerId);

        // set as default by hand works as for every account
        DeskServers.SetDefault(office.Id);
        DeskServers.EnsureMaster();
        Assert.Equal(office.Id, DeskServers.Default()!.Id);
    }

    [Fact]
    public async Task RemovingTheDefaultMakesTheMasterTheDefaultAtOnceAndAfterTheNextStart()
    {
        DeskServers.EnsureMaster();
        var office = await DeskServers.SaveAsync(new DeskServerAccount { Name = "Büro", ServerUrl = "https://matgate.example.test" });
        await DeskServers.SaveAsync(new DeskServerAccount { Name = "Labor", ServerUrl = "https://desk.example.test" });
        DeskServers.SetDefault(office.Id);

        DeskServers.Delete(office.Id);

        // this session shows what the next start shows: the master, not the first account left
        Assert.Equal(DeskServers.MasterId, SettingsService.Get().DefaultServerId);
        Assert.Equal(DeskServers.MasterId, DeskServers.Default()!.Id);
        DeskServers.EnsureMaster();
        Assert.Equal(DeskServers.MasterId, DeskServers.Default()!.Id);

        // a default that points nowhere while the master is there: Default() shows the master too, and the next start pins it
        SettingsService.UpdateServers(settings => settings with { DefaultServerId = null });
        Assert.Equal(DeskServers.MasterId, DeskServers.Default()!.Id);
        DeskServers.EnsureMaster();
        Assert.Equal(DeskServers.MasterId, SettingsService.Get().DefaultServerId);
    }

    [Fact]
    public async Task SettingsOfAMatDeskBeforeTheMasterKeepTheServerItShowedAsStandard()
    {
        // 0.3.45: two servers, the default removed once (null) - it showed the first as "Standard"
        DeskServers.MasterAddress = null;
        var office = await DeskServers.SaveAsync(new DeskServerAccount { Name = "Büro", ServerUrl = "https://matgate.example.test" });
        await DeskServers.SaveAsync(new DeskServerAccount { Name = "Labor", ServerUrl = "https://desk.example.test" });
        SettingsService.UpdateServers(settings => settings with { DefaultServerId = null });
        Assert.Equal(office.Id, DeskServers.Default()!.Id);
        DeskServers.MasterAddress = StandIn;

        DeskServers.EnsureMaster();

        Assert.Equal(3, DeskServers.Accounts().Count);
        Assert.Equal(office.Id, SettingsService.Get().DefaultServerId);
        Assert.Equal(office.Id, DeskServers.Default()!.Id);
    }

    [Fact]
    public async Task TheMasterCannotBeRemovedButEveryOtherServerCan()
    {
        DeskServers.EnsureMaster();
        var other = await DeskServers.SaveAsync(new DeskServerAccount { Name = "Labor", ServerUrl = "https://matgate.example.test" });

        var refused = Assert.Throws<BusinessException>(() => DeskServers.Delete(DeskServers.MasterId));
        Assert.Equal("Der Hauptserver desk.example.net ist fest eingebaut und kann nicht entfernt werden.", refused.Message);
        Assert.NotNull(DeskServers.Master());
        Assert.Empty(SettingsService.Get().Sync.Tombstones);

        DeskServers.Delete(other.Id);
        Assert.Equal(DeskServers.MasterId, Assert.Single(DeskServers.Accounts()).Id);
    }

    [Fact]
    public async Task TheMastersAddressCannotBeChangedButItsNameCan()
    {
        var master = DeskServers.EnsureMaster()!;

        var refused = await Assert.ThrowsAsync<BusinessException>(() => DeskServers.SaveAsync(master with { ServerUrl = "https://other.example.test" }));
        Assert.Equal(nameof(DeskServerAccount.ServerUrl), refused.Field);
        Assert.Contains("fest eingebaut", refused.Message);
        Assert.Equal(StandIn, DeskServers.Master()!.ServerUrl);

        // the same address written differently is the same address
        var renamed = await DeskServers.SaveAsync(master with { Name = "Hauptserver", ServerUrl = "desk.example.net/" });
        Assert.Equal(("Hauptserver", StandIn, DeskServers.MasterId), (renamed.Name, renamed.ServerUrl, renamed.Id));
        Assert.True(renamed.UpdateDate > DeskServers.MasterAddedStamp);

        // a second account with the master's address is refused as for every server
        var twice = await Assert.ThrowsAsync<BusinessException>(() => DeskServers.SaveAsync(new DeskServerAccount { ServerUrl = StandIn }));
        Assert.Contains("schon eingerichtet", twice.Message);
    }

    [Fact]
    public async Task WhatTheMasterIsIsAskedLaterWithoutAChangeForThixCloud()
    {
        _fake.Info = new DeskInfo(1, DeskApi.KindMatDesk, "MatDesk", "0.1.12", true, DeskApi.Features) { QuickDeskMode = DeskApi.QuickInvite };
        DeskServers.EnsureMaster();

        await DeskServers.RefreshMasterAsync();

        var master = DeskServers.Master()!;
        Assert.Equal(("0.1.12", DeskApi.KindMatDesk, DeskApi.QuickInvite), (master.Version, master.Kind, master.QuickDeskMode));
        Assert.NotNull(master.LastChecked);
        Assert.Equal(DeskServers.MasterAddedStamp, master.UpdateDate);

        // a server that does not answer changes nothing and throws nothing
        _fake.Info = null;
        await DeskServers.RefreshMasterAsync();
        Assert.Equal("0.1.12", DeskServers.Master()!.Version);
    }

    [Theory]
    [InlineData("DisableServers")]
    [InlineData("LockConfiguration")]
    public async Task EveryPolicyKeepsTheMasterAndNoneMakesTheStartFail(string policy)
    {
        AccessPolicy.UsePolicyReaderForTests(name => name == policy);

        // the built-in master is no server the user sets up: it is added under every policy
        Assert.NotNull(DeskServers.EnsureMaster());
        Assert.Equal(DeskServers.MasterId, DeskServers.Default()!.Id);

        // ... and it stays: removing is refused (by the policy or because it is built in), signing in and renaming follow the policy as for every account
        Assert.Throws<BusinessException>(() => DeskServers.Delete(DeskServers.MasterId));
        if (policy == "DisableServers")
        {
            await Assert.ThrowsAsync<BusinessException>(() => DeskServers.SignInAsync(DeskServers.MasterId, _ => { }));
        }

        await Assert.ThrowsAsync<BusinessException>(() => DeskServers.SaveAsync(DeskServers.Master()! with { Name = "Neu" }));
        Assert.NotNull(DeskServers.Master());
    }

    [Fact]
    public void WithoutAMasterAddressThereIsNoMaster()
    {
        // the seam of the tests of "kein Server" (and what happens when it could not be added)
        DeskServers.MasterAddress = null;

        Assert.Null(DeskServers.EnsureMaster());
        Assert.Empty(DeskServers.Accounts());
        Assert.Null(DeskServers.Default());
        Assert.False(DeskServers.IsMaster(new DeskServerAccount { ServerUrl = DeskServers.MasterUrl }));
    }

    [Fact]
    public async Task TheSampleShowsTheMasterAsTheThirdServerAndServesItsInfo()
    {
        SampleData.Create();

        Assert.Equal(3, DeskServers.Accounts().Count);
        Assert.Equal(SampleData.OfficeServerId, DeskServers.Default()!.Id);
        var check = await DeskServers.CheckAsync(StandIn);
        Assert.Equal(("MatDesk", DeskApi.QuickInvite), (check.Info!.Name, check.Info.QuickDeskMode));
    }

    // ---- step 13: the master moved (desk.thixapps.de -> desk.matcloud.info) ----

    [Fact]
    public void TheRealFormerMasterIsDeskThixappsDe()
    {
        Assert.Equal(["https://desk.thixapps.de"], QuickDeskName.FormerMasterUrls);
        Assert.DoesNotContain(QuickDeskName.MasterUrl, QuickDeskName.FormerMasterUrls);
    }

    [Fact]
    public async Task AnAccountOfTheFormerMasterAddressIsMovedInPlaceWithItsSignIn()
    {
        // an account of the old master (an older MatDesk added it), signed in: device, user, the token in the vault (keyed by the account's id)
        DeskServers.MasterAddress = null;
        var old = await DeskServers.SaveAsync(new DeskServerAccount { Name = "old-desk.example.net", ServerUrl = FormerStandIn });
        var protectedToken = MatDesk.Core.Infrastructure.TokenStore.Save(old.Id.ToString("D"), "mgd_old-token");
        SettingsService.UpdateServers(settings => settings with
        {
            Servers = [.. settings.Servers.Select(server => server.Id == old.Id ? server with { DeviceId = FakeDeskServer.DeviceId, UserName = "anna", DisplayName = "Anna", ProtectedToken = protectedToken } : server)],
            DefaultServerId = old.Id,
        });
        var before = DeskServers.Find(old.Id)!;
        DeskServers.MasterAddress = StandIn;

        // still the master by its former address - before it is moved
        Assert.True(DeskServers.IsMaster(before));
        Assert.True(DeskServers.IsFormerMasterAddress(FormerStandIn + "/"));

        var master = DeskServers.EnsureMaster();

        var account = Assert.Single(DeskServers.Accounts());
        Assert.Equal(old.Id, master!.Id);
        Assert.Equal((old.Id, StandIn, "desk.example.net", FakeDeskServer.DeviceId, "anna"), (account.Id, account.ServerUrl, account.Name, account.DeviceId, account.UserName));
        Assert.True(account.IsSignedIn);
        Assert.Equal("mgd_old-token", DeskServers.ReadToken(account));
        Assert.True(account.UpdateDate > before.UpdateDate, "the move is a change ThixCloud carries");
        Assert.Equal(old.Id, SettingsService.Get().DefaultServerId);

        // the next start changes nothing
        var stamp = account.UpdateDate;
        DeskServers.EnsureMaster();
        Assert.Equal(stamp, Assert.Single(DeskServers.Accounts()).UpdateDate);
    }

    [Fact]
    public async Task AnOwnNameOfTheFormerMasterStaysWhenItIsMoved()
    {
        DeskServers.MasterAddress = null;
        var old = await DeskServers.SaveAsync(new DeskServerAccount { Name = "Unser Support", ServerUrl = FormerStandIn });
        DeskServers.MasterAddress = StandIn;

        DeskServers.EnsureMaster();

        var account = Assert.Single(DeskServers.Accounts());
        Assert.Equal((old.Id, "Unser Support", StandIn), (account.Id, account.Name, account.ServerUrl));
        Assert.Throws<BusinessException>(() => DeskServers.Delete(account.Id));
    }

    [Fact]
    public async Task TheFormerMasterAddressCannotBeAddedOrTypedInAgainOnceTheMasterIsThere()
    {
        var master = DeskServers.EnsureMaster()!;
        var other = await DeskServers.SaveAsync(new DeskServerAccount { Name = "Büro", ServerUrl = "https://buero.example.net" });

        // a new account of the former address (the one the user remembers) - and an account changed to it: refused at the field, nothing saved
        var added = await Assert.ThrowsAsync<BusinessException>(() => DeskServers.SaveAsync(new DeskServerAccount { Name = "Alt", ServerUrl = FormerStandIn + "/" }));
        Assert.Equal(("Dieser Server ist schon eingerichtet (Hauptserver desk.example.net).", nameof(DeskServerAccount.ServerUrl)), (added.Message, added.Field));
        var changed = await Assert.ThrowsAsync<BusinessException>(() => DeskServers.SaveAsync(other with { ServerUrl = FormerStandIn }));
        Assert.Equal(nameof(DeskServerAccount.ServerUrl), changed.Field);
        Assert.Equal(2, DeskServers.Accounts().Count);
        Assert.Equal("https://buero.example.net", DeskServers.Find(other.Id)!.ServerUrl);

        // the master itself keeps being renamed as before
        var renamed = await DeskServers.SaveAsync(master with { Name = "Hauptserver" });
        Assert.Equal(("Hauptserver", StandIn), (renamed.Name, renamed.ServerUrl));
        Assert.Single(DeskServers.Accounts(), DeskServers.IsMaster);
    }

    [Fact]
    public async Task AnAccountTypedInWithTheNewAddressAndTheFormerMasterBecomeOneMasterAfterTheMove()
    {
        // before the update: the old master (signed in, the default) and an account the user typed in with the new address, with a favourite on it
        DeskServers.MasterAddress = null;
        var old = await DeskServers.SaveAsync(new DeskServerAccount { Name = "old-desk.example.net", ServerUrl = FormerStandIn });
        var typed = await DeskServers.SaveAsync(new DeskServerAccount { Name = "Neu von Hand", ServerUrl = StandIn });
        var protectedToken = MatDesk.Core.Infrastructure.TokenStore.Save(old.Id.ToString("D"), "mgd_old-token");
        SettingsService.UpdateServers(settings => settings with
        {
            Servers = [.. settings.Servers.Select(server => server.Id == old.Id ? server with { DeviceId = FakeDeskServer.DeviceId, UserName = "anna", ProtectedToken = protectedToken } : server)],
            DefaultServerId = typed.Id,
        });
        var favorite = DeskFavorites.Save(typed.Id, "731 640 258", "Kasse");
        DeskServers.MasterAddress = StandIn;

        DeskServers.EnsureMaster();

        // ONE master: the signed-in one, moved to the new address with its sign-in; the favourite and the default went to it; it cannot be removed, nothing else is there to remove
        var account = Assert.Single(DeskServers.Accounts());
        Assert.Equal((old.Id, StandIn, FakeDeskServer.DeviceId), (account.Id, account.ServerUrl, account.DeviceId));
        Assert.Equal("mgd_old-token", DeskServers.ReadToken(account));
        Assert.Equal(old.Id, Assert.Single(DeskFavorites.All()).ServerId);
        Assert.Equal(favorite.Id, DeskFavorites.All()[0].Id);
        Assert.Equal(old.Id, SettingsService.Get().DefaultServerId);
        Assert.Equal(old.Id, DeskServers.Master()!.Id);
        Assert.Throws<BusinessException>(() => DeskServers.Delete(old.Id));

        // the next start changes nothing
        var stamp = account.UpdateDate;
        DeskServers.EnsureMaster();
        Assert.Equal(stamp, Assert.Single(DeskServers.Accounts()).UpdateDate);
    }

    [Fact]
    public void ASignedInMovedMasterCopyStaysAndTheFormerMasterGoesAfterTheMove()
    {
        // an older MatDesk kept the new address as a "moved" master (CloudSyncItems.MovedMasterId) and the user signed in to it; the master of the former address is not signed in
        var copyId = CloudSyncItems.MovedMasterId(StandIn);
        var protectedToken = MatDesk.Core.Infrastructure.TokenStore.Save(copyId.ToString("D"), "mgd_copy-token");
        SettingsService.UpdateServers(settings => settings with
        {
            Servers =
            [
                new DeskServerAccount { Id = DeskServers.MasterId, Name = "old-desk.example.net", ServerUrl = FormerStandIn, Kind = DeskApi.KindMatDesk, UpdateDate = DeskServers.MasterAddedStamp },
                new DeskServerAccount { Id = copyId, Name = "desk.example.net", ServerUrl = StandIn, Kind = DeskApi.KindMatDesk, DeviceId = FakeDeskServer.DeviceId, UserName = "anna", ProtectedToken = protectedToken, UpdateDate = DeskServers.MasterAddedStamp },
            ],
            DefaultServerId = DeskServers.MasterId,
            ShareServerId = DeskServers.MasterId,
        });

        DeskServers.EnsureMaster();

        var account = Assert.Single(DeskServers.Accounts());
        Assert.Equal((copyId, StandIn, true), (account.Id, account.ServerUrl, account.IsSignedIn));
        Assert.Equal("mgd_copy-token", DeskServers.ReadToken(account));
        Assert.Equal((copyId, copyId), (SettingsService.Get().DefaultServerId, SettingsService.Get().ShareServerId));
        Assert.True(DeskServers.IsMaster(account));
    }
}

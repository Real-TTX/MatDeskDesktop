using MatCloud.Contract;
using ThixDesk.Core.Business;
using ThixDesk.Core.Models;

namespace ThixDesk.Tests;

/// <summary>
/// The built-in master in ThixCloud: the same id on two computers is one account, a rename on one wins over the fresh start of another, and neither a tombstone nor a changed
/// address of an older ThixDesk (one that knows no master - <see cref="DeskServers.MasterAddress"/> null while it acts) takes it away.
/// </summary>
public sealed partial class SyncTests
{
    private static void Older() => DeskServers.MasterAddress = null;

    private static void Newer() => DeskServers.MasterAddress = MasterServerTests.StandIn;

    [Fact]
    public async Task The_master_of_two_computers_is_one_account()
    {
        Newer();
        _anna.Use();
        DeskServers.EnsureMaster();
        await _anna.ConnectAsync();
        await _anna.SyncAsync();

        _laptop.Use();
        DeskServers.EnsureMaster();
        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();
        Assert.Equal(DeskServers.MasterId, Assert.Single(DeskServers.Accounts()).Id);

        _anna.Use();
        await _anna.SyncAsync();
        Assert.Equal(DeskServers.MasterId, Assert.Single(DeskServers.Accounts()).Id);
        Assert.Single(_cloud.Live(SyncCollections.Servers));
    }

    [Fact]
    public async Task A_renamed_master_is_not_overwritten_by_the_fresh_start_of_another_computer()
    {
        Newer();
        _anna.Use();
        var master = DeskServers.EnsureMaster()!;
        await DeskServers.SaveAsync(master with { Name = "Hauptserver" });
        await _anna.ConnectAsync();
        await _anna.SyncAsync();

        // a fresh computer adds its master (early stamp) and connects later
        _laptop.Use();
        DeskServers.EnsureMaster();
        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();
        Assert.Equal("Hauptserver", Assert.Single(DeskServers.Accounts()).Name);

        _anna.Use();
        await _anna.SyncAsync();
        Assert.Equal("Hauptserver", DeskServers.Master()!.Name);
        Assert.Equal("Hauptserver", Assert.Single(_cloud.Live(SyncCollections.Servers)).Data!.Split("\"name\":\"")[1].Split('"')[0]);
    }

    [Fact]
    public async Task A_tombstone_of_an_older_ThixDesk_does_not_take_the_master_away()
    {
        Newer();
        _anna.Use();
        DeskServers.EnsureMaster();
        await _anna.ConnectAsync();
        await _anna.SyncAsync();
        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();
        Assert.Single(DeskServers.Accounts());

        // the laptop runs a ThixDesk without the master: removing it is an account like any other there
        Older();
        _laptop.Use();
        DeskServers.Delete(DeskServers.MasterId);
        await _laptop.SyncAsync();
        Assert.Empty(_cloud.Live(SyncCollections.Servers));

        // Anna's ThixDesk keeps it and puts it back
        Newer();
        _anna.Use();
        await _anna.SyncAsync();
        Assert.Equal(DeskServers.MasterId, DeskServers.Master()!.Id);
        await _anna.SyncAsync();
        Assert.Single(_cloud.Live(SyncCollections.Servers));
        Assert.Empty(SyncLedger.Pending(100));

        // the laptop, updated, has it again
        _laptop.Use();
        await _laptop.SyncAsync();
        Assert.Equal(DeskServers.MasterId, DeskServers.Master()!.Id);
    }

    [Fact]
    public async Task A_changed_address_of_an_older_ThixDesk_does_not_take_the_master_away()
    {
        Newer();
        _anna.Use();
        DeskServers.EnsureMaster();
        await _anna.ConnectAsync();
        await _anna.SyncAsync();
        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();

        Older();
        _laptop.Use();
        await DeskServers.SaveAsync(DeskServers.Find(DeskServers.MasterId)! with { Name = "Umgezogen", ServerUrl = "https://matgate.example.test" });
        await _laptop.SyncAsync();

        Newer();
        _anna.Use();
        await _anna.SyncAsync();

        // the master stays as it was here - address, kind, name; nothing of the other server mixed in
        var master = DeskServers.Master()!;
        Assert.Equal((DeskServers.MasterId, MasterServerTests.StandIn, "desk.example.net", Mat.Remote.Contracts.Desk.DeskApi.KindMatDesk), (master.Id, master.ServerUrl, master.Name, master.Kind));

        // the server the user moved it to is not lost: an account of its own, with the name given to it
        var moved = Assert.Single(DeskServers.Accounts(), account => !DeskServers.IsMaster(account));
        Assert.Equal(("Umgezogen", "https://matgate.example.test", Mat.Remote.Contracts.Desk.DeskApi.KindMatgate), (moved.Name, moved.ServerUrl, moved.Kind));
        Assert.False(moved.IsSignedIn);

        // both go up: the corrected master and the moved server
        await _anna.SyncAsync();
        var live = _cloud.Live(SyncCollections.Servers);
        Assert.Equal(2, live.Count);
        Assert.Contains(live, item => item.Key == DeskServers.MasterId.ToString("D") && item.Data!.Contains(MasterServerTests.StandIn, StringComparison.Ordinal));
        Assert.Contains(live, item => item.Key == moved.Id.ToString("D") && item.Data!.Contains("matgate.example.test", StringComparison.Ordinal));
        Assert.Empty(SyncLedger.Pending(100));

        // the laptop (updated now) gets the master back and keeps the server it moved to
        _laptop.Use();
        await _laptop.SyncAsync();
        Assert.Equal(MasterServerTests.StandIn, DeskServers.Find(DeskServers.MasterId)!.ServerUrl);
        Assert.Equal("Umgezogen", DeskServers.Find(moved.Id)!.Name);
        Assert.Equal(2, DeskServers.Accounts().Count);

        // a third computer correcting the same change makes the same account (the id comes from the address): still two in ThixCloud
        Assert.Equal(moved.Id, CloudSyncItems.MovedMasterId("https://matgate.example.test/"));
    }

    [Fact]
    public async Task A_master_typed_in_by_hand_on_one_computer_and_added_on_another_stays_one_account_on_each()
    {
        Older();
        _anna.Use();
        var typed = await DeskServers.SaveAsync(new DeskServerAccount { Name = "Von Hand", ServerUrl = MasterServerTests.StandIn });
        Newer();
        DeskServers.EnsureMaster();
        await _anna.ConnectAsync();
        await _anna.SyncAsync();

        _laptop.Use();
        DeskServers.EnsureMaster();
        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();

        Assert.Equal(DeskServers.MasterId, Assert.Single(DeskServers.Accounts()).Id);
        _anna.Use();
        await _anna.SyncAsync();
        Assert.Equal(typed.Id, Assert.Single(DeskServers.Accounts()).Id);
        Assert.True(DeskServers.IsMaster(typed.Id));
    }
}

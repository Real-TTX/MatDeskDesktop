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
        var master = Assert.Single(DeskServers.Accounts());
        Assert.Equal((DeskServers.MasterId, MasterServerTests.StandIn, "Umgezogen"), (master.Id, master.ServerUrl, master.Name));

        // the corrected one goes up again
        await _anna.SyncAsync();
        Assert.Contains(MasterServerTests.StandIn, Assert.Single(_cloud.Live(SyncCollections.Servers)).Data, StringComparison.Ordinal);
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

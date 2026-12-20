using System.Text.Json;
using MatCloud.Contract;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Tests;

/// <summary>"Meine Computer" in the sync (step 11 C): groups and the extension of the favourites in collections of their own, unknown fields kept, duplicates, the five-minute rule, no secret ever.</summary>
public sealed partial class SyncTests
{
    private static JsonElement DataOf(SyncItemDto item) => JsonDocument.Parse(item.Data!).RootElement.Clone();

    [Fact]
    public async Task Groups_and_what_a_favorite_carries_travel_in_collections_of_their_own_and_the_favorite_stays_as_it_was()
    {
        _anna.Use();
        var office = await AddServerAsync("https://matgate.example.test", "Support Büro");
        SignIn(office.Id);
        var favorite = DeskFavorites.Save(office.Id, "731640258", "Kasse Hamburg");
        var group = DeskComputers.AddGroup("Kunden");
        DeskComputers.SetGroup(favorite.Id, group.Id);
        DeskComputers.SetNote(favorite.Id, "Kasse 2 hakt – Neustart hilft.");
        DeskComputers.SetMode(favorite.Id, DeskModes.View);
        DeskComputers.SetCollapsed(group.Id, true);
        await _anna.ConnectAsync();
        await _anna.SyncAsync();

        // the favourite: the form of before, not a field more (an older MatDesk writes it back with these fields only)
        var wire = DataOf(Assert.Single(_cloud.Live(SyncCollections.Favorites)));
        Assert.Equal(["deskId", "id", "name", "serverId", "serverUrl", "updateDate"], wire.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));

        var computer = DataOf(Assert.Single(_cloud.Live(SyncCollections.Computers)));
        Assert.Equal(favorite.Id.ToString("D"), _cloud.Live(SyncCollections.Computers).Single().Key);
        Assert.Equal(1, computer.GetProperty("v").GetInt32());
        Assert.Equal("https://matgate.example.test", computer.GetProperty("serverUrl").GetString());
        Assert.Equal("731640258", computer.GetProperty("deskId").GetString());
        Assert.Equal(group.Id.ToString("D"), computer.GetProperty("groupId").GetString());
        Assert.Equal("Kasse 2 hakt – Neustart hilft.", computer.GetProperty("note").GetString());
        Assert.Equal("view", computer.GetProperty("mode").GetString());
        Assert.False(computer.TryGetProperty("lastConnected", out _), "never connected: the field is left out");

        var wireGroup = DataOf(Assert.Single(_cloud.Live(SyncCollections.Groups)));
        Assert.Equal(["name", "order", "updateDate", "v"], wireGroup.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal("Kunden", wireGroup.GetProperty("name").GetString());
        Assert.DoesNotContain(_cloud.Items.Values, item => item.Data?.Contains("collapsed", StringComparison.OrdinalIgnoreCase) == true);
        Assert.DoesNotContain(_cloud.Items.Values, item => item.Data?.Contains("mgd_secret", StringComparison.Ordinal) == true);

        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();
        var there = DeskComputers.Of(favorite.Id)!;
        Assert.Equal((group.Id, "Kasse 2 hakt – Neustart hilft.", DeskModes.View), (there.GroupId, there.Note, there.Mode));
        Assert.Equal("Kunden", Assert.Single(DeskComputers.Groups()).Name);
        Assert.False(DeskComputers.IsCollapsed(group.Id), "folded is the choice of the computer");
        Assert.Empty(SyncLedger.Pending(100));
    }

    [Fact]
    public async Task What_a_later_version_wrote_is_kept_when_this_one_changes_another_field()
    {
        _anna.Use();
        var office = await AddServerAsync("https://matgate.example.test", "Support Büro");
        var favorite = DeskFavorites.Save(office.Id, "731640258", "Kasse");
        var group = DeskComputers.AddGroup("Kunden");
        DeskComputers.SetNote(favorite.Id, "alt");
        await _anna.ConnectAsync();
        await _anna.SyncAsync();

        // another computer, a later version, writes more into both items (version 2 and 3, fields this one does not know)
        var key = favorite.Id.ToString("D");
        var later = DateTimeOffset.UtcNow.AddMinutes(10);
        _cloud.Items[(SyncCollections.Computers, key)] = new SyncItemDto
        {
            Collection = SyncCollections.Computers, Key = key, UpdatedAt = later, Revision = 500,
            Data = "{\"v\":2,\"serverUrl\":\"https://matgate.example.test\",\"deskId\":\"731640258\",\"note\":\"neu\",\"color\":\"red\",\"tags\":[\"a\",\"b\"],\"extra\":{\"x\":1},\"updateDate\":\"" + later.ToString("O") + "\"}",
        };
        _cloud.Items[(SyncCollections.Groups, group.Id.ToString("D"))] = new SyncItemDto
        {
            Collection = SyncCollections.Groups, Key = group.Id.ToString("D"), UpdatedAt = later, Revision = 501,
            Data = "{\"v\":3,\"name\":\"Kunden\",\"order\":1024,\"icon\":\"star\",\"updateDate\":\"" + later.ToString("O") + "\"}",
        };
        await _anna.SyncAsync();
        Assert.Equal("neu", DeskComputers.Of(favorite.Id)!.Note);

        // this version changes the note and the name of the group: what it does not know goes back as it was
        DeskComputers.SetNote(favorite.Id, "noch neuer");
        DeskComputers.RenameGroup(group.Id, "Stammkunden");
        await _anna.SyncAsync();

        var computer = DataOf(_cloud.Items[(SyncCollections.Computers, key)]);
        Assert.Equal(2, computer.GetProperty("v").GetInt32());
        Assert.Equal("noch neuer", computer.GetProperty("note").GetString());
        Assert.Equal("red", computer.GetProperty("color").GetString());
        Assert.Equal(2, computer.GetProperty("tags").GetArrayLength());
        Assert.Equal(1, computer.GetProperty("extra").GetProperty("x").GetInt32());
        var wireGroup = DataOf(_cloud.Items[(SyncCollections.Groups, group.Id.ToString("D"))]);
        Assert.Equal(3, wireGroup.GetProperty("v").GetInt32());
        Assert.Equal("Stammkunden", wireGroup.GetProperty("name").GetString());
        Assert.Equal("star", wireGroup.GetProperty("icon").GetString());
    }

    [Fact]
    public async Task Deleting_a_group_sends_its_computers_to_no_group_and_deleting_a_favorite_takes_its_extension_along()
    {
        _anna.Use();
        var office = await AddServerAsync("https://matgate.example.test", "Support Büro");
        var kasse = DeskFavorites.Save(office.Id, "731640258", "Kasse");
        var mueller = DeskFavorites.Save(office.Id, "260814539", "Müller");
        var group = DeskComputers.AddGroup("Kunden");
        DeskComputers.SetGroup(kasse.Id, group.Id);
        DeskComputers.SetNote(mueller.Id, "ruft vormittags an");
        await _anna.ConnectAsync();
        await _anna.SyncAsync();
        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();
        Assert.Equal(group.Id, DeskComputers.Of(kasse.Id)!.GroupId);

        _laptop.Use();
        DeskComputers.DeleteGroup(group.Id);
        DeskFavorites.Delete(mueller.Id);
        await _laptop.SyncAsync();
        Assert.Null(DeskComputers.Of(kasse.Id)!.GroupId);
        Assert.Null(DeskComputers.Of(mueller.Id));

        _anna.Use();
        await _anna.SyncAsync();
        Assert.Empty(DeskComputers.Groups());
        Assert.Null(DeskComputers.Of(kasse.Id)!.GroupId);
        Assert.Null(DeskComputers.Of(mueller.Id));
        Assert.Equal(["731640258"], DeskFavorites.All().Select(favorite => favorite.DeskId));
        Assert.Empty(_cloud.Live(SyncCollections.Groups));
        Assert.DoesNotContain(_cloud.Live(SyncCollections.Computers), item => item.Key == mueller.Id.ToString("D"));
    }

    [Fact]
    public async Task The_same_computer_remembered_twice_ends_as_one_with_the_smaller_id_on_every_computer()
    {
        _anna.Use();
        var office = await AddServerAsync("https://matgate.example.test", "Support Büro");
        await _anna.ConnectAsync();
        await _anna.SyncAsync();
        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();

        // both remember 731 640 258 before they have seen each other's: two GUIDs
        _anna.Use();
        var one = DeskFavorites.Save(office.Id, "731640258", "Kasse (Anna)");
        DeskComputers.SetNote(one.Id, "von Anna");
        _laptop.Use();
        var two = DeskFavorites.Save(DeskServers.Accounts().Single().Id, "731640258", "Kasse (Laptop)");
        DeskComputers.SetNote(two.Id, "vom Laptop");
        Assert.NotEqual(one.Id, two.Id);
        await _laptop.SyncAsync();
        _anna.Use();
        await _anna.SyncAsync();
        await _anna.SyncAsync();
        _laptop.Use();
        await _laptop.SyncAsync();
        await _laptop.SyncAsync();

        var winner = new[] { one.Id, two.Id }.OrderBy(id => id.ToString("D"), StringComparer.Ordinal).First();
        Assert.Equal(winner, Assert.Single(DeskFavorites.All()).Id);
        _anna.Use();
        await _anna.SyncAsync();
        Assert.Equal(winner, Assert.Single(DeskFavorites.All()).Id);
        Assert.Equal(winner.ToString("D"), Assert.Single(_cloud.Live(SyncCollections.Favorites)).Key);
        Assert.Equal(winner.ToString("D"), Assert.Single(_cloud.Live(SyncCollections.Computers)).Key);
    }

    [Fact]
    public async Task The_time_of_the_last_connection_goes_up_at_most_every_five_minutes()
    {
        var start = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
        _anna.Use();
        AppClock.Pin(start);
        var office = await AddServerAsync("https://matgate.example.test", "Support Büro");
        var favorite = DeskFavorites.Save(office.Id, "731640258", "Kasse");
        await _anna.ConnectAsync();
        _anna.Use();
        AppClock.Pin(start);
        DeskComputers.Touch(favorite.Id);
        await _anna.SyncAsync();
        Assert.Equal(start, DataOf(_cloud.Live(SyncCollections.Computers).Single()).GetProperty("lastConnected").GetDateTimeOffset());
        Assert.Empty(SyncLedger.Pending(100));

        // two minutes later: only this computer knows; nothing is owed to the cloud
        AppClock.Pin(start.AddMinutes(2));
        DeskComputers.Touch(favorite.Id);
        Assert.Equal(start.AddMinutes(2), DeskComputers.Of(favorite.Id)!.LastConnected);
        Assert.Empty(SyncLedger.Pending(100, CloudSyncService.Syncs));

        // six minutes after the upload: it goes up again
        AppClock.Pin(start.AddMinutes(6));
        DeskComputers.Touch(favorite.Id);
        Assert.Single(SyncLedger.Pending(100, CloudSyncService.Syncs));
        await _anna.SyncAsync();
        Assert.Equal(start.AddMinutes(6), DataOf(_cloud.Live(SyncCollections.Computers).Single()).GetProperty("lastConnected").GetDateTimeOffset());
    }

    [Fact]
    public async Task A_computer_item_that_comes_before_its_favorite_is_kept_and_what_is_too_long_or_unknown_is_kept_raw_and_cut_only_for_the_display()
    {
        _anna.Use();
        await _anna.ConnectAsync();
        var id = Guid.NewGuid().ToString("D");
        var group = Guid.NewGuid().ToString("D");
        _cloud.Items[(SyncCollections.Computers, id)] = new SyncItemDto
        {
            Collection = SyncCollections.Computers, Key = id, UpdatedAt = DateTimeOffset.UtcNow, Revision = 10,
            Data = "{\"v\":1,\"serverUrl\":\"https://matgate.example.test\",\"deskId\":\"731640258\",\"note\":\"" + new string('x', 700) + "\",\"mode\":\"fly\",\"updateDate\":\"2026-12-09T10:00:00Z\"}",
        };
        _cloud.Items[(SyncCollections.Groups, group)] = new SyncItemDto
        {
            Collection = SyncCollections.Groups, Key = group, UpdatedAt = DateTimeOffset.UtcNow, Revision = 11,
            Data = "{\"v\":1,\"name\":\"" + new string('g', 90) + "\",\"order\":5,\"updateDate\":\"2026-12-09T10:00:00Z\"}",
        };
        await _anna.SyncAsync();

        // stored as written ...
        var computer = Assert.Single(SettingsService.Get().Computers);
        Assert.Equal(700, computer.Note!.Length);
        Assert.Equal("fly", computer.Mode);
        Assert.Equal(90, Assert.Single(SettingsService.Get().Groups).Name.Length);
        // ... and cut / read only for what is shown and used
        Assert.Equal(DeskComputers.MaxNoteLength, computer.ShownNote!.Length);
        Assert.Null(computer.ShownMode);
        Assert.Equal(DeskComputers.MaxGroupNameLength, Assert.Single(SettingsService.Get().Groups).Shown.Length);
    }

    [Fact]
    public async Task A_value_of_a_later_version_is_written_back_unchanged_when_this_version_changes_another_field()
    {
        _anna.Use();
        var office = await AddServerAsync("https://matgate.example.test", "Support Büro");
        var favorite = DeskFavorites.Save(office.Id, "731640258", "Kasse");
        var kunden = DeskComputers.AddGroup("Kunden");
        var key = favorite.Id.ToString("D");
        await _anna.ConnectAsync();
        await _anna.SyncAsync();

        // a later version: a mode this one does not know, a note of 700 characters, a group name of 90
        var later = DateTimeOffset.UtcNow.AddMinutes(10);
        var longName = new string('g', 90);
        _cloud.Items[(SyncCollections.Computers, key)] = new SyncItemDto
        {
            Collection = SyncCollections.Computers, Key = key, UpdatedAt = later, Revision = 500,
            Data = "{\"v\":2,\"serverUrl\":\"https://matgate.example.test\",\"deskId\":\"731640258\",\"mode\":\"files\",\"note\":\"" + new string('n', 700) + "\",\"updateDate\":\"" + later.ToString("O") + "\"}",
        };
        _cloud.Items[(SyncCollections.Groups, kunden.Id.ToString("D"))] = new SyncItemDto
        {
            Collection = SyncCollections.Groups, Key = kunden.Id.ToString("D"), UpdatedAt = later, Revision = 501,
            Data = "{\"v\":2,\"name\":\"" + longName + "\",\"order\":1024,\"updateDate\":\"" + later.ToString("O") + "\"}",
        };
        await _anna.SyncAsync();

        // this version moves the computer to another group and moves the groups around: other fields only
        var other = DeskComputers.AddGroup("Lieferanten");
        DeskComputers.SetGroup(favorite.Id, other.Id);
        DeskComputers.MoveGroup(other.Id, -1);
        await _anna.SyncAsync();

        var computer = DataOf(_cloud.Items[(SyncCollections.Computers, key)]);
        Assert.Equal(other.Id, computer.GetProperty("groupId").GetGuid());
        Assert.Equal("files", computer.GetProperty("mode").GetString());
        Assert.Equal(700, computer.GetProperty("note").GetString()!.Length);
        Assert.Equal(longName, DataOf(_cloud.Items[(SyncCollections.Groups, kunden.Id.ToString("D"))]).GetProperty("name").GetString());
        // an unknown mode leaves the choice to the page
        Assert.Null(DeskComputers.Of(favorite.Id)!.ShownMode);
    }

    [Fact]
    public async Task A_favorite_that_an_older_version_deleted_takes_its_extension_with_it_also_in_the_cloud()
    {
        _anna.Use();
        var office = await AddServerAsync("https://matgate.example.test", "Support Büro");
        var favorite = DeskFavorites.Save(office.Id, "731640258", "Kasse");
        DeskComputers.SetNote(favorite.Id, "Neustart hilft");
        var key = favorite.Id.ToString("D");
        await _anna.ConnectAsync();
        await _anna.SyncAsync();
        _laptop.Use();
        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();
        Assert.Equal("Neustart hilft", DeskComputers.Of(favorite.Id)!.Note);

        // 0.2 forgets the favourite: only the favourites item is deleted in the cloud, the extension stays there
        var gone = DateTimeOffset.UtcNow.AddMinutes(5);
        _cloud.Items[(SyncCollections.Favorites, key)] = new SyncItemDto { Collection = SyncCollections.Favorites, Key = key, IsDeleted = true, UpdatedAt = gone, Revision = 600 };
        await _laptop.SyncAsync();
        await _laptop.SyncAsync();

        Assert.Empty(DeskFavorites.All());
        Assert.Null(DeskComputers.Of(favorite.Id));
        Assert.Empty(_cloud.Live(SyncCollections.Computers));
    }

    [Fact]
    public async Task An_extension_that_comes_after_the_deletion_of_its_favorite_is_taken_away_after_the_pull()
    {
        _anna.Use();
        var office = await AddServerAsync("https://matgate.example.test", "Support Büro");
        var favorite = DeskFavorites.Save(office.Id, "731640258", "Kasse");
        DeskComputers.SetNote(favorite.Id, "alt");
        var key = favorite.Id.ToString("D");
        await _anna.ConnectAsync();
        await _anna.SyncAsync();

        // in one pull: the favourite is deleted (revision 600), then the extension is written (revision 601)
        var at = DateTimeOffset.UtcNow.AddMinutes(5);
        _cloud.Items[(SyncCollections.Favorites, key)] = new SyncItemDto { Collection = SyncCollections.Favorites, Key = key, IsDeleted = true, UpdatedAt = at, Revision = 600 };
        _cloud.Items[(SyncCollections.Computers, key)] = new SyncItemDto
        {
            Collection = SyncCollections.Computers, Key = key, UpdatedAt = at.AddMinutes(1), Revision = 601,
            Data = "{\"v\":1,\"serverUrl\":\"https://matgate.example.test\",\"deskId\":\"731640258\",\"note\":\"neu\",\"updateDate\":\"" + at.AddMinutes(1).ToString("O") + "\"}",
        };
        // the clock of this computer is later than the extension's time: its deletion of the orphan is the newer change
        AppClock.Pin(at.AddMinutes(2));
        await _anna.SyncAsync();
        await _anna.SyncAsync();

        Assert.Empty(SettingsService.Get().Computers);
        Assert.Empty(_cloud.Live(SyncCollections.Computers));
    }

    [Fact]
    public void A_deletion_in_the_same_millisecond_as_the_last_sync_of_the_item_still_goes_up()
    {
        var now = DateTimeOffset.FromUnixTimeMilliseconds(1_797_000_000_000);
        AppClock.Pin(now);
        try
        {
            var id = Guid.NewGuid();
            var key = SyncLedger.KeyOf(SyncCollections.Computers, id);
            var settings = new AppSettings { Sync = new SyncBook { Marks = new() { [key] = new SyncMark(now, SyncState.Synced) } } };

            var deleted = SyncLedger.WithTombstone(settings, SyncCollections.Computers, id).Sync.Tombstones.Single();

            // the cloud has the item from this very millisecond: the deletion must be newer, else Pending never sends it (once seen on the macOS runner)
            Assert.True(deleted.DeletedAt > now);
        }
        finally
        {
            AppClock.Pin(null);
        }
    }

    [Fact]
    public async Task The_loser_of_a_duplicate_hands_its_group_note_and_mode_to_the_winner_where_it_has_none()
    {
        _anna.Use();
        var office = await AddServerAsync("https://matgate.example.test", "Support Büro");
        await _anna.ConnectAsync();
        await _anna.SyncAsync();
        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();

        // both remember the computer: one has a note only, the other group, mode and a note of its own
        _anna.Use();
        var one = DeskFavorites.Save(office.Id, "731640258", "Kasse (Anna)");
        DeskComputers.SetNote(one.Id, "von Anna");
        _laptop.Use();
        var two = DeskFavorites.Save(DeskServers.Accounts().Single().Id, "731640258", "Kasse (Laptop)");
        var group = DeskComputers.AddGroup("Kunden");
        DeskComputers.SetGroup(two.Id, group.Id);
        DeskComputers.SetMode(two.Id, DeskModes.View);
        DeskComputers.SetNote(two.Id, "vom Laptop");
        await _laptop.SyncAsync();
        _anna.Use();
        await _anna.SyncAsync();
        await _anna.SyncAsync();
        _laptop.Use();
        await _laptop.SyncAsync();
        await _laptop.SyncAsync();
        _anna.Use();
        await _anna.SyncAsync();

        var winner = new[] { one.Id, two.Id }.OrderBy(id => id.ToString("D"), StringComparer.Ordinal).First();
        var kept = DeskComputers.Of(winner)!;
        Assert.Equal(DeskModes.View, kept.Mode);
        Assert.NotNull(kept.GroupId);
        // the winner's own note stays; what it lacked came from the loser - the same on the other computer
        Assert.Equal(winner == one.Id ? "von Anna" : "vom Laptop", kept.Note);
        _laptop.Use();
        var there = DeskComputers.Of(winner)!;
        Assert.Equal((kept.GroupId, kept.Mode, kept.Note), (there.GroupId, there.Mode, there.Note));
        var wire = DataOf(Assert.Single(_cloud.Live(SyncCollections.Computers)));
        Assert.Equal(DeskModes.View, wire.GetProperty("mode").GetString());
    }

    [Fact]
    public async Task With_the_favorites_part_switched_off_groups_and_computers_stay_on_the_computer()
    {
        _anna.Use();
        var office = await AddServerAsync("https://matgate.example.test", "Support Büro");
        var favorite = DeskFavorites.Save(office.Id, "731640258", "Kasse");
        DeskComputers.SetNote(favorite.Id, "n");
        DeskComputers.AddGroup("Kunden");
        CloudSyncService.SetParts(servers: true, favorites: false);
        await _anna.ConnectAsync();
        await _anna.SyncAsync();
        Assert.Empty(_cloud.Live(SyncCollections.Groups));
        Assert.Empty(_cloud.Live(SyncCollections.Computers));
        Assert.Empty(_cloud.Live(SyncCollections.Favorites));
    }
}

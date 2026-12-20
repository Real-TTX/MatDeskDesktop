using MatDesk.Core.Models;

namespace MatDesk.Core.Business;

/// <summary>
/// The bookkeeping of the general sync: which servers and favourites the cloud does not have yet (an item whose <c>UpdateDate</c> differs from
/// the mark of the last sync, or a deletion that was not delivered), and the marks themselves. Everything lives in settings.json
/// (<see cref="AppSettings.Sync"/>); only the sync and the services that change servers and favourites write it.
/// </summary>
internal static class SyncLedger
{
    public static string KeyOf(string collection, Guid id) => $"{collection}/{id:D}";

    /// <summary>A change stamp after the old one (two saves in the same millisecond must still be two changes).</summary>
    public static DateTimeOffset NextStamp(DateTimeOffset? previous)
    {
        var now = Infrastructure.AppClock.Stamp();
        return previous is { } old && old >= now ? old.AddMilliseconds(1) : now;
    }

    /// <summary>The settings with a deletion noted for the cloud (call it in the same change that removes the item).</summary>
    public static AppSettings WithTombstone(AppSettings settings, string collection, Guid id)
    {
        var tombstones = settings.Sync.Tombstones.Where(entry => entry.Collection != collection || entry.Id != id).ToList();
        // after the state the cloud has of the item: a deletion in the same millisecond as its last pull or push would not count as newer (Pending) and never go up
        var known = settings.Sync.Marks.GetValueOrDefault(KeyOf(collection, id))?.UpdateDate;
        tombstones.Add(new Tombstone(collection, id, NextStamp(known)));
        return settings with { Sync = settings.Sync with { Tombstones = tombstones } };
    }

    /// <summary>The rows the cloud does not have yet, servers before favourites, groups and the extensions of the favourites, at most <paramref name="limit"/>.</summary>
    public static IReadOnlyList<PendingRow> Pending(int limit, Func<string, bool>? include = null)
    {
        var settings = SettingsService.Get();
        var rows = new List<PendingRow>();
        AddPending(rows, settings, SyncCollections.Servers, settings.Servers.Select(server => (server.Id, server.UpdateDate)));
        AddPending(rows, settings, SyncCollections.Favorites, settings.Favorites.Select(favorite => (favorite.Id, favorite.UpdateDate)));
        AddPending(rows, settings, SyncCollections.Groups, settings.Groups.Select(group => (group.Id, group.UpdateDate)));
        AddPending(rows, settings, SyncCollections.Computers, settings.Computers.Select(computer => (computer.Id, computer.UpdateDate)));
        foreach (var tombstone in settings.Sync.Tombstones)
        {
            var mark = settings.Sync.Marks.GetValueOrDefault(KeyOf(tombstone.Collection, tombstone.Id));
            if (mark is null || (mark.State != SyncState.LocalOnly && mark.UpdateDate < tombstone.DeletedAt))
            {
                rows.Add(new PendingRow(tombstone.Collection, tombstone.Id, true, tombstone.DeletedAt));
            }
        }

        return [.. rows.Where(row => include?.Invoke(row.Collection) ?? true).Take(limit)];
    }

    public static void SetSynced(string collection, Guid id, DateTimeOffset updateDate, SyncState state = SyncState.Synced) =>
        SettingsService.UpdateServers(settings =>
        {
            var marks = new Dictionary<string, SyncMark>(settings.Sync.Marks, StringComparer.Ordinal) { [KeyOf(collection, id)] = new SyncMark(updateDate, state) };
            var tombstones = state == SyncState.Synced
                ? settings.Sync.Tombstones.Where(entry => entry.Collection != collection || entry.Id != id || entry.DeletedAt > updateDate).ToList()
                : settings.Sync.Tombstones;
            return settings with { Sync = new SyncBook { Marks = marks, Tombstones = tombstones } };
        });

    /// <summary>A new sign-in: everything of this computer goes up again.</summary>
    public static void MarkAllPending() =>
        SettingsService.UpdateServers(settings => settings with { Sync = settings.Sync with { Marks = [] } });

    /// <summary>Signed out of the cloud: nothing is owed to it any more.</summary>
    public static void Forget() =>
        SettingsService.UpdateServers(settings => settings with { Sync = new SyncBook() });

    private static void AddPending(List<PendingRow> rows, AppSettings settings, string collection, IEnumerable<(Guid Id, DateTimeOffset UpdateDate)> items)
    {
        foreach (var (id, updateDate) in items)
        {
            var mark = settings.Sync.Marks.GetValueOrDefault(KeyOf(collection, id));
            if (mark is null || (mark.State != SyncState.LocalOnly && mark.UpdateDate != updateDate))
            {
                rows.Add(new PendingRow(collection, id, false, updateDate));
            }
        }
    }
}

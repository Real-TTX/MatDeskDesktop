using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Core.Business;

/// <summary>
/// What "Meine Computer" keeps beyond the favourites (docs/matdesk-plan.md, step 11 C): the groups (own items of the cloud: name, order; folded or not stays on this computer) and, per favourite,
/// the group, a note, the default mode and when it was last connected (<see cref="DeskComputer"/>, the collection "computers"). Both go through MatCloud with the favourites. A favourite is
/// kept by (server, Desk-ID) - <see cref="DeskFavorites"/> - and this class puts the rest on it; deleting a favourite takes its extension with it. A password or a token is never here.
/// </summary>
public static class DeskComputers
{
    public const int MaxNoteLength = 500;

    public const int MaxGroupNameLength = 60;

    /// <summary>The gap between two groups' places; a group can go between two without renumbering.</summary>
    public const int OrderStep = 1024;

    /// <summary>A connection is uploaded at most this often per computer (the stamp of the item only moves when the last upload is older).</summary>
    internal static readonly TimeSpan LastConnectedEvery = TimeSpan.FromMinutes(5);

    // ---- groups ----

    /// <summary>The groups, in their order (by name when two have the same place).</summary>
    public static IReadOnlyList<DeskGroup> Groups() =>
        [.. SettingsService.Get().Groups.OrderBy(group => group.Order).ThenBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(group => group.Id)];

    public static DeskGroup? FindGroup(Guid id) => SettingsService.Get().Groups.FirstOrDefault(group => group.Id == id);

    /// <summary>A new group at the end of the list.</summary>
    public static DeskGroup AddGroup(string name)
    {
        AccessPolicy.EnsureConfigurationEditable();
        name = CheckGroupName(name, null);
        var last = SettingsService.Get().Groups.Select(group => group.Order).DefaultIfEmpty(0).Max();
        var group = new DeskGroup { Name = name, Order = last + OrderStep, UpdateDate = SyncLedger.NextStamp(null) };
        SettingsService.UpdateServers(settings => settings with { Groups = [.. settings.Groups, group] });
        CloudSyncService.Kick();
        return group;
    }

    public static DeskGroup RenameGroup(Guid id, string name)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var group = FindGroup(id) ?? throw new BusinessException(T("Diese Gruppe gibt es nicht (mehr).", "This group doesn’t exist (any more)."));
        name = CheckGroupName(name, id);
        var renamed = group with { Name = name, UpdateDate = SyncLedger.NextStamp(group.UpdateDate) };
        ReplaceGroup(renamed);
        return renamed;
    }

    /// <summary>Moves a group one place up (-1) or down (+1) in the list; both groups that change places are written.</summary>
    public static void MoveGroup(Guid id, int direction)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var groups = Groups().ToList();
        var index = groups.FindIndex(group => group.Id == id);
        var other = index + Math.Sign(direction);
        if (index < 0 || other < 0 || other >= groups.Count)
        {
            return;
        }

        // Renumber with gaps in the new order; only the groups whose place changes are written (and so synced).
        (groups[index], groups[other]) = (groups[other], groups[index]);
        var next = groups.Select((group, place) => group with { Order = (place + 1) * OrderStep }).ToList();
        SettingsService.UpdateServers(settings =>
        {
            var changed = settings.Groups.Select(group =>
            {
                var target = next.First(item => item.Id == group.Id);
                return target.Order == group.Order ? group : group with { Order = target.Order, UpdateDate = SyncLedger.NextStamp(group.UpdateDate) };
            });
            return settings with { Groups = [.. changed] };
        });
        CloudSyncService.Kick();
    }

    /// <summary>Takes a group away: its computers go back to "Ohne Gruppe" (their own change), and the group is a tombstone for the cloud.</summary>
    public static void DeleteGroup(Guid id)
    {
        AccessPolicy.EnsureConfigurationEditable();
        if (FindGroup(id) is null)
        {
            return;
        }

        SettingsService.UpdateServers(settings => SyncLedger.WithTombstone(settings, SyncCollections.Groups, id) with
        {
            Groups = [.. settings.Groups.Where(group => group.Id != id)],
            CollapsedGroups = [.. settings.CollapsedGroups.Where(folded => folded != id)],
            Computers = [.. settings.Computers.Select(computer => computer.GroupId == id ? computer with { GroupId = null, UpdateDate = SyncLedger.NextStamp(computer.UpdateDate) } : computer)],
        });
        CloudSyncService.Kick();
    }

    /// <summary>Folds or opens a group on this computer (not synced).</summary>
    public static void SetCollapsed(Guid id, bool collapsed) =>
        SettingsService.Remember(settings => settings with
        {
            CollapsedGroups = collapsed ? [.. settings.CollapsedGroups.Where(folded => folded != id), id] : [.. settings.CollapsedGroups.Where(folded => folded != id)],
        });

    public static bool IsCollapsed(Guid id) => SettingsService.Get().CollapsedGroups.Contains(id);

    // ---- what a favourite carries ----

    public static DeskComputer? Of(Guid favoriteId) => SettingsService.Get().Computers.FirstOrDefault(computer => computer.Id == favoriteId);

    /// <summary>The group of a favourite (null: "Ohne Gruppe"); a group that is not known here (yet) counts as none.</summary>
    public static void SetGroup(Guid favoriteId, Guid? groupId)
    {
        if (groupId is { } id && FindGroup(id) is null)
        {
            throw new BusinessException(T("Diese Gruppe gibt es nicht (mehr).", "This group doesn’t exist (any more)."));
        }

        Change(favoriteId, computer => computer.GroupId == groupId ? computer : computer with { GroupId = groupId });
    }

    /// <summary>The note of a favourite (at most <see cref="MaxNoteLength"/> characters; empty clears it).</summary>
    public static void SetNote(Guid favoriteId, string? note)
    {
        note = note?.Trim();
        if (note is { Length: > MaxNoteLength })
        {
            throw new BusinessException(F("Die Notiz ist zu lang (höchstens {0} Zeichen).", "The note is too long (at most {0} characters).", MaxNoteLength), nameof(DeskComputer.Note));
        }

        var kept = string.IsNullOrEmpty(note) ? null : note;
        Change(favoriteId, computer => computer.Note == kept ? computer : computer with { Note = kept });
    }

    /// <summary>The default mode of a favourite: "control", "view" or null (the choice of the page counts).</summary>
    public static void SetMode(Guid favoriteId, string? mode)
    {
        var kept = mode is DeskModes.Control or DeskModes.View ? mode : null;
        Change(favoriteId, computer => computer.Mode == kept ? computer : computer with { Mode = kept });
    }

    /// <summary>
    /// A session with the favourite was started: remembered as "zuletzt verbunden". The item is written to the cloud at most every five minutes per computer - between two uploads
    /// only this computer knows the time (and it goes up with the next change of any field).
    /// </summary>
    public static void Touch(Guid favoriteId)
    {
        var now = AppClock.UtcNow;
        var favorite = SettingsService.Get().Favorites.FirstOrDefault(item => item.Id == favoriteId);
        if (favorite is null)
        {
            return;
        }

        SettingsService.UpdateServers(settings =>
        {
            var computer = settings.Computers.FirstOrDefault(item => item.Id == favoriteId) ?? Fresh(settings, favorite);
            var upload = computer.UpdateDate == default || now - computer.UpdateDate >= LastConnectedEvery;
            var touched = computer with
            {
                LastConnected = now,
                UpdateDate = upload ? SyncLedger.NextStamp(computer.UpdateDate) : computer.UpdateDate,
            };
            return settings with { Computers = [.. settings.Computers.Where(item => item.Id != favoriteId), touched] };
        });
        CloudSyncService.Kick();
    }

    /// <summary>Takes the extension of a favourite away (the favourite goes with <see cref="DeskFavorites.Delete"/>, which calls this).</summary>
    internal static AppSettings WithoutComputer(AppSettings settings, Guid favoriteId)
    {
        if (settings.Computers.All(computer => computer.Id != favoriteId))
        {
            return settings;
        }

        return SyncLedger.WithTombstone(settings, SyncCollections.Computers, favoriteId) with
        {
            Computers = [.. settings.Computers.Where(computer => computer.Id != favoriteId)],
        };
    }

    /// <summary>
    /// The winner of two favourites for the same computer takes over what it lacks from the losers (their extensions, in the order of their GUIDs): the group, the note, the default mode, the later connection. Only
    /// when something is taken over is the winner's extension changed (and so uploaded); each computer of the account ends with the same content, because each one merges the same way.
    /// </summary>
    internal static AppSettings MergedInto(AppSettings settings, DeskFavorite winner, IReadOnlyList<DeskFavorite> losers)
    {
        var mine = settings.Computers.FirstOrDefault(item => item.Id == winner.Id) ?? Fresh(settings, winner);
        var merged = mine;
        foreach (var other in losers.Select(loser => settings.Computers.FirstOrDefault(item => item.Id == loser.Id)).OfType<DeskComputer>())
        {
            merged = merged with
            {
                GroupId = merged.GroupId ?? other.GroupId,
                Note = string.IsNullOrWhiteSpace(merged.Note) ? (string.IsNullOrWhiteSpace(other.Note) ? merged.Note : other.Note) : merged.Note,
                Mode = merged.Mode ?? other.Mode,
                LastConnected = merged.LastConnected is { } kept && other.LastConnected is { } later ? (later > kept ? later : kept) : merged.LastConnected ?? other.LastConnected,
            };
        }

        if (merged == mine)
        {
            return settings;
        }

        merged = merged with { UpdateDate = SyncLedger.NextStamp(mine.UpdateDate) };
        return settings with { Computers = [.. settings.Computers.Where(item => item.Id != winner.Id), merged] };
    }

    private static void Change(Guid favoriteId, Func<DeskComputer, DeskComputer> change)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var favorite = SettingsService.Get().Favorites.FirstOrDefault(item => item.Id == favoriteId)
            ?? throw new BusinessException(T("Dieser Computer ist nicht gemerkt.", "This computer isn’t remembered."));
        SettingsService.UpdateServers(settings =>
        {
            var computer = settings.Computers.FirstOrDefault(item => item.Id == favoriteId) ?? Fresh(settings, favorite);
            var changed = change(computer);
            if (ReferenceEquals(changed, computer))
            {
                return settings;
            }

            changed = changed with { UpdateDate = SyncLedger.NextStamp(computer.UpdateDate) };
            return settings with { Computers = [.. settings.Computers.Where(item => item.Id != favoriteId), changed] };
        });
        CloudSyncService.Kick();
    }

    private static DeskComputer Fresh(AppSettings settings, DeskFavorite favorite) => new()
    {
        Id = favorite.Id,
        ServerUrl = settings.Servers.FirstOrDefault(server => server.Id == favorite.ServerId)?.ServerUrl ?? "",
        DeskId = favorite.DeskId,
    };

    private static void ReplaceGroup(DeskGroup group)
    {
        SettingsService.UpdateServers(settings => settings with { Groups = [.. settings.Groups.Where(item => item.Id != group.Id), group] });
        CloudSyncService.Kick();
    }

    private static string CheckGroupName(string name, Guid? except)
    {
        name = name.Trim();
        if (name.Length == 0)
        {
            throw new BusinessException(T("Bitte einen Namen für die Gruppe angeben.", "Please enter a name for the group."), nameof(DeskGroup.Name));
        }

        if (name.Length > MaxGroupNameLength)
        {
            throw new BusinessException(F("Der Name der Gruppe ist zu lang (höchstens {0} Zeichen).", "The group name is too long (at most {0} characters).", MaxGroupNameLength), nameof(DeskGroup.Name));
        }

        if (SettingsService.Get().Groups.Any(group => group.Id != except && string.Equals(group.Name, name, StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new BusinessException(T("Eine Gruppe mit diesem Namen gibt es schon.", "A group with this name already exists."), nameof(DeskGroup.Name));
        }

        return name;
    }
}

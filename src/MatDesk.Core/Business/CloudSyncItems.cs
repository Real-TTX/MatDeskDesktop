using System.Text.Json;
using System.Text.Json.Serialization;
using Mat.Remote.Contracts.Desk;
using MatCloud.Contract;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Core.Business;

/// <summary>
/// MatDesk's items in the general sync of ThixCloud (app "desk"): the collections "servers" and "favorites" (key = the GUID, data = JSON of
/// the item). A server travels WITHOUT its sign-in (no device, no token, no user): the other computer knows the server and only has to sign in
/// there. A favourite is a name and a Desk-ID, no password. Deleting is a tombstone. The last writer wins by UpdatedAt (MatCloud's rule).
/// </summary>
internal static class CloudSyncItems
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>The order in which pulled items are applied: servers before the favourites on them.</summary>
    public static int OrderOf(string collection) => collection switch
    {
        SyncCollections.Servers => 0,
        SyncCollections.Favorites => 1,
        SyncCollections.Groups => 2,
        SyncCollections.Computers => 3,
        _ => 4,
    };

    /// <summary>The item for a pending row (null when the row is gone meanwhile or too large for the cloud).</summary>
    public static SyncItemDto? ToItem(PendingRow row)
    {
        var key = row.Id.ToString("D");
        if (row.IsDeleted)
        {
            return new SyncItemDto { Collection = row.Collection, Key = key, UpdatedAt = row.ClientUpdateDate, IsDeleted = true };
        }

        var settings = SettingsService.Get();
        string? json = row.Collection switch
        {
            SyncCollections.Servers => settings.Servers.FirstOrDefault(server => server.Id == row.Id) is { } server
                ? JsonSerializer.Serialize(WithoutSignIn(server), Json) : null,
            SyncCollections.Favorites => settings.Favorites.FirstOrDefault(favorite => favorite.Id == row.Id) is { } favorite
                ? JsonSerializer.Serialize(FavoriteWire.Of(favorite, settings.Servers.FirstOrDefault(server => server.Id == favorite.ServerId)?.ServerUrl), Json) : null,
            SyncCollections.Groups => settings.Groups.FirstOrDefault(group => group.Id == row.Id) is { } group
                ? JsonSerializer.Serialize(GroupWire.Of(group), Json) : null,
            SyncCollections.Computers => settings.Computers.FirstOrDefault(computer => computer.Id == row.Id) is { } computer
                ? JsonSerializer.Serialize(ComputerWire.Of(computer, ServerUrlOf(settings, computer)), Json) : null,
            _ => null,
        };

        if (json is null || json.Length > SyncContract.MaxDataLength)
        {
            return null;
        }

        return new SyncItemDto { Collection = row.Collection, Key = key, Data = json, UpdatedAt = row.ClientUpdateDate };
    }

    /// <summary>Whether a policy forbids taking servers and favourites over from the cloud (no new servers, or settings and servers read-only).</summary>
    public static bool IsBlockedByPolicy => AccessPolicy.AreServersDisabled || AccessPolicy.IsConfigurationLocked;

    /// <summary>
    /// Applies an item of the cloud here (when it is newer than what this computer has). False when it is a favourite whose server is not here (yet):
    /// the caller tries it again once the other servers of the pull are applied.
    /// </summary>
    public static bool Apply(SyncItemDto item)
    {
        if (IsBlockedByPolicy || !Guid.TryParse(item.Key, out var id))
        {
            return true;
        }

        try
        {
            switch (item.Collection)
            {
                case SyncCollections.Servers:
                    ApplyServer(id, item);
                    break;
                case SyncCollections.Favorites:
                    return ApplyFavorite(id, item);
                case SyncCollections.Groups:
                    ApplyGroup(id, item);
                    break;
                case SyncCollections.Computers:
                    ApplyComputer(id, item);
                    break;
            }
        }
        catch (Exception exception) when (exception is JsonException or FormatException or NotSupportedException)
        {
            Log.Warning($"Sync: item {item.Collection}/{item.Key} could not be read ({exception.GetType().Name})");
        }

        return true;
    }

    private static DeskServerAccount WithoutSignIn(DeskServerAccount server) =>
        server with { UserName = "", DisplayName = "", DeviceId = null, ProtectedToken = "", LastChecked = null };

    private static void ApplyServer(Guid id, SyncItemDto item)
    {
        var settings = SettingsService.Get();
        var local = settings.Servers.FirstOrDefault(server => server.Id == id);
        if (!IsNewer(settings, item, local?.UpdateDate, SyncCollections.Servers, id))
        {
            return;
        }

        if (item.IsDeleted || item.Data is null)
        {
            if (DeskServers.IsUnattendedThrough(id))
            {
                // Another computer removed the account, but the unattended access of THIS one hangs on it: it must not vanish silently (the device would stay on the server and the agent here).
                Log.Warning("Sync: the server account was removed on another computer, but this one's unattended access runs through it - it stays here.");
                return;
            }

            if (DeskServers.IsMaster(local))
            {
                // Only an older MatDesk can remove the built-in master: it stays, as a change newer than that removal, so it goes up again and ThixCloud has it back.
                Log.Info("Sync: the master server was removed on another computer (an older MatDesk) - it stays and goes up again.");
                SettingsService.UpdateServers(current => current with
                {
                    Servers = [.. current.Servers.Select(server => server.Id == id ? server with { UpdateDate = SyncLedger.NextStamp(item.UpdatedAt) } : server)],
                });
                return;
            }

            if (local is { IsSignedIn: true })
            {
                TokenStore.Delete(id.ToString("D"), SecretKind.Server);
            }

            Remove(SyncCollections.Servers, id, item.UpdatedAt, current => current with
            {
                Servers = [.. current.Servers.Where(server => server.Id != id)],
                Favorites = [.. current.Favorites.Where(favorite => favorite.ServerId != id)],
                Computers = [.. current.Computers.Where(computer => current.Favorites.All(favorite => favorite.Id != computer.Id || favorite.ServerId != id))],
                DefaultServerId = current.DefaultServerId == id ? DeskServers.DefaultAfterRemoving(current, id) : current.DefaultServerId,
            });
            return;
        }

        var server = JsonSerializer.Deserialize<DeskServerAccount>(item.Data, Json) ?? throw new JsonException("empty");
        if (!IsUsableUrl(server.ServerUrl))
        {
            Log.Warning($"Sync: server {item.Key} has an address this computer does not accept");
            return;
        }

        // Step 13: the master moved (desk.thixapps.de -> desk.matcloud.info). An item of the master with its address or a former one is the SAME master: the address here stays (an older
        // MatDesk still sends the old one), a name that is just the old host becomes the new one - nothing is "moved" and no second account is made.
        if (DeskServers.IsMasterAddress(server.ServerUrl) && (DeskServers.IsMaster(local) || local is null))
        {
            var master = local ?? settings.Servers.FirstOrDefault(DeskServers.IsMaster);
            if (master is not null && local is null)
            {
                // the master is known here under another id: not taken over (as for any server known under another id)
                Log.Info($"Sync: server {item.Key} is the master, known here under another id; not taken over");
                return;
            }

            if (master is not null && !string.Equals(master.ServerUrl, server.ServerUrl, StringComparison.OrdinalIgnoreCase))
            {
                var oldHost = Uri.TryCreate(server.ServerUrl, UriKind.Absolute, out var old) ? old.IdnHost : "";
                server = server with
                {
                    ServerUrl = master.ServerUrl,
                    Name = string.Equals(server.Name.Trim(), oldHost, StringComparison.OrdinalIgnoreCase) ? DeskServers.MasterHost : server.Name,
                };
            }
        }

        if (DeskServers.IsMaster(local) && !string.Equals(local!.ServerUrl, server.ServerUrl, StringComparison.OrdinalIgnoreCase))
        {
            KeepMasterAndAddMovedServer(local, server, item);
            return;
        }

        // the same server added on two computers (two ids): the one here stays, the other is not taken over
        if (settings.Servers.FirstOrDefault(other => other.Id != id && string.Equals(other.ServerUrl, server.ServerUrl, StringComparison.OrdinalIgnoreCase)) is { } same)
        {
            Log.Info($"Sync: server {item.Key} is known here under another id; not taken over");
            // favourites that came for it before (an order of the pull) belong to the server here
            if (settings.Favorites.Any(favorite => favorite.ServerId == id))
            {
                SettingsService.UpdateServers(current => current with
                {
                    Favorites = [.. current.Favorites.Select(favorite => favorite.ServerId == id ? favorite with { ServerId = same.Id } : favorite)],
                });
            }

            return;
        }

        // the sign-in of this computer stays with the account - unless the address changed: then the token belongs to the old server
        var addressChanged = local is not null && !string.Equals(local.ServerUrl, server.ServerUrl, StringComparison.OrdinalIgnoreCase);
        if (addressChanged && local!.IsSignedIn)
        {
            TokenStore.Delete(id.ToString("D"), SecretKind.Server);
        }

        var keep = addressChanged ? null : local;
        var merged = server with
        {
            Id = id,
            UpdateDate = item.UpdatedAt,
            UserName = keep?.UserName ?? "",
            DisplayName = keep?.DisplayName ?? "",
            DeviceId = keep?.DeviceId,
            ProtectedToken = keep?.ProtectedToken ?? "",
            LastChecked = local?.LastChecked,
        };
        Store(SyncCollections.Servers, item, current => current with
        {
            Servers = [.. current.Servers.Where(existing => existing.Id != id), merged],
            DefaultServerId = current.DefaultServerId ?? id,
        });
    }

    /// <summary>
    /// An older MatDesk (one without the built-in master) moved the master's account to another server: the master stays here as it is - its address, kind,
    /// version, name and sign-in - and goes up again as a newer change; the server the user moved it to is kept as an account of its own (the user's intent, not
    /// lost), under an id made from its address, so every computer that corrects the same change adds the same account (one in ThixCloud, not one per computer).
    /// </summary>
    private static void KeepMasterAndAddMovedServer(DeskServerAccount master, DeskServerAccount moved, SyncItemDto item)
    {
        Log.Info("Sync: another computer changed the address of the master server - it stays here and goes up again; that server is kept as an account of its own.");
        var movedId = MovedMasterId(moved.ServerUrl);
        var stamp = SyncLedger.NextStamp(item.UpdatedAt);
        Store(SyncCollections.Servers, item, current =>
        {
            var next = current with
            {
                Servers = [.. current.Servers.Select(server => server.Id == master.Id ? server with { UpdateDate = stamp } : server)],
            };

            var known = current.Servers.Any(server => server.Id == movedId || string.Equals(server.ServerUrl, moved.ServerUrl, StringComparison.OrdinalIgnoreCase));
            var removedHere = current.Sync.Tombstones.Any(entry => entry.Collection == SyncCollections.Servers && entry.Id == movedId);
            if (known || removedHere)
            {
                return next;
            }

            // the name the older computer gave it - unless it is just the master's name, which would show two accounts called the same
            var name = string.Equals(moved.Name.Trim(), master.Name.Trim(), StringComparison.OrdinalIgnoreCase) || moved.Name.Trim().Length == 0
                ? new Uri(moved.ServerUrl).IdnHost
                : moved.Name;
            var added = moved with
            {
                Id = movedId,
                Name = name,
                UpdateDate = stamp,
                UserName = "",
                DisplayName = "",
                DeviceId = null,
                ProtectedToken = "",
                LastChecked = null,
            };
            return next with { Servers = [.. next.Servers, added] };
        });
    }

    /// <summary>The id of the account a moved master becomes: the same on every computer for the same address (a name-based GUID of it).</summary>
    internal static Guid MovedMasterId(string serverUrl)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("matdesk/moved-master/" + serverUrl.TrimEnd('/').ToLowerInvariant()));
        var bytes = hash[..16];
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }

    private static bool ApplyFavorite(Guid id, SyncItemDto item)
    {
        var settings = SettingsService.Get();
        var local = settings.Favorites.FirstOrDefault(favorite => favorite.Id == id);
        if (!IsNewer(settings, item, local?.UpdateDate, SyncCollections.Favorites, id))
        {
            return true;
        }

        if (item.IsDeleted || item.Data is null)
        {
            // The extension goes with it - with a tombstone of its own, so the cloud loses it too (an older version that deleted the favourite never wrote one).
            Remove(SyncCollections.Favorites, id, item.UpdatedAt, current => DeskComputers.WithoutComputer(current, id) with
            {
                Favorites = [.. current.Favorites.Where(favorite => favorite.Id != id)],
            });
            return true;
        }

        var wire = JsonSerializer.Deserialize<FavoriteWire>(item.Data, Json) ?? throw new JsonException("empty");
        if (DeskApi.ParseId(wire.DeskId) is not { } deskId)
        {
            return true;
        }

        // the server of the favourite is the one here with its id - or, when this computer added the same address itself (two ids), that one
        if (ServerHere(settings, wire) is not { } serverId)
        {
            return false;
        }

        var favorite = new DeskFavorite { Id = id, ServerId = serverId, DeskId = deskId, Name = wire.Name, UpdateDate = item.UpdatedAt };
        Store(SyncCollections.Favorites, item, current => current with
        {
            Favorites = [.. current.Favorites.Where(existing => existing.Id != id), favorite],
        });
        return true;
    }

    // ---- groups and the extension of the favourites (step 11 C) ----
    // Both keep what this version does not know: an element of a later version (more fields, a higher "v") is read as far as it is known and written back as it is when only another field changes.

    private static void ApplyGroup(Guid id, SyncItemDto item)
    {
        var settings = SettingsService.Get();
        var local = settings.Groups.FirstOrDefault(group => group.Id == id);
        if (!IsNewer(settings, item, local?.UpdateDate, SyncCollections.Groups, id))
        {
            return;
        }

        if (item.IsDeleted || item.Data is null)
        {
            // The computers in it go back to "Ohne Gruppe" - the change of THIS computer's items (they travel as their own change).
            Remove(SyncCollections.Groups, id, item.UpdatedAt, current => current with
            {
                Groups = [.. current.Groups.Where(group => group.Id != id)],
                CollapsedGroups = [.. current.CollapsedGroups.Where(folded => folded != id)],
                Computers = [.. current.Computers.Select(computer => computer.GroupId == id ? computer with { GroupId = null, UpdateDate = SyncLedger.NextStamp(computer.UpdateDate) } : computer)],
            });
            return;
        }

        var wire = JsonSerializer.Deserialize<GroupWire>(item.Data, Json) ?? throw new JsonException("empty");
        var name = wire.Name.Trim();
        if (name.Length == 0)
        {
            return;
        }

        var group = new DeskGroup
        {
            Id = id,
            Name = wire.Name, // as written: DeskGroup.Shown cuts it for the display only, so a change of another field writes it back unchanged
            Order = wire.Order,
            UpdateDate = item.UpdatedAt,
            Version = Math.Max(1, wire.V),
            Extra = wire.Extra,
        };
        Store(SyncCollections.Groups, item, current => current with { Groups = [.. current.Groups.Where(existing => existing.Id != id), group] });
    }

    private static void ApplyComputer(Guid id, SyncItemDto item)
    {
        var settings = SettingsService.Get();
        var local = settings.Computers.FirstOrDefault(computer => computer.Id == id);
        if (!IsNewer(settings, item, local?.UpdateDate, SyncCollections.Computers, id))
        {
            return;
        }

        if (item.IsDeleted || item.Data is null)
        {
            Remove(SyncCollections.Computers, id, item.UpdatedAt, current => current with { Computers = [.. current.Computers.Where(computer => computer.Id != id)] });
            return;
        }

        var wire = JsonSerializer.Deserialize<ComputerWire>(item.Data, Json) ?? throw new JsonException("empty");
        var computer = new DeskComputer
        {
            Id = id,
            ServerUrl = wire.ServerUrl,
            DeskId = wire.DeskId,
            GroupId = wire.GroupId,
            Note = wire.Note, // note and mode as written (a later version may allow more or other values): DeskComputer.ShownNote/ShownMode read them for the display
            Mode = wire.Mode,

            // the later of the two: a connection of this computer that was not uploaded yet (the five-minute rule) must not be lost to an older upload of another
            LastConnected = local?.LastConnected is { } mine && (wire.LastConnected is not { } theirs || mine > theirs) ? mine : wire.LastConnected,
            UpdateDate = item.UpdatedAt,
            Version = Math.Max(1, wire.V),
            Extra = wire.Extra,
        };
        Store(SyncCollections.Computers, item, current => current with { Computers = [.. current.Computers.Where(existing => existing.Id != id), computer] });
    }

    /// <summary>
    /// Two computers remembered the same computer (the same address of a server and Desk-ID, two GUIDs): the smaller GUID (ordinal) stays, the other favourite and its extension are
    /// taken away (tombstones) - every computer of the account comes to the same end. What the winner lacks (group, note, default mode) is taken over from the losers first - in the order of their GUIDs, the later
    /// connection of the two - and goes up as the winner's own change, so nothing the person wrote is lost on either side. The extension of a favourite that is gone (deleted by a version that knows favourites only, which cannot take
    /// the extension away) is taken away as well. Called after a pull.
    /// </summary>
    public static void ReconcileDuplicates()
    {
        var settings = SettingsService.Get();
        var losers = new List<Guid>();
        var merges = new List<(DeskFavorite Winner, List<DeskFavorite> Losers)>();
        foreach (var same in settings.Favorites.GroupBy(favorite => (Server: ServerAddress(settings, favorite), favorite.DeskId)).Where(group => group.Count() > 1))
        {
            var ordered = same.OrderBy(favorite => favorite.Id.ToString("D"), StringComparer.Ordinal).ToList();
            merges.Add((ordered[0], ordered.Skip(1).ToList()));
            losers.AddRange(ordered.Skip(1).Select(favorite => favorite.Id));
        }

        // The extension of a favourite that was deleted: the favourites item is known as deleted (it was applied once, so it has a mark, and is no longer here).
        var orphans = settings.Computers
            .Where(computer => settings.Favorites.All(favorite => favorite.Id != computer.Id) && settings.Sync.Marks.ContainsKey(SyncLedger.KeyOf(SyncCollections.Favorites, computer.Id)))
            .Select(computer => computer.Id)
            .ToList();
        if (losers.Count == 0 && orphans.Count == 0)
        {
            return;
        }

        SettingsService.UpdateServers(current =>
        {
            var next = current;
            foreach (var (winner, lost) in merges)
            {
                next = DeskComputers.MergedInto(next, winner, lost);
            }

            foreach (var id in losers)
            {
                next = DeskComputers.WithoutComputer(SyncLedger.WithTombstone(next, SyncCollections.Favorites, id), id) with
                {
                    Favorites = [.. next.Favorites.Where(favorite => favorite.Id != id)],
                };
            }

            foreach (var id in orphans)
            {
                next = DeskComputers.WithoutComputer(next, id);
            }

            return next;
        });
        if (losers.Count > 0)
        {
            Log.Info($"Sync: {losers.Count} favourite(s) for a computer that was remembered twice were dropped (the smaller id stays; their group, note and mode went to it where it had none).");
        }

        if (orphans.Count > 0)
        {
            Log.Info($"Sync: {orphans.Count} extension(s) of favourites that were deleted elsewhere were taken away.");
        }

        CloudSyncService.Kick();
    }

    private static string ServerAddress(AppSettings settings, DeskFavorite favorite) =>
        (settings.Servers.FirstOrDefault(server => server.Id == favorite.ServerId)?.ServerUrl ?? favorite.ServerId.ToString("D")).TrimEnd('/').ToLowerInvariant();

    private static string ServerUrlOf(AppSettings settings, DeskComputer computer) =>
        settings.Favorites.FirstOrDefault(favorite => favorite.Id == computer.Id) is { } favorite
            && settings.Servers.FirstOrDefault(server => server.Id == favorite.ServerId)?.ServerUrl is { Length: > 0 } url
            ? url
            : computer.ServerUrl;

    private sealed record GroupWire
    {
        [JsonPropertyName("v")]
        public int V { get; init; } = 1;

        public string Name { get; init; } = "";

        public int Order { get; init; }

        public DateTimeOffset UpdateDate { get; init; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Extra { get; init; }

        public static GroupWire Of(DeskGroup group) => new() { V = group.Version, Name = group.Name, Order = group.Order, UpdateDate = group.UpdateDate, Extra = group.Extra };
    }

    private sealed record ComputerWire
    {
        [JsonPropertyName("v")]
        public int V { get; init; } = 1;

        public string ServerUrl { get; init; } = "";

        public string DeskId { get; init; } = "";

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Guid? GroupId { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Note { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Mode { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DateTimeOffset? LastConnected { get; init; }

        public DateTimeOffset UpdateDate { get; init; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Extra { get; init; }

        public static ComputerWire Of(DeskComputer computer, string serverUrl) => new()
        {
            V = computer.Version,
            ServerUrl = serverUrl,
            DeskId = computer.DeskId,
            GroupId = computer.GroupId,
            Note = computer.Note,
            Mode = computer.Mode,
            LastConnected = computer.LastConnected,
            UpdateDate = computer.UpdateDate,
            Extra = computer.Extra,
        };
    }

    private static Guid? ServerHere(AppSettings settings, FavoriteWire wire)
    {
        if (settings.Servers.Any(server => server.Id == wire.ServerId))
        {
            return wire.ServerId;
        }

        if (wire.ServerUrl is not { Length: > 0 } url)
        {
            return null;
        }

        // step 13: the master's address and the ones it had before are one server (an older MatDesk still sends desk.thixapps.de; the master may have another id here)
        if (DeskServers.IsMasterAddress(url) && settings.Servers.FirstOrDefault(DeskServers.IsMaster) is { } master)
        {
            return master.Id;
        }

        return settings.Servers.FirstOrDefault(server => string.Equals(server.ServerUrl, url, StringComparison.OrdinalIgnoreCase))?.Id;
    }

    /// <summary>A favourite as it travels: with the address of its server, because the server may have another id on another computer.</summary>
    private sealed record FavoriteWire
    {
        public Guid Id { get; init; }

        public Guid ServerId { get; init; }

        public string? ServerUrl { get; init; }

        public string DeskId { get; init; } = "";

        public string Name { get; init; } = "";

        public DateTimeOffset UpdateDate { get; init; }

        public static FavoriteWire Of(DeskFavorite favorite, string? serverUrl) => new()
        {
            Id = favorite.Id,
            ServerId = favorite.ServerId,
            ServerUrl = serverUrl,
            DeskId = favorite.DeskId,
            Name = favorite.Name,
            UpdateDate = favorite.UpdateDate,
        };
    }

    /// <summary>A server address of the cloud must pass the same rule as one typed here (https; http only for this computer).</summary>
    private static bool IsUsableUrl(string url)
    {
        try
        {
            return string.Equals(DeskServers.NormalizeServerUrl(url), url.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
        }
        catch (BusinessException)
        {
            return false;
        }
    }

    /// <summary>Whether the cloud's item is newer than this computer's state (an item or a tombstone of it).</summary>
    private static bool IsNewer(AppSettings settings, SyncItemDto item, DateTimeOffset? localUpdate, string collection, Guid id)
    {
        if (localUpdate is { } known && known >= item.UpdatedAt)
        {
            return false;
        }

        var tombstone = settings.Sync.Tombstones.FirstOrDefault(entry => entry.Collection == collection && entry.Id == id);
        return tombstone is null || tombstone.DeletedAt < item.UpdatedAt;
    }

    private static void Store(string collection, SyncItemDto item, Func<AppSettings, AppSettings> change) =>
        SettingsService.UpdateServers(settings => Marked(change(settings), collection, Guid.Parse(item.Key), item.UpdatedAt));

    private static void Remove(string collection, Guid id, DateTimeOffset at, Func<AppSettings, AppSettings> change) =>
        SettingsService.UpdateServers(settings => Marked(change(settings), collection, id, at));

    /// <summary>The item is as the cloud has it: marked synced, no tombstone of it left.</summary>
    private static AppSettings Marked(AppSettings settings, string collection, Guid id, DateTimeOffset at) => settings with
    {
        Sync = new SyncBook
        {
            Marks = new Dictionary<string, SyncMark>(settings.Sync.Marks, StringComparer.Ordinal) { [SyncLedger.KeyOf(collection, id)] = new SyncMark(at, SyncState.Synced) },
            Tombstones = [.. settings.Sync.Tombstones.Where(entry => entry.Collection != collection || entry.Id != id)],
        },
    };
}

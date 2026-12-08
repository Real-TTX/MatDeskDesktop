using System.Text.Json;
using System.Text.Json.Serialization;
using Mat.Remote.Contracts.Desk;
using MatCloud.Contract;
using ThixDesk.Core.Infrastructure;
using ThixDesk.Core.Models;

namespace ThixDesk.Core.Business;

/// <summary>
/// ThixDesk's items in the general sync of ThixCloud (app "desk"): the collections "servers" and "favorites" (key = the GUID, data = JSON of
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
    public static int OrderOf(string collection) => collection == SyncCollections.Servers ? 0 : 1;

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

            if (local is { IsSignedIn: true })
            {
                TokenStore.Delete(id.ToString("D"), SecretKind.Server);
            }

            Remove(SyncCollections.Servers, id, item.UpdatedAt, current => current with
            {
                Servers = [.. current.Servers.Where(server => server.Id != id)],
                Favorites = [.. current.Favorites.Where(favorite => favorite.ServerId != id)],
                DefaultServerId = current.DefaultServerId == id ? null : current.DefaultServerId,
            });
            return;
        }

        var server = JsonSerializer.Deserialize<DeskServerAccount>(item.Data, Json) ?? throw new JsonException("empty");
        if (!IsUsableUrl(server.ServerUrl))
        {
            Log.Warning($"Sync: server {item.Key} has an address this computer does not accept");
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
            Remove(SyncCollections.Favorites, id, item.UpdatedAt, current => current with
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

    private static Guid? ServerHere(AppSettings settings, FavoriteWire wire)
    {
        if (settings.Servers.Any(server => server.Id == wire.ServerId))
        {
            return wire.ServerId;
        }

        return wire.ServerUrl is { Length: > 0 } url
            ? settings.Servers.FirstOrDefault(server => string.Equals(server.ServerUrl, url, StringComparison.OrdinalIgnoreCase))?.Id
            : null;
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

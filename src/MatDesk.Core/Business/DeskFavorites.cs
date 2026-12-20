using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Core.Business;

/// <summary>
/// The favourites: computers the person controls often, kept as a name and a Desk-ID on one of the servers. A favourite holds no password
/// (it is asked in every session) and goes through MatCloud with the servers, so every computer of the account has the same list.
/// </summary>
public static class DeskFavorites
{
    private const int MaxNameLength = 80;

    public static IReadOnlyList<DeskFavorite> All() => SettingsService.Get().Favorites;

    /// <summary>The favourites reached through one server, by name.</summary>
    public static IReadOnlyList<DeskFavorite> Of(Guid serverId) =>
        [.. All().Where(favorite => favorite.ServerId == serverId).OrderBy(favorite => favorite.Name, StringComparer.CurrentCultureIgnoreCase)];

    public static DeskFavorite? Find(Guid serverId, string deskId) =>
        All().FirstOrDefault(favorite => favorite.ServerId == serverId && favorite.DeskId == deskId);

    /// <summary>Keeps a computer as a favourite (or renames the one that is kept already); an empty name becomes the formatted ID.</summary>
    public static DeskFavorite Save(Guid serverId, string deskId, string name)
    {
        AccessPolicy.EnsureConfigurationEditable();
        DeskServers.Require(serverId);
        var id = DeskApi.ParseId(deskId) ?? throw new BusinessException(T("Die Desk-ID hat neun Ziffern, zum Beispiel 123 456 789.", "The Desk ID has nine digits, for example 123 456 789."), nameof(DeskFavorite.DeskId));
        name = name.Trim();
        if (name.Length > MaxNameLength)
        {
            throw new BusinessException(F("Der Name ist zu lang (höchstens {0} Zeichen).", "The name is too long (at most {0} characters).", MaxNameLength), nameof(DeskFavorite.Name));
        }

        var saved = Find(serverId, id) is { } existing
            ? existing with { Name = name.Length > 0 ? name : existing.Name, UpdateDate = SyncLedger.NextStamp(existing.UpdateDate) }
            : new DeskFavorite { ServerId = serverId, DeskId = id, Name = name.Length > 0 ? name : DeskApi.FormatId(id), UpdateDate = SyncLedger.NextStamp(null) };
        SettingsService.UpdateServers(settings => settings with { Favorites = [.. settings.Favorites.Where(item => item.Id != saved.Id), saved] });
        CloudSyncService.Kick();
        return saved;
    }

    public static void Delete(Guid id)
    {
        AccessPolicy.EnsureConfigurationEditable();
        if (All().All(favorite => favorite.Id != id))
        {
            return;
        }

        SettingsService.UpdateServers(settings => DeskComputers.WithoutComputer(SyncLedger.WithTombstone(settings, SyncCollections.Favorites, id), id) with
        {
            Favorites = [.. settings.Favorites.Where(item => item.Id != id)],
        });
        CloudSyncService.Kick();
    }
}

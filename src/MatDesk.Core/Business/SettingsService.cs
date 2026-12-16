using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Core.Business;

/// <summary>
/// Reading and changing the settings of this computer. Every change is checked here (values, policy) before it is
/// saved; the UI only offers. <see cref="Changed"/> tells the app (theme, tray) what is new.
/// </summary>
public static class SettingsService
{
    /// <summary>Raised after every saved change (any thread).</summary>
    public static event EventHandler<AppSettings>? Changed;

    public static AppSettings Get() => SettingsStore.Read();

    /// <summary>
    /// Changes general settings (not the servers and favourites: <see cref="DeskServers"/>, <see cref="DeskFavorites"/>; not the cloud
    /// connection: <see cref="CloudSyncService"/>).
    /// </summary>
    public static AppSettings Update(Func<AppSettings, AppSettings> change)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var current = SettingsStore.Read();
        var next = change(current) with
        {
            Servers = current.Servers,
            DefaultServerId = current.DefaultServerId,
            Favorites = current.Favorites,
            Computers = current.Computers,
            Groups = current.Groups,
            CollapsedGroups = current.CollapsedGroups,
            ComputersSort = current.ComputersSort,
            ComputersOnlineFirst = current.ComputersOnlineFirst,
            Cloud = current.Cloud,
            Sync = current.Sync,
        };
        Validate(next);
        return Save(_ => next);
    }

    /// <summary>Things the app remembers by itself (window size, folded menu, first start): no configuration lock.</summary>
    public static AppSettings Remember(Func<AppSettings, AppSettings> change)
    {
        var current = SettingsStore.Read();
        var next = change(current);
        return Save(_ => current with
        {
            WindowWidth = Math.Clamp(next.WindowWidth, 720, 4000),
            WindowHeight = Math.Clamp(next.WindowHeight, 480, 3000),
            IsSidebarCollapsed = next.IsSidebarCollapsed,
            FirstStartDone = next.FirstStartDone,
            CollapsedGroups = next.CollapsedGroups,
            ComputersSort = next.ComputersSort == "recent" ? "recent" : "name",
            ComputersOnlineFirst = next.ComputersOnlineFirst,
            MonitorChoices = next.MonitorChoices,
            ComputersImported = next.ComputersImported,
        });
    }

    /// <summary>The servers, favourites and sync marks (only <see cref="DeskServers"/>, <see cref="DeskFavorites"/> and the sync, after their checks).</summary>
    internal static AppSettings UpdateServers(Func<AppSettings, AppSettings> change) => Save(change);

    /// <summary>What sharing this computer keeps (only <see cref="ShareThisPc"/> and <see cref="UnattendedAccess"/>, after their checks).</summary>
    internal static AppSettings UpdateShare(Func<AppSettings, AppSettings> change) =>
        Save(settings =>
        {
            var next = change(settings);
            return settings with { ShareThisPc = next.ShareThisPc, ShareServerId = next.ShareServerId, ShareAllowed = next.ShareAllowed, ShareInvite = next.ShareInvite, Unattended = next.Unattended };
        });

    /// <summary>The cloud part (only <see cref="CloudSyncService"/>).</summary>
    internal static AppSettings UpdateCloud(Func<CloudSettings, CloudSettings> change) =>
        Save(settings => settings with { Cloud = change(settings.Cloud) });

    private static AppSettings Save(Func<AppSettings, AppSettings> change)
    {
        var saved = SettingsStore.Update(change);
        Changed?.Invoke(null, saved);
        return saved;
    }

    private static void Validate(AppSettings settings)
    {
        if (!Enum.IsDefined(settings.Theme) || !Enum.IsDefined(settings.OpenSessionIn))
        {
            throw new BusinessException(T("Diese Auswahl gibt es nicht.", "This choice doesn’t exist."));
        }
    }
}

using System.Text.Json;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Core.Business;

/// <summary>What a server answered last about its saved computers (step 14 A), as kept on this computer: the address it came from, when, the list, and whether it takes "all monitors" as a computer's monitor.</summary>
public sealed record ServerComputerList(string ServerUrl, DateTimeOffset Fetched, DeskComputerList List, bool AllMonitors = false);

/// <summary>
/// Step 14 A (docs/thixdesk-plan.md, "Abgleich Browser ↔ Desktop-App (entschieden)"): for every server account whose server lists the feature <c>computers</c>, "Meine Computer"
/// is ONE list on the server per account - the same one the browser shows (computers with their own settings, groups, named profiles). This class keeps what the server answered
/// last (a file per account under <see cref="AppPaths.ComputersDirectory"/>, so the list shows while the server cannot be reached), reads it again (<see cref="RefreshAsync"/>),
/// takes this computer's earlier MatCloud entries of that server over ONCE (<see cref="ImportOf"/>, remembered in <see cref="AppSettings.ComputersImported"/>), and makes every change
/// on the server first (<see cref="DeskComputerClient"/>) - only what the server took is kept here. For a server without <c>computers</c> nothing of this is used: its computers stay
/// the MatCloud favourites (<see cref="DeskFavorites"/>, <see cref="DeskComputers"/>). Never a password or a token in any of it.
/// </summary>
public static class DeskComputerBooks
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, ServerComputerList?> Memory = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A list changed here (read again, or changed by this app). Raised on any thread.</summary>
    public static event Action? Changed;

    // ---- what is known ----

    /// <summary>What the server of this account answered last; null when it keeps no list (no <c>computers</c>, never read, or the account has another address now).</summary>
    public static ServerComputerList? Cached(Guid accountId)
    {
        if (DeskServers.Find(accountId) is not { } account)
        {
            return null;
        }

        var path = FileOf(accountId);
        ServerComputerList? cached;
        lock (Gate)
        {
            if (!Memory.TryGetValue(path, out cached))
            {
                cached = Load(path);
                Memory[path] = cached;
            }
        }

        return cached is not null && SameServer(cached.ServerUrl, account.ServerUrl) ? cached : null;
    }

    /// <summary>The list of the account (from the last answer); null: the account's computers are the MatCloud favourites.</summary>
    public static DeskComputerList? Of(Guid accountId) => Cached(accountId)?.List;

    /// <summary>The account keeps its computers on its server (it listed <c>computers</c> and its list was read at least once).</summary>
    public static bool KeepsList(Guid accountId) => Of(accountId) is not null;

    /// <summary>The account's server takes <see cref="ScreenFrames.AllMonitors"/> as the monitor of a saved computer or a profile (an older one refuses the whole entry).</summary>
    public static bool TakesAllMonitors(Guid accountId) => Cached(accountId)?.AllMonitors == true;

    /// <summary>The saved computer of this Desk-ID in the account's list.</summary>
    public static DeskSavedComputer? Find(Guid accountId, string deskId) => Of(accountId)?.Computers.FirstOrDefault(computer => computer.DeskId == deskId);

    /// <summary>The profiles of the account, by name.</summary>
    public static IReadOnlyList<DeskProfile> Profiles(Guid accountId) =>
        [.. (Of(accountId)?.Profiles ?? []).OrderBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(profile => profile.Id)];

    /// <summary>
    /// What counts when a session with this computer opens: its own settings over its profile (else its group's), the default profile - <see cref="DeskComputerList.Effective"/>; a computer
    /// that is not saved gets the default profile. Null: the account keeps no list (the app's own settings count, as before).
    /// </summary>
    public static DeskConnectionSettings? EffectiveFor(Guid accountId, string deskId)
    {
        if (Of(accountId) is not { } list)
        {
            return null;
        }

        return list.Computers.FirstOrDefault(computer => computer.DeskId == deskId) is { } saved
            ? list.Effective(saved)
            : list.Profiles.FirstOrDefault(profile => profile.IsDefault)?.Settings;
    }

    /// <summary>What a computer gets from below its own settings (its profile or its group's, the default profile): the "wie Profil (…)" of the dialog.</summary>
    public static DeskConnectionSettings BelowOwn(Guid accountId, DeskSavedComputer computer, Guid? profileId)
    {
        var list = Of(accountId) ?? new DeskComputerList([], [], []);
        return list.Effective(computer with { Settings = null, ProfileId = profileId });
    }

    /// <summary>What a profile gets from below (the default profile, unless it is the default itself).</summary>
    public static DeskConnectionSettings BelowProfile(Guid accountId, DeskProfile? profile) =>
        profile?.IsDefault == true ? DeskConnectionSettings.Empty : Of(accountId)?.Profiles.FirstOrDefault(item => item.IsDefault && item.Id != profile?.Id)?.Settings ?? DeskConnectionSettings.Empty;

    // ---- reading ----

    /// <summary>
    /// Reads the list of the account again (the server lists <c>computers</c>; the caller asked <c>/info</c>). The first time for an account this computer's MatCloud entries of that
    /// server go up once (<c>POST …/computers/import</c>: name, group, note, mode, the monitor chosen here; an entry the server has already wins), and that it is done is remembered
    /// here. A failure throws (a <see cref="BusinessException"/> in words) and leaves the last list as it was.
    /// </summary>
    public static async Task<DeskComputerList> RefreshAsync(DeskServerAccount account, CancellationToken cancellationToken = default, bool? allMonitors = null)
    {
        var takesAll = allMonitors ?? TakesAllMonitors(account.Id);
        DeskComputerList list;
        if (!SettingsService.Get().ComputersImported.Contains(account.Id))
        {
            var import = ImportOf(SettingsService.Get(), account.Id, takesAll);
            list = import.Computers.Count == 0 && import.Groups.Count == 0
                ? await DeskComputerClient.ListAsync(account.Id, cancellationToken)
                : await DeskComputerClient.ImportAsync(account.Id, import, cancellationToken);
            SettingsService.Remember(settings => settings with { ComputersImported = [.. settings.ComputersImported.Where(id => id != account.Id), account.Id] });
            Log.Info($"Saved computers: {import.Computers.Count} computers and {import.Groups.Count} groups of MatCloud taken over to {account.ServerUrl} (once).");
        }
        else
        {
            list = await DeskComputerClient.ListAsync(account.Id, cancellationToken);
        }

        Store(account, list, takesAll);
        return list;
    }

    /// <summary>
    /// What a server said about itself decides where its computers live: it lists <c>computers</c> -> its list is read (a problem comes back in words, the last list stays);
    /// it answered without -> the list kept here goes (an older server again: the MatCloud favourites count); it did not answer (null) -> nothing changes.
    /// </summary>
    public static async Task<string?> UpdateAsync(DeskServerAccount account, DeskInfo? info, CancellationToken cancellationToken = default)
    {
        if (info is null)
        {
            return null;
        }

        if (!DeskServers.Carries(info, DeskApi.FeatureComputers))
        {
            Forget(account.Id);
            return null;
        }

        try
        {
            await RefreshAsync(account, cancellationToken, DeskServers.Carries(info, DeskApi.FeatureAllMonitors));
            return null;
        }
        catch (BusinessException exception)
        {
            return exception.Message;
        }
    }

    /// <summary>Asks every signed-in server and reads the lists of those that keep one (the settings page of the profiles).</summary>
    public static async Task<IReadOnlyDictionary<Guid, string>> RefreshAllAsync(CancellationToken cancellationToken = default)
    {
        var problems = new Dictionary<Guid, string>();
        foreach (var account in DeskServers.Accounts().Where(account => account.IsSignedIn))
        {
            DeskInfo? info;
            try
            {
                info = await DeskServers.InfoAsync(account, cancellationToken);
            }
            catch (Exception exception) when (exception is BusinessException or HttpRequestException)
            {
                info = null;
            }

            if (await UpdateAsync(account, info, cancellationToken) is { } problem)
            {
                problems[account.Id] = problem;
            }
        }

        return problems;
    }

    /// <summary>The entries this computer had in MatCloud for the server of this account (favourites with their extension and the monitor chosen here) and their groups - what goes up once.</summary>
    public static DeskComputerImport ImportOf(AppSettings settings, Guid accountId, bool allMonitors = false)
    {
        var groups = new HashSet<Guid>();
        var computers = new List<DeskSavedComputer>();
        foreach (var favorite in settings.Favorites.Where(favorite => favorite.ServerId == accountId))
        {
            var extension = settings.Computers.FirstOrDefault(computer => computer.Id == favorite.Id);
            var group = extension?.GroupId is { } id && settings.Groups.Any(item => item.Id == id) ? id : (Guid?)null;
            if (group is { } known)
            {
                groups.Add(known);
            }

            var monitor = settings.MonitorChoices.FirstOrDefault(choice => choice.ServerId == accountId && choice.DeskId == favorite.DeskId)?.Monitor;
            var mode = extension?.ShownMode;
            monitor = monitor is >= 0 and <= 32 || (allMonitors && monitor == ScreenFrames.AllMonitors) ? monitor : null;
            var own = mode is null && monitor is null ? null : new DeskConnectionSettings { Mode = mode, Monitor = monitor };
            var name = favorite.Name.Trim().Length > 0 ? favorite.Name.Trim() : DeskApi.FormatId(favorite.DeskId);
            computers.Add(new DeskSavedComputer(favorite.Id, favorite.DeskId, name, group, extension?.ShownNote, null, own, extension?.LastConnected));
        }

        var taken = settings.Groups.Where(group => groups.Contains(group.Id)).Select(group => new DeskComputerGroup(group.Id, group.Shown, group.Order)).ToList();
        return new DeskComputerImport(computers, taken);
    }

    // ---- changing (the server first; what it took is kept here) ----

    /// <summary>Makes or replaces a computer of the account's list.</summary>
    public static async Task<DeskSavedComputer> SaveComputerAsync(Guid accountId, DeskSavedComputer computer, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureConfigurationEditable();
        CheckName(computer.Name);
        if (computer.Note is { Length: > DeskComputerLimits.MaxNote })
        {
            throw new BusinessException(F("Die Notiz ist zu lang (höchstens {0} Zeichen).", "The note is too long (at most {0} characters).", DeskComputerLimits.MaxNote), nameof(DeskSavedComputer.Note));
        }

        CheckSettings(computer.Settings);
        var saved = await WriteAsync(accountId, () => DeskComputerClient.PutComputerAsync(accountId, computer, cancellationToken));
        Change(accountId, list => list with { Computers = [.. list.Computers.Where(item => item.Id != saved.Id), saved] });
        return saved;
    }

    /// <summary>Takes a computer out of the account's list.</summary>
    public static async Task DeleteComputerAsync(Guid accountId, Guid id, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureConfigurationEditable();
        await WriteAsync(accountId, async () =>
        {
            await DeskComputerClient.DeleteComputerAsync(accountId, id, cancellationToken);
            return true;
        });
        Change(accountId, list => list with { Computers = [.. list.Computers.Where(item => item.Id != id)] });
    }

    /// <summary>
    /// A session with this computer opened: "zuletzt verbunden" on the server (only for a saved one). Never throws and asks nothing: a server that cannot be reached
    /// misses one time.
    /// </summary>
    public static async Task TouchAsync(Guid accountId, string deskId)
    {
        if (Find(accountId, deskId) is not { } saved)
        {
            return;
        }

        try
        {
            var touched = await DeskComputerClient.PutComputerAsync(accountId, saved with { LastConnected = AppClock.UtcNow });
            Change(accountId, list => list with { Computers = [.. list.Computers.Where(item => item.Id != touched.Id), touched] });
        }
        catch (BusinessException exception)
        {
            Log.Info($"Saved computers: last connection of {deskId} not written ({exception.Message}).");
        }
    }

    /// <summary>Makes or replaces a group (name 1–60).</summary>
    public static async Task<DeskComputerGroup> SaveGroupAsync(Guid accountId, DeskComputerGroup group, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureConfigurationEditable();
        CheckName(group.Name);
        var saved = await WriteAsync(accountId, () => DeskComputerClient.PutGroupAsync(accountId, group with { Name = group.Name.Trim() }, cancellationToken));
        Change(accountId, list => list with { Groups = [.. list.Groups.Where(item => item.Id != saved.Id), saved] });
        return saved;
    }

    /// <summary>Takes a group away; its computers stand under "Ohne Gruppe".</summary>
    public static async Task DeleteGroupAsync(Guid accountId, Guid id, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureConfigurationEditable();
        await WriteAsync(accountId, async () =>
        {
            await DeskComputerClient.DeleteGroupAsync(accountId, id, cancellationToken);
            return true;
        });
        Change(accountId, list => list with
        {
            Groups = [.. list.Groups.Where(item => item.Id != id)],
            Computers = [.. list.Computers.Select(computer => computer.GroupId == id ? computer with { GroupId = null } : computer)],
        });
    }

    /// <summary>Moves a group one place up (-1) or down (+1) among the account's groups; only the groups whose place changes are written.</summary>
    public static async Task MoveGroupAsync(Guid accountId, Guid id, int direction, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var groups = (Of(accountId)?.Groups ?? []).OrderBy(group => group.Order).ThenBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var index = groups.FindIndex(group => group.Id == id);
        var other = index + Math.Sign(direction);
        if (index < 0 || other < 0 || other >= groups.Count)
        {
            return;
        }

        (groups[index], groups[other]) = (groups[other], groups[index]);
        for (var place = 0; place < groups.Count; place++)
        {
            var order = (place + 1) * DeskComputers.OrderStep;
            if (groups[place].Order != order)
            {
                await SaveGroupAsync(accountId, groups[place] with { Order = order }, cancellationToken);
            }
        }
    }

    /// <summary>Makes or replaces a profile (name 1–60, valid settings). A profile that is the default takes that from the one that was.</summary>
    public static async Task<DeskProfile> SaveProfileAsync(Guid accountId, DeskProfile profile, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureConfigurationEditable();
        CheckName(profile.Name);
        CheckSettings(profile.Settings);
        var list = Of(accountId);
        if (list?.Profiles.Any(item => item.Id != profile.Id && string.Equals(item.Name.Trim(), profile.Name.Trim(), StringComparison.CurrentCultureIgnoreCase)) == true)
        {
            throw new BusinessException(T("Ein Profil mit diesem Namen gibt es schon.", "A profile with this name already exists."), nameof(DeskProfile.Name));
        }

        var saved = await WriteAsync(accountId, () => DeskComputerClient.PutProfileAsync(accountId, profile with { Name = profile.Name.Trim() }, cancellationToken));
        Change(accountId, current => current with
        {
            Profiles = [.. current.Profiles.Where(item => item.Id != saved.Id).Select(item => saved.IsDefault && item.IsDefault ? item with { IsDefault = false } : item), saved],
        });
        return saved;
    }

    /// <summary>Takes a profile away: computers and groups with it fall back to the default.</summary>
    public static async Task DeleteProfileAsync(Guid accountId, Guid id, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureConfigurationEditable();
        await WriteAsync(accountId, async () =>
        {
            await DeskComputerClient.DeleteProfileAsync(accountId, id, cancellationToken);
            return true;
        });
        Change(accountId, list => new DeskComputerList(
            [.. list.Computers.Select(computer => computer.ProfileId == id ? computer with { ProfileId = null } : computer)],
            [.. list.Groups.Select(group => group.ProfileId == id ? group with { ProfileId = null } : group)],
            [.. list.Profiles.Where(profile => profile.Id != id)]));
    }

    /// <summary>Makes a profile the default (null: none is the default any more - the app's own settings count below the computers).</summary>
    public static async Task SetDefaultProfileAsync(Guid accountId, Guid? id, CancellationToken cancellationToken = default)
    {
        var profiles = Of(accountId)?.Profiles ?? [];
        if (id is { } chosen)
        {
            var profile = profiles.FirstOrDefault(item => item.Id == chosen) ?? throw new BusinessException(T("Dieses Profil gibt es nicht (mehr).", "This profile doesn’t exist (any more)."));
            if (!profile.IsDefault)
            {
                await SaveProfileAsync(accountId, profile with { IsDefault = true }, cancellationToken);
            }

            return;
        }

        foreach (var current in profiles.Where(item => item.IsDefault).ToList())
        {
            await SaveProfileAsync(accountId, current with { IsDefault = false }, cancellationToken);
        }
    }

    /// <summary>The account is gone (or its server keeps no list any more): what was kept of it goes.</summary>
    public static void Forget(Guid accountId)
    {
        var path = FileOf(accountId);
        bool had;
        lock (Gate)
        {
            had = Memory.TryGetValue(path, out var known) ? known is not null : File.Exists(path);
            Memory[path] = null;
            try
            {
                File.Delete(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.Warning($"Saved computers: {path} could not be removed ({exception.Message}).");
            }
        }

        if (had)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>Tests: what was read from the files is read again (as at a new start).</summary>
    internal static void ForgetMemoryForTests()
    {
        lock (Gate)
        {
            Memory.Clear();
        }
    }

    // ---- inside ----

    private static async Task<T> WriteAsync<T>(Guid accountId, Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (DeskListRefusedException exception) when (exception.ListIsStale && DeskServers.Find(accountId) is { } account)
        {
            // the list here is older than the server's: read again, so that what the person sees next is what is there
            _ = RefreshQuietlyAsync(account);
            throw;
        }
    }

    private static async Task RefreshQuietlyAsync(DeskServerAccount account)
    {
        try
        {
            await RefreshAsync(account);
        }
        catch (BusinessException exception)
        {
            Log.Info($"Saved computers of {account.ServerUrl} not read again: {exception.Message}");
        }
    }

    private static void CheckName(string? name)
    {
        var trimmed = name?.Trim() ?? "";
        if (trimmed.Length == 0)
        {
            throw new BusinessException(T("Bitte einen Namen angeben.", "Please enter a name."), "Name");
        }

        if (trimmed.Length > DeskComputerLimits.MaxName)
        {
            throw new BusinessException(F("Der Name ist zu lang (höchstens {0} Zeichen).", "The name is too long (at most {0} characters).", DeskComputerLimits.MaxName), "Name");
        }
    }

    private static void CheckSettings(DeskConnectionSettings? settings)
    {
        if (settings?.Problem() is { } problem)
        {
            throw new BusinessException(F("Diese Einstellung gibt es nicht ({0}).", "This setting doesn’t exist ({0}).", problem), "Settings");
        }
    }

    private static void Change(Guid accountId, Func<DeskComputerList, DeskComputerList> change)
    {
        if (DeskServers.Find(accountId) is not { } account)
        {
            return;
        }

        lock (Gate)
        {
            if (Cached(accountId) is not { } cached)
            {
                return;
            }

            Write(FileOf(accountId), cached with { List = change(cached.List) });
        }

        Changed?.Invoke();
    }

    private static void Store(DeskServerAccount account, DeskComputerList list, bool allMonitors)
    {
        lock (Gate)
        {
            Write(FileOf(account.Id), new ServerComputerList(account.ServerUrl, AppClock.UtcNow, list, allMonitors));
        }

        Changed?.Invoke();
    }

    private static void Write(string path, ServerComputerList entry)
    {
        Memory[path] = entry;
        try
        {
            AtomicFile.Write(path, JsonSerializer.Serialize(entry, DeskApi.Json));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // kept in memory for this run; the next start reads the server again
            Log.Warning($"Saved computers: {path} could not be written ({exception.Message}).");
        }
    }

    private static ServerComputerList? Load(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var entry = JsonSerializer.Deserialize<ServerComputerList>(File.ReadAllText(path), DeskApi.Json);
            return entry is null ? null : entry with { List = new DeskComputerList(entry.List?.Computers ?? [], entry.List?.Groups ?? [], entry.List?.Profiles ?? []) };
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Log.Warning($"Saved computers: {path} could not be read ({exception.Message}); the server is asked again.");
            return null;
        }
    }

    private static string FileOf(Guid accountId) => Path.Combine(AppPaths.ComputersDirectory, accountId.ToString("N") + ".json");

    private static bool SameServer(string a, string b) => string.Equals(a.TrimEnd('/'), b.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
}

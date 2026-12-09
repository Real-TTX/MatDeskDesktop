using Mat.Remote.Contracts.Desk;
using ThixDesk.Core.Infrastructure;
using ThixDesk.Core.Models;

namespace ThixDesk.Core.Business;

/// <summary>Where an entry of "Meine Computer" comes from.</summary>
public enum ComputerSource
{
    /// <summary>Only remembered (a favourite): the server did not say anything about it.</summary>
    Favorite = 0,

    /// <summary>A device of the signed-in account on that server (<c>GET /app/api/desk/devices</c>): online or not, removable.</summary>
    OwnDevice = 1,

    /// <summary>A device that the server offers this account but does not list among its own (<c>GET /app/api/desk/sessions</c> with <c>kind: device</c>): a group device, or one an administrator assigned to the account. Listed only while it is online, not removable from here - said neutrally ("über den Server erreichbar"), because the server does not tell which of them it is.</summary>
    SharedDevice = 2,

    /// <summary>A waiting QuickDesk host of this account's invitations that is remembered as a favourite.</summary>
    QuickHost = 3,
}

/// <summary>One computer in "Meine Computer": the state the server gave (a device: name, system, online, last seen) plus what the favourite says (own name, group, note, mode, last connected).</summary>
public sealed record MyComputer
{
    public Guid ServerId { get; init; }

    public string ServerName { get; init; } = "";

    public string ServerUrl { get; init; } = "";

    /// <summary>Nine digits.</summary>
    public string DeskId { get; init; } = "";

    /// <summary>The favourite this is kept as; null: not remembered (a device the person has not saved).</summary>
    public Guid? FavoriteId { get; init; }

    /// <summary>The name shown: the favourite's own name, else the device's, else the formatted ID.</summary>
    public string Name { get; init; } = "";

    /// <summary>The name the server knows (device or host name), empty when it said nothing.</summary>
    public string ServerSideName { get; init; } = "";

    /// <summary>"windows", "macos" or empty.</summary>
    public string Os { get; init; } = "";

    /// <summary>True online, false offline, null unknown (nothing from the server: not signed in, not reachable, or not a device it lists).</summary>
    public bool? Online { get; init; }

    public DateTimeOffset? LastSeen { get; init; }

    public ComputerSource Source { get; init; }

    /// <summary>"thixdesk", "quickdesk" or empty (<see cref="DeviceOrigins"/>) - how the device came to be.</summary>
    public string Origin { get; init; } = "";

    /// <summary>For a device made by a supporter through QuickDesk: the supporter's shown name.</summary>
    public string? Supporter { get; init; }

    public bool Busy { get; init; }

    public string? ActiveMode { get; init; }

    /// <summary>The host can be asked for "Nur ansehen" (a device always; an old host program not).</summary>
    public bool ViewMode { get; init; } = true;

    public Guid? GroupId { get; init; }

    public string? Note { get; init; }

    /// <summary>"control", "view" or null.</summary>
    public string? Mode { get; init; }

    public DateTimeOffset? LastConnected { get; init; }

    public bool IsRemembered => FavoriteId is not null;

    /// <summary>A device of the account: "Gerät entfernen" is offered (the server decides whether it may).</summary>
    public bool CanRemoveDevice => Source == ComputerSource.OwnDevice;

    public string FormattedId => DeskApi.FormatId(DeskId);

    /// <summary>"Windows", "macOS" or what the server said.</summary>
    public string OsName => Os switch { "windows" => "Windows", "macos" => "macOS", _ => Os };
}

/// <summary>What one server said (or why it said nothing) when "Meine Computer" was loaded.</summary>
public sealed record ServerComputers(DeskServerAccount Account, IReadOnlyList<DeviceEntry>? Devices, IReadOnlyList<DeskSessionEntry>? Sessions, string? Problem);

/// <summary>The list as loaded: the computers, the waiting QuickDesk hosts of each server, and what was wrong with a server.</summary>
public sealed record MyComputersView(IReadOnlyList<MyComputer> Computers, IReadOnlyList<(DeskServerAccount Account, DeskSessionEntry Entry)> Waiting, IReadOnlyDictionary<Guid, string> Problems);

/// <summary>A group with its computers as the page shows them; <see cref="Group"/> null = "Ohne Gruppe".</summary>
public sealed record ComputerSection(DeskGroup? Group, IReadOnlyList<MyComputer> Computers, bool Collapsed);

/// <summary>
/// "Meine Computer" (docs/thixdesk-plan.md, step 11 C): one list out of the devices of every signed-in server account (<c>GET devices</c>: name, fixed ID, system, online, last seen), the devices of other accounts this
/// one may use (<c>GET sessions</c>, <c>kind: device</c>, only while online) and the remembered computers (favourites with group, note, mode, last connected), merged by (server address, Desk-ID). A server that cannot be
/// asked leaves its favourites as "unknown". Also what is done with an entry: remember, rename, group, note, mode, remove a device. Nothing here keeps a password or a token.
/// </summary>
public static class MyComputers
{
    /// <summary>The list may have changed on a server (a device was set up by an offer of permanent access, one removed): the page loads it again. Raised on any thread.</summary>
    public static event Action? Changed;

    public static void NotifyChanged() => Changed?.Invoke();

    /// <summary>Asks every signed-in server (devices and sessions) and merges with the favourites. A server that does not answer is a problem, not an error.</summary>
    public static async Task<MyComputersView> LoadAsync(CancellationToken cancellationToken = default) =>
        Merge(SettingsService.Get(), await AskAllAsync(cancellationToken));

    /// <summary>What every signed-in server says (the network part of <see cref="LoadAsync"/>); <see cref="Merge"/> puts it together with the favourites again whenever those change.</summary>
    public static async Task<IReadOnlyList<ServerComputers>> AskAllAsync(CancellationToken cancellationToken = default)
    {
        var accounts = DeskServers.Accounts().Where(account => account.IsSignedIn).ToList();
        return await Task.WhenAll(accounts.Select(account => AskAsync(account, cancellationToken)));
    }

    private static async Task<ServerComputers> AskAsync(DeskServerAccount account, CancellationToken cancellationToken)
    {
        // devices first, then the sessions: a server that does not take devices says "not supported" there and still answers the sessions
        IReadOnlyList<DeviceEntry>? devices = null;
        IReadOnlyList<DeskSessionEntry>? sessions = null;
        string? problem = null;
        var info = await TryInfoAsync(account, cancellationToken);
        if (info is null || DeskServers.Carries(info, DeskApi.FeatureUnattended))
        {
            try
            {
                devices = await DeskClient.DevicesAsync(account.Id, cancellationToken);
            }
            catch (BusinessException exception)
            {
                problem = exception.Message;
            }
        }

        try
        {
            sessions = await DeskClient.SessionsAsync(account.Id, cancellationToken);
        }
        catch (BusinessException exception)
        {
            problem ??= exception.Message;
        }

        return new ServerComputers(account, devices, sessions, devices is null && sessions is null ? problem : null);
    }

    private static async Task<DeskInfo?> TryInfoAsync(DeskServerAccount account, CancellationToken cancellationToken)
    {
        try
        {
            return await DeskServers.InfoAsync(account, cancellationToken);
        }
        catch (Exception exception) when (exception is BusinessException or HttpRequestException)
        {
            return null;
        }
    }

    /// <summary>The merge (tests call it with made-up answers): key = (server address, Desk-ID).</summary>
    public static MyComputersView Merge(AppSettings settings, IReadOnlyList<ServerComputers> answers)
    {
        var rows = new Dictionary<(string, string), MyComputer>();
        var problems = new Dictionary<Guid, string>();
        var waiting = new List<(DeskServerAccount, DeskSessionEntry)>();
        foreach (var answer in answers)
        {
            var account = answer.Account;
            if (answer.Problem is { } problem)
            {
                problems[account.Id] = problem;
            }

            foreach (var device in answer.Devices ?? [])
            {
                var row = Base(account, device.DeskId) with
                {
                    ServerSideName = device.Name,
                    Os = device.Os,
                    Online = device.Online,
                    LastSeen = device.Online ? AppClock.UtcNow : device.LastSeen,
                    Source = ComputerSource.OwnDevice,
                    Origin = device.Origin ?? "",
                    Supporter = device.Supporter,
                };
                rows[KeyOf(account, device.DeskId)] = row;
            }

            foreach (var entry in answer.Sessions ?? [])
            {
                var key = KeyOf(account, entry.DeskId);
                if (entry.Kind == "device")
                {
                    // an own device is listed in both; the devices list knows more about it
                    var known = rows.GetValueOrDefault(key);
                    rows[key] = (known ?? Base(account, entry.DeskId) with { Source = ComputerSource.SharedDevice, ServerSideName = entry.Name, Os = entry.Os }) with
                    {
                        Online = true,
                        LastSeen = AppClock.UtcNow,
                        Busy = entry.Busy,
                        ActiveMode = entry.ActiveMode,
                        ViewMode = entry.ViewMode,
                    };
                }
                else
                {
                    waiting.Add((account, entry));
                }
            }
        }

        // the favourites: they complete what the server said, and stand alone when it said nothing
        foreach (var favorite in settings.Favorites)
        {
            var account = settings.Servers.FirstOrDefault(server => server.Id == favorite.ServerId);
            if (account is null)
            {
                continue;
            }

            var key = KeyOf(account, favorite.DeskId);
            var extension = settings.Computers.FirstOrDefault(computer => computer.Id == favorite.Id);
            var group = extension?.GroupId is { } id && settings.Groups.Any(item => item.Id == id) ? id : (Guid?)null;
            if (!rows.TryGetValue(key, out var row))
            {
                // a QuickDesk host that waits for this account counts as online too
                var host = waiting.FirstOrDefault(item => item.Item1.Id == account.Id && item.Item2.DeskId == favorite.DeskId).Item2;
                row = Base(account, favorite.DeskId) with
                {
                    Source = host is null ? ComputerSource.Favorite : ComputerSource.QuickHost,
                    Online = host is null ? null : true,
                    LastSeen = host is null ? null : AppClock.UtcNow,
                    Os = host?.Os ?? "",
                    ServerSideName = host?.Name ?? "",
                    Busy = host?.Busy ?? false,
                    ActiveMode = host?.ActiveMode,
                    ViewMode = host?.ViewMode ?? true,
                };
            }

            rows[key] = row with
            {
                FavoriteId = favorite.Id,
                Name = favorite.Name.Length > 0 ? favorite.Name : row.ServerSideName.Length > 0 ? row.ServerSideName : DeskApi.FormatId(favorite.DeskId),
                GroupId = group,
                Note = extension?.ShownNote,
                Mode = extension?.ShownMode,
                LastConnected = extension?.LastConnected,
            };
        }

        var list = rows.Values.Select(row => row.Name.Length > 0 ? row : row with { Name = row.ServerSideName.Length > 0 ? row.ServerSideName : DeskApi.FormatId(row.DeskId) }).ToList();
        return new MyComputersView(list, waiting, problems);
    }

    private static MyComputer Base(DeskServerAccount account, string deskId) => new()
    {
        ServerId = account.Id,
        ServerName = account.Name,
        ServerUrl = account.ServerUrl,
        DeskId = deskId,
        Source = ComputerSource.Favorite,
    };

    private static (string, string) KeyOf(DeskServerAccount account, string deskId) => (account.ServerUrl.TrimEnd('/').ToLowerInvariant(), deskId);

    // ---- search, order, groups ----

    /// <summary>
    /// The page's sections: the groups in their order (a group without a match for the search is left out), "Ohne Gruppe" last. The search looks at name, ID (with or without spaces), note, group and server name;
    /// the order is by name or by "zuletzt verbunden", the online ones first when asked.
    /// </summary>
    public static IReadOnlyList<ComputerSection> Sections(AppSettings settings, IReadOnlyList<MyComputer> computers, string? search = null, string? sort = null, bool? onlineFirst = null)
    {
        sort ??= settings.ComputersSort;
        onlineFirst ??= settings.ComputersOnlineFirst;
        var groups = settings.Groups.OrderBy(group => group.Order).ThenBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(group => group.Id).ToList();
        var sections = new List<ComputerSection>();
        var query = search?.Trim() ?? "";
        foreach (var group in groups)
        {
            var inside = Order(computers.Where(computer => computer.GroupId == group.Id && Matches(computer, group, query)), sort, onlineFirst.Value);
            // while searching only the groups with a result stand there; without a search an empty group does too (it can be filled)
            if (query.Length == 0 || inside.Count > 0)
            {
                sections.Add(new ComputerSection(group, inside, settings.CollapsedGroups.Contains(group.Id) && query.Length == 0));
            }
        }

        var loose = Order(computers.Where(computer => computer.GroupId is null && Matches(computer, null, query)), sort, onlineFirst.Value);
        if (loose.Count > 0)
        {
            sections.Add(new ComputerSection(null, loose, false));
        }

        return sections;
    }

    private static IReadOnlyList<MyComputer> Order(IEnumerable<MyComputer> computers, string sort, bool onlineFirst)
    {
        IOrderedEnumerable<MyComputer> ordered = onlineFirst
            ? computers.OrderBy(computer => computer.Online == true ? 0 : 1)
            : computers.OrderBy(_ => 0);
        ordered = sort == "recent"
            ? ordered.ThenByDescending(computer => computer.LastConnected ?? DateTimeOffset.MinValue)
            : ordered.ThenBy(_ => 0);
        return [.. ordered.ThenBy(computer => computer.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(computer => computer.DeskId, StringComparer.Ordinal)];
    }

    private static bool Matches(MyComputer computer, DeskGroup? group, string query)
    {
        if (query.Length == 0)
        {
            return true;
        }

        var digits = new string(query.Where(char.IsAsciiDigit).ToArray());
        bool Has(string? text) => text?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true;
        return Has(computer.Name) || Has(computer.ServerSideName) || Has(computer.Note) || Has(computer.ServerName) || Has(group?.Shown)
            || computer.DeskId.Contains(query, StringComparison.Ordinal) || (digits.Length >= 3 && digits.Length == query.Count(c => !char.IsWhiteSpace(c) && c != '-') && computer.DeskId.Contains(digits, StringComparison.Ordinal));
    }

    /// <summary>How a computer's last sighting reads: "jetzt" while online, else "zuletzt gesehen <when>", empty when unknown.</summary>
    public static string SeenText(MyComputer computer, Func<DateTimeOffset, string> when) =>
        computer.Online == true ? "online" : computer.LastSeen is { } seen ? $"offline, zuletzt gesehen {when(seen)}" : computer.Online == false ? "offline" : "Status unbekannt";

    // ---- what is done with an entry ----

    /// <summary>Remembers the computer (creates the favourite) unless it is; the name defaults to the one the server knows.</summary>
    public static DeskFavorite Remember(MyComputer computer, string? name = null)
    {
        if (computer.FavoriteId is { } id && DeskFavorites.All().FirstOrDefault(favorite => favorite.Id == id) is { } known)
        {
            return name is { Length: > 0 } ? DeskFavorites.Save(known.ServerId, known.DeskId, name) : known;
        }

        return DeskFavorites.Save(computer.ServerId, computer.DeskId, string.IsNullOrWhiteSpace(name) ? computer.ServerSideName : name);
    }

    /// <summary>Remembers a computer by its server and Desk-ID (the bar "Diesen Computer merken?").</summary>
    public static DeskFavorite Remember(Guid serverId, string deskId, string? name) => DeskFavorites.Save(serverId, deskId, name ?? "");

    public static void Forget(MyComputer computer)
    {
        if (computer.FavoriteId is { } id)
        {
            DeskFavorites.Delete(id);
        }
    }

    /// <summary>The own name of a computer (a computer that is not remembered is remembered by it).</summary>
    public static void Rename(MyComputer computer, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new BusinessException("Bitte einen Namen angeben.", nameof(DeskFavorite.Name));
        }

        DeskFavorites.Save(computer.ServerId, computer.DeskId, name);
    }

    /// <summary>Puts a computer into a group (null: "Ohne Gruppe"); it is remembered by this when it was not.</summary>
    public static void MoveToGroup(MyComputer computer, Guid? groupId) => DeskComputers.SetGroup(Remember(computer).Id, groupId);

    public static void SetNote(MyComputer computer, string? note) => DeskComputers.SetNote(Remember(computer).Id, note);

    public static void SetMode(MyComputer computer, string? mode) => DeskComputers.SetMode(Remember(computer).Id, mode);

    /// <summary>
    /// "Gerät entfernen": the device is taken away on the server (its agent removes itself when it is connected - the server tells it), and it is no longer remembered. Only an own device;
    /// a refusal of the server (403 for a device of somebody else) is said in words.
    /// </summary>
    public static async Task RemoveDeviceAsync(MyComputer computer, CancellationToken cancellationToken = default)
    {
        if (!computer.CanRemoveDevice)
        {
            throw new BusinessException("Dieses Gerät gehört nicht zu deinem Konto – es lässt sich von hier aus nicht entfernen.");
        }

        if (UnattendedAccess.Current is { } own && own.ServerId == computer.ServerId && own.DeskId == computer.DeskId)
        {
            throw new BusinessException("Das ist der unbeaufsichtigte Zugriff dieses PCs – er wird links unter „Zugriff auf diesen PC erlauben“ ausgeschaltet.");
        }

        await DeskClient.RemoveDeviceAsync(computer.ServerId, computer.DeskId, cancellationToken);
        Forget(computer);
        Log.Info($"Device {computer.DeskId} removed on {computer.ServerUrl}.");
    }

    /// <summary>A session with this computer opened: "zuletzt verbunden" (only for a remembered one).</summary>
    public static void NoteConnected(Guid serverId, string deskId)
    {
        if (DeskFavorites.Find(serverId, deskId) is { } favorite)
        {
            DeskComputers.Touch(favorite.Id);
        }
    }
}

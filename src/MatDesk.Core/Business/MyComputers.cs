using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Core.Business;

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

    /// <summary>"windows", "macos", "linux", "ios", "android" (what the server said) or empty.</summary>
    public string Os { get; init; } = "";

    /// <summary>Step 17: what the host is - <see cref="DeskDevices.Pc"/> (also when nothing is known), <see cref="DeskDevices.Phone"/> or <see cref="DeskDevices.Tablet"/> (only from the waiting list).</summary>
    public string Device { get; init; } = DeskDevices.Pc;

    /// <summary>Step 17: the host can only be watched (QuickDesk on an iPhone or iPad; from the waiting list while it is online): only "Ansehen" is offered.</summary>
    public bool ViewOnly { get; init; }

    /// <summary>A phone or a tablet.</summary>
    public bool IsMobile => DeskHosts.IsMobile(Device);

    /// <summary>The modes the row offers (<see cref="DeskHosts.Modes"/>).</summary>
    public IReadOnlyList<string> Modes => DeskHosts.Modes(ViewOnly, ViewMode);

    /// <summary>True online, false offline, null unknown (nothing from the server: not signed in, not reachable, or not a device it lists).</summary>
    public bool? Online { get; init; }

    public DateTimeOffset? LastSeen { get; init; }

    public ComputerSource Source { get; init; }

    /// <summary>"matdesk", "quickdesk" or empty (<see cref="DeviceOrigins"/>) - how the device came to be.</summary>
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

    /// <summary>Step 14 A: the account keeps its computers on its server (feature <c>computers</c>): what is done with this entry goes to the server's list (and the MatCloud favourite keeps the name).</summary>
    public bool FromServerList { get; init; }

    /// <summary>Step 14 A: the entry in the server's list (<see cref="DeskSavedComputer.Id"/>); null: not saved there.</summary>
    public Guid? SavedId { get; init; }

    /// <summary>Step 14 A: the profile chosen for this computer (null: its group's, else the default).</summary>
    public Guid? ProfileId { get; init; }

    /// <summary>Step 14 A: the computer's own settings (what differs from its profile); null: none.</summary>
    public DeskConnectionSettings? Settings { get; init; }

    public bool IsRemembered => FavoriteId is not null || SavedId is not null;

    /// <summary>A device of the account: "Gerät entfernen" is offered (the server decides whether it may).</summary>
    public bool CanRemoveDevice => Source == ComputerSource.OwnDevice;

    public string FormattedId => DeskApi.FormatId(DeskId);

    /// <summary>"Windows", "macOS", "Linux", "iOS", "Android" or what the server said (<see cref="DeskHosts.OsName"/>).</summary>
    public string OsName => DeskHosts.OsName(Os);

    /// <summary>What the row says about the system: "Windows", "Handy · iOS" (<see cref="DeskHosts.Describe"/>).</summary>
    public string SystemText => DeskHosts.Describe(Os, Device);
}

/// <summary>What one server said (or why it said nothing) when "Meine Computer" was loaded.</summary>
public sealed record ServerComputers(DeskServerAccount Account, IReadOnlyList<DeviceEntry>? Devices, IReadOnlyList<DeskSessionEntry>? Sessions, string? Problem);

/// <summary>The list as loaded: the computers, the waiting QuickDesk hosts of each server, and what was wrong with a server.</summary>
public sealed record MyComputersView(IReadOnlyList<MyComputer> Computers, IReadOnlyList<(DeskServerAccount Account, DeskSessionEntry Entry)> Waiting, IReadOnlyDictionary<Guid, string> Problems);

/// <summary>A group with its computers as the page shows them; <see cref="Group"/> null = "Ohne Gruppe". <see cref="View"/>: what the group is made of (the MatCloud group, the servers' groups of that name).</summary>
public sealed record ComputerSection(DeskGroup? Group, IReadOnlyList<MyComputer> Computers, bool Collapsed)
{
    public ComputerGroupView? View { get; init; }
}

/// <summary>Step 14 A: the group of one server account's list (<see cref="DeskComputerGroup"/>) that is part of a group of the page.</summary>
public sealed record ServerGroupPart(Guid ServerId, Guid GroupId, string Name, int Order, Guid? ProfileId);

/// <summary>
/// A group as the page shows it (step 14 A): the MatCloud group (<see cref="LocalId"/>, for the servers without a list of their own) and the groups of the servers' lists
/// (<see cref="Parts"/>) that have the same name - ONE group "Büro" on the page, whatever server its computers are on. <see cref="Key"/> is what folds it.
/// </summary>
public sealed record ComputerGroupView(Guid Key, string Name, int Order, Guid? LocalId, IReadOnlyList<ServerGroupPart> Parts)
{
    /// <summary>The page's group as a <see cref="DeskGroup"/> (its name and place; the id is <see cref="Key"/>).</summary>
    public DeskGroup AsGroup(AppSettings settings) =>
        LocalId is { } id && settings.Groups.FirstOrDefault(group => group.Id == id) is { } local ? local : new DeskGroup { Id = Key, Name = Name, Order = Order };

    public bool Holds(MyComputer computer) => computer.GroupId is { } id &&
        (computer.FromServerList ? Parts.Any(part => part.ServerId == computer.ServerId && part.GroupId == id) : LocalId == id);
}

/// <summary>
/// "Meine Computer" (docs/matdesk-plan.md, step 11 C): one list out of the devices of every signed-in server account (<c>GET devices</c>: name, fixed ID, system, online, last seen), the devices of other accounts this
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

        // step 14 A: a server that lists "computers" keeps the saved computers of the account - read them (the first time this computer's MatCloud entries go up once)
        var listProblem = await DeskComputerBooks.UpdateAsync(account, info, cancellationToken);
        return new ServerComputers(account, devices, sessions, devices is null && sessions is null ? problem : listProblem);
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
                        Device = DeskHosts.DeviceOf(entry),
                        ViewOnly = entry.ViewOnly,
                    };
                }
                else
                {
                    waiting.Add((account, entry));
                }
            }
        }

        // step 14 A: an account whose server keeps the list - its saved computers complete what the server said (its MatCloud favourites are left out: the list has them since the import)
        var listed = new HashSet<Guid>();
        foreach (var account in settings.Servers)
        {
            if (DeskComputerBooks.Of(account.Id) is not { } book)
            {
                continue;
            }

            listed.Add(account.Id);
            foreach (var saved in book.Computers)
            {
                var key = KeyOf(account, saved.DeskId);
                if (!rows.TryGetValue(key, out var row))
                {
                    var host = waiting.FirstOrDefault(item => item.Item1.Id == account.Id && item.Item2.DeskId == saved.DeskId).Item2;
                    row = FromHost(Base(account, saved.DeskId), host);
                }

                var mode = book.Effective(saved).Mode;
                rows[key] = row with
                {
                    SavedId = saved.Id,
                    FavoriteId = settings.Favorites.FirstOrDefault(favorite => favorite.ServerId == account.Id && favorite.DeskId == saved.DeskId)?.Id,
                    Name = saved.Name.Trim().Length > 0 ? saved.Name.Trim() : row.ServerSideName.Length > 0 ? row.ServerSideName : DeskApi.FormatId(saved.DeskId),
                    GroupId = saved.GroupId is { } id && book.Groups.Any(group => group.Id == id) ? id : null,
                    Note = saved.Note?.Trim() is { Length: > 0 } note ? note : null,
                    Mode = mode is DeskModes.Control or DeskModes.View ? mode : null,
                    LastConnected = saved.LastConnected,
                    ProfileId = saved.ProfileId,
                    Settings = saved.Settings,
                };
            }
        }

        foreach (var key in rows.Keys.ToList())
        {
            if (listed.Contains(rows[key].ServerId))
            {
                rows[key] = rows[key] with { FromServerList = true };
            }
        }

        // the favourites: they complete what the server said, and stand alone when it said nothing
        foreach (var favorite in settings.Favorites)
        {
            var account = settings.Servers.FirstOrDefault(server => server.Id == favorite.ServerId);
            if (account is null || listed.Contains(account.Id))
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
                row = FromHost(Base(account, favorite.DeskId), host);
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

    // A remembered computer and the QuickDesk host that waits under its ID right now (null: none - only remembered, its state unknown).
    private static MyComputer FromHost(MyComputer row, DeskSessionEntry? host) => row with
    {
        Source = host is null ? ComputerSource.Favorite : ComputerSource.QuickHost,
        Online = host is null ? null : true,
        LastSeen = host is null ? null : AppClock.UtcNow,
        Os = host?.Os ?? "",
        ServerSideName = host?.Name ?? "",
        Busy = host?.Busy ?? false,
        ActiveMode = host?.ActiveMode,
        ViewMode = host?.ViewMode ?? true,
        Device = host is null ? DeskDevices.Pc : DeskHosts.DeviceOf(host),
        ViewOnly = host?.ViewOnly ?? false,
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
        var views = GroupViews(settings);
        var sections = new List<ComputerSection>();
        var query = search?.Trim() ?? "";
        foreach (var view in views)
        {
            var group = view.AsGroup(settings);
            var inside = Order(computers.Where(computer => view.Holds(computer) && Matches(computer, group, query)), sort, onlineFirst.Value);
            // while searching only the groups with a result stand there; without a search an empty group does too (it can be filled)
            if (query.Length == 0 || inside.Count > 0)
            {
                sections.Add(new ComputerSection(group, inside, settings.CollapsedGroups.Contains(view.Key) && query.Length == 0) { View = view });
            }
        }

        var loose = Order(computers.Where(computer => !views.Any(view => view.Holds(computer)) && Matches(computer, null, query)), sort, onlineFirst.Value);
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

    /// <summary>
    /// The groups of the page (step 14 A): the MatCloud groups and the groups of every server list, ONE per name (the import made the server's "Büro" out of the MatCloud "Büro"; the
    /// browser may have made another one of the same name) - in their order, by name when two have the same place.
    /// </summary>
    public static IReadOnlyList<ComputerGroupView> GroupViews(AppSettings settings)
    {
        var views = new List<(string Name, Guid Key, int Order, Guid? LocalId, List<ServerGroupPart> Parts)>();
        foreach (var local in settings.Groups.OrderBy(group => group.Order).ThenBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(group => group.Id))
        {
            views.Add((local.Shown, local.Id, local.Order, local.Id, []));
        }

        foreach (var account in settings.Servers)
        {
            if (DeskComputerBooks.Of(account.Id) is not { } list)
            {
                continue;
            }

            foreach (var group in list.Groups.OrderBy(group => group.Order).ThenBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var name = group.Name.Trim();
                var part = new ServerGroupPart(account.Id, group.Id, name, group.Order, group.ProfileId);
                var index = views.FindIndex(view => string.Equals(view.Name.Trim(), name, StringComparison.CurrentCultureIgnoreCase));
                if (index >= 0)
                {
                    views[index].Parts.Add(part);
                }
                else
                {
                    views.Add((name, group.Id, group.Order, null, [part]));
                }
            }
        }

        return [.. views
            .OrderBy(view => view.Order).ThenBy(view => view.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(view => view.Key)
            .Select(view => new ComputerGroupView(view.Key, view.Name, view.Order, view.LocalId, view.Parts))];
    }

    /// <summary>How a computer's last sighting reads: "jetzt" while online, else "zuletzt gesehen <when>", empty when unknown.</summary>
    public static string SeenText(MyComputer computer, Func<DateTimeOffset, string> when) =>
        computer.Online == true ? "online" : computer.LastSeen is { } seen ? F("offline, zuletzt gesehen {0}", "offline, last seen {0}", when(seen)) : computer.Online == false ? "offline" : T("Status unbekannt", "Status unknown");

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
            throw new BusinessException(T("Bitte einen Namen angeben.", "Please enter a name."), nameof(DeskFavorite.Name));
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
            throw new BusinessException(T("Dieses Gerät gehört nicht zu deinem Konto – es lässt sich von hier aus nicht entfernen.", "This device doesn’t belong to your account – it can’t be removed from here."));
        }

        if (UnattendedAccess.Current is { } own && own.ServerId == computer.ServerId && own.DeskId == computer.DeskId)
        {
            throw new BusinessException(T("Das ist der unbeaufsichtigte Zugriff dieses PCs – er wird unter „Zugriff auf diesen PC“ › „Optionen“ ausgeschaltet.", "This is this PC’s unattended access – it is turned off under “Access to this PC” › “Options”."));
        }

        await DeskClient.RemoveDeviceAsync(computer.ServerId, computer.DeskId, cancellationToken);
        Forget(computer);
        Log.Info($"Device {computer.DeskId} removed on {computer.ServerUrl}.");
    }

    /// <summary>A session with this computer opened: "zuletzt verbunden" (only for a remembered one).</summary>
    public static void NoteConnected(Guid serverId, string deskId)
    {
        if (DeskComputerBooks.KeepsList(serverId))
        {
            // step 14 A: on the server (in the background; a server that cannot be reached misses this one)
            _ = DeskComputerBooks.TouchAsync(serverId, deskId);
            return;
        }

        if (DeskFavorites.Find(serverId, deskId) is { } favorite)
        {
            DeskComputers.Touch(favorite.Id);
        }
    }

    // ---- step 14 A: the same for every account - on the server where it keeps the list, else the MatCloud favourites as before ----

    /// <summary>Remembers the computer (creates its entry) unless it is; the name defaults to the one the server knows.</summary>
    public static async Task RememberAsync(MyComputer computer, string? name = null)
    {
        if (!computer.FromServerList)
        {
            Remember(computer, name);
            return;
        }

        await ChangeOnServerAsync(computer, saved => name is { Length: > 0 } && name.Trim().Length > 0 ? saved with { Name = name.Trim() } : saved, name);
    }

    /// <summary>Remembers a computer by its server and Desk-ID (the bar "Diesen Computer merken?").</summary>
    public static async Task RememberAsync(Guid serverId, string deskId, string? name)
    {
        if (!DeskComputerBooks.KeepsList(serverId))
        {
            Remember(serverId, deskId, name);
            return;
        }

        await RememberAsync(Listed(serverId, deskId), name);
    }

    /// <summary>Forgets a computer: its entry goes from the server's list (and the MatCloud favourite with it).</summary>
    public static async Task ForgetAsync(MyComputer computer)
    {
        if (!computer.FromServerList)
        {
            Forget(computer);
            return;
        }

        if (computer.SavedId is { } id)
        {
            await DeskComputerBooks.DeleteComputerAsync(computer.ServerId, id);
        }

        if (DeskFavorites.Find(computer.ServerId, computer.DeskId) is { } favorite)
        {
            DeskFavorites.Delete(favorite.Id);
        }
    }

    public static async Task RenameAsync(MyComputer computer, string name)
    {
        if (!computer.FromServerList)
        {
            Rename(computer, name);
            return;
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new BusinessException(T("Bitte einen Namen angeben.", "Please enter a name."), nameof(DeskFavorite.Name));
        }

        await ChangeOnServerAsync(computer, saved => saved with { Name = name.Trim() }, name);
    }

    /// <summary>Puts a computer into a group of the page (null: "Ohne Gruppe"). The server of the computer gets a group of that name when it has none yet; a MatCloud computer a MatCloud group.</summary>
    public static async Task MoveToGroupAsync(MyComputer computer, ComputerGroupView? view)
    {
        if (!computer.FromServerList)
        {
            Guid? local = view is null ? null : view.LocalId ?? DeskComputers.AddGroup(view.Name).Id;
            MoveToGroup(computer, local);
            return;
        }

        Guid? groupId = null;
        if (view is not null)
        {
            groupId = view.Parts.FirstOrDefault(part => part.ServerId == computer.ServerId)?.GroupId;
            if (groupId is null)
            {
                var list = DeskComputerBooks.Of(computer.ServerId);
                var id = view.LocalId is { } local && list?.Groups.All(group => group.Id != local) != false ? local : Guid.NewGuid();
                groupId = (await DeskComputerBooks.SaveGroupAsync(computer.ServerId, new DeskComputerGroup(id, view.Name, view.Order))).Id;
            }
        }

        await ChangeOnServerAsync(computer, saved => saved with { GroupId = groupId });
    }

    /// <summary>"In Gruppe … › Neue Gruppe …": a group of this name (one that is there already is taken) with the computer in it.</summary>
    public static async Task MoveToNewGroupAsync(MyComputer computer, string name)
    {
        var trimmed = name.Trim();
        if (GroupViews(SettingsService.Get()).FirstOrDefault(view => string.Equals(view.Name.Trim(), trimmed, StringComparison.CurrentCultureIgnoreCase)) is { } existing)
        {
            await MoveToGroupAsync(computer, existing);
            return;
        }

        if (!computer.FromServerList)
        {
            MoveToGroup(computer, DeskComputers.AddGroup(trimmed).Id);
            return;
        }

        var last = GroupViews(SettingsService.Get()).Select(view => view.Order).DefaultIfEmpty(0).Max();
        var group = await DeskComputerBooks.SaveGroupAsync(computer.ServerId, new DeskComputerGroup(Guid.NewGuid(), trimmed, last + DeskComputers.OrderStep));
        await ChangeOnServerAsync(computer, saved => saved with { GroupId = group.Id });
    }

    public static async Task SetNoteAsync(MyComputer computer, string? note)
    {
        if (!computer.FromServerList)
        {
            SetNote(computer, note);
            return;
        }

        var kept = note?.Trim() is { Length: > 0 } text ? text : null;
        await ChangeOnServerAsync(computer, saved => saved with { Note = kept });
    }

    /// <summary>The standard mode ("control", "view", null = the profile's, else the page's choice); on the server it is the computer's own setting <c>mode</c>.</summary>
    public static async Task SetModeAsync(MyComputer computer, string? mode)
    {
        if (!computer.FromServerList)
        {
            SetMode(computer, mode);
            return;
        }

        var kept = mode is DeskModes.Control or DeskModes.View ? mode : null;
        await ChangeOnServerAsync(computer, saved => saved with { Settings = Tidy((saved.Settings ?? DeskConnectionSettings.Empty) with { Mode = kept }) });
    }

    /// <summary>The dialog "Einstellungen für &lt;Computer&gt;": the profile and the computer's own settings (what differs from the profile; null fields = "wie Profil").</summary>
    public static async Task SaveSettingsAsync(MyComputer computer, Guid? profileId, DeskConnectionSettings? settings)
    {
        if (!computer.FromServerList)
        {
            throw new BusinessException(F("„{0}“ speichert keine Einstellungen je Computer (der Server ist dafür zu alt).", "“{0}” doesn’t store settings per computer (the server is too old for that).", computer.ServerName));
        }

        await ChangeOnServerAsync(computer, saved => saved with { ProfileId = profileId, Settings = Tidy(settings) });
    }

    /// <summary>
    /// The session bar's "Für diesen Computer merken": what the session shows now goes into the computer's own settings (the fields given; the others and its profile stay). A computer that
    /// is not saved yet is saved by it (<paramref name="name"/>).
    /// </summary>
    public static async Task RememberSessionSettingsAsync(Guid serverId, string deskId, string name, DeskConnectionSettings now)
    {
        if (!DeskComputerBooks.KeepsList(serverId))
        {
            throw new BusinessException(F("„{0}“ speichert keine Einstellungen je Computer (der Server ist dafür zu alt).", "“{0}” doesn’t store settings per computer (the server is too old for that).", DeskServers.Find(serverId)?.Name));
        }

        await ChangeOnServerAsync(Listed(serverId, deskId) with { Name = name }, saved => saved with { Settings = Tidy(now.Over(saved.Settings) with { Extra = saved.Settings?.Extra }) }, name);
    }

    /// <summary>
    /// The session's USB list, "Für diesen Computer merken": the device becomes a rule (VID/PID, serial when known, name; <paramref name="auto"/> = "automatisch anbieten") in the
    /// computer's OWN settings - a rule that meant it already is replaced. The own list starts from the list that counts now (the profile's when the computer has none of its own), so
    /// nothing the computer had in effect is lost. A computer that is not saved yet is saved by it (<paramref name="name"/>).
    /// </summary>
    public static Task RememberUsbAsync(Guid serverId, string deskId, string name, Usb.UsbDeviceInfo device, bool auto) =>
        ChangeUsbAsync(serverId, deskId, name, rules => Usb.UsbRuleEdits.Put(rules, device, auto));

    /// <summary>The session's USB list, the tick taken off "Für diesen Computer merken": the rules that mean the device go from the computer's own list.</summary>
    public static Task ForgetUsbAsync(Guid serverId, string deskId, string name, Usb.UsbDeviceInfo device) =>
        ChangeUsbAsync(serverId, deskId, name, rules => Usb.UsbRuleEdits.Remove(rules, device));

    private static async Task ChangeUsbAsync(Guid serverId, string deskId, string name, Func<IReadOnlyList<DeskUsbRule>?, IReadOnlyList<DeskUsbRule>> change)
    {
        if (!DeskComputerBooks.KeepsList(serverId))
        {
            throw new BusinessException(F("„{0}“ speichert keine Einstellungen je Computer (der Server ist dafür zu alt).", "“{0}” doesn’t store settings per computer (the server is too old for that).", DeskServers.Find(serverId)?.Name));
        }

        var effective = DeskComputerBooks.EffectiveFor(serverId, deskId)?.Usb;
        await ChangeOnServerAsync(
            Listed(serverId, deskId) with { Name = name },
            saved => saved with { Settings = Tidy((saved.Settings ?? DeskConnectionSettings.Empty) with { Usb = change(saved.Settings?.Usb ?? effective) }) },
            name);
    }

    /// <summary>The group of one server gets a profile (null: none - its computers fall back to the default).</summary>
    public static async Task SetGroupProfileAsync(ServerGroupPart part, Guid? profileId)
    {
        var group = DeskComputerBooks.Of(part.ServerId)?.Groups.FirstOrDefault(item => item.Id == part.GroupId) ?? throw new BusinessException(T("Diese Gruppe gibt es nicht (mehr).", "This group doesn’t exist (any more)."));
        await DeskComputerBooks.SaveGroupAsync(part.ServerId, group with { ProfileId = profileId });
    }

    /// <summary>Renames a group of the page: the MatCloud group and every server's group of that name.</summary>
    public static async Task RenameGroupAsync(ComputerGroupView view, string name)
    {
        var trimmed = name.Trim();
        if (GroupViews(SettingsService.Get()).Any(other => other.Key != view.Key && string.Equals(other.Name.Trim(), trimmed, StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new BusinessException(T("Eine Gruppe mit diesem Namen gibt es schon.", "A group with this name already exists."), nameof(DeskGroup.Name));
        }

        if (view.LocalId is { } local)
        {
            DeskComputers.RenameGroup(local, trimmed);
        }

        foreach (var part in view.Parts)
        {
            if (DeskComputerBooks.Of(part.ServerId)?.Groups.FirstOrDefault(item => item.Id == part.GroupId) is { } group)
            {
                await DeskComputerBooks.SaveGroupAsync(part.ServerId, group with { Name = trimmed });
            }
        }
    }

    /// <summary>Takes a group of the page away (the MatCloud group and the servers' groups of that name); the computers stay, under "Ohne Gruppe".</summary>
    public static async Task DeleteGroupAsync(ComputerGroupView view)
    {
        if (view.LocalId is { } local)
        {
            DeskComputers.DeleteGroup(local);
        }

        foreach (var part in view.Parts)
        {
            await DeskComputerBooks.DeleteGroupAsync(part.ServerId, part.GroupId);
        }
    }

    /// <summary>Moves a group of the page one place up or down - in MatCloud and on each server.</summary>
    public static async Task MoveGroupAsync(ComputerGroupView view, int direction)
    {
        if (view.LocalId is { } local)
        {
            DeskComputers.MoveGroup(local, direction);
        }

        foreach (var part in view.Parts)
        {
            await DeskComputerBooks.MoveGroupAsync(part.ServerId, part.GroupId, direction);
        }
    }

    /// <summary>A computer of an account whose server keeps the list, as far as it is known here (the bar "Diesen Computer merken?", the session bar).</summary>
    public static MyComputer Listed(Guid serverId, string deskId)
    {
        var account = DeskServers.Require(serverId);
        var saved = DeskComputerBooks.Find(serverId, deskId);
        return Base(account, deskId) with
        {
            FromServerList = true,
            SavedId = saved?.Id,
            Name = saved?.Name ?? "",
            FavoriteId = DeskFavorites.Find(serverId, deskId)?.Id,
            GroupId = saved?.GroupId,
            Note = saved?.Note,
            ProfileId = saved?.ProfileId,
            Settings = saved?.Settings,
            LastConnected = saved?.LastConnected,
        };
    }

    // The entry as the server has it (a computer that is not saved yet: a new one, named by the given name, the one the server knows, or its ID), changed and written; the
    // MatCloud favourite keeps the name, so that an older MatDesk keeps its list.
    private static async Task<DeskSavedComputer> ChangeOnServerAsync(MyComputer computer, Func<DeskSavedComputer, DeskSavedComputer> change, string? name = null)
    {
        var current = computer.SavedId is { } id ? DeskComputerBooks.Of(computer.ServerId)?.Computers.FirstOrDefault(item => item.Id == id) : null;
        current ??= DeskComputerBooks.Find(computer.ServerId, computer.DeskId);
        current ??= new DeskSavedComputer(
            computer.FavoriteId ?? Guid.NewGuid(),
            computer.DeskId,
            name?.Trim() is { Length: > 0 } given ? given : computer.ServerSideName.Length > 0 ? computer.ServerSideName : computer.Name.Length > 0 ? computer.Name : DeskApi.FormatId(computer.DeskId));
        var saved = await DeskComputerBooks.SaveComputerAsync(computer.ServerId, change(current));
        if (DeskFavorites.Find(computer.ServerId, saved.DeskId) is not { } favorite || favorite.Name != saved.Name)
        {
            DeskFavorites.Save(computer.ServerId, saved.DeskId, saved.Name);
        }

        return saved;
    }

    // Settings without a single field are no settings (the server keeps null then).
    private static DeskConnectionSettings? Tidy(DeskConnectionSettings? settings) =>
        settings is null || (settings with { Extra = null }) == DeskConnectionSettings.Empty && settings.Extra is not { Count: > 0 } ? null : settings;
}

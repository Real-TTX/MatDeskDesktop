namespace ThixDesk.Core.Models;

/// <summary>
/// A computer the person controls often, kept as a favourite: the Desk-ID on a server (<see cref="ServerId"/> = an account of
/// <see cref="DeskServerAccount"/>) with a name. It carries no password - the session password is asked every time.
/// Favourites go through ThixCloud (app "desk") like the servers.
/// </summary>
public sealed record DeskFavorite
{
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>The account of the server the computer is reached through.</summary>
    public Guid ServerId { get; init; }

    /// <summary>Nine digits, no spaces.</summary>
    public string DeskId { get; init; } = "";

    public string Name { get; init; } = "";

    public DateTimeOffset UpdateDate { get; init; }
}

/// <summary>
/// What a favourite carries beyond a name (docs/thixdesk-plan.md, step 11 C): the group, a note, the default mode and when it was last connected. It is the item of the collection "computers" of the cloud
/// (key = the GUID of the favourite) - a collection of its own, because a ThixDesk of an older version writes a favourite back with the fields it knows only. <see cref="Extra"/> keeps every field this
/// version does not know (a later version's) and <see cref="Version"/> its version, so a change here never takes them away. No password, no token, no session is ever in it.
/// </summary>
public sealed record DeskComputer
{
    /// <summary>The GUID of the favourite this extends.</summary>
    public Guid Id { get; init; }

    /// <summary>The address of the favourite's server and its Desk-ID as the item travelled (kept for an item whose favourite has not come yet).</summary>
    public string ServerUrl { get; init; } = "";

    public string DeskId { get; init; } = "";

    public Guid? GroupId { get; init; }

    /// <summary>The note as it was written (this version writes at most <see cref="Business.DeskComputers.MaxNoteLength"/> characters; a later one may more) - kept RAW so that a change of another field writes it back unchanged. What is shown is <see cref="ShownNote"/>.</summary>
    public string? Note { get; init; }

    /// <summary>"control", "view", null (the choice of the page counts) or a value of a later version - kept raw and written back as it is; what counts is <see cref="ShownMode"/>.</summary>
    public string? Mode { get; init; }

    /// <summary>The note as it is shown: trimmed, cut at the length of this version, null when empty.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? ShownNote => Note?.Trim() is { Length: > 0 } note ? (note.Length > Business.DeskComputers.MaxNoteLength ? note[..Business.DeskComputers.MaxNoteLength] : note) : null;

    /// <summary>The default mode that counts: "control" or "view"; anything else (unknown, of a later version) leaves the choice to the page.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? ShownMode => Mode is Mat.Remote.Contracts.Desk.DeskModes.Control or Mat.Remote.Contracts.Desk.DeskModes.View ? Mode : null;

    public DateTimeOffset? LastConnected { get; init; }

    public DateTimeOffset UpdateDate { get; init; }

    /// <summary>The version of the item as it was read (1 now); written back as it is when higher.</summary>
    public int Version { get; init; } = 1;

    /// <summary>The fields of a later version this one does not know.</summary>
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; init; }
}

/// <summary>A group of computers: a name and a place in the order. Its own item of the cloud (collection "groups"); whether it is folded is not synced (<see cref="AppSettings.CollapsedGroups"/>).</summary>
public sealed record DeskGroup
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; init; } = "";

    /// <summary>The name as it is shown: cut at the length of this version. <see cref="Name"/> itself stays as it was written (a later version may allow more), so a change of another field writes it back unchanged.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Shown => Name.Length > Business.DeskComputers.MaxGroupNameLength ? Name[..Business.DeskComputers.MaxGroupNameLength] : Name;

    /// <summary>Ascending; gaps of 1024 let a group go between two without renumbering.</summary>
    public int Order { get; init; }

    public DateTimeOffset UpdateDate { get; init; }

    public int Version { get; init; } = 1;

    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; init; }
}

/// <summary>The connection to ThixCloud (MatCloud). The device token is stored protected (DPAPI / Keychain), not in here.</summary>
public sealed record CloudSettings
{
    /// <summary>The address of the cloud, e.g. https://cloud.example.com. Empty = not connected.</summary>
    public string ServerUrl { get; init; } = "";

    public string UserName { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public string DeviceName { get; init; } = "";

    public long DeviceId { get; init; }

    /// <summary>The highest revision of the account this computer has applied.</summary>
    public long LastRevision { get; init; }

    /// <summary>The device token, protected for this user (Windows DPAPI); on macOS it lives in the Keychain.</summary>
    public string ProtectedToken { get; init; } = "";

    /// <summary>The servers (without any sign-in) go through the cloud (off: they stay on this computer).</summary>
    public bool SyncServers { get; init; } = true;

    /// <summary>The favourites go through the cloud (off: they stay on this computer).</summary>
    public bool SyncFavorites { get; init; } = true;

    public bool IsConnected => ServerUrl.Length > 0 && DeviceId > 0;
}

/// <summary>Where a sync item stands with the cloud.</summary>
public enum SyncState
{
    Pending = 0,
    Synced = 1,

    /// <summary>The cloud refused it: it stays on this computer.</summary>
    LocalOnly = 2,
}

/// <summary>The collections of ThixDesk in the general sync of ThixCloud (app "desk").</summary>
public static class SyncCollections
{
    public const string Servers = "servers";
    public const string Favorites = "favorites";

    /// <summary>The extension of a favourite (group, note, mode, last connected), same key as the favourite.</summary>
    public const string Computers = "computers";

    public const string Groups = "groups";
}

public sealed record SyncMark(DateTimeOffset UpdateDate, SyncState State);

/// <summary>A deleted item, kept until the cloud has it.</summary>
public sealed record Tombstone(string Collection, Guid Id, DateTimeOffset DeletedAt);

/// <summary>A row the cloud does not have yet.</summary>
public sealed record PendingRow(string Collection, Guid Id, bool IsDeleted, DateTimeOffset ClientUpdateDate);

/// <summary>What this computer knows about the state of its items in the cloud (kept in settings.json, written only by the sync).</summary>
public sealed record SyncBook
{
    /// <summary>"collection/id" to the UpdateDate the cloud has (or <see cref="SyncState.LocalOnly"/>).</summary>
    public Dictionary<string, SyncMark> Marks { get; init; } = [];

    public List<Tombstone> Tombstones { get; init; } = [];
}

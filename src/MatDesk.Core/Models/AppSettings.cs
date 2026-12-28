namespace MatDesk.Core.Models;

public enum ThemeChoice
{
    System = 0,
    Light = 1,
    Dark = 2,
}

/// <summary>Where a session of another computer opens.</summary>
public enum OpenSessionIn
{
    /// <summary>A tab right of the menu of the main window.</summary>
    Tab = 0,

    /// <summary>A window of its own per session.</summary>
    Window = 1,

    /// <summary>A window of its own in full screen.</summary>
    FullScreen = 2,
}

/// <summary>The monitor chosen for one computer (server and Desk-ID): its index on that computer (0 = its primary, -2 = all of them in one picture).</summary>
public sealed record DeskMonitorChoice(Guid ServerId, string DeskId, int Monitor);

/// <summary>The settings of this computer (settings.json). Only <see cref="Business.SettingsService"/> writes them.</summary>
public sealed record AppSettings
{
    public ThemeChoice Theme { get; init; } = ThemeChoice.System;

    /// <summary>The language of the program: <c>de</c>, <c>en</c> or null (the system decides). It takes effect at the next start (MatDesktop's MatLanguage).</summary>
    public string? Language { get; init; }

    // ---- Sessions ----

    public OpenSessionIn OpenSessionIn { get; init; } = OpenSessionIn.Tab;

    /// <summary>Ask before a running session's window is closed.</summary>
    public bool ConfirmCloseSession { get; init; } = true;

    /// <summary>The status bar of a session (latency, frames, data rate) shows.</summary>
    public bool ShowSessionStatus { get; init; } = true;

    /// <summary>The performance display in the picture: numbers in a corner, "large" with the graph.</summary>
    public bool PerformanceOverlay { get; init; }

    /// <summary>"small", "medium" or "large".</summary>
    public string PerformanceSize { get; init; } = "medium";

    /// <summary>"top-left", "top-right", "bottom-left" or "bottom-right".</summary>
    public string PerformanceCorner { get; init; } = "top-left";

    /// <summary>The bar of a session in full screen: "edge" comes down at the top edge of the screen, "always" stays.</summary>
    public string FullScreenBar { get; init; } = "edge";

    /// <summary>A new session shares the clipboard with the other computer (text and pictures, both ways) - if the other computer allows it. Switchable per session.</summary>
    public bool SessionClipboard { get; init; } = true;

    /// <summary>A new session plays the other computer's sound - if the other computer allows it. Off by default: nobody is startled by a sound from far away. Switchable per session.</summary>
    public bool SessionSound { get; init; }

    /// <summary>A new session may send files to the other computer (its Downloads folder) - if the other computer allows it. Switchable per session.</summary>
    public bool SessionFiles { get; init; } = true;

    /// <summary>
    /// A new session asks for the picture as H.264 when the other computer's server carries it and the decoder is there (Cisco's OpenH264, fetched
    /// from Cisco's server when it is first needed - <see cref="Business.H264Codec"/>); otherwise, and when this is off, as lossless tiles.
    /// Cisco's patent licence asks that the user can switch the use of its binary off.
    /// </summary>
    public bool SessionH264 { get; init; } = true;

    /// <summary>
    /// Step 15: PyroWave (Valve's low-latency LAN codec) over a direct connection in the local network, where the other PC can (default off: it takes 100-400 Mbit/s and
    /// a graphics card with Vulkan on both sides). The session starts with H.264 over the server as ever and switches once the direct connection stands.
    /// </summary>
    public bool SessionPyrowave { get; init; }

    // ---- Servers ----

    /// <summary>The desk servers this computer knows (Matgate, MatDesk); the token of each is in the vault, not in here.</summary>
    public IReadOnlyList<DeskServerAccount> Servers { get; init; } = [];

    /// <summary>The server used when none is chosen; null: the first.</summary>
    public Guid? DefaultServerId { get; init; }

    /// <summary>The computers kept as favourites (a Desk-ID on one of the servers).</summary>
    public IReadOnlyList<DeskFavorite> Favorites { get; init; } = [];

    /// <summary>What the favourites carry beyond a name (group, note, mode, last connected); the key is the favourite's GUID. Only <see cref="Business.DeskComputers"/> and the sync write it.</summary>
    public IReadOnlyList<DeskComputer> Computers { get; init; } = [];

    /// <summary>The groups of "Meine Computer".</summary>
    public IReadOnlyList<DeskGroup> Groups { get; init; } = [];

    /// <summary>The groups that are folded on this computer (not synced).</summary>
    public IReadOnlyList<Guid> CollapsedGroups { get; init; } = [];

    /// <summary>"Meine Computer": "name" or "recent" (last connected first).</summary>
    public string ComputersSort { get; init; } = "name";

    /// <summary>"Meine Computer": the ones that are online come first.</summary>
    public bool ComputersOnlineFirst { get; init; }

    /// <summary>After a session with a computer that is not remembered, a bar asks "Diesen Computer merken?" (Einstellungen › Sitzungen: "Nie fragen" switches it off).</summary>
    public bool AskToRemember { get; init; } = true;

    /// <summary>The monitor the person chose per computer in a session (step 12; only this computer, never synced): the next session with it shows that monitor again.</summary>
    public IReadOnlyList<DeskMonitorChoice> MonitorChoices { get; init; } = [];

    /// <summary>
    /// Step 14 A: the server accounts whose list of saved computers lives on the server (feature "computers") and that have taken over this computer's earlier MatCloud entries of that
    /// server once (<c>POST /app/api/desk/computers/import</c>). Only this computer, never synced: another computer imports its own entries once too (an entry the server has wins).
    /// </summary>
    public IReadOnlyList<Guid> ComputersImported { get; init; } = [];

    // ---- Share this computer ----

    /// <summary>"Diesen PC freigeben" is on: MatDesk shows ID and password and lets somebody in after the question - as long as it runs.</summary>
    public bool ShareThisPc { get; init; }

    /// <summary>The server the share goes through; null: the default server.</summary>
    public Guid? ShareServerId { get; init; }

    /// <summary>What a viewer may do through the share besides looking and steering (switched on the page or in the red bar).</summary>
    public ShareAllowance ShareAllowed { get; init; } = ShareAllowance.All;

    /// <summary>The invitation of this computer on a server that wants one; null: none made yet.</summary>
    public ShareInvite? ShareInvite { get; init; }

    /// <summary>"Unbeaufsichtigter Zugriff" as set up on this computer; null: not set up.</summary>
    public UnattendedAccessState? Unattended { get; init; }

    // ---- MatCloud ----

    /// <summary>The connection to MatCloud (the servers and favourites of every device of the account).</summary>
    public CloudSettings Cloud { get; init; } = new();

    /// <summary>What the cloud has of the servers and favourites (see <see cref="Business.CloudSyncService"/>).</summary>
    public SyncBook Sync { get; init; } = new();

    // ---- Updates ----

    public bool CheckForUpdates { get; init; } = true;

    /// <summary>Full auto update: install new versions without asking (on by default, the setup offers it).</summary>
    public bool InstallUpdatesAutomatically { get; init; } = true;

    // ---- Remembered by the app ----

    /// <summary>Size of the main window (device-independent pixels).</summary>
    public double WindowWidth { get; init; } = 1100;

    public double WindowHeight { get; init; } = 760;

    /// <summary>The menu at the left of the main window is folded to its icons.</summary>
    public bool IsSidebarCollapsed { get; init; }

    public bool FirstStartDone { get; init; }
}

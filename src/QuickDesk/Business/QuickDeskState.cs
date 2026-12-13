using Matgate.Agent.Desk;

namespace QuickDesk.Business;

/// <summary>Where QuickDesk is, for the window: what it shows and which buttons it offers.</summary>
public enum QuickDeskPhase
{
    /// <summary>The file name carries no server: the person types the address of the support.</summary>
    NeedAddress,

    /// <summary>Asking the server for an ID (or the server cannot be reached: <see cref="QuickDeskState.Problem"/> says so).</summary>
    Connecting,

    /// <summary>Online: ID and password can be told to the supporter.</summary>
    Online,

    /// <summary>A supporter asks to see the screen: the question is on the screen.</summary>
    Asking,

    /// <summary>The person said yes: the supporter sees the screen (red frame and bar).</summary>
    Watching,

    /// <summary>The connection broke; the ID is kept for two minutes and QuickDesk tries again.</summary>
    Reconnecting,

    /// <summary>The server will not have this program (see <see cref="QuickDeskState.Problem"/>).</summary>
    Failed,

    Stopped,
}

/// <summary>What the window shows. <see cref="ServerName"/> is what the server (or the file name) CALLS itself, cleaned - empty when it says nothing; <see cref="ServerAddress"/> is where it is (the host, punycode for other scripts) and is what the window shows large.</summary>
public sealed record QuickDeskState(
    QuickDeskPhase Phase,
    string ServerName,
    string ServerAddress,
    string? DeskId,
    string Password,
    string? Viewer,
    string? Problem,
    bool Invited)
{
    /// <summary>What the support may do besides looking and steering: the clipboard, the sound, files into the Downloads folder.</summary>
    public QuickDeskShare Share { get; init; } = QuickDeskShare.All;

    /// <summary>The mode of the one who is let in: "view" (only looks) or "control" (steers); null when nobody is.</summary>
    public string? ViewerMode { get; init; }

    /// <summary>What is asked right now ("view" / "control") and whether it is the first question of a session or the request of a watcher to steer; null when nothing is asked.</summary>
    public string? AskedMode { get; init; }

    public Matgate.Agent.Desk.DeskRequestKind? AskedKind { get; init; }

    /// <summary>The watcher asked to steer now and the question is open.</summary>
    public bool ControlRequested { get; init; }

    /// <summary>The ID is this PC's fixed one: the same at every start (the server keeps it; 90 days without use).</summary>
    public bool IdIsFixed { get; init; }

    public int? IdKeptDays { get; init; }

    /// <summary>The fixed ID of this computer is held right now (another program, another user, the installed agent): this start got a random ID that is good for this start only.</summary>
    public bool FixedIdBusy { get; init; }

    /// <summary>The monitor the one who watches sees, in physical pixels (Mat.Agent's <c>DeskHost.ViewedMonitor</c>; step 12): the red frame and the bar go there. Null while nobody watches.</summary>
    public Matgate.Agent.Overlay.OverlayRect? ViewedMonitor { get; init; }

    /// <summary>
    /// Step 13: the one who asks or watches has no account (an anonymous connection: the password and the question always, at most 15 minutes). The window, the question and the bar say
    /// "ANONYME VERBINDUNG" and name him "Anonym" - never <see cref="Viewer"/>.
    /// </summary>
    public bool Anonymous { get; init; }

    /// <summary>Step 13: when the anonymous session that was let in ends by itself (the host's <c>SessionUntil</c>); null while nobody watches or without a limit.</summary>
    public DateTimeOffset? Until { get; init; }

    /// <summary>The name to show for the one who asks or watches: "Anonym" / "Anonymous" for an anonymous one, else <see cref="Viewer"/> ("Jemand" when it is not known).</summary>
    public string ShownViewer => MatDesk.Share.AnonymousWords.Who(Viewer, Anonymous);

    /// <summary>The state of an offer of permanent access; null when this program cannot be asked (no dialog) or nothing happened yet.</summary>
    public QuickDeskPermanent? Permanent { get; init; }

    /// <summary>Step 14 B: the USB devices of the support at this PC (asked, the driver being installed, attached) - "USB: <Name> von <Viewer>" with "Trennen" in the window and the red bar.</summary>
    public IReadOnlyList<DeskUsbDevice> UsbDevices { get; init; } = [];

    /// <summary>Step 14 B: this program takes USB devices (Windows, with a question): the window and the bar show the switch "USB-Geräte".</summary>
    public bool UsbOffered { get; init; }
}

/// <summary>What the person lets the support do besides looking and steering (all allowed to begin with; every use is shown).</summary>
public sealed record QuickDeskShare(bool Clipboard, bool Files, bool Audio, bool Usb = true)
{
    public static readonly QuickDeskShare All = new(true, true, true);
}

/// <summary>
/// Where "Dauerhafter Zugriff" is (docs/matdesk-plan.md, step 11 B), for the window: the question is open (<see cref="DeskPermanentStep.Asking"/> - the dialog has it), the installer runs (the person answers the question for
/// administrator rights), it is done or it failed (<see cref="Result"/> says how, in words).
/// </summary>
public sealed record QuickDeskPermanent(Matgate.Agent.Desk.DeskPermanentStep Step, string? Supporter, Matgate.Agent.Desk.DeskPermanentResult? Result);

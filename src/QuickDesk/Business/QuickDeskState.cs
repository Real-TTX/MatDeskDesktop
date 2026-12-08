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
}

/// <summary>What the person lets the support do besides looking and steering (all allowed to begin with; every use is shown).</summary>
public sealed record QuickDeskShare(bool Clipboard, bool Files, bool Audio)
{
    public static readonly QuickDeskShare All = new(true, true, true);
}

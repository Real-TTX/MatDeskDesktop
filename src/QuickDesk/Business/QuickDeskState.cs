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

/// <summary>What the window shows. <see cref="ServerName"/> is what the server calls itself (or the name in the file's name), <see cref="ServerAddress"/> where it is.</summary>
public sealed record QuickDeskState(
    QuickDeskPhase Phase,
    string ServerName,
    string ServerAddress,
    string? DeskId,
    string Password,
    string? Viewer,
    string? Problem,
    bool Invited);

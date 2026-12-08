using Mat.Remote.Contracts.Desk;

namespace ThixDesk.Core.Models;

/// <summary>
/// The computer a session looks at: its Desk-ID on a server, and the names to show for both. <see cref="Mode"/> is what the user wants of the session -
/// <see cref="DeskModes.Control"/> (the default) or <see cref="DeskModes.View"/> ("Nur ansehen": picture and sound, nothing that reaches the other computer).
/// </summary>
public sealed record DeskTarget(Guid ServerId, string ServerName, string DeskId, string Name)
{
    /// <summary>"123 456 789".</summary>
    public string FormattedId => DeskApi.FormatId(DeskId);

    /// <summary>The name of the other computer; its ID when the server did not tell.</summary>
    public string Title => Name.Length > 0 ? Name : FormattedId;

    /// <summary>What the user wants: "control" (steer, the default) or "view" (watch only).</summary>
    public string Mode { get; init; } = DeskModes.Control;

    public bool WantsView => Mode == DeskModes.View;
}

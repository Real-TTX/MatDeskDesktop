using Mat.Remote.Contracts.Desk;

namespace MatDesk.Core.Models;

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

    /// <summary>What the host is, when the list said so: <c>"quick"</c> (a QuickDesk program) or <c>"device"</c> (an installed agent); null for an ID that was typed (the server answers "not_a_quickdesk" to an offer for a device).</summary>
    public string? HostKind { get; init; }

    /// <summary>
    /// Step 13: connect WITHOUT a sign-in (this computer is not signed in to the server, the server lists <c>anonymous</c>): the session is asked for at <c>POST /api/desk/anonymous</c>
    /// (a new one per connect), runs over the ticket's relay address, always asks the password, and ends after at most 15 minutes. Never to a device of the unattended access.
    /// </summary>
    public bool Anonymous { get; init; }

    /// <summary>
    /// Step 17: the host can only be watched (<see cref="DeskSessionEntry.ViewOnly"/> of the list - QuickDesk on an iPhone or iPad, or learned in the session when the server answered a request for control
    /// with "unsupported"): the session is asked for in "view" and offers no "Steuerung anfordern" (<see cref="Business.DeskHosts"/>).
    /// </summary>
    public bool HostViewOnly { get; init; }

    /// <summary>Step 17: what the host is, when the list said so - <see cref="DeskDevices.Pc"/>, <see cref="DeskDevices.Phone"/> or <see cref="DeskDevices.Tablet"/>; null when not known (a typed ID).</summary>
    public string? HostDevice { get; init; }
}

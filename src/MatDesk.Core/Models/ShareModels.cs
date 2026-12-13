namespace MatDesk.Core.Models;

/// <summary>
/// "Unbeaufsichtigter Zugriff" as this computer has it set up (docs/matdesk-plan.md, step 9.3): the Matgate agent runs here as a service of the
/// system, connected to the server, and the server has this computer as a device of the signed-in user (or of one of their groups) with a fixed Desk-ID.
/// Written only by <see cref="Business.UnattendedAccess"/>; the agent's token is not here (it lives in the agent's own settings, readable by
/// administrators only).
/// </summary>
public sealed record UnattendedAccessState
{
    /// <summary>The server account the device was registered on.</summary>
    public Guid ServerId { get; init; }

    /// <summary>The fixed Desk-ID the server gave this computer (nine digits).</summary>
    public string DeskId { get; init; } = "";

    /// <summary>The name the device has on the server (the name of this computer).</summary>
    public string Name { get; init; } = "";

    /// <summary>"user" - only the account that set it up may connect - or "group".</summary>
    public string Assigned { get; init; } = "user";

    public string? GroupName { get; init; }

    /// <summary>The version of the agent that was installed.</summary>
    public string AgentVersion { get; init; } = "";

    public DateTimeOffset InstalledAt { get; init; }

    /// <summary>
    /// The agent is gone from this computer, but the server could not be told (it was not reachable): the device is still listed there. MatDesk
    /// tries again at its next start and as long as it is not done, the state stays.
    /// </summary>
    public bool ServerRemovalPending { get; init; }
}

/// <summary>What the person lets the one who watches do through "Diesen PC freigeben" besides looking and steering: the clipboard, files into the Downloads folder, the sound, USB devices of the one who steers (step 14 B: each one asked). All on to begin with (like QuickDesk) - every use is shown in the bar and on the page.</summary>
public sealed record ShareAllowance(bool Clipboard = true, bool Files = true, bool Audio = true, bool Usb = true)
{
    public static ShareAllowance All { get; } = new();
}

/// <summary>The invitation MatDesk made for this computer on a server that only takes hosts with one: kept, so that it is not a new one at every start (it lasts a week on the server).</summary>
public sealed record ShareInvite(Guid ServerId, string Code, DateTimeOffset Created);

using Mat.Remote.Contracts.Desk;

namespace MatDesk.Core.Business;

/// <summary>
/// What a host of a list is and what may be done with it (step 17 of docs/thixdesk-plan.md in Matgate: QuickDesk on the iPhone and iPad, Mat.Desk.Server 0.11.0): a PC, a phone or a tablet
/// (<see cref="DeskSessionEntry.Device"/>, <see cref="DeskDevices"/> - an older server or host says nothing: a PC), its system in words (<see cref="DeskSessionEntry.Os"/>: "ios", "android", "windows", "macos",
/// "linux") and whether it can only be watched (<see cref="DeskSessionEntry.ViewOnly"/>: QuickDesk for iOS - no app may steer another one there; the server starts every session of such a host in "view" and
/// answers a request for control itself with "unsupported"). Such a host is offered nothing but "Ansehen": no choice of the mode, no "Steuerung anfordern". The pages ask here; none of it is theirs to decide.
/// </summary>
public static class DeskHosts
{
    /// <summary>The longest system name shown as the server sent it (one that is not known here).</summary>
    public const int MaxOsLength = 24;

    /// <summary>"pc", "phone" or "tablet": anything that is not a phone or a tablet is a PC.</summary>
    public static string DeviceOf(string? device) => DeskDevices.Normalize(device);

    /// <summary>The device of a waiting host.</summary>
    public static string DeviceOf(DeskSessionEntry entry) => DeskDevices.Normalize(entry.Device);

    /// <summary>A phone or a tablet (the list shows the phone's icon and names it).</summary>
    public static bool IsMobile(string? device) => DeskDevices.Normalize(device) is DeskDevices.Phone or DeskDevices.Tablet;

    /// <summary>The system in words: iOS, Android, Windows, macOS, Linux; another word as the server sent it (cleaned, at most <see cref="MaxOsLength"/> characters); empty for none.</summary>
    public static string OsName(string? os) => os?.Trim().ToLowerInvariant() switch
    {
        null or "" => "",
        DeskApi.OsIos => "iOS",
        DeskApi.OsAndroid => "Android",
        "windows" => "Windows",
        "macos" => "macOS",
        "linux" => "Linux",
        _ => QuickDeskName.CleanDisplayName(os) is { } word ? word.Length > MaxOsLength ? word[..MaxOsLength].TrimEnd() : word : "",
    };

    /// <summary>"Handy", "Tablet" or "PC".</summary>
    public static string DeviceName(string? device) => DeskDevices.Normalize(device) switch
    {
        DeskDevices.Phone => T("Handy", "Phone"),
        DeskDevices.Tablet => T("Tablet", "Tablet"),
        _ => T("PC", "PC"),
    };

    /// <summary>What a row says about the host: its system for a PC ("Windows"), the kind and the system for a phone or a tablet ("Handy · iOS"); empty when nothing is known.</summary>
    public static string Describe(string? os, string? device)
    {
        var system = OsName(os);
        if (!IsMobile(device))
        {
            return system;
        }

        return system.Length > 0 ? $"{DeviceName(device)} · {system}" : DeviceName(device);
    }

    /// <summary>The modes a host is offered in: only "view" for one that can only be watched; both where it can be asked for "view"; else only "control" (an older program on the other side).</summary>
    public static IReadOnlyList<string> Modes(bool viewOnly, bool canView) =>
        viewOnly ? [DeskModes.View] : canView ? [DeskModes.Control, DeskModes.View] : [DeskModes.Control];

    /// <summary>The mode a connection is asked in: the wish - but always "view" for a host that can only be watched (there is no choice; the server would hold it to "view" anyway).</summary>
    public static string ModeFor(string? wanted, bool viewOnly) => viewOnly ? DeskModes.View : DeskModes.Normalize(wanted);

    /// <summary>
    /// The list says that the host cannot hold "Nur ansehen" (an older program) while "view" is wanted: said at once instead of after a round trip. Never for a host that can only be watched -
    /// watching is all it does. <paramref name="hostCanView"/> null: not known (a typed ID, a favourite nobody listed) - the host is asked.
    /// </summary>
    public static bool CannotView(string mode, bool? hostCanView, bool viewOnly) => mode == DeskModes.View && hostCanView == false && !viewOnly;

    /// <summary>Whether "Steuerung anfordern" is offered in a session that watches: not to a host that can only be watched.</summary>
    public static bool CanRequestControl(bool viewOnly) => !viewOnly;

    /// <summary>Whether "Dauerhaften Zugriff anbieten" fits the host: not a phone or a tablet and not a host that can only be watched (the agent of the unattended access runs on a PC only).</summary>
    public static bool CanOfferPermanent(string? device, bool viewOnly) => !IsMobile(device) && !viewOnly;

    /// <summary>
    /// What an answer to "Steuerung anfordern" tells about the host: "unsupported" comes from the server only for a host that cannot be asked (step 17: one that can only be watched; an older program
    /// that does not know the modes never watches) - the session offers no request any more.
    /// </summary>
    public static bool ShowsViewOnly(DeskModeChange change) => change.Reason == DeskModeReasons.Unsupported;

    // ---- the words ----

    /// <summary>The badge of a host that can only be watched.</summary>
    public static string ViewOnlyBadge => T("Nur ansehen", "View only");

    /// <summary>Its tip: why there is nothing but watching.</summary>
    public static string ViewOnlyTip => T("Dieses Gerät kann man nur ansehen – sein System lässt keine Fernsteuerung zu. Maus und Tastatur erreichen es nicht.",
        "This device can only be viewed – its system does not allow remote control. Mouse and keyboard do not reach it.");

    /// <summary>What a session says when the server answers a request for control with "unsupported" (instead of an error).</summary>
    public static string OnlyView => T("Dieses Gerät kann man nur ansehen.", "This device can only be viewed.");

    /// <summary>
    /// Whether a session without a picture is known to wait for the person at the other side: a phone or a tablet (or a host that can only be watched) sends its picture only after the person shared
    /// the screen there - allowing the session is not enough. Any other host sends it by itself.
    /// </summary>
    public static bool WaitsForSharing(string? device, bool viewOnly) => IsMobile(device) || viewOnly;

    /// <summary>What a session says that is open but has no picture yet (one line, owner 22.12.2026).</summary>
    public static string NoPictureTitle(string? device, bool viewOnly) => !WaitsForSharing(device, viewOnly)
        ? T("Warte auf das Bild …", "Waiting for the picture…")
        : DeskDevices.Normalize(device) switch
        {
            DeskDevices.Phone => T("Warte auf die Freigabe am Handy …", "Waiting for the phone to share its screen…"),
            DeskDevices.Tablet => T("Warte auf die Freigabe am Tablet …", "Waiting for the tablet to share its screen…"),
            _ => T("Warte auf die Freigabe am anderen Gerät …", "Waiting for the other device to share its screen…"),
        };

    /// <summary>The one action for such a host.</summary>
    public static string ViewAction => T("Ansehen", "View");
}

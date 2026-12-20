using Mat.Remote.Contracts.Desk;

namespace MatDesk.Core.Business;

/// <summary>How an offer of permanent access ("Dauerhaften Zugriff anbieten", step 11 B) is told to the supporter: the words of Matgate's browser page (<c>perm*</c> in AgentScreenPage), German.</summary>
public static class DeskPermanentWords
{
    public static string Offer => T("Dauerhaften Zugriff anbieten", "Offer permanent access");

    public static string Waiting => T("Angebot gemacht …", "Offer made …");

    /// <summary>What the viewer says while the offer is open: the host holds the session to "view" (core: <c>DeskPermanentHost.InputPaused</c>) until the customer has answered and the setup is over - mouse and keys go nowhere.</summary>
    public static string InputPaused => T("Eingaben pausiert, bis der Kunde antwortet.", "Input paused until the customer answers.");

    /// <summary>The offer is still on its way: asked, granted or registered - another one cannot be made yet.</summary>
    public static bool IsOpen(string state) => state is DeskPermanentStates.Asked or DeskPermanentStates.Granted or DeskPermanentStates.Registered;

    /// <summary>The offer ended badly or was turned down (the line is a warning, not a success).</summary>
    public static bool IsBad(string state) => state is DeskPermanentStates.Declined or DeskPermanentStates.Timeout or DeskPermanentStates.Failed or DeskPermanentStates.Refused;

    /// <summary>The line under the bar: where the offer is; while it is open (asked, granted, registered) it also says that input is paused.</summary>
    public static string Of(DeskPermanentState state) => IsOpen(state.State) ? Where(state) + " " + InputPaused : Where(state);

    private static string Where(DeskPermanentState state) => state.State switch
    {
        DeskPermanentStates.Asked => T("Die Frage steht auf dem Bildschirm des Kunden – warte auf die Antwort …", "The question is on the customer’s screen – waiting for the answer …"),
        DeskPermanentStates.Granted => T("Der Kunde hat zugestimmt – der Zugriff wird auf dem PC eingerichtet …", "The customer agreed – the access is being set up on the PC …"),
        DeskPermanentStates.Registered => T("Der dauerhafte Zugriff wird installiert …", "Installing permanent access …"),
        DeskPermanentStates.Done => T("Dauerhafter Zugriff ist eingerichtet. Der PC steht jetzt in „Meine Computer“.", "Permanent access is set up. The PC is now in “My computers”."),
        DeskPermanentStates.Declined => T("Der Kunde hat abgelehnt.", "The customer declined."),
        DeskPermanentStates.Timeout => T("Am PC hat niemand geantwortet.", "Nobody at the PC answered."),
        DeskPermanentStates.Failed => Failure(state.Reason),
        DeskPermanentStates.Refused => Refusal(state.Reason),
        _ => "",
    };

    private static string Failure(string? reason) => reason switch
    {
        "cancelled" => T("Der Kunde hat die Installation nicht zugelassen (die Rückfrage nach Administratorrechten wurde abgebrochen). Es ist nichts zurückgeblieben.",
            "The customer did not allow the installation (the request for administrator rights was cancelled). Nothing was left behind."),
        "session_ended" => T("Die Sitzung endete, bevor die Installation fertig war.", "The session ended before the installation was finished."),
        "off" => Refusal("off"),
        "limit" => Refusal("limit"),
        "not_allowed" => Refusal("not_allowed"),
        _ => T("Die Installation auf dem PC ist fehlgeschlagen – es ist nichts zurückgeblieben.", "The installation on the PC failed – nothing was left behind."),
    };

    private static string Refusal(string? reason) => reason switch
    {
        DeskPermanentRefusals.Off => T("Dauerhafter Zugriff aus QuickDesk ist auf diesem Server ausgeschaltet.", "Permanent access from QuickDesk is switched off on this server."),
        DeskPermanentRefusals.NotSupported => T("Dieser Server richtet keine Geräte ein.", "This server does not set up devices."),
        DeskPermanentRefusals.NotAQuickDesk => T("Nur einer QuickDesk-Sitzung lässt sich dauerhafter Zugriff anbieten.", "Permanent access can only be offered in a QuickDesk session."),
        DeskPermanentRefusals.HostUnsupported => T("Diese QuickDesk-Version ist zu alt, um gefragt zu werden.", "This QuickDesk version is too old to be asked."),
        DeskPermanentRefusals.NoPcKey => T("Dieser PC nennt keine Maschinen-ID – der dauerhafte Zugriff ließe sich nicht an ihn binden.",
            "This PC gives no machine ID – permanent access could not be bound to it."),
        DeskPermanentRefusals.NotAllowed => T("Dein Konto darf keine Geräte einrichten.", "Your account may not set up devices."),
        DeskPermanentRefusals.Limit => T("Dieses Konto hat so viele Geräte, wie es haben darf.", "This account has as many devices as it may have."),
        DeskPermanentRefusals.Pending => T("Am PC steht schon eine Frage.", "A question is already open at the PC."),
        DeskPermanentRefusals.Pause => T("Der Kunde hat eben abgelehnt – später noch einmal versuchen.", "The customer just declined – try again later."),
        DeskPermanentRefusals.TooMany => T("Zu viele Angebote – später noch einmal versuchen.", "Too many offers – try again later."),
        DeskPermanentRefusals.NotAccepted => T("Die Sitzung ist noch nicht offen.", "The session is not open yet."),
        _ => T("Das Angebot ging nicht durch.", "The offer did not go through."),
    };
}

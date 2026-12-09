using Mat.Remote.Contracts.Desk;

namespace ThixDesk.Core.Business;

/// <summary>How an offer of permanent access ("Dauerhaften Zugriff anbieten", step 11 B) is told to the supporter: the words of Matgate's browser page (<c>perm*</c> in AgentScreenPage), German.</summary>
public static class DeskPermanentWords
{
    public const string Offer = "Dauerhaften Zugriff anbieten";

    public const string Waiting = "Angebot gemacht …";

    /// <summary>What the viewer says while the offer is open: the host holds the session to "view" (core: <c>DeskPermanentHost.InputPaused</c>) until the customer has answered and the setup is over - mouse and keys go nowhere.</summary>
    public const string InputPaused = "Eingaben pausiert, bis der Kunde antwortet.";

    /// <summary>The offer is still on its way: asked, granted or registered - another one cannot be made yet.</summary>
    public static bool IsOpen(string state) => state is DeskPermanentStates.Asked or DeskPermanentStates.Granted or DeskPermanentStates.Registered;

    /// <summary>The offer ended badly or was turned down (the line is a warning, not a success).</summary>
    public static bool IsBad(string state) => state is DeskPermanentStates.Declined or DeskPermanentStates.Timeout or DeskPermanentStates.Failed or DeskPermanentStates.Refused;

    /// <summary>The line under the bar: where the offer is; while it is open (asked, granted, registered) it also says that input is paused.</summary>
    public static string Of(DeskPermanentState state) => IsOpen(state.State) ? Where(state) + " " + InputPaused : Where(state);

    private static string Where(DeskPermanentState state) => state.State switch
    {
        DeskPermanentStates.Asked => "Die Frage steht auf dem Bildschirm des Kunden – warte auf die Antwort …",
        DeskPermanentStates.Granted => "Der Kunde hat zugestimmt – der Zugriff wird auf dem PC eingerichtet …",
        DeskPermanentStates.Registered => "Der dauerhafte Zugriff wird installiert …",
        DeskPermanentStates.Done => "Dauerhafter Zugriff ist eingerichtet. Der PC steht jetzt in „Meine Computer“.",
        DeskPermanentStates.Declined => "Der Kunde hat abgelehnt.",
        DeskPermanentStates.Timeout => "Am PC hat niemand geantwortet.",
        DeskPermanentStates.Failed => Failure(state.Reason),
        DeskPermanentStates.Refused => Refusal(state.Reason),
        _ => "",
    };

    private static string Failure(string? reason) => reason switch
    {
        "cancelled" => "Der Kunde hat die Installation nicht zugelassen (die Rückfrage nach Administratorrechten wurde abgebrochen). Es ist nichts zurückgeblieben.",
        "session_ended" => "Die Sitzung endete, bevor die Installation fertig war.",
        "off" => Refusal("off"),
        "limit" => Refusal("limit"),
        "not_allowed" => Refusal("not_allowed"),
        _ => "Die Installation auf dem PC ist fehlgeschlagen – es ist nichts zurückgeblieben.",
    };

    private static string Refusal(string? reason) => reason switch
    {
        DeskPermanentRefusals.Off => "Dauerhafter Zugriff aus QuickDesk ist auf diesem Server ausgeschaltet.",
        DeskPermanentRefusals.NotSupported => "Dieser Server richtet keine Geräte ein.",
        DeskPermanentRefusals.NotAQuickDesk => "Nur einer QuickDesk-Sitzung lässt sich dauerhafter Zugriff anbieten.",
        DeskPermanentRefusals.HostUnsupported => "Diese QuickDesk-Version ist zu alt, um gefragt zu werden.",
        DeskPermanentRefusals.NoPcKey => "Dieser PC nennt keine Maschinen-ID – der dauerhafte Zugriff ließe sich nicht an ihn binden.",
        DeskPermanentRefusals.NotAllowed => "Dein Konto darf keine Geräte einrichten.",
        DeskPermanentRefusals.Limit => "Dieses Konto hat so viele Geräte, wie es haben darf.",
        DeskPermanentRefusals.Pending => "Am PC steht schon eine Frage.",
        DeskPermanentRefusals.Pause => "Der Kunde hat eben abgelehnt – später noch einmal versuchen.",
        DeskPermanentRefusals.TooMany => "Zu viele Angebote – später noch einmal versuchen.",
        DeskPermanentRefusals.NotAccepted => "Die Sitzung ist noch nicht offen.",
        _ => "Das Angebot ging nicht durch.",
    };
}

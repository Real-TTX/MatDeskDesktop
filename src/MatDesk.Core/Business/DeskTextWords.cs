using Mat.Remote.Contracts.Desk;

namespace MatDesk.Core.Business;

/// <summary>The words of the texts of a session (step 17 C), those of Matgate's browser page (<c>text*</c> in AgentScreenPage).</summary>
public static class DeskTextWords
{
    public static string Button => T("Text senden", "Send text");

    public static string Title => T("Text senden und empfangen", "Send and receive text");

    public static string Placeholder => T("Text für das andere Gerät", "Text for the other device");

    public static string Send => T("Senden", "Send");

    public static string SendAgain => T("Erneut senden", "Send again");

    public static string Copy => T("Kopieren", "Copy");

    public static string Copied => T("Kopiert", "Copied");

    public static string From => T("Vom anderen Gerät", "From the other device");

    public static string Sending => T("Wird gesendet …", "Sending …");

    public static string Arrived => T("Angekommen", "Arrived");

    /// <summary>How much of a text is over the limit; empty when it fits.</summary>
    public static string TooMuch(int length) => length > DeskTexts.MaxLength ? F("{0} Zeichen zu viel", "{0} characters too many", length - DeskTexts.MaxLength) : "";

    /// <summary>Why a text did not arrive.</summary>
    public static string Failed(string? reason) => reason switch
    {
        DeskTextRefusals.Unsupported => T("Die App dort kennt das noch nicht. Bitte aktualisieren.", "The app over there does not know this yet. Please update it."),
        DeskTextRefusals.NotAccepted => T("Die Sitzung ist noch nicht zugelassen.", "The session is not accepted yet."),
        DeskTextRefusals.Empty => T("Der Text ist leer.", "The text is empty."),
        DeskTextRefusals.TooLong => T("Der Text ist zu lang.", "The text is too long."),
        DeskTextRefusals.TooMany => T("Zu viele Texte auf einmal. Bitte einen Moment warten.", "Too many texts at once. Please wait a moment."),
        _ => T("Nicht angekommen.", "Did not arrive."),
    };
}

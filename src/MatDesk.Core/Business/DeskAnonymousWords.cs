using System.Net;
using Mat.Remote.Contracts.Desk;

namespace MatDesk.Core.Business;

/// <summary>
/// The viewer's words of an anonymous connection (docs/thixdesk-plan.md, step 13 A): MatDesk connects WITHOUT a sign-in when the server lists <c>anonymous</c> - always with the password and
/// the question at the other PC, at most 15 minutes, then "Neu verbinden". German like the rest of the viewer (the words at the PC are <c>AnonymousWords</c> of src/Shared/Share).
/// </summary>
public static class DeskAnonymousWords
{
    /// <summary>The pill of the session bar: "Anonym · noch 12:41" (just "Anonym" until the other PC said yes).</summary>
    public static string Pill(DateTimeOffset? until, DateTimeOffset now) => until is { } end ? $"Anonym · noch {Minutes(end - now)}" : "Anonym";

    /// <summary>The tip of the pill.</summary>
    public const string PillTip = "Anonyme Verbindung ohne Anmeldung: sie endet nach höchstens 15 Minuten, danach „Neu verbinden“ (mit Kennwort und Nachfrage).";

    /// <summary>The end of an anonymous session after its time (<c>screen.ended { reason: "time_limit" }</c>).</summary>
    public const string TimeLimitEnded = "Die anonyme Verbindung endet nach 15 Minuten.";

    /// <summary>The title of that end state.</summary>
    public const string TimeLimitTitle = "Zeit abgelaufen";

    /// <summary>"12:41": minutes and seconds left (a started second counts, never below 0:00).</summary>
    public static string Minutes(TimeSpan left)
    {
        var seconds = left <= TimeSpan.Zero ? 0 : (long)Math.Ceiling(left.TotalSeconds);
        return seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}" : $"{seconds / 60}:{seconds % 60:00}";
    }

    /// <summary>What a refusal of <c>POST /api/desk/anonymous</c> means (<see cref="AnonymousErrors"/>), in words.</summary>
    public static string Refusal(string? error, HttpStatusCode status, string serverName) => error switch
    {
        AnonymousErrors.UnknownId => "Kein Computer mit dieser ID ist gerade online.",
        AnonymousErrors.Off => $"„{serverName}“ lässt keine anonymen Verbindungen zu – melde dich an, dann kannst du verbinden.",
        AnonymousErrors.NotAnonymous => $"Dieser Computer ist ein Gerät des unbeaufsichtigten Zugriffs – dafür musst du bei „{serverName}“ angemeldet sein.",
        AnonymousErrors.HostTooOld => "Das Programm am anderen PC ist zu alt für anonyme Verbindungen.",
        AnonymousErrors.Busy => "Mit diesem Computer ist gerade schon jemand verbunden.",
        AnonymousErrors.TooMany => "Zu viele Verbindungsversuche in kurzer Zeit – bitte in ein paar Minuten noch einmal.",
        _ => status switch
        {
            HttpStatusCode.NotFound => $"„{serverName}“ kennt keine anonymen Verbindungen.",
            HttpStatusCode.TooManyRequests => "Zu viele Verbindungsversuche in kurzer Zeit – bitte in ein paar Minuten noch einmal.",
            _ => $"„{serverName}“ hat die anonyme Verbindung abgelehnt ({(int)status}).",
        },
    };

    /// <summary>The socket of an anonymous session was refused (the relay node or the server): the ticket is used once and runs out after a minute - connecting again asks for a new one.</summary>
    public static string SocketRefusal(HttpStatusCode status, string serverName) => status switch
    {
        HttpStatusCode.Unauthorized => "Die Freigabe für diese anonyme Verbindung ist abgelaufen – bitte neu verbinden.",
        0 => $"Die Weiterleitung von „{serverName}“ ist nicht erreichbar.",
        _ => $"Die Weiterleitung von „{serverName}“ hat die Verbindung abgelehnt ({(int)status}).",
    };

    /// <summary>
    /// Why the start page cannot connect without a sign-in: the server does not allow anonymous connections, or the computer is a device of the unattended access (a device needs a sign-in).
    /// </summary>
    public static string NotSignedIn(string serverName, bool serverAllowsAnonymous, bool isDevice) =>
        $"Dieser Computer ist bei „{serverName}“ nicht angemeldet. Melde dich an, dann kannst du verbinden"
        + (isDevice && serverAllowsAnonymous
            ? " – ein Gerät des unbeaufsichtigten Zugriffs braucht immer eine Anmeldung."
            : $" – „{serverName}“ lässt keine anonymen Verbindungen zu.");
}

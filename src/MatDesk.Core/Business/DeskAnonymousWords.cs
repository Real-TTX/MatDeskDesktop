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
    public static string Pill(DateTimeOffset? until, DateTimeOffset now) => until is { } end ? F("Anonym · noch {0}", "Anonymous · {0} left", Minutes(end - now)) : T("Anonym", "Anonymous");

    /// <summary>The tip of the pill.</summary>
    public static string PillTip => T("Anonyme Verbindung ohne Anmeldung: sie endet nach höchstens 15 Minuten, danach „Neu verbinden“ (mit Kennwort und Nachfrage).",
        "Anonymous connection without signing in: it ends after 15 minutes at most, then “Reconnect” (with the password and the question again).");

    /// <summary>The end of an anonymous session after its time (<c>screen.ended { reason: "time_limit" }</c>).</summary>
    public static string TimeLimitEnded => T("Die anonyme Verbindung endet nach 15 Minuten.", "The anonymous connection ends after 15 minutes.");

    /// <summary>The title of that end state.</summary>
    public static string TimeLimitTitle => T("Zeit abgelaufen", "Time is up");

    /// <summary>"12:41": minutes and seconds left (a started second counts, never below 0:00).</summary>
    public static string Minutes(TimeSpan left)
    {
        var seconds = left <= TimeSpan.Zero ? 0 : (long)Math.Ceiling(left.TotalSeconds);
        return seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}" : $"{seconds / 60}:{seconds % 60:00}";
    }

    /// <summary>What a refusal of <c>POST /api/desk/anonymous</c> means (<see cref="AnonymousErrors"/>), in words.</summary>
    public static string Refusal(string? error, HttpStatusCode status, string serverName) => error switch
    {
        AnonymousErrors.UnknownId => T("Kein Computer mit dieser ID ist gerade online.", "No computer with this ID is online right now."),
        AnonymousErrors.Off => F("„{0}“ lässt keine anonymen Verbindungen zu – melde dich an, dann kannst du verbinden.",
            "“{0}” does not allow anonymous connections – sign in, then you can connect.", serverName),
        AnonymousErrors.NotAnonymous => F("Dieser Computer ist ein Gerät des unbeaufsichtigten Zugriffs – dafür musst du bei „{0}“ angemeldet sein.",
            "This computer is a device of unattended access – for that you must be signed in to “{0}”.", serverName),
        AnonymousErrors.HostTooOld => T("Das Programm am anderen PC ist zu alt für anonyme Verbindungen.", "The program on the other PC is too old for anonymous connections."),
        AnonymousErrors.Busy => T("Mit diesem Computer ist gerade schon jemand verbunden.", "Someone is already connected to this computer."),
        AnonymousErrors.TooMany => T("Zu viele Verbindungsversuche in kurzer Zeit – bitte in ein paar Minuten noch einmal.", "Too many connection attempts in a short time – please try again in a few minutes."),
        _ => status switch
        {
            HttpStatusCode.NotFound => F("„{0}“ kennt keine anonymen Verbindungen.", "“{0}” does not know anonymous connections.", serverName),
            HttpStatusCode.TooManyRequests => T("Zu viele Verbindungsversuche in kurzer Zeit – bitte in ein paar Minuten noch einmal.", "Too many connection attempts in a short time – please try again in a few minutes."),
            _ => F("„{0}“ hat die anonyme Verbindung abgelehnt ({1}).", "“{0}” refused the anonymous connection ({1}).", serverName, (int)status),
        },
    };

    /// <summary>The socket of an anonymous session was refused (the relay node or the server): the ticket is used once and runs out after a minute - connecting again asks for a new one.</summary>
    public static string SocketRefusal(HttpStatusCode status, string serverName) => status switch
    {
        HttpStatusCode.Unauthorized => T("Die Freigabe für diese anonyme Verbindung ist abgelaufen – bitte neu verbinden.", "The permission for this anonymous connection has expired – please reconnect."),
        0 => F("Die Weiterleitung von „{0}“ ist nicht erreichbar.", "The relay of “{0}” cannot be reached.", serverName),
        _ => F("Die Weiterleitung von „{0}“ hat die Verbindung abgelehnt ({1}).", "The relay of “{0}” refused the connection ({1}).", serverName, (int)status),
    };

    /// <summary>
    /// Why the start page cannot connect without a sign-in: the server does not allow anonymous connections, or the computer is a device of the unattended access (a device needs a sign-in).
    /// </summary>
    public static string NotSignedIn(string serverName, bool serverAllowsAnonymous, bool isDevice) =>
        F("Dieser Computer ist bei „{0}“ nicht angemeldet. Melde dich an, dann kannst du verbinden", "This computer is not signed in to “{0}”. Sign in, then you can connect", serverName)
        + (isDevice && serverAllowsAnonymous
            ? T(" – ein Gerät des unbeaufsichtigten Zugriffs braucht immer eine Anmeldung.", " – a device of unattended access always needs a sign-in.")
            : F(" – „{0}“ lässt keine anonymen Verbindungen zu.", " – “{0}” does not allow anonymous connections.", serverName));
}

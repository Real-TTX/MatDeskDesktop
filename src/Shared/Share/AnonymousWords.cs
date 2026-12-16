using System.Globalization;

namespace MatDesk.Share;

/// <summary>
/// The words of an anonymous connection at the PC (docs/thixdesk-plan.md, step 13 A): a viewer WITHOUT an account, always with the password and the question, at most 15 minutes. The owner:
/// "es wird ANONYME VERBINDUNG bzw in Englisch eingeblendet beim Empfänger" - so these words follow the language of the system (<see cref="CultureInfo.CurrentUICulture"/>: German for "de",
/// else English), while the rest of the windows stays German. The name of the viewer is ALWAYS <see cref="Name"/>, never a name the viewer chose ("Microsoft Support"). Shared by QuickDesk and
/// "Diesen PC freigeben" (the question, the red bar, the window, the page, the tray).
/// </summary>
public static class AnonymousWords
{
    /// <summary>The clock the countdown runs on (tests set another one). The host's <c>SessionUntil</c> is a moment of this computer's clock.</summary>
    internal static Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;

    /// <summary>True when the system speaks German.</summary>
    public static bool IsGerman => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de";

    /// <summary>"ANONYME VERBINDUNG" / "ANONYMOUS CONNECTION": the banner of the question and the first words of the red bar.</summary>
    public static string Banner => IsGerman ? "ANONYME VERBINDUNG" : "ANONYMOUS CONNECTION";

    /// <summary>"Anonym" / "Anonymous": the viewer's name wherever it is shown.</summary>
    public static string Name => IsGerman ? "Anonym" : "Anonymous";

    /// <summary>The note of the question: the person has no account, the connection ends after at most 15 minutes.</summary>
    public static string LimitNote => IsGerman
        ? "Diese Person hat kein Konto beim Server. Die Verbindung endet nach höchstens 15 Minuten."
        : "This person has no account on the server. The connection ends after at most 15 minutes.";

    /// <summary>The time that is left until <paramref name="until"/>: "noch 12:41" / "12:41 left" (never below 0:00).</summary>
    public static string Left(DateTimeOffset until) => Left(until - Clock());

    public static string Left(TimeSpan left) => IsGerman ? $"noch {Minutes(left)}" : $"{Minutes(left)} left";

    /// <summary>"12:41" - minutes and seconds (hours in front only when there are some).</summary>
    public static string Minutes(TimeSpan left)
    {
        if (left < TimeSpan.Zero)
        {
            left = TimeSpan.Zero;
        }

        // a started second still counts: 12:40.3 left reads "12:41", and 0:00 is shown only when the time is really up
        var seconds = (long)Math.Ceiling(left.TotalSeconds);
        return seconds >= 3600
            ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}"
            : $"{seconds / 60}:{seconds % 60:00}";
    }

    /// <summary>"ANONYME VERBINDUNG · noch 12:41" (only the banner while the time is not known yet - before the yes).</summary>
    public static string Headline(DateTimeOffset? until) => until is { } end ? $"{Banner} · {Left(end)}" : Banner;

    /// <summary>The name to show for a viewer: <see cref="Name"/> for an anonymous one (whatever the server said), else the viewer's name, else <paramref name="nobody"/>.</summary>
    public static string Who(string? viewer, bool anonymous, string? nobody = null) =>
        anonymous ? Name : string.IsNullOrWhiteSpace(viewer) ? nobody ?? Nobody : viewer;

    /// <summary>"Jemand" / "Someone": a viewer whose name is not known.</summary>
    public static string Nobody => IsGerman ? "Jemand" : "Someone";

    /// <summary>The name with the time that is left, where a running session is named in a short line: "Anonym (noch 12:41)"; just the name when the session is not anonymous.</summary>
    public static string WhoWithTime(string? viewer, bool anonymous, DateTimeOffset? until, string? nobody = null) =>
        anonymous && until is { } end ? $"{Name} ({Left(end)})" : Who(viewer, anonymous, nobody);
}

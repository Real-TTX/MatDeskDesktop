using System.Net.Http.Json;
using System.Reflection;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business;

namespace QuickDesk.Business;

/// <summary>What QuickDesk knows around the host: its version, where it was started from (the file name), what the server calls itself, how the typed address is read, the words of a problem.</summary>
public static class QuickDeskInfo
{
    public static string Version { get; } = typeof(QuickDeskInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

    /// <summary>The server, the invitation and the name of the support from the name of the file QuickDesk runs from; null when the name carries none.</summary>
    public static QuickDeskName? FromOwnName() =>
        QuickDeskName.TryParse(QuickDeskName.OwnFileName(Environment.ProcessPath, AppContext.BaseDirectory), out var name) ? name : null;

    /// <summary>
    /// What a person typed as "Adresse Ihres Supports": <c>desk.example.com</c>, <c>https://desk.example.com/</c>, <c>localhost:7000</c>. Without a scheme it is https
    /// (http for this computer). Null when it is no address a host may use.
    /// </summary>
    public static QuickDeskName? FromTypedAddress(string? text)
    {
        var typed = (text ?? "").Trim();
        if (typed.Length == 0 || typed.Contains(' '))
        {
            return null;
        }

        if (!typed.Contains("://", StringComparison.Ordinal))
        {
            var host = typed.Split('/', ':')[0];
            var local = host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (System.Net.IPAddress.TryParse(host, out var ip) && System.Net.IPAddress.IsLoopback(ip));
            typed = (local ? "http://" : "https://") + typed;
        }

        return Uri.TryCreate(typed, UriKind.Absolute, out var server) && QuickDeskName.IsAllowedServer(server)
            ? QuickDeskName.Create(server, null, null)
            : null;
    }

    /// <summary>
    /// "desk.example.com" or "localhost:18300": where the server is, to be read at a glance - the one thing on the screen that nobody can choose freely, so it is shown the way it is
    /// reached: a name with letters of other scripts as punycode (<c>xn--...</c>; "micr&#x043E;soft.com" with a Cyrillic o would look like the real one), and without a path (a
    /// path after the host is easily mistaken for part of it).
    /// </summary>
    public static string AddressOf(Uri server) => server.IsDefaultPort ? server.IdnHost : $"{server.IdnHost}:{server.Port}";

    /// <summary>What the server calls itself (<c>/app/api/desk/info</c>); null when it does not answer or does not speak the Desk-API.</summary>
    public static async Task<DeskInfo?> LookUpAsync(Uri server, CancellationToken cancellationToken, HttpMessageHandler? handler = null)
    {
        try
        {
            using var http = new HttpClient(handler ?? new SocketsHttpHandler(), disposeHandler: handler is null) { Timeout = TimeSpan.FromSeconds(6) };
            var address = new UriBuilder(server) { Path = server.AbsolutePath.TrimEnd('/') + DeskApi.InfoPath, Query = "" }.Uri;
            var info = await http.GetFromJsonAsync<DeskInfo>(address, DeskApi.Json, cancellationToken);
            return info is { Api: >= 1 } ? info : null;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>What to say under the ID when the fixed ID of this computer is held by another connection and this start took a random one (<see cref="QuickDeskState.FixedIdBusy"/>).</summary>
    public static string FixedIdBusyText => T("Die feste ID dieses Computers ist gerade belegt (anderes Programm, anderer Benutzer oder der installierte Agent) – diese ID gilt nur für diesen Start.", "This computer’s fixed ID is in use right now (another program, another user or the installed agent) – this ID only applies to this start.");

    /// <summary>The server's word when it takes QuickDesk only with an invitation (<c>403 invite_required</c> of <c>POST /api/desk/quick</c>; Mat.Desk.Server / Matgate).</summary>
    public const string InviteRequired = "invite_required";

    /// <summary>What the window says then where "Andere Adresse" is offered (the master, a typed address): in plain words, with the way out.</summary>
    public static string InviteRequiredText => T("Dieser Server lässt QuickDesk nur mit Einladung zu. Bitten Sie Ihren Support um einen Einladungslink oder geben Sie eine andere Adresse ein.", "This server only accepts QuickDesk with an invitation. Ask your support for an invitation link or enter another address.");

    /// <summary>The same where no other address can be chosen (a server from the file name or <c>--server</c>): no way out that is not there.</summary>
    public static string InviteRequiredAskSupportText => T("Dieser Server lässt QuickDesk nur mit Einladung zu. Bitten Sie Ihren Support um einen Einladungslink.", "This server only accepts QuickDesk with an invitation. Ask your support for an invitation link.");

    /// <summary>The problem as the window shows it: the invite-only refusal names "eine andere Adresse" only when the window offers "Andere Adresse".</summary>
    public static string? ProblemForWindow(string? problem, bool otherAddressOffered) =>
        !otherAddressOffered && problem == InviteRequiredText ? InviteRequiredAskSupportText : problem;

    /// <summary>The server's word for a problem, in the person's words; null when there is none to say.</summary>
    public static string? ProblemText(string? problem, QuickDeskPhase phase, bool link = false)
    {
        if (string.IsNullOrEmpty(problem) || phase is QuickDeskPhase.Online or QuickDeskPhase.Asking or QuickDeskPhase.Watching)
        {
            return null;
        }

        return problem switch
        {
            "quickdesk_off" => T("Dieser Server nimmt keine QuickDesk-Programme an. Bitten Sie Ihren Support um eine andere Möglichkeit.", "This server does not accept QuickDesk programs. Ask your support for another way."),
            // the server takes QuickDesk only with an invitation (QuickDesk mode "invite") and this one has none - the master without an address in the file name, or a typed address: 403, no retry
            // (where the window offers no other address it says InviteRequiredAskSupportText instead, ProblemForWindow)
            InviteRequired => InviteRequiredText,
            "invite_unknown" when link => T("Dieser Link ist unbekannt oder abgeschaltet. Bitten Sie Ihren Support um einen neuen Link.", "This link is unknown or has been switched off. Ask your support for a new link."),
            "invite_unknown" => T("Die Einladung ist unbekannt oder abgelaufen. Bitten Sie Ihren Support um einen neuen Link.", "The invitation is unknown or has expired. Ask your support for a new link."),
            // step 16: the server's administrator blocked the organisation behind the invitation or the link
            QuickErrors.OrganisationBlocked => T("Der Betreiber dieses Servers hat diesen Zugang gesperrt. Lassen Sie niemanden auf Ihren PC, bevor Sie mit Ihrem Support gesprochen haben.", "The operator of this server has blocked this access. Don’t let anyone onto your PC before you have talked to your support."),
            "unreachable" => T("Der Server ist nicht erreichbar. QuickDesk versucht es weiter – prüfen Sie Ihre Internetverbindung.", "The server can’t be reached. QuickDesk keeps trying – check your internet connection."),
            "too_many_requests" => T("Der Server ist gerade beschäftigt. QuickDesk versucht es gleich noch einmal.", "The server is busy right now. QuickDesk will try again shortly."),
            "too_many_hosts" => T("Der Server hat im Moment keinen Platz. QuickDesk versucht es gleich noch einmal.", "The server has no room at the moment. QuickDesk will try again shortly."),
            QuickErrors.BadPcKey => T("Der Server hat den Schlüssel dieses Computers nicht angenommen. QuickDesk versucht es weiter.", "The server did not accept this computer’s key. QuickDesk keeps trying."),
            _ => F("Der Server hat QuickDesk abgewiesen ({0}).", "The server refused QuickDesk ({0}).", problem),
        };
    }
}

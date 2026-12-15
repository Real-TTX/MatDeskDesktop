using Mat.Remote.Contracts.Desk;

namespace MatDesk.Core.Business;

/// <summary>
/// Step 16 (docs/thixdesk-plan.md, "Warteschlange"): what the waiting list says of a host that another supporter of the organisation took - the shown name of the one who is connected or has
/// been asking for at most 30 seconds (<see cref="DeskSessionEntry.TakenBy"/>), so that two supporters do not call the same customer. A name the server passes on is cleaned like every
/// name somebody else chose.
/// </summary>
public static class DeskQueueWords
{
    /// <summary>"übernommen von Anna Schmidt"; null when nobody took it (or an older server says nothing).</summary>
    public static string? TakenBy(DeskSessionEntry entry) =>
        QuickDeskName.CleanDisplayName(entry.TakenBy) is { } who ? $"übernommen von {who}" : null;

    /// <summary>The tip of that mark: what the other supporter does right now.</summary>
    public static string TakenByTip(DeskSessionEntry entry) => entry.ActiveMode switch
    {
        DeskModes.View => "Wird gerade angesehen.",
        DeskModes.Control => "Wird gerade gesteuert.",
        _ => entry.Busy ? "Gerade verbunden." : "Fragt gerade am PC an.",
    };

    /// <summary>The link of the app to the organisation's pages in the browser (firm, team, designs, permanent links are kept there, not in the app).</summary>
    public const string ManageOrganisation = "Firma verwalten …";

    /// <summary>What the invitation card says about the design where the server keeps designs: the app sends none, so the server takes the organisation's default.</summary>
    public const string DefaultDesign = "QuickDesk erscheint im Standard-Design Ihrer Firma. Designs und Dauer-Links pflegen Sie im Browser.";

    /// <summary>The address of the organisation's pages: the server's own start page (MatDesk's web pages; the app does not guess deeper paths).</summary>
    public static string OrganisationAddress(string serverUrl) => serverUrl.TrimEnd('/') + "/";
}

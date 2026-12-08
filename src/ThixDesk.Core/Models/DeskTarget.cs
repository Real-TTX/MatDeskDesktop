namespace ThixDesk.Core.Models;

/// <summary>The computer a session looks at: its Desk-ID on a server, and the names to show for both.</summary>
public sealed record DeskTarget(Guid ServerId, string ServerName, string DeskId, string Name)
{
    /// <summary>"123 456 789".</summary>
    public string FormattedId => Mat.Remote.Contracts.Desk.DeskApi.FormatId(DeskId);

    /// <summary>The name of the other computer; its ID when the server did not tell.</summary>
    public string Title => Name.Length > 0 ? Name : FormattedId;
}

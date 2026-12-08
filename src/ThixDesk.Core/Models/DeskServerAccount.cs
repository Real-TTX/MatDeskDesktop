namespace ThixDesk.Core.Models;

/// <summary>
/// A server that speaks the Desk-API v1 (Matgate, MatDesk or MatRemote), as this computer knows it. Found by
/// <c>GET /app/api/desk/info</c>; after the sign-in in the browser (<c>/app/authorize</c>, <c>client_id=thixdesk</c>) it has a device
/// there. The device token is stored protected (Windows DPAPI value in <see cref="ProtectedToken"/>, macOS Keychain), never in clear.
/// </summary>
public sealed record DeskServerAccount
{
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>A name for people ("Support Büro"); the name the server reports when the user leaves it empty.</summary>
    public string Name { get; init; } = "";

    /// <summary>https://desk.example.com</summary>
    public string ServerUrl { get; init; } = "";

    /// <summary>What the server is: "matgate", "matdesk" or "matremote" (from <c>/app/api/desk/info</c>).</summary>
    public string Kind { get; init; } = "";

    /// <summary>The version the server answered at the last check.</summary>
    public string Version { get; init; } = "";

    /// <summary>The server lets a host register by itself (QuickDesk): "on", "invite" or "off".</summary>
    public string QuickDeskMode { get; init; } = "on";

    public DateTimeOffset? LastChecked { get; init; }

    /// <summary>When the account (name, address, kind) was last changed on any device; the newer one wins in ThixCloud.</summary>
    public DateTimeOffset UpdateDate { get; init; }

    /// <summary>The user on the server (filled in by the sign-in).</summary>
    public string UserName { get; init; } = "";

    /// <summary>The name the server shows for the signed-in user.</summary>
    public string DisplayName { get; init; } = "";

    /// <summary>This computer's device on the server; null: not signed in.</summary>
    public Guid? DeviceId { get; init; }

    /// <summary>The device token, protected for this user (Windows DPAPI); on macOS it lives in the Keychain.</summary>
    public string ProtectedToken { get; init; } = "";

    public bool IsSignedIn => DeviceId is not null;
}

namespace MatDesk.Core.Models;

/// <summary>
/// A rule of the business layer was not met (validation, permission, state). The message is German and meant for the
/// user; <see cref="Field"/> names the input it belongs to, so the UI can show it right there.
/// </summary>
public class BusinessException(string message, string? field = null) : Exception(message)
{
    public string? Field { get; } = field;
}

/// <summary>
/// The agent on this PC belongs to somebody else (another supporter, another server, a QuickDesk's permanent access) and the setup said so (exit code 9) without changing anything. The message names it; the UI asks the user and
/// repeats the setup with the replacement allowed (<c>UnattendedAccess.EnableAsync(..., replace: true)</c>).
/// </summary>
public sealed class ReplacementNeededException(string message, string? existing) : BusinessException(message)
{
    /// <summary>The words for what would be replaced ("Anna Meier (Matgate)"), null when unknown.</summary>
    public string? Existing { get; } = existing;
}

/// <summary>Step 14 A: a desk server refused a change of the saved computers; <see cref="Error"/> is its word (<c>unknown_computer</c>, <c>too_many</c>, …), null when it gave none.</summary>
public sealed class DeskListRefusedException(string message, string? error) : BusinessException(message)
{
    public string? Error { get; } = error;

    /// <summary>The server does not know an entry this computer still has: its list here is old and is read again.</summary>
    public bool ListIsStale => Error is "unknown_computer" or "unknown_group" or "unknown_profile";
}

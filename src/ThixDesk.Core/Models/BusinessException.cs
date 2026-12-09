namespace ThixDesk.Core.Models;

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

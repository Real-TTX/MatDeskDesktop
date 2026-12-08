namespace ThixDesk.Core.Infrastructure;

/// <summary>
/// Where ThixDesk keeps its files. Program files and user data are separate: updates and uninstalling never touch the
/// user data unless the user decides so.
///   Windows: %LocalAppData%\ThixDesk (settings, updates, logs)
///   macOS:   ~/Library/Application Support/ThixDesk
/// </summary>
public static class AppPaths
{
    /// <summary>Developers can point ThixDesk to a separate folder (sample data, screenshots) with this variable.</summary>
    public const string DataDirectoryVariable = "THIXDESK_DATA_DIR";

    private static string? _dataDirectoryOverride = NullIfEmpty(Environment.GetEnvironmentVariable(DataDirectoryVariable));

    public static string DataDirectory => _dataDirectoryOverride ?? Path.Combine(UserFolder(), AppInfo.ProductName);

    public static string SettingsFile => Path.Combine(DataDirectory, "settings.json");

    public static string UpdateDirectory => Path.Combine(DataDirectory, "updates");

    public static string LogDirectory => Path.Combine(DataDirectory, "logs");

    /// <summary>Cisco's OpenH264 decoder, fetched on first use (see H264Codec): a library of Cisco's, never part of ThixDesk's own files.</summary>
    public static string CodecDirectory => Path.Combine(DataDirectory, "codecs");

    /// <summary>Files a session hands over (the clipboard) on their way to the system.</summary>
    public static string TemporaryDirectory => Path.Combine(Path.GetTempPath(), AppInfo.ProductName + (HasOverride ? "-" + Path.GetFileName(DataDirectory) : ""));

    /// <summary>True when a developer or a test pointed ThixDesk to its own folder: it is then its own instance.</summary>
    public static bool HasOverride => _dataDirectoryOverride is not null;

    /// <summary>Tests use a temporary folder.</summary>
    internal static void UseDirectoryForTests(string? directory) => _dataDirectoryOverride = directory;

    private static string UserFolder() => OperatingSystem.IsMacOS()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support")
        : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}

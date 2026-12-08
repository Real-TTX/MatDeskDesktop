namespace ThixDesk.Core.Infrastructure;

/// <summary>What every call of ThixDesk to a server has in common.</summary>
internal static class Http
{
    /// <summary>"ThixDesk/0.1.42-20261115 (Windows)": a server shows the version with the device.</summary>
    public static string UserAgent => $"ThixDesk/{Token(AppInfo.Version)} ({Token(AppInfo.PlatformName)})";

    private static string Token(string text)
    {
        var token = new string(text.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '-').ToArray()).Trim('-');
        return token.Length > 0 ? token : "unknown";
    }
}

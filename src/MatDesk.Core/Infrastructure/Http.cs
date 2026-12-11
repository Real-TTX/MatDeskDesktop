namespace MatDesk.Core.Infrastructure;

/// <summary>What every call of MatDesk to a server has in common.</summary>
internal static class Http
{
    /// <summary>"MatDesk/0.1.42-20261115 (Windows)": a server shows the version with the device.</summary>
    public static string UserAgent => $"MatDesk/{Token(AppInfo.Version)} ({Token(AppInfo.PlatformName)})";

    private static string Token(string text)
    {
        var token = new string(text.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '-').ToArray()).Trim('-');
        return token.Length > 0 ? token : "unknown";
    }
}

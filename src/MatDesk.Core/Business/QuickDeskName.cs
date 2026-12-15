using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MatDesk.Core.Business;

/// <summary>
/// What a QuickDesk program learns from its own file name (plan, "QuickDesk mit Adresse im Dateinamen"): which server it belongs to, the code of the
/// invitation it was made for and the name of the support. One signed program serves every server - the server hands it out only renamed:
/// <c>QuickDesk_&lt;code&gt;.exe</c> (Windows) or <c>QuickDesk_&lt;code&gt;.app</c> in a zip (macOS). The code is base64url (no padding) of a compact
/// JSON <c>{"v":1,"u":"https://desk.example.com","i":"K7Q2","n":"Support Schmoldt IT"}</c>; <c>i</c> and <c>n</c> are optional. Step 16: instead of <c>i</c> a name may carry
/// <c>l</c>, the code of a permanent link (<c>{"v":1,"u":"…","l":"K7Q2M8PX4R"}</c>, ten characters) - a name has either, never both; <c>v</c> stays 1 (an older QuickDesk does not read
/// <c>l</c> and connects without an invitation).
/// This file is compiled into QuickDesk as well (it has no dependencies), so what the supporter's side writes and what the program reads cannot drift.
/// </summary>
public sealed record QuickDeskName(Uri Server, string? Invite, string? Name, string? Link = null)
{
    /// <summary>The code QuickDesk registers with and asks its design for (step 16): the permanent link's, else the invitation's; null when the name carries neither.</summary>
    public string? Code => Link ?? Invite;

    /// <summary>The length of a permanent link's code (<c>DeskApi.QuickLinkLength</c>; a number here, this file has no dependencies).</summary>
    public const int LinkLength = 10;

    /// <summary>
    /// The master server (a MatDesk): MatDesk always has it as an account (<c>DeskServers</c>), and a QuickDesk whose file name names no server connects to it at once.
    /// Here because this file is the one QuickDesk and MatDesk.Core share.
    /// </summary>
    public const string MasterUrl = "https://desk.matcloud.info";

    /// <summary>
    /// Where the master was before (step 13: it moved from desk.thixapps.de to desk.matcloud.info; the old address stays a second address of the same instance, so QuickDesk files whose
    /// code names it keep working). MatDesk recognises an account with one of them as the master and moves it to <see cref="MasterUrl"/>.
    /// </summary>
    public static readonly IReadOnlyList<string> FormerMasterUrls = ["https://desk.thixapps.de"];

    /// <summary>The start of the name; what follows is the code.</summary>
    public const string Prefix = "QuickDesk_";

    /// <summary>The name of a file is shorter than this (a longer address is refused when the invitation's file is made; file systems and mailers cut long names).</summary>
    public const int MaxLength = 200;

    /// <summary>The longest invitation code that is taken (the servers' are four characters).</summary>
    public const int MaxInviteLength = 16;

    /// <summary>The longest name of the support that is taken.</summary>
    public const int MaxNameLength = 60;

    private const int Version = 1;

    // What a download adds behind the name: " (1)", "(1)", "-1", " - Kopie", " - Copy" (browsers, Explorer, mail programs), and " 2" (the Mac unpacks a second
    // QuickDesk_<code>.app beside the first as "QuickDesk_<code> 2.app" - a blank never occurs in a code, so this cannot be taken for the end of one).
    private static readonly Regex DownloadSuffix = new(@"(?: - (?:Kopie|Copy)(?: \(\d+\))?| ?\(\d+\)|-\d+| \d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// A name for a server, an invitation (or a permanent link - step 16: it wins, the invitation is then dropped) and a name of the support, cleaned as <see cref="TryParse"/> cleans what it reads.
    /// </summary>
    public static QuickDeskName Create(Uri server, string? invite, string? name, string? link = null)
    {
        var permanent = CleanLink(link);
        return new(new Uri(server.GetLeftPart(UriPartial.Path).TrimEnd('/')), permanent is null ? CleanInvite(invite) : null, CleanName(name), permanent);
    }

    /// <summary>
    /// The name of a file without its ending, <c>QuickDesk_&lt;code&gt;</c>, for a server, an invitation and the name of the support; null when it would be
    /// too long (<see cref="MaxLength"/> with the ending <paramref name="ending"/>) or when the server is not one QuickDesk would take. With a permanent link (<paramref name="link"/>, step 16)
    /// the name carries <c>l</c> instead of <c>i</c>.
    /// </summary>
    public static string? TryEncode(Uri server, string? invite, string? name, string ending = ".exe", string? link = null)
    {
        if (!IsAllowedServer(server))
        {
            return null;
        }

        var address = server.GetLeftPart(UriPartial.Path).TrimEnd('/');
        var json = new StringBuilder();
        using (var stream = new MemoryStream())
        {
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = Compact.Encoder }))
            {
                writer.WriteStartObject();
                writer.WriteNumber("v", Version);
                writer.WriteString("u", address);
                if (CleanLink(link) is { } permanent)
                {
                    writer.WriteString("l", permanent);
                }
                else if (CleanInvite(invite) is { } code)
                {
                    writer.WriteString("i", code);
                }

                if (CleanName(name) is { } display)
                {
                    writer.WriteString("n", display);
                }

                writer.WriteEndObject();
            }

            json.Append(Encoding.UTF8.GetString(stream.ToArray()));
        }

        var encoded = Prefix + Base64Url(Encoding.UTF8.GetBytes(json.ToString()));
        return encoded.Length + ending.Length < MaxLength ? encoded : null;
    }

    /// <summary>
    /// Reads a file name (with or without ending and folder) - see the steps in the plan: the ending goes, a download's suffix goes, what follows the first
    /// <c>QuickDesk_</c> is the code. False when there is no valid code (QuickDesk then asks for the address).
    /// </summary>
    public static bool TryParse(string? fileName, out QuickDeskName? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Length >= MaxLength + 16)
        {
            return false;
        }

        var name = Path.GetFileName(fileName.Trim().TrimEnd('/', '\\'));
        var ending = Path.GetExtension(name);
        if (ending.Length > 0 && ending.Length <= 5 && !ending.Contains(' '))
        {
            name = name[..^ending.Length];
        }

        var start = name.IndexOf(Prefix, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
        {
            return false;
        }

        var code = name[(start + Prefix.Length)..].Trim();

        // As it stands first: "-1" or "1" can also be the last characters of a code. Only when that is no code, the suffixes of a download come off.
        for (var attempt = 0; attempt < 4 && code.Length > 0; attempt++)
        {
            if (TryDecode(code, out result))
            {
                // The name as the server wrote it (prefix, code, ending) is shorter than MaxLength - what a download adds behind it does not count, a name that was long to begin with does.
                if (Prefix.Length + code.Length + ending.Length >= MaxLength)
                {
                    result = null;
                    return false;
                }

                return true;
            }

            var stripped = DownloadSuffix.Replace(code, "").TrimEnd();
            if (stripped.Length == code.Length)
            {
                break;
            }

            code = stripped;
        }

        result = null;
        return false;
    }

    /// <summary>
    /// The name this program was started under: on Windows the program's file (<c>QuickDesk_&lt;code&gt;.exe</c>), on macOS the folder of the app
    /// (three levels above the program: <c>QuickDesk_&lt;code&gt;.app/Contents/MacOS/</c>). Null where there is no such name.
    /// </summary>
    public static string? OwnFileName(string? processPath, string? baseDirectory)
    {
        if (OperatingSystem.IsMacOS())
        {
            return AppFolderName(baseDirectory);
        }

        return string.IsNullOrEmpty(processPath) ? null : Path.GetFileName(processPath);
    }

    /// <summary>The name of the <c>.app</c> folder that holds <c>Contents/MacOS/&lt;base directory&gt;</c>, or null.</summary>
    public static string? AppFolderName(string? baseDirectory)
    {
        if (string.IsNullOrEmpty(baseDirectory))
        {
            return null;
        }

        var current = baseDirectory.TrimEnd('/', '\\');
        for (var level = 0; level < 2 && current.Length > 0; level++)
        {
            current = Path.GetDirectoryName(current) ?? "";
        }

        var app = Path.GetFileName(current);
        return app.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ? app : null;
    }

    /// <summary>https, or http for this computer only (a channel without encryption to anything else is no channel), without a user in the address.</summary>
    public static bool IsAllowedServer(Uri? server)
    {
        if (server is null || !server.IsAbsoluteUri || server.UserInfo.Length > 0 || server.Host.Length == 0)
        {
            return false;
        }

        if (server.Scheme == Uri.UriSchemeHttps)
        {
            return true;
        }

        return server.Scheme == Uri.UriSchemeHttp && (server.IsLoopback || server.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The code of an invitation as it is stored: letters and digits, upper case; null when nothing usable is left.</summary>
    public static string? CleanInvite(string? invite)
    {
        var code = new string((invite ?? "").Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant();
        return code.Length is > 0 and <= MaxInviteLength ? code : null;
    }

    /// <summary>The code of a permanent link as it is stored (step 16): letters and digits, upper case, exactly <see cref="LinkLength"/> of them; null otherwise.</summary>
    public static string? CleanLink(string? link)
    {
        var code = new string((link ?? "").Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant();
        return code.Length == LinkLength ? code : null;
    }

    /// <summary>
    /// A name that somebody else chose (in the file name, or what a server calls itself) as it may be shown: no control characters and no invisible formatting ones (a
    /// right-to-left override would turn the end of a line around), no line breaks, white space as single blanks, at most <see cref="MaxNameLength"/> characters.
    /// Null when nothing is left.
    /// </summary>
    public static string? CleanDisplayName(string? name)
    {
        var text = new StringBuilder();
        foreach (var character in name ?? "")
        {
            if (char.IsWhiteSpace(character) || character is '\u0085' or '\u2028' or '\u2029')
            {
                // a tab, a line break or any other white space between words is one blank
                text.Append(' ');
                continue;
            }

            var category = char.GetUnicodeCategory(character);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned)
            {
                continue;
            }

            text.Append(character);
        }

        var clean = Regex.Replace(text.ToString(), " {2,}", " ").Trim();
        if (clean.Length > MaxNameLength)
        {
            var length = char.IsHighSurrogate(clean[MaxNameLength - 1]) ? MaxNameLength - 1 : MaxNameLength;
            clean = clean[..length].TrimEnd();
        }

        return clean.Length == 0 ? null : clean;
    }

    private static string? CleanName(string? name) => CleanDisplayName(name);

    private static bool TryDecode(string code, out QuickDeskName? result)
    {
        result = null;
        if (code.Length < 8 || code.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '-' or '_')))
        {
            return false;
        }

        try
        {
            var bytes = FromBase64Url(code);
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("v", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number != Version
                || !root.TryGetProperty("u", out var address) || address.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            if (!Uri.TryCreate(address.GetString(), UriKind.Absolute, out var server) || !IsAllowedServer(server))
            {
                return false;
            }

            string? Text(string property) => root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            // step 16: "l" (a permanent link) or "i" (an invitation) - a name has either; one that names both is taken by its link
            var link = CleanLink(Text("l"));
            result = new QuickDeskName(new Uri(server.GetLeftPart(UriPartial.Path).TrimEnd('/')), link is null ? CleanInvite(Text("i")) : null, CleanName(Text("n")), link);
            return true;
        }
        catch (Exception exception) when (exception is FormatException or JsonException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string text)
    {
        var base64 = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '='));
    }
}

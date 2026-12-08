using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using ThixDesk.Core.Models;

namespace ThixDesk.Core.Infrastructure;

/// <summary>The Matgate agent program as it was loaded and checked: where it is, which version, for which system.</summary>
public sealed record AgentProgram(string Path, string Version, string Platform);

/// <summary>
/// The Matgate agent (the program ThixDesk installs as a service for "Unbeaufsichtigter Zugriff"): loaded from the rolling release <c>agent-latest</c> of the public
/// Real-TTX/Matgate repository - the same place Matgate loads its updates from -, checked against the sha256 and the size of its manifest, kept in the data folder.
/// Only a version that knows <c>setup --desk</c> is taken (<see cref="MinimumVersion"/>). <c>THIXDESK_AGENT_FEED</c> points to another place (an address).
/// </summary>
internal static class AgentPackage
{
    /// <summary>The first agent that sets itself up as a device for a desk server (<c>setup --desk</c>, <c>uninstall --desk</c>).</summary>
    public const string MinimumVersion = "0.18.0";

    public const string FeedVariable = "THIXDESK_AGENT_FEED";

    private const long MaxBytes = 400L * 1024 * 1024;

    /// <summary>Tests answer for the release.</summary>
    internal static Func<HttpMessageHandler>? HandlerForTests { get; set; }

    public static string Feed => (Environment.GetEnvironmentVariable(FeedVariable) is { Length: > 0 } feed
        ? feed
        : "https://github.com/Real-TTX/Matgate/releases/download/agent-latest/").TrimEnd('/', '\\') + "/";

    /// <summary>win-x64, osx-arm64 or osx-x64: the build of this computer; null for a system the agent is not offered for here.</summary>
    public static string? Platform =>
        OperatingSystem.IsWindows() ? (RuntimeInformation.OSArchitecture == Architecture.X64 ? "win-x64" : null)
        : OperatingSystem.IsMacOS() ? (RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64")
        : null;

    internal static string ManifestName(string platform) => platform == "win-x64" ? "matgate-agent.json" : $"matgate-agent-{platform}.json";

    internal static string ProgramName(string platform) => platform == "win-x64" ? "matgate-agent.exe" : $"matgate-agent-{platform}";

    /// <summary>True when <paramref name="version"/> (0.18.0.57) is at least <see cref="MinimumVersion"/>.</summary>
    public static bool IsNewEnough(string? version) =>
        Version.TryParse(version, out var found) && found >= Version.Parse(MinimumVersion);

    /// <summary>Loads (once) and checks the agent of this system and returns the file.</summary>
    public static async Task<AgentProgram> EnsureAsync(CancellationToken cancellationToken)
    {
        var platform = Platform ?? throw new BusinessException("Für dieses System gibt es keinen Matgate-Agent (Windows x64, macOS).");
        var feed = Feed;
        using var http = HandlerForTests is { } handler ? new HttpClient(handler(), disposeHandler: true) : new HttpClient();
        http.Timeout = TimeSpan.FromMinutes(5);
        http.DefaultRequestHeaders.UserAgent.ParseAdd(Http.UserAgent);
        try
        {
            var manifest = await ReadManifestAsync(http, feed, platform, cancellationToken);
            if (!IsNewEnough(manifest.Version))
            {
                throw new BusinessException($"Der Matgate-Agent in der Veröffentlichung ist die Version {manifest.Version}; für den unbeaufsichtigten Zugriff braucht ThixDesk mindestens {MinimumVersion}. Bitte später noch einmal versuchen.");
            }

            var folder = Path.Combine(AppPaths.DataDirectory, "agent", manifest.Version);
            var path = Path.Combine(folder, ProgramName(platform));
            if (File.Exists(path) && Matches(path, manifest))
            {
                return new AgentProgram(path, manifest.Version, platform);
            }

            Directory.CreateDirectory(folder);
            var partial = path + ".part";
            using (var response = await Open(http, feed + ProgramName(platform), cancellationToken))
            {
                if (response.Content.Headers.ContentLength is { } length && length != manifest.Size)
                {
                    throw new BusinessException("Der Matgate-Agent in der Veröffentlichung wird gerade ausgetauscht – bitte gleich noch einmal versuchen.");
                }

                await using var target = File.Create(partial);
                await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
                await source.CopyToAsync(target, cancellationToken);
            }

            if (!Matches(partial, manifest))
            {
                File.Delete(partial);
                throw new BusinessException("Der geladene Matgate-Agent passt nicht zu seiner Prüfsumme (die Veröffentlichung wird vielleicht gerade ausgetauscht) – bitte gleich noch einmal versuchen.");
            }

            File.Move(partial, path, overwrite: true);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }

            Log.Info($"Matgate agent {manifest.Version} ({platform}) loaded from {feed}.");
            return new AgentProgram(path, manifest.Version, platform);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Log.Warning($"Matgate agent from {feed}: {exception.GetType().Name}: {exception.Message}");
            throw new BusinessException("Der Matgate-Agent konnte nicht geladen werden (die Veröffentlichung ist nicht erreichbar oder die Datei nicht schreibbar).");
        }
    }

    private sealed record Manifest(string Version, string Sha256, long Size);

    private static async Task<Manifest> ReadManifestAsync(HttpClient http, string feed, string platform, CancellationToken cancellationToken)
    {
        using var response = await Open(http, feed + ManifestName(platform), cancellationToken);
        var json = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        var version = json?["version"]?.GetValue<string>() ?? "";
        var sha256 = (json?["sha256"]?.GetValue<string>() ?? "").ToUpperInvariant();
        var size = json?["size"]?.GetValue<long>() ?? 0;
        if (!Version.TryParse(version, out _) || sha256.Length != 64 || size <= 0 || size > MaxBytes)
        {
            throw new BusinessException("Die Veröffentlichung des Matgate-Agents ist nicht lesbar (kein gültiges Manifest).");
        }

        return new Manifest(version, sha256, size);
    }

    private static async Task<HttpResponseMessage> Open(HttpClient http, string address, CancellationToken cancellationToken)
    {
        if (Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.IsFile)
        {
            throw new BusinessException("Ein Ordner als Quelle des Agents wird nicht unterstützt (THIXDESK_AGENT_FEED braucht eine Adresse).");
        }

        var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        return response;
    }

    private static bool Matches(string path, Manifest manifest)
    {
        using var stream = File.OpenRead(path);
        return stream.Length == manifest.Size && Convert.ToHexString(SHA256.HashData(stream)) == manifest.Sha256;
    }
}

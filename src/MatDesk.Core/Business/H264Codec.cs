using Matgate.Display.Video;
using MatDesk.Core.Infrastructure;

namespace MatDesk.Core.Business;

/// <summary>Where the H.264 decoder is.</summary>
public enum H264State
{
    /// <summary>Cisco has no binary for this system.</summary>
    Unsupported,

    /// <summary>Switched off in the settings.</summary>
    Off,

    /// <summary>Switched on, not fetched yet: the first session that asks for H.264 fetches it.</summary>
    NotFetched,

    /// <summary>The library is in the data folder.</summary>
    Ready,

    /// <summary>The last try to fetch it failed (offline, a changed file): tiles until the next try.</summary>
    Failed,
}

/// <summary>
/// H.264 in the viewer: the decoder is Cisco's OpenH264 (<see cref="OpenH264Decoder"/> in Mat.Remote). Cisco carries the patent royalties for its binary on
/// conditions that this class and the screens keep: the library is fetched on its own from Cisco's server when a session first wants it
/// (<see cref="PrepareAsync"/>; never part of MatDesk's files or installer), the user can switch it off (Einstellungen › Sitzungen, <c>SessionH264</c>),
/// the notice <see cref="Notice"/> stands where that is switched, and the licence text (<see cref="LicenseText"/>) on the About page. What is fetched is
/// pinned by version, size and hash (<see cref="OpenH264Binary"/>). Without the library - offline, no binary for the system, switched off, a failed check -
/// the picture is "tiles", as before.
/// </summary>
public static class H264Codec
{
    /// <summary>After a failed fetch the next session does not try again for this long (an offline computer should not wait on every connection).</summary>
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(10);

    private static readonly SemaphoreSlim Fetching = new(1, 1);

    private static string? _problem;
    private static DateTime _failedAt = DateTime.MinValue;

    /// <summary>"OpenH264 Video Codec provided by Cisco Systems, Inc." - to be shown where the user controls the use of the binary.</summary>
    public static string Notice => OpenH264Binary.Notice;

    /// <summary>Cisco's licence text, to be shown where MatDesk shows its licences.</summary>
    public static string LicenseText => OpenH264Binary.LicenseText;

    public static string LicenseAddress => OpenH264Binary.LicenseUrl;

    public static string Version => OpenH264Binary.Version;

    /// <summary>A library for the tests (instead of the fetched one) and a fetch that does not touch the network.</summary>
    internal static string? LibraryForTests { get; set; }

    internal static Func<string, CancellationToken, Task<string>>? FetchForTests { get; set; }

    internal static void ResetForTests()
    {
        LibraryForTests = null;
        FetchForTests = null;
        _problem = null;
        _failedAt = DateTime.MinValue;
    }

    public static bool IsSupported => LibraryForTests is not null || FetchForTests is not null || OpenH264Binary.ForThisSystem is not null;

    public static bool IsEnabled => SettingsService.Get().SessionH264;

    /// <summary>The library in the data folder, when it is there and is the very file Cisco published for this version.</summary>
    public static string? InstalledLibrary => LibraryForTests ?? OpenH264Binary.Installed(AppPaths.CodecDirectory);

    /// <summary>Why the last fetch failed; null when it did not.</summary>
    public static string? Problem => _problem;

    public static H264State State =>
        !IsSupported ? H264State.Unsupported
        : !IsEnabled ? H264State.Off
        : InstalledLibrary is not null ? H264State.Ready
        : RecentlyFailed ? H264State.Failed
        : H264State.NotFetched;

    /// <summary>What the settings say about it, in a line.</summary>
    public static string StateText => State switch
    {
        H264State.Unsupported => T("Für dieses System gibt es keinen H.264-Decoder von Cisco – das Bild kommt als Kacheln.", "There is no H.264 decoder from Cisco for this system – the picture comes as tiles."),
        H264State.Off => T("Aus – das Bild kommt als verlustfreie Kacheln.", "Off – the picture comes as lossless tiles."),
        H264State.NotFetched => T("Der Decoder wird beim ersten Mal von Cisco geladen (etwa 0,5 MB).", "The decoder is downloaded from Cisco the first time (about 0.5 MB)."),
        H264State.Ready => F("Der Decoder von Cisco (OpenH264 {0}) ist geladen.", "The decoder from Cisco (OpenH264 {0}) is loaded.", OpenH264Binary.Version),
        _ => F("Der Decoder konnte nicht geladen werden ({0}) – das Bild kommt als Kacheln. Die App versucht es später wieder.", "The decoder couldn’t be loaded ({0}) – the picture comes as tiles. The app will try again later.", _problem),
    };

    /// <summary>Whether <see cref="PrepareAsync"/> would have to fetch the decoder first (the session says so while it waits).</summary>
    public static bool NeedsFetch => State == H264State.NotFetched;

    private static bool RecentlyFailed => _problem is not null && DateTime.UtcNow - _failedAt < RetryAfter;

    /// <summary>
    /// The path of the decoder library for a session that wants H.264, fetched from Cisco's server first when it is not there; null when the
    /// session is to use tiles (switched off, no binary for this system, or the fetch failed - <see cref="Problem"/>). Never throws.
    /// </summary>
    public static async Task<string?> PrepareAsync(CancellationToken cancellationToken)
    {
        if (!IsSupported || !IsEnabled)
        {
            return null;
        }

        if (InstalledLibrary is { } there)
        {
            return there;
        }

        if (RecentlyFailed)
        {
            return null;
        }

        try
        {
            await Fetching.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        try
        {
            if (InstalledLibrary is { } now)
            {
                return now;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            Log.Info($"H.264: fetching OpenH264 {OpenH264Binary.Version} from Cisco's server.");
            var path = FetchForTests is { } fetch
                ? await fetch(AppPaths.CodecDirectory, timeout.Token)
                : await OpenH264Binary.EnsureAsync(AppPaths.CodecDirectory, Client(), timeout.Token);
            _problem = null;
            return path;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException
                                              or OperationCanceledException or PlatformNotSupportedException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return null;
            }

            _problem = exception is OperationCanceledException ? T("keine Antwort von Ciscos Server", "no answer from Cisco’s server") : exception.Message;
            _failedAt = DateTime.UtcNow;
            Log.Warning($"H.264: the decoder could not be fetched: {exception.GetType().Name}: {exception.Message}");
            return null;
        }
        finally
        {
            Fetching.Release();
        }
    }

    /// <summary>A decoder from the library of <see cref="PrepareAsync"/>; null (and a line in the log) when the library is refused.</summary>
    public static OpenH264Decoder? Open(string library, out string? problem)
    {
        if (OpenH264Decoder.TryOpen(library, out var decoder, out problem))
        {
            return decoder;
        }

        Log.Warning($"H.264: the decoder library was refused: {problem}");
        _problem = problem;
        _failedAt = DateTime.UtcNow;
        return null;
    }

    private static HttpClient Client()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(Http.UserAgent);
        return client;
    }
}

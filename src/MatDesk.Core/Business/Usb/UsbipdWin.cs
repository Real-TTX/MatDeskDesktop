using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Matgate.Agent.Desk;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Core.Business.Usb;

/// <summary>One installer of usbipd-win (https://github.com/dorssel/usbipd-win, GPL-3.0): where it lies on GitHub, how large it is and its SHA-256.</summary>
public sealed record UsbipdPackage(string Version, Architecture Architecture, string Url, long Bytes, string Sha256)
{
    public string FileName => Url[(Url.LastIndexOf('/') + 1)..];
}

/// <summary>Where usbipd-win is on this computer (Einstellungen › USB).</summary>
public enum UsbipdState
{
    /// <summary>Not Windows (macOS: "nur Windows"), or Windows without a package for this processor.</summary>
    Unsupported,

    /// <summary>Not installed: "USB-Weiterleitung einrichten" installs it.</summary>
    Missing,

    /// <summary>Installed (<see cref="UsbipdStatus.Version"/> says which).</summary>
    Installed,
}

/// <summary>What Einstellungen › USB shows: the state and the version <c>usbipd --version</c> said (null when it could not be asked).</summary>
public sealed record UsbipdStatus(UsbipdState State, string? Version);

/// <summary>How usbipd-win reports a device (<c>usbipd state</c> / <c>usbipd list</c>): not shared, shared (bound: the service lends it out), attached (somebody uses it now).</summary>
public enum UsbShareState
{
    NotShared,
    Shared,
    Attached,
}

/// <summary>Runs usbipd-win and msiexec (a fake in the tests: nothing here ever runs a real program there).</summary>
public interface IUsbipdRunner
{
    /// <summary>Runs <paramref name="program"/> without rights of its own and returns its exit code and what it printed.</summary>
    Task<(int Code, string Output)> RunAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken);

    /// <summary>Runs <paramref name="program"/> with administrator rights (Windows asks: UAC). The exit code; null when the person declined the question.</summary>
    Task<int?> RunElevatedAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken);
}

/// <summary>
/// Step 14 B, the VIEWER's side of USB redirection on Windows: usbipd-win lends a device of this PC out over USB/IP (its service listens on port 3240); a session bridges the bytes of
/// that connection to the PC that is steered (<see cref="UsbViewerBridge"/>). usbipd-win is GPL-3.0: it is never part of MatDesk - "USB-Weiterleitung einrichten" fetches the pinned,
/// unmodified MSI of its GitHub release (version, size and SHA-256 fixed, like Cisco's OpenH264) and installs it with administrator rights (<c>msiexec /i … /qn</c>); MatDesk talks to it
/// only through its command line and its TCP port. Binding a device (<c>usbipd bind --busid</c>: from then on usbipd may lend it out) needs administrator rights too, listing does not.
/// </summary>
public static partial class UsbipdWin
{
    public const string Version = "5.3.0";

    /// <summary>The port usbipd's service listens on (USB/IP's standard port).</summary>
    public const int Port = 3240;

    public const string ProjectUrl = "https://github.com/dorssel/usbipd-win";

    public const string SourceUrl = "https://github.com/dorssel/usbipd-win/tree/v5.3.0";

    public const string License = "GPL-3.0";

    public const string LicenseUrl = "https://github.com/dorssel/usbipd-win/blob/v5.3.0/COPYING.md";

    private const string Release = "https://github.com/dorssel/usbipd-win/releases/download/v5.3.0/";

    /// <summary>usbipd-win 5.3.0 (released 11.10.2025) - pinned: size and SHA-256 of the MSI per processor, checked 13.12.2026 against the release (GitHub's digest) and the downloaded files.</summary>
    public static readonly UsbipdPackage[] Packages =
    [
        new(Version, Architecture.X64, Release + "usbipd-win_5.3.0_x64.msi", 4501504, "1c984914aec944de19b64eff232421439629699f8138e3ddc29301175bc6d938"),
        new(Version, Architecture.Arm64, Release + "usbipd-win_5.3.0_arm64.msi", 4448256, "efd7c4eb99b144c1623e616064a7b262f83d0994b0d7fde16c95d4b07528b24d"),
    ];

    /// <summary>What the About page says of it (the licence, where its source is, that it is a separate program).</summary>
    public static string Notice =>
        $"USB-Weiterleitung (nur Windows): usbipd-win {Version} von Frans van Dorsselaer – ein eigenständiges Programm unter der GNU General Public License v3 ({License}), " +
        $"unverändert vom GitHub-Release installiert und nur über seine Befehlszeile und seinen Port angesprochen. Quelltext: {SourceUrl}";

    /// <summary>Tests: the runner (no real usbipd, msiexec or UAC), the program file that counts as installed, the download.</summary>
    internal static IUsbipdRunner? RunnerForTests { get; set; }

    internal static string? ProgramForTests { get; set; }

    internal static HttpMessageHandler? HandlerForTests { get; set; }

    internal static UsbipdPackage? PackageForTests { get; set; }

    internal static void ResetForTests()
    {
        RunnerForTests = null;
        ProgramForTests = null;
        HandlerForTests = null;
        PackageForTests = null;
    }

    private static IUsbipdRunner Runner => RunnerForTests ?? ProcessRunner.Instance;

    /// <summary>Only Windows shares USB devices (macOS later, with an own helper; the UI says "nur Windows").</summary>
    public static bool IsSupported => ForThisSystem is not null;

    public static UsbipdPackage? ForThisSystem => PackageForTests ?? (OperatingSystem.IsWindows() ? For(RuntimeInformation.OSArchitecture) : null);

    public static UsbipdPackage? For(Architecture architecture) => Packages.FirstOrDefault(package => package.Architecture == architecture);

    /// <summary>Where the MSI puts usbipd.exe (<c>ProgramFiles64Folder\usbipd-win</c>).</summary>
    public static string ProgramPath => ProgramForTests ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "usbipd-win", "usbipd.exe");

    public static bool IsInstalled => IsSupported && File.Exists(ProgramPath);

    /// <summary>Where the downloaded MSI is kept (MatDesk's data folder).</summary>
    public static string DownloadDirectory => Path.Combine(AppPaths.DataDirectory, "usb");

    /// <summary>Installed or not, and which version (<c>usbipd --version</c>).</summary>
    public static async Task<UsbipdStatus> StatusAsync(CancellationToken cancellationToken = default)
    {
        if (!IsSupported)
        {
            return new UsbipdStatus(UsbipdState.Unsupported, null);
        }

        if (!IsInstalled)
        {
            return new UsbipdStatus(UsbipdState.Missing, null);
        }

        try
        {
            var (code, output) = await Runner.RunAsync(ProgramPath, ["--version"], cancellationToken);
            return new UsbipdStatus(UsbipdState.Installed, code == 0 ? ParseVersion(output) : null);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return new UsbipdStatus(UsbipdState.Installed, null);
        }
    }

    /// <summary>"5.3.0" of what <c>--version</c> prints ("5.3.0-3+Branch.master.Sha.…", "usbipd-win 5.3.0"); null when there is no version in it.</summary>
    public static string? ParseVersion(string output) => VersionPattern().Match(output) is { Success: true } match ? match.Value : null;

    [GeneratedRegex(@"\d+\.\d+\.\d+")]
    private static partial Regex VersionPattern();

    /// <summary>
    /// The USB devices of this PC as usbipd sees them: <c>usbipd state</c> (JSON, meant for programs), else the table of <c>usbipd list</c>. What the PC that is steered would refuse anyway
    /// (keyboards, mice, hubs, cameras, sound: <see cref="UsbDeviceInfo.BlockedReason"/>) is marked by <paramref name="probe"/>'s look at Windows' own data of the device.
    /// </summary>
    public static async Task<IReadOnlyList<UsbDeviceInfo>> ListAsync(IUsbClassProbe? probe = null, CancellationToken cancellationToken = default)
    {
        if (!IsInstalled)
        {
            throw new BusinessException("usbipd-win ist nicht installiert – Einstellungen › USB › „USB-Weiterleitung einrichten“.");
        }

        probe ??= UsbClassProbe.Default;
        IReadOnlyList<UsbDeviceInfo> devices;
        var (code, output) = await Runner.RunAsync(ProgramPath, ["state"], cancellationToken);
        if (code == 0 && ParseState(output) is { } fromState)
        {
            devices = fromState;
        }
        else
        {
            (code, output) = await Runner.RunAsync(ProgramPath, ["list"], cancellationToken);
            if (code != 0)
            {
                throw new BusinessException($"usbipd konnte die Geräte nicht auflisten ({code}).");
            }

            devices = ParseList(output);
        }

        return [.. devices.Select(device => device.WithClasses(probe.Classes(device)))];
    }

    /// <summary>
    /// The devices of <c>usbipd state</c>: <c>{"Devices":[{"BusId":"1-2","ClientIPAddress":null,"Description":"…","InstanceId":"USB\\VID_0781&amp;PID_5567\\4C53…","IsForced":false,
    /// "PersistedGuid":"…"|null,"StubInstanceId":…}]}</c> (Usbipd.Automation's <c>State</c>, PascalCase). Devices without a bus id (bound, but not plugged in) are left out. Null when it is not that JSON.
    /// </summary>
    public static IReadOnlyList<UsbDeviceInfo>? ParseState(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object || !TryGet(document.RootElement, "Devices", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var devices = new List<UsbDeviceInfo>();
            foreach (var item in list.EnumerateArray())
            {
                var busId = Text(item, "BusId");
                var instance = Text(item, "InstanceId") ?? "";
                if (busId is null || !DeskUsb.IsValidBusId(busId) || !TryVidPid(instance, out var vid, out var pid))
                {
                    continue;
                }

                var state = Text(item, "ClientIPAddress") is { Length: > 0 } ? UsbShareState.Attached
                    : TryGet(item, "PersistedGuid", out var guid) && guid.ValueKind == JsonValueKind.String ? UsbShareState.Shared
                    : UsbShareState.NotShared;
                devices.Add(new UsbDeviceInfo(busId, vid, pid, Clean(Text(item, "Description")), state) { InstanceId = instance, Serial = SerialOf(instance) });
            }

            return devices;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The table of <c>usbipd list</c> (its "Connected:" part; the "Persisted:" part has no bus ids):
    /// <code>
    /// BUSID  VID:PID    DEVICE                                                        STATE
    /// 1-2    0781:5567  USB-Massenspeichergerät                                       Not shared
    /// </code>
    /// The name is cut at 60 characters by usbipd (it ends in "..." then).
    /// </summary>
    public static IReadOnlyList<UsbDeviceInfo> ParseList(string text)
    {
        var devices = new List<UsbDeviceInfo>();
        var connected = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("Connected:", StringComparison.Ordinal))
            {
                connected = true;
                continue;
            }

            if (line.StartsWith("Persisted:", StringComparison.Ordinal))
            {
                connected = false;
                continue;
            }

            if (!connected || ListLine().Match(line) is not { Success: true } match)
            {
                continue;
            }

            var busId = match.Groups["bus"].Value;
            if (!DeskUsb.IsValidBusId(busId))
            {
                continue;
            }

            var vid = int.Parse(match.Groups["vid"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            var pid = int.Parse(match.Groups["pid"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            var stateText = match.Groups["state"].Value.Trim();
            var state = stateText.StartsWith("Attached", StringComparison.Ordinal) ? UsbShareState.Attached
                : stateText.StartsWith("Shared", StringComparison.Ordinal) ? UsbShareState.Shared
                : UsbShareState.NotShared;
            devices.Add(new UsbDeviceInfo(busId, vid, pid, Clean(match.Groups["name"].Value), state));
        }

        return devices;
    }

    // "1-2    0781:5567  Name …  Not shared" - the state is one of usbipd's words at the end, after two spaces.
    [GeneratedRegex(@"^(?<bus>\d{1,3}-\d{1,3}(?:\.\d{1,3})*)\s+(?<vid>[0-9A-Fa-f]{4}):(?<pid>[0-9A-Fa-f]{4})\s+(?<name>.*?)\s{2,}(?<state>Not shared|Shared(?: \(forced\))?|Attached|Allowed|Incompatible hub)\s*$")]
    private static partial Regex ListLine();

    // "USB\VID_0781&PID_5567\4C530001231103116233"
    [GeneratedRegex(@"VID_(?<vid>[0-9A-Fa-f]{4})&PID_(?<pid>[0-9A-Fa-f]{4})", RegexOptions.IgnoreCase)]
    private static partial Regex VidPidPattern();

    internal static bool TryVidPid(string instanceId, out int vid, out int pid)
    {
        vid = pid = 0;
        if (VidPidPattern().Match(instanceId) is not { Success: true } match)
        {
            return false;
        }

        vid = int.Parse(match.Groups["vid"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        pid = int.Parse(match.Groups["pid"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return true;
    }

    /// <summary>The serial number in a Windows instance id - its last part, when Windows did not make one up (made-up ones carry "&amp;").</summary>
    internal static string? SerialOf(string instanceId)
    {
        var parts = instanceId.Split('\\');
        return parts.Length == 3 && parts[2].Length is > 0 and <= 128 && !parts[2].Contains('&') ? parts[2] : null;
    }

    private static string Clean(string? name)
    {
        var cleaned = new string((name ?? "").Where(character => !char.IsControl(character)).ToArray()).Trim();
        return cleaned.Length == 0 ? "USB-Gerät" : cleaned.Length > 120 ? cleaned[..120] : cleaned;
    }

    private static bool TryGet(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string? Text(JsonElement element, string name) => TryGet(element, name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // ---- with administrator rights

    /// <summary>
    /// "USB-Weiterleitung einrichten": fetches the pinned MSI (kept in the data folder, checked by size and SHA-256 and held open while it runs) and installs it silently with administrator
    /// rights (<c>msiexec /i &lt;msi&gt; /qn /norestart</c>, UAC). A declined question or a failed install is a <see cref="BusinessException"/>.
    /// </summary>
    public static async Task InstallAsync(CancellationToken cancellationToken = default)
    {
        if (ForThisSystem is not { } package)
        {
            throw new BusinessException("USB-Weiterleitung gibt es nur unter Windows.");
        }

        VerifiedFile installer;
        try
        {
            installer = await FetchAsync(package, DownloadDirectory, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            Log.Warning("usbipd-win could not be fetched: " + exception.Message);
            throw new BusinessException("usbipd-win ließ sich nicht herunterladen: " + exception.Message);
        }

        using (installer)
        {
            var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
            var code = await Runner.RunElevatedAsync(Path.Combine(system, "msiexec.exe"), ["/i", installer.Path, "/qn", "/norestart"], cancellationToken);
            Log.Info($"usbipd-win {Version}: msiexec ended with {code?.ToString(CultureInfo.InvariantCulture) ?? "declined"}.");
            switch (code)
            {
                case null:
                    throw new BusinessException("Die Rückfrage nach Administratorrechten wurde abgelehnt – usbipd-win wurde nicht installiert.");
                case 0 or 3010 or 1641:
                    break;
                default:
                    throw new BusinessException($"Die Installation von usbipd-win ist fehlgeschlagen (msiexec {code}).");
            }
        }

        if (!IsInstalled)
        {
            throw new BusinessException("usbipd-win wurde installiert, ist aber nicht zu finden – bitte MatDesk neu starten.");
        }
    }

    /// <summary>usbipd may lend the device out from now on (<c>usbipd bind --busid</c>, administrator rights). False when the question was declined.</summary>
    public static Task<bool> BindAsync(string busId, CancellationToken cancellationToken = default) => ElevatedAsync("bind", busId, cancellationToken);

    /// <summary>usbipd lends it out no more (<c>usbipd unbind --busid</c>, administrator rights).</summary>
    public static Task<bool> UnbindAsync(string busId, CancellationToken cancellationToken = default) => ElevatedAsync("unbind", busId, cancellationToken);

    private static async Task<bool> ElevatedAsync(string command, string busId, CancellationToken cancellationToken)
    {
        if (!DeskUsb.IsValidBusId(busId))
        {
            throw new BusinessException("Ungültige Bus-ID.");
        }

        if (!IsInstalled)
        {
            throw new BusinessException("usbipd-win ist nicht installiert.");
        }

        var code = await Runner.RunElevatedAsync(ProgramPath, [command, "--busid", busId], cancellationToken);
        Log.Info($"usbipd {command} {busId}: {code?.ToString(CultureInfo.InvariantCulture) ?? "declined"}.");
        if (code is null)
        {
            return false;
        }

        if (code != 0)
        {
            throw new BusinessException(command == "bind"
                ? $"usbipd konnte das Gerät nicht freigeben ({code})."
                : $"usbipd konnte die Freigabe des Geräts nicht aufheben ({code}).");
        }

        return true;
    }

    private static async Task<VerifiedFile> FetchAsync(UsbipdPackage package, string folder, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, package.FileName);
        if (VerifiedFile.Open(path, package.Bytes, package.Sha256) is { } there)
        {
            return there;
        }

        using var client = HandlerForTests is null ? new HttpClient { Timeout = TimeSpan.FromMinutes(5) } : new HttpClient(HandlerForTests, disposeHandler: false);
        client.DefaultRequestHeaders.UserAgent.ParseAdd(Http.UserAgent);
        var part = path + "." + Guid.NewGuid().ToString("N")[..8] + ".part";
        try
        {
            using (var response = await client.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength is { } announced && announced != package.Bytes)
                {
                    throw new InvalidDataException("Die Datei hat nicht die feste Größe.");
                }

                await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var target = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    total += read;
                    if (total > package.Bytes)
                    {
                        throw new InvalidDataException("Die Datei ist größer als sie sein darf.");
                    }

                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }
            }

            if (VerifiedFile.Hash(part, package.Bytes) != package.Sha256)
            {
                throw new InvalidDataException("Die Datei ist nicht die festgelegte (SHA-256).");
            }

            File.Move(part, path, overwrite: true);
            return VerifiedFile.Open(path, package.Bytes, package.Sha256) ?? throw new InvalidDataException("Die Datei hat sich nach der Prüfung geändert.");
        }
        finally
        {
            try
            {
                File.Delete(part);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>The real programs: usbipd without window, the elevated ones through the shell's "runas" (UAC).</summary>
    private sealed class ProcessRunner : IUsbipdRunner
    {
        public static readonly ProcessRunner Instance = new();

        public async Task<(int Code, string Output)> RunAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            var start = new ProcessStartInfo(program)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            using var process = Process.Start(start) ?? throw new InvalidOperationException(program + " did not start.");
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
                return (process.ExitCode, await output + await errors);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill();
                }
                catch (InvalidOperationException)
                {
                }

                throw new IOException(Path.GetFileName(program) + " did not answer in time.");
            }
        }

        public async Task<int?> RunElevatedAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            var start = new ProcessStartInfo(program)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                Arguments = string.Join(' ', arguments.Select(Quote)),
            };
            try
            {
                using var process = Process.Start(start) ?? throw new InvalidOperationException(program + " did not start.");
                await process.WaitForExitAsync(cancellationToken);
                return process.ExitCode;
            }
            catch (System.ComponentModel.Win32Exception exception) when (exception.NativeErrorCode == 1223)
            {
                // the question for administrator rights was declined
                return null;
            }
        }

        private static string Quote(string argument) => argument.Length > 0 && !argument.Any(character => char.IsWhiteSpace(character) || character == '"') ? argument : "\"" + argument.Replace("\"", "\\\"") + "\"";
    }
}

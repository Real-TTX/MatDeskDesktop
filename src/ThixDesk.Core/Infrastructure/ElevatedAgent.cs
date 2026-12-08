using System.ComponentModel;
using System.Diagnostics;
using ThixDesk.Core.Models;

namespace ThixDesk.Core.Infrastructure;

/// <summary>
/// Runs the Matgate agent's setup with the rights of an administrator - what installing and removing a service takes. Windows asks through the user account control (the
/// shield: "Möchten Sie zulassen, dass diese App Änderungen vornimmt?"), macOS through its own password dialog; nobody who cannot answer it gets anything installed.
/// The token of the device never goes on a command line (every process of the computer can read those): it is in a file that only this user can read, which the agent deletes
/// as soon as it has read it (and this class deletes too).
/// </summary>
internal static class ElevatedAgent
{
    /// <summary>Tests play the elevated process: they get the program and the arguments, and answer with its exit code.</summary>
    internal static Func<string, IReadOnlyList<string>, CancellationToken, Task<int>>? RunnerForTests { get; set; }

    /// <summary>Where the installed agent is - what "uninstall --desk" is run from: the program in the program folder that only administrators may write, never a copy a user could swap.</summary>
    public static string InstalledProgram => OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Matgate Agent", "matgate-agent.exe")
        : "/usr/local/lib/matgate-agent/matgate-agent";

    internal static Func<string>? InstalledProgramForTests { get; set; }

    public static string InstalledProgramPath => InstalledProgramForTests?.Invoke() ?? InstalledProgram;

    public static bool IsInstalled => File.Exists(InstalledProgramPath);

    /// <summary>The exit code the macOS shell command reports when the copy of the program is not the checked one (nothing was run).</summary>
    internal const int PackageCheckFailed = 97;

    private const string ExitMarker = "__exit=";

    /// <summary>
    /// Runs <paramref name="program"/> with <paramref name="arguments"/> as an administrator and waits for it (at most five minutes: somebody has to answer the question). The exit code.
    /// <paramref name="expectedSha256"/> (setup, from a folder of the user): on macOS the shell command first copies the program to a folder only root can write and checks the checksum THERE,
    /// then runs that copy - so a swap in the user's folder cannot reach root. On Windows the caller holds the file (<see cref="AgentProgram"/>) while this runs. Null for the installed program
    /// (only administrators may write there).
    /// </summary>
    public static async Task<int> RunAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken, string? expectedSha256 = null)
    {
        if (RunnerForTests is { } runner)
        {
            return await runner(program, arguments, cancellationToken);
        }

        return OperatingSystem.IsWindows()
            ? await RunWindowsAsync(program, arguments, cancellationToken)
            : await RunMacAsync(program, arguments, expectedSha256, administrator: true, cancellationToken);
    }

    private static async Task<int> RunWindowsAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            var info = new ProcessStartInfo(program) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            foreach (var argument in arguments)
            {
                info.ArgumentList.Add(argument);
            }

            using var process = Process.Start(info) ?? throw new BusinessException("Das Einrichten konnte nicht gestartet werden.");
            await process.WaitForExitAsync(limit.Token);
            return process.ExitCode;
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223 || exception.Message.Contains("canceled", StringComparison.OrdinalIgnoreCase))
        {
            // ERROR_CANCELLED: the question was answered with "Nein".
            throw new BusinessException(DeclinedText);
        }
        catch (Win32Exception exception)
        {
            Log.Warning($"Elevated start of the agent failed: {exception.Message}");
            throw new BusinessException("Das Einrichten mit Administratorrechten konnte nicht gestartet werden.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new BusinessException(TimeoutText);
        }
    }

    private const string DeclinedText = "Die Rückfrage nach Administratorrechten wurde abgelehnt – ohne sie lässt sich der Agent nicht als Dienst einrichten oder entfernen.";

    private const string TimeoutText = "Das Einrichten hat nicht in fünf Minuten geantwortet (wurde die Rückfrage nach Administratorrechten übersehen?).";

    /// <summary>
    /// macOS: <c>osascript</c> with <c>do shell script ... with administrator privileges</c>. AppleScript turns every exit status other than 0 into an error and <c>osascript</c> itself then ends
    /// with 1, so the status of the agent is carried in the output (<c>__exit=N</c>) and read from there. The user's "Abbrechen" in the password window is error -128 on stderr.
    /// <paramref name="administrator"/> false is for the test on a Mac (no password window).
    /// </summary>
    internal static async Task<int> RunMacAsync(string program, IReadOnlyList<string> arguments, string? expectedSha256, bool administrator, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromMinutes(5));
        Process? process = null;
        try
        {
            process = Process.Start(MacStartInfo(MacShellCommand(program, arguments, expectedSha256), administrator)) ?? throw new BusinessException("Das Einrichten konnte nicht gestartet werden.");
            var output = process.StandardOutput.ReadToEndAsync(limit.Token);
            var errors = process.StandardError.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token);
            var parsed = ParseMacResult(await output, await errors, process.ExitCode);
            if (parsed.Declined)
            {
                throw new BusinessException(DeclinedText);
            }

            return parsed.Exit;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new BusinessException(TimeoutText);
        }
        finally
        {
            // A password window nobody answered would install later, with the device already taken away: it goes with its process.
            if (process is { HasExited: false })
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
                {
                    Log.Warning("The password window of the setup could not be closed: " + exception.Message);
                }
            }

            process?.Dispose();
        }
    }

    internal static ProcessStartInfo MacStartInfo(string shellCommand, bool administrator)
    {
        var info = new ProcessStartInfo("/usr/bin/osascript") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        info.ArgumentList.Add("-e");
        info.ArgumentList.Add($"do shell script \"{shellCommand.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"{(administrator ? " with administrator privileges" : "")}");
        return info;
    }

    /// <summary>
    /// The shell command of the elevated run. With a checksum: a folder of root's own (<c>mktemp -d</c>, mode 700), the program copied there, its sha256 checked there and only then run from there
    /// (exit <see cref="PackageCheckFailed"/> when it does not match, nothing is run); the folder is removed afterwards. Whatever happens, the last line says <c>__exit=N</c>.
    /// </summary>
    internal static string MacShellCommand(string program, IReadOnlyList<string> arguments, string? expectedSha256)
    {
        var args = string.Join(' ', arguments.Select(ShellQuote));
        if (expectedSha256 is null)
        {
            return $"{ShellQuote(program)} {args}; rc=$?; echo; echo {ExitMarker}$rc";
        }

        var name = ShellQuote(Path.GetFileName(program));
        return "rc=" + PackageCheckFailed + "; d=$(/usr/bin/mktemp -d -t thixdesk); "
            + $"if [ -n \"$d\" ] && /bin/cp {ShellQuote(program)} \"$d\"/{name} && /bin/chmod 700 \"$d\"/{name} "
            + $"&& [ \"$(/usr/bin/shasum -a 256 \"$d\"/{name} | /usr/bin/cut -d' ' -f1 | /usr/bin/tr 'A-F' 'a-f')\" = {ShellQuote(expectedSha256.ToLowerInvariant())} ]; then "
            + $"\"$d\"/{name} {args}; rc=$?; fi; "
            + "[ -n \"$d\" ] && /bin/rm -rf \"$d\"; echo; echo " + ExitMarker + "$rc";
    }

    /// <summary>The agent's exit status out of what <c>osascript</c> printed; "declined" when the person closed the password window (AppleScript error -128, "User canceled").</summary>
    internal static (int Exit, bool Declined) ParseMacResult(string output, string errors, int osascriptExit)
    {
        var at = output.LastIndexOf(ExitMarker, StringComparison.Ordinal);
        if (at >= 0)
        {
            var digits = new string(output[(at + ExitMarker.Length)..].TakeWhile(char.IsAsciiDigit).ToArray());
            if (int.TryParse(digits, out var exit))
            {
                return (exit, false);
            }
        }

        if (errors.Contains("(-128)", StringComparison.Ordinal) || errors.Contains("User canceled", StringComparison.OrdinalIgnoreCase))
        {
            return (osascriptExit, true);
        }

        return (osascriptExit, false);
    }

    private static string ShellQuote(string text) => "'" + text.Replace("'", "'\\''") + "'";

    /// <summary>
    /// Writes the token for the agent into a file that only this user can read (and the system), in a folder of its own, and gives its path. <see cref="DeleteTokenFile"/> removes it
    /// whatever happened.
    /// </summary>
    public static string WriteTokenFile(string token)
    {
        var folder = Path.Combine(AppPaths.DataDirectory, "tmp");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".token");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (var stream = new FileStream(path, options))
        {
            stream.Write(System.Text.Encoding.UTF8.GetBytes(token));
        }

        return path;
    }

    public static void DeleteTokenFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning("The file with the device token could not be deleted: " + exception.Message);
        }
    }

    /// <summary>Token files that a crash left behind (ThixDesk ended while the agent was being set up): deleted at the next start.</summary>
    public static void DeleteLeftoverTokenFiles()
    {
        var folder = Path.Combine(AppPaths.DataDirectory, "tmp");
        if (!Directory.Exists(folder))
        {
            return;
        }

        foreach (var file in Directory.GetFiles(folder, "*.token"))
        {
            DeleteTokenFile(file);
        }
    }
}

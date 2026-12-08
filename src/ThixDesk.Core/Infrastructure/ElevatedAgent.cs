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

    /// <summary>
    /// Runs <paramref name="program"/> with <paramref name="arguments"/> as an administrator and waits for it (at most five minutes: somebody has to answer the question). The exit code.
    /// While it runs, nobody can write to the program file (it is held open for reading): between the check of the file and its start with administrator rights it cannot be swapped.
    /// </summary>
    public static async Task<int> RunAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken, bool holdProgram = true)
    {
        if (RunnerForTests is { } runner)
        {
            return await runner(program, arguments, cancellationToken);
        }

        // Not for the installed program (only administrators may write there, and its own uninstall removes it): the hold is for a copy in a folder of the user.
        using var hold = holdProgram ? new FileStream(program, FileMode.Open, FileAccess.Read, FileShare.Read) : null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            using var process = Process.Start(StartInfo(program, arguments)) ?? throw new BusinessException("Das Einrichten konnte nicht gestartet werden.");
            await process.WaitForExitAsync(limit.Token);
            return process.ExitCode;
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223 || exception.Message.Contains("canceled", StringComparison.OrdinalIgnoreCase))
        {
            // ERROR_CANCELLED: the question was answered with "Nein".
            throw new BusinessException("Die Rückfrage nach Administratorrechten wurde abgelehnt – ohne sie lässt sich der Agent nicht als Dienst einrichten.");
        }
        catch (Win32Exception exception)
        {
            Log.Warning($"Elevated start of the agent failed: {exception.Message}");
            throw new BusinessException("Das Einrichten mit Administratorrechten konnte nicht gestartet werden.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new BusinessException("Das Einrichten hat nicht in fünf Minuten geantwortet (wurde die Rückfrage nach Administratorrechten übersehen?).");
        }
    }

    private static ProcessStartInfo StartInfo(string program, IReadOnlyList<string> arguments)
    {
        if (OperatingSystem.IsWindows())
        {
            var info = new ProcessStartInfo(program) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            foreach (var argument in arguments)
            {
                info.ArgumentList.Add(argument);
            }

            return info;
        }

        // macOS: AppleScript runs a shell command "with administrator privileges" - the system asks for the password.
        var command = string.Join(' ', new[] { program }.Concat(arguments).Select(ShellQuote));
        var script = new ProcessStartInfo("/usr/bin/osascript") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        script.ArgumentList.Add("-e");
        script.ArgumentList.Add($"do shell script \"{command.Replace("\\", "\\\\").Replace("\"", "\\\"")}\" with administrator privileges");
        return script;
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

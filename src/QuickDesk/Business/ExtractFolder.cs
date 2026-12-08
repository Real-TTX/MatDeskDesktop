using System.Diagnostics;

namespace QuickDesk.Business;

/// <summary>
/// The one thing QuickDesk leaves in the file system on Windows: the single file unpacks its native libraries (Skia, HarfBuzz, ANGLE - a few MB) to
/// <c>%TEMP%\.net\&lt;file name&gt;\&lt;hash&gt;</c>, and the file name carries the whole code (server address and invitation). "Nichts bleibt zurück" needs this folder gone after
/// the program ended - it cannot delete it itself (the libraries are in use), so it asks a hidden <c>cmd</c> to do it a moment after the exit - and the folders of earlier
/// runs (the program was killed, the clean-up failed) are removed at the next start. Folders of QuickDesk files that are in use now are not touched: only those not
/// written to for an hour.
/// </summary>
public static class ExtractFolder
{
    private const string Root = ".net";

    /// <summary>
    /// The folder the single-file program unpacked itself to (<c>...\.net\&lt;file name&gt;</c>) when <paramref name="baseDirectory"/> is <c>...\.net\&lt;file name&gt;\&lt;hash&gt;</c>;
    /// null when the program did not unpack itself (it runs from its build folder, macOS).
    /// </summary>
    public static string? OwnOf(string? baseDirectory)
    {
        if (string.IsNullOrEmpty(baseDirectory))
        {
            return null;
        }

        var hashFolder = baseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var nameFolder = Path.GetDirectoryName(hashFolder);
        if (string.IsNullOrEmpty(nameFolder) || Path.GetDirectoryName(nameFolder) is not { Length: > 0 } rootFolder || !Path.GetFileName(rootFolder).Equals(Root, StringComparison.Ordinal))
        {
            return null;
        }

        return Path.GetFileName(nameFolder).StartsWith("QuickDesk", StringComparison.OrdinalIgnoreCase) ? nameFolder : null;
    }

    /// <summary>Removes the unpacked folders of other QuickDesk files that have not been written to for <paramref name="age"/>; what is in use or cannot be removed stays. Returns how many went.</summary>
    public static int RemoveStale(string ownFolder, TimeSpan age, DateTime? now = null)
    {
        var root = Path.GetDirectoryName(ownFolder);
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
        {
            return 0;
        }

        var removed = 0;
        var limit = (now ?? DateTime.UtcNow) - age;
        foreach (var folder in Directory.GetDirectories(root, "QuickDesk*"))
        {
            if (string.Equals(folder, ownFolder, StringComparison.OrdinalIgnoreCase) || Directory.GetLastWriteTimeUtc(folder) > limit)
            {
                continue;
            }

            try
            {
                Directory.Delete(folder, recursive: true);
                removed++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // in use by a running QuickDesk, or locked for a moment: next time
            }
        }

        return removed;
    }

    /// <summary>Starts a hidden <c>cmd</c> that removes the folder a few seconds from now, when this process has ended and let go of its libraries. Windows only; false when it did not start.</summary>
    public static bool RemoveAfterExit(string folder)
    {
        // The folder is put into a command line: only a path that needs no quoting tricks.
        if (!OperatingSystem.IsWindows() || folder.IndexOfAny(['"', '&', '%', '^', '|', '<', '>', '\r', '\n']) >= 0)
        {
            return false;
        }

        try
        {
            using var cmd = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c ping -n 4 127.0.0.1 >nul & rd /s /q \"{folder}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            return cmd is not null;
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}

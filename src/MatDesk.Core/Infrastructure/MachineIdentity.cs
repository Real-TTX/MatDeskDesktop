using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace MatDesk.Core.Infrastructure;

/// <summary>
/// What tells this computer from another one of the same name: a hash of the system's own machine id (Windows <c>MachineGuid</c>, macOS <c>IOPlatformUUID</c>), salted so that the
/// id itself never leaves the computer. The server keeps it with the device of "Unbeaufsichtigter Zugriff": MatDesk finds its own device again by it (the same computer,
/// set up before, settings lost) - and never takes over that of another computer which happens to have the same name (a Mac's host name is often "MacBook-Pro").
/// Null when the system does not say: then no device is reused.
/// </summary>
internal static class MachineIdentity
{
    private static string? _cached;
    private static bool _read;

    /// <summary>Tests set the id (the empty text: the system does not say).</summary>
    internal static string? ForTests { get; set; }

    public static string? InstallId
    {
        get
        {
            if (ForTests is { } pinned)
            {
                return pinned.Length == 0 ? null : pinned;
            }

            if (!_read)
            {
                _cached = Hash(ReadMachineId());
                _read = true;
            }

            return _cached;
        }
    }

    internal static string? Hash(string? machineId) =>
        string.IsNullOrWhiteSpace(machineId)
            ? null
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("matdesk-device:" + machineId.Trim().ToLowerInvariant())))[..32].ToLowerInvariant();

    private static string? ReadMachineId()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                return ReadWindows();
            }

            if (OperatingSystem.IsMacOS())
            {
                return ReadMac();
            }

            if (OperatingSystem.IsLinux())
            {
                return File.ReadAllText("/etc/machine-id").Trim();
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception or System.Security.SecurityException)
        {
            Log.Warning("The machine id could not be read: " + exception.Message);
        }

        return null;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static string? ReadWindows()
    {
        using var baseKey = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64);
        using var key = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
        return key?.GetValue("MachineGuid") as string;
    }

    private static string? ReadMac()
    {
        var info = new ProcessStartInfo("/usr/sbin/ioreg") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        info.ArgumentList.Add("-rd1");
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("IOPlatformExpertDevice");
        using var process = Process.Start(info);
        if (process is null)
        {
            return null;
        }

        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit(5000);
        return ParseIoreg(output);
    }

    /// <summary>The <c>IOPlatformUUID</c> in the output of <c>ioreg -rd1 -c IOPlatformExpertDevice</c> (a line <c>"IOPlatformUUID" = "…"</c>).</summary>
    internal static string? ParseIoreg(string output)
    {
        foreach (var line in output.Split('\n'))
        {
            if (line.Contains("\"IOPlatformUUID\"", StringComparison.Ordinal))
            {
                var parts = line.Split('"');
                return parts.Length >= 4 ? parts[^2] : null;
            }
        }

        return null;
    }
}

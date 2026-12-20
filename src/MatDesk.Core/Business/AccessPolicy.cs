using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Win32;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Core.Business;

/// <summary>
/// The permission checks of the business layer. Every service calls them itself before it changes something, whatever
/// the UI shows or hides.
///
/// An administrator can restrict MatDesk with machine policies (value 1 / true):
///   Windows: HKLM\SOFTWARE\Policies\MatDesk (DWORD)
///   macOS:   a configuration profile for the domain info.schmoldt.matdesk.desktop (/Library/Managed Preferences)
/// Policies:
///   LockConfiguration     settings and servers are read-only (connecting still works); the cloud sync pauses too
///   DisableUpdates        no update check, no update installation
///   DisableServers        no new servers, no sign-in (sessions through known servers keep working) - and nothing is taken over from MatCloud
///   DisableCloud          no connection to MatCloud (the servers and favourites are not synced)
///   DisableSharing        "Diesen PC freigeben" is not possible (neither with the question nor unattended)
///   DisableUnattended     no "Unbeaufsichtigter Zugriff" (installing the agent as a service); sharing with the question stays
/// </summary>
public static class AccessPolicy
{
    public const string MacPolicyDomain = "info.schmoldt.matdesk.desktop";

    private const string PolicyKeyPath = @"SOFTWARE\Policies\MatDesk";

    private static readonly string MacPolicyFile = $"/Library/Managed Preferences/{MacPolicyDomain}.plist";

    private static Func<string, bool> _readPolicy = ReadMachinePolicy;

    private static (DateTime Written, Dictionary<string, bool> Values) _macPolicies = (DateTime.MinValue, []);

    public static bool IsConfigurationLocked => _readPolicy("LockConfiguration");

    public static bool AreUpdatesDisabled => _readPolicy("DisableUpdates");

    public static bool AreServersDisabled => _readPolicy("DisableServers");

    public static bool IsCloudDisabled => _readPolicy("DisableCloud");

    public static bool IsSharingDisabled => _readPolicy("DisableSharing");

    public static bool IsUnattendedDisabled => _readPolicy("DisableUnattended");


    public static void EnsureServersAllowed()
    {
        if (AreServersDisabled)
        {
            throw new BusinessException(T("Server einzurichten und sich anzumelden wurde von einem Administrator deaktiviert (Richtlinie DisableServers).", "An administrator has turned off setting up servers and signing in (policy DisableServers)."));
        }
    }

    public static void EnsureSharingAllowed()
    {
        if (IsSharingDisabled)
        {
            throw new BusinessException(T("Diesen PC freizugeben wurde von einem Administrator deaktiviert (Richtlinie DisableSharing).", "An administrator has turned off sharing this PC (policy DisableSharing)."));
        }
    }

    public static void EnsureUnattendedAllowed()
    {
        EnsureSharingAllowed();
        if (IsUnattendedDisabled)
        {
            throw new BusinessException(T("Unbeaufsichtigten Zugriff einzurichten wurde von einem Administrator deaktiviert (Richtlinie DisableUnattended).", "An administrator has turned off setting up unattended access (policy DisableUnattended)."));
        }
    }

    public static void EnsureCloudAllowed()
    {
        if (IsCloudDisabled)
        {
            throw new BusinessException(T("Der Abgleich mit der MatCloud wurde von einem Administrator deaktiviert (Richtlinie DisableCloud).", "An administrator has turned off syncing with MatCloud (policy DisableCloud)."));
        }
    }

    public static void EnsureConfigurationEditable()
    {
        if (IsConfigurationLocked)
        {
            throw new BusinessException(T("Die Einstellungen wurden von einem Administrator gesperrt (Richtlinie LockConfiguration).", "An administrator has locked the settings (policy LockConfiguration)."));
        }
    }

    public static void EnsureUpdatesAllowed()
    {
        if (AreUpdatesDisabled)
        {
            throw new BusinessException(T("Updates wurden von einem Administrator deaktiviert (Richtlinie DisableUpdates).", "An administrator has turned off updates (policy DisableUpdates)."));
        }
    }

    /// <summary>Tests replace the registry with their own answers.</summary>
    internal static void UsePolicyReaderForTests(Func<string, bool>? reader) => _readPolicy = reader ?? ReadMachinePolicy;

    private static bool ReadMachinePolicy(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            return ReadWindowsPolicy(name);
        }

        return OperatingSystem.IsMacOS() && ReadMacPolicies().GetValueOrDefault(name);
    }

    [SupportedOSPlatform("windows")]
    private static bool ReadWindowsPolicy(string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey(PolicyKeyPath);
        return key?.GetValue(name) is int value && value == 1;
    }

    /// <summary>The managed preferences are a (binary) plist; plutil turns it into JSON. Read again only after a change.</summary>
    private static Dictionary<string, bool> ReadMacPolicies()
    {
        var written = File.Exists(MacPolicyFile) ? File.GetLastWriteTimeUtc(MacPolicyFile) : DateTime.MinValue;
        if (written == _macPolicies.Written)
        {
            return _macPolicies.Values;
        }

        var values = new Dictionary<string, bool>();
        if (written != DateTime.MinValue)
        {
            try
            {
                var startInfo = new ProcessStartInfo("/usr/bin/plutil") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var argument in new[] { "-convert", "json", "-o", "-", MacPolicyFile })
                {
                    startInfo.ArgumentList.Add(argument);
                }

                using var process = Process.Start(startInfo)!;
                var json = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                using var document = JsonDocument.Parse(json);
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    values[property.Name] = property.Value.ValueKind == JsonValueKind.True ||
                                            (property.Value.ValueKind == JsonValueKind.Number && property.Value.GetInt32() == 1);
                }
            }
            catch (Exception exception) when (exception is IOException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Log.Warning($"Could not read the policies in {MacPolicyFile}: {exception.Message}");
            }
        }

        _macPolicies = (written, values);
        return values;
    }
}

using System.Runtime.Versioning;
using Microsoft.Win32;

namespace MatDesk.Core.Business.Usb;

/// <summary>Who can reach usbipd's port 3240 on this PC (Einstellungen › USB).</summary>
public enum UsbipdReach
{
    /// <summary>Not Windows, or the firewall's state could not be read.</summary>
    Unknown,

    /// <summary>"nur dieser PC": no inbound rule lets the LAN in (MatDesk only ever connects to 127.0.0.1:3240; loopback is not filtered by Windows Firewall).</summary>
    ThisPcOnly,

    /// <summary>The MSI's own inbound rule "usbipd" (TCP 3240, local subnet) is enabled: "im lokalen Netz erreichbar – Absichern" disables it.</summary>
    LocalNetwork,

    /// <summary>Another enabled inbound rule (not the MSI's) opens port 3240 or usbipd.exe: MatDesk does not touch rules it did not make; the person checks them in the Windows Firewall.</summary>
    OtherRule,

    /// <summary>Windows Firewall is switched off for a network profile: every port of this PC is reachable from the LAN.</summary>
    FirewallOff,
}

/// <summary>What the firewall says about usbipd: the reach and whether the MSI's rule is still enabled (then "Absichern" / the next elevated step disables it).</summary>
public sealed record UsbipdExposure(UsbipdReach Reach, bool MsiRuleEnabled)
{
    /// <summary>The elevated step has something to do: the MSI's inbound rule is still enabled.</summary>
    public bool NeedsSecuring => MsiRuleEnabled;
}

/// <summary>The raw firewall data read from the registry: the rule strings ("v2.33|Action=Allow|Active=TRUE|Dir=In|…|Name=usbipd|…") and per profile whether the firewall is on.</summary>
public sealed record FirewallSnapshot(IReadOnlyList<string> Rules, IReadOnlyList<bool> ProfilesOn);

/// <summary>
/// usbipd-win must not be reachable from the LAN: the viewer bridges a device to the steered PC through MatDesk's own connection and talks to usbipd only on 127.0.0.1:3240.
/// <para>
/// What usbipd-win 5.3.0 does (verified in its source, tag v5.3.0): its server listens on ALL interfaces - <c>TcpListener.Create(port)</c> in <c>Usbipd/Server.cs</c>, a dual-mode
/// IPv6Any socket - and only the port is configurable (<c>usbipd:Port</c>, from environment variables or the command line; there is no listen-address setting and no appsettings file).
/// Its MSI (<c>Installer/Server.wxs</c>, WiX <c>fw:FirewallException Id="usbipd" Name="usbipd" Protocol="tcp" Port="3240" Profile="all" Scope="localSubnet"</c>, no grouping) creates
/// ONE inbound allow rule named "usbipd" for usbipd.exe. So the strongest safe step is to disable that rule
/// (<c>netsh advfirewall firewall set rule name=usbipd dir=in new enable=no</c>, administrator rights): Windows Firewall does not filter loopback, so 127.0.0.1 keeps working.
/// A repair or upgrade of the MSI creates the rule again - the state then says so and the next elevated step disables it again.
/// </para>
/// The state is read WITHOUT rights from the registry (<c>HKLM\SYSTEM\…\FirewallPolicy\FirewallRules</c> and the profiles' <c>EnableFirewall</c>, plus the group policy's copies).
/// </summary>
public static class UsbipdFirewall
{
    /// <summary>The MSI's rule (WiX <c>FirewallException Name="usbipd"</c>).</summary>
    public const string RuleName = "usbipd";

    private const string PolicyKey = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy";

    private const string GroupPolicyKey = @"SOFTWARE\Policies\Microsoft\WindowsFirewall";

    private static readonly string[] Profiles = ["DomainProfile", "StandardProfile", "PublicProfile"];

    /// <summary>The arguments of netsh that disable the MSI's inbound rule (run with administrator rights).</summary>
    public static IReadOnlyList<string> DisableArguments => ["advfirewall", "firewall", "set", "rule", "name=" + RuleName, "dir=in", "new", "enable=no"];

    /// <summary>netsh.exe of this Windows.</summary>
    public static string NetshPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "netsh.exe");

    /// <summary>Tests: the firewall data instead of the registry (never read in tests).</summary>
    internal static Func<FirewallSnapshot?>? SnapshotForTests { get; set; }

    /// <summary>Who can reach usbipd now (read only, no rights needed).</summary>
    public static UsbipdExposure Read()
    {
        var snapshot = SnapshotForTests is { } fake ? fake() : OperatingSystem.IsWindows() ? ReadRegistry() : null;
        return snapshot is null ? new UsbipdExposure(UsbipdReach.Unknown, false) : Judge(snapshot);
    }

    /// <summary>The reach of a snapshot: firewall off beats everything, then the MSI's enabled rule, then another rule; else this PC only.</summary>
    public static UsbipdExposure Judge(FirewallSnapshot snapshot)
    {
        var rules = snapshot.Rules.Select(Parse).Where(rule => rule.IsEnabledInboundAllow).ToList();
        var msiRule = rules.Any(rule => rule.IsMsiRule);
        var other = rules.Any(rule => !rule.IsMsiRule && rule.OpensUsbipd);
        var reach = snapshot.ProfilesOn.Any(on => !on) ? UsbipdReach.FirewallOff
            : msiRule ? UsbipdReach.LocalNetwork
            : other ? UsbipdReach.OtherRule
            : UsbipdReach.ThisPcOnly;
        return new UsbipdExposure(reach, msiRule);
    }

    /// <summary>One rule string of the registry ("v2.33|Action=Allow|Active=TRUE|Dir=In|Protocol=6|LPort=3240|App=…|Name=usbipd|…") as its fields.</summary>
    public static FirewallRule Parse(string text)
    {
        var fields = new List<KeyValuePair<string, string>>();
        foreach (var part in text.Split('|'))
        {
            var equals = part.IndexOf('=', StringComparison.Ordinal);
            if (equals > 0)
            {
                fields.Add(new(part[..equals], part[(equals + 1)..]));
            }
        }

        return new FirewallRule(fields);
    }

    /// <summary>The fields of one firewall rule (keys may repeat, e.g. several <c>LPort</c>).</summary>
    public sealed class FirewallRule(IReadOnlyList<KeyValuePair<string, string>> fields)
    {
        private string? One(string key) => fields.FirstOrDefault(field => string.Equals(field.Key, key, StringComparison.OrdinalIgnoreCase)).Value;

        private IEnumerable<string> All(string key) => fields.Where(field => string.Equals(field.Key, key, StringComparison.OrdinalIgnoreCase)).Select(field => field.Value);

        public string? Name => One("Name");

        public bool IsEnabledInboundAllow =>
            string.Equals(One("Active"), "TRUE", StringComparison.OrdinalIgnoreCase)
            && string.Equals(One("Dir"), "In", StringComparison.OrdinalIgnoreCase)
            && string.Equals(One("Action"), "Allow", StringComparison.OrdinalIgnoreCase);

        public bool IsMsiRule => string.Equals(Name, RuleName, StringComparison.Ordinal);

        /// <summary>It lets something in to usbipd: port 3240 (or a range with it) or the program usbipd.exe.</summary>
        public bool OpensUsbipd =>
            All("LPort").SelectMany(value => value.Split(',')).Any(Covers3240)
            || All("App").Any(app => app.EndsWith(@"\usbipd.exe", StringComparison.OrdinalIgnoreCase));

        private static bool Covers3240(string port)
        {
            var range = port.Trim().Split('-');
            return range.Length switch
            {
                1 => int.TryParse(range[0], out var only) && only == UsbipdWin.Port,
                2 => int.TryParse(range[0], out var from) && int.TryParse(range[1], out var to) && from <= UsbipdWin.Port && UsbipdWin.Port <= to,
                _ => false,
            };
        }
    }

    [SupportedOSPlatform("windows")]
    private static FirewallSnapshot? ReadRegistry()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            var rules = new List<string>();
            foreach (var path in new[] { PolicyKey + @"\FirewallRules", GroupPolicyKey + @"\FirewallRules" })
            {
                using var key = Registry.LocalMachine.OpenSubKey(path, false);
                if (key is null)
                {
                    continue;
                }

                rules.AddRange(key.GetValueNames().Select(name => key.GetValue(name) as string).OfType<string>());
            }

            var profiles = new List<bool>();
            foreach (var profile in Profiles)
            {
                // the group policy's value wins over the local one; none = on (Windows' default)
                var on = EnableFirewall(GroupPolicyKey + @"\" + profile) ?? EnableFirewall(PolicyKey + @"\" + profile) ?? true;
                profiles.Add(on);
            }

            return new FirewallSnapshot(rules, profiles);
        }
        catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            Infrastructure.Log.Warning("USB: the firewall's state could not be read: " + exception.Message);
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool? EnableFirewall(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        using var key = Registry.LocalMachine.OpenSubKey(path, false);
        return key?.GetValue("EnableFirewall") is int value ? value != 0 : null;
    }
}

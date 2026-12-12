using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace MatDesk.Core.Infrastructure;

/// <summary>What a secret is: it decides the Keychain service (macOS) and the DPAPI entropy (Windows).</summary>
internal enum SecretKind
{
    /// <summary>The device token of a desk server (Matgate, MatDesk).</summary>
    Server,

    /// <summary>The device token of MatCloud.</summary>
    Cloud,
}

/// <summary>
/// Keeps secrets where only this user can read them: Windows DPAPI (the protected value lives in our files), macOS Keychain
/// (generic password "info.schmoldt.matdesk.desktop.&lt;kind&gt;", the value in our files stays empty). No secret ever goes into a log
/// or to the cloud.
/// </summary>
internal static class TokenStore
{
    private static readonly Dictionary<string, string> TestTokens = [];
    private static bool _useTestStore;

    /// <summary>Stores the secret; returns the value to keep in our files (Windows) or an empty string (Keychain).</summary>
    public static string Save(string account, string secret, SecretKind kind = SecretKind.Server)
    {
        if (_useTestStore)
        {
            TestTokens[$"{kind}/{account}"] = secret;
            return "test";
        }

        if (OperatingSystem.IsWindows())
        {
            return Convert.ToBase64String(Protect(secret, kind));
        }

        if (OperatingSystem.IsMacOS())
        {
            RunSecurity("add-generic-password", "-U", "-a", account, "-s", ServiceOf(kind), "-w", secret);
            return "";
        }

        return Convert.ToBase64String(Encoding.UTF8.GetBytes(secret));
    }

    public static string? Read(string account, string protectedValue, SecretKind kind = SecretKind.Server)
    {
        if (_useTestStore)
        {
            return TestTokens.GetValueOrDefault($"{kind}/{account}");
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                return protectedValue.Length == 0 ? null : Unprotect(Convert.FromBase64String(protectedValue), kind);
            }

            if (OperatingSystem.IsMacOS())
            {
                return ReadKeychain(account, kind);
            }

            return protectedValue.Length == 0 ? null : Encoding.UTF8.GetString(Convert.FromBase64String(protectedValue));
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or InvalidOperationException or IOException)
        {
            Log.Warning($"A secret ({kind}) could not be read: {exception.GetType().Name}");
            return null;
        }
    }

    public static void Delete(string account, SecretKind kind = SecretKind.Server)
    {
        if (_useTestStore)
        {
            TestTokens.Remove($"{kind}/{account}");
            return;
        }

        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        try
        {
            RunSecurity("delete-generic-password", "-a", account, "-s", ServiceOf(kind));
        }
        catch (InvalidOperationException)
        {
            // not there
        }
    }

    internal static void UseMemoryForTests(bool enabled)
    {
        _useTestStore = enabled;
        TestTokens.Clear();
    }

    private static string ServiceOf(SecretKind kind) => $"info.schmoldt.matdesk.desktop.{kind.ToString().ToLowerInvariant()}";

    private static byte[] EntropyOf(SecretKind kind) => Encoding.UTF8.GetBytes($"MatDesk.{kind}");

    /// <summary>ThixDesk's names (MatDesk until 0.4.59): a secret it stored is read with them when MatDesk's do not open it (LegacyInstallation).</summary>
    private static string OldServiceOf(SecretKind kind) => $"info.schmoldt.thixdesk.{kind.ToString().ToLowerInvariant()}";

    private static byte[] OldEntropyOf(SecretKind kind) => Encoding.UTF8.GetBytes($"ThixDesk.{kind}");

    [SupportedOSPlatform("windows")]
    private static byte[] Protect(string secret, SecretKind kind) =>
        ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), EntropyOf(kind), DataProtectionScope.CurrentUser);

    /// <summary>MatDesk's entropy, else ThixDesk's (a value of ThixDesk taken over with its data folder stays readable as it is).</summary>
    [SupportedOSPlatform("windows")]
    private static string Unprotect(byte[] data, SecretKind kind)
    {
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(data, EntropyOf(kind), DataProtectionScope.CurrentUser));
        }
        catch (CryptographicException)
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(data, OldEntropyOf(kind), DataProtectionScope.CurrentUser));
        }
    }

    /// <summary>Tests: a value protected the way ThixDesk did.</summary>
    [SupportedOSPlatform("windows")]
    internal static string ProtectAsThixDeskForTests(string secret, SecretKind kind) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), OldEntropyOf(kind), DataProtectionScope.CurrentUser));

    /// <summary>Tests: reads a protected value as on Windows, also when the store is in memory.</summary>
    [SupportedOSPlatform("windows")]
    internal static string UnprotectForTests(string protectedValue, SecretKind kind) => Unprotect(Convert.FromBase64String(protectedValue), kind);

    /// <summary>MatDesk's Keychain item, else ThixDesk's: that one is stored again under MatDesk's service and removed.</summary>
    private static string? ReadKeychain(string account, SecretKind kind)
    {
        try
        {
            var secret = RunSecurity("find-generic-password", "-a", account, "-s", ServiceOf(kind), "-w").TrimEnd('\n');
            return secret.Length == 0 ? null : secret;
        }
        catch (InvalidOperationException)
        {
            string old;
            try
            {
                old = RunSecurity("find-generic-password", "-a", account, "-s", OldServiceOf(kind), "-w").TrimEnd('\n');
            }
            catch (InvalidOperationException)
            {
                throw new InvalidOperationException("no Keychain item");
            }

            if (old.Length == 0)
            {
                return null;
            }

            RunSecurity("add-generic-password", "-U", "-a", account, "-s", ServiceOf(kind), "-w", old);
            try
            {
                RunSecurity("delete-generic-password", "-a", account, "-s", OldServiceOf(kind));
            }
            catch (InvalidOperationException)
            {
                // gone already
            }

            Log.Info("A secret of ThixDesk's Keychain item was stored under MatDesk's");
            return old;
        }
    }

    private static string RunSecurity(params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("/usr/bin/security")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("security could not be started");
        var output = process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"security {arguments[0]} failed ({process.ExitCode})");
        }

        return output;
    }
}

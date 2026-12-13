using System.Globalization;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Mat.Remote.Contracts.Desk;
using Microsoft.Win32;

namespace MatDesk.Core.Business.Usb;

/// <summary>A class triple of the device or one of its interfaces (bDeviceClass / bInterfaceClass, subclass, protocol).</summary>
public readonly record struct UsbClassCode(int Class, int SubClass, int Protocol);

/// <summary>
/// A USB device of this PC as usbipd-win lists it (bus id, VID:PID, Windows' name, whether it is shared) and what Windows knows of its classes. <see cref="BlockedReason"/> is what the
/// PC that is steered would refuse anyway (Step 14 B: keyboard/mouse, hub, camera/sound) - such devices are shown greyed with the reason and never offered.
/// </summary>
public sealed record UsbDeviceInfo(string BusId, int Vid, int Pid, string Name, UsbShareState State)
{
    public string? InstanceId { get; init; }

    public string? Serial { get; init; }

    /// <summary>The classes of the device and of its interfaces, as far as Windows says (empty: unknown).</summary>
    public IReadOnlyList<UsbClassCode> Classes { get; init; } = [];

    public string VidPid => $"{Vid:x4}:{Pid:x4}";

    /// <summary>Why it is not offered (German, short), or null.</summary>
    public string? BlockedReason => UsbClassProbe.BlockedReason(Classes, Name);

    public bool IsBlocked => BlockedReason is not null;

    /// <summary>
    /// The class the offer names (<see cref="DeskUsbOffer.Class"/>): HID (3) as soon as the device or ANY of its interfaces is HID - the PC blocks a device with a HID interface that was not offered
    /// as 3 (its question would have kept quiet about "kann sich als Eingabegerät melden"); without known classes Windows' name decides ("USB-Eingabegerät", "HID", security keys). Else the
    /// first class that says something.
    /// </summary>
    public int OfferClass =>
        Classes.Any(code => code.Class == DeskUsbClasses.Hid) || (Classes.Count == 0 && UsbClassProbe.SoundsLikeHid(Name)) ? DeskUsbClasses.Hid
        : Classes.Select(code => code.Class).FirstOrDefault(code => code is not 0x00 and not 0xEF);

    /// <summary>"Massenspeicher", "Seriell", … - the kind in words (German), from <see cref="OfferClass"/>.</summary>
    public string KindText => UsbWords.Kind(DeskUsbClasses.Kind(OfferClass));

    internal UsbDeviceInfo WithClasses(IReadOnlyList<UsbClassCode> classes) => classes.Count == 0 ? this : this with { Classes = classes };

    /// <summary>The device a rule of a computer means (<see cref="DeskUsbRule"/>: VID/PID and, when the rule has one, the serial number).</summary>
    public bool Matches(DeskUsbRule rule) =>
        rule.Vid == Vid && rule.Pid == Pid && (string.IsNullOrEmpty(rule.Serial) || string.Equals(rule.Serial, Serial, StringComparison.OrdinalIgnoreCase));
}

/// <summary>What Windows knows of the classes of a device (read only; a fake in the tests).</summary>
public interface IUsbClassProbe
{
    IReadOnlyList<UsbClassCode> Classes(UsbDeviceInfo device);
}

/// <summary>
/// The classes of a device from Windows' own data, read only: <c>HKLM\SYSTEM\CurrentControlSet\Enum\&lt;instance id&gt;</c> "CompatibleIDs" (<c>USB\Class_03&amp;SubClass_01&amp;Prot_01</c>)
/// and, for a composite device, those of its interfaces (the keys <c>VID_…&amp;PID_…&amp;MI_nn\&lt;ParentIdPrefix&gt;&amp;…</c>). Without them the name decides (<see cref="BlockedReason"/>).
/// </summary>
public static partial class UsbClassProbe
{
    public static IUsbClassProbe Default { get; } = OperatingSystem.IsWindows() ? new RegistryProbe() : new NoProbe();

    /// <summary>The class triples in Windows' compatible ids.</summary>
    public static IEnumerable<UsbClassCode> FromCompatibleIds(IEnumerable<string> ids)
    {
        foreach (var id in ids)
        {
            if (ClassPattern().Match(id) is { Success: true } match)
            {
                yield return new UsbClassCode(
                    int.Parse(match.Groups["c"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                    match.Groups["s"].Success ? int.Parse(match.Groups["s"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture) : -1,
                    match.Groups["p"].Success ? int.Parse(match.Groups["p"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture) : -1);
            }
        }
    }

    [GeneratedRegex(@"^USB\\Class_(?<c>[0-9A-Fa-f]{2})(?:&SubClass_(?<s>[0-9A-Fa-f]{2})(?:&Prot_(?<p>[0-9A-Fa-f]{2}))?)?$", RegexOptions.IgnoreCase)]
    private static partial Regex ClassPattern();

    /// <summary>
    /// What the steered PC would refuse anyway (it decides by the descriptor it reads itself; this only spares the person an offer that cannot work): a HID boot keyboard or mouse, a hub,
    /// audio or video (isochronous - not usable over the internet). Without known classes the name decides (Windows' words for such devices, German and English).
    /// </summary>
    public static string? BlockedReason(IReadOnlyList<UsbClassCode> classes, string name)
    {
        if (classes.Any(code => DeskUsbClasses.IsBootKeyboardOrMouse(code.Class, code.SubClass, code.Protocol)))
        {
            return UsbWords.BlockedKeyboard;
        }

        if (classes.Any(code => code.Class == DeskUsbClasses.Hub))
        {
            return UsbWords.BlockedHub;
        }

        if (classes.Any(code => code.Class is DeskUsbClasses.Video or 0x06))
        {
            return UsbWords.BlockedCamera;
        }

        if (classes.Any(code => code.Class is DeskUsbClasses.Audio or DeskUsbClasses.AudioVideo))
        {
            return UsbWords.BlockedAudio;
        }

        if (classes.Count > 0)
        {
            return null;
        }

        var lower = name.ToLowerInvariant();
        return lower switch
        {
            _ when ContainsAny(lower, "keyboard", "tastatur", "mouse", "maus") => UsbWords.BlockedKeyboard,
            _ when ContainsAny(lower, "hub") => UsbWords.BlockedHub,
            _ when ContainsAny(lower, "camera", "kamera", "webcam") => UsbWords.BlockedCamera,
            _ when ContainsAny(lower, "audio", "microphone", "mikrofon", "headset", "speaker", "lautsprecher") => UsbWords.BlockedAudio,
            _ => null,
        };
    }

    private static bool ContainsAny(string text, params string[] words) => words.Any(text.Contains);

    /// <summary>Windows' name of a device says it has a HID interface ("USB-Eingabegerät", "USB Input Device", "HID-konform", FIDO/security keys).</summary>
    public static bool SoundsLikeHid(string name)
    {
        var lower = name.ToLowerInvariant();
        return ContainsAny(lower, "eingabegerät", "input device", "hid", "fido", "security key", "sicherheitsschlüssel", "yubikey");
    }

    private sealed class NoProbe : IUsbClassProbe
    {
        public IReadOnlyList<UsbClassCode> Classes(UsbDeviceInfo device) => [];
    }

    [SupportedOSPlatform("windows")]
    private sealed class RegistryProbe : IUsbClassProbe
    {
        public IReadOnlyList<UsbClassCode> Classes(UsbDeviceInfo device)
        {
            if (device.InstanceId is not { Length: > 0 } instance || instance.Split('\\') is not { Length: 3 } parts)
            {
                return [];
            }

            try
            {
                using var enumKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + parts[0]);
                using var deviceKey = enumKey?.OpenSubKey(parts[1] + "\\" + parts[2]);
                if (enumKey is null || deviceKey is null)
                {
                    return [];
                }

                var codes = FromCompatibleIds(deviceKey.GetValue("CompatibleIDs") as string[] ?? []).ToList();
                if (deviceKey.GetValue("ParentIdPrefix") is string prefix)
                {
                    // a composite device: its interfaces are VID_x&PID_y&MI_nn\<prefix>&nnnn
                    foreach (var name in enumKey.GetSubKeyNames().Where(name => name.StartsWith(parts[1] + "&MI_", StringComparison.OrdinalIgnoreCase)))
                    {
                        using var interfaces = enumKey.OpenSubKey(name);
                        foreach (var child in interfaces?.GetSubKeyNames().Where(child => child.StartsWith(prefix + "&", StringComparison.OrdinalIgnoreCase)) ?? [])
                        {
                            using var childKey = interfaces!.OpenSubKey(child);
                            codes.AddRange(FromCompatibleIds(childKey?.GetValue("CompatibleIDs") as string[] ?? []));
                        }
                    }
                }

                return codes;
            }
            catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                return [];
            }
        }
    }
}

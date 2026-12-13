using System.Globalization;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent.Desk;

namespace MatDesk.Share;

/// <summary>
/// The words at the PC for the USB devices of the one who steers (step 14 B): the question (<see cref="UsbDialog"/>), the line of the red bar and QuickDesk's window, the notices. German on a
/// German system, else English (<see cref="Language"/>: the seam of the tests). Shared by QuickDesk and "Diesen PC freigeben".
/// </summary>
public static class UsbHostWords
{
    /// <summary>Tests: "de" or "en"; null = the system's language.</summary>
    public static string? Language { get; set; }

    public static bool German => (Language ?? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName) == "de";

    private static string Say(string de, string en) => German ? de : en;

    public static string Title => Say("USB-Gerät anschließen?", "Attach a USB device?");

    public static string Allow => Say("Zulassen", "Allow");

    public static string Decline => Say("Ablehnen", "Decline");

    public static string Detach => Say("Trennen", "Detach");

    /// <summary>The switch next to clipboard, files and sound.</summary>
    public static string Switch => Say("USB-Geräte", "USB devices");

    public static string SwitchTip => Say("USB-Geräte des Supports an diesen PC anschließen lassen (jedes Mal mit Ihrer Zustimmung)",
        "Let the support attach USB devices to this PC (each time with your consent)");

    /// <summary>"Anna Meier möchte das USB-Gerät „SanDisk Stick“ (Speicher, 0781:5567) an diesen PC anschließen."</summary>
    public static string Question(DeskUsbRequest request, string viewer) => German
        ? $"{viewer} möchte das USB-Gerät „{Name(request)}“ ({Kind(request.Kind)}, {request.Vid:x4}:{request.Pid:x4}) an diesen PC anschließen."
        : $"{viewer} wants to attach the USB device “{Name(request)}” ({Kind(request.Kind)}, {request.Vid:x4}:{request.Pid:x4}) to this PC.";

    public static string MaybeInput => Say("Dieses Gerät kann sich als Eingabegerät melden.", "This device can act as an input device.");

    public static string InstallsDriver => Say("Dafür wird einmalig ein Treiber installiert (Administratorrechte).", "A driver is installed once for this (administrator rights).");

    public static string Note => Say("Es gilt nur für diese Sitzung; Sie können es jederzeit trennen.", "It is for this session only; you can detach it at any time.");

    /// <summary>The kind of the device (<see cref="DeskUsbClasses.Kind"/>) in words.</summary>
    public static string Kind(string kind) => kind switch
    {
        "serial" => Say("Seriell", "serial"),
        "hid" => Say("Eingabegerät/Schlüssel", "input device/key"),
        "camera" => Say("Kamera", "camera"),
        "printer" => Say("Drucker", "printer"),
        "storage" => Say("Speicher", "storage"),
        "smartcard" => Say("Kartenleser", "card reader"),
        "wireless" => Say("Funk", "wireless"),
        "vendor" => Say("Herstellergerät", "vendor device"),
        "media" => Say("Ton/Video", "audio/video"),
        _ => Say("Gerät", "device"),
    };

    /// <summary>"USB: SanDisk Stick von Anna Meier" - the line of the red bar and the window.</summary>
    public static string Line(DeskUsbDevice device) => German
        ? $"USB: {Clean(device.Name)} von {Clean(device.Viewer)}" + StateNote(device.State)
        : $"USB: {Clean(device.Name)} from {Clean(device.Viewer)}" + StateNote(device.State);

    private static string StateNote(string state) => state switch
    {
        DeskUsbStates.Asked => Say(" (wird gefragt)", " (asking)"),
        DeskUsbStates.Installing => Say(" (Treiber wird installiert)", " (installing driver)"),
        _ => "",
    };

    /// <summary>What the support did with USB, in a line (the notices <c>UsbAsked/Attached/Detached/Refused</c>); null for other notices.</summary>
    public static string? Notice(DeskNotice notice, string who) => notice.Kind switch
    {
        DeskNoticeKind.UsbAsked => German ? $"{who} möchte das USB-Gerät „{Clean(notice.Detail)}“ anschließen." : $"{who} wants to attach the USB device “{Clean(notice.Detail)}”.",
        DeskNoticeKind.UsbAttached => German ? $"USB-Gerät „{Clean(notice.Detail)}“ von {who} ist angeschlossen." : $"USB device “{Clean(notice.Detail)}” from {who} is attached.",
        DeskNoticeKind.UsbDetached => German ? $"USB-Gerät „{Clean(notice.Detail)}“ wurde getrennt." : $"USB device “{Clean(notice.Detail)}” was detached.",
        DeskNoticeKind.UsbRefused => German ? $"USB-Gerät „{Clean(notice.Detail)}“ wurde nicht angeschlossen." : $"USB device “{Clean(notice.Detail)}” was not attached.",
        _ => null,
    };

    private static string Name(DeskUsbRequest request) => Clean(request.Name);

    private static string Clean(string? text) => DeskPermanentHost.Clean(text, Say("USB-Gerät", "USB device"));
}

using Mat.Remote.Contracts.Desk;

namespace MatDesk.Core.Business.Usb;

/// <summary>
/// The viewer's words for USB devices (step 14 B): the states and reasons the steered PC sends (<c>screen.usb.state</c>) - the same words as Matgate's browser viewer (<c>usb*</c> in
/// <c>EndpointMapping.AgentScreen.cs</c>) - and what the device list says. German on a German system, else English (<see cref="Language"/> is the seam of the tests).
/// </summary>
public static class UsbWords
{
    /// <summary>Tests: "de" or "en"; null = the language the program chose at its start (<c>CoreLanguage</c>).</summary>
    public static string? Language { get; set; }

    public static bool German => Language is { } language ? language == "de" : IsGerman;

    private static string Say(string de, string en) => German ? de : en;

    private static string Say(string de, string en, string name) => (German ? de : en).Replace("{name}", name, StringComparison.Ordinal);

    public static string Button => "USB";

    public static string OnlyWindows => Say("USB-Weiterleitung gibt es nur unter Windows.", "USB forwarding is only available on Windows.");

    public static string Unnamed => Say("USB-Gerät", "USB device");

    public static string Attach => Say("Anschließen", "Attach");

    public static string Detach => Say("Trennen", "Detach");

    public static string NoDevices => Say("Keine USB-Geräte gefunden.", "No USB devices found.");

    public static string NotInstalled => Say("Für USB-Geräte braucht dieser PC usbipd-win – Einstellungen › USB › „USB-Weiterleitung einrichten“.",
        "USB devices need usbipd-win on this PC – Settings › USB › “Set up USB forwarding”.");

    public static string ServerHasNoUsb => Say("Der Server reicht keine USB-Geräte weiter.", "The server does not pass USB devices on.");

    public static string HostHasNoUsb => Say("Der andere PC nimmt keine USB-Geräte an.", "The other PC does not take USB devices.");

    public static string Binding => Say("Gerät wird einmalig freigegeben (Administratorrechte) …", "Sharing the device once (administrator rights) …");

    /// <summary>Who reaches usbipd (Einstellungen › USB).</summary>
    public static string Reach(UsbipdReach reach) => reach switch
    {
        UsbipdReach.ThisPcOnly => Say("Erreichbar: nur dieser PC.", "Reachable: this PC only."),
        UsbipdReach.LocalNetwork => Say(
            "Im lokalen Netz erreichbar – die Firewall-Regel „usbipd“ des Installationspakets lässt Port 3240 aus dem lokalen Subnetz zu. „Absichern“ schaltet sie aus.",
            "Reachable from the local network – the installer's firewall rule “usbipd” lets port 3240 in from the local subnet. “Secure” switches it off."),
        UsbipdReach.OtherRule => Say(
            "Im lokalen Netz erreichbar – eine andere Firewall-Regel öffnet Port 3240 oder usbipd.exe. Bitte in der Windows-Firewall prüfen.",
            "Reachable from the local network – another firewall rule opens port 3240 or usbipd.exe. Please check it in Windows Firewall."),
        UsbipdReach.FirewallOff => Say(
            "Im lokalen Netz erreichbar – die Windows-Firewall ist für ein Netzwerkprofil ausgeschaltet.",
            "Reachable from the local network – Windows Firewall is switched off for a network profile."),
        _ => Say("Ob usbipd aus dem lokalen Netz erreichbar ist, ließ sich nicht lesen.", "Whether usbipd is reachable from the local network could not be read."),
    };

    public static string Secure => Say("Absichern", "Secure");

    public static string Secured => Say("usbipd ist jetzt nur noch von diesem PC erreichbar.", "usbipd is now reachable from this PC only.");

    public static string SecureDeclined => Say("Die Rückfrage nach Administratorrechten wurde abgelehnt – die Firewall-Regel ist unverändert.",
        "The question for administrator rights was declined – the firewall rule is unchanged.");

    public static string SharedDevices => Say("Freigegebene Geräte", "Shared devices");

    public static string NoSharedDevices => Say("Kein Gerät ist freigegeben – das geschieht beim ersten „Anschließen“ in einer Sitzung.", "No device is shared – that happens at the first “Attach” in a session.");

    public static string Unshare => Say("Freigabe aufheben", "Stop sharing");

    public static string Unshared(string name) => Say("„{name}“ ist nicht mehr freigegeben.", "“{name}” is no longer shared.", name);

    public static string UnshareDeclined => Say("Die Rückfrage nach Administratorrechten wurde abgelehnt – das Gerät bleibt freigegeben.",
        "The question for administrator rights was declined – the device stays shared.");

    public static string InUse => Say("wird gerade an einem anderen PC benutzt", "in use at another PC right now");

    /// <summary>The hint of the session's list: a device is shared once and stays so (usbipd keeps it), reachable from this PC only; Einstellungen › USB takes it back.</summary>
    public static string SharedOnce => Say(
        "Beim ersten Anschließen wird ein Gerät einmalig freigegeben (eine Rückfrage nach Administratorrechten) und bleibt es – erreichbar nur von diesem PC, hier weiter nutzbar, solange es nicht angeschlossen ist. Aufheben: Einstellungen › USB.",
        "The first time a device is attached it is shared once (one question for administrator rights) and stays shared – reachable from this PC only, usable here while it is not attached. Undo: Settings › USB.");

    public static string BindDeclined => Say("Die Rückfrage nach Administratorrechten wurde abgelehnt – das Gerät wurde nicht freigegeben.",
        "The question for administrator rights was declined – the device was not shared.");

    /// <summary>While the PC asks about a device (asked, installing) it holds mouse and keys back - the same words as the pause of an offer of permanent access.</summary>
    public static string InputPaused => Say("Eingaben pausiert, bis der Kunde antwortet.", "Input paused until the customer answers.");

    /// <summary>A question about a device is open at the PC: the next one waits (the PC takes one at a time).</summary>
    public static string OneAtATime => Say("Am PC ist gerade eine Frage zu einem USB-Gerät offen – das nächste geht, wenn sie beantwortet ist.", "A question about a USB device is open at the PC – the next one can go when it is answered.");

    public static string Offered => Say("angeboten …", "offered …");

    // what the PC that is steered would refuse anyway (the device list shows it greyed)
    public static string BlockedKeyboard => Say("Tastatur oder Maus – wird nicht weitergeleitet", "keyboard or mouse – not passed on");

    public static string BlockedHub => Say("USB-Hub – wird nicht weitergeleitet", "USB hub – not passed on");

    public static string BlockedCamera => Say("Kamera – geht über das Internet nicht", "camera – does not work over the internet");

    public static string BlockedAudio => Say("Ton/Mikrofon – geht über das Internet nicht", "audio/microphone – does not work over the internet");

    /// <summary>The kind of device of <see cref="DeskUsbClasses.Kind"/> in words.</summary>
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

    /// <summary>A state of the steered PC in a sentence (<c>screen.usb.state</c>); null where nothing is to be said (a detach the viewer asked for, the session's end).</summary>
    public static string? State(string state, string? reason, string? name)
    {
        var shown = string.IsNullOrWhiteSpace(name) ? Unnamed : name;
        return state switch
        {
            DeskUsbStates.Asked => Say("Die Person am PC wird gefragt, ob „{name}“ angeschlossen werden darf ...", "The person at the PC is asked whether “{name}” may be attached ...", shown),
            DeskUsbStates.Installing => Say("Am PC wird der Treiber für USB-Geräte installiert ...", "The driver for USB devices is being installed on the PC ..."),
            DeskUsbStates.Attached => Say("„{name}“ ist am PC angeschlossen.", "“{name}” is attached at the PC.", shown),
            DeskUsbStates.Denied when reason == DeskUsbReasons.Timeout => Say("Am PC hat niemand geantwortet – „{name}“ wurde nicht angeschlossen.", "Nobody at the PC answered – “{name}” was not attached.", shown),
            DeskUsbStates.Denied => Say("Die Person am PC hat „{name}“ abgelehnt.", "The person at the PC declined “{name}”.", shown),
            DeskUsbStates.Blocked => Say("„{name}“ lässt sich nicht an den PC weiterleiten.", "“{name}” cannot be passed on to the PC.", shown) + (BlockedText(reason) is { } why ? " " + why : ""),
            DeskUsbStates.Detached => reason switch
            {
                DeskUsbReasons.Viewer or DeskUsbReasons.Ended => null,
                DeskUsbReasons.Customer => Say("Die Person am PC hat „{name}“ getrennt.", "The person at the PC detached “{name}”.", shown),
                DeskUsbReasons.Unplugged => Say("„{name}“ wurde abgezogen.", "“{name}” was unplugged.", shown),
                DeskUsbReasons.Error => Say("„{name}“ wurde nach einem Fehler getrennt.", "“{name}” was detached after an error.", shown),
                DeskUsbReasons.Timeout => Say("Am PC hat niemand geantwortet – „{name}“ wurde nicht angeschlossen.", "Nobody at the PC answered – “{name}” was not attached.", shown),
                DeskUsbReasons.ViewOnly => Say("„{name}“ wurde getrennt.", "“{name}” was detached.", shown) + " " + BlockedText(DeskUsbReasons.ViewOnly),
                DeskUsbReasons.Off => Say("„{name}“ wurde getrennt.", "“{name}” was detached.", shown) + " " + BlockedText(DeskUsbReasons.Off),
                _ => Say("„{name}“ wurde getrennt.", "“{name}” was detached.", shown),
            },
            _ => null,
        };
    }

    /// <summary>A reason of <c>blocked</c> in words.</summary>
    public static string? BlockedText(string? reason) => reason switch
    {
        DeskUsbReasons.Class => Say("Tastaturen, Mäuse und USB-Hubs werden nicht weitergeleitet.", "Keyboards, mice and USB hubs are not passed on."),
        DeskUsbReasons.Isochronous => Say("Webcams, Mikrofone und USB-Audio gehen über das Internet nicht.", "Webcams, microphones and USB audio do not work over the internet."),
        DeskUsbReasons.Off => Say("Die USB-Weiterleitung ist am PC oder am Server ausgeschaltet.", "USB forwarding is switched off at the PC or on the server."),
        DeskUsbReasons.Limit => Say("In dieser Sitzung geht kein weiteres USB-Gerät (vier angeschlossen oder zweimal abgelehnt).", "No more USB devices in this session (four attached, or declined twice)."),
        DeskUsbReasons.Busy => Say("Am PC ist schon eine Frage zu einem USB-Gerät offen.", "A question about a USB device is open at the PC already."),
        DeskUsbReasons.NoDriver => Say("Am PC fehlt der Treiber für USB-Geräte.", "The PC lacks the driver for USB devices."),
        DeskUsbReasons.ViewOnly => Say("USB-Geräte gibt es nur im Modus „Steuern“.", "USB devices only work in the “Control” mode."),
        DeskUsbReasons.Anonymous => Say("Bei einer anonymen Verbindung gibt es keine USB-Geräte.", "An anonymous connection has no USB devices."),
        DeskUsbReasons.Platform => Say("Das System des PCs kann keine USB-Geräte annehmen.", "The PC's system cannot take USB devices."),
        DeskUsbReasons.BadOffer => Say("Das Gerät hat sich nicht richtig gemeldet.", "The device did not describe itself properly."),
        _ => null,
    };

    /// <summary>The state in one or two words for the row of a device ("angeschlossen", "abgelehnt", …).</summary>
    public static string Short(string state) => state switch
    {
        DeskUsbStates.Asked => Say("wird gefragt …", "asking …"),
        DeskUsbStates.Installing => Say("Treiber wird installiert …", "installing driver …"),
        DeskUsbStates.Attached => Say("angeschlossen", "attached"),
        DeskUsbStates.Denied => Say("abgelehnt", "declined"),
        DeskUsbStates.Blocked => Say("gesperrt", "blocked"),
        DeskUsbStates.Detached => Say("getrennt", "detached"),
        _ => Offered,
    };

    /// <summary>usbipd's state of a device of this PC in words.</summary>
    public static string Share(UsbShareState state) => state switch
    {
        UsbShareState.Shared => Say("freigegeben", "shared"),
        UsbShareState.Attached => Say("in Benutzung", "in use"),
        _ => Say("nicht freigegeben", "not shared"),
    };
}

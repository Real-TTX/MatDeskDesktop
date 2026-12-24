using System.Globalization;
using Mat.Remote.Contracts.Desk;

namespace MatDesk.Core.Business;

/// <summary>
/// The words of step 14 A (the settings of a computer, the profiles, the session bar's quality and "Für diesen Computer merken"), in German and English. The app shows the
/// language of the program (<see cref="Language"/> follows <c>CoreLanguage</c> unless a test sets it); a test holds both tables to the same keys.
/// </summary>
public static class DeskSettingsWords
{
    private static string? _language;

    /// <summary>"de" or "en"; unless set (tests), the language the program chose at its start.</summary>
    public static string Language
    {
        get => _language ?? (IsGerman ? "de" : "en");
        set => _language = value;
    }

    internal static readonly IReadOnlyDictionary<string, string> German = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["settingsFor"] = "Einstellungen für {0}",
        ["settingsForMenu"] = "Einstellungen …",
        ["settingsHint"] = "Alles hier ist ein Wunsch dieser App: Der andere PC entscheidet weiter (Austausch, Nur ansehen, USB). Eine Zeile „wie Profil“ übernimmt den Wert darunter.",
        ["profile"] = "Profil",
        ["mode"] = "Modus",
        ["monitor"] = "Bildschirm",
        ["resolution"] = "Auflösung",
        ["quality"] = "Qualität",
        ["picture"] = "Bildformat",
        ["clipboard"] = "Zwischenablage",
        ["sound"] = "Ton",
        ["files"] = "Dateien senden",
        ["fullScreen"] = "Vollbild",
        ["usb"] = "USB-Geräte",
        ["likeProfile"] = "wie Profil ({0})",
        ["likeDefault"] = "wie Standardprofil ({0})",
        ["likeApp"] = "wie die App ({0})",
        ["reset"] = "Zurücksetzen",
        ["resetTip"] = "Wieder den Wert darunter nehmen",
        ["control"] = "Steuern",
        ["view"] = "Nur ansehen",
        ["monitorN"] = "Bildschirm {0}",
        ["monitorMain"] = "Bildschirm 1 (Hauptbildschirm)",
        ["native"] = "Wie am PC",
        ["auto"] = "An das Fenster anpassen",
        ["qualityAuto"] = "Automatisch",
        ["qualityHigh"] = "Hoch",
        ["qualityBalanced"] = "Ausgewogen",
        ["qualityLow"] = "Niedrig (wenig Daten)",
        ["h264"] = "H.264",
        ["tiles"] = "Kacheln (verlustfrei)",
        ["pyrowave"] = "PyroWave im LAN (sonst H.264)",
        ["on"] = "An",
        ["off"] = "Aus",
        ["usbNone"] = "Keine gemerkt",
        ["usbAuto"] = "automatisch anbieten",
        ["usbAsk"] = "auf Klick anbieten",
        ["usbHint"] = "Gemerkt werden USB-Geräte in der Sitzung (USB › „Für diesen Computer merken“); hier lassen sie sich entfernen oder automatisch anbieten.",
        ["usbRemember"] = "Für diesen Computer merken",
        ["usbRememberTip"] = "Dieses USB-Gerät in den Einstellungen dieses Computers merken",
        ["usbAutoTip"] = "Beim Verbinden ohne Klick anbieten (die Person am anderen PC wird trotzdem gefragt)",
        ["usbAutoShort"] = "automatisch",
        ["usbRemove"] = "Entfernen",
        ["usbRemembered"] = "„{0}“ ist für diesen Computer gemerkt.",
        ["usbRememberedAuto"] = "„{0}“ ist für diesen Computer gemerkt und wird automatisch angeboten.",
        ["usbForgotten"] = "„{0}“ ist für diesen Computer nicht mehr gemerkt.",
        ["usbRememberFailed"] = "Das USB-Gerät ließ sich nicht merken: {0}",
        ["usbTooMany"] = "Für einen Computer lassen sich höchstens {0} USB-Geräte merken.",
        ["profileNone"] = "Kein Profil",
        ["profileFromGroup"] = "wie die Gruppe ({0})",
        ["profileFromDefault"] = "Standardprofil ({0})",
        ["save"] = "Speichern",
        ["cancel"] = "Abbrechen",
        ["saved"] = "Einstellungen für {0} gespeichert.",
        ["profiles"] = "Profile",
        ["profilesHint"] = "Ein Profil ist ein benannter Satz Einstellungen (zum Beispiel „Nur schauen, wenig Bandbreite“), den ein Computer oder eine Gruppe bekommt. Das Standardprofil gilt für jeden Computer ohne eigenes. Die Profile liegen beim Server (je Konto) – der Browser nutzt dieselben.",
        ["profilesNoServer"] = "Keiner deiner angemeldeten Server speichert Computer und Profile (dafür braucht es MatDesk oder Matgate ab Schritt 14). Bis dahin gelten die Einstellungen unter „Sitzungen“.",
        ["profilesServer"] = "Server",
        ["newProfile"] = "Neues Profil",
        ["profileName"] = "Name des Profils",
        ["defaultProfile"] = "Standardprofil",
        ["makeDefault"] = "Als Standard",
        ["noDefault"] = "Nicht mehr Standard",
        ["rename"] = "Umbenennen …",
        ["delete"] = "Löschen",
        ["deleteProfile"] = "Profil löschen",
        ["deleteProfileText"] = "Das Profil „{0}“ wird gelöscht. Computer und Gruppen, die es haben, nehmen danach das Standardprofil.",
        ["editProfile"] = "Bearbeiten",
        ["groupProfile"] = "Profil der Gruppe …",
        ["groupProfileText"] = "Profil für die Computer der Gruppe „{0}“, die kein eigenes haben",
        ["whichServer"] = "Für welchen Server?",
        ["rememberForComputer"] = "Für diesen Computer merken",
        ["rememberForComputerTip"] = "Bildschirm, Qualität und Austausch dieser Sitzung als Standard für diesen Computer speichern (beim Server, auch für den Browser)",
        ["remembered"] = "Einstellungen für diesen Computer gemerkt.",
        ["rememberFailed"] = "Die Einstellungen ließen sich nicht merken: {0}",
        ["noServerList"] = "Dieser Server speichert keine Einstellungen je Computer.",
    };

    internal static readonly IReadOnlyDictionary<string, string> English = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["settingsFor"] = "Settings for {0}",
        ["settingsForMenu"] = "Settings …",
        ["settingsHint"] = "Everything here is a preference of this app: the other PC still decides (exchange, view only, USB). A row \"as profile\" takes the value below.",
        ["profile"] = "Profile",
        ["mode"] = "Mode",
        ["monitor"] = "Monitor",
        ["resolution"] = "Resolution",
        ["quality"] = "Quality",
        ["picture"] = "Picture format",
        ["clipboard"] = "Clipboard",
        ["sound"] = "Sound",
        ["files"] = "Send files",
        ["fullScreen"] = "Full screen",
        ["usb"] = "USB devices",
        ["likeProfile"] = "as profile ({0})",
        ["likeDefault"] = "as default profile ({0})",
        ["likeApp"] = "as the app ({0})",
        ["reset"] = "Reset",
        ["resetTip"] = "Take the value below again",
        ["control"] = "Control",
        ["view"] = "View only",
        ["monitorN"] = "Monitor {0}",
        ["monitorMain"] = "Monitor 1 (main screen)",
        ["native"] = "As on the computer",
        ["auto"] = "Fit to the window",
        ["qualityAuto"] = "Automatic",
        ["qualityHigh"] = "High",
        ["qualityBalanced"] = "Balanced",
        ["qualityLow"] = "Low (little data)",
        ["h264"] = "H.264",
        ["tiles"] = "Tiles (lossless)",
        ["pyrowave"] = "PyroWave in the local network (else H.264)",
        ["on"] = "On",
        ["off"] = "Off",
        ["usbNone"] = "None remembered",
        ["usbAuto"] = "offer automatically",
        ["usbAsk"] = "offer on a click",
        ["usbHint"] = "USB devices are remembered in the session (USB › \"Remember for this computer\"); here they can be removed or offered automatically.",
        ["usbRemember"] = "Remember for this computer",
        ["usbRememberTip"] = "Remember this USB device in the settings of this computer",
        ["usbAutoTip"] = "Offer it without a click when connecting (the person at the other PC is still asked)",
        ["usbAutoShort"] = "automatically",
        ["usbRemove"] = "Remove",
        ["usbRemembered"] = "\"{0}\" is remembered for this computer.",
        ["usbRememberedAuto"] = "\"{0}\" is remembered for this computer and offered automatically.",
        ["usbForgotten"] = "\"{0}\" is no longer remembered for this computer.",
        ["usbRememberFailed"] = "The USB device could not be remembered: {0}",
        ["usbTooMany"] = "At most {0} USB devices can be remembered for a computer.",
        ["profileNone"] = "No profile",
        ["profileFromGroup"] = "as the group ({0})",
        ["profileFromDefault"] = "default profile ({0})",
        ["save"] = "Save",
        ["cancel"] = "Cancel",
        ["saved"] = "Settings for {0} saved.",
        ["profiles"] = "Profiles",
        ["profilesHint"] = "A profile is a named set of settings (for example \"Watch only, little bandwidth\") that a computer or a group gets. The default profile applies to every computer without one of its own. The profiles are kept on the server (per account) – the browser uses the same ones.",
        ["profilesNoServer"] = "None of your signed-in servers keeps computers and profiles (that needs MatDesk or Matgate from step 14 on). Until then the settings under \"Sessions\" apply.",
        ["profilesServer"] = "Server",
        ["newProfile"] = "New profile",
        ["profileName"] = "Name of the profile",
        ["defaultProfile"] = "Default profile",
        ["makeDefault"] = "Make default",
        ["noDefault"] = "No longer default",
        ["rename"] = "Rename …",
        ["delete"] = "Delete",
        ["deleteProfile"] = "Delete profile",
        ["deleteProfileText"] = "The profile \"{0}\" will be deleted. Computers and groups that use it then take the default profile.",
        ["editProfile"] = "Edit",
        ["groupProfile"] = "Profile of the group …",
        ["groupProfileText"] = "Profile for the computers of the group \"{0}\" that have none of their own",
        ["whichServer"] = "For which server?",
        ["rememberForComputer"] = "Remember for this computer",
        ["rememberForComputerTip"] = "Save monitor, quality and exchange of this session as the default for this computer (on the server, for the browser too)",
        ["remembered"] = "Settings remembered for this computer.",
        ["rememberFailed"] = "The settings could not be remembered: {0}",
        ["noServerList"] = "This server keeps no settings per computer.",
    };

    /// <summary>The word of a key in <see cref="Language"/> (German when the key is missing in English); <paramref name="values"/> fill its {0}, {1}.</summary>
    public static string Say(string key, params object[] values)
    {
        var table = Language == "en" ? English : German;
        var text = table.TryGetValue(key, out var found) ? found : German.TryGetValue(key, out var german) ? german : key;
        return values.Length == 0 ? text : string.Format(CultureInfo.CurrentCulture, text, values);
    }

    /// <summary>A value of a field in words ("Steuern", "Bildschirm 2", "1920 × 1080", "Hoch", "An").</summary>
    public static string Value(string field, object? value) => (field, value) switch
    {
        (_, null) => "–",
        ("mode", DeskModes.View) => Say("view"),
        ("mode", _) => Say("control"),
        ("monitor", int index) => index <= 0 ? Say("monitorMain") : Say("monitorN", index + 1),
        ("resolution", "native") => Say("native"),
        ("resolution", "auto") => Say("auto"),
        ("resolution", string size) => size.Replace("x", " × ", StringComparison.Ordinal),
        ("quality", "high") => Say("qualityHigh"),
        ("quality", "balanced") => Say("qualityBalanced"),
        ("quality", "low") => Say("qualityLow"),
        ("quality", _) => Say("qualityAuto"),
        ("picture", DeskApi.PictureTiles) => Say("tiles"),
        ("picture", DeskApi.PicturePyrowave) => Say("pyrowave"),
        ("picture", _) => Say("h264"),
        (_, bool on) => Say(on ? "on" : "off"),
        _ => value.ToString() ?? "",
    };
}

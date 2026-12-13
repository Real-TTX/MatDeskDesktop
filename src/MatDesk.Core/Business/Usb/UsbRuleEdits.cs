using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Models;

namespace MatDesk.Core.Business.Usb;

/// <summary>
/// Changes of a computer's list of remembered USB devices (<see cref="DeskConnectionSettings.Usb"/>), as the session's USB list ("Für diesen Computer merken", "automatisch anbieten")
/// and the settings editor ("Entfernen", "automatisch") make them. Pure functions: the lists are written by <see cref="MyComputers"/> (session) or the dialog/profile form.
/// </summary>
public static class UsbRuleEdits
{
    /// <summary>The longest serial number a rule keeps (the server refuses longer ones; a longer one is left out - the rule then means VID:PID).</summary>
    public const int MaxSerial = 128;

    /// <summary>The rule for a device: VID/PID, the serial number when known, the name (at most <see cref="DeskComputerLimits.MaxName"/>), and whether it is offered without a click.</summary>
    public static DeskUsbRule RuleFor(UsbDeviceInfo device, bool auto)
    {
        var serial = device.Serial is { Length: > 0 and <= MaxSerial } known ? known : null;
        var name = device.Name.Trim();
        if (name.Length > DeskComputerLimits.MaxName)
        {
            name = name[..DeskComputerLimits.MaxName].TrimEnd();
        }

        return new DeskUsbRule(device.Vid, device.Pid, serial, name.Length > 0 ? name : null, auto);
    }

    /// <summary>The rule of the list that means this device (the first; null when none does).</summary>
    public static DeskUsbRule? Find(IReadOnlyList<DeskUsbRule>? rules, UsbDeviceInfo device) => rules?.FirstOrDefault(device.Matches);

    /// <summary>
    /// The list with the device remembered (<paramref name="auto"/>: offered without a click): every rule that meant it is replaced by ONE new rule at the place of the first.
    /// <see cref="BusinessException"/> when the list would hold more than <see cref="DeskComputerLimits.MaxUsbRules"/>.
    /// </summary>
    public static IReadOnlyList<DeskUsbRule> Put(IReadOnlyList<DeskUsbRule>? rules, UsbDeviceInfo device, bool auto)
    {
        var list = (rules ?? []).ToList();
        var rule = RuleFor(device, auto);
        var at = list.FindIndex(device.Matches);
        list.RemoveAll(device.Matches);
        if (list.Count >= DeskComputerLimits.MaxUsbRules)
        {
            throw new BusinessException(DeskSettingsWords.Say("usbTooMany", DeskComputerLimits.MaxUsbRules));
        }

        list.Insert(at < 0 ? list.Count : Math.Min(at, list.Count), rule);
        return list;
    }

    /// <summary>The list without the rules that mean this device.</summary>
    public static IReadOnlyList<DeskUsbRule> Remove(IReadOnlyList<DeskUsbRule>? rules, UsbDeviceInfo device) => [.. (rules ?? []).Where(rule => !device.Matches(rule))];

    /// <summary>The list without the rule at <paramref name="index"/> (the editor's "Entfernen").</summary>
    public static IReadOnlyList<DeskUsbRule> RemoveAt(IReadOnlyList<DeskUsbRule> rules, int index) => [.. rules.Where((_, at) => at != index)];

    /// <summary>The list with the rule at <paramref name="index"/> offered automatically or not (the editor's "automatisch").</summary>
    public static IReadOnlyList<DeskUsbRule> SetAuto(IReadOnlyList<DeskUsbRule> rules, int index, bool auto) =>
        [.. rules.Select((rule, at) => at == index ? rule with { Auto = auto } : rule)];
}

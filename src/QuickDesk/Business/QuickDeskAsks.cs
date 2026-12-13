using Mat.Remote.Contracts.Desk;
using Matgate.Agent.Desk;

namespace QuickDesk.Business;

/// <summary>
/// The questions the host puts to the person at the screen: before an access (<see cref="Access"/>, "Zulassen / Ablehnen"), when a supporter offers permanent access (<see cref="Permanent"/>, default "Ablehnen")
/// and before a USB device of the supporter is attached (<see cref="Usb"/>, step 14 B, default "Ablehnen"; null: this program takes no USB devices).
/// </summary>
public sealed record QuickDeskAsks(Func<DeskRequest, Task<bool>> Access, Func<DeskPermanentRequest, Task<bool>> Permanent, Func<DeskUsbRequest, CancellationToken, Task<bool>>? Usb = null);

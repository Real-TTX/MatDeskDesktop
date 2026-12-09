using Matgate.Agent.Desk;

namespace QuickDesk.Business;

/// <summary>The questions the host puts to the person at the screen: before an access (<see cref="Access"/>, "Zulassen / Ablehnen") and when a supporter offers permanent access (<see cref="Permanent"/>, default "Ablehnen").</summary>
public sealed record QuickDeskAsks(Func<DeskRequest, Task<bool>> Access, Func<DeskPermanentRequest, Task<bool>> Permanent);

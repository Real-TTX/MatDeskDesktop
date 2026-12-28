using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Models;

namespace MatDesk.Core.Business;

/// <summary>
/// The monitor the person chose for a computer (step 12): kept per server and Desk-ID in <see cref="AppSettings.MonitorChoices"/> (remembered by the app, like the window size: no configuration lock,
/// never synced), so the next session with that computer opens on it. Only a choice of the person is kept - the monitor a self view moves to is not.
/// </summary>
public static class DeskMonitorChoices
{
    /// <summary>How many computers are remembered at most (the oldest choice goes first).</summary>
    public const int Limit = 200;

    /// <summary>The monitor chosen for this computer (<see cref="ScreenFrames.AllMonitors"/>: all of them in one picture); null when none.</summary>
    public static int? For(Guid serverId, string deskId) =>
        SettingsService.Get().MonitorChoices.FirstOrDefault(choice => choice.ServerId == serverId && choice.DeskId == deskId)?.Monitor;

    /// <summary>Keeps the choice (another negative monitor than <see cref="ScreenFrames.AllMonitors"/> forgets it).</summary>
    public static void Remember(Guid serverId, string deskId, int monitor)
    {
        var forget = monitor is < 0 and not ScreenFrames.AllMonitors;
        if (For(serverId, deskId) == monitor || (forget && For(serverId, deskId) is null))
        {
            return;
        }

        SettingsService.Remember(settings =>
        {
            var others = settings.MonitorChoices.Where(choice => choice.ServerId != serverId || choice.DeskId != deskId);
            var choices = forget ? others.ToList() : [.. others, new DeskMonitorChoice(serverId, deskId, monitor)];
            return settings with { MonitorChoices = [.. choices.Skip(Math.Max(0, choices.Count - Limit))] };
        });
    }
}

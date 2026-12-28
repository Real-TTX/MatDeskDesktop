using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Models;

namespace MatDesk.Core.Business;

/// <summary>
/// Step 14 A: the values a field of <see cref="DeskConnectionSettings"/> can take in this app, the app's own values under every profile ("Vorgaben der App": Einstellungen › Sitzungen),
/// and how a value reaches the other computer (the quality as Matgate's browser viewer maps it, the resolution as the person's choice of step 12).
/// </summary>
public static class DeskConnectionChoices
{
    /// <summary>The monitors offered in the editor (index 0 = the main screen); the contract allows 0-32, a value further up that came from elsewhere is shown as it is.</summary>
    public static readonly IReadOnlyList<int> Monitors = [0, 1, 2, 3, 4, 5];

    /// <summary>The same with "Alle Bildschirme", for a server that takes it (<see cref="DeskComputerBooks.TakesAllMonitors"/>).</summary>
    public static readonly IReadOnlyList<int> MonitorsAndAll = [.. Monitors, ScreenFrames.AllMonitors];

    /// <summary>The resolutions offered: the PC's own, fit to the window, and the common sizes.</summary>
    public static readonly IReadOnlyList<string> Resolutions = ["native", "auto", "1280x720", "1366x768", "1600x900", "1920x1080", "2560x1440", "3840x2160"];

    public static readonly IReadOnlyList<string> Qualities = ["auto", "high", "balanced", "low"];

    /// <summary>Step 15: "pyrowave" = H.264 over the server, PyroWave once the direct connection in the local network stands (Windows; elsewhere the session stays on H.264).</summary>
    public static readonly IReadOnlyList<string> Pictures = [DeskApi.PictureH264, DeskApi.PictureTiles, DeskApi.PicturePyrowave];

    public static readonly IReadOnlyList<string> Modes = [DeskModes.Control, DeskModes.View];

    /// <summary>
    /// What counts below every profile: the app's settings of this computer (Einstellungen › Sitzungen) - Steuern, the main screen, the PC's own resolution, automatic quality,
    /// H.264 when it is switched on (PyroWave in the local network when that is too, step 15), the exchange switches as set, full screen when sessions open in it, no USB device.
    /// </summary>
    public static DeskConnectionSettings AppDefaults(AppSettings settings) => new()
    {
        Mode = DeskModes.Control,
        Monitor = 0,
        Resolution = "native",
        Quality = "auto",
        Picture = !settings.SessionH264 ? DeskApi.PictureTiles : settings.SessionPyrowave ? DeskApi.PicturePyrowave : DeskApi.PictureH264,
        Clipboard = settings.SessionClipboard,
        Sound = settings.SessionSound,
        Files = settings.SessionFiles,
        FullScreen = settings.OpenSessionIn == OpenSessionIn.FullScreen,
        Usb = [],
    };

    /// <summary>
    /// The quality the host understands (<c>screen.config { quality }</c>, the socket's <c>quality</c>): as Matgate's browser viewer maps it - <c>auto</c>/<c>high</c> -> <c>auto</c>,
    /// <c>balanced</c> -> <c>medium</c>, <c>low</c> -> <c>low</c>.
    /// </summary>
    public static string HostQuality(string? quality) => quality switch
    {
        "balanced" => "medium",
        "low" => "low",
        _ => "auto",
    };

    /// <summary>A resolution of the settings that the socket may carry: <c>native</c> (the default), <c>auto</c> or <c>WxH</c>; anything else is <c>native</c>.</summary>
    public static string SocketResolution(string? resolution) =>
        resolution is { Length: > 0 } value && DeskConnectionSettings.IsResolution(value) ? value : "native";
}

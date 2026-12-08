using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Matgate.Agent.Desk;
using ThixDesk.Core.Business;
using ThixDesk.Share;

namespace ThixDesk.Sharing;

/// <summary>
/// The windows of "Diesen PC freigeben": the question before an access (<see cref="AccessDialog"/>, always on top, the default is "Ablehnen") and, while somebody watches, the red frame
/// around every screen with the bar "Name sieht Ihren Bildschirm - Beenden" (<see cref="SessionOverlay"/>). <see cref="ShareThisPc"/> is the business; this is its face on the screen,
/// and it stays whether or not the main window is open - the question must reach a person who has ThixDesk only in the tray. "Beenden" ends the session, not ThixDesk.
/// </summary>
internal static class ShareCoordinator
{
    private static SessionOverlay? _overlay;
    private static IReadOnlyList<Screen> _screens = [];

    /// <summary>The question on the screen now (tests answer it); null when none.</summary>
    internal static AccessDialog? Dialog { get; private set; }

    /// <summary>The frame and the bar (tests look at them).</summary>
    internal static SessionOverlay Overlay => _overlay ??= new SessionOverlay(CurrentScreens, () => _ = ShareThisPc.EndSessionAsync(), "ThixDesk", "Sitzung beenden");

    /// <summary>The app starts: the question and the frame follow the business.</summary>
    public static void Install()
    {
        ShareThisPc.Ask = AskAsync;
        ShareThisPc.Changed += OnChanged;
    }

    public static void Uninstall()
    {
        ShareThisPc.Changed -= OnChanged;
        ShareThisPc.Ask = null;
        Ui.Post(() => _overlay?.Hide());
    }

    private static Task<bool> AskAsync(DeskRequest request) => Dispatcher.UIThread.InvokeAsync(async () =>
    {
        var dialog = new AccessDialog(request, ShareThisPc.State.ServerAddress, "ThixDesk", "in der roten Leiste");
        Dialog = dialog;
        dialog.Opened += (_, _) => _screens = [.. dialog.Screens.All];
        dialog.Show();
        var answer = await dialog.Answered;
        Dialog = null;
        return answer;
    });

    private static void OnChanged() => Ui.Post(Update);

    /// <summary>The frame is up exactly while somebody is let in.</summary>
    internal static void Update()
    {
        var state = ShareThisPc.State;
        if (state.Phase == SharePhase.Watching)
        {
            Overlay.Show(state.Viewer ?? "Jemand");
        }
        else
        {
            _overlay?.Hide();
        }
    }

    // The screens of this computer: those the question was seen on (its window knows them), else those of the main window.
    private static IReadOnlyList<Screen> CurrentScreens()
    {
        if (App.Instance.MainWindow?.Screens is { } screens && screens.All.Count > 0)
        {
            return [.. screens.All];
        }

        return _screens;
    }
}

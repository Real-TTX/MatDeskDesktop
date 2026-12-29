using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent.Desk;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Platform;
using MatDesk.Share;

namespace MatDesk.Sharing;

/// <summary>
/// The windows of "Diesen PC freigeben": the question before an access (<see cref="AccessDialog"/>, always on top, the default is "Ablehnen") and, while somebody watches, the red bar
/// at the top of the monitor the viewer sees (<see cref="ShareState.ViewedMonitor"/>: DeskHost.Changed comes also when that changes, and <see cref="Update"/> lays it out again): "Name sieht Ihren Bildschirm" / "Name steuert Ihren PC" - Beenden (and "Nur noch ansehen lassen" while he steers) (<see cref="SessionOverlay"/>). <see cref="ShareThisPc"/> is the business; this is its face on the screen,
/// and it stays whether or not the main window is open - the question must reach a person who has MatDesk only in the tray. "Beenden" ends the session, not MatDesk.
/// </summary>
internal static class ShareCoordinator
{
    private static SessionOverlay? _overlay;
    private static IReadOnlyList<Screen> _screens = [];

    /// <summary>The question on the screen now (tests answer it); null when none.</summary>
    internal static AccessDialog? Dialog { get; private set; }

    /// <summary>The bar and the hints (tests look at them).</summary>
    internal static SessionOverlay Overlay => _overlay ??= new SessionOverlay(
        CurrentScreens,
        () => _ = ShareThisPc.EndSessionAsync(),
        share => ShareThisPc.SetAllowed(share.Clipboard, share.Files, share.Audio, share.Usb),
        AppInfo.DisplayName,
        T("Sitzung beenden", "End session"),
        () => _ = ShareThisPc.RevokeControlAsync(),
        id => _ = ShareThisPc.DetachUsbAsync(id));

    /// <summary>Step 14 B: the USB question on the screen now (tests answer it).</summary>
    internal static UsbDialog? UsbQuestion { get; private set; }

    /// <summary>The app starts: the question and the bar follow the business.</summary>
    public static void Install()
    {
        ShareThisPc.Ask = AskAsync;
        ShareThisPc.AskUsb = AskUsbAsync;
        ShareThisPc.Changed += OnChanged;
        ShareThisPc.Notice += OnNotice;
    }

    public static void Uninstall()
    {
        ShareThisPc.Changed -= OnChanged;
        ShareThisPc.Notice -= OnNotice;
        ShareThisPc.Ask = null;
        ShareThisPc.AskUsb = null;
        MacAccess.Watch(false);
        Ui.Post(() => _overlay?.Hide());
    }

    private static Task<bool> AskAsync(DeskRequest request) => Dispatcher.UIThread.InvokeAsync(async () =>
    {
        var dialog = new AccessDialog(request, ShareThisPc.State.ServerAddress, AppInfo.DisplayName, T("in der roten Leiste", "in the red bar"));
        Dialog = dialog;
        dialog.Opened += (_, _) => _screens = [.. dialog.Screens.All];
        dialog.Show();
        var answer = await dialog.Answered;
        Dialog = null;
        return answer;
    });

    // Step 14 B: "<Name> möchte das USB-Gerät … anschließen." - always on top, default "Ablehnen", closed as no when the question is over.
    private static Task<bool> AskUsbAsync(DeskUsbRequest request, CancellationToken cancelled) => Dispatcher.UIThread.InvokeAsync(async () =>
    {
        var dialog = new UsbDialog(request, AppInfo.DisplayName, cancelled);
        UsbQuestion = dialog;
        dialog.Show();
        var answer = await dialog.Answered;
        UsbQuestion = null;
        return answer;
    });

    private static void OnChanged() => Ui.Post(Update);

    // What the one who watches did with the clipboard, the sound or files: a line in the red bar - nothing of it happens unnoticed (the page lists the last ones).
    private static void OnNotice(DeskNotice notice)
    {
        var state = ShareThisPc.State;
        var viewer = AnonymousWords.Who(state.Viewer, state.Anonymous, "");
        Ui.Post(() => Overlay.ShowNotice(ShareNotices.Describe(notice, viewer)));
    }

    /// <summary>The bar is up exactly while somebody is let in.</summary>
    internal static void Update()
    {
        var state = ShareThisPc.State;
        // the unattended access is the agent's, with permissions of its own
        MacAccess.Watch(state.Phase is not (SharePhase.Off or SharePhase.Agent or SharePhase.Failed));
        Overlay.UsbOffered = state.UsbOffered;
        Overlay.ShowShare(new ShareSwitches(state.Allowed.Clipboard, state.Allowed.Files, state.Allowed.Audio, state.Allowed.Usb));
        Overlay.ShowUsb(state.UsbDevices);
        if (state.Phase == SharePhase.Watching)
        {
            Overlay.Show(AnonymousWords.Who(state.Viewer, state.Anonymous), state.ViewerMode ?? DeskModes.Control, state.ControlRequested, state.ViewedMonitor, state.Anonymous, state.Until);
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

using System.Net.WebSockets;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business;
using MatDesk.Core.Models;
using MatDesk.Sessions;
using MatDesk.Tests;

namespace MatDesk.UiTests;

/// <summary>
/// Step 12 in the session view (docs/matdesk-plan.md, Desk-API "Bildschirm: Selbstansicht, Auflösung, Monitore"): the window title carries the view's mark; from two monitors on the bar (and the
/// full-screen bar) has a picker with the primary labelled, "Nächster Bildschirm" and Strg+Alt+Umschalt+→, the choice is remembered per computer and the list follows the host; a self view stops
/// the mouse and the keys with the hint on the picture until "Trotzdem steuern"; moves carry the picture size; while nothing goes out the host's pointer is drawn where the host says.
/// </summary>
public sealed partial class UiTests
{
    private static readonly Avalonia.Styling.ThemeVariant[] Themes = [Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark];

    private static JsonArray HostMonitors() => FakeDeskScreenServer.Monitors(
        FakeDeskScreenServer.Monitor(0, 1920, 1080, primary: true),
        FakeDeskScreenServer.Monitor(1, 1280, 1024, primary: false, left: -1280));

    // A session in a tab, through the handshake (no password, yes), the picture open with the host's monitors and a first tile drawn.
    private static (SessionView View, WebSocket Far, string Session) OpenWithMonitors(MainWindow window, FakeDeskScreenServer screenServer, JsonArray monitors, string mode = DeskModes.Control, bool allMonitors = false)
    {
        var target = new DeskTarget(SampleData.OfficeServerId, "Support Büro", SampleData.MuellerDeskId, "MUELLER-PC") { Mode = mode };
        var view = SessionHub.Open(target);
        Settle(window);
        WaitFor(() => screenServer.Asked is not null || view.CanReconnect, window);
        Assert.True(screenServer.Asked is not null, $"no socket: {view.StateText} {view.OverlayText} {view.IsAttachedToVisualTree()}");
        var far = Pump(screenServer.Far, window);
        var hello = Pump(FakeDeskScreenServer.Receive(far), window);
        var session = hello.Data["session"]!.GetValue<string>();
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["session"] = session, ["passwordRequired"] = false }), window);
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Accepted, new() { ["session"] = session, ["mode"] = mode }), window);
        Pump(FakeDeskScreenServer.Ready(far, 640, 360, 0, monitors, allMonitors), window);
        WaitFor(() => view.IsConnected, window);
        var pixels = new byte[640 * 360 * 4];
        for (var index = 0; index < pixels.Length; index += 4)
        {
            (pixels[index], pixels[index + 1], pixels[index + 2]) = ((byte)(120 + index % 97), (byte)(70 + index / 9600), 40);
        }

        Pump(FakeDeskScreenServer.Send(far, ScreenTiles.Op, new() { ["seq"] = 1, ["key"] = true, ["format"] = ScreenTiles.Format, ["x"] = 0, ["y"] = 0, ["width"] = 640, ["height"] = 360, ["screenWidth"] = 640, ["screenHeight"] = 360 }, ScreenTiles.Pack(pixels, 640 * 4, 0, 0, 640, 360)), window);
        WaitFor(() => view.HasPicture, window);
        Settle(window);
        return (view, far, session);
    }

    private static IEnumerable<string> Labels(Button picker) => SessionView.MonitorEntries(picker).Select(item => (string)item.Header!);

    // The position of the checked monitor in the picker's menu (-1: none).
    private static int Checked(Button picker) => SessionView.MonitorEntries(picker).ToList().FindIndex(item => item.IsChecked);

    private static void Pick(Button picker, int position) => SessionView.MonitorEntries(picker)[position].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    // The next screen.config that names a monitor (other messages - acks, inputs - are passed over).
    private static int NextMonitorAsked(WebSocket far, Window window)
    {
        for (var tries = 0; tries < 20; tries++)
        {
            var (op, data) = Pump(FakeDeskScreenServer.Receive(far), window);
            if (op == "screen.config" && data["monitor"] is JsonValue monitor)
            {
                return monitor.GetValue<int>();
            }
        }

        throw new Xunit.Sdk.XunitException("no monitor was asked for");
    }

    [AvaloniaFact]
    public void Several_monitors_have_a_picker_the_choice_is_remembered_and_the_title_carries_the_mark()
    {
        foreach (var theme in Themes)
        {
            using var data = new TestData();
            SampleData.Create();
            using var screenServer = FakeDeskScreenServer.Install();
            SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
            Application.Current!.RequestedThemeVariant = theme;
            var window = Open(1360, 820);
            var (view, far, _) = OpenWithMonitors(window, screenServer, HostMonitors());

            // The main window carries the mark of the docked session; the address asked for the host's own resolution and carried the mark.
            Assert.Contains(view.SelfMark, window.Title);
            Assert.True(ScreenFrames.IsMark(view.SelfMark));
            var query = Core.Infrastructure.LoopbackCallback.ParseQuery(screenServer.Asked!.Query.TrimStart('?'));
            Assert.Equal(("native", view.SelfMark), (query["resolution"], query[ScreenFrames.SelfMark]));

            // Two monitors: the picker shows both, the primary labelled, and "Nächster Bildschirm".
            Assert.True(view.MonitorPicker.IsEffectivelyVisible);
            Assert.True(view.MonitorNextButton.IsEffectivelyVisible);
            Assert.Equal(new[] { "1: 1920×1080 · Hauptbildschirm", "2: 1280×1024" }, Labels(view.MonitorPicker));
            Assert.Equal(0, Checked(view.MonitorPicker));
            Assert.Equal("Bildschirm: 1: 1920×1080 · Hauptbildschirm", Avalonia.Automation.AutomationProperties.GetName(view.MonitorPicker));
            Save(window, $"session-monitors-{theme}");

            // The person picks the second: asked for, remembered for this computer.
            Pick(view.MonitorPicker, 1);
            Assert.Equal(1, NextMonitorAsked(far, window));
            Assert.Contains(view.SelfMark, FakeDeskScreenServer.MarksSaid);
            Assert.Equal(1, DeskMonitorChoices.For(SampleData.OfficeServerId, SampleData.MuellerDeskId));
            Pump(FakeDeskScreenServer.Shown(far, 1, 1280, 1024), window);
            WaitFor(() => view.MonitorState.Shown == 1, window);

            // "Nächster Bildschirm" and Strg+Alt+Umschalt+→ go round; the keys stay here.
            view.MonitorNextButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(0, NextMonitorAsked(far, window));
            Pump(FakeDeskScreenServer.Shown(far, 0, 1920, 1080), window);
            WaitFor(() => view.MonitorState.Shown == 0 && Checked(view.MonitorPicker) == 0, window);
            view.FocusScreen();
            window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.Control | RawInputModifiers.Alt | RawInputModifiers.Shift);
            window.KeyReleaseQwerty(PhysicalKey.ArrowRight, RawInputModifiers.Control | RawInputModifiers.Alt | RawInputModifiers.Shift);
            for (var tries = 0; ; tries++)
            {
                var (op, message) = Pump(FakeDeskScreenServer.Receive(far), window);
                Assert.False(op == "screen.input" && message["t"]?.GetValue<string>() == "k", "the shortcut reached the other computer");
                if (op == "screen.config" && message["monitor"] is JsonValue asked)
                {
                    Assert.Equal(1, asked.GetValue<int>());
                    break;
                }
            }

            // The host's layout changes: a third monitor comes, the picker follows.
            var three = HostMonitors();
            three.Add(FakeDeskScreenServer.Monitor(2, 2560, 1440, primary: false, left: 1920));
            Pump(FakeDeskScreenServer.MonitorsChanged(far, 1, three), window);
            WaitFor(() => SessionView.MonitorEntries(view.MonitorPicker).Count == 3, window);
            Assert.Equal(1, Checked(view.MonitorPicker));

            // One monitor only: no picker.
            Pump(FakeDeskScreenServer.MonitorsChanged(far, 0, FakeDeskScreenServer.Monitors(FakeDeskScreenServer.Monitor(0, 1920, 1080, primary: true))), window);
            WaitFor(() => !view.MonitorPicker.IsEffectivelyVisible, window);

            // A session in a window of its own carries the mark in its title; the main window no longer does.
            view.DockButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window);
            var own = Assert.Single(SessionWindow.OpenSessions);
            Assert.Contains(view.SelfMark, own.Title);
            Assert.DoesNotContain(view.SelfMark, window.Title);
            own.CloseNow();
            SessionHub.CloseAll();
            window.Close();
        }

        Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
    }

    [AvaloniaFact]
    public void All_screens_are_a_choice_of_the_picker_where_the_host_offers_them_and_remembered()
    {
        using var data = new TestData();
        SampleData.Create();
        using var screenServer = FakeDeskScreenServer.Install();
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
        var window = Open(1360, 820);
        var (view, far, _) = OpenWithMonitors(window, screenServer, HostMonitors(), allMonitors: true);
        Assert.Equal(new[] { "1: 1920×1080 · Hauptbildschirm", "2: 1280×1024", "Alle Bildschirme" }, Labels(view.MonitorPicker));

        Pick(view.MonitorPicker, 2);
        Assert.Equal(ScreenFrames.AllMonitors, NextMonitorAsked(far, window));
        Assert.Equal(ScreenFrames.AllMonitors, DeskMonitorChoices.For(SampleData.OfficeServerId, SampleData.MuellerDeskId));
        Pump(FakeDeskScreenServer.ShownAll(far, 3200, 1080, HostMonitors()), window);
        WaitFor(() => view.MonitorState.ShowsAll, window);
        Settle(window);
        Assert.Equal(2, Checked(view.MonitorPicker));
        Assert.Equal("Bildschirm: Alle Bildschirme", Avalonia.Automation.AutomationProperties.GetName(view.MonitorPicker));
        Assert.Equal("Alle", ((MatDesk.Controls.IconLabel)view.MonitorPicker.Content!).Text);
        Save(window, "session-monitors-all");

        // The next one from here is a single one.
        view.MonitorNextButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(0, NextMonitorAsked(far, window));
        SessionHub.CloseAll();
        window.Close();
    }

    [AvaloniaFact]
    public void The_next_session_opens_on_the_monitor_chosen_for_that_computer_and_the_full_screen_bar_has_the_picker()
    {
        using var data = new TestData();
        SampleData.Create();
        using var screenServer = FakeDeskScreenServer.Install();
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Window, ConfirmCloseSession = false });
        DeskMonitorChoices.Remember(SampleData.OfficeServerId, SampleData.MuellerDeskId, 1);
        var window = Open(1360, 820);
        var target = new DeskTarget(SampleData.OfficeServerId, "Support Büro", SampleData.MuellerDeskId, "MUELLER-PC");
        var sessionWindow = SessionWindow.Show(target);
        Settle(window);
        var far = Pump(screenServer.Far, window);
        Assert.Equal("1", Core.Infrastructure.LoopbackCallback.ParseQuery(screenServer.Asked!.Query.TrimStart('?'))["monitor"]);
        var session = Pump(FakeDeskScreenServer.Receive(far), window).Data["session"]!.GetValue<string>();
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["session"] = session, ["passwordRequired"] = false }), window);
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Accepted, new() { ["session"] = session }), window);
        Pump(FakeDeskScreenServer.Ready(far, 1280, 1024, 1, HostMonitors()), window);
        var view = sessionWindow.View;
        WaitFor(() => view.IsConnected && view.MonitorState.Several, window);
        Assert.Contains(view.SelfMark, sessionWindow.Title);
        Assert.Equal(1, Checked(view.MonitorPicker));

        sessionWindow.ToggleFullScreen();
        Settle(sessionWindow);
        Assert.True(view.IsFullScreen);
        Assert.True(((Control)view.FullMonitorPicker.Parent!).IsVisible);
        Save(sessionWindow, "session-fullscreen-monitors");
        Assert.Equal(new[] { "1: 1920×1080 · Hauptbildschirm", "2: 1280×1024" }, Labels(view.FullMonitorPicker));
        Pick(view.FullMonitorPicker, 0);
        Assert.Equal(0, NextMonitorAsked(far, window));
        Assert.Equal(0, DeskMonitorChoices.For(SampleData.OfficeServerId, SampleData.MuellerDeskId));
        sessionWindow.CloseNow();
        SessionHub.CloseAll();
        window.Close();
    }

    [AvaloniaFact]
    public void A_self_view_stops_mouse_and_keys_with_the_hint_until_Trotzdem_steuern_and_moves_carry_the_picture_size()
    {
        foreach (var theme in Themes)
        {
            using var data = new TestData();
            SampleData.Create();
            using var screenServer = FakeDeskScreenServer.Install();
            SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
            Application.Current!.RequestedThemeVariant = theme;
            var window = Open(1360, 820);
            var (view, far, _) = OpenWithMonitors(window, screenServer, HostMonitors());
            var surface = view.GetVisualDescendants().OfType<Border>().First(border => border.Focusable);
            var centre = surface.TranslatePoint(new Point(surface.Bounds.Width / 2, surface.Bounds.Height / 2), window)!.Value;

            // Steering: a move carries the size of the picture it was computed for.
            window.MouseMove(centre);
            var move = NextInput(far, window, "m");
            Assert.Equal((640, 360), (Whole(move, ScreenFrames.MoveWidth), Whole(move, ScreenFrames.MoveHeight)));
            Assert.InRange(Whole(move, "x"), 300, 340);

            // The host finds this window on monitor 0: the hint, nothing more goes out, the other monitor is asked for.
            Pump(FakeDeskScreenServer.Self(far, selfView: true, viewerMonitor: 0, monitor: 0), window);
            WaitFor(() => view.SelfHint.IsVisible, window);
            Assert.Equal("r", NextInput(far, window, "r")["t"]!.GetValue<string>());
            Assert.Equal(1, NextMonitorAsked(far, window));
            Assert.True(view.SelfViewState.Locked);
            Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == DeskScreenWords.SelfView && text.IsEffectivelyVisible);
            Assert.Null(DeskMonitorChoices.For(SampleData.OfficeServerId, SampleData.MuellerDeskId));
            Pump(FakeDeskScreenServer.Shown(far, 1, 640, 360, selfView: false), window);
            WaitFor(() => view.MonitorState.Shown == 1, window);
            Settle(window);
            Save(window, $"session-self-view-{theme}");

            window.MouseMove(centre + new Point(20, 10));
            window.MouseDown(centre, MouseButton.Left);
            window.MouseUp(centre, MouseButton.Left);
            view.FocusScreen();
            window.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.A, RawInputModifiers.None);

            // "Trotzdem steuern": the hint goes, it is said, and the next input that reaches the host is the move after it.
            view.SelfControlButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window);
            Assert.False(view.SelfHint.IsVisible);
            Assert.Equal(DeskScreenWords.SelfControlled, view.ModeMessage.Text);
            window.MouseMove(centre + new Point(-40, 0));
            var after = NextInput(far, window, "m");
            Assert.InRange(Whole(after, "x"), 270, 310);
            SessionHub.CloseAll();
            window.Close();
        }

        Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
    }

    [AvaloniaFact]
    public void While_only_watching_the_hosts_pointer_is_drawn_at_its_hotspot()
    {
        using var data = new TestData();
        SampleData.Create();
        using var screenServer = FakeDeskScreenServer.Install();
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
        var window = Open(1360, 820);
        var (view, far, _) = OpenWithMonitors(window, screenServer, HostMonitors(), DeskModes.View);

        // A 16 x 16 shape whose hotspot is (4, 2), as Mat.Agent sends it (a PNG, no format); the host's pointer (its hotspot) at (200, 100): the shape's corner is drawn at (196, 98) of the picture.
        Pump(FakeDeskScreenServer.Send(far, "screen.cursor", new() { ["x"] = 4, ["y"] = 2 }, CursorShape.Png(CursorShape.Pattern(16, 16), 16, 16)), window);
        Pump(FakeDeskScreenServer.Send(far, "screen.pointer", new() { ["x"] = 200, ["y"] = 100, ["visible"] = true }), window);
        WaitFor(() => view.RemotePointer.IsVisible, window);
        Assert.Equal(new Point(196, 98), view.RemotePointerCorner);

        // The plain arrow: the old shape is not drawn any more (not at its old hotspot either); Matgate's RGBA shape draws again.
        Pump(FakeDeskScreenServer.Send(far, "screen.cursor", new() { ["format"] = "default" }), window);
        WaitFor(() => !view.RemotePointer.IsVisible, window);
        Pump(FakeDeskScreenServer.Send(far, "screen.cursor", new() { ["format"] = "rgba", ["x"] = 0, ["y"] = 0, ["width"] = 16, ["height"] = 16 }, Enumerable.Repeat((byte)255, 16 * 16 * 4).ToArray()), window);
        WaitFor(() => view.RemotePointer.IsVisible, window);
        Assert.Equal(new Point(200, 100), view.RemotePointerCorner);

        // Hidden by the host: gone.
        Pump(FakeDeskScreenServer.Send(far, "screen.pointer", new() { ["x"] = 200, ["y"] = 100, ["visible"] = false }), window);
        WaitFor(() => !view.RemotePointer.IsVisible, window);

        // Steering: the local mouse is the pointer, nothing is drawn.
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Mode, new() { ["session"] = "x", ["mode"] = DeskModes.Control, ["reason"] = DeskModeReasons.Granted }), window);
        Pump(FakeDeskScreenServer.Send(far, "screen.pointer", new() { ["x"] = 210, ["y"] = 100, ["visible"] = true }), window);
        WaitFor(() => view.Mode == DeskModes.Control, window);
        Settle(window);
        Assert.False(view.RemotePointer.IsVisible);
        SessionHub.CloseAll();
        window.Close();
    }
}

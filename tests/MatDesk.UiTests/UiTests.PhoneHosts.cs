using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Mat.Remote.Contracts.Desk;
using MatDesk.Controls;
using MatDesk.Core.Business;
using MatDesk.Core.Models;
using MatDesk.Sessions;
using MatDesk.Tests;

namespace MatDesk.UiTests;

/// <summary>
/// Step 17 of docs/thixdesk-plan.md in Matgate (QuickDesk on the iPhone and iPad): a phone or a tablet in "Wartet jetzt" and in "Meine Computer" shows the phone's icon and its system in words, a host
/// that can only be watched the badge "Nur ansehen" and nothing but "Ansehen" - whatever the page's mode -, and its session has no "Steuerung anfordern". A request the server answers with "unsupported"
/// (a typed ID nobody listed) is a plain sentence, and the button goes.
/// </summary>
public sealed partial class UiTests
{
    private const string WaitingPcId = "482915307";
    private const string WaitingPhoneId = "615204873";
    private const string WaitingTabletId = "700300100";

    // One small piece of the picture, as the host's first one.
    private static Task SendTile(System.Net.WebSockets.WebSocket far) =>
        FakeDeskScreenServer.Send(far, ScreenTiles.Op, new() { ["seq"] = 1, ["format"] = ScreenTiles.Format, ["x"] = 0, ["y"] = 0, ["width"] = 2, ["height"] = 1, ["screenWidth"] = 390, ["screenHeight"] = 844 }, ScreenTiles.Pack(new byte[8], 8, 0, 0, 2, 1));

    private static FakeDeskServer FakeWithPhone() => new()
    {
        Info = new DeskInfo(1, DeskApi.KindMatDesk, "MatDesk Labor", "0.11.0", true, [.. DeskApi.Features, DeskApi.FeatureQuickDeskUnattended]),
        Sessions =
        [
            new(WaitingPcId, "MUELLER-PC", "windows", "quick", DateTimeOffset.UtcNow.AddMinutes(-2), "K7Q2", false) { ViewMode = true },
            new(WaitingPhoneId, "iPhone Frau Müller", DeskApi.OsIos, "quick", DateTimeOffset.UtcNow.AddMinutes(-1), "K7Q2", false) { ViewMode = true, Device = DeskDevices.Phone, ViewOnly = true },
            new(WaitingTabletId, "Tablet Lager", DeskApi.OsAndroid, "quick", DateTimeOffset.UtcNow.AddMinutes(-6), null, false) { ViewMode = true, Device = DeskDevices.Tablet },
        ],
    };

    private static Control WaitingRow(Pages.StartPage page, string deskId)
    {
        var entries = (IReadOnlyList<DeskSessionEntry>)page.Sessions.ItemsSource!;
        var index = entries.ToList().FindIndex(entry => entry.DeskId == deskId);
        return page.Sessions.ContainerFromIndex(index)!;
    }

    private static Border HostIconOf(Control row) => row.GetVisualDescendants().OfType<Border>().First(border => border.Tag is "host-mobile" or "host-pc");

    private static StatePill? ViewOnlyPillOf(Control row) => row.GetVisualDescendants().OfType<StatePill>().FirstOrDefault(pill => pill.Tag as string == "view-only");

    private static Button ConnectOf(Control row) => row.GetVisualDescendants().OfType<Button>().First(button => button.Tag as string == "connect");

    [AvaloniaFact]
    public void A_phone_in_the_lists_shows_its_icon_its_system_and_View_only_and_offers_nothing_but_Ansehen()
    {
        using var data = new TestData();
        var account = SignedInFake(FakeWithPhone());
        DeskFavorites.Save(account.Id, WaitingPhoneId, "Handy Frau Müller");
        using var screenServer = FakeDeskScreenServer.Install();
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
        var window = Open(1360, 1100);
        var page = window.StartPage;
        WaitFor(() => page.Sessions.ItemCount == 3, window);
        WaitFor(() => page.Computers.ConnectButtonOf(WaitingPhoneId) is not null, window);
        Assert.Equal(DeskModes.Control, page.Mode.Mode);

        foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = theme;
            Settle(window);

            // "Wartet jetzt": the phone's icon, "Handy · iOS", the badge with why in its tip - and "Ansehen" although the page says "Steuern"
            var phone = WaitingRow(page, WaitingPhoneId);
            var icon = HostIconOf(phone);
            Assert.Equal(("host-mobile", "Handy"), (icon.Tag, AutomationProperties.GetName(icon)));
            Assert.Contains("Handy · iOS · QuickDesk · wartet seit", TextOf(phone));
            var pill = ViewOnlyPillOf(phone);
            Assert.NotNull(pill);
            Assert.Equal(("Nur ansehen", "Nur ansehen"), (pill.Text, AutomationProperties.GetName(pill)));
            Assert.Equal(DeskHosts.ViewOnlyTip, ToolTip.GetTip(pill));
            Assert.True(pill.IsEffectivelyVisible);
            var connect = ConnectOf(phone);
            Assert.Equal(("Ansehen", "iPhone Frau Müller ansehen"), (AutomationText(connect), AutomationProperties.GetName(connect)));
            Assert.True(connect.IsEnabled);

            // a tablet that can be steered: its kind in words, both modes, no badge; a PC as before with its system in the line
            var tablet = WaitingRow(page, WaitingTabletId);
            Assert.Equal("host-mobile", HostIconOf(tablet).Tag);
            Assert.Contains("Tablet · Android · QuickDesk", TextOf(tablet));
            Assert.Null(ViewOnlyPillOf(tablet));
            Assert.Equal("Verbinden", AutomationText(ConnectOf(tablet)));
            var pc = WaitingRow(page, WaitingPcId);
            Assert.Equal(("host-pc", "PC"), (HostIconOf(pc).Tag, AutomationProperties.GetName(HostIconOf(pc))));
            Assert.Contains("Windows · QuickDesk · wartet seit", TextOf(pc));
            Assert.Null(ViewOnlyPillOf(pc));
            Assert.Equal("Verbinden", AutomationText(ConnectOf(pc)));

            // "Meine Computer": the remembered phone the same way, its menu has "Ansehen" alone
            var row = page.Computers.RowOf(WaitingPhoneId)!;
            Assert.Equal("host-mobile", HostIconOf(row).Tag);
            Assert.Contains("Handy · iOS · Support", TextOf(row));
            Assert.NotNull(ViewOnlyPillOf(row));
            Assert.Equal("Ansehen", AutomationText(page.Computers.ConnectButtonOf(WaitingPhoneId)!));
            page.Computers.OpenMenuOf(WaitingPhoneId);
            var entries = page.Computers.MenuEntriesOf(WaitingPhoneId).Select(AutomationText).ToList();
            Assert.Equal("Ansehen", entries[0]);
            Assert.DoesNotContain("Steuern", entries);
            Assert.DoesNotContain("Nur ansehen", entries);
            Assert.DoesNotContain(DeskPermanentWords.Offer, entries);
            Save(window, $"start-phone-{theme}");
        }

        Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        Settle(window);

        // Enter on the phone: the session is asked for in "view" and knows that the host can only be watched
        var index = ((IReadOnlyList<DeskSessionEntry>)page.Sessions.ItemsSource!).ToList().FindIndex(entry => entry.DeskId == WaitingPhoneId);
        page.Sessions.SelectedIndex = index;
        Settle(window);
        (page.Sessions.ContainerFromIndex(index) as ListBoxItem)!.Focus();
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Settle(window);
        var view = Assert.Single(SessionHub.OpenSessions);
        Assert.Equal((DeskModes.View, true, DeskDevices.Phone, "iPhone Frau Müller"), (view.Target.Mode, view.Target.HostViewOnly, view.Target.HostDevice, view.Target.Title));
        var hello = Pump(FakeDeskScreenServer.Receive(Pump(screenServer.Far, window)), window);
        Assert.Equal(DeskModes.View, hello.Data["mode"]!.GetValue<string>());
        SessionHub.CloseAll();
        Settle(window);

        // the row of "Meine Computer" connects the same way (its standard mode would be the page's "Steuern")
        using (var second = FakeDeskScreenServer.Install())
        {
            page.Computers.ConnectButtonOf(WaitingPhoneId)!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Settle(window);
            view = Assert.Single(SessionHub.OpenSessions);
            Assert.Equal((DeskModes.View, true, DeskDevices.Phone), (view.Target.Mode, view.Target.HostViewOnly, view.Target.HostDevice));
            hello = Pump(FakeDeskScreenServer.Receive(Pump(second.Far, window)), window);
            Assert.Equal(DeskModes.View, hello.Data["mode"]!.GetValue<string>());
            SessionHub.CloseAll();
            Settle(window);
        }

        window.Close();
    }

    [AvaloniaFact]
    public void Where_the_list_is_narrow_the_badge_of_a_phone_is_the_eye_alone()
    {
        using var data = new TestData();
        SignedInFake(FakeWithPhone());
        var window = OpenAt(700, 900);
        var page = window.StartPage;
        WaitFor(() => page.Sessions.ItemCount == 3, window);
        WaitFor(() => page.Computers.NarrowRows, window);
        Settle(window);

        var phone = WaitingRow(page, WaitingPhoneId);
        var pill = ViewOnlyPillOf(phone)!;
        Assert.Equal(("", "Nur ansehen", DeskHosts.ViewOnlyTip), (pill.Text, AutomationProperties.GetName(pill), ToolTip.GetTip(pill)));
        // the row stays in its card: the badge and "Ansehen" inside it
        var bounds = new Rect(phone.TranslatePoint(default, window)!.Value, phone.Bounds.Size);
        foreach (var part in new Control[] { pill, ConnectOf(phone) })
        {
            var inner = new Rect(part.TranslatePoint(default, window)!.Value, part.Bounds.Size);
            Assert.True(inner.X >= bounds.X && inner.Right <= bounds.Right + 1, $"{part} lies inside the row: {inner} in {bounds}");
        }

        Save(window, "start-phone-narrow");
        window.Close();
    }

    [AvaloniaFact]
    public void A_session_with_a_phone_has_no_request_for_control_and_an_unsupported_answer_is_a_plain_sentence()
    {
        using var data = new TestData();
        var account = SignedInFake(FakeWithPhone());
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
        var window = Open(1280, 820);

        foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = theme;
            using var screenServer = FakeDeskScreenServer.Install();
            // from the list: the host can only be watched
            var view = SessionHub.Open(new DeskTarget(account.Id, account.Name, WaitingPhoneId, "iPhone Frau Müller")
            {
                Mode = DeskModes.View, HostKind = "quick", HostViewOnly = true, HostDevice = DeskDevices.Phone,
            });
            Settle(window);
            var far = Pump(screenServer.Far, window);
            var session = Pump(FakeDeskScreenServer.Receive(far), window).Data["session"]!.GetValue<string>();
            Pump(FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["session"] = session, ["passwordRequired"] = false }), window);
            Pump(FakeDeskScreenServer.Send(far, DeskOps.Accepted, new() { ["session"] = session, ["mode"] = DeskModes.View }), window);
            Pump(FakeDeskScreenServer.Send(far, "screen.ready", new() { ["width"] = 390, ["height"] = 844 }), window);
            WaitFor(() => view.IsConnected, window);
            Settle(window);

            Assert.True(view.HostViewOnly);
            Assert.Equal((DeskModes.View, "Nur ansehen"), (view.Mode, view.BadgeText));
            Assert.False(view.RequestControlButton.IsVisible);
            Assert.False(view.FullRequestControlButton.IsVisible);
            Assert.Equal(DeskHosts.ViewOnlyTip, ToolTip.GetTip(view.GetVisualDescendants().OfType<StatePill>().First(pill => pill.Text == "Nur ansehen" && pill.IsEffectivelyVisible)));
            // no permanent access for a phone, although the server could
            Assert.False(view.OfferPermanentButton.IsVisible);
            Assert.All(view.GetVisualDescendants().OfType<Button>().Where(button => AutomationText(button) == "Strg+Alt+Entf"), button => Assert.False(button.IsEffectivelyVisible));
            // allowed, but nothing shared yet: the session says what it waits for instead of staying black
            Assert.Equal("Warte auf die Freigabe am Handy …", view.PictureHintText);
            Assert.Equal("", view.OverlayText);
            Save(window, $"session-phone-{theme}");

            // the first picture takes the card away
            Pump(SendTile(far), window);
            WaitFor(() => view.PictureHintText.Length == 0, window);
            SessionHub.CloseAll();
            Settle(window);
        }

        Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;

        // a typed ID nobody listed: the request goes - and the server answers itself
        using var typedServer = FakeDeskScreenServer.Install();
        var typed = SessionHub.Open(new DeskTarget(account.Id, account.Name, WaitingPhoneId, "") { Mode = DeskModes.View });
        Settle(window);
        var socket = Pump(typedServer.Far, window);
        var id = Pump(FakeDeskScreenServer.Receive(socket), window).Data["session"]!.GetValue<string>();
        Pump(FakeDeskScreenServer.Send(socket, DeskOps.Auth, new() { ["session"] = id, ["passwordRequired"] = false }), window);
        Pump(FakeDeskScreenServer.Send(socket, DeskOps.Accepted, new() { ["session"] = id, ["mode"] = DeskModes.View }), window);
        Pump(FakeDeskScreenServer.Send(socket, "screen.ready", new() { ["width"] = 390, ["height"] = 844 }), window);
        WaitFor(() => typed.IsConnected, window);
        Settle(window);
        Assert.False(typed.HostViewOnly);
        Assert.True(typed.RequestControlButton.IsEffectivelyVisible);
        Assert.True(typed.OfferPermanentButton.IsVisible, "nothing is known of the host yet");
        Click(typed.RequestControlButton);
        Assert.Equal(DeskOps.RequestControl, Pump(FakeDeskScreenServer.Receive(socket), window).Op);

        Pump(FakeDeskScreenServer.Send(socket, DeskOps.Mode, new() { ["session"] = id, ["mode"] = DeskModes.View, ["reason"] = DeskModeReasons.Unsupported }), window);
        WaitFor(() => typed.ModeMessage.Text == "Dieses Gerät kann man nur ansehen.", window);
        Settle(window);
        Assert.True(typed.ModeMessage.IsVisible);
        // a sentence, not a warning or an error: the tint of an information
        Assert.Equal(Resource(typed.ModeMessage, "Mat.InfoBg.Color"), ((ISolidColorBrush)typed.ModeMessage.Background!).Color);
        Assert.True(typed.HostViewOnly);
        Assert.False(typed.RequestControlButton.IsVisible);
        Assert.False(typed.FullRequestControlButton.IsVisible);
        Assert.False(typed.OfferPermanentButton.IsVisible, "a host that can only be watched gets no agent");
        Assert.Equal(("Nur ansehen", DeskModes.View), (typed.BadgeText, typed.Mode));
        // now it is known why there is no picture yet
        WaitFor(() => typed.PictureHintText == "Warte auf die Freigabe am anderen Gerät …", window);
        Save(window, "session-phone-unsupported");
        SessionHub.CloseAll();
        Settle(window);
        window.Close();
    }
}

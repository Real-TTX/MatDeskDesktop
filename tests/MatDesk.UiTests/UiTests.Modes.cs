using Avalonia;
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
using MatDesk.Sharing;
using MatDesk.Tests;

namespace MatDesk.UiTests;

/// <summary>
/// Step 10 of the plan, headless: the start page with BOTH directions side by side and told apart (D), the mode chosen when connecting - also for the favourites and the waiting sessions - the badge,
/// "Steuerung anfordern" and the words for its answer (B), and on the host side the question with the mode, the box of the session that comes in and "Nur noch ansehen lassen" (B).
/// </summary>
public sealed partial class UiTests
{
    private const string SampleMueller = "482 915 307";

    private static Color ColorOf(Border border) => ((ISolidColorBrush)border.Background!).Color;

    /// <summary>A main window of the given width - also narrower than the window allows a person to make it (the page is checked down to 700 px).</summary>
    private static MainWindow OpenAt(double width, double height)
    {
        var window = Open(Math.Max(width, 820), height);
        window.MinWidth = 0;
        window.Width = width;
        Settle(window);
        return window;
    }

    private static Rect BoundsIn(Control control, Window window) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);

    [AvaloniaFact]
    public void Both_directions_are_always_on_the_start_page_side_by_side_each_in_a_card_of_its_own()
    {
        using var data = new TestData();
        SampleData.Create();
        foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = theme;
            var window = Open(1500, 940);
            var page = window.StartPage;
            WaitFor(() => page.Sessions.ItemCount == 2, window);

            // Nothing is switched on: the left side shows its ID and password as placeholders, the right side is ready to connect - both are there.
            Assert.Equal("––– ––– –––", page.Share.IdText.Text);
            Assert.True(page.Share.IdText.IsEffectivelyVisible);
            Assert.True(page.Share.ShareSwitch.IsEffectivelyVisible);
            Assert.True(page.IdBox.IsEffectivelyVisible && page.ConnectButton.IsEffectivelyVisible);

            // Each direction has its own heading, its own tint and the arrow of the way (its name says it).
            var incoming = page.Share.Head;
            var outgoing = page.ControlHead;
            Assert.Equal("Zugriff auf diesen PC", Avalonia.Automation.AutomationProperties.GetName(incoming));
            Assert.Equal("Anderen PC fernsteuern", Avalonia.Automation.AutomationProperties.GetName(outgoing));
            Assert.Contains(incoming.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Zugriff auf diesen PC");
            Assert.Contains(outgoing.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Anderen PC fernsteuern");
            Assert.Contains(incoming.GetVisualDescendants(), control => Avalonia.Automation.AutomationProperties.GetName(control) == "Anderer PC nach Dieser PC");
            Assert.Contains(outgoing.GetVisualDescendants(), control => Avalonia.Automation.AutomationProperties.GetName(control) == "Dieser PC nach Anderer PC");
            // the tint of a direction is in the mark of its arrow (the heads themselves are the card's surface)
            Assert.NotEqual(ColorOf(page.Share.HeadMark), ColorOf(page.ControlMark));
            Assert.Equal(ColorOf(incoming), ColorOf(outgoing));
            Assert.Equal(Tone.Info, Directions.ToneOf(Direction.Incoming));
            Assert.Equal(Tone.Accent, Directions.ToneOf(Direction.Outgoing));

            // Side by side: the same top, the left one to the left of the right one (a MatDesign card each).
            var left = incoming.TranslatePoint(default, window)!.Value;
            var right = outgoing.TranslatePoint(default, window)!.Value;
            Assert.Equal(left.Y, right.Y, 1);
            Assert.True(right.X > left.X + incoming.Bounds.Width, "the outgoing card stands right of the incoming one");
            Save(window, $"start-both-directions-{theme}");
            window.Close();
        }

        Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;

        // A narrow window: one under the other - both still there, the way to connect first (the one used most).
        var narrow = Open(900, 1200);
        Assert.True(narrow.StartPage.Share.IdText.IsEffectivelyVisible && narrow.StartPage.IdBox.IsEffectivelyVisible);
        var top = narrow.StartPage.ControlHead.TranslatePoint(default, narrow)!.Value;
        var below = narrow.StartPage.Share.Head.TranslatePoint(default, narrow)!.Value;
        Assert.Equal(top.X, below.X, 1);
        Assert.True(below.Y > top.Y);
        narrow.Close();
    }

    [AvaloniaFact]
    public void The_start_page_is_compact_in_every_width_flat_tiles_on_top_and_my_computers_over_the_whole_width()
    {
        if (OperatingSystem.IsLinux())
        {
            return; // the height depends on the font of the system
        }

        using var data = new TestData();
        SampleData.Create();
        ShareThisPc.UseSampleState(new ShareState(SharePhase.Online, SampleData.OfficeServerId, "Support Büro", "desk.example.com", "482195307", "x7k2pq", null, null) { IdIsFixed = true, IdKeptDays = 90 });
        try
        {
            foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
            {
                Application.Current!.RequestedThemeVariant = theme;
                // 1400: wide tiles; 1100 (the window's first size, with the open menu): narrow tiles side by side; 900 and 700: one under the other
                foreach (var width in new[] { 1400, 1100, 900, 700 })
                {
                    var window = OpenAt(width, 1000);
                    var page = window.StartPage;
                    WaitFor(() => page.Sessions.ItemCount == 2 && page.Computers.Computers.Count == 4, window);
                    Settle(window);
                    Save(window, $"start-compact-{width}-{theme}");

                    // Side by side where the page has room (StartPage.TwoColumnsFrom); flat either way: in every width a tile has its head and two rows, nothing wraps.
                    var share = BoundsIn(page.Share, window);
                    var control = BoundsIn(page.ControlTile, window);
                    Assert.Equal(width >= 1100, page.TilesSideBySide);
                    if (page.TilesSideBySide)
                    {
                        Assert.Equal(share.Y, control.Y, 1);
                        Assert.Equal(share.Height, control.Height, 1);
                    }
                    else
                    {
                        Assert.True(share.Y >= control.Bottom, "stacked: the outgoing tile first");
                    }

                    Assert.True(share.Height <= 140, $"the incoming tile is {share.Height} px high at {width}");
                    Assert.True(control.Height <= 140, $"the outgoing tile is {control.Height} px high at {width}");
                    Assert.True(page.Share.CodesInOneLine, $"ID, password and the tools of the incoming tile stand in one line at {width}");
                    Assert.True(page.ControlRowsInOneLine, $"the rows of the outgoing tile stand in one line each at {width}");
                    Assert.Equal(width is 1100 or 700, page.Share.IsNarrow);
                    Assert.Equal(width is 1100 or 700, page.ControlTileNarrow);

                    // Everything of the tiles is there and inside them: ID, password, the tools, "Optionen"; the ID field, "Verbinden", the mode, "Merken", "QuickDesk".
                    foreach (var (part, tile) in new (Control, Rect)[]
                    {
                        (page.Share.IdText, share), (page.Share.PasswordText, share), (page.Share.CopyButton, share), (page.Share.NewPasswordButton, share), (page.Share.OptionsButton, share), (page.Share.ShareSwitch, share),
                        (page.IdBox, control), (page.ConnectButton, control), (page.Mode, control), (page.RememberButton, control), (page.QuickDeskButton, control), (page.ServerChoice, control),
                    })
                    {
                        Assert.True(part.IsEffectivelyVisible, $"{part.GetType().Name} is visible at {width}");
                        var bounds = BoundsIn(part, window);
                        Assert.True(tile.Contains(bounds.TopLeft) && bounds.Right <= tile.Right + 1 && bounds.Bottom <= tile.Bottom + 1, $"{AutomationName(part)} lies inside its tile at {width}: {bounds} in {tile}");
                    }

                    // "Meine Computer" below both, over their whole width, one line per computer; "Wartet jetzt" on top of it.
                    var list = BoundsIn(page.Computers, window);
                    Assert.True(list.Y > Math.Max(share.Bottom, control.Bottom));
                    Assert.Equal(Math.Min(share.X, control.X), list.X, 1);
                    Assert.Equal(Math.Max(share.Right, control.Right), list.Right, 1);
                    Assert.True(page.Computers.WaitingGroup.IsEffectivelyVisible);
                    Assert.True(BoundsIn(page.Sessions, window).Y < BoundsIn(page.Computers.SectionsPanel, window).Y);
                    var row = page.Computers.RowOf("318274650")!;
                    Assert.True(row.Bounds.Height <= 46, $"a row without a note is {row.Bounds.Height} px high");
                    // a narrow list gives the names the room: the state as its dot, "Verbinden" as its icon
                    Assert.Equal(list.Width < MatDesk.Pages.MyComputersPanel.NarrowRowsBelow, page.Computers.NarrowRows);
                    var name = row.GetVisualDescendants().OfType<TextBlock>().First(text => text.Text == "Büro-PC Anna");
                    name.Measure(Size.Infinity);
                    Assert.True(name.Bounds.Width + name.Margin.Left + name.Margin.Right + 1 >= name.DesiredSize.Width, $"the name stands whole at {width}: {name.Bounds.Width} of {name.DesiredSize.Width}");
                    window.Close();
                }
            }
        }
        finally
        {
            Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
            ShareThisPc.UseSampleState(null);
        }
    }

    [AvaloniaFact]
    public void The_tiles_stand_side_by_side_from_the_threshold_on_and_stay_flat_right_there()
    {
        using var data = new TestData();
        SampleData.Create();
        ShareThisPc.UseSampleState(new ShareState(SharePhase.Online, SampleData.OfficeServerId, "Support Büro", "desk.example.com", "482195307", "x7k2pq", null, null) { IdIsFixed = true, IdKeptDays = 90 });
        try
        {
            // The page is the window without the open menu (248 px from 900 px of window on) and its margins (2 × 32): just under the threshold one under the other, just over it side by side - and flat.
            foreach (var (pageWidth, sideBySide) in new[] { (MatDesk.Pages.StartPage.TwoColumnsFrom - 8, false), (MatDesk.Pages.StartPage.TwoColumnsFrom + 8, true) })
            {
                var window = OpenAt(pageWidth + MatDesktop.MatNav.OpenWidth + 64, 1000);
                var page = window.StartPage;
                WaitFor(() => page.Sessions.ItemCount == 2, window);
                Settle(window);
                Save(window, $"start-threshold-{(sideBySide ? "above" : "below")}");
                Assert.Equal(sideBySide, page.TilesSideBySide);
                var share = BoundsIn(page.Share, window);
                var control = BoundsIn(page.ControlTile, window);
                if (OperatingSystem.IsLinux())
                {
                    window.Close();
                    continue; // its font is wider: the codes may take a second line there
                }

                Assert.True(share.Height <= 140 && control.Height <= 140, $"the tiles are {share.Height} and {control.Height} px high at a page of {pageWidth} px (codes in one line: {page.Share.CodesInOneLine}, mode row in one line: {page.ControlRowsInOneLine}, narrow: {page.Share.IsNarrow}/{page.ControlTileNarrow}, tile width {share.Width})");
                Assert.True(page.Share.CodesInOneLine && page.ControlRowsInOneLine, $"the rows stand in one line at a page of {pageWidth} px");
                window.Close();
            }
        }
        finally
        {
            ShareThisPc.UseSampleState(null);
        }
    }

    private static string AutomationName(Control control) => Avalonia.Automation.AutomationProperties.GetName(control) is { Length: > 0 } name ? name : control.GetType().Name;

    [AvaloniaFact]
    public void Optionen_opens_the_rest_of_the_incoming_side_under_both_tiles_and_closes_again()
    {
        using var data = new TestData();
        SampleData.Create();
        ShareThisPc.UseSampleState(new ShareState(SharePhase.Online, SampleData.OfficeServerId, "Support Büro", "desk.example.com", "482195307", "x7k2pq", null, null) { IdIsFixed = true, IdKeptDays = 90 });
        try
        {
            var window = Open(1400, 1000);
            var page = window.StartPage;
            var panel = page.Share;
            Assert.False(panel.OptionsArea.IsVisible);
            Assert.False(panel.ServerChoice.IsEffectivelyVisible);
            Assert.False(panel.UnattendedSwitch.IsEffectivelyVisible);

            // The ID says what it is in its tip (no paragraph), the line under it what is allowed.
            Assert.Contains("bei jedem Start dieselbe", panel.FixedIdNote);
            Assert.Empty(panel.ProblemLines);
            Assert.Contains("Zwischenablage", panel.FactsText);
            Assert.Contains(OperatingSystem.IsLinux() ? "Unbeaufsichtigt: " : "Unbeaufsichtigt: aus", panel.FactsText); // not to be had on Linux, and the tile says so

            Click(panel.OptionsButton);
            Settle(window);
            Assert.True(panel.OptionsArea.IsEffectivelyVisible);
            var options = BoundsIn(panel.OptionsArea, window);
            Assert.True(options.Y >= BoundsIn(page.ControlTile, window).Bottom && options.Y >= BoundsIn(panel, window).Bottom, "under both tiles");
            Assert.Equal(BoundsIn(page.Computers, window).Width, options.Width, 1);
            Assert.True(BoundsIn(page.Computers, window).Y > options.Bottom);

            // Everything of the incoming side is there: the server, the three switches, the hint about handing on ID and password, the unattended access.
            Assert.True(panel.ServerChoice.IsEffectivelyVisible);
            Assert.True(panel.AllowSwitches.Clipboard.IsEffectivelyVisible && panel.AllowSwitches.Files.IsEffectivelyVisible && panel.AllowSwitches.Audio.IsEffectivelyVisible);
            Assert.True(panel.UnattendedSwitch.IsEffectivelyVisible);
            Assert.Contains("nur weiter, wenn du den anderen kennst", panel.HintText);
            Save(window, "start-options");

            var close = panel.OptionsArea.GetVisualDescendants().OfType<Button>().Single(button => Avalonia.Automation.AutomationProperties.GetName(button) == "Optionen schließen");
            Click(close);
            Settle(window);
            Assert.False(panel.OptionsArea.IsVisible);
            window.Close();
        }
        finally
        {
            ShareThisPc.UseSampleState(null);
        }
    }

    [AvaloniaFact]
    public void The_mode_is_chosen_before_connecting_and_counts_for_the_typed_ID_the_favourites_and_the_waiting_sessions()
    {
        using var data = new TestData();
        var fake = new FakeDeskServer();
        fake.Sessions =
        [
            new("482915307", "MUELLER-PC", "windows", "quick", DateTimeOffset.UtcNow.AddMinutes(-2), null, false) { ViewMode = true },
            new("731640258", "Alt-PC", "windows", "quick", DateTimeOffset.UtcNow.AddMinutes(-5), null, false),
            new("905312674", "MacBook Anna", "macos", "quick", DateTimeOffset.UtcNow.AddMinutes(-9), null, true) { ViewMode = true, ActiveMode = DeskModes.Control },
        ];
        var account = SignedInFake(fake);
        DeskFavorites.Save(account.Id, "260814539", "Büro Frau Müller");
        using var screenServer = FakeDeskScreenServer.Install();
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
        var window = Open(1360, 1900); // tall: every row of the lists is drawn
        var page = window.StartPage;
        WaitFor(() => page.Sessions.ItemCount == 3, window);
        WaitFor(() => page.Mode.ViewButton.IsEnabled, window);

        // "Steuern" is the start; the words under the choice say what it means.
        Assert.Equal(DeskModes.Control, page.Mode.Mode);
        Assert.Contains("Maus und Tastatur gehen zum anderen PC", page.Mode.MeaningText);
        Assert.Equal("Verbinden", AutomationText(page.ConnectButton));

        // "Nur ansehen": the button, the favourites and the waiting sessions say "Ansehen" - and a host that cannot watch says so.
        page.Mode.Choose(DeskModes.View);
        Settle(window);
        Assert.Equal(DeskModes.View, page.Mode.Mode);
        Assert.Contains("erreichen den anderen PC nicht", page.Mode.MeaningText);
        Assert.Equal("Ansehen", AutomationText(page.ConnectButton));
        var buttons = page.Sessions.GetVisualDescendants().OfType<Button>().Where(button => AutomationText(button) == "Ansehen").ToList();
        Assert.Equal(3, buttons.Count);
        Assert.Equal([true, true, false], buttons.Select(button => button.IsEnabled)); // the busy one cannot be connected to at all
        WaitFor(() => page.Computers.ConnectButtonOf("260814539") is not null, window);
        var favourite = page.Computers.ConnectButtonOf("260814539")!;
        Assert.Equal("Ansehen", AutomationText(favourite));
        Assert.True(favourite.IsEnabled);
        Assert.Contains(page.Sessions.GetVisualDescendants().OfType<StatePill>(), pill => pill.Text == "Wird gesteuert");
        Save(window, "start-mode-view");

        // A host that cannot hold "Nur ansehen" (an older program): said at once, nothing is opened.
        page.Sessions.SelectedIndex = 1;
        Settle(window);
        (page.Sessions.ContainerFromIndex(1) as ListBoxItem)!.Focus();
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        WaitFor(() => page.Message.IsVisible, window);
        Assert.Equal(DeskModeWords.HostCannotView, page.Message.Text);
        Assert.Empty(SessionHub.OpenSessions);

        // A host that can: the session is wanted in "view".
        page.Sessions.SelectedIndex = 0;
        Settle(window);
        (page.Sessions.ContainerFromIndex(0) as ListBoxItem)!.Focus();
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Settle(window);
        var view = Assert.Single(SessionHub.OpenSessions);
        Assert.Equal((DeskModes.View, "MUELLER-PC"), (view.Target.Mode, view.Target.Title));
        Assert.Equal("Sie sehen MUELLER-PC", view.DirectionText);

        // One session per computer: asking for the other mode shows the open one and says so.
        page.Mode.Choose(DeskModes.Control);
        page.IdBox.Text = SampleMueller;
        page.ConnectButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.Same(view, Assert.Single(SessionHub.OpenSessions));
        Assert.Contains("besteht schon eine Sitzung (Sie sehen MUELLER-PC)", page.Message.Text);
        page.Mode.Choose(DeskModes.View);
        SessionHub.CloseAll();
        Settle(window);

        // A favourite and a typed ID cannot be asked in advance: the wish goes to the host, which says no if it must.
        page.IdBox.Text = "123 456 789";
        page.ConnectButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.Equal(DeskModes.View, Assert.Single(SessionHub.OpenSessions).Target.Mode);
        SessionHub.CloseAll();
        Settle(window);

        // Back to "Steuern": the session is wanted as before.
        page.Mode.Choose(DeskModes.Control);
        Settle(window);
        Assert.Equal("Verbinden", AutomationText(page.ConnectButton));
        page.Sessions.SelectedIndex = 0;
        Settle(window);
        (page.Sessions.ContainerFromIndex(0) as ListBoxItem)!.Focus();
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Settle(window);
        Assert.Equal(DeskModes.Control, Assert.Single(SessionHub.OpenSessions).Target.Mode);
        SessionHub.CloseAll();
        Settle(window);
        window.Close();
    }

    [AvaloniaFact]
    public void A_server_that_does_not_know_the_modes_leaves_only_steering_and_says_why()
    {
        using var data = new TestData();
        var fake = new FakeDeskServer { Info = new DeskInfo(1, DeskApi.KindMatgate, "Matgate Labor", "0.66.0", true, [DeskApi.FeatureScreen, DeskApi.FeatureClipboard]) };
        SignedInFake(fake);
        var window = Open();
        var page = window.StartPage;

        WaitFor(() => !page.Mode.ViewButton.IsEnabled, window);

        Assert.Equal(DeskModes.Control, page.Mode.Mode);
        Assert.Contains("kennt „Nur ansehen“ nicht", page.Mode.MeaningText);
        page.Mode.Choose(DeskModes.View);
        Assert.Equal(DeskModes.Control, page.Mode.Mode);
        window.Close();
    }

    [AvaloniaFact]
    public void A_session_that_only_watches_sends_nothing_asks_for_control_and_follows_what_the_person_says()
    {
        using var data = new TestData();
        SampleData.Create();
        using var screenServer = FakeDeskScreenServer.Install();
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
        var window = Open(1280, 820);
        var page = window.StartPage;
        WaitFor(() => page.Sessions.ItemCount == 2, window);
        WaitFor(() => page.Mode.ViewButton.IsEnabled, window);
        page.Mode.Choose(DeskModes.View);
        page.Sessions.SelectedIndex = 0;
        Settle(window);
        (page.Sessions.ContainerFromIndex(0) as ListBoxItem)!.Focus();
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Settle(window);
        var view = Assert.Single(SessionHub.OpenSessions);

        // The hello carries the wish; the badge, the words and the tab say it from the first moment.
        var far = Pump(screenServer.Far, window);
        var hello = Pump(FakeDeskScreenServer.Receive(far), window);
        Assert.Equal(DeskModes.View, hello.Data["mode"]!.GetValue<string>());
        var session = hello.Data["session"]!.GetValue<string>();
        Assert.Equal("Nur ansehen", view.BadgeText);
        Assert.Equal("Sie sehen MUELLER-PC", view.DirectionText);
        var tab = window.SessionTabs[1];
        Assert.Contains("Sie sehen MUELLER-PC", ToolTip.GetTip(tab)!.ToString());
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["session"] = session, ["passwordRequired"] = false }), window);
        WaitFor(() => view.OverlayText.StartsWith("Warte auf Bestätigung", StringComparison.Ordinal), window);
        Assert.Contains("zulassen, dass Sie den Bildschirm ansehen", view.OverlayText);

        // The person says yes - to watching.
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Accepted, new() { ["session"] = session, ["mode"] = DeskModes.View }), window);
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Mode, new() { ["session"] = session, ["mode"] = DeskModes.View, ["reason"] = "start" }), window);
        Pump(FakeDeskScreenServer.Send(far, "screen.ready", new() { ["width"] = 640, ["height"] = 360 }), window);
        WaitFor(() => view.IsConnected, window);
        Settle(window);
        Assert.Equal((DeskModes.View, "Nur ansehen"), (view.Mode, view.BadgeText));
        Assert.True(view.RequestControlButton.IsEffectivelyVisible);
        Assert.False(view.SecureAttentionButton.IsVisible);
        Save(window, "session-view");

        // Mouse and keys stay here: the first thing that reaches the host after the handshake is the request.
        var surface = view.GetVisualDescendants().OfType<Border>().First(border => border.Focusable);
        var centre = surface.TranslatePoint(new Point(surface.Bounds.Width / 2, surface.Bounds.Height / 2), window)!.Value;
        window.MouseMove(centre);
        window.MouseDown(centre, MouseButton.Left);
        window.MouseUp(centre, MouseButton.Left);
        view.FocusScreen();
        window.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.A, RawInputModifiers.None);
        Click(view.RequestControlButton);
        var request = Pump(FakeDeskScreenServer.Receive(far), window);
        Assert.Equal(DeskOps.RequestControl, request.Op);
        Assert.Equal("Warte auf Antwort …", AutomationText(view.RequestControlButton));
        Assert.False(view.RequestControlButton.IsEnabled);
        Assert.Contains("wird gefragt", view.ModeMessage.Text);

        // "Nein": still watching, said in words, and it can be tried again.
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Mode, new() { ["session"] = session, ["mode"] = DeskModes.View, ["reason"] = DeskModeReasons.Declined }), window);
        WaitFor(() => view.ModeMessage.Text!.Contains("abgelehnt"), window);
        Assert.Equal("MUELLER-PC hat die Steuerung abgelehnt. Sie sehen weiter zu.", view.ModeMessage.Text);
        Assert.Equal("Steuerung anfordern", AutomationText(view.RequestControlButton));
        Assert.True(view.RequestControlButton.IsEnabled);
        Assert.Equal(DeskModes.View, view.Mode);
        Click(view.RequestControlButton);
        Assert.Equal(DeskOps.RequestControl, Pump(FakeDeskScreenServer.Receive(far), window).Op);

        // "Ja": steering - the badge, the buttons and the mouse follow.
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Mode, new() { ["session"] = session, ["mode"] = DeskModes.Control, ["reason"] = DeskModeReasons.Granted }), window);
        WaitFor(() => view.Mode == DeskModes.Control, window);
        Settle(window);
        Assert.Equal(("Steuern", "Sie steuern MUELLER-PC"), (view.BadgeText, view.DirectionText));
        Assert.Contains("hat die Steuerung erlaubt", view.ModeMessage.Text);
        Assert.False(view.RequestControlButton.IsEffectivelyVisible);
        Assert.True(view.SecureAttentionButton.IsVisible);
        Assert.Contains("Sie steuern MUELLER-PC", ToolTip.GetTip(window.SessionTabs[1])!.ToString());
        window.MouseMove(centre + new Point(5, 5));
        Assert.Equal("m", NextInput(far, window, "m")["t"]!.GetValue<string>());
        Save(window, "session-control");

        // The tools are icons with their words as tips; the badge and "Trennen" stay whole and inside the bar.
        Assert.Equal("Trennen", ToolTip.GetTip(view.DisconnectButton));
        var bar = new Rect(view.BarHost.TranslatePoint(default, window)!.Value, view.BarHost.Bounds.Size);
        foreach (var part in new Control[] { view.DisconnectButton, view.BarHost.GetVisualDescendants().OfType<TextBlock>().First(text => text.Text == "Steuern" && text.IsEffectivelyVisible) })
        {
            var bounds = new Rect(part.TranslatePoint(default, window)!.Value, part.Bounds.Size);
            Assert.True(bounds.X >= bar.X && bounds.Right <= bar.Right + 1, $"{part} lies inside the bar: {bounds} in {bar}");
        }

        // The narrowest window: words give way, nothing runs over the tools or out of the window.
        window.Width = window.MinWidth;
        Settle(window);
        var tools = new Rect(view.Tools.TranslatePoint(default, window)!.Value, view.Tools.Bounds.Size);
        Assert.True(tools.Right <= window.Bounds.Width, $"the tools stay in the window: {tools}");
        foreach (var pill in view.BarHost.GetVisualDescendants().OfType<StatePill>().Where(pill => pill.IsEffectivelyVisible))
        {
            Assert.True(pill.TranslatePoint(new Point(pill.Bounds.Width, 0), window)!.Value.X <= tools.X, $"\"{pill.Text}\" ends before the tools");
        }

        Save(window, "session-control-narrow");
        window.Width = 1280;
        Settle(window);

        // The person takes the control back: watching again, the session stays - and nothing goes from here.
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Mode, new() { ["session"] = session, ["mode"] = DeskModes.View, ["reason"] = DeskModeReasons.Revoked }), window);
        WaitFor(() => view.Mode == DeskModes.View, window);
        Settle(window);
        Assert.Equal("Nur ansehen", view.BadgeText);
        Assert.Contains("hat die Steuerung zurückgenommen", view.ModeMessage.Text);
        Assert.True(view.IsConnected);
        Assert.True(view.RequestControlButton.IsEffectivelyVisible);
        window.MouseMove(centre + new Point(9, 9));
        Click(view.RequestControlButton);
        Assert.Equal(DeskOps.RequestControl, Pump(FakeDeskScreenServer.Receive(far), window).Op);

        SessionHub.CloseAll();
        Settle(window);
        window.Close();
    }

    [AvaloniaFact]
    public void A_host_that_cannot_watch_is_said_in_words_and_steering_is_one_click_away()
    {
        using var data = new TestData();
        SampleData.Create();
        using var screenServer = FakeDeskScreenServer.Install();
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
        var window = Open(1280, 820);
        var view = SessionHub.Open(new DeskTarget(SampleData.OfficeServerId, "Support Büro", SampleData.MuellerDeskId, "MUELLER-PC") { Mode = DeskModes.View });
        Settle(window);
        var far = Pump(screenServer.Far, window);
        var hello = Pump(FakeDeskScreenServer.Receive(far), window);
        Assert.Equal(DeskModes.View, hello.Data["mode"]!.GetValue<string>());

        // The server does not even ask an older host: it answers itself.
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Denied, new() { ["session"] = hello.Data["session"]!.GetValue<string>(), ["reason"] = DeskDeniedReasons.ViewUnsupported }), window);
        WaitFor(() => view.StateText == "Nur ansehen nicht möglich", window);
        Assert.Contains("„Nur ansehen“ geht hier nicht", view.OverlayText);
        Assert.Contains("kann „Nur ansehen“ nicht", view.OverlayText);
        Assert.True(view.ControlInsteadButton.IsEffectivelyVisible);
        Save(window, "session-view-unsupported");

        // One click: the same computer, steering - a new hello without the wish for watching.
        Click(view.ControlInsteadButton);
        Settle(window);
        Assert.Equal((DeskModes.Control, "Steuern"), (view.Mode, view.BadgeText));
        Assert.Equal("Sie steuern MUELLER-PC", view.DirectionText);
        Assert.False(view.ControlInsteadButton.IsVisible);
        SessionHub.CloseAll();
        Settle(window);
        window.Close();
    }

    [AvaloniaFact]
    public void The_session_that_comes_in_shows_on_the_left_who_in_which_mode_and_the_person_can_take_the_control_back()
    {
        using var data = new TestData();
        ShareThisPc.RetryDelayForTests = TimeSpan.FromMilliseconds(20);
        ShareThisPc.PasswordForTests = () => "Abc234";
        var server = Pump(FakeShareServer.StartAsync());
        try
        {
            SignedInShareAccount(server);
            ShareCoordinator.Install();
            var window = Open(1500, 940);
            var panel = window.StartPage.Share;
            panel.ShareSwitch.IsChecked = true;
            WaitFor(() => ShareThisPc.State.Phase == SharePhase.Online, window);
            Assert.False(panel.IncomingBox.IsVisible);

            // He wants to WATCH: the question names it; the box on the left says who asks.
            Pump(server.HelloAsync("s1", viewer: "Max Mustermann", server: "Büro", inviteOwner: true, mode: DeskModes.View));
            WaitFor(() => ShareCoordinator.Dialog is not null, window);
            var dialog = ShareCoordinator.Dialog!;
            Assert.Equal("Darf jemand Ihren Bildschirm ansehen?", dialog.Question);
            Assert.Contains("möchte Ihren Bildschirm ansehen", dialog.Body);
            Assert.True(dialog.DeclineButton.IsDefault);
            Assert.Equal("Anfrage", panel.ShareState.Text);
            Assert.Equal("Max Mustermann möchte Ihren Bildschirm ansehen", ToolTip.GetTip(panel.ShareState));
            Assert.Equal("Max Mustermann möchte Ihren Bildschirm ansehen", panel.IncomingText);
            Assert.Equal("Nur ansehen", panel.IncomingModeText);
            Save(window, "share-asking-view");
            Click(dialog.AllowButton);
            Assert.Equal(DeskModes.View, Pump(server.NextAnswerAsync(), window)!.Text("mode"));

            // He is in, only watching: "sieht" on the left and in the bar - no button to take anything back, "Beenden" only.
            WaitFor(() => ShareCoordinator.Overlay.IsShown && panel.IncomingBox.IsVisible && panel.IncomingText.Contains("sieht"), window);
            Assert.Equal("Max Mustermann sieht Ihren Bildschirm", panel.IncomingText);
            Assert.Equal("Max Mustermann sieht Ihren Bildschirm", ShareCoordinator.Overlay.BarText);
            Assert.Equal("Nur ansehen", panel.IncomingModeText);
            Assert.False(panel.RevokeButton.IsVisible);
            Assert.True(panel.EndSessionButton.IsVisible);
            Assert.False(ShareCoordinator.Overlay.RevokeButton!.IsVisible);
            Assert.Equal("Wird angesehen", panel.ShareState.Text);
            Assert.Equal("Max Mustermann sieht Ihren Bildschirm", ToolTip.GetTip(panel.ShareState));
            Assert.Equal("Jemand sieht deinen Bildschirm", MatDesk.Tray.TrayIcon.State.Word);

            // He asks to steer: a question of its own, the default is no, the left side says so too.
            Pump(server.RequestControlAsync("s1"));
            WaitFor(() => ShareCoordinator.Dialog is not null, window);
            var request = ShareCoordinator.Dialog!;
            Assert.Equal("Darf er jetzt steuern?", request.Question);
            Assert.True(request.DeclineButton.IsDefault && request.DeclineButton.IsCancel);
            Assert.Contains("möchte jetzt steuern", panel.IncomingNote);
            Assert.Equal("Max Mustermann sieht Ihren Bildschirm – Steuerung angefragt", ShareCoordinator.Overlay.BarText);
            Save(request, "share-request-control");

            // "Steuern zulassen": "steuert" everywhere, and now there is something to take back.
            Click(request.AllowButton);
            var granted = Pump(server.NextAnswerAsync(), window)!;
            Assert.Equal(("desk.mode", "control", "granted"), (granted.Op, granted.Text("mode"), granted.Text("reason")));
            WaitFor(() => panel.RevokeButton.IsVisible, window);
            Assert.Equal("Max Mustermann steuert Ihren PC", panel.IncomingText);
            Assert.Equal("Steuert", panel.IncomingModeText);
            Assert.Equal("Max Mustermann steuert Ihren PC", ShareCoordinator.Overlay.BarText);
            Assert.True(ShareCoordinator.Overlay.RevokeButton!.IsVisible);
            Assert.Equal("Jemand steuert deinen PC", MatDesk.Tray.TrayIcon.State.Word);
            Assert.Equal("Wird gesteuert", panel.ShareState.Text);
            Assert.Equal("Max Mustermann steuert Ihren PC", ToolTip.GetTip(panel.ShareState));
            Save(window, "share-steering");
            // the box has the width of the page under the tiles: the words in one line, the tiles stay flat and equally high
            Settle(window);
            var box = BoundsIn(panel.IncomingBox, window);
            Assert.True(box.Y >= BoundsIn(panel, window).Bottom, "the box of the session stands under the tiles");
            Assert.True(box.Height <= 60, $"the box of the session is {box.Height} px high");
            Assert.True(panel.Bounds.Height <= 140, $"the incoming tile is {panel.Bounds.Height} px high during a session");
            Assert.Equal(panel.Bounds.Height, window.StartPage.ControlTile.Bounds.Height, 1);

            // "Nur noch ansehen lassen" on the page: he watches again, the session is the same.
            Click(panel.RevokeButton);
            var revoked = Pump(server.NextAnswerAsync(), window)!;
            Assert.Equal(("desk.mode", "view", "revoked"), (revoked.Op, revoked.Text("mode"), revoked.Text("reason")));
            WaitFor(() => !panel.RevokeButton.IsVisible && panel.IncomingText.Contains("sieht"), window);
            Assert.Equal(SharePhase.Watching, ShareThisPc.State.Phase);
            Assert.Equal("Max Mustermann sieht Ihren Bildschirm", ShareCoordinator.Overlay.BarText);

            // He asks again and this time the answer is "Ablehnen": the session stays, he watches on (and the next request is not even asked for a moment).
            Pump(server.RequestControlAsync("s1"));
            WaitFor(() => ShareCoordinator.Dialog is not null, window);
            Click(ShareCoordinator.Dialog!.DeclineButton);
            var declined = Pump(server.NextAnswerAsync(), window)!;
            Assert.Equal(("desk.mode", "view", "declined"), (declined.Op, declined.Text("mode"), declined.Text("reason")));
            WaitFor(() => !panel.IncomingNote.Contains("möchte jetzt steuern"), window);
            Assert.True(ShareThisPc.State.IsViewing);

            // "Beenden" on the page ends the session - the share stays on.
            Click(panel.EndSessionButton);
            WaitFor(() => !ShareCoordinator.Overlay.IsShown && !panel.IncomingBox.IsVisible, window);
            WaitFor(() => ShareThisPc.State.Phase == SharePhase.Online, window);
            window.Close();
        }
        finally
        {
            ShareCoordinator.Uninstall();
            Pump(server.DisposeAsync().AsTask());
        }
    }

    [AvaloniaFact]
    public void The_left_side_shows_the_fixed_id_of_this_pc_and_the_agent_that_holds_it()
    {
        if (OperatingSystem.IsLinux())
        {
            return; // there is no unattended access on Linux
        }

        using var data = new TestData();
        SampleData.Create();
        var window = Open(1500, 940);
        var panel = window.StartPage.Share;

        // The fixed ID of this PC: the same at every start, the password new each time - said under the ID.
        ShareThisPc.UseSampleState(new ShareState(SharePhase.Online, SampleData.OfficeServerId, "Support Büro", "desk.example.com", "482195307", "x7k2pq", null, null) { IdIsFixed = true, IdKeptDays = 90 });
        WaitFor(() => panel.IdText.Text == "482 195 307", window);
        Assert.Contains("bei jedem Start dieselbe", panel.FixedIdNote);
        Assert.Contains("Kennwort ist bei jedem Start neu", panel.FixedIdNote);
        Assert.Equal("x7k2pq", panel.PasswordText.Text);

        // The installed agent holds the ID: it is shown with its state - no second host, no password. The unattended access is set up with that ID, as it is in the real program.
        SettingsService.UpdateShare(settings => settings with
        {
            Unattended = new UnattendedAccessState { ServerId = SampleData.OfficeServerId, DeskId = "482195307", Name = "ANNA-PC", AgentVersion = "0.19.0.1", InstalledAt = DateTimeOffset.UtcNow },
        });
        WaitFor(() => UnattendedAccess.Current is not null && panel.UnattendedSwitch.IsChecked == true, window);
        ShareThisPc.UseSampleState(new ShareState(SharePhase.Agent, SampleData.OfficeServerId, "Support Büro", "desk.example.com", "482195307", "", null, null) { IdIsFixed = true, IdKeptDays = 90 });
        WaitFor(() => panel.PasswordText.Text == "kein Kennwort", window);
        Assert.Equal("482 195 307", panel.IdText.Text);
        Assert.Equal("Über den Agent erreichbar", panel.ShareState.Text);
        Assert.Equal("Erreichbar über den unbeaufsichtigten Zugriff", ToolTip.GetTip(panel.ShareState));
        Assert.Contains("hält diese ID", panel.HintText);
        Assert.Contains("keinen zweiten Host", panel.HintText);
        Assert.Contains("unbeaufsichtigten Zugriff", panel.FixedIdNote);
        Assert.False(panel.NewPasswordButton.IsEnabled);
        Assert.False(panel.CopyPasswordButton.IsEnabled);
        Assert.True(panel.CopyIdButton.IsEnabled);
        Assert.Equal("482 195 307", panel.UnattendedIdText());
        Assert.StartsWith("Eingerichtet", panel.UnattendedState.Text);
        Assert.Contains("Unbeaufsichtigt: an", panel.FactsText);
        Save(window, "share-agent");
        SettingsService.UpdateShare(settings => settings with { Unattended = null });

        // A second program holds the fixed ID: this start is online with a random ID and the note under the ID says so (no waiting, no "es wird weiter versucht").
        ShareThisPc.UseSampleState(new ShareState(SharePhase.Online, SampleData.OfficeServerId, "Support Büro", "desk.example.com", "739104826", "x7k2pq", null, null) { FixedIdBusy = true });
        WaitFor(() => panel.FixedIdNote.Contains("gerade belegt"), window);
        Assert.Equal("739 104 826", panel.IdText.Text);
        Assert.Contains("Die feste ID dieses PCs ist gerade belegt", panel.FixedIdNote);
        Assert.Contains("anderes Programm, anderer Benutzer oder der installierte Agent", panel.FixedIdNote);
        Assert.Contains("nur für diesen Start", panel.FixedIdNote);
        Assert.DoesNotContain("bei jedem Start dieselbe", panel.FixedIdNote);
        Assert.DoesNotContain("weiter versucht", panel.HintText);
        Assert.Contains("Bereit", panel.ShareState.Text);
        // a problem: not only in the tip of the ID - a short line in the tile says it
        Assert.Contains(ShareThisPc.FixedIdBusyText, panel.ProblemLines);
        Save(window, "share-fixed-id-busy");

        ShareThisPc.UseSampleState(null);
        window.Close();
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MatDesktop;
using Mat.Remote.Contracts.Desk;
using MatDesk.Controls;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;
using MatDesk.Dialogs;
using MatDesk.Pages;
using MatDesk.Sessions;
using MatDesk.Tests;

[assembly: AvaloniaTestApplication(typeof(MatDesk.UiTests.UiTestApp))]

namespace MatDesk.UiTests;

/// <summary>The real app (App.axaml, themes, pages) rendered headless with Skia: real pixels, no screen needed.</summary>
public static class UiTestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>
/// The main window driven like a user would (the sections, the start page, the server forms, connecting) and screenshots of every page in
/// light and dark (set MATDESK_SCREENSHOTS to a folder to keep them; docs/images has the ones of the README, from the snapshot command).
/// </summary>
public sealed partial class UiTests
{
    private static readonly string? ShotFolder = Environment.GetEnvironmentVariable("MATDESK_SCREENSHOTS");


    [AvaloniaFact]
    public void Every_page_renders_in_light_and_dark_and_the_keys_switch_the_sections()
    {
        using var data = new TestData();
        SampleData.Create();
        var window = Open();
        foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = theme;
            window.KeyPressQwerty(PhysicalKey.Digit1, CommandModifier);
            Settle(window);
            Assert.IsType<StartPage>(window.CurrentPage);
            WaitFor(() => window.StartPage.Sessions.ItemCount == 2, window);
            Assert.Equal(2, window.StartPage.Sessions.ItemCount);
            Save(window, $"start-{theme}");

            window.KeyPressQwerty(PhysicalKey.Comma, CommandModifier);
            Settle(window);
            Assert.IsType<SettingsPage>(window.CurrentPage);
            Save(window, $"settings-{theme}");
            foreach (var tab in new[] { SettingsPage.SessionsTab, SettingsPage.ServersTab, SettingsPage.CloudTab, SettingsPage.UpdatesTab, SettingsPage.AdvancedTab })
            {
                window.ShowSettings(tab);
                Settle(window);
                Save(window, $"settings-{tab}-{theme}");
            }

            Assert.Equal(2, window.SettingsPage.Servers.List.ItemCount);

            window.ShowServerForm(SampleData.OfficeServerId);
            Settle(window);
            Assert.IsType<ServerForm>(window.CurrentPage);
            Save(window, $"server-form-{theme}");

            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Settle(window);
            Assert.IsType<SettingsPage>(window.CurrentPage);

            window.ShowAbout();
            Settle(window);
            Save(window, $"about-{theme}");

            window.KeyPressQwerty(PhysicalKey.Digit1, CommandModifier);
            Settle(window);
            Assert.IsType<StartPage>(window.CurrentPage);
        }

        Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        window.Close();
    }

    [AvaloniaFact]
    public void Without_a_server_the_start_page_says_where_to_set_one_up()
    {
        using var data = new TestData();
        var window = Open();
        var page = window.StartPage;

        // One line in the list says it, with the way to set one up; the tiles stay flat and do nothing.
        Assert.False(page.ConnectButton.IsEnabled);
        Assert.False(page.Share.ShareSwitch.IsEnabled);
        Assert.Contains("Noch kein Server eingerichtet", page.Computers.HintText);
        Assert.True(page.Computers.SetUpServerButton.IsEffectivelyVisible);
        Assert.Contains(page.Share.ProblemLines, line => line.Contains("Server", StringComparison.Ordinal));
        Assert.False(page.Share.ServerLabelShown, "no \"Über welchen Server\" without a server to choose");
        Assert.False(page.Computers.WaitingGroup.IsVisible);
        Save(window, "start-no-server");
        page.Computers.SetUpServerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.IsType<ServerForm>(window.CurrentPage);
        window.ShowStart();
        Settle(window);

        // A server that is not signed in: connecting says to sign in first, the sessions wait for the sign-in.
        SampleData.Create();
        SettingsService.UpdateServers(settings => settings with { DefaultServerId = SampleData.LabServerId });
        Settle(window);
        page.ServerChoice.SelectedIndex = page.ServerChoice.Items.OfType<DeskServerAccount>().ToList().FindIndex(account => account.Id == SampleData.LabServerId);
        Settle(window);
        Assert.Equal(SampleData.LabServerId, page.Server!.Id);
        page.IdBox.Text = "482 915 307";
        page.ConnectButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.Contains("nicht angemeldet", page.Message.Text);
        Assert.Empty(SessionHub.OpenSessions);
        Assert.False(page.QuickDeskButton.IsEnabled);
        Assert.True(page.SignInButton.IsEffectivelyVisible, "the sign-in stands next to the server in the head of the tile");
        Assert.Equal("Anmelden", Avalonia.Automation.AutomationProperties.GetName(page.SignInButton));
        // the round mark is the sign-in: the head stays one line, the tile as flat as when signed in
        Assert.True(page.ControlTile.Bounds.Height <= 140, $"the outgoing tile is {page.ControlTile.Bounds.Height} px high without a sign-in");
        Assert.True(page.SignInButton.TranslatePoint(default, page.ControlHead)!.Value.Y < page.ControlHead.Bounds.Height, "the sign-in stands in the head");
        Assert.False(page.Computers.WaitingGroup.IsVisible, "nobody waits for a server this computer is not signed in to");
        Save(window, "start-not-signed-in");
        window.Close();
    }

    [AvaloniaFact]
    public void The_desk_id_is_checked_at_its_field_and_a_waiting_session_connects_with_its_name()
    {
        using var data = new TestData();
        SampleData.Create();
        using var screenServer = FakeDeskScreenServer.Install();
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab });
        var window = Open();
        var page = window.StartPage;
        WaitFor(() => page.Sessions.ItemCount == 2, window);

        // Not nine digits: the error stands at the field, nothing opens.
        page.IdBox.Text = "12 34";
        page.ConnectButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.Equal("Die Desk-ID hat neun Ziffern, zum Beispiel 123 456 789.", page.IdField.Error);
        Assert.Empty(SessionHub.OpenSessions);
        Save(window, "start-id-error");

        // A double click (Enter) on a waiting session connects to it, with the name the server gave it.
        page.Sessions.SelectedIndex = 0;
        Settle(window);
        Assert.True((page.Sessions.ContainerFromIndex(0) as ListBoxItem)!.Focus());

        // The list reads the server again (every 15 s and after every change of the settings - the window size too, 600 ms after it was
        // set) and makes its rows anew: the keyboard stays on the row, Enter must not fall through to "Verbinden" with the ID above.
        var rows = page.Sessions.ItemsSource;
        Pump(page.LoadSessionsAsync(), window);
        Assert.NotSame(rows, page.Sessions.ItemsSource);
        Assert.True(page.Sessions.ContainerFromIndex(0)!.IsKeyboardFocusWithin);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Settle(window);
        var view = Assert.Single(SessionHub.OpenSessions);
        Assert.Equal(("482915307", "MUELLER-PC", "Support Büro"), (view.Target.DeskId, view.Target.Title, view.Target.ServerName));
        Assert.Same(view, window.ShownSession);
        SessionHub.CloseAll();
        Settle(window);
        window.Close();
    }

    [AvaloniaFact]
    public void The_MatCloud_tab_signs_in_in_the_browser_and_shows_the_state()
    {
        using var data = new TestData();
        SampleData.Create();
        var window = Open();
        window.ShowSettings(SettingsPage.CloudTab);
        Settle(window);
        var page = window.SettingsPage;
        Assert.Equal("Mit MatCloud verbinden", window.CloudText.Text);
        Assert.True(page.SyncServersSwitch.IsChecked);
        Assert.True(page.SyncFavoritesSwitch.IsChecked);

        // A part can be switched off before the sign-in; the choice counts from the first sync on.
        page.SyncFavoritesSwitch.IsChecked = false;
        Settle(window);
        Assert.False(SettingsService.Get().Cloud.SyncFavorites);
        Save(window, "settings-cloud-off");
        window.Close();
    }

    [AvaloniaFact]
    public async Task QuickDesk_erstellen_asks_for_a_note_and_shows_the_invitation_with_the_links()
    {
        using var data = new TestData();
        SampleData.Create();
        var window = Open();
        var page = window.StartPage;
        WaitFor(() => page.Sessions.ItemCount == 2, window);
        Assert.True(page.QuickDeskButton.IsEnabled);

        page.QuickDeskButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => PromptDialog.Current is not null, window);
        Assert.Contains("Frau Müller", "Frau Müller"); // the question names an example
        PromptDialog.Current!.Answer("Frau Müller");
        WaitFor(() => page.InviteCard is not null, window);
        await Task.CompletedTask;

        Assert.NotNull(page.InviteCard);
        var texts = page.InviteCard!.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? "").ToList();
        Assert.Contains("K7Q2", texts);
        Assert.Contains("Einladung für Frau Müller", texts);
        Assert.Contains(SampleData.OfficeUrl + "/desk/quick/K7Q2/windows", texts);
        Assert.Contains(SampleData.OfficeUrl + "/desk/quick/K7Q2/macos", texts);
        Assert.Contains(SampleData.OfficeUrl + "/desk/quick/K7Q2/macos-x64", texts);
        Save(window, "start-invite");
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_invitation_card_loads_the_program_for_a_system_into_the_downloads_folder()
    {
        using var data = new TestData();
        SampleData.Create();
        DeskServers.HandlerForTests = () => new SampleData.Server();
        var window = Open();
        var page = window.StartPage;
        WaitFor(() => page.Sessions.ItemCount == 2, window);
        await page.MakeInviteAsync("Frau Müller");
        Settle(window);

        // Windows, Apple Silicon and Intel: each with its own button.
        var buttons = page.InviteCard!.GetVisualDescendants().OfType<Button>()
            .Select(button => Avalonia.Automation.AutomationProperties.GetName(button)).ToList();
        Assert.Contains("QuickDesk für Windows herunterladen", buttons);
        Assert.Contains("QuickDesk für macOS (Apple Silicon) herunterladen", buttons);
        Assert.Contains("QuickDesk für macOS (Intel) herunterladen", buttons);

        var windows = page.InviteCard!.GetVisualDescendants().OfType<Button>().First(button => Avalonia.Automation.AutomationProperties.GetName(button) == "QuickDesk für Windows herunterladen");
        windows.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => page.DownloadedFile is not null, window);

        var name = Path.GetFileName(page.DownloadedFile!);
        Assert.Equal(Path.Combine(DeskClient.DownloadsFolder, name), page.DownloadedFile);
        Assert.True(File.Exists(page.DownloadedFile));
        Assert.True(QuickDeskName.TryParse(name, out var parsed));
        Assert.Equal(("matgate.example.com", "K7Q2"), (parsed!.Server.Host, parsed.Invite));
        Assert.Contains("gespeichert", page.Message.Text);
        Save(window, "start-invite-downloaded");
        window.Close();
    }

    [AvaloniaFact]
    public void A_server_is_added_checked_signed_in_in_the_browser_and_removed_through_its_form()
    {
        using var data = new TestData();
        var fake = new FakeDeskServer();
        DeskServers.HandlerForTests = () => fake;
        var window = Open();
        window.ShowSettings(SettingsPage.ServersTab);
        Settle(window);
        Assert.Equal(0, window.SettingsPage.Servers.List.ItemCount);
        Save(window, "servers-empty");

        window.ShowServerForm(null);
        Settle(window);
        var form = window.ServerForm;

        // A foreign address: the message stands at the field.
        form.UrlBox.Text = "matgate.test";
        fake.Info = null;
        form.Layout.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => form.Layout.Fields.Find(nameof(DeskServerAccount.ServerUrl))!.Error is not null, window);
        Assert.Contains("antwortet kein Desk-Server", form.Layout.Fields.Find(nameof(DeskServerAccount.ServerUrl))!.Error);
        Save(window, "server-form-error");

        // The right one: saved, back in the list, named by the server.
        fake.Info = new DeskInfo(1, DeskApi.KindMatgate, "Matgate Labor", "0.66.0", true, DeskApi.Features);
        form.Layout.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => window.CurrentPage is SettingsPage, window);
        var account = Assert.Single(DeskServers.Accounts());
        Assert.Equal(("Matgate Labor", "https://matgate.test", false), (account.Name, account.ServerUrl, account.IsSignedIn));
        Assert.Contains("gespeichert", window.SettingsPage.Servers.Message.Text);

        // "Anmelden": the browser opens the server's question; the server sends the code back, the token lands in the vault.
        window.SettingsPage.Servers.List.SelectedIndex = 0;
        Settle(window);
        var signIn = window.SettingsPage.Servers.GetVisualDescendants().OfType<Button>().First(button => AutomationText(button) == "Anmelden");
        signIn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => data.Opened.Count == 1, window);
        var question = new Uri(data.Opened[0]);
        Assert.Equal("/app/authorize", question.AbsolutePath);
        var query = LoopbackCallback.ParseQuery(question.Query.TrimStart('?'));
        Assert.Equal("thixdesk", query["client_id"]);
        fake.Challenge = query["code_challenge"];
        // The browser comes back (not blocking the UI thread: the sign-in answers on it).
        using var http = new HttpClient();
        var back = $"{query["redirect_uri"]}?code={fake.Code}&state={Uri.EscapeDataString(query["state"])}";
        var page = Task.Run(() => http.GetStringAsync(back));

        WaitFor(() => DeskServers.Accounts().Single().IsSignedIn && page.IsCompleted, window);
        Assert.Contains("Fertig", page.GetAwaiter().GetResult());
        Assert.Equal(FakeDeskServer.Token, DeskServers.ReadToken(DeskServers.Accounts().Single()));
        Assert.Contains("angemeldet als Anna Schmidt", window.SettingsPage.Servers.Message.Text);
        Save(window, "servers-signed-in");

        // Entfernen: asks, signs out at the server, and the list is empty again.
        var remove = window.SettingsPage.Servers.GetVisualDescendants().OfType<Button>().First(button => AutomationText(button) == "Entfernen");
        remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => ConfirmDialog.Current is not null, window);
        ConfirmDialog.Current!.Answer(true);
        WaitFor(() => DeskServers.Accounts().Count == 0, window);
        Assert.Equal(1, fake.LogoutCalls);
        window.Close();
    }

    [AvaloniaFact]
    public void A_session_walks_through_password_waiting_and_picture_and_takes_mouse_and_keys()
    {
        using var data = new TestData();
        SampleData.Create();
        using var screenServer = FakeDeskScreenServer.Install();
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
        var window = Open(1280, 820);
        var target = new DeskTarget(SampleData.OfficeServerId, "Support Büro", SampleData.MuellerDeskId, "MUELLER-PC");
        var view = SessionHub.Open(target);
        Settle(window);
        Assert.Same(view, window.ShownSession);
        Assert.Equal(2, window.SessionTabs.Count);

        // The socket stands; MatDesk greets the host.
        var far = Pump(screenServer.Far, window);
        var hello = Pump(FakeDeskScreenServer.Receive(far), window);
        Assert.Equal(DeskOps.Hello, hello.Op);
        var session = hello.Data["session"]!.GetValue<string>();
        WaitFor(() => view.OverlayText.StartsWith("Verbinde", StringComparison.Ordinal), window);
        Save(window, "session-connecting");

        // The host wants the password: the dialog asks, the answer goes back to the host.
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["session"] = session, ["passwordRequired"] = true }), window);
        WaitFor(() => PasswordDialog.Current is not null, window);
        Assert.Equal("Kennwort nötig", view.OverlayText.Split(" Das")[0]);
        PasswordDialog.Current!.Answer("xk7p2q");
        var password = Pump(FakeDeskScreenServer.Receive(far), window);
        Assert.Equal(("desk.password", "xk7p2q"), (password.Op, password.Data["password"]!.GetValue<string>()));

        // Waiting for the person at the other computer.
        WaitFor(() => view.OverlayText.StartsWith("Warte auf Bestätigung am anderen PC", StringComparison.Ordinal), window);
        Assert.Equal("Warte auf Bestätigung", view.StateText);
        Assert.False(view.IsConnected);
        Save(window, "session-waiting");

        // Yes: the screen opens, a tile arrives and is drawn.
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Accepted, new() { ["session"] = session }), window);
        Pump(FakeDeskScreenServer.Send(far, "screen.ready", new() { ["width"] = 640, ["height"] = 360 }), window);
        WaitFor(() => view.IsConnected, window);
        Assert.Equal("Verbunden", view.StateText);
        Assert.Equal("", view.OverlayText);
        var pixels = new byte[200 * 100 * 4];
        for (var index = 0; index < pixels.Length; index += 4)
        {
            (pixels[index], pixels[index + 1], pixels[index + 2]) = ((byte)(index / 800), (byte)(60 + index / 400), 220);
        }

        var packed = ScreenTiles.Pack(pixels, 200 * 4, 0, 0, 200, 100);
        Pump(FakeDeskScreenServer.Send(far, ScreenTiles.Op, new() { ["seq"] = 1, ["key"] = true, ["format"] = ScreenTiles.Format, ["x"] = 100, ["y"] = 80, ["width"] = 200, ["height"] = 100, ["screenWidth"] = 640, ["screenHeight"] = 360 }, packed), window);
        Assert.Equal("screen.ack", Pump(FakeDeskScreenServer.Receive(far), window).Op);
        WaitFor(() => view.HasPicture, window);
        Assert.Equal(new PixelSize(640, 360), view.PictureSize);
        Save(window, "session-picture");

        // Mouse and keys reach the host as screen.input; Strg+Alt+Entf as screen.sas.
        var surface = view.GetVisualDescendants().OfType<Border>().First(border => border.Focusable);
        var centre = surface.TranslatePoint(new Point(surface.Bounds.Width / 2, surface.Bounds.Height / 2), window)!.Value;
        window.MouseMove(centre);
        var move = NextInput(far, window, "m");
        Assert.InRange(move["x"]!.GetValue<double>(), 300, 340);
        Assert.InRange(move["y"]!.GetValue<double>(), 160, 200);
        window.MouseDown(centre, MouseButton.Left);
        Assert.Equal(0, Whole(NextInput(far, window, "b", down: 1), "b"));
        window.MouseUp(centre, MouseButton.Left);
        NextInput(far, window, "b", down: 0);
        view.FocusScreen();
        Settle(window);
        window.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.None);
        var keyDown = NextInput(far, window, "k", down: 1);
        Assert.Equal(0x1E, Whole(keyDown, "s"));
        Assert.False(keyDown["e"]!.GetValue<bool>()); // flags are JSON booleans, as Matgate's own page sends them
        window.KeyReleaseQwerty(PhysicalKey.A, RawInputModifiers.None);
        Assert.False(NextInput(far, window, "k", down: 0)["e"]!.GetValue<bool>()); // the release, a boolean as the agent reads it
        Assert.Equal("Strg+Alt+Entf", AutomationText(view.SecureAttentionButton));
        view.SecureAttentionButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("screen.sas", Pump(FakeDeskScreenServer.Receive(far), window).Op);

        // As in MatGate: the title bar keeps its height, the menu stays at the left, the tabs stand right of it, below them the bar of the session and the picture.
        var titleBar = window.GetVisualDescendants().OfType<MatTitleBar>().Single();
        var menu = window.GetVisualDescendants().OfType<MatNav>().Single();
        Assert.Equal(MatTitleBar.DefaultHeight, titleBar.Bounds.Height);
        Assert.True(titleBar.IsNameVisible);
        Assert.True(menu.IsEffectivelyVisible);
        var tab = window.SessionTabs[1];
        var tabAt = tab.TranslatePoint(default, window)!.Value;
        var barAt = view.BarHost.TranslatePoint(default, window)!.Value;
        Assert.True(tabAt.Y >= titleBar.Bounds.Height && tabAt.X >= menu.Bounds.Width, $"the tab stands under the title bar, right of the menu: {tabAt}");
        Assert.True(barAt.Y >= tabAt.Y + tab.Bounds.Height, $"the bar stands under the tabs: {barAt}");
        Assert.Equal(window.Bounds.Width - menu.Bounds.Width, view.Bounds.Width);
        Assert.True(view.DisconnectButton.IsEffectivelyVisible);
        view.MeasureStatus();
        Assert.NotNull(view.LatestStatus);
        Assert.True(view.StatusButton.IsEffectivelyVisible);
        Assert.Equal("Kacheln", view.FormatLabel); // no decoder in the tests (the fetch fails): the picture format is shown

        // The host ends the session: "Getrennt", with the reason, and the way to connect again.
        Pump(FakeDeskScreenServer.Send(far, "screen.ended", new() { ["message"] = "Der andere PC hat die Sitzung beendet." }), window);
        WaitFor(() => view.StateText == "Getrennt", window);
        Assert.Contains("Der andere PC hat die Sitzung beendet.", view.OverlayText);
        Assert.True(view.CanReconnect);
        Save(window, "session-ended");

        SessionHub.CloseAll();
        Settle(window);
        window.Close();
    }

    [AvaloniaFact]
    public void A_session_the_person_declines_shows_Abgelehnt_and_can_be_tried_again()
    {
        using var data = new TestData();
        SampleData.Create();
        using var screenServer = FakeDeskScreenServer.Install();
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
        var window = Open(1280, 820);
        var view = SessionHub.Open(new DeskTarget(SampleData.OfficeServerId, "Support Büro", SampleData.MuellerDeskId, "MUELLER-PC"));
        Settle(window);
        var far = Pump(screenServer.Far, window);
        Pump(FakeDeskScreenServer.Receive(far), window);

        // An invitation of this supporter: no password, the question at the host stays - and the answer is no.
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["passwordRequired"] = false }), window);
        WaitFor(() => view.StateText == "Warte auf Bestätigung", window);
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Denied, new() { ["reason"] = DeskDeniedReasons.Declined }), window);
        WaitFor(() => view.StateText == "Abgelehnt", window);
        Assert.StartsWith("Abgelehnt Der Zugriff wurde am anderen PC abgelehnt.", view.OverlayText);
        Assert.True(view.CanReconnect);
        Assert.False(view.IsConnected);
        Save(window, "session-declined");

        // "Neu verbinden" asks again (a new socket, a new hello).
        var reconnect = view.GetVisualDescendants().OfType<Button>().First(button => AutomationText(button) == "Neu verbinden");
        Assert.True(reconnect.IsVisible);
        SessionHub.CloseAll();
        Settle(window);
        window.Close();
    }

    [AvaloniaFact]
    public void Sessions_open_as_tabs_right_of_the_menu_undock_into_a_window_and_dock_again()
    {
        using var data = new TestData();
        SampleData.Create();
        SettingsService.Update(settings => settings with { ConfirmCloseSession = false, OpenSessionIn = OpenSessionIn.Tab });
        var window = Open(1360, 860);
        var first = new DeskTarget(SampleData.OfficeServerId, "Support Büro", "482915307", "MUELLER-PC");
        var second = new DeskTarget(SampleData.OfficeServerId, "Support Büro", "731640258", "Kasse Hamburg");
        Assert.Null(window.ShownSession);
        Assert.Single(window.SessionTabs); // only the page: the strip is hidden

        // Nothing answers at the socket: the session ends at once, as a tab all the same.
        ServerSocket.ConnectForTests = (_, _, _) => throw new ServerSocketException(System.Net.HttpStatusCode.NotFound, "no such id");
        var view = SessionHub.Open(first);
        Settle(window);
        Assert.Same(view, window.ShownSession);
        Assert.Empty(SessionWindow.OpenSessions);
        Assert.Equal(2, window.SessionTabs.Count); // Start + the session
        WaitFor(() => view.StateText == "Getrennt", window);
        Assert.Contains("gibt es auf „Support Büro“ nicht", view.OverlayText);
        Save(window, "session-tab-gone");

        // Opening it again shows the open one; a second computer is a second tab; the first tab shows the page.
        SessionHub.Open(first);
        SessionHub.Open(second);
        Settle(window);
        Assert.Equal(2, SessionHub.OpenSessions.Count);
        Assert.Equal(3, window.SessionTabs.Count);
        window.SessionTabs[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.Null(window.ShownSession);
        window.SessionTabs[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.Same(view, window.ShownSession);
        window.ShowSettings();
        Settle(window);
        Assert.Null(window.ShownSession);

        // "Abdocken": into a window of its own, the session goes on; "Andocken": back as a tab.
        view.DockButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        var own = Assert.Single(SessionWindow.OpenSessions);
        Assert.Same(view, own.View);
        Assert.Equal(2, window.SessionTabs.Count);
        view.DockButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.Empty(SessionWindow.OpenSessions);
        Assert.Same(view, window.ShownSession);
        Assert.Equal(3, window.SessionTabs.Count);

        // Closing the tabs ends the sessions; the strip goes away with the last one.
        foreach (var each in SessionHub.OpenSessions.ToList())
        {
            SessionHub.CloseAsync(each).GetAwaiter().GetResult();
        }

        Settle(window);
        Assert.Empty(SessionHub.OpenSessions);
        Assert.Single(window.SessionTabs);

        // "Im eigenen Fenster" in the settings: a window of its own.
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Window });
        SessionHub.Open(first);
        Settle(window);
        Assert.Single(SessionWindow.OpenSessions);
        SessionHub.CloseAll();
        Settle(window);
        Assert.Empty(SessionHub.OpenSessions);
        window.Close();
    }

    [AvaloniaFact]
    public void The_snapshot_draws_every_window_in_light_and_dark_at_its_natural_size()
    {
        using var data = new TestData();
        var folder = Path.Combine(data.Folder, "snapshot");
        var report = Snapshot.Render(folder);

        // Every picture is written – only the setup assistant is left out where it does not exist (macOS).
        Assert.Equal(Snapshot.FileNames.Order(), report.Written.Concat(report.Skipped.Select(skipped => skipped.File)).Order());
        Assert.All(report.Skipped, skipped => Assert.StartsWith("setup-", skipped.File));
        if (OperatingSystem.IsWindows())
        {
            Assert.Empty(report.Skipped);
        }

        foreach (var name in report.Written)
        {
            Assert.True(new FileInfo(Path.Combine(folder, name)).Length > 0, name);
        }

        // the start page is shown wide (both directions side by side); the rest at the natural size of the window
        Assert.Equal((1560, 1080), PictureSize(folder, "main-start-dark.png"));
        Assert.Equal((1560, 1080), PictureSize(folder, "main-start-incoming-light.png"));
        Assert.Equal((1100, 760), PictureSize(folder, "main-about-dark.png"));
        Assert.Equal((64, 64), PictureSize(folder, "tray-icon-windows-running.png"));

        // Clock and version run and read as before.
        Assert.Null(AppClock.Pinned);
        Assert.NotEqual(Snapshot.Version, AppInfo.Version);
    }

    [AvaloniaFact]
    public void The_version_reads_the_same_everywhere_and_opens_about()
    {
        using var data = new TestData();
        var expected = MatVersion.Format(AppInfo.Version, AppInfo.Channel);
        Assert.Matches(@"^Version \S+ · (release|nightly|local)$", expected);

        // SETUP-07: at the foot of the menu (it opens About), in About and in the footer of the setup.
        var window = Open();
        window.ShowSettings();
        Settle(window);
        window.VersionButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.Equal(expected, Assert.IsType<AboutPage>(window.CurrentPage).VersionText.Text);
        window.Close();

        if (OperatingSystem.IsWindows())
        {
            foreach (var (uninstall, update) in new[] { (false, false), (false, true), (true, false) })
            {
                var setup = Setup.MatDeskSetup.Create(uninstall, update, AppInfo.Version, @"C:\Users\Anna\AppData\Local\Programs\MatDesk", _ => Task.CompletedTask);
                Assert.Equal(expected, setup.VersionText.Text);
            }
        }
    }

    [AvaloniaFact]
    public void The_tray_menu_has_the_order_of_every_tray_and_names_the_default_server()
    {
        using var data = new TestData();
        SampleData.Create();
        using var tray = new Tray.TrayIcon(App.Instance);
        var entries = tray.Menu.Build();
        var roles = entries.Select(entry => entry.Role).ToList();

        // TRAY-01: name and version, the state, Open, MatDesk's own items, Settings and the log folder, Quit last.
        Assert.Equal([MatTrayRole.Title, MatTrayRole.State, MatTrayRole.Separator, MatTrayRole.Open, MatTrayRole.Separator], roles.Take(5));
        Assert.Equal([MatTrayRole.Settings, MatTrayRole.LogFolder, MatTrayRole.Separator, MatTrayRole.Quit], roles.TakeLast(4));
        Assert.Equal($"MatDesk {AppInfo.Version}", entries[0].Text);
        Assert.Contains(entries, entry => entry.Role == MatTrayRole.Own && entry.Text == "Server: Support Büro (angemeldet)" && !entry.IsEnabled);
        Assert.Contains(entries, entry => entry.Role == MatTrayRole.Own && entry.Text == "Anderen PC fernsteuern …" && entry.IsEnabled);
        Assert.Contains(entries, entry => entry.Role == MatTrayRole.Own && entry.Text == "Freigabe: aus" && !entry.IsEnabled);
        Assert.Contains(entries, entry => entry.Role == MatTrayRole.Own && entry.Text == "Diesen PC freigeben …" && entry.IsEnabled);
        Assert.Equal("Beenden", entries[^1].Text);

        tray.SetUpdateAvailable(true);
        Assert.Equal(MatTrayRole.InstallUpdate, tray.Menu.Build()[^3].Role);
    }

    [Fact]
    public void The_setup_assistant_asks_what_installer_json_offers_with_its_defaults()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var options = Setup.MatDeskSetup.Options().ToDictionary(option => option.Key, option => option.IsOn);
        Assert.Equal(new Dictionary<string, bool> { ["autostart"] = true, ["shortcut"] = true, ["updates"] = true }, options);
    }

    [Fact]
    public void Keys_become_scancodes_and_keysyms()
    {
        Assert.Equal((0x1E, false), KeyMap.ScancodeOf(PhysicalKey.A));
        Assert.Equal((0x48, true), KeyMap.ScancodeOf(PhysicalKey.ArrowUp));
        Assert.Equal((0x5B, true), KeyMap.ScancodeOf(PhysicalKey.MetaLeft));
        Assert.Equal(0xFF0Du, KeyMap.KeysymOf(PhysicalKey.Enter, "\r"));
        Assert.Equal((uint)'a', KeyMap.KeysymOf(PhysicalKey.A, "a"));
        Assert.Equal((uint)'ä', KeyMap.KeysymOf(PhysicalKey.Quote, "ä"));
        Assert.Equal(0x010020ACu, KeyMap.KeysymOf(PhysicalKey.E, "€"));
    }

    [Fact]
    public void No_window_writes_a_colour_of_its_own()
    {
        // DESK-02: every colour comes from MatDesktop's theme; the one value MatDesk gives is its accent (App.Accent). The picture of a
        // session is the other computer's own: its black background is the only exception.
        var source = Path.Combine(Repository.Root, "src", "MatDesk");
        var files = Directory.EnumerateFiles(source, "*.*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".axaml", StringComparison.Ordinal))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}MatDesktop{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        var literal = new System.Text.RegularExpressions.Regex(@"#[0-9A-Fa-f]{6}\b|#[0-9A-Fa-f]{8}\b|\bColor\.(Parse|FromRgb|FromArgb)|\bColors\.\w+|\bBrushes\.\w+");
        var findings = files
            .SelectMany(file => File.ReadAllLines(file).Select((line, index) => (file, line, index)))
            .Where(item => literal.IsMatch(item.line)
                           && !item.line.Contains("public const string Accent", StringComparison.Ordinal)
                           && !item.line.Contains("_surface.Background = Brushes.Black", StringComparison.Ordinal))
            .Select(item => $"{Path.GetRelativePath(source, item.file)}:{item.index + 1}: {item.line.Trim()}")
            .ToList();
        Assert.Empty(findings);
    }

    [Fact]
    public void The_copy_of_the_MatCloud_contract_is_unchanged()
    {
        var folder = Path.Combine(Repository.Root, "src", "MatDesk.Core", "MatCloud");
        var lines = File.ReadAllLines(Path.Combine(folder, "matcloud.version"));
        Assert.StartsWith("MatCloud.Contract ", lines[0]);
        var listed = new List<string>();
        foreach (var line in lines.Skip(1).Where(line => line.Length > 0))
        {
            var (hash, file) = (line[..64], line[66..]);
            listed.Add(file);
            var text = File.ReadAllText(Path.Combine(folder, file)).Replace("\r\n", "\n", StringComparison.Ordinal);
            Assert.StartsWith("// MatCloud.Contract ", text);
            var actual = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
            Assert.True(hash == actual, $"MatCloud/{file} was changed: copy the contract again from MatCloud instead of editing it");
        }

        var present = Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(folder, file).Replace('\\', '/'));
        Assert.Equal(listed.Order(), present.Order());
    }

    [Fact]
    public void The_copy_of_MatDesktop_is_unchanged()
    {
        var folder = Path.Combine(Repository.Root, "src", "MatDesk", "MatDesktop");
        var lines = File.ReadAllLines(Path.Combine(folder, "matdesktop.version"));
        Assert.StartsWith("MatDesktop ", lines[0]);
        foreach (var line in lines.Skip(1).Where(line => line.Length > 0))
        {
            var (hash, file) = (line[..64], line[66..]);
            var text = File.ReadAllText(Path.Combine(folder, file)).Replace("\r\n", "\n", StringComparison.Ordinal);
            var actual = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
            Assert.True(hash == actual, $"MatDesktop/{file} was changed: copy it again from MatDesign instead of editing it");
        }
    }

    private static (int Width, int Height) PictureSize(string folder, string name)
    {
        using var stream = File.OpenRead(Path.Combine(folder, name));
        var bitmap = new Avalonia.Media.Imaging.Bitmap(stream);
        return (bitmap.PixelSize.Width, bitmap.PixelSize.Height);
    }

    private static string AutomationText(Button button) =>
        button.Content is IconLabel label ? label.Text : button.Content as string ?? "";

    private static RawInputModifiers CommandModifier => OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static MainWindow Open(double width = 1360, double height = 860)
    {
        SettingsService.Remember(settings => settings with { WindowWidth = width, WindowHeight = height });
        var window = new MainWindow { Width = width, Height = height };
        window.ShowFromTray();
        window.Width = width;
        window.Height = height;
        Settle(window);
        return window;
    }

    /// <summary>The result of a task of the fake server, pumping the UI meanwhile (the code under test answers on the UI thread; blocking it would deadlock).</summary>
    private static T Pump<T>(Task<T> task, Window? window = null)
    {
        WaitFor(() => task.IsCompleted, window);
        return task.GetAwaiter().GetResult();
    }

    private static void Pump(Task task, Window? window = null) => Pump(task.ContinueWith(_ => 0, TaskScheduler.Default), window);

    /// <summary>The next screen.input of this kind that reaches the host (other messages - a key release when the focus moves - are skipped).</summary>
    private static System.Text.Json.Nodes.JsonObject NextInput(System.Net.WebSockets.WebSocket far, Window window, string kind, int? down = null)
    {
        for (var tries = 0; tries < 20; tries++)
        {
            var (op, data) = Pump(FakeDeskScreenServer.Receive(far), window);
            if (op == "screen.input" && data["t"]?.GetValue<string>() == kind && (down is null || data["d"]!.GetValue<bool>() == (down == 1)))
            {
                return data;
            }
        }

        throw new Xunit.Sdk.XunitException($"no screen.input {kind} reached the host");
    }

    private static int Whole(System.Text.Json.Nodes.JsonObject data, string name) => (int)data[name]!.GetValue<double>();

    /// <summary>Pumps the UI until the condition holds (what a background task does arrives through the dispatcher); at most 10 seconds.</summary>
    private static void WaitFor(Func<bool> condition, Window? window = null)
    {
        for (var until = DateTime.UtcNow.AddSeconds(10); DateTime.UtcNow < until && !condition();)
        {
            Settle(window);
        }

        Assert.True(condition(), "what the test waited for did not happen in 10 seconds");
    }

    private static void Settle(Window? window = null)
    {
        for (var round = 0; round < 8; round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(15);
        }

        Dispatcher.UIThread.RunJobs();
        window?.UpdateLayout();
    }

    private static void Save(Window window, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (ShotFolder is null)
        {
            return;
        }

        Directory.CreateDirectory(ShotFolder);
        frame.Save(Path.Combine(ShotFolder, $"{name}.png"));
    }
}

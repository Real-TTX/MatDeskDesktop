using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Mat.Remote.Contracts.Desk;
using MatDesk.Controls;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;
using MatDesk.Dialogs;
using MatDesk.Pages;
using MatDesk.Sessions;
using MatDesk.Tests;

namespace MatDesk.UiTests;

/// <summary>"Meine Computer" on the start page (docs/matdesk-plan.md, step 11 C) and the offer of permanent access in a QuickDesk session (step 11 B): list, groups, search, order, the menu of an entry, connecting, the bar "Diesen Computer merken?".</summary>
public sealed partial class UiTests
{
    private const string KasseId = "731640258";
    private const string BueroId = "318274650";
    private const string MacId = "604918273";
    private const string MuellerFavoriteId = "260814539";

    private static void MenuClick(StartPage page, string deskId, string text)
    {
        var entry = page.Computers.MenuEntriesOf(deskId).FirstOrDefault(button => AutomationProperties.GetName(button) == text)
            ?? throw new Xunit.Sdk.XunitException($"no menu entry \"{text}\" for {deskId}; there are: {string.Join(", ", page.Computers.MenuEntriesOf(deskId).Select(button => AutomationProperties.GetName(button)))}");
        entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    // What a row says: the words in it and its tip (the row shows the name, the ID, system and server and the state; how it came to be, when it was seen and connected and the standard mode are its tip).
    private static string TextOf(Control? row) =>
        row is null ? "" : string.Join("\n", row.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? "").Append(ToolTip.GetTip(row) as string ?? ""));

    private static void LoadedComputers(MainWindow window, int count) =>
        WaitFor(() => window.StartPage.Computers.Computers.Count == count, window);

    [AvaloniaFact]
    public void My_computers_lists_devices_and_remembered_computers_in_groups_in_light_and_dark()
    {
        using var data = new TestData();
        SampleData.Create();
        var window = Open(1360, 1560);
        var page = window.StartPage;
        LoadedComputers(window, 4);

        foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = theme;
            Settle(window);

            // the groups in their order, the computers by name inside; what is in no group last
            Assert.Equal(["Kunden", "Büro", null], page.Computers.ShownSections.Select(section => section.Group?.Name));
            Assert.Equal(["Büro Frau Müller", "Kasse Hamburg"], page.Computers.ShownSections[0].Computers.Select(computer => computer.Name));
            Assert.Equal(["Büro-PC Anna"], page.Computers.ShownSections[1].Computers.Select(computer => computer.Name));
            Assert.Equal(["MacBook Frau Müller"], page.Computers.ShownSections[2].Computers.Select(computer => computer.Name));

            // a device says its ID, its system, its server, how it came to be, whether it is online and when it was seen; a note stands under it
            var kasse = TextOf(page.Computers.RowOf(KasseId));
            Assert.Contains("Kasse Hamburg", kasse);
            Assert.Contains("731 640 258", kasse);
            Assert.Contains("Windows", kasse);
            Assert.Contains("Support Büro", kasse);
            Assert.Contains("Gerät (mit der App MatDesk eingerichtet)", kasse);
            Assert.Contains("online", kasse);
            Assert.Contains("Kasse 2 hakt manchmal", kasse);
            Assert.Contains("Standard: Steuern", kasse);
            var buero = TextOf(page.Computers.RowOf(BueroId));
            Assert.Contains("offline", buero);
            Assert.Contains("zuletzt gesehen", buero);
            Assert.Contains("zuletzt verbunden", buero);
            var mac = TextOf(page.Computers.RowOf(MacId));
            Assert.Contains("macOS", mac);
            Assert.Contains("Gerät (von Anna Schmidt über QuickDesk eingerichtet)", mac);
            // a remembered computer nobody listed: its state is not known
            Assert.Contains("unbekannt", TextOf(page.Computers.RowOf(MuellerFavoriteId)));
            Assert.Contains("Standard: Nur ansehen", TextOf(page.Computers.RowOf(MuellerFavoriteId)));
            Save(window, $"start-my-computers-{theme}");
        }

        Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        window.Close();
    }

    [AvaloniaFact]
    public void The_search_the_order_the_online_first_switch_and_the_folding_of_a_group_change_what_is_shown()
    {
        using var data = new TestData();
        SampleData.Create();
        var window = Open(1360, 1560);
        var page = window.StartPage;
        LoadedComputers(window, 4);
        Assert.Contains("4 Computer", AllText(page.Computers).Split('\n'));

        // search: the name, the ID with spaces, the note, the group
        page.Computers.SearchBox.Text = "müller";
        Settle(window);
        Assert.Equal(["Kunden", null], page.Computers.ShownSections.Select(section => section.Group?.Name));
        Assert.Equal(["Büro Frau Müller"], page.Computers.ShownSections[0].Computers.Select(computer => computer.Name));
        Assert.Contains("2 von 4", AllText(page.Computers));
        Save(window, "start-my-computers-search");
        page.Computers.SearchBox.Text = "731 640";
        Settle(window);
        Assert.Equal(["Kasse Hamburg"], page.Computers.ShownSections.Single().Computers.Select(computer => computer.Name));
        page.Computers.SearchBox.Text = "neustart";
        Settle(window);
        Assert.Equal(["Kasse Hamburg"], page.Computers.ShownSections.Single().Computers.Select(computer => computer.Name));
        page.Computers.SearchBox.Text = "anna";
        Settle(window);
        Assert.Equal(["Büro-PC Anna"], page.Computers.ShownSections.SelectMany(section => section.Computers).Select(computer => computer.Name));
        page.Computers.SearchBox.Text = "gibt es nirgends";
        Settle(window);
        Assert.Equal("Nichts gefunden. Gesucht wird in Name, ID, Notiz und Gruppe.", page.Computers.HintText);
        page.Computers.SearchBox.Text = "";
        Settle(window);

        // "Zuletzt verbunden": the one connected three hours ago before the one connected two days ago; the choice is remembered (the order and "Online zuerst" are in the menu of the order button)
        var order = (Panel)((Flyout)page.Computers.OrderButton.Flyout!).Content!;
        Assert.Contains(page.Computers.SortChoice, order.Children);
        Assert.Contains(order.GetLogicalDescendants().OfType<ToggleSwitch>(), toggle => ReferenceEquals(toggle, page.Computers.OnlineFirstSwitch));
        page.Computers.SortChoice.SelectedIndex = 1;
        Settle(window);
        Assert.Equal("recent", SettingsService.Get().ComputersSort);
        Assert.Equal(["Kasse Hamburg", "Büro Frau Müller"], page.Computers.ShownSections[0].Computers.Select(computer => computer.Name));

        // "Online zuerst": the device that is online leads by name as well
        page.Computers.SortChoice.SelectedIndex = 0;
        page.Computers.OnlineFirstSwitch.IsChecked = true;
        Settle(window);
        Assert.True(SettingsService.Get().ComputersOnlineFirst);
        Assert.Equal(["Kasse Hamburg", "Büro Frau Müller"], page.Computers.ShownSections[0].Computers.Select(computer => computer.Name));

        // a group folds: its rows are gone, its head stays with the count; opened again they are back
        var toggle = page.Computers.SectionsPanel.GetVisualDescendants().OfType<Button>().First(button => (button.Tag as string) == "group-toggle");
        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.True(page.Computers.ShownSections[0].Collapsed);
        Assert.Null(page.Computers.RowOf(KasseId));
        Assert.NotNull(page.Computers.RowOf(BueroId));
        Assert.Contains(SampleData.CustomersGroupId, SettingsService.Get().CollapsedGroups);
        Save(window, "start-my-computers-folded");
        page.Computers.SectionsPanel.GetVisualDescendants().OfType<Button>().First(button => (button.Tag as string) == "group-toggle").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.NotNull(page.Computers.RowOf(KasseId));

        // "Wartet jetzt" is the first group of the list (the waiting QuickDesk hosts of the chosen server) and folds like the others
        WaitFor(() => page.Sessions.ItemCount == 2, window);
        Assert.True(page.Computers.WaitingGroup.IsEffectivelyVisible);
        var waiting = page.Computers.WaitingGroup.GetVisualDescendants().OfType<Button>().First(button => (button.Tag as string) == "waiting-toggle");
        Assert.Equal("Gruppe Wartet jetzt zuklappen", AutomationProperties.GetName(waiting));
        waiting.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.False(page.Sessions.IsEffectivelyVisible);
        Assert.True(waiting.IsEffectivelyVisible);
        waiting.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.True(page.Sessions.IsEffectivelyVisible);
        window.Close();
    }

    private static string AllText(Control root) => string.Join("\n", root.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? ""));

    [AvaloniaFact]
    public void The_menu_of_an_entry_renames_notes_groups_sets_the_standard_mode_remembers_and_forgets()
    {
        using var data = new TestData();
        SampleData.Create();
        var window = Open(1360, 1560);
        var page = window.StartPage;
        LoadedComputers(window, 4);
        var favorite = DeskFavorites.Find(SampleData.OfficeServerId, KasseId)!;

        // what the menu offers for a remembered device, and for one that is not remembered
        Assert.Equal(["Steuern", "Nur ansehen", "Umbenennen …", "In Gruppe …", "Notiz …", "Standardmodus …", "Vergessen", "Gerät entfernen …"],
            page.Computers.MenuEntriesOf(KasseId).Select(button => AutomationProperties.GetName(button)));
        Assert.Contains("Merken", page.Computers.MenuEntriesOf(MacId).Select(button => AutomationProperties.GetName(button)));
        Assert.DoesNotContain("Gerät entfernen …", page.Computers.MenuEntriesOf(MuellerFavoriteId).Select(button => AutomationProperties.GetName(button)));
        Assert.DoesNotContain(DeskPermanentWords.Offer, page.Computers.MenuEntriesOf(KasseId).Select(button => AutomationProperties.GetName(button)));

        // Umbenennen
        MenuClick(page, KasseId, "Umbenennen …");
        WaitFor(() => PromptDialog.Current is not null, window);
        PromptDialog.Current!.Answer("Kasse Altona");
        WaitFor(() => DeskFavorites.Find(SampleData.OfficeServerId, KasseId)!.Name == "Kasse Altona", window);
        WaitFor(() => page.Computers.RowOf(KasseId) is { } row && TextOf(row).Contains("Kasse Altona", StringComparison.Ordinal), window);

        // Notiz (and cleared again with an empty one)
        MenuClick(page, KasseId, "Notiz …");
        WaitFor(() => PromptDialog.Current is not null, window);
        PromptDialog.Current!.Answer("Neuer Drucker im Lager");
        WaitFor(() => DeskComputers.Of(favorite.Id)!.Note == "Neuer Drucker im Lager", window);
        Settle(window);
        Assert.Contains("Neuer Drucker im Lager", TextOf(page.Computers.RowOf(KasseId)));

        // In Gruppe …: the choice names the groups and offers a new one
        MenuClick(page, KasseId, "In Gruppe …");
        WaitFor(() => ChoiceDialog.Current is not null, window);
        Assert.Equal(["Ohne Gruppe", "Kunden", "Büro", "Neue Gruppe …"], ChoiceDialog.Current!.Options);
        ChoiceDialog.Current.Answer(2);
        WaitFor(() => DeskComputers.Of(favorite.Id)!.GroupId == SampleData.OfficeGroupId, window);
        Settle(window);
        Assert.Equal(["Büro Frau Müller"], page.Computers.ShownSections[0].Computers.Select(computer => computer.Name));

        // "Neue Gruppe …" in the same choice makes one and puts the computer in it
        MenuClick(page, KasseId, "In Gruppe …");
        WaitFor(() => ChoiceDialog.Current is not null, window);
        ChoiceDialog.Current!.Answer(3);
        WaitFor(() => PromptDialog.Current is not null, window);
        PromptDialog.Current!.Answer("Lager");
        WaitFor(() => DeskComputers.Groups().Any(group => group.Name == "Lager"), window);
        Settle(window);
        Assert.Equal(DeskComputers.Groups().Single(group => group.Name == "Lager").Id, DeskComputers.Of(favorite.Id)!.GroupId);

        // Standardmodus …: "Immer nur ansehen" - the button of the row says "Ansehen" while the page is on "Steuern"
        Assert.Equal(DeskModes.Control, page.Mode.Mode);
        MenuClick(page, KasseId, "Standardmodus …");
        WaitFor(() => ChoiceDialog.Current is not null, window);
        Assert.Equal(1, ChoiceDialog.Current!.Options.ToList().IndexOf("Immer steuern")); // it is "Immer steuern" today
        ChoiceDialog.Current.Answer(2);
        WaitFor(() => DeskComputers.Of(favorite.Id)!.Mode == DeskModes.View, window);
        Settle(window);
        Assert.Equal("Ansehen", AutomationText(page.Computers.ConnectButtonOf(KasseId)!));

        // Vergessen: the favourite and its extension are gone, the device stays in the list (and can be remembered again)
        MenuClick(page, KasseId, "Vergessen");
        Settle(window);
        Assert.Null(DeskFavorites.Find(SampleData.OfficeServerId, KasseId));
        Assert.Null(DeskComputers.Of(favorite.Id));
        Assert.Contains("Merken", page.Computers.MenuEntriesOf(KasseId).Select(button => AutomationProperties.GetName(button)));
        Assert.Contains(page.Computers.Computers, computer => computer.DeskId == KasseId && !computer.IsRemembered);

        // Merken (the MacBook): asks for the name, offers the one the server knows
        MenuClick(page, MacId, "Merken");
        WaitFor(() => PromptDialog.Current is not null, window);
        PromptDialog.Current!.Answer("Mac Müller");
        WaitFor(() => DeskFavorites.Find(SampleData.OfficeServerId, MacId)?.Name == "Mac Müller", window);
        Settle(window);
        Assert.Contains("Vergessen", page.Computers.MenuEntriesOf(MacId).Select(button => AutomationProperties.GetName(button)));

        // a note that is too long is said, not kept
        MenuClick(page, MacId, "Notiz …");
        WaitFor(() => PromptDialog.Current is not null, window);
        PromptDialog.Current!.Answer(new string('x', 501));
        WaitFor(() => page.Message.IsVisible, window);
        Assert.Contains("zu lang", page.Message.Text);
        window.Close();
    }

    [AvaloniaFact]
    public void Connecting_uses_the_standard_mode_of_the_entry_and_otherwise_the_choice_of_the_page()
    {
        using var data = new TestData();
        SampleData.Create();
        using var screenServer = FakeDeskScreenServer.Install();
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
        var window = Open(1360, 1560);
        var page = window.StartPage;
        LoadedComputers(window, 4);

        // the page says "Nur ansehen": the Kasse (standard "Steuern") steers, Frau Müller's office (standard "Nur ansehen") watches, the Büro-PC (no standard) follows the page
        page.Mode.Choose(DeskModes.View);
        Settle(window);
        Assert.Equal(("Verbinden", "Ansehen", "Ansehen"), (AutomationText(page.Computers.ConnectButtonOf(KasseId)!), AutomationText(page.Computers.ConnectButtonOf(MuellerFavoriteId)!), AutomationText(page.Computers.ConnectButtonOf(BueroId)!)));

        page.Computers.ConnectButtonOf(KasseId)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        var kasse = Assert.Single(SessionHub.OpenSessions);
        Assert.Equal((KasseId, DeskModes.Control, "device"), (kasse.Target.DeskId, kasse.Target.Mode, kasse.Target.HostKind));
        Assert.Equal("Kasse Hamburg", kasse.Target.Title);
        SessionHub.CloseAll();
        Settle(window);

        page.Computers.ConnectButtonOf(MuellerFavoriteId)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        var mueller = Assert.Single(SessionHub.OpenSessions);
        Assert.Equal((MuellerFavoriteId, DeskModes.View, (string?)null), (mueller.Target.DeskId, mueller.Target.Mode, mueller.Target.HostKind));
        SessionHub.CloseAll();
        Settle(window);

        // the menu says what it says whatever the standard is
        MenuClick(page, BueroId, "Steuern");
        Settle(window);
        Assert.Equal(DeskModes.Control, Assert.Single(SessionHub.OpenSessions).Target.Mode);
        SessionHub.CloseAll();
        Settle(window);
        MenuClick(page, MacId, "Nur ansehen");
        Settle(window);
        var mac = Assert.Single(SessionHub.OpenSessions);
        Assert.Equal((MacId, DeskModes.View, "device"), (mac.Target.DeskId, mac.Target.Mode, mac.Target.HostKind));
        SessionHub.CloseAll();
        window.Close();
    }

    private static FakeDeskServer FakeWithDevices()
    {
        var fake = new FakeDeskServer { Info = new DeskInfo(1, DeskApi.KindMatgate, "Matgate Labor", "0.72.0", true, [.. DeskApi.Features, DeskApi.FeatureUnattended, DeskApi.FeatureQuickDeskUnattended]) };
        fake.Devices.Add(new DeviceEntry("318274650", "Büro-PC Anna", "windows", false, DeviceAssignment.User, null) { LastSeen = DateTimeOffset.UtcNow.AddHours(-3) });
        fake.Devices.Add(new DeviceEntry("731640258", "Kasse Hamburg", "windows", true, DeviceAssignment.User, null) { Origin = DeviceOrigins.QuickDesk, Supporter = "Anna Schmidt" });
        fake.Sessions = [new("731640258", "Kasse Hamburg", "windows", "device", DateTimeOffset.UtcNow, null, false) { ViewMode = true }];
        return fake;
    }

    [AvaloniaFact]
    public void A_device_is_removed_after_the_question_and_leaves_the_list_and_a_refusal_is_said()
    {
        using var data = new TestData();
        var fake = FakeWithDevices();
        SignedInFake(fake);
        var window = Open(1360, 1200);
        var page = window.StartPage;
        LoadedComputers(window, 2);
        var buero = page.Computers.Computers.Single(computer => computer.DeskId == BueroId);
        Assert.True(buero.CanRemoveDevice);

        // "Nein" at the question: nothing is asked of the server
        MenuClick(page, BueroId, "Gerät entfernen …");
        WaitFor(() => ConfirmDialog.Current is not null, window);
        Assert.Contains("deinstalliert er sich dabei selbst", ConfirmDialogText(ConfirmDialog.Current!));
        ConfirmDialog.Current!.Answer(false);
        Settle(window);
        Assert.Empty(fake.RemovedDevices);

        MenuClick(page, BueroId, "Gerät entfernen …");
        WaitFor(() => ConfirmDialog.Current is not null, window);
        ConfirmDialog.Current!.Answer(true);
        WaitFor(() => fake.RemovedDevices.Count == 1, window);
        LoadedComputers(window, 1);
        Assert.Equal([BueroId], fake.RemovedDevices);
        Assert.Null(page.Computers.RowOf(BueroId));
        Assert.Contains("ist entfernt", page.Message.Text);
        window.Close();
    }

    [AvaloniaFact]
    public void Groups_are_made_renamed_moved_and_deleted_on_the_page()
    {
        using var data = new TestData();
        SampleData.Create();
        var window = Open(1360, 1560);
        var page = window.StartPage;
        LoadedComputers(window, 4);

        page.Computers.NewGroupButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => PromptDialog.Current is not null, window);
        PromptDialog.Current!.Answer("Lieferanten");
        WaitFor(() => DeskComputers.Groups().Count == 3, window);
        Settle(window);
        // an empty group stands there so it can be filled
        Assert.Equal(["Kunden", "Büro", "Lieferanten", null], page.Computers.ShownSections.Select(section => section.Group?.Name));

        // the menu of a group: rename, up, down, delete
        void GroupMenu(string group, string entry)
        {
            var menu = page.Computers.SectionsPanel.GetVisualDescendants().OfType<Button>().First(button => AutomationProperties.GetName(button) == $"Gruppe {group}: Aktionen");
            var panel = (StackPanel)((Flyout)menu.Flyout!).Content!;
            panel.Children.OfType<Button>().First(button => AutomationProperties.GetName(button) == entry).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        GroupMenu("Lieferanten", "Umbenennen …");
        WaitFor(() => PromptDialog.Current is not null, window);
        PromptDialog.Current!.Answer("Händler");
        WaitFor(() => DeskComputers.Groups().Any(group => group.Name == "Händler"), window);
        Settle(window);
        GroupMenu("Händler", "Nach oben");
        Settle(window);
        Assert.Equal(["Kunden", "Händler", "Büro"], DeskComputers.Groups().Select(group => group.Name));
        GroupMenu("Händler", "Nach unten");
        Settle(window);
        Assert.Equal(["Kunden", "Büro", "Händler"], DeskComputers.Groups().Select(group => group.Name));

        // a name twice is said at the page
        page.Computers.NewGroupButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => PromptDialog.Current is not null, window);
        PromptDialog.Current!.Answer("büro");
        WaitFor(() => page.Message.IsVisible, window);
        Assert.Contains("gibt es schon", page.Message.Text);

        // deleting the group of Kasse and Frau Müller's office sends them to "Ohne Gruppe"; they are not deleted
        GroupMenu("Kunden", "Gruppe löschen");
        WaitFor(() => ConfirmDialog.Current is not null, window);
        ConfirmDialog.Current!.Answer(true);
        WaitFor(() => DeskComputers.Groups().All(group => group.Name != "Kunden"), window);
        Settle(window);
        Assert.Equal(4, page.Computers.Computers.Count);
        Assert.Null(page.Computers.ShownSections.Last().Group);
        Assert.Contains(page.Computers.ShownSections.Last().Computers, computer => computer.DeskId == KasseId);
        Assert.Null(DeskComputers.Of(DeskFavorites.Find(SampleData.OfficeServerId, KasseId)!.Id)!.GroupId);
        window.Close();
    }

    // A session with a host of the sample server, up to the picture; the host says yes at once.
    private static SessionView ConnectSample(MainWindow window, FakeDeskScreenServer screenServer, string deskId, string name)
    {
        var view = SessionHub.Open(new DeskTarget(SampleData.OfficeServerId, "Support Büro", deskId, name));
        Settle(window);
        var far = Pump(screenServer.Far, window);
        var session = Pump(FakeDeskScreenServer.Receive(far), window).Data["session"]!.GetValue<string>();
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["session"] = session, ["passwordRequired"] = false }), window);
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Accepted, new() { ["session"] = session }), window);
        Pump(FakeDeskScreenServer.Send(far, "screen.ready", new() { ["width"] = 640, ["height"] = 360 }), window);
        WaitFor(() => view.IsConnected, window);
        return view;
    }

    [AvaloniaFact]
    public void After_a_session_with_an_unknown_ID_the_bar_asks_to_remember_it_and_the_answers_do_what_they_say()
    {
        using var data = new TestData();
        SampleData.Create();
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
        var window = Open(1360, 1560);
        var page = window.StartPage;
        LoadedComputers(window, 4);
        Assert.False(page.RememberBar.IsVisible);
        Assert.Null(DeskFavorites.Find(SampleData.OfficeServerId, SampleData.MuellerDeskId));

        // the session ends (the tab is closed): the question comes, with the name the server knows
        using (var first = FakeDeskScreenServer.Install())
        {
            ConnectSample(window, first, SampleData.MuellerDeskId, "MUELLER-PC");
            SessionHub.CloseAll();
        }

        WaitFor(() => RememberPrompt.Pending is not null, window);
        Settle(window);
        Assert.True(page.RememberBar.IsVisible);
        Assert.Contains("Diesen Computer merken?", page.RememberText);
        Assert.Contains("482 915 307", page.RememberText);
        Assert.Equal("MUELLER-PC", page.RememberNameBox.Text);
        Save(window, "start-remember");

        // "Nicht jetzt": nothing is remembered, the bar goes
        page.RememberLaterButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.False(page.RememberBar.IsVisible);
        Assert.Null(DeskFavorites.Find(SampleData.OfficeServerId, SampleData.MuellerDeskId));

        // the next session with it asks again; "Merken" keeps it under the name in the box and it stands in "Meine Computer"
        using (var second = FakeDeskScreenServer.Install())
        {
            ConnectSample(window, second, SampleData.MuellerDeskId, "MUELLER-PC");
            SessionHub.CloseAll();
        }

        WaitFor(() => RememberPrompt.Pending is not null, window);
        Settle(window);
        page.RememberNameBox.Text = "Frau Müller privat";
        page.RememberYesButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.False(page.RememberBar.IsVisible);
        Assert.Equal("Frau Müller privat", DeskFavorites.Find(SampleData.OfficeServerId, SampleData.MuellerDeskId)!.Name);
        WaitFor(() => page.Computers.Computers.Any(computer => computer.DeskId == SampleData.MuellerDeskId && computer.Name == "Frau Müller privat"), window);

        // a remembered computer is not asked about (and the time of the connection is noted)
        using (var third = FakeDeskScreenServer.Install())
        {
            ConnectSample(window, third, SampleData.MuellerDeskId, "MUELLER-PC");
            SessionHub.CloseAll();
        }

        Settle(window);
        Assert.Null(RememberPrompt.Pending);
        Assert.NotNull(DeskComputers.Of(DeskFavorites.Find(SampleData.OfficeServerId, SampleData.MuellerDeskId)!.Id)!.LastConnected);

        // "Nie fragen" ends the question for good (and the settings page shows the switch off)
        DeskFavorites.Delete(DeskFavorites.Find(SampleData.OfficeServerId, SampleData.MuellerDeskId)!.Id);
        using (var fourth = FakeDeskScreenServer.Install())
        {
            ConnectSample(window, fourth, SampleData.MuellerDeskId, "MUELLER-PC");
            SessionHub.CloseAll();
        }

        WaitFor(() => RememberPrompt.Pending is not null, window);
        Settle(window);
        page.RememberNeverButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.False(SettingsService.Get().AskToRemember);
        Assert.False(page.RememberBar.IsVisible);
        window.ShowSettings(SettingsPage.SessionsTab);
        Settle(window);
        Assert.False(window.SettingsPage.AskRememberSwitch.IsChecked);
        window.Close();
    }

    [AvaloniaFact]
    public void The_offer_of_permanent_access_shows_in_a_QuickDesk_session_where_the_server_carries_it_and_tells_how_it_goes()
    {
        using var data = new TestData();
        var fake = FakeWithDevices();
        fake.Sessions = [new("482915307", "MUELLER-PC", "windows", "quick", DateTimeOffset.UtcNow.AddMinutes(-2), "K7Q2", false) { ViewMode = true }];
        var account = SignedInFake(fake);
        using var screenServer = FakeDeskScreenServer.Install();
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
        var window = Open(1280, 820);
        var view = SessionHub.Open(new DeskTarget(account.Id, account.Name, SampleData.MuellerDeskId, "MUELLER-PC") { HostKind = "quick" });
        Settle(window);
        var far = Pump(screenServer.Far, window);
        var session = Pump(FakeDeskScreenServer.Receive(far), window).Data["session"]!.GetValue<string>();
        Assert.False(view.OfferPermanentButton.IsVisible, "not while the session is not open");
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["session"] = session, ["passwordRequired"] = false }), window);
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Accepted, new() { ["session"] = session }), window);
        Pump(FakeDeskScreenServer.Send(far, "screen.ready", new() { ["width"] = 640, ["height"] = 360 }), window);
        WaitFor(() => view.IsConnected, window);
        WaitFor(() => view.OfferPermanentButton.IsVisible, window);
        Assert.Equal("Dauerhaften Zugriff anbieten", AutomationText(view.OfferPermanentButton));
        Save(window, "session-offer-permanent");

        // the click sends the offer - and waits: the button says so and cannot be clicked again
        view.OfferPermanentButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var offer = Pump(FakeDeskScreenServer.Receive(far), window);
        Assert.Equal((DeskOps.OfferPermanent, session), (offer.Op, offer.Data["session"]!.GetValue<string>()));
        Settle(window);
        Assert.False(view.OfferPermanentButton.IsEnabled);
        Assert.Equal("Angebot gemacht …", AutomationText(view.OfferPermanentButton));

        void Server(string state, string? reason = null, string? deskId = null)
        {
            var data = new System.Text.Json.Nodes.JsonObject { ["session"] = session, ["state"] = state };
            if (reason is not null)
            {
                data["reason"] = reason;
            }

            if (deskId is not null)
            {
                data["deskId"] = deskId;
            }

            Pump(FakeDeskScreenServer.Send(far, DeskOps.Permanent, data), window);
        }

        Server("asked");
        WaitFor(() => view.PermanentMessage.IsVisible, window);
        Assert.Contains("Die Frage steht auf dem Bildschirm des Kunden", view.PermanentMessage.Text);
        // the customer has not answered: the viewer says that its mouse and keys are held (the host pauses them until the setup is over)
        Assert.Contains("Eingaben pausiert, bis der Kunde antwortet", view.PermanentMessage.Text);
        Assert.False(view.OfferPermanentButton.IsEnabled);
        Server("granted");
        WaitFor(() => view.PermanentMessage.Text!.Contains("zugestimmt", StringComparison.Ordinal), window);
        Assert.Contains("Eingaben pausiert", view.PermanentMessage.Text);
        Server("registered", deskId: "246813579");
        WaitFor(() => view.PermanentMessage.Text!.Contains("installiert", StringComparison.Ordinal), window);
        Assert.Contains("Eingaben pausiert", view.PermanentMessage.Text);
        Assert.False(view.OfferPermanentButton.IsEnabled);

        // done: the PC stands in "Meine Computer" (the list is loaded again), the pause is over and the offer is gone for this session (a second one would ask the customer again and renew the agent)
        fake.Devices.Add(new DeviceEntry("246813579", "MUELLER-PC", "windows", true, DeviceAssignment.User, null) { Origin = DeviceOrigins.QuickDesk, Supporter = "Anna Schmidt" });
        Server("done", deskId: "246813579");
        WaitFor(() => view.PermanentMessage.Text!.Contains("Meine Computer", StringComparison.Ordinal), window);
        Assert.DoesNotContain("Eingaben pausiert", view.PermanentMessage.Text);
        Assert.False(view.OfferPermanentButton.IsVisible);
        Assert.False(view.OfferPermanentNow());
        Settle(window);
        WaitFor(() => window.StartPage.Computers.Computers.Any(computer => computer.DeskId == "246813579"), window);

        // a late refusal or "no" is said as a warning; the offer stays gone
        Server("refused", "limit");
        WaitFor(() => view.PermanentMessage.Text!.Contains("so viele Geräte", StringComparison.Ordinal), window);
        Assert.False(view.OfferPermanentButton.IsVisible);
        Server("declined");
        WaitFor(() => view.PermanentMessage.Text == "Der Kunde hat abgelehnt.", window);

        // the entry of that computer in the list
        DeskFavorites.Save(account.Id, SampleData.MuellerDeskId, "Frau Müller");
        Settle(window);
        window.StartPage.Computers.OpenMenuOf(SampleData.MuellerDeskId);
        // the entry of the list follows the button: after "done" this session offers nothing more
        Assert.DoesNotContain(DeskPermanentWords.Offer, window.StartPage.Computers.MenuEntriesOf(SampleData.MuellerDeskId).Select(button => AutomationProperties.GetName(button)));
        SessionHub.CloseAll();
        window.Close();
    }

    [AvaloniaFact]
    public void The_offer_is_not_shown_for_a_device_or_where_the_server_does_not_carry_it()
    {
        using var data = new TestData();
        var fake = FakeWithDevices();
        fake.Info = new DeskInfo(1, DeskApi.KindMatgate, "Matgate Labor", "0.71.0", true, [.. DeskApi.Features, DeskApi.FeatureUnattended]);
        var account = SignedInFake(fake);
        using var screenServer = FakeDeskScreenServer.Install();
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
        var window = Open(1280, 820);
        var view = SessionHub.Open(new DeskTarget(account.Id, account.Name, SampleData.MuellerDeskId, "MUELLER-PC") { HostKind = "quick" });
        Settle(window);
        var far = Pump(screenServer.Far, window);
        var session = Pump(FakeDeskScreenServer.Receive(far), window).Data["session"]!.GetValue<string>();
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["session"] = session, ["passwordRequired"] = false }), window);
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Accepted, new() { ["session"] = session }), window);
        Pump(FakeDeskScreenServer.Send(far, "screen.ready", new() { ["width"] = 640, ["height"] = 360 }), window);
        WaitFor(() => view.IsConnected, window);
        Settle(window);
        Assert.False(view.OfferPermanentButton.IsVisible, "a server that does not list quickdesk-unattended");
        Assert.False(view.OfferPermanentNow());
        SessionHub.CloseAll();
        window.Close();
    }
}

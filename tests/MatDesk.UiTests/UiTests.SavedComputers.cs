using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Mat.Remote.Contracts.Desk;
using MatDesk.Controls;
using MatDesk.Core.Business;
using MatDesk.Core.Models;
using MatDesk.Dialogs;
using MatDesk.Pages;
using MatDesk.Sessions;
using MatDesk.Tests;

namespace MatDesk.UiTests;

/// <summary>
/// Step 14 A in the UI (docs/thixdesk-plan.md, "Dialog Einstellungen für &lt;Computer&gt;"): the dialog from the menu of an entry (every row "wie Profil (…)" until it is changed, the
/// reset, saved on the server), "Profil der Gruppe …", Einstellungen › Profile (list, new, rename, default, delete - the same editor), and a session that starts with the
/// computer's settings and remembers them from its bar.
/// </summary>
public sealed partial class UiTests
{
    private const string SavedKasseId = "731640258";

    // A signed-in account on the fake that keeps the saved computers; this computer's MatCloud entries count as taken over.
    private static (DeskServerAccount Account, FakeDeskServer Fake) SavedComputersServer(DeskComputerList list)
    {
        var fake = new FakeDeskServer { Info = new DeskInfo(1, DeskApi.KindMatDesk, "MatDesk", "0.6.0", true, FakeDeskServer.ComputersFeatures), ComputerList = list, Sessions = [] };
        var account = SignedInFake(fake);
        SettingsService.Remember(settings => settings with { ComputersImported = [account.Id] });
        return (account, fake);
    }

    private static Button MenuEntry(StartPage page, string deskId, string text) =>
        page.Computers.MenuEntriesOf(deskId).FirstOrDefault(button => AutomationProperties.GetName(button) == text)
            ?? throw new Xunit.Sdk.XunitException($"no menu entry \"{text}\"; there are: {string.Join(", ", page.Computers.MenuEntriesOf(deskId).Select(button => AutomationProperties.GetName(button)))}");

    [AvaloniaFact]
    public void The_settings_of_a_computer_say_like_profile_until_a_row_is_changed_and_are_saved_on_the_server()
    {
        using var data = new TestData();
        var standard = new DeskProfile(Guid.NewGuid(), "Wenig Bandbreite", new DeskConnectionSettings { Quality = "low", Sound = true }, IsDefault: true);
        var dongle = new DeskProfile(Guid.NewGuid(), "Wartung mit Dongle", new DeskConnectionSettings { Quality = "high", Usb = [new DeskUsbRule(0x096e, 0x0006, null, "Dongle", true)] });
        var (account, fake) = SavedComputersServer(new DeskComputerList(
            [new DeskSavedComputer(Guid.NewGuid(), SavedKasseId, "Kasse Hamburg", Settings: new DeskConnectionSettings { Monitor = 1 })], [], [standard, dongle]));
        var window = Open(1360, 1000);
        var page = window.StartPage;
        LoadedComputers(window, 1);

        // the menu of a computer on such a server has "Einstellungen …" instead of "Standardmodus …"
        page.Computers.OpenMenuOf(SavedKasseId);
        Assert.DoesNotContain(page.Computers.MenuEntriesOf(SavedKasseId), button => AutomationProperties.GetName(button) == "Standardmodus …");
        Click(MenuEntry(page, SavedKasseId, "Einstellungen …"));
        WaitFor(() => ComputerSettingsDialog.Current is not null, window);
        var dialog = ComputerSettingsDialog.Current!;
        Assert.Equal("Einstellungen für Kasse Hamburg", dialog.Title);

        // every row stands on the profile (here the default profile under it) until it is changed; the computer's own monitor is changed and can be reset
        var editor = dialog.Editor;
        Assert.Equal("Standardprofil (Wenig Bandbreite)", ((IReadOnlyList<string>)dialog.ProfileChoice.ItemsSource!)[dialog.ProfileChoice.SelectedIndex]);
        Assert.Equal("wie Profil (Niedrig (wenig Daten))", editor.EntriesOf("quality")[0]);
        Assert.Equal(0, editor.ChoiceOf("quality").SelectedIndex);
        Assert.False(editor.ResetOf("quality").IsVisible);
        Assert.Equal("wie Profil (An)", editor.EntriesOf("sound")[0]);
        Assert.Equal("wie Profil (Steuern)", editor.EntriesOf("mode")[0]);
        Assert.Equal("Bildschirm 2", editor.EntriesOf("monitor")[editor.ChoiceOf("monitor").SelectedIndex]);
        Assert.True(editor.ResetOf("monitor").IsVisible);
        Assert.Equal(["Keine gemerkt"], editor.UsbLines);
        Save(dialog, "computer-settings-light");

        // another profile: the "wie Profil" entries follow, the USB devices of the profile show (read only)
        dialog.ProfileChoice.SelectedIndex = ((IReadOnlyList<string>)dialog.ProfileChoice.ItemsSource!).ToList().IndexOf("Wartung mit Dongle");
        Settle(window);
        Assert.Equal("wie Profil (Hoch)", editor.EntriesOf("quality")[0]);
        Assert.Equal(["Dongle (096e:0006) · automatisch anbieten · wie Profil"], editor.UsbLines);

        // changed: the reset comes; reset: back on "wie Profil"
        editor.Choose("mode", DeskModes.View);
        editor.Choose("fullScreen", true);
        Assert.True(editor.ResetOf("mode").IsVisible);
        Click(editor.ResetOf("monitor"));
        Assert.Equal(0, editor.ChoiceOf("monitor").SelectedIndex);
        Assert.False(editor.ResetOf("monitor").IsVisible);
        Save(dialog, "computer-settings-changed-light");

        Pump(dialog.SaveForTestsAsync(), window);
        WaitFor(() => ComputerSettingsDialog.Current is null, window);
        var saved = fake.ComputerList.Computers.Single();
        Assert.Equal(dongle.Id, saved.ProfileId);
        Assert.Equal((DeskModes.View, true, (int?)null), (saved.Settings!.Mode, saved.Settings.FullScreen, saved.Settings.Monitor));
        WaitFor(() => page.Computers.Computers.Single().Mode == DeskModes.View, window);
        Assert.Contains("Einstellungen für Kasse Hamburg gespeichert.", AllText(page));
        window.Close();
    }

    [AvaloniaFact]
    public void A_refusal_of_the_server_stays_in_the_dialog()
    {
        using var data = new TestData();
        var (_, fake) = SavedComputersServer(new DeskComputerList([new DeskSavedComputer(Guid.NewGuid(), SavedKasseId, "Kasse")], [], []));
        var window = Open(1360, 1000);
        var page = window.StartPage;
        LoadedComputers(window, 1);
        page.Computers.OpenMenuOf(SavedKasseId);
        Click(MenuEntry(page, SavedKasseId, "Einstellungen …"));
        WaitFor(() => ComputerSettingsDialog.Current is not null, window);
        var dialog = ComputerSettingsDialog.Current!;
        fake.ComputerRefusal = (System.Net.HttpStatusCode.BadRequest, "bad_settings");
        dialog.Editor.Choose("quality", "low");
        Pump(dialog.SaveForTestsAsync(), window);
        Assert.Same(dialog, ComputerSettingsDialog.Current);
        Assert.Equal("Diese Einstellungen nimmt „Support“ nicht an.", dialog.MessageText);
        dialog.Close();
        Settle(window);
        window.Close();
    }

    [AvaloniaFact]
    public void A_group_of_the_servers_list_gets_a_profile_from_its_menu()
    {
        using var data = new TestData();
        var team = new DeskProfile(Guid.NewGuid(), "Team", new DeskConnectionSettings { Sound = true });
        var group = new DeskComputerGroup(Guid.NewGuid(), "Kunden", 1024);
        var (_, fake) = SavedComputersServer(new DeskComputerList([new DeskSavedComputer(Guid.NewGuid(), SavedKasseId, "Kasse", group.Id)], [group], [team]));
        var window = Open(1360, 1000);
        var page = window.StartPage;
        LoadedComputers(window, 1);
        Assert.Equal(["Kunden"], page.Computers.ShownSections.Select(section => section.Group?.Name));

        var menu = page.Computers.SectionsPanel.GetVisualDescendants().OfType<Button>().First(button => button.Tag as string == "group-menu");
        var entries = ((Panel)((Flyout)menu.Flyout!).Content!).Children.OfType<Button>().ToList();
        Click(entries.First(button => AutomationProperties.GetName(button) == "Profil der Gruppe …"));
        WaitFor(() => ChoiceDialog.Current is not null, window);
        Assert.Equal(["Kein Profil", "Team"], ChoiceDialog.Current!.Options);
        ChoiceDialog.Current.Answer(1);
        WaitFor(() => fake.ComputerList.Groups.Single().ProfileId == team.Id, window);
        window.Close();
    }

    [AvaloniaFact]
    public void The_profiles_page_lists_makes_renames_marks_the_default_and_deletes_profiles_with_the_same_editor()
    {
        using var data = new TestData();
        var (account, fake) = SavedComputersServer(new DeskComputerList([], [], []));
        Pump(MyComputers.LoadAsync());
        var window = Open(1360, 1000);
        window.ShowSettings(SettingsPage.ProfilesTab);
        var panel = window.SettingsPage.Profiles;
        WaitFor(() => panel.EmptyText == "Noch kein Profil", window);
        // one server with a list: no choice of the server
        Assert.False(panel.ServerChoice.IsEffectivelyVisible);
        Save(window, "main-settings-profiles-empty-light");

        // new: the form with the name, "Standardprofil" and the editor (a new profile stands on the app)
        Click(panel.NewButton);
        WaitFor(() => window.CurrentPage == window.ProfileForm, window);
        var form = window.ProfileForm;
        Assert.Equal("wie die App (Automatisch)", form.Editor.EntriesOf("quality")[0]);
        form.NameBox.Text = "Nur schauen";
        form.DefaultSwitch.IsChecked = true;
        form.Editor.Choose("mode", DeskModes.View);
        form.Editor.Choose("quality", "low");
        Save(window, "main-profile-form-light");
        Click(form.Layout.Save);
        WaitFor(() => fake.ComputerList.Profiles.Count == 1 && window.CurrentPage == window.SettingsPage, window);
        var made = fake.ComputerList.Profiles.Single();
        Assert.Equal(("Nur schauen", true, DeskModes.View, "low"), (made.Name, made.IsDefault, made.Settings.Mode, made.Settings.Quality));
        WaitFor(() => panel.List.ItemCount == 1, window);
        Assert.Contains("Standardprofil", AllText(panel));
        Settle(window);
        Assert.True(panel.List.IsEffectivelyVisible, "list not shown");
        Assert.Contains("Qualität: Niedrig (wenig Daten)", AllText(panel));
        Save(window, "main-settings-profiles-light");

        // a second one stands on the default profile
        Click(panel.NewButton);
        WaitFor(() => window.CurrentPage == window.ProfileForm, window);
        Assert.Equal("wie Standardprofil (Niedrig (wenig Daten))", form.Editor.EntriesOf("quality")[0]);
        form.NameBox.Text = "";
        Click(form.Layout.Save);
        WaitFor(() => form.Layout.Fields.Find(nameof(DeskProfile.Name))?.Error is { Length: > 0 }, window);
        form.NameBox.Text = "Wartung";
        Click(form.Layout.Save);
        WaitFor(() => fake.ComputerList.Profiles.Count == 2 && window.CurrentPage == window.SettingsPage, window);

        // rename: the form with the profile, its name changed
        WaitFor(() => panel.List.ItemCount == 2, window);
        panel.List.SelectedItem = DeskComputerBooks.Profiles(account.Id).Single(profile => profile.Name == "Wartung");
        Click(panel.EditButton);
        WaitFor(() => window.CurrentPage == window.ProfileForm && form.NameBox.Text == "Wartung", window);
        form.NameBox.Text = "Wartung mit Dongle";
        Click(form.Layout.Save);
        WaitFor(() => fake.ComputerList.Profiles.Any(profile => profile.Name == "Wartung mit Dongle"), window);

        // the default goes to the other one, then none is
        WaitFor(() => window.CurrentPage == window.SettingsPage && panel.List.ItemCount == 2, window);
        panel.List.SelectedItem = DeskComputerBooks.Profiles(account.Id).Single(profile => profile.Name == "Wartung mit Dongle");
        Settle(window);
        Assert.Equal("Als Standard", ((IconLabel)panel.DefaultButton.Content!).Text);
        Click(panel.DefaultButton);
        WaitFor(() => fake.ComputerList.Profiles.Single(profile => profile.IsDefault).Name == "Wartung mit Dongle", window);
        WaitFor(() => ((IconLabel)panel.DefaultButton.Content!).Text == "Nicht mehr Standard", window);
        Click(panel.DefaultButton);
        WaitFor(() => fake.ComputerList.Profiles.All(profile => !profile.IsDefault), window);

        // delete, after the question
        WaitFor(() => panel.Selected is not null, window);
        var victim = panel.Selected!.Name;
        Click(panel.DeleteButton);
        WaitFor(() => ConfirmDialog.Current is not null, window);
        ConfirmDialog.Current!.Answer(true);
        WaitFor(() => fake.ComputerList.Profiles.Count == 1 && fake.ComputerList.Profiles.All(profile => profile.Name != victim), window);
        window.Close();
    }

    [AvaloniaFact]
    public void Without_a_server_that_keeps_computers_the_profiles_page_says_why()
    {
        using var data = new TestData();
        SignedInFake(new FakeDeskServer { Info = new DeskInfo(1, DeskApi.KindMatgate, "Matgate", "0.80.0", true, DeskApi.Features) });
        var window = Open(1360, 900);
        window.ShowSettings(SettingsPage.ProfilesTab);
        var panel = window.SettingsPage.Profiles;
        WaitFor(() => panel.EmptyText == "Keine Profile", window);
        Assert.False(panel.NewButton.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void A_session_starts_with_the_settings_of_the_computer_and_its_bar_has_the_quality_and_remembers_them()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false, SessionSound = false, SessionClipboard = true });
        var standard = new DeskProfile(Guid.NewGuid(), "Standard", new DeskConnectionSettings { Quality = "balanced", Sound = true, Clipboard = false }, IsDefault: true);
        var (account, fake) = SavedComputersServer(new DeskComputerList(
            [new DeskSavedComputer(Guid.NewGuid(), SampleDataMueller, "MUELLER-PC", Settings: new DeskConnectionSettings { Monitor = 1 })], [], [standard]));
        Pump(MyComputers.LoadAsync());
        var window = Open(1360, 820);

        var view = SessionHub.Open(new DeskTarget(account.Id, account.Name, SampleDataMueller, "MUELLER-PC"));
        Settle(window);
        WaitFor(() => screenServer.Asked is not null || view.CanReconnect, window);
        var query = Core.Infrastructure.LoopbackCallback.ParseQuery(screenServer.Asked!.Query.TrimStart('?'));
        Assert.Equal(("medium", "1", "native"), (query["quality"], query["monitor"], query["resolution"]));
        var far = Pump(screenServer.Far, window);
        var hello = Pump(FakeDeskScreenServer.Receive(far), window);
        var session = hello.Data["session"]!.GetValue<string>();
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["session"] = session, ["passwordRequired"] = false }), window);
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Accepted, new() { ["session"] = session, ["mode"] = DeskModes.Control }), window);
        Pump(FakeDeskScreenServer.Ready(far, 640, 360, 1, HostMonitors()), window);
        WaitFor(() => view.IsConnected, window);
        HostAllows(far, window, session, clipboard: true, files: true, audio: true);
        WaitFor(() => view.Capabilities.Audio, window);
        Settle(window);

        // the exchange starts as the computer's settings say (the other computer still decides)
        var (_, clipboard, sound, _, _) = view.ShareControls;
        Assert.Equal((false, true), (clipboard.IsChecked, sound.IsChecked));
        var (connection, quality, remember, settings, note) = view.ConnectionControls;
        Assert.True(connection.IsEffectivelyVisible);
        Assert.Equal(2, quality.SelectedIndex);
        Assert.True(remember.IsVisible && settings.IsVisible);
        Save(window, "session-connection-light");

        // the bar's quality reaches the host at once
        quality.SelectedIndex = 3;
        for (var tries = 0; ; tries++)
        {
            Assert.True(tries < 20, "no quality reached the host");
            var (op, message) = Pump(FakeDeskScreenServer.Receive(far), window);
            if (op == "screen.config" && message["quality"] is JsonValue sent)
            {
                Assert.Equal("low", sent.GetValue<string>());
                break;
            }
        }

        // "Für diesen Computer merken": monitor, quality and exchange into the computer's own settings
        Click(remember);
        WaitFor(() => fake.ComputerList.Computers.Single().Settings?.Quality == "low", window);
        var own = fake.ComputerList.Computers.Single().Settings!;
        Assert.Equal((1, false, true, true), (own.Monitor, own.Clipboard, own.Sound, own.Files));
        WaitFor(() => note.IsVisible, window);
        Assert.Equal("Einstellungen für diesen Computer gemerkt.", note.Text);
        SessionHub.CloseAll();
        window.Close();
    }

    [AvaloniaFact]
    public void A_computer_whose_settings_say_full_screen_opens_in_full_screen_and_one_on_a_server_without_a_list_has_no_remember()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
        var (account, _) = SavedComputersServer(new DeskComputerList(
            [new DeskSavedComputer(Guid.NewGuid(), SampleDataMueller, "MUELLER-PC", Settings: new DeskConnectionSettings { FullScreen = true })], [], []));
        Pump(MyComputers.LoadAsync());
        var window = Open(1360, 820);
        var view = SessionHub.Open(new DeskTarget(account.Id, account.Name, SampleDataMueller, "MUELLER-PC"));
        Settle(window);
        var opened = Assert.Single(SessionHub.Windows);
        Assert.Equal(WindowState.FullScreen, opened.WindowState);
        Assert.True(view.Wish.FullScreen);
        SessionHub.CloseAll();
        Settle(window);

        // a typed ID on a server without the list: the bar has the quality, but nothing to remember it with
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab });
        var other = new DeskTarget(Guid.NewGuid(), "Woanders", "123456789", "");
        var plain = new SessionView(other);
        Assert.Equal(DeskConnectionSettings.Empty, plain.Wish);
        Assert.False(plain.ConnectionControls.Remember.IsVisible);
        window.Close();
    }

    private const string SampleDataMueller = SampleData.MuellerDeskId;
}

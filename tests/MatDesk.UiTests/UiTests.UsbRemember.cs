using Avalonia.Automation;
using Avalonia.Headless.XUnit;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business;
using MatDesk.Core.Models;
using MatDesk.Dialogs;
using MatDesk.Sessions;
using MatDesk.Tests;

namespace MatDesk.UiTests;

/// <summary>
/// Step 14 (A + B): a USB device is remembered for a computer from the session's USB list ("Für diesen Computer merken", "automatisch anbieten" - a rule in the computer's own settings
/// on the server), and the settings dialog removes a rule or switches its "automatisch" (adding comes from the session only).
/// </summary>
public sealed partial class UiTests
{
    [AvaloniaFact]
    public void A_usb_device_of_the_session_is_remembered_for_the_computer_and_offered_automatically()
    {
        using var data = new TestData();
        FakeUsbipd(data);
        using var screenServer = FakeDeskScreenServer.Install();
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
        var (account, fake) = SavedComputersServer(new DeskComputerList([], [], []));
        fake.Info = fake.Info! with { Features = [.. FakeDeskServer.ComputersFeatures, DeskApi.FeatureUsb] };
        Pump(MyComputers.LoadAsync());
        var window = Open(1360, 820);
        var view = SessionHub.Open(new DeskTarget(account.Id, account.Name, SampleDataMueller, "MUELLER-PC"));
        Settle(window);
        var far = Pump(screenServer.Far, window);
        var session = Pump(FakeDeskScreenServer.Receive(far), window).Data["session"]!.GetValue<string>();
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["session"] = session, ["passwordRequired"] = false }), window);
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Accepted, new() { ["session"] = session, ["mode"] = DeskModes.Control }), window);
        Pump(FakeDeskScreenServer.Send(far, "screen.ready", new() { ["width"] = 640, ["height"] = 360 }), window);
        WaitFor(() => view.IsConnected && view.UsbButton.IsVisible, window);

        // the stick has both boxes (the keyboard, refused anyway, has none); "automatisch anbieten" waits for the first tick
        Pump(view.LoadUsbAsync(), window);
        var (remember, auto) = Assert.Single(view.UsbRememberBoxes);
        Assert.Equal("Für diesen Computer merken: SanDisk Stick", AutomationProperties.GetName(remember));
        Assert.Equal((false, false, false), (remember.IsChecked == true, auto.IsChecked == true, auto.IsEnabled));

        // ticked: the computer is saved with the rule (VID/PID, the serial from the instance id, the name)
        remember.IsChecked = true;
        WaitFor(() => fake.ComputerList.Computers.SingleOrDefault()?.Settings?.Usb is { Count: 1 }, window);
        var saved = fake.ComputerList.Computers.Single();
        Assert.Equal((SampleDataMueller, "MUELLER-PC"), (saved.DeskId, saved.Name));
        Assert.Equal(new DeskUsbRule(0x0781, 0x5567, "4C53", "SanDisk Stick", false), saved.Settings!.Usb![0]);
        WaitFor(() => view.ModeMessage.IsVisible, window);
        Assert.Equal("„SanDisk Stick“ ist für diesen Computer gemerkt.", view.ModeMessage.Text);

        // "automatisch anbieten": the same rule with Auto; the list is drawn again from the server's answer
        WaitFor(() => view.UsbRememberBoxes.Single().Auto.IsEnabled, window);
        (remember, auto) = view.UsbRememberBoxes.Single();
        Assert.True(remember.IsChecked);
        auto.IsChecked = true;
        WaitFor(() => fake.ComputerList.Computers.Single().Settings!.Usb!.Single().Auto, window);
        WaitFor(() => view.UsbRememberBoxes.Single().Auto.IsChecked == true, window);
        Assert.Equal("„SanDisk Stick“ ist für diesen Computer gemerkt und wird automatisch angeboten.", view.ModeMessage.Text);
        Save(window, "session-usb-remember-light");

        // the tick taken off: the rule goes
        view.UsbRememberBoxes.Single().Remember.IsChecked = false;
        WaitFor(() => fake.ComputerList.Computers.Single().Settings?.Usb is not { Count: > 0 }, window);
        WaitFor(() => view.UsbRememberBoxes.Single().Remember.IsChecked == false, window);
        Assert.False(view.UsbRememberBoxes.Single().Auto.IsEnabled);

        // a refusal of the server is said under the bar
        fake.ComputerRefusal = (System.Net.HttpStatusCode.BadRequest, "bad_settings");
        view.UsbRememberBoxes.Single().Remember.IsChecked = true;
        WaitFor(() => view.ModeMessage.Text?.StartsWith("Das USB-Gerät ließ sich nicht merken:", StringComparison.Ordinal) == true, window);
        WaitFor(() => view.UsbRememberBoxes.Single().Remember.IsChecked == false, window);

        SessionHub.CloseAll();
        Settle(window);
        window.Close();
    }

    [AvaloniaFact]
    public void A_session_on_a_server_without_the_computer_list_has_nothing_to_remember_usb_devices_with()
    {
        using var data = new TestData();
        FakeUsbipd(data);
        using var screenServer = FakeDeskScreenServer.Install();
        var (window, view, _, _) = OpenSession(screenServer);
        WaitFor(() => view.UsbButton.IsVisible, window);
        Pump(view.LoadUsbAsync(), window);
        Assert.Equal(2, view.UsbRows.Count);
        Assert.Empty(view.UsbRememberBoxes);
        SessionHub.CloseAll();
        Settle(window);
        window.Close();
    }

    [AvaloniaFact]
    public void The_settings_dialog_removes_a_remembered_usb_device_and_switches_automatically()
    {
        using var data = new TestData();
        var dongle = new DeskUsbRule(0x096e, 0x0006, null, "Dongle", true);
        var stick = new DeskUsbRule(0x0781, 0x5567, "4C53", "SanDisk Stick");
        var wartung = new DeskProfile(Guid.NewGuid(), "Wartung", new DeskConnectionSettings { Usb = [dongle] });
        var (_, fake) = SavedComputersServer(new DeskComputerList(
            [
                new DeskSavedComputer(Guid.NewGuid(), SavedKasseId, "Kasse Hamburg", Settings: new DeskConnectionSettings { Quality = "low", Usb = [stick, dongle] }),
                new DeskSavedComputer(Guid.NewGuid(), SampleDataMueller, "MUELLER-PC", ProfileId: wartung.Id),
            ], [], [wartung]));
        var window = Open(1360, 1000);
        var page = window.StartPage;
        LoadedComputers(window, 2);

        // the computer's own rules: "automatisch" and "Entfernen" per rule
        page.Computers.OpenMenuOf(SavedKasseId);
        Click(MenuEntry(page, SavedKasseId, "Einstellungen …"));
        WaitFor(() => ComputerSettingsDialog.Current is not null, window);
        var dialog = ComputerSettingsDialog.Current!;
        var editor = dialog.Editor;
        Assert.Equal(["SanDisk Stick (0781:5567) · auf Klick anbieten", "Dongle (096e:0006) · automatisch anbieten"], editor.UsbLines);
        Assert.Equal((false, true), (editor.UsbAutoOf(0).IsChecked == true, editor.UsbAutoOf(1).IsChecked == true));
        Assert.Equal("Entfernen: Dongle (096e:0006)", AutomationProperties.GetName(editor.UsbRemoveOf(1)));
        Save(dialog, "computer-settings-usb-light");

        editor.UsbAutoOf(0).IsChecked = true;
        Click(editor.UsbRemoveOf(1));
        Assert.Equal(["SanDisk Stick (0781:5567) · automatisch anbieten"], editor.UsbLines);
        Pump(dialog.SaveForTestsAsync(), window);
        WaitFor(() => ComputerSettingsDialog.Current is null, window);
        var kasse = fake.ComputerList.Computers.Single(computer => computer.DeskId == SavedKasseId).Settings!;
        Assert.Equal([stick with { Auto = true }], kasse.Usb!);
        Assert.Equal("low", kasse.Quality);

        // rules of the profile: changing one makes the list the computer's own (a copy), the profile stays as it was
        page.Computers.OpenMenuOf(SampleDataMueller);
        Click(MenuEntry(page, SampleDataMueller, "Einstellungen …"));
        WaitFor(() => ComputerSettingsDialog.Current is not null, window);
        dialog = ComputerSettingsDialog.Current!;
        editor = dialog.Editor;
        Assert.Equal(["Dongle (096e:0006) · automatisch anbieten · wie Profil"], editor.UsbLines);
        editor.UsbAutoOf(0).IsChecked = false;
        Assert.Equal(["Dongle (096e:0006) · auf Klick anbieten"], editor.UsbLines);
        Pump(dialog.SaveForTestsAsync(), window);
        WaitFor(() => ComputerSettingsDialog.Current is null, window);
        Assert.Equal([dongle with { Auto = false }], fake.ComputerList.Computers.Single(computer => computer.DeskId == SampleDataMueller).Settings!.Usb!);
        Assert.Equal([dongle], fake.ComputerList.Profiles.Single().Settings!.Usb!);
        window.Close();
    }
}

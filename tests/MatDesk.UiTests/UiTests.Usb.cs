using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business;
using MatDesk.Core.Business.Usb;
using MatDesk.Pages;
using MatDesk.Sessions;
using MatDesk.Tests;

namespace MatDesk.UiTests;

/// <summary>
/// Step 14 B in the viewer: the session's "USB" button (there while the session may offer devices), the device list from usbipd (greyed what the PC refuses anyway), "Anschließen" = bind
/// once + offer, the PC's answers in the row and under the bar, "Trennen"; Einstellungen › USB. usbipd, msiexec and UAC are fakes (<see cref="FakeUsbipdRunner"/>).
/// </summary>
public sealed partial class UiTests
{
    private const string UsbState = """
        {"Devices":[
          {"BusId":"1-2","ClientIPAddress":null,"Description":"SanDisk Stick","InstanceId":"USB\\VID_0781&PID_5567\\4C53","IsForced":false,"PersistedGuid":null,"StubInstanceId":null},
          {"BusId":"1-4","ClientIPAddress":null,"Description":"USB-Eingabegerät, HID-Tastatur","InstanceId":"USB\\VID_046D&PID_C52B\\6&2&0&4","IsForced":false,"PersistedGuid":null,"StubInstanceId":null}
        ]}
        """;

    private static FakeUsbipdRunner FakeUsbipd(TestData data)
    {
        var program = Path.Combine(data.Folder, "usbipd-win", "usbipd.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(program)!);
        File.WriteAllBytes(program, [0x4D, 0x5A]);
        var runner = new FakeUsbipdRunner();
        runner.Answers["state"] = (0, UsbState);
        runner.Answers["--version"] = (0, "5.3.0+abc");
        UsbipdWin.ProgramForTests = program;
        UsbipdWin.RunnerForTests = runner;
        UsbipdWin.PackageForTests = UsbipdWin.Packages[0];
        DeskScreen.UsbOnAnySystemForTests = true;
        UsbWords.Language = "de";
        return runner;
    }

    private static void HostSaysUsb(System.Net.WebSockets.WebSocket far, Window window, string session, bool usb, string? reason = null)
    {
        var data = JsonSerializer.SerializeToNode(new DeskSessionFeatures(session, true, true, false, 1L << 30, 20, usb, reason), DeskApi.Json)!.AsObject();
        Pump(FakeDeskScreenServer.Send(far, DeskSessionOps.Features, data), window);
    }

    private static JsonObject NextOp(System.Net.WebSockets.WebSocket far, Window window, string op)
    {
        while (true)
        {
            var (got, data, _) = Pump(FakeDeskScreenServer.ReceiveAny(far), window);
            if (got == op)
            {
                return data;
            }
        }
    }

    [AvaloniaFact]
    public void The_session_offers_a_usb_device_binds_it_once_shows_the_answers_and_detaches_it()
    {
        using var data = new TestData();
        var runner = FakeUsbipd(data);
        using var screenServer = FakeDeskScreenServer.Install();
        var (window, view, far, session) = OpenSession(screenServer);

        // the server lists "usb", the host has said nothing yet (a host before step 14 answers an offer with "blocked"): the button is there and enabled
        WaitFor(() => view.UsbButton.IsVisible, window);
        Assert.True(view.UsbButton.IsEnabled);

        Pump(view.LoadUsbAsync(), window);
        Assert.Equal(["SanDisk Stick · 0781:5567 · nicht freigegeben", "USB-Eingabegerät, HID-Tastatur · 046d:c52b · Tastatur oder Maus – wird nicht weitergeleitet"], view.UsbRows);
        // the keyboard has no button
        var attach = Assert.Single(view.UsbRowButtons);
        Assert.Equal("Anschließen: SanDisk Stick", Avalonia.Automation.AutomationProperties.GetName(attach));

        attach.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var offer = NextOp(far, window, DeskUsbOps.Offer);
        Assert.Equal("1-2", offer["busId"]!.GetValue<string>());
        Assert.Equal(["bind", "--busid", "1-2"], runner.Elevated.Single().Arguments);
        var id = offer["id"]!.GetValue<string>();

        Pump(FakeDeskScreenServer.Send(far, DeskUsbOps.State, new() { ["session"] = session, ["id"] = id, ["state"] = DeskUsbStates.Asked, ["name"] = "SanDisk Stick" }), window);
        WaitFor(() => view.ModeMessage.IsVisible && view.UsbOffered.Single().State == DeskUsbStates.Asked, window);
        Settle(window);
        // the PC holds mouse and keys back while it asks: said under the bar
        Assert.True(view.UsbPause.IsVisible);
        Assert.Equal("Eingaben pausiert, bis der Kunde antwortet.", view.UsbPause.Text);
        Pump(FakeDeskScreenServer.Send(far, DeskUsbOps.State, new() { ["session"] = session, ["id"] = id, ["state"] = DeskUsbStates.Attached, ["name"] = "SanDisk Stick" }), window);
        WaitFor(() => view.UsbOffered.Single().State == DeskUsbStates.Attached, window);
        Settle(window);
        Assert.False(view.UsbPause.IsVisible);
        Assert.StartsWith("SanDisk Stick · 0781:5567 · angeschlossen", view.UsbRows[0]);
        var detach = view.UsbRowButtons[0];
        Assert.Equal("Trennen: SanDisk Stick", Avalonia.Automation.AutomationProperties.GetName(detach));

        detach.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(DeskUsbReasons.Viewer, NextOp(far, window, DeskUsbOps.Detach)["reason"]!.GetValue<string>());
        WaitFor(() => view.UsbOffered.Single().State == DeskUsbStates.Detached, window);

        // the end of the session unbinds what it bound
        SessionHub.CloseAll();
        WaitFor(() => runner.Elevated.Count == 2, window);
        Assert.Equal(["unbind", "--busid", "1-2"], runner.Elevated[1].Arguments);
        Settle(window);
        window.Close();
    }

    [AvaloniaFact]
    public void A_host_that_says_no_or_a_watching_session_offers_nothing_and_says_why()
    {
        using var data = new TestData();
        FakeUsbipd(data);
        using var screenServer = FakeDeskScreenServer.Install();
        var (window, view, far, session) = OpenSession(screenServer);
        WaitFor(() => view.UsbButton.IsVisible, window);

        HostSaysUsb(far, window, session, usb: false, reason: DeskUsbReasons.Platform);
        WaitFor(() => !view.UsbButton.IsEnabled, window);
        Assert.Equal("Das System des PCs kann keine USB-Geräte annehmen.", view.UsbWhy);

        HostSaysUsb(far, window, session, usb: true, reason: DeskUsbReasons.Installable);
        WaitFor(() => view.UsbButton.IsEnabled, window);
        Assert.Null(view.UsbWhy);

        // the host takes the control back: "Nur ansehen" - no USB
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Mode, new() { ["session"] = session, ["mode"] = DeskModes.View, ["reason"] = DeskModeReasons.Revoked }), window);
        WaitFor(() => !view.UsbButton.IsEnabled, window);
        Assert.Equal("USB-Geräte gibt es nur im Modus „Steuern“.", view.UsbWhy);

        SessionHub.CloseAll();
        Settle(window);
        window.Close();
    }

    [AvaloniaFact]
    public void Settings_usb_shows_the_state_and_sets_usbipd_up_elevated()
    {
        using var data = new TestData();
        var runner = FakeUsbipd(data);
        var page = new SettingsPage();
        var window = new Window { Content = page, Width = 1100, Height = 800 };
        window.Show();
        page.SelectTab(SettingsPage.UsbTab);
        Settle(window);

        Pump(page.UsbPanel.RefreshAsync(), window);
        Assert.Equal("usbipd-win 5.3.0 ist installiert.", page.UsbPanel.StateText);
        Assert.False(page.UsbPanel.InstallButton.IsVisible);

        // not installed: the button; it fetches the pinned MSI (here a stand-in with its own hash) and runs msiexec elevated
        File.Delete(UsbipdWin.ProgramPath);
        var msi = new byte[] { 1, 2, 3, 4 };
        UsbipdWin.PackageForTests = new UsbipdPackage("5.3.0", System.Runtime.InteropServices.Architecture.X64, "https://github.example/usbipd-win_5.3.0_x64.msi", msi.Length,
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(msi)));
        UsbipdWin.HandlerForTests = new BytesHandler(msi);
        runner.OnElevated = _ => File.WriteAllBytes(UsbipdWin.ProgramPath, [0x4D, 0x5A]);
        Pump(page.UsbPanel.RefreshAsync(), window);
        Assert.Equal("usbipd-win ist nicht installiert.", page.UsbPanel.StateText);
        Assert.True(page.UsbPanel.InstallButton.IsVisible);

        page.UsbPanel.InstallButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => page.UsbPanel.StateText == "usbipd-win 5.3.0 ist installiert.", window);
        Assert.EndsWith("msiexec.exe", runner.Elevated.Single().Program, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("/qn", runner.Elevated.Single().Arguments[2]);
        Assert.True(page.UsbPanel.Message.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void The_bar_and_the_options_of_the_share_have_the_usb_switch()
    {
        using var data = new TestData();
        ShareThisPc.SetAllowed(usb: false);
        Assert.False(ShareThisPc.Allowed.Usb);
        Assert.True(ShareThisPc.Allowed.Clipboard);
        ShareThisPc.SetAllowed(usb: true);
        Assert.True(ShareThisPc.Allowed.Usb);
    }

    private sealed class BytesHandler(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
    }
}

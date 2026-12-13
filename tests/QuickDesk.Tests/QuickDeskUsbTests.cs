using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent.Desk;
using MatDesk.Share;
using QuickDesk.Business;

namespace QuickDesk.Tests;

/// <summary>
/// Step 14 B at the PC (QuickDesk and the shared windows of "Diesen PC freigeben"): the question before a USB device of the support is attached (texts in German and English, default "Ablehnen"),
/// the switch "USB-Geräte" in the window and the red bar, the rows "USB: &lt;Name&gt; von &lt;Viewer&gt;" with "Trennen", the notices. The host's core is Mat.Agent's (tested there); nothing installs or attaches.
/// </summary>
public sealed class QuickDeskUsbTests : IDisposable
{
    private static readonly DeskUsbRequest Stick = new("s1", "u1234567890", "Anna Meier", "SanDisk Stick", 0x0781, 0x5567, "storage", MaybeInput: false, InstallsDriver: false);

    private static readonly DeskUsbDevice Attached = new("s1", "u1234567890", "SanDisk Stick", "Anna Meier", 0x0781, 0x5567, DeskUsbStates.Attached, DateTimeOffset.UtcNow);

    public QuickDeskUsbTests() => UsbHostWords.Language = "de";

    public void Dispose() => UsbHostWords.Language = null;

    [Fact]
    public void TheQuestionSaysWhoWhichDeviceWhatKindAndItsIds()
    {
        Assert.Equal("Anna Meier möchte das USB-Gerät „SanDisk Stick“ (Speicher, 0781:5567) an diesen PC anschließen.", UsbHostWords.Question(Stick, "Anna Meier"));
        Assert.Equal("Dieses Gerät kann sich als Eingabegerät melden.", UsbHostWords.MaybeInput);
        Assert.Equal("Dafür wird einmalig ein Treiber installiert (Administratorrechte).", UsbHostWords.InstallsDriver);
        Assert.Equal("USB: SanDisk Stick von Anna Meier", UsbHostWords.Line(Attached));
        Assert.Equal("USB: SanDisk Stick von Anna Meier (wird gefragt)", UsbHostWords.Line(Attached with { State = DeskUsbStates.Asked }));
        Assert.Equal("USB-Gerät „SanDisk Stick“ von Anna ist angeschlossen.", UsbHostWords.Notice(new DeskNotice(DeskNoticeKind.UsbAttached, "SanDisk Stick"), "Anna"));
        Assert.Equal("USB-Gerät „SanDisk Stick“ wurde getrennt.", ShareNotices.Describe(new DeskNotice(DeskNoticeKind.UsbDetached, "SanDisk Stick"), "Anna"));

        UsbHostWords.Language = "en";
        Assert.Equal("Anna Meier wants to attach the USB device “SanDisk Stick” (storage, 0781:5567) to this PC.", UsbHostWords.Question(Stick, "Anna Meier"));
        Assert.Equal("This device can act as an input device.", UsbHostWords.MaybeInput);
        Assert.Equal("A driver is installed once for this (administrator rights).", UsbHostWords.InstallsDriver);
        Assert.Equal("USB: SanDisk Stick from Anna Meier", UsbHostWords.Line(Attached));
        Assert.Equal("Allow", UsbHostWords.Allow);
        Assert.Equal("Decline", UsbHostWords.Decline);
    }

    [AvaloniaFact]
    public async Task TheDialogDefaultsToDeclineAndSaysWhatTheDeviceCanDo()
    {
        var key = Stick with { Name = "YubiKey‮", Kind = "hid", MaybeInput = true, InstallsDriver = true, Vid = 0x1050, Pid = 0x0407 };
        var dialog = new UsbDialog(key, "QuickDesk");
        dialog.Show();
        QuickDeskWindowTests.Settle();

        Assert.True(dialog.Topmost);
        Assert.Equal("QuickDesk – USB-Gerät anschließen?", dialog.Title);
        Assert.Equal("Anna Meier möchte das USB-Gerät „YubiKey“ (Eingabegerät/Schlüssel, 1050:0407) an diesen PC anschließen.", dialog.Question);
        Assert.Equal([UsbHostWords.MaybeInput, UsbHostWords.InstallsDriver, UsbHostWords.Note], dialog.Notes);
        Assert.True(dialog.DeclineButton.IsDefault && dialog.DeclineButton.IsCancel);
        Assert.False(dialog.AllowButton.IsDefault);
        QuickDeskWindowTests.Save(dialog, "usb-question-light");
        dialog.AllowButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        QuickDeskWindowTests.Settle();
        Assert.True(await dialog.Answered.WaitAsync(TimeSpan.FromSeconds(5)));

        // a plain stick: no warning lines; closing is a no
        var plain = new UsbDialog(Stick);
        plain.Show();
        QuickDeskWindowTests.Settle();
        Assert.Equal([UsbHostWords.Note], plain.Notes);
        plain.Close();
        QuickDeskWindowTests.Settle();
        Assert.False(await plain.Answered.WaitAsync(TimeSpan.FromSeconds(5)));

        // the question is over (the session ended, the time is up): no
        using var over = new CancellationTokenSource();
        var withdrawn = new UsbDialog(Stick, cancelled: over.Token);
        withdrawn.Show();
        QuickDeskWindowTests.Settle();
        over.Cancel();
        QuickDeskWindowTests.Settle();
        Assert.False(await withdrawn.Answered.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [AvaloniaFact]
    public async Task TheWindowAsksThroughItsOwnDialog()
    {
        var (window, host) = QuickDeskWindowTests.Open(QuickDeskWindowTests.Target);
        window.Render(QuickDeskWindowTests.Online(host, QuickDeskPhase.Watching, "Anna Meier", DeskModes.Control));

        var answer = window.AskUsbAsync(Stick, CancellationToken.None);
        QuickDeskWindowTests.Settle();
        Assert.NotNull(window.UsbQuestion);
        window.UsbQuestion!.DeclineButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        QuickDeskWindowTests.Settle();
        Assert.False(await answer.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Null(window.UsbQuestion);
        window.Close();
    }

    [AvaloniaFact]
    public void TheWindowAndTheBarListTheDevicesWithTrennenAndTheSwitch()
    {
        var (window, host) = QuickDeskWindowTests.Open(QuickDeskWindowTests.Target);
        var watching = QuickDeskWindowTests.Online(host, QuickDeskPhase.Watching, "Anna Meier", DeskModes.Control);

        // a program that takes no USB devices (no question, not Windows): no switch, no rows
        window.Render(watching);
        Assert.False(window.UsbSwitchRow.IsVisible);
        Assert.False(window.Overlay.UsbSwitch.IsVisible);
        Assert.Empty(window.UsbLines);

        window.Render(host.State = watching with { UsbOffered = true, UsbDevices = [Attached, Attached with { Id = "u2222222222", Name = "FTDI Seriell", State = DeskUsbStates.Asked }] });
        QuickDeskWindowTests.Settle();
        Assert.True(window.UsbSwitchRow.IsVisible);
        Assert.True(window.UsbSwitch.IsChecked);
        Assert.Equal(["USB: SanDisk Stick von Anna Meier", "USB: FTDI Seriell von Anna Meier (wird gefragt)"], window.UsbLines);
        QuickDeskWindowTests.Save(window, "usb-window-light");

        // "Trennen" in the window
        window.UsbDetachButtons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(["u1234567890"], host.Detached);

        // the red bar: the switch and the button with the first device and "+1"; its menu has "Trennen" per device
        var overlay = window.Overlay;
        Assert.True(overlay.UsbSwitch.IsVisible);
        Assert.Equal(["USB: SanDisk Stick von Anna Meier", "USB: FTDI Seriell von Anna Meier (wird gefragt)"], overlay.UsbLines);
        Assert.True(overlay.UsbButton!.IsVisible);
        Assert.Equal("USB: SanDisk Stick von Anna Meier +1", Avalonia.Automation.AutomationProperties.GetName(overlay.UsbButton));
        var menu = Assert.IsType<MenuFlyout>(overlay.UsbButton.Flyout);
        var items = menu.Items.OfType<MenuItem>().ToList();
        Assert.Equal(["Trennen: USB: SanDisk Stick von Anna Meier", "Trennen: USB: FTDI Seriell von Anna Meier (wird gefragt)"], items.Select(item => item.Header as string));
        items[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(["u1234567890", "u2222222222"], host.Detached);

        // the switches: off in the window, off in the bar
        window.UsbSwitch.IsChecked = false;
        Assert.Equal(false, host.UsbCalls[^1]);
        host.UsbCalls.Clear();
        overlay.UsbSwitch.IsChecked = false;
        Assert.Equal(false, Assert.Single(host.UsbCalls));

        // all detached: no rows, no button
        window.Render(host.State = host.State with { UsbDevices = [] });
        Assert.Empty(window.UsbLines);
        Assert.False(overlay.UsbButton!.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void TheNoticesOfUsbGoIntoTheWindowsList()
    {
        var (window, host) = QuickDeskWindowTests.Open(QuickDeskWindowTests.Target);
        window.Render(QuickDeskWindowTests.Online(host, QuickDeskPhase.Watching, "Anna Meier", DeskModes.Control));

        foreach (var kind in new[] { DeskNoticeKind.UsbAsked, DeskNoticeKind.UsbAttached, DeskNoticeKind.UsbDetached, DeskNoticeKind.UsbRefused })
        {
            host.RaiseNotice(new DeskNotice(kind, "SanDisk Stick"));
        }

        QuickDeskWindowTests.Settle();
        var lines = window.NoticeLines.Select(line => line[7..]).ToList();
        Assert.Equal(
        [
            "Anna Meier möchte das USB-Gerät „SanDisk Stick“ anschließen.",
            "USB-Gerät „SanDisk Stick“ von Anna Meier ist angeschlossen.",
            "USB-Gerät „SanDisk Stick“ wurde getrennt.",
            "USB-Gerät „SanDisk Stick“ wurde nicht angeschlossen.",
        ], lines);
        Assert.Equal("USB-Gerät „SanDisk Stick“ wurde nicht angeschlossen.", window.Overlay.NoticeText);
        window.Close();
    }

    [Fact]
    public void TheHostTakesUsbOnlyWithAQuestionAndAnAttacher()
    {
        var target = QuickDeskWindowTests.Target;
        var without = new QuickDeskHost(target, _ => Task.FromResult(false), machineName: "ANNA-PC", version: "1.0.0");
        Assert.False(without.State.UsbOffered);

        var attacher = new NoController();
        var with = new QuickDeskHost(target, _ => Task.FromResult(false), machineName: "ANNA-PC", version: "1.0.0", confirmUsb: (_, _) => Task.FromResult(false), usbAttacher: attacher);
        Assert.True(with.State.UsbOffered);
        Assert.True(with.Share.Usb);
        with.SetShare(usb: false);
        Assert.False(with.Share.Usb);
        Assert.Empty(with.State.UsbDevices);
    }

    private sealed class NoController : IUsbAttacher
    {
        public bool Platform => true;

        public bool Available => true;

        public bool CanInstall => false;

        public Task<bool> InstallAsync(CancellationToken cancellationToken) => Task.FromResult(false);

        public Task<int> AttachAsync(int tcpPort, string busId, CancellationToken cancellationToken) => throw new UsbAttachException("not in tests");

        public Task DetachAsync(int? port, int tcpPort, string busId) => Task.CompletedTask;
    }
}

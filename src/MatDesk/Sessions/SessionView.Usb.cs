using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesk.Controls;
using MatDesk.Core.Business;
using MatDesk.Core.Business.Usb;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;
using MatDesktop;

namespace MatDesk.Sessions;

/// <summary>
/// Step 14 B, USB devices of this PC at the steered PC (Windows ↔ Windows): the button "USB" of the session bar - there on Windows, enabled while the session may offer devices
/// (<see cref="DeskScreen.UsbAvailability"/>: the server lists "usb", the host did not say no, "Steuern", not anonymous) - opens the list of this PC's devices (usbipd-win: bus id, VID:PID, name,
/// state); what the PC would refuse anyway (keyboard, mouse, hub, camera, sound) is greyed with the reason. "Anschließen" shares a device that is not shared yet at usbipd - once per device,
/// ever (one question for administrator rights, which also closes usbipd's firewall rule when needed) - and offers it; the PC's answer (asked, installing, attached, declined, blocked,
/// detached) shows in the row and as a message under the bar; "Trennen" per device. At the end of the session every device is detached; usbipd keeps it shared (reached from this PC only;
/// "Freigabe aufheben" in Einstellungen › USB). Devices a rule of the computer marks "Auto" are offered without a click. Where the server keeps the computer list (and not anonymous)
/// each device has "Für diesen Computer merken" and "automatisch anbieten": a rule (VID/PID, serial, name, Auto) in the computer's own settings. The full-screen bar has the same button
/// (<see cref="FullUsbButton"/>), which opens the same list.
/// </summary>
public sealed partial class SessionView
{
    private readonly Button _usb = Ui.Button("plug", UsbWords.Button);
    private Button _fullUsb = new();
    private readonly StackPanel _usbList = new() { Spacing = 6 };
    private readonly TextBlock _usbWhy = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, IsVisible = false };
    private readonly InfoBar _usbPause = new() { Margin = new Thickness(12, 8, 12, 0), IsVisible = false };
    private UsbSessionDevices? _usbSession;
    private IReadOnlyList<UsbDeviceInfo> _usbLocal = [];
    private string? _usbProblem;
    private bool _usbLoading;

    /// <summary>The button "USB" of the bar (tests).</summary>
    internal Button UsbButton => _usb;

    /// <summary>The rows of the device list as text: "SanDisk Stick · 0781:5567 · angeschlossen" (tests).</summary>
    internal IReadOnlyList<string> UsbRows => [.. _usbList.Children.OfType<Control>().Select(row => row.Tag as string).OfType<string>()];

    /// <summary>The buttons of the rows ("Anschließen" / "Trennen"; tests).</summary>
    internal IReadOnlyList<Button> UsbRowButtons => [.. _usbList.Children.OfType<DockPanel>().SelectMany(row => row.Children.OfType<Button>())];

    /// <summary>Why the session offers no devices now (tests); null when it may.</summary>
    internal string? UsbWhy => _usbWhy.IsVisible ? _usbWhy.Text : null;

    /// <summary>"Eingaben pausiert, bis der Kunde antwortet." while the PC asks about a device (it holds mouse and keys back meanwhile; nothing is sent; tests).</summary>
    internal InfoBar UsbPause => _usbPause;

    /// <summary>The devices this session offered, with their state (tests).</summary>
    internal IReadOnlyList<DeskUsbOffered> UsbOffered => _backend?.Usb.Devices ?? [];

    private Button BuildUsb()
    {
        _usb.IsVisible = false;
        _usbWhy.Use(TextBlock.ForegroundProperty, "Mat.WarningText");
        var panel = new StackPanel
        {
            Spacing = 10,
            MinWidth = 380,
            MaxWidth = 460,
            Children =
            {
                new TextBlock { Text = UsbWords.German ? "USB-Geräte dieses PCs am anderen PC" : "USB devices of this PC at the other PC", FontWeight = FontWeight.SemiBold }.Use(TextBlock.ForegroundProperty, "Mat.Text"),
                new TextBlock
                {
                    Text = UsbWords.German
                        ? "Die Person am anderen PC wird für jedes Gerät gefragt. Tastaturen, Mäuse, Hubs, Kameras und Ton werden nicht weitergeleitet."
                        : "The person at the other PC is asked for each device. Keyboards, mice, hubs, cameras and audio are not passed on.",
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 12,
                }.Themed("MatText.Muted"),
                new TextBlock { Text = UsbWords.SharedOnce, TextWrapping = TextWrapping.Wrap, FontSize = 12 }.Themed("MatText.Muted"),
                _usbWhy,
                _usbList,
            },
        };
        var flyout = new Flyout { Content = new ScrollViewer { MaxHeight = 420, Content = panel }, Placement = PlacementMode.BottomEdgeAlignedRight };
        flyout.Opened += (_, _) => _ = LoadUsbAsync();
        _usb.Flyout = flyout;
        AutomationProperties.SetName(_usb, UsbWords.German ? "USB-Geräte weiterleiten" : "Forward USB devices");
        ToolTip.SetTip(_usb, UsbWords.German ? "USB-Geräte dieses PCs am anderen PC anschließen" : "Attach USB devices of this PC to the other PC");
        return _usb;
    }

    /// <summary>The session's USB state changed: the button follows, the list is drawn again, devices marked "Auto" are offered once.</summary>
    private void UpdateUsb()
    {
        var availability = _backend?.UsbAvailability ?? new DeskUsbAvailability(false, null);
        _usb.IsVisible = OperatingSystem.IsWindows() || DeskScreen.UsbOnAnySystemForTests;
        _usb.IsVisible &= _isConnected && _backend is not null && _share.IsVisible;
        _usb.IsEnabled = availability.Available || UsbOffered.Any(device => device.IsActive);
        ToolTip.SetTip(_usb, availability.Available ? (UsbWords.German ? "USB-Geräte dieses PCs am anderen PC anschließen" : "Attach USB devices of this PC to the other PC") : availability.Why ?? UsbWords.HostHasNoUsb);
        _usbWhy.Text = availability.Available ? "" : availability.Why ?? "";
        _usbWhy.IsVisible = !availability.Available && !string.IsNullOrEmpty(availability.Why);
        if (_backend?.UsbQuestionOpen == true)
        {
            _usbPause.Show(UsbWords.InputPaused, InfoSeverity.Info);
        }
        else
        {
            _usbPause.Hide();
        }

        RenderUsb();
        UpdateFullUsb();
        if (availability.Available && _usbSession is { } session)
        {
            _ = AutoOfferAsync(session);
        }
    }

    /// <summary>The button "USB" of the full-screen bar (tests): it opens the bar's list.</summary>
    internal Button FullUsbButton => _fullUsb;

    // The full-screen bar's button: an icon, the bar's list as its flyout.
    private Button BuildFullUsb()
    {
        _fullUsb = BarButton("plug", UsbWords.German ? "USB-Geräte weiterleiten" : "Forward USB devices", () => (_usb.Flyout as FlyoutBase)?.ShowAt(_fullUsb), compact: true);
        _fullUsb.IsVisible = false;
        return _fullUsb;
    }

    // The full-screen button follows the bar's: there, enabled and with the same tip.
    private void UpdateFullUsb()
    {
        _fullUsb.IsVisible = _usb.IsVisible;
        _fullUsb.IsEnabled = _usb.IsEnabled;
        ToolTip.SetTip(_fullUsb, ToolTip.GetTip(_usb));
    }

    private async Task AutoOfferAsync(UsbSessionDevices session)
    {
        try
        {
            if ((await session.AutoOfferAsync()).Count > 0)
            {
                await LoadUsbAsync();
            }
        }
        catch (BusinessException exception)
        {
            Log.Info("USB auto offer: " + exception.Message);
        }
    }

    /// <summary>Asks usbipd for this PC's devices (when the list opens, and after a device was bound).</summary>
    internal async Task LoadUsbAsync()
    {
        if (_usbLoading)
        {
            return;
        }

        _usbLoading = true;
        try
        {
            if (!UsbipdWin.IsInstalled)
            {
                _usbLocal = [];
                _usbProblem = UsbipdWin.IsSupported ? UsbWords.NotInstalled : UsbWords.OnlyWindows;
            }
            else
            {
                _usbLocal = await UsbipdWin.ListAsync();
                _usbProblem = _usbLocal.Count == 0 ? UsbWords.NoDevices : null;
            }
        }
        catch (Exception exception) when (exception is BusinessException or IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _usbProblem = exception.Message;
        }
        finally
        {
            _usbLoading = false;
        }

        RenderUsb();
    }

    private void RenderUsb()
    {
        _usbList.Children.Clear();
        if (_usbProblem is { } problem)
        {
            _usbList.Children.Add(new TextBlock { Text = problem, TextWrapping = TextWrapping.Wrap, FontSize = 12, Tag = problem }.Themed("MatText.Muted"));
        }

        var offered = UsbOffered;
        var may = _backend?.UsbAvailability.Available == true;
        var asking = _backend?.UsbQuestionOpen == true;
        var remembers = RemembersUsb;
        var rules = remembers ? DeskComputerBooks.EffectiveFor(_target.ServerId, _target.DeskId)?.Usb : null;
        foreach (var device in _usbLocal)
        {
            var mine = offered.LastOrDefault(known => known.BusId == device.BusId);
            var state = mine is null ? UsbWords.Share(device.State) : mine.Text is { } said && !mine.IsActive ? $"{mine.ShortText} – {said}" : mine.ShortText;
            var blocked = device.BlockedReason;
            var line = $"{device.Name} · {device.VidPid} · {blocked ?? state}";
            var name = new TextBlock { Text = device.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            name.Use(TextBlock.ForegroundProperty, blocked is null ? "Mat.Text" : "Mat.TextFaint");
            var detail = new TextBlock { Text = $"{device.BusId} · {device.VidPid} · {blocked ?? state}", FontSize = 12, TextWrapping = TextWrapping.Wrap };
            detail.Use(TextBlock.ForegroundProperty, blocked is null ? "Mat.TextMuted" : "Mat.TextFaint");
            var row = new DockPanel { Tag = line, Opacity = blocked is null ? 1 : 0.6 };
            if (blocked is null)
            {
                var active = mine is { IsActive: true };
                var action = Ui.Button(active ? "x" : "plug", active ? UsbWords.Detach : UsbWords.Attach, active ? null : "MatButton.Primary");
                action.IsEnabled = active || (may && !asking && device.State != UsbShareState.Attached);
                if (!active && asking)
                {
                    ToolTip.SetTip(action, UsbWords.OneAtATime);
                }
                AutomationProperties.SetName(action, (active ? UsbWords.Detach : UsbWords.Attach) + ": " + device.Name);
                action.Click += (_, _) => _ = active ? DetachUsbAsync(mine!.Id) : AttachUsbAsync(device);
                action.Margin = new Thickness(10, 0, 0, 0);
                action.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(Ui.Docked(action, Dock.Right));
            }

            var text = new StackPanel { Spacing = 1, Children = { name, detail } };
            if (blocked is null && remembers)
            {
                text.Children.Add(UsbRememberRow(device, UsbRuleEdits.Find(rules, device)));
            }

            row.Children.Add(text);
            ToolTip.SetTip(row, blocked ?? mine?.Text ?? line);
            _usbList.Children.Add(row);
        }
    }

    /// <summary>Whether a device of the list can be remembered for this computer: the server keeps the computer list (step 14 A) and the session is not anonymous.</summary>
    private bool RemembersUsb => !_target.Anonymous && DeskComputerBooks.KeepsList(_target.ServerId);

    /// <summary>The boxes "Für diesen Computer merken" and "automatisch anbieten" of the rows, by device name (tests).</summary>
    internal IReadOnlyList<(CheckBox Remember, CheckBox Auto)> UsbRememberBoxes =>
        [.. _usbList.Children.OfType<DockPanel>()
            .SelectMany(row => row.Children.OfType<StackPanel>())
            .SelectMany(text => text.Children.OfType<StackPanel>())
            .Select(boxes => boxes.Children.OfType<CheckBox>().ToList())
            .Where(boxes => boxes.Count == 2)
            .Select(boxes => (boxes[0], boxes[1]))];

    // Under a device: "Für diesen Computer merken" (a rule in the computer's own settings) and "automatisch anbieten" (the rule's Auto; only with the first ticked).
    private StackPanel UsbRememberRow(UsbDeviceInfo device, Mat.Remote.Contracts.Desk.DeskUsbRule? rule)
    {
        var remember = new CheckBox { Content = DeskSettingsWords.Say("usbRemember"), IsChecked = rule is not null, FontSize = 12 };
        AutomationProperties.SetName(remember, $"{DeskSettingsWords.Say("usbRemember")}: {device.Name}");
        ToolTip.SetTip(remember, DeskSettingsWords.Say("usbRememberTip"));
        var auto = new CheckBox { Content = DeskSettingsWords.Say("usbAuto"), IsChecked = rule?.Auto == true, IsEnabled = rule is not null, FontSize = 12 };
        AutomationProperties.SetName(auto, $"{DeskSettingsWords.Say("usbAuto")}: {device.Name}");
        ToolTip.SetTip(auto, DeskSettingsWords.Say("usbAutoTip"));
        remember.IsCheckedChanged += (_, _) => _ = RememberUsbAsync(device, remember.IsChecked == true, remember.IsChecked == true && auto.IsChecked == true);
        auto.IsCheckedChanged += (_, _) => _ = RememberUsbAsync(device, true, auto.IsChecked == true);
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 2, 0, 0), Children = { remember, auto } };
    }

    /// <summary>"Für diesen Computer merken" ticked or not, "automatisch anbieten": the device's rule into / out of the computer's own settings (the computer is saved by it).</summary>
    internal async Task RememberUsbAsync(UsbDeviceInfo device, bool remember, bool auto)
    {
        try
        {
            if (remember)
            {
                await MyComputers.RememberUsbAsync(_target.ServerId, _target.DeskId, _target.Title, device, auto);
                _modeMessage.Show(DeskSettingsWords.Say(auto ? "usbRememberedAuto" : "usbRemembered", device.Name), InfoSeverity.Success);
            }
            else
            {
                await MyComputers.ForgetUsbAsync(_target.ServerId, _target.DeskId, _target.Title, device);
                _modeMessage.Show(DeskSettingsWords.Say("usbForgotten", device.Name), InfoSeverity.Info);
            }
        }
        catch (BusinessException exception)
        {
            _modeMessage.Show(DeskSettingsWords.Say("usbRememberFailed", exception.Message), InfoSeverity.Warning);
        }

        RenderUsb();
    }

    private async Task AttachUsbAsync(UsbDeviceInfo device)
    {
        if (_usbSession is not { } session)
        {
            return;
        }

        try
        {
            if (device.State == UsbShareState.NotShared)
            {
                _modeMessage.Show(UsbWords.Binding, InfoSeverity.Info);
            }

            await session.AttachAsync(device);
            _modeMessage.Hide();
            if (device.State == UsbShareState.NotShared)
            {
                await LoadUsbAsync();
            }
        }
        catch (BusinessException exception)
        {
            _modeMessage.Show(exception.Message, InfoSeverity.Warning);
        }

        RenderUsb();
    }

    private async Task DetachUsbAsync(string id)
    {
        if (_backend is { } backend)
        {
            await backend.DetachUsbAsync(id);
        }

        RenderUsb();
    }

    // The PC answered about a device: a line under the bar.
    private void ShowUsbMessage(string text)
    {
        var severity = UsbOffered.Any(device => device.State == Mat.Remote.Contracts.Desk.DeskUsbStates.Attached && text.Contains(device.Name, StringComparison.Ordinal))
            ? InfoSeverity.Success
            : InfoSeverity.Info;
        _modeMessage.Show(text, severity);
    }

    /// <summary>The session is over: the button goes, what this session bound is unbound (in the background: it may ask for administrator rights).</summary>
    private void ResetUsb()
    {
        _usb.IsVisible = false;
        _usbPause.Hide();
        _usb.Flyout?.Hide();
        _usbLocal = [];
        _usbProblem = null;
        _usbList.Children.Clear();
        UpdateFullUsb();
    }
}

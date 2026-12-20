using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesk.Controls;
using MatDesk.Core.Business.Usb;
using MatDesk.Core.Models;
using MatDesktop;

namespace MatDesk.Pages;

/// <summary>
/// Einstellungen › USB (step 14 B): whether usbipd-win is there (and which version), "USB-Weiterleitung einrichten" - the pinned MSI of its GitHub release, checked, installed with administrator
/// rights together with disabling its inbound firewall rule (one question) -, who reaches usbipd ("nur dieser PC" / "im lokalen Netz erreichbar" with "Absichern" while the MSI's rule is
/// enabled), the devices usbipd shares with "Freigabe aufheben", and what it is (a separate GPL-3.0 program, its source). macOS: "nur Windows".
/// </summary>
public sealed class UsbSettingsPanel : UserControl
{
    private readonly TextBlock _state = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _reach = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly Button _install = Ui.Button("download", T("USB-Weiterleitung einrichten", "Set up USB forwarding"), "MatButton.Primary");
    private readonly Button _secure = Ui.Button("shield", UsbWords.Secure, "MatButton.Primary");
    private readonly StackPanel _shared = new() { Spacing = 6, IsVisible = false };
    private readonly InfoBar _message = new() { IsVisible = false };
    private bool _busy;

    public UsbSettingsPanel()
    {
        _state.Use(TextBlock.ForegroundProperty, "Mat.Text");
        AutomationProperties.SetName(_install, T("USB-Weiterleitung einrichten", "Set up USB forwarding"));
        AutomationProperties.SetName(_secure, UsbWords.Secure);
        _install.Click += (_, _) => _ = RunAsync(InstallAsync);
        _secure.Click += (_, _) => _ = RunAsync(SecureAsync);
        _secure.IsVisible = false;
        _secure.HorizontalAlignment = HorizontalAlignment.Left;
        var description = Ui.Colored(F(
            "USB-Geräte dieses PCs (Lizenz-Dongle, Speicherstick, Seriell-Adapter, Drucker, Kartenleser, Sicherheitsschlüssel) lassen sich in einer Sitzung am anderen PC anschließen, als wären sie " +
            "dort eingesteckt – mit „USB“ in der Leiste der Sitzung. Dafür braucht dieser PC usbipd-win: ein eigenes, freies Programm, das hier unverändert von seinem GitHub-Release installiert wird " +
            "(Version {0}, Größe und Prüfsumme fest, Administratorrechte). Ein Gerät wird beim ersten Anschließen einmal freigegeben (eine Rückfrage nach Administratorrechten) " +
            "und bleibt es: hier weiter nutzbar, solange es nicht angeschlossen ist, und nur von diesem PC aus erreichbar – MatDesk schaltet die Firewall-Regel des Installationspakets aus, " +
            "usbipd wird nur über 127.0.0.1 angesprochen. Die Person am anderen PC wird für jedes Gerät gefragt. Tastaturen, Mäuse, Hubs, Kameras und Ton werden nicht weitergeleitet.",
            "USB devices of this PC (license dongle, memory stick, serial adapter, printer, card reader, security key) can be attached to the other PC in a session as if they were " +
            "plugged in there – with “USB” in the session bar. For this, this PC needs usbipd-win: a separate, free program that is installed here unchanged from its GitHub release " +
            "(version {0}, size and checksum fixed, administrator rights). A device is shared once when it is first attached (one question for administrator rights) " +
            "and stays so: still usable here as long as it is not attached, and reachable only from this PC – MatDesk turns off the firewall rule of the installation package, " +
            "usbipd is only addressed through 127.0.0.1. The person at the other PC is asked for each device. Keyboards, mice, hubs, cameras and sound are not forwarded.",
            UsbipdWin.Version),
            "Mat.TextMuted", 12.5);
        var licence = Ui.Colored(UsbipdWin.Notice, "Mat.TextFaint", 11.5);
        Content = new StackPanel
        {
            Spacing = 12,
            MaxWidth = 760,
            HorizontalAlignment = HorizontalAlignment.Left,
            Children =
            {
                new TextBlock { Text = T("USB-Geräte weiterleiten", "Forward USB devices"), FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold }.Use(TextBlock.ForegroundProperty, "Mat.Text"),
                description,
                _state,
                _install,
                _reach,
                _secure,
                _shared,
                _message,
                licence,
            },
        };
        AttachedToVisualTree += (_, _) => _ = RefreshAsync();
    }

    /// <summary>The state line ("usbipd-win 5.3.0 ist installiert.", "nur Windows", …) and the buttons (tests).</summary>
    public string StateText => _state.Text ?? "";

    /// <summary>Who reaches usbipd ("Erreichbar: nur dieser PC.", …); empty when not installed (tests).</summary>
    public string ReachText => _reach.IsVisible ? _reach.Text ?? "" : "";

    public Button InstallButton => _install;

    /// <summary>"Absichern": there while the MSI's firewall rule is enabled.</summary>
    public Button SecureButton => _secure;

    /// <summary>The shared devices as "Name · 1-2 · freigegeben" (tests).</summary>
    public IReadOnlyList<string> SharedRows => [.. _shared.Children.OfType<DockPanel>().Select(row => row.Tag as string).OfType<string>()];

    /// <summary>The "Freigabe aufheben" buttons of the shared devices (tests).</summary>
    public IReadOnlyList<Button> UnshareButtons => [.. _shared.Children.OfType<DockPanel>().SelectMany(row => row.Children.OfType<Button>())];

    public InfoBar Message => _message;

    public async Task RefreshAsync()
    {
        var status = await UsbipdWin.StatusAsync();
        _state.Text = status.State switch
        {
            UsbipdState.Unsupported => T("USB-Weiterleitung gibt es nur unter Windows.", "USB forwarding is only available on Windows."),
            UsbipdState.Missing => T("usbipd-win ist nicht installiert.", "usbipd-win is not installed."),
            _ => status.Version is { } version ? F("usbipd-win {0} ist installiert.", "usbipd-win {0} is installed.", version) : T("usbipd-win ist installiert.", "usbipd-win is installed."),
        };
        _install.IsVisible = status.State == UsbipdState.Missing;
        _install.IsEnabled = !_busy;

        var installed = status.State == UsbipdState.Installed;
        var exposure = installed ? UsbipdFirewall.Read() : new UsbipdExposure(UsbipdReach.Unknown, false);
        _reach.Text = UsbWords.Reach(exposure.Reach);
        _reach.IsVisible = installed;
        _reach.Use(TextBlock.ForegroundProperty, exposure.Reach == UsbipdReach.ThisPcOnly ? "Mat.SuccessText" : "Mat.WarningText");
        _secure.IsVisible = installed && exposure.NeedsSecuring;
        _secure.IsEnabled = !_busy;
        ToolTip.SetTip(_secure, F("Schaltet die Firewall-Regel „{0}“ aus (Administratorrechte). MatDesk spricht usbipd nur über 127.0.0.1 an.", "Turns off the firewall rule “{0}” (administrator rights). MatDesk addresses usbipd only through 127.0.0.1.", UsbipdFirewall.RuleName));

        await RenderSharedAsync(installed);
    }

    private async Task RenderSharedAsync(bool installed)
    {
        _shared.Children.Clear();
        _shared.IsVisible = installed;
        if (!installed)
        {
            return;
        }

        _shared.Children.Add(new TextBlock { Text = UsbWords.SharedDevices, FontWeight = FontWeight.SemiBold }.Use(TextBlock.ForegroundProperty, "Mat.Text"));
        IReadOnlyList<UsbDeviceInfo> devices;
        try
        {
            devices = [.. (await UsbipdWin.ListAsync()).Where(device => device.State != UsbShareState.NotShared)];
        }
        catch (Exception exception) when (exception is BusinessException or IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _shared.Children.Add(Ui.Colored(exception.Message, "Mat.TextMuted", 12));
            return;
        }

        if (devices.Count == 0)
        {
            _shared.Children.Add(Ui.Colored(UsbWords.NoSharedDevices, "Mat.TextMuted", 12));
            return;
        }

        foreach (var device in devices)
        {
            var inUse = device.State == UsbShareState.Attached;
            var line = $"{device.Name} · {device.BusId} · {UsbWords.Share(device.State)}";
            var unshare = Ui.Button("x", UsbWords.Unshare);
            AutomationProperties.SetName(unshare, $"{UsbWords.Unshare}: {device.Name}");
            unshare.IsEnabled = !_busy && !inUse;
            ToolTip.SetTip(unshare, inUse ? UsbWords.InUse : null);
            unshare.Margin = new Thickness(10, 0, 0, 0);
            unshare.VerticalAlignment = VerticalAlignment.Center;
            unshare.Click += (_, _) => _ = RunAsync(() => UnshareAsync(device));
            var row = new DockPanel { Tag = line };
            row.Children.Add(Ui.Docked(unshare, Dock.Right));
            row.Children.Add(new StackPanel
            {
                Spacing = 1,
                Children =
                {
                    new TextBlock { Text = device.Name, TextTrimming = TextTrimming.CharacterEllipsis }.Use(TextBlock.ForegroundProperty, "Mat.Text"),
                    Ui.Colored($"{device.BusId} · {device.VidPid} · {(inUse ? UsbWords.InUse : UsbWords.Share(device.State))}", "Mat.TextMuted", 12),
                },
            });
            _shared.Children.Add(row);
        }
    }

    // One elevated thing at a time; the page is drawn again afterwards.
    private async Task RunAsync(Func<Task> action)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        _install.IsEnabled = false;
        _secure.IsEnabled = false;
        foreach (var button in UnshareButtons)
        {
            button.IsEnabled = false;
        }

        try
        {
            await action();
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Warning);
        }
        finally
        {
            _busy = false;
            await RefreshAsync();
        }
    }

    private async Task InstallAsync()
    {
        _message.Show(T("usbipd-win wird geladen und installiert – bitte die Rückfrage nach Administratorrechten bestätigen …", "usbipd-win is being downloaded and installed – please confirm the question for administrator rights …"), InfoSeverity.Info);
        await UsbipdWin.InstallAsync();
        _message.Show(T("usbipd-win ist eingerichtet und nur von diesem PC erreichbar. In einer Sitzung lassen sich USB-Geräte jetzt mit „USB“ anschließen.", "usbipd-win is set up and reachable only from this PC. In a session, USB devices can now be attached with “USB”."), InfoSeverity.Success);
    }

    private async Task SecureAsync()
    {
        if (await UsbipdWin.SecureAsync())
        {
            _message.Show(UsbWords.Secured, InfoSeverity.Success);
        }
        else
        {
            _message.Show(UsbWords.SecureDeclined, InfoSeverity.Warning);
        }
    }

    private async Task UnshareAsync(UsbDeviceInfo device)
    {
        if (await UsbipdWin.UnbindAsync(device.BusId))
        {
            _message.Show(UsbWords.Unshared(device.Name), InfoSeverity.Success);
        }
        else
        {
            _message.Show(UsbWords.UnshareDeclined, InfoSeverity.Warning);
        }
    }
}

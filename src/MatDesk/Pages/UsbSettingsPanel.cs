using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesk.Controls;
using MatDesk.Core.Business.Usb;
using MatDesk.Core.Models;
using MatDesktop;

namespace MatDesk.Pages;

/// <summary>
/// Einstellungen › USB (step 14 B): whether usbipd-win is there (and which version), "USB-Weiterleitung einrichten" - the pinned MSI of its GitHub release, checked, installed with administrator
/// rights -, and what it is (a separate GPL-3.0 program, its source). macOS: "nur Windows".
/// </summary>
public sealed class UsbSettingsPanel : UserControl
{
    private readonly TextBlock _state = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
    private readonly Button _install = Ui.Button("download", "USB-Weiterleitung einrichten", "MatButton.Primary");
    private readonly InfoBar _message = new() { IsVisible = false };
    private bool _busy;

    public UsbSettingsPanel()
    {
        _state.Use(TextBlock.ForegroundProperty, "Mat.Text");
        AutomationProperties.SetName(_install, "USB-Weiterleitung einrichten");
        _install.Click += (_, _) => _ = InstallAsync();
        var description = Ui.Colored(
            "USB-Geräte dieses PCs (Lizenz-Dongle, Speicherstick, Seriell-Adapter, Drucker, Kartenleser, Sicherheitsschlüssel) lassen sich in einer Sitzung am anderen PC anschließen, als wären sie " +
            "dort eingesteckt – mit „USB“ in der Leiste der Sitzung. Dafür braucht dieser PC usbipd-win: ein eigenes, freies Programm, das hier unverändert von seinem GitHub-Release installiert wird " +
            $"(Version {UsbipdWin.Version}, Größe und Prüfsumme fest, Administratorrechte). Ein Gerät wird erst freigegeben, wenn Sie es in der Sitzung anschließen (einmal Administratorrechte je Gerät), " +
            "und am Ende der Sitzung wieder getrennt. Die Person am anderen PC wird für jedes Gerät gefragt. Tastaturen, Mäuse, Hubs, Kameras und Ton werden nicht weitergeleitet.",
            "Mat.TextMuted", 12.5);
        var licence = Ui.Colored(UsbipdWin.Notice, "Mat.TextFaint", 11.5);
        Content = new StackPanel
        {
            Spacing = 12,
            MaxWidth = 760,
            HorizontalAlignment = HorizontalAlignment.Left,
            Children =
            {
                new TextBlock { Text = "USB-Geräte weiterleiten", FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold }.Use(TextBlock.ForegroundProperty, "Mat.Text"),
                description,
                _state,
                _install,
                _message,
                licence,
            },
        };
        AttachedToVisualTree += (_, _) => _ = RefreshAsync();
    }

    /// <summary>The state line ("usbipd-win 5.3.0 ist installiert.", "nur Windows", …) and the button (tests).</summary>
    public string StateText => _state.Text ?? "";

    public Button InstallButton => _install;

    public InfoBar Message => _message;

    public async Task RefreshAsync()
    {
        var status = await UsbipdWin.StatusAsync();
        _state.Text = status.State switch
        {
            UsbipdState.Unsupported => "USB-Weiterleitung gibt es nur unter Windows.",
            UsbipdState.Missing => "usbipd-win ist nicht installiert.",
            _ => status.Version is { } version ? $"usbipd-win {version} ist installiert." : "usbipd-win ist installiert.",
        };
        _install.IsVisible = status.State == UsbipdState.Missing;
        _install.IsEnabled = !_busy;
    }

    private async Task InstallAsync()
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        _install.IsEnabled = false;
        _message.Show("usbipd-win wird geladen und installiert – bitte die Rückfrage nach Administratorrechten bestätigen …", InfoSeverity.Info);
        try
        {
            await UsbipdWin.InstallAsync();
            _message.Show("usbipd-win ist eingerichtet. In einer Sitzung lassen sich USB-Geräte jetzt mit „USB“ anschließen.", InfoSeverity.Success);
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
}

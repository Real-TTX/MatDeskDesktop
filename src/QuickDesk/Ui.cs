using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MatDesktop;

namespace QuickDesk;

/// <summary>Small helpers for the windows of QuickDesk: icon and logo, buttons with an icon, texts in the colours of the theme (never a colour of their own).</summary>
internal static class Ui
{
    private static WindowIcon? _icon;
    private static Bitmap? _logo;

    public static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Menlo, monospace");

    public static WindowIcon AppIcon => _icon ??= new WindowIcon(AssetLoader.Open(new Uri("avares://QuickDesk/Assets/matdesk.ico")));

    public static Bitmap Logo => _logo ??= new Bitmap(AssetLoader.Open(new Uri("avares://QuickDesk/Assets/logo-256.png")));

    /// <summary>A button with an icon of the sprite and a text.</summary>
    public static Button Button(string icon, string text, string? theme = null)
    {
        var button = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { new MatIcon { Icon = icon, Size = 16 }, new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center } },
            },
        };
        // The content is a panel: a screen reader (and UI Automation) would read its type name; the button says what it does.
        Avalonia.Automation.AutomationProperties.SetName(button, text);
        if (theme is not null)
        {
            button.Themed(theme);
        }

        return button;
    }

    /// <summary>A control docked to one side of a DockPanel.</summary>
    public static T Docked<T>(T control, Dock dock)
        where T : Control
    {
        DockPanel.SetDock(control, dock);
        return control;
    }

    /// <summary>A round button with only an icon: the words are its tip and its automation name.</summary>
    public static Button IconButton(string icon, string text)
    {
        var button = new Button { Content = new MatIcon { Icon = icon, Size = 16 }, VerticalAlignment = VerticalAlignment.Center };
        button.Themed("MatButton.Icon");
        ToolTip.SetTip(button, text);
        Avalonia.Automation.AutomationProperties.SetName(button, text);
        return button;
    }

    /// <summary>A text in a colour of the theme ("Mat.TextMuted", "Mat.AccentText", "Mat.OnDanger" ...).</summary>
    public static TextBlock Colored(string text, string colour, double? size = null, FontWeight? weight = null, bool wrap = true)
    {
        var block = new TextBlock { Text = text, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap };
        block.Use(TextBlock.ForegroundProperty, colour);
        if (size is { } fontSize)
        {
            block.FontSize = fontSize;
        }

        if (weight is { } fontWeight)
        {
            block.FontWeight = fontWeight;
        }

        return block;
    }

    /// <summary>Tests: what would be opened instead of opening it.</summary>
    public static Action<string>? OpenExternalForTests { get; set; }

    /// <summary>
    /// Opens an address with the program the system uses for it (the browser, the phone or mail program) - step 16: the contact buttons of a design (tel:, mailto:, https:). The same way
    /// as MatDesk's <c>Ui.OpenExternal</c>; only addresses of these three schemes are opened.
    /// </summary>
    public static void OpenExternal(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("tel" or "mailto" or "https"))
        {
            return;
        }

        if (OpenExternalForTests is { } open)
        {
            open(address);
            return;
        }

        try
        {
            var startInfo = OperatingSystem.IsMacOS()
                ? new System.Diagnostics.ProcessStartInfo("open") { ArgumentList = { address }, UseShellExecute = false }
                : OperatingSystem.IsLinux()
                    ? new System.Diagnostics.ProcessStartInfo("xdg-open") { ArgumentList = { address }, UseShellExecute = false }
                    : new System.Diagnostics.ProcessStartInfo(address) { UseShellExecute = true };
            System.Diagnostics.Process.Start(startInfo)?.Dispose();
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            System.Diagnostics.Debug.WriteLine($"QuickDesk: could not open {address}: {exception.Message}");
        }
    }

    public static async Task CopyTextAsync(Control control, string text)
    {
        if (TopLevel.GetTopLevel(control)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
        }
    }
}

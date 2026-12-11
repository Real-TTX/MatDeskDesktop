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

    public static WindowIcon AppIcon => _icon ??= new WindowIcon(AssetLoader.Open(new Uri("avares://QuickDesk/Assets/thixdesk.ico")));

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

    public static async Task CopyTextAsync(Control control, string text)
    {
        if (TopLevel.GetTopLevel(control)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
        }
    }
}

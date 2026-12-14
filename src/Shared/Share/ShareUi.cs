using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;

namespace MatDesk.Share;

/// <summary>The few helpers the windows of the share need (the question, the red bar): buttons with an icon, texts in the colours of the theme. Shared by MatDesk and QuickDesk.</summary>
internal static class ShareUi
{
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
            button.Classes.Add(Look.DeskLook.OwnLook);
        }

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
}

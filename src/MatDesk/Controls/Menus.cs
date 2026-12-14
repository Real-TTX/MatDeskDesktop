using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using MatDesktop;
using MatDesk.Look;

namespace MatDesk.Controls;

/// <summary>
/// The small menus of the start page (a row's "…", "Kopieren", the order of "Meine Computer"): a flyout under a button whose entries are buttons with an icon and a word, left-aligned, the whole width of the menu.
/// An entry closes the menu before it acts, so that a dialog it opens is not hidden behind it. Also the square buttons with only an icon (a name and a tip are always given).
/// </summary>
public static class Menus
{
    /// <summary>The panel of a menu.</summary>
    public static StackPanel Panel(double minWidth = 240) => new() { Spacing = 2, MinWidth = minWidth };

    /// <summary>A flyout that opens under the right end of its button.</summary>
    public static Flyout Flyout(Control content) => new() { Placement = PlacementMode.BottomEdgeAlignedRight, Content = content };

    public static Button Entry(Flyout flyout, string icon, string text, Action action) => Entry(flyout, icon, text, () =>
    {
        action();
        return Task.CompletedTask;
    });

    public static Button Entry(Flyout flyout, string icon, string text, Func<Task> action)
    {
        var button = Ui.Button(icon, text);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(button, text);
        button.Click += async (_, _) =>
        {
            flyout.Hide();
            await action();
        };
        return button;
    }

    /// <summary>A square button with only an icon: <paramref name="name"/> is what a screen reader says, <paramref name="tip"/> (else the name) what the pointer shows.</summary>
    public static Button IconButton(string icon, string name, string? tip = null, double iconSize = 16)
    {
        var button = new Button { Content = new MatIcon { Icon = icon, Size = iconSize } };
        button.Themed("MatButton.Icon");
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, tip ?? name);
        ToolTip.SetShowOnDisabled(button, true);
        return button;
    }

    /// <summary>A small button with an icon and a word that is lighter than a normal one (a row of tools).</summary>
    public static Button Small(string icon, string text, string? theme = null)
    {
        var button = Ui.Button(icon, text, theme ?? DeskLook.QuietButton);
        button.Padding = new Thickness(10, 0);
        return button;
    }
}

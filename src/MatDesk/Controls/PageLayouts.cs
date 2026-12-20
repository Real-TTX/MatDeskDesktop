using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using MatDesk.Core.Models;

namespace MatDesk.Controls;

/// <summary>
/// THE create/update page of an entity: head (icon tile, title, subtitle), messages, the areas as tabs, and the action bar
/// Speichern, (own actions), Zurück, gap, Löschen. <see cref="Run"/> shows a <see cref="BusinessException"/> at its field (choosing its
/// tab) or above the tabs.
/// </summary>
public sealed class EditLayout : UserControl
{
    private readonly ContentControl _tile = new() { Margin = new Thickness(0, 2, 16, 0), VerticalAlignment = VerticalAlignment.Top };
    private readonly TextBlock _title = new();
    private readonly TextBlock _subtitle = new() { TextWrapping = TextWrapping.Wrap };

    public EditLayout()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _title.Themed("MatText.PageTitle");
        _subtitle.Themed("MatText.Muted");
        Save.IsDefault = true;
        ActionBar.SetSeparated(Delete, true);
        Message.Margin = new Thickness(0, 14, 0, 0);
        Tabs.Margin = new Thickness(0, 14, 0, 0);

        var head = new DockPanel
        {
            Children =
            {
                Ui.Docked(_tile, Dock.Left),
                new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { _title, _subtitle } },
            },
        };
        var page = new DockPanel { Margin = new Thickness(36, 28, 36, 24) };
        page.Children.Add(Ui.Docked(head, Dock.Top));
        page.Children.Add(Ui.Docked(new ActionBar { Margin = new Thickness(0, 16, 0, 0), Children = { Save, Extra, Back, Delete } }, Dock.Bottom));
        page.Children.Add(Ui.Docked(Message, Dock.Top));
        page.Children.Add(Tabs);
        Content = page;
    }

    public Button Save { get; } = Ui.Button("save", T("Speichern", "Save"), "MatButton.Primary");

    /// <summary>The page's own actions between Speichern and Zurück (e.g. "Verbinden", "Prüfen").</summary>
    public StackPanel Extra { get; } = new() { Orientation = Orientation.Horizontal, Spacing = 8 };

    public Button Back { get; } = Ui.Button("back", T("Zurück", "Back"));

    public Button Delete { get; } = Ui.Button("trash", T("Löschen", "Delete"), "MatButton.Danger");

    public InfoBar Message { get; } = new();

    public TabControl Tabs { get; } = new();

    public FormFields Fields { get; } = new();

    public string Title => _title.Text ?? "";

    /// <summary>Head of the page.</summary>
    public void SetHead(string icon, string title, string subtitle)
    {
        var tile = Ui.IconTile(icon, 52, 26);
        tile.CornerRadius = new CornerRadius(14);
        _tile.Content = tile;
        _title.Text = title;
        _subtitle.Text = subtitle;
    }

    /// <summary>A tab with a scrolling column of fields.</summary>
    public TabItem AddTab(string header, params Control[] children)
    {
        var column = new StackPanel { MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
        foreach (var child in children)
        {
            column.Children.Add(child);
        }

        var tab = new TabItem { Header = header, Content = new ScrollViewer { Content = column, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled } };
        AutomationProperties.SetName(tab, header);
        Tabs.Items.Add(tab);
        return tab;
    }

    /// <summary>The column of fields of a tab (to add fields later).</summary>
    public static StackPanel ColumnOf(TabItem tab) => (StackPanel)((ScrollViewer)tab.Content!).Content!;

    /// <summary>Runs a save/delete of the business layer: true when it went through; otherwise the error is shown.</summary>
    public bool Run(Action action)
    {
        Message.Hide();
        Fields.Clear();
        try
        {
            action();
            return true;
        }
        catch (BusinessException exception)
        {
            if (!Fields.ShowError(exception.Field, exception.Message))
            {
                Message.Show(exception.Message, InfoSeverity.Error);
            }

            return false;
        }
    }

    /// <summary>
    /// <see cref="Run"/> for a save that goes over the network (Matgate): the buttons wait meanwhile; true when it went through.
    /// </summary>
    public async Task<bool> RunAsync(Func<Task> action)
    {
        Message.Hide();
        Fields.Clear();
        var buttons = new[] { Save, Delete, Back };
        var enabled = buttons.Select(button => button.IsEnabled).ToArray();
        foreach (var button in buttons)
        {
            button.IsEnabled = false;
        }

        try
        {
            await action();
            return true;
        }
        catch (BusinessException exception)
        {
            if (!Fields.ShowError(exception.Field, exception.Message))
            {
                Message.Show(exception.Message, InfoSeverity.Error);
            }

            return false;
        }
        finally
        {
            for (var index = 0; index < buttons.Length; index++)
            {
                buttons[index].IsEnabled = enabled[index];
            }
        }
    }

    /// <summary>The first tab again (a page loaded for another item).</summary>
    public void Reset()
    {
        Message.Hide();
        Fields.Clear();
        if (Tabs.Items.Count > 0)
        {
            Tabs.SelectedIndex = 0;
        }
    }
}

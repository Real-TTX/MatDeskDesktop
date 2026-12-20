using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using MatDesktop;
using MatDesk.Controls;

namespace MatDesk.Dialogs;

/// <summary>Asks for one of a few options (the group of a computer, its standard mode). Enter confirms, Esc cancels; the answer is the index of the option, null when cancelled.</summary>
public sealed class ChoiceDialog : MatWindow
{
    private readonly ComboBox _choice = new();
    private int? _answer;

    private ChoiceDialog(string title, string label, IReadOnlyList<string> options, int selected, string confirmText)
    {
        Title = title;
        Width = 440;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.Use(BackgroundProperty, "Mat.Surface");

        _choice.ItemsSource = options;
        _choice.SelectedIndex = Math.Clamp(selected, 0, Math.Max(0, options.Count - 1));
        _choice.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        AutomationProperties.SetName(_choice, label);
        var confirm = new Button { Content = new IconLabel { Icon = "check", Text = confirmText }, IsDefault = true, Theme = Ui.Theme("MatButton.Primary") };
        confirm.Click += (_, _) =>
        {
            _answer = _choice.SelectedIndex >= 0 ? _choice.SelectedIndex : null;
            Close();
        };
        var cancel = new Button { Content = new IconLabel { Icon = "x", Text = T("Abbrechen", "Cancel") }, IsCancel = true };
        cancel.Click += (_, _) => Close();

        var heading = new TextBlock { Text = title, FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 12), TextWrapping = TextWrapping.Wrap };
        var field = new MatFormField { Label = label, Content = _choice, Margin = new Thickness(0, 0, 0, 18) };
        Content = new StackPanel { Margin = new Thickness(24, 22), Children = { heading, field, new ActionBar { Children = { confirm, cancel } } } };
        Opened += (_, _) =>
        {
            Current = this;
            _choice.Focus();
        };
        Closed += (_, _) => Current = Current == this ? null : Current;
    }

    /// <summary>The question shown now (tests answer it).</summary>
    internal static ChoiceDialog? Current { get; private set; }

    /// <summary>The options as shown (tests).</summary>
    internal IReadOnlyList<string> Options => (_choice.ItemsSource as IReadOnlyList<string>) ?? [];

    /// <summary>The option chosen now (tests).</summary>
    internal int Selected => _choice.SelectedIndex;

    /// <summary>Answers as the buttons would (tests); null: cancel.</summary>
    internal void Answer(int? index)
    {
        _answer = index;
        Close();
    }

    public static async Task<int?> AskAsync(Window? owner, string title, string label, IReadOnlyList<string> options, int selected = 0, string confirmText = "OK")
    {
        var dialog = new ChoiceDialog(title, label, options, selected, confirmText);
        if (owner is { IsVisible: true })
        {
            await dialog.ShowDialog(owner);
        }
        else
        {
            var closed = new TaskCompletionSource();
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dialog.Closed += (_, _) => closed.TrySetResult();
            dialog.Show();
            await closed.Task;
        }

        return dialog._answer;
    }
}

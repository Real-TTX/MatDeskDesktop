using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using MatDesktop;
using MatDesk.Controls;
using MatDesk.Core.Business;

namespace MatDesk.Dialogs;

/// <summary>
/// Asks for the session password of another computer (six characters, shown on its screen). After a wrong one it says how many tries are
/// left. Enter confirms, Esc cancels; what is typed goes to that computer, which checks it - MatDesk keeps nothing.
/// </summary>
public sealed class PasswordDialog : MatWindow
{
    private readonly TextBox _input = new() { MaxLength = 100 };
    private string? _answer;

    private PasswordDialog(string computer, DeskPasswordPrompt prompt)
    {
        Title = T("Kennwort", "Password");
        Width = 440;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.Use(BackgroundProperty, "Mat.Surface");

        AutomationProperties.SetName(_input, T("Kennwort", "Password"));
        var confirm = new Button { Content = new IconLabel { Icon = "check", Text = T("Verbinden", "Connect") }, IsDefault = true, Theme = Ui.Theme("MatButton.Primary") };
        confirm.Click += (_, _) =>
        {
            _answer = _input.Text ?? "";
            Close();
        };
        var cancel = new Button { Content = new IconLabel { Icon = "x", Text = T("Abbrechen", "Cancel") }, IsCancel = true };
        cancel.Click += (_, _) => Close();

        var heading = new TextBlock { Text = F("Kennwort für {0}", "Password for {0}", computer), FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
        var text = new TextBlock
        {
            Text = T("Das Kennwort steht auf dem Bildschirm des anderen PCs (sechs Zeichen). Wer dort sitzt, nennt es dir.", "The password is on the other PC’s screen (six characters). Whoever sits there tells it to you."),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 14),
        }.Themed("MatText.Muted");
        var error = new InfoBar { Margin = new Thickness(0, 0, 0, 12) };
        if (prompt.Failed)
        {
            error.Show(prompt.AttemptsLeft is { } left and > 0
                ? left == 1 ? T("Das Kennwort war falsch. Noch ein Versuch.", "The password was wrong. One more try.") : F("Das Kennwort war falsch. Noch {0} Versuche.", "The password was wrong. {0} more tries.", left)
                : T("Das Kennwort war falsch.", "The password was wrong."), InfoSeverity.Error);
        }
        else
        {
            error.Hide();
        }

        var field = new MatFormField { Label = T("Kennwort", "Password"), Content = _input, Margin = new Thickness(0, 0, 0, 18) };
        Content = new StackPanel { Margin = new Thickness(24, 22), Children = { heading, text, error, field, new ActionBar { Children = { confirm, cancel } } } };
        Opened += (_, _) =>
        {
            Current = this;
            _input.Focus();
        };
        Closed += (_, _) => Current = Current == this ? null : Current;
    }

    /// <summary>The question shown now (tests answer it).</summary>
    internal static PasswordDialog? Current { get; private set; }

    /// <summary>Answers as the buttons would (tests); null: cancel.</summary>
    internal void Answer(string? text)
    {
        _answer = text;
        Close();
    }

    /// <summary>The password typed; null when cancelled.</summary>
    public static async Task<string?> AskAsync(Window? owner, string computer, DeskPasswordPrompt prompt)
    {
        var dialog = new PasswordDialog(computer, prompt);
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

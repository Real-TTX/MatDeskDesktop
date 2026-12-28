using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Mat.Remote.Contracts.Desk;
using MatDesktop;
using MatDesk.Controls;
using MatDesk.Core.Business;
using MatDesk.Core.Models;

namespace MatDesk.Dialogs;

/// <summary>
/// Step 14 A: "Einstellungen für &lt;Computer&gt;" - the profile of the computer and its own settings (<see cref="ConnectionSettingsEditor"/>: every row "wie Profil (…)" until it is
/// changed, with a reset). Opened from the menu of an entry of "Meine Computer" and from the session bar. Saves on the server (<see cref="MyComputers.SaveSettingsAsync"/>); a
/// refusal stays in the dialog. Enter saves, Esc cancels.
/// </summary>
public sealed class ComputerSettingsDialog : MatWindow
{
    private readonly ComboBox _profile = new() { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, MinWidth = 240 };
    private readonly ConnectionSettingsEditor _editor = new();
    private readonly InfoBar _message = new() { Margin = new Thickness(0, 0, 0, 10) };
    private readonly MyComputer _computer;
    private readonly List<Guid?> _profiles = [];
    private readonly DeskSavedComputer _shape;
    private bool _saved;

    private ComputerSettingsDialog(MyComputer computer)
    {
        _computer = computer;
        Title = DeskSettingsWords.Say("settingsFor", computer.Name);
        Width = 560;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.Use(BackgroundProperty, "Mat.Surface");

        var list = DeskComputerBooks.Of(computer.ServerId);
        _shape = (computer.SavedId is { } id ? list?.Computers.FirstOrDefault(item => item.Id == id) : null)
            ?? new DeskSavedComputer(Guid.Empty, computer.DeskId, computer.Name, computer.FromServerList ? computer.GroupId : null, null, computer.ProfileId, computer.Settings);

        // the profile: first what the computer gets without one of its own (its group's, else the default), then every profile of the account
        var entries = new List<string> { Automatic(list) };
        _profiles.Add(null);
        foreach (var profile in DeskComputerBooks.Profiles(computer.ServerId))
        {
            entries.Add(profile.IsDefault ? $"{profile.Name} ({DeskSettingsWords.Say("defaultProfile")})" : profile.Name);
            _profiles.Add(profile.Id);
        }

        _profile.ItemsSource = entries;
        _profile.SelectedIndex = Math.Max(0, _profiles.IndexOf(_shape.ProfileId));
        AutomationProperties.SetName(_profile, DeskSettingsWords.Say("profile"));
        _profile.SelectionChanged += (_, _) => _editor.SetBelow(Below());
        _editor.OffersAllMonitors = DeskComputerBooks.TakesAllMonitors(computer.ServerId);
        _editor.Show(_shape.Settings, Below());

        var save = new Button { Content = new IconLabel { Icon = "save", Text = DeskSettingsWords.Say("save") }, IsDefault = true, Theme = Ui.Theme("MatButton.Primary") };
        save.Click += async (_, _) => await SaveAsync();
        var cancel = new Button { Content = new IconLabel { Icon = "x", Text = DeskSettingsWords.Say("cancel") }, IsCancel = true };
        cancel.Click += (_, _) => Close();

        var heading = new TextBlock { Text = Title, FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 4), TextWrapping = TextWrapping.Wrap };
        var sub = new TextBlock { Text = $"{computer.FormattedId} · {computer.ServerName}", Margin = new Thickness(0, 0, 0, 8) }.Themed("MatText.Muted");
        var hint = new TextBlock { Text = DeskSettingsWords.Say("settingsHint"), TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 0, 0, 14) }.Themed("MatText.Muted");
        var profileRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12, Margin = new Thickness(0, 0, 0, 12) };
        profileRow.Children.Add(new TextBlock { Text = DeskSettingsWords.Say("profile"), MinWidth = 130, FontWeight = FontWeight.SemiBold, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
        profileRow.Children.Add(Ui.Cell(_profile, 0, 1));
        // the same width as the reset buttons of the rows, so that the choices stand in one column
        profileRow.Children.Add(Ui.Cell(new Border { Width = 32 }, 0, 2));
        Content = new ScrollViewer
        {
            MaxHeight = 760,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new StackPanel
            {
                Margin = new Thickness(24, 22),
                Children = { heading, sub, hint, _message, profileRow, Ui.Line(new Thickness(0, 0, 0, 12)), _editor, new ActionBar { Margin = new Thickness(0, 18, 0, 0), Children = { save, cancel } } },
            },
        };
        Opened += (_, _) =>
        {
            Current = this;
            _profile.Focus();
        };
        Closed += (_, _) => Current = Current == this ? null : Current;
    }

    /// <summary>The dialog shown now (tests).</summary>
    internal static ComputerSettingsDialog? Current { get; private set; }

    /// <summary>The editor of the rows (tests).</summary>
    internal ConnectionSettingsEditor Editor => _editor;

    /// <summary>The choice of the profile (tests).</summary>
    internal ComboBox ProfileChoice => _profile;

    /// <summary>What went wrong saving (tests).</summary>
    internal string MessageText => _message.IsVisible ? _message.Text ?? "" : "";

    /// <summary>Saves as the button would (tests).</summary>
    internal Task SaveForTestsAsync() => SaveAsync();

    /// <summary>Shows the dialog; true when something was saved.</summary>
    public static async Task<bool> ShowAsync(Window? owner, MyComputer computer)
    {
        var dialog = new ComputerSettingsDialog(computer);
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

        return dialog._saved;
    }

    private Guid? ChosenProfile => _profile.SelectedIndex > 0 && _profile.SelectedIndex < _profiles.Count ? _profiles[_profile.SelectedIndex] : null;

    // What counts under the computer's own settings with the profile chosen now - completed by the app's own values.
    private DeskConnectionSettings Below() =>
        DeskComputerBooks.BelowOwn(_computer.ServerId, _shape, ChosenProfile).Over(DeskConnectionChoices.AppDefaults(SettingsService.Get()));

    private string Automatic(DeskComputerList? list)
    {
        var group = _shape.GroupId is { } groupId ? list?.Groups.FirstOrDefault(item => item.Id == groupId) : null;
        if (group?.ProfileId is { } fromGroup && list?.Profiles.FirstOrDefault(item => item.Id == fromGroup) is { } groupProfile)
        {
            return DeskSettingsWords.Say("profileFromGroup", groupProfile.Name);
        }

        return list?.Profiles.FirstOrDefault(item => item.IsDefault) is { } standard ? DeskSettingsWords.Say("profileFromDefault", standard.Name) : DeskSettingsWords.Say("profileNone");
    }

    private async Task SaveAsync()
    {
        _message.Hide();
        try
        {
            await MyComputers.SaveSettingsAsync(_computer, ChosenProfile, _editor.Value);
            _saved = true;
            Close();
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }
}

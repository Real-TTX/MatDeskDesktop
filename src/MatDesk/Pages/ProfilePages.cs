using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Mat.Remote.Contracts.Desk;
using MatDesktop;
using MatDesk.Controls;
using MatDesk.Core.Business;
using MatDesk.Core.Models;
using MatDesk.Dialogs;

namespace MatDesk.Pages;

/// <summary>
/// Step 14 A, "Einstellungen › Profile": the named profiles of a server account whose server keeps the saved computers (feature <c>computers</c>; the browser uses the same ones). A list -
/// name, "Standard", what the profile sets - and Neues Profil, Bearbeiten, Als Standard / Nicht mehr Standard, Löschen; the server is chosen above the list when there are several.
/// Without such a server the page says why there is nothing.
/// </summary>
public sealed class ProfilesPanel : UserControl
{
    private readonly ComboBox _server = new() { MinWidth = 260 };
    private readonly ListBox _list = new();
    private readonly InfoBar _message = new();
    private readonly ContentControl _empty = new();
    private readonly StackPanel _serverRow;
    private readonly ActionBar _actions;
    private readonly Button _new = Ui.Button("plus", DeskSettingsWords.Say("newProfile"), "MatButton.Primary");
    private readonly Button _edit = Ui.Button("edit", DeskSettingsWords.Say("editProfile"));
    private readonly Button _default = Ui.Button("star", DeskSettingsWords.Say("makeDefault"));
    private readonly Button _delete = Ui.Button("trash", DeskSettingsWords.Say("delete"), "MatButton.Danger");
    private bool _filling;

    public ProfilesPanel()
    {
        _list.Themed("MatList");
        _list.ItemContainerTheme = Ui.Theme("MatCardRow");
        _list.Classes.Add(Look.DeskLook.CardList);
        _list.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<DeskProfile>((item, _) => item is null ? new Panel() : Row(item), supportsRecycling: false);
        AutomationProperties.SetName(_list, DeskSettingsWords.Say("profiles"));
        AutomationProperties.SetName(_server, DeskSettingsWords.Say("profilesServer"));
        _list.SelectionChanged += (_, _) => ApplyButtons();
        _list.DoubleTapped += (_, _) => EditSelected();
        _server.SelectionChanged += (_, _) =>
        {
            if (!_filling)
            {
                Refresh();
            }
        };

        _actions = new ActionBar { Margin = new Thickness(0, 12, 0, 0), Children = { _new, _edit, _default, _delete } };
        ActionBar.SetSeparated(_delete, true);
        _new.Click += (_, _) =>
        {
            if (Account is { } account)
            {
                Ui.MainOf(this)?.ShowProfileForm(account.Id, null);
            }
        };
        _edit.Click += (_, _) => EditSelected();
        _default.Click += async (_, _) => await ToggleDefaultAsync();
        _delete.Click += async (_, _) => await DeleteSelectedAsync();

        _serverRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Margin = new Thickness(0, 0, 0, 12),
            Children = { new TextBlock { Text = DeskSettingsWords.Say("profilesServer"), VerticalAlignment = VerticalAlignment.Center }, _server },
        };
        Content = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = DeskSettingsWords.Say("profilesHint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) }.Themed("MatText.Muted"),
                _message,
                _serverRow,
                new Panel { MinHeight = 120, Children = { _list, _empty } },
                _actions,
            },
        };
        Ui.WhileShown(this, () =>
        {
            DeskComputerBooks.Changed += OnChanged;
            SettingsService.Changed += OnSettingsChanged;
        }, () =>
        {
            DeskComputerBooks.Changed -= OnChanged;
            SettingsService.Changed -= OnSettingsChanged;
        }, () =>
        {
            Refresh();
            _ = ReadAgainAsync();
        });
    }

    public ListBox List => _list;

    public ComboBox ServerChoice => _server;

    public InfoBar Message => _message;

    public Button NewButton => _new;

    public Button EditButton => _edit;

    public Button DefaultButton => _default;

    public Button DeleteButton => _delete;

    /// <summary>The words of the empty page (tests).</summary>
    public string EmptyText => _empty.IsVisible && _empty.Content is EmptyState state ? state.Title : "";

    public DeskServerAccount? Account => _server.SelectedItem as DeskServerAccount;

    public DeskProfile? Selected => _list.SelectedItem as DeskProfile;

    public void ShowMessage(string text, InfoSeverity severity) => _message.Show(text, severity);

    /// <summary>Shows the profiles as the servers answered last (no request).</summary>
    public void Refresh()
    {
        var accounts = DeskServers.Accounts().Where(account => DeskComputerBooks.KeepsList(account.Id)).OrderBy(account => account.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var chosen = Account?.Id;
        _filling = true;
        _server.ItemsSource = accounts;
        _server.DisplayMemberBinding = new Avalonia.Data.Binding(nameof(DeskServerAccount.Name));
        _server.SelectedItem = accounts.FirstOrDefault(account => account.Id == chosen) ?? accounts.FirstOrDefault(account => account.Id == DeskServers.Default()?.Id) ?? accounts.FirstOrDefault();
        _filling = false;
        _serverRow.IsVisible = accounts.Count > 1;

        var selected = Selected?.Id;
        var profiles = Account is { } account ? DeskComputerBooks.Profiles(account.Id) : [];
        Ui.ShowItems(_list, profiles, profiles.FirstOrDefault(profile => profile.Id == selected) ?? profiles.FirstOrDefault());
        _list.IsVisible = profiles.Count > 0;
        _empty.IsVisible = profiles.Count == 0;
        _empty.Content = accounts.Count == 0
            ? new EmptyState("layers", T("Keine Profile", "No profiles"), DeskSettingsWords.Say("profilesNoServer"))
            : new EmptyState("layers", T("Noch kein Profil", "No profile yet"), F("Lege ein Profil an, zum Beispiel „Nur schauen, wenig Bandbreite“ – es steht dann bei „{0}“ für alle deine Computer und im Browser bereit.", "Create a profile, for example “Just watch, low bandwidth” – it is then available on “{0}” for all your computers and in the browser.", Account?.Name));
        _new.IsVisible = _edit.IsVisible = _default.IsVisible = _delete.IsVisible = accounts.Count > 0;
        ApplyButtons();
    }

    // The servers are asked in the background; what they answer comes back through DeskComputerBooks.Changed.
    private async Task ReadAgainAsync()
    {
        var problems = await DeskComputerBooks.RefreshAllAsync();
        if (problems.Count > 0)
        {
            Ui.Post(() => _message.Show(string.Join(" ", problems.Values), InfoSeverity.Warning));
        }
    }

    private void OnChanged() => Ui.Post(Refresh);

    private void OnSettingsChanged(object? sender, AppSettings settings) => Ui.Post(Refresh);

    private void ApplyButtons()
    {
        var allowed = !AccessPolicy.IsConfigurationLocked && Account?.IsSignedIn == true;
        var profile = Selected;
        _new.IsEnabled = allowed;
        _edit.IsEnabled = profile is not null;
        _default.IsEnabled = allowed && profile is not null;
        _default.Content = new IconLabel { Icon = "star", Text = DeskSettingsWords.Say(profile?.IsDefault == true ? "noDefault" : "makeDefault") };
        _delete.IsEnabled = allowed && profile is not null;
    }

    private void EditSelected()
    {
        if (Account is { } account && Selected is { } profile)
        {
            Ui.MainOf(this)?.ShowProfileForm(account.Id, profile.Id);
        }
    }

    private async Task ToggleDefaultAsync()
    {
        if (Account is not { } account || Selected is not { } profile)
        {
            return;
        }

        try
        {
            await DeskComputerBooks.SetDefaultProfileAsync(account.Id, profile.IsDefault ? null : profile.Id);
            _message.Show(profile.IsDefault ? F("„{0}“ ist nicht mehr das Standardprofil.", "“{0}” is no longer the default profile.", profile.Name) : F("„{0}“ ist jetzt das Standardprofil.", "“{0}” is now the default profile.", profile.Name), InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private async Task DeleteSelectedAsync()
    {
        if (Account is not { } account || Selected is not { } profile)
        {
            return;
        }

        if (await ProfileForm.DeleteAsync(this, account.Id, profile, _message.Show))
        {
            Refresh();
        }
    }

    private static Control Row(DeskProfile profile)
    {
        var title = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children = { new TextBlock { Text = profile.Name, FontWeight = FontWeight.SemiBold, FontSize = MatTokens.Type.FsLg, TextTrimming = TextTrimming.CharacterEllipsis } },
        };
        if (profile.IsDefault)
        {
            title.Children.Add(new StatePill(DeskSettingsWords.Say("defaultProfile"), "star", Tone.Accent));
        }

        var text = new StackPanel
        {
            Margin = new Thickness(16, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 3,
            Children = { title, new TextBlock { Text = Summary(profile.Settings), TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.Muted") },
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), MinHeight = 52 };
        row.Children.Add(Ui.IconTile("layers", 44, 22));
        row.Children.Add(Ui.Cell(text, 0, 1));
        AutomationProperties.SetName(row, profile.Name);
        return row;
    }

    /// <summary>What a profile sets, in one line ("Nur ansehen · Qualität: Niedrig · Ton: An"); "nichts festgelegt" when nothing.</summary>
    public static string Summary(DeskConnectionSettings? settings)
    {
        if (settings is null)
        {
            return T("nichts festgelegt", "nothing set");
        }

        var parts = new List<string>();
        void Add(string field, object? value)
        {
            if (value is not null)
            {
                parts.Add($"{DeskSettingsWords.Say(field)}: {DeskSettingsWords.Value(field, value)}");
            }
        }

        Add("mode", settings.Mode);
        Add("monitor", settings.Monitor);
        Add("resolution", settings.Resolution);
        Add("quality", settings.Quality);
        Add("picture", settings.Picture);
        Add("clipboard", settings.Clipboard);
        Add("sound", settings.Sound);
        Add("files", settings.Files);
        Add("fullScreen", settings.FullScreen);
        if (settings.Usb is { Count: > 0 } usb)
        {
            parts.Add($"{DeskSettingsWords.Say("usb")}: {usb.Count}");
        }

        return parts.Count == 0 ? T("nichts festgelegt", "nothing set") : string.Join(" · ", parts);
    }
}

/// <summary>
/// Step 14 A: a profile, new or to change - its name, whether it is the default, and its settings (the same <see cref="ConnectionSettingsEditor"/> as for a computer; an unchanged row
/// stands on the default profile, the default profile's on the app). Speichern, Zurück, Löschen.
/// </summary>
public sealed class ProfileForm : UserControl
{
    private readonly EditLayout _layout = new();
    private readonly TextBox _name = new() { Watermark = T("Wartung mit Dongle", "Maintenance with dongle") };
    private readonly ToggleSwitch _isDefault = new() { OnContent = "", OffContent = "" };
    private readonly ConnectionSettingsEditor _editor = new();
    private Guid _accountId;
    private DeskProfile? _existing;

    public ProfileForm()
    {
        AutomationProperties.SetName(_name, DeskSettingsWords.Say("profileName"));
        AutomationProperties.SetName(_isDefault, DeskSettingsWords.Say("defaultProfile"));
        var general = _layout.AddTab(DeskSettingsWords.Say("profile"));
        EditLayout.ColumnOf(general).Children.AddRange(
        [
            _layout.Fields.Add(nameof(DeskProfile.Name), DeskSettingsWords.Say("profileName"), _name, F("1 bis {0} Zeichen.", "1 to {0} characters.", DeskComputerLimits.MaxName), general),
            FormFields.Row(DeskSettingsWords.Say("defaultProfile"), T("Gilt für jeden Computer, der kein eigenes Profil hat (und dessen Gruppe keins hat).", "Applies to every computer that has no profile of its own (and whose group has none)."), _isDefault),
            new Border { Margin = new Thickness(0, 12, 0, 0), Child = _editor },
        ]);
        _isDefault.IsCheckedChanged += (_, _) => _editor.SetBelow(Below(), InheritKey());
        _layout.Save.Click += async (_, _) =>
        {
            DeskProfile? saved = null;
            if (await _layout.RunAsync(async () => saved = await DeskComputerBooks.SaveProfileAsync(_accountId, Draft())))
            {
                Closed?.Invoke(F("Profil „{0}“ wurde gespeichert.", "Profile “{0}” was saved.", saved!.Name));
            }
        };
        _layout.Back.Click += (_, _) => Closed?.Invoke(null);
        _layout.Delete.Click += async (_, _) =>
        {
            if (_existing is { } profile && await DeleteAsync(this, _accountId, profile, _layout.Message.Show))
            {
                Closed?.Invoke(F("Profil „{0}“ wurde gelöscht.", "Profile “{0}” was deleted.", profile.Name));
            }
        };
        Content = _layout;
    }

    /// <summary>The form is done (saved, deleted, back): the message for the page it returns to, or null.</summary>
    public Action<string?>? Closed { get; set; }

    public EditLayout Layout => _layout;

    public TextBox NameBox => _name;

    public ToggleSwitch DefaultSwitch => _isDefault;

    public ConnectionSettingsEditor Editor => _editor;

    public void Load(Guid accountId, Guid? profileId)
    {
        _layout.Reset();
        _accountId = accountId;
        _existing = profileId is { } id ? DeskComputerBooks.Of(accountId)?.Profiles.FirstOrDefault(profile => profile.Id == id) : null;
        _name.Text = _existing?.Name ?? "";
        _isDefault.IsChecked = _existing?.IsDefault == true;
        _editor.OffersAllMonitors = DeskComputerBooks.TakesAllMonitors(accountId);
        _editor.Show(_existing?.Settings, Below(), InheritKey());
        _layout.SetHead("layers", _existing?.Name ?? DeskSettingsWords.Say("newProfile"), DeskServers.Find(accountId)?.Name ?? "");
        _layout.Delete.IsVisible = _existing is not null;
        _layout.Save.IsEnabled = _layout.Delete.IsEnabled = !AccessPolicy.IsConfigurationLocked;
    }

    /// <summary>Asks and deletes a profile; true when it is gone.</summary>
    public static async Task<bool> DeleteAsync(Control owner, Guid accountId, DeskProfile profile, Action<string, InfoSeverity> show)
    {
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(owner), DeskSettingsWords.Say("deleteProfile"), DeskSettingsWords.Say("deleteProfileText", profile.Name), DeskSettingsWords.Say("delete"), isDestructive: true))
        {
            return false;
        }

        try
        {
            await DeskComputerBooks.DeleteProfileAsync(accountId, profile.Id);
            show(F("Profil „{0}“ wurde gelöscht.", "Profile “{0}” was deleted.", profile.Name), InfoSeverity.Success);
            return true;
        }
        catch (BusinessException exception)
        {
            show(exception.Message, InfoSeverity.Error);
            return false;
        }
    }

    private DeskProfile Draft() => new(_existing?.Id ?? Guid.NewGuid(), _name.Text ?? "", _editor.Value ?? DeskConnectionSettings.Empty, _isDefault.IsChecked == true);

    // the default profile stands on the app; another one on the default profile (when there is one)
    private bool StandsOnApp() => _isDefault.IsChecked == true || DeskComputerBooks.Of(_accountId)?.Profiles.Any(profile => profile.IsDefault && profile.Id != _existing?.Id) != true;

    private string InheritKey() => StandsOnApp() ? "likeApp" : "likeDefault";

    private DeskConnectionSettings Below() =>
        (StandsOnApp() ? DeskConnectionSettings.Empty : DeskComputerBooks.BelowProfile(_accountId, _existing ?? new DeskProfile(Guid.Empty, "", DeskConnectionSettings.Empty)))
            .Over(DeskConnectionChoices.AppDefaults(SettingsService.Get()));
}

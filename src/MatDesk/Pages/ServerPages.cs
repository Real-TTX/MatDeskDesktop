using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using MatDesk.Controls;
using MatDesk.Core.Business;
using MatDesk.Core.Models;
using MatDesk.Dialogs;

namespace MatDesk.Pages;

/// <summary>
/// "Einstellungen › Server": the desk servers this computer knows (Matgate, MatDesk). Each row: name, address, kind and version, who is
/// signed in; the default one is marked. Below: Server hinzufügen, Bearbeiten, Anmelden / Abmelden, Als Standard, Entfernen.
/// </summary>
public sealed class ServersPanel : UserControl
{
    private readonly ListBox _list = new();
    private readonly InfoBar _message = new();
    private readonly InfoBar _policy = new();
    private readonly ContentControl _empty = new();
    private readonly Button _new = Ui.Button("plus", T("Server hinzufügen", "Add server"), "MatButton.Primary");
    private readonly Button _edit = Ui.Button("edit", T("Bearbeiten", "Edit"));
    private readonly Button _signIn = Ui.Button("login", T("Anmelden", "Sign in"));
    private readonly Button _default = Ui.Button("star", T("Als Standard", "Make default"));
    private readonly Button _delete = Ui.Button("trash", T("Entfernen", "Remove"), "MatButton.Danger");

    public ServersPanel()
    {
        _list.Themed("MatList");
        _list.ItemContainerTheme = Ui.Theme("MatCardRow");
        _list.Classes.Add(Look.DeskLook.CardList);
        _list.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<DeskServerAccount>((item, _) => item is null ? new Panel() : Row(item), supportsRecycling: false);
        AutomationProperties.SetName(_list, "Server");
        _list.SelectionChanged += (_, _) => ApplyButtons();
        _list.DoubleTapped += (_, _) => EditSelected();

        var actions = new ActionBar { Margin = new Thickness(0, 12, 0, 0), Children = { _new, _edit, _signIn, _default, _delete } };
        ActionBar.SetSeparated(_delete, true);
        _new.Click += (_, _) => Ui.MainOf(this)?.ShowServerForm(null);
        _edit.Click += (_, _) => EditSelected();
        _signIn.Click += async (_, _) =>
        {
            if (Selected is { } account)
            {
                await ServerForm.SignInOrOutAsync(this, account, _message.Show);
            }
        };
        _default.Click += (_, _) =>
        {
            if (Selected is { } account)
            {
                try
                {
                    DeskServers.SetDefault(account.Id);
                    _message.Show(F("„{0}“ ist jetzt der Standard.", "“{0}” is now the default.", account.Name), InfoSeverity.Success);
                }
                catch (BusinessException exception)
                {
                    _message.Show(exception.Message, InfoSeverity.Error);
                }
            }
        };
        _delete.Click += async (_, _) =>
        {
            if (Selected is { } account)
            {
                await ServerForm.DeleteAsync(this, account, _message.Show);
            }
        };

        Content = new StackPanel
        {
            Children =
            {
                _policy,
                _message,
                new Panel { MinHeight = 120, Children = { _list, _empty } },
                actions,
            },
        };
        Ui.WhileShown(this, () => SettingsService.Changed += OnChanged, () => SettingsService.Changed -= OnChanged, Refresh);
    }

    public ListBox List => _list;

    public InfoBar Message => _message;

    public DeskServerAccount? Selected => _list.SelectedItem as DeskServerAccount;

    public void ShowMessage(string text, InfoSeverity severity) => _message.Show(text, severity);

    public void Refresh()
    {
        var locked = AccessPolicy.IsConfigurationLocked;
        if (AccessPolicy.AreServersDisabled)
        {
            _policy.Show(T("Von deiner Organisation festgelegt: Server einrichten und anmelden ist ausgeschaltet (Richtlinie DisableServers).", "Set by your organization: setting up servers and signing in is turned off (policy DisableServers)."), InfoSeverity.Info);
        }
        else if (locked)
        {
            _policy.Show(T("Von deiner Organisation festgelegt: Server lassen sich hier nicht anlegen oder ändern (Richtlinie LockConfiguration).", "Set by your organization: servers can’t be added or changed here (policy LockConfiguration)."), InfoSeverity.Info);
        }
        else
        {
            _policy.Hide();
        }

        var selected = Selected?.Id;
        var accounts = DeskServers.Accounts().OrderBy(account => account.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        Ui.ShowItems(_list, accounts, accounts.FirstOrDefault(account => account.Id == selected) ?? accounts.FirstOrDefault());
        _list.IsVisible = accounts.Count > 0;
        _empty.IsVisible = accounts.Count == 0;
        _empty.Content = new EmptyState("server", T("Noch kein Server", "No server yet"), T("Diese App verbindet über einen Server: MatGate oder einen MatDesk-Server. Trag hier die Adresse deines Servers ein.", "This app connects through a server: MatGate or a MatDesk server. Enter the address of your server here."), NewButton());
        ApplyButtons();
    }

    private Button NewButton()
    {
        var button = Ui.Button("plus", T("Server hinzufügen", "Add server"), "MatButton.Primary");
        button.IsEnabled = !AccessPolicy.IsConfigurationLocked && !AccessPolicy.AreServersDisabled;
        button.Click += (_, _) => Ui.MainOf(this)?.ShowServerForm(null);
        return button;
    }

    private void EditSelected()
    {
        if (Selected is { } account)
        {
            Ui.MainOf(this)?.ShowServerForm(account.Id);
        }
    }

    private void OnChanged(object? sender, AppSettings settings) => Ui.Post(Refresh);

    private void ApplyButtons()
    {
        var account = Selected;
        var allowed = !AccessPolicy.IsConfigurationLocked && !AccessPolicy.AreServersDisabled;
        _new.IsEnabled = allowed;
        _edit.IsEnabled = account is not null;
        _signIn.IsEnabled = account is not null && !AccessPolicy.AreServersDisabled;
        _signIn.Content = new IconLabel { Icon = account?.IsSignedIn == true ? "logout" : "login", Text = account?.IsSignedIn == true ? T("Abmelden", "Sign out") : T("Anmelden", "Sign in") };
        _default.IsEnabled = account is not null && !AccessPolicy.IsConfigurationLocked && DeskServers.Default()?.Id != account.Id;
        // the built-in master cannot be removed: no "Entfernen" for it (hide what does not apply)
        _delete.IsVisible = !DeskServers.IsMaster(account);
        _delete.IsEnabled = account is not null && !AccessPolicy.IsConfigurationLocked;
    }

    private static Control Row(DeskServerAccount account)
    {
        var isDefault = DeskServers.Default()?.Id == account.Id;
        var details = new List<string> { account.ServerUrl };
        if (account.Kind.Length > 0)
        {
            details.Add(account.Version.Length > 0 ? $"{DeskServers.DisplayKind(account.Kind)} {account.Version}" : DeskServers.DisplayKind(account.Kind));
        }

        if (account.IsSignedIn)
        {
            details.Add(account.DisplayName.Length > 0 && account.DisplayName != account.UserName ? $"{account.DisplayName} ({account.UserName})" : account.UserName);
        }

        var title = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children = { new TextBlock { Text = account.Name, FontWeight = FontWeight.SemiBold, FontSize = MatTokens.Type.FsLg, TextTrimming = TextTrimming.CharacterEllipsis } },
        };
        if (DeskServers.IsMaster(account))
        {
            var fixedPill = new StatePill(T("Hauptserver", "Master server"), "pin", Tone.Info);
            ToolTip.SetTip(fixedPill, T("Fest eingebaut: diese App und QuickDesk kennen diesen Server immer. Er lässt sich umbenennen, aber nicht entfernen.", "Built in: this app and QuickDesk always know this server. It can be renamed but not removed."));
            title.Children.Add(fixedPill);
        }

        if (isDefault)
        {
            title.Children.Add(new StatePill(T("Standard", "Default"), "star", Tone.Accent));
        }

        var text = new StackPanel
        {
            Margin = new Thickness(16, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 3,
            Children = { title, new TextBlock { Text = string.Join(" · ", details), TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.Muted") },
        };
        var state = account.IsSignedIn
            ? new StatePill(T("Angemeldet", "Signed in"), "check", Tone.Success)
            : new StatePill(T("Nicht angemeldet", "Not signed in"), "help-circle", Tone.Muted);
        ToolTip.SetTip(state, account.LastChecked is { } at ? F("Zuletzt geprüft {0}", "Last checked {0}", Formats.When(at)) : null);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), MinHeight = 52 };
        row.Children.Add(Ui.IconTile("server", 44, 22));
        row.Children.Add(Ui.Cell(text, 0, 1));
        row.Children.Add(Ui.Cell(state, 0, 2));
        return row;
    }
}

/// <summary>
/// Add / edit a server: name, address (the server must speak the Desk-API v1: asked when saving), sign-in. Buttons: Speichern,
/// Anmelden / Abmelden, Prüfen, Zurück … Entfernen.
/// </summary>
public sealed class ServerForm : UserControl
{
    private readonly EditLayout _layout = new();
    private readonly TextBox _name = new() { Watermark = T("Support Büro", "Support office") };
    private readonly TextBox _url = new() { Watermark = "https://desk.example.com" };
    private readonly TextBlock _signInState = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _signIn = Ui.Button("login", T("Anmelden", "Sign in"));
    private readonly Button _check = Ui.Button("plug", T("Prüfen", "Check"));
    private static string UrlHint => T("Die Adresse des Servers (MatGate oder MatDesk), zum Beispiel https://desk.example.com.", "The address of the server (MatGate or MatDesk), for example https://desk.example.com.");
    private readonly MatFormField _urlField;
    private DeskServerAccount? _existing;

    public ServerForm()
    {
        AutomationProperties.SetName(_name, T("Name", "Name"));
        AutomationProperties.SetName(_url, T("Adresse", "Address"));
        var general = _layout.AddTab(T("Allgemein", "General"));
        EditLayout.ColumnOf(general).Children.AddRange(
        [
            _layout.Fields.Add(nameof(DeskServerAccount.Name), T("Name", "Name"), _name, T("Leer: der Name, den der Server selbst meldet.", "Empty: the name the server reports itself."), general),
            _urlField = _layout.Fields.Add(nameof(DeskServerAccount.ServerUrl), T("Adresse", "Address"), _url, UrlHint, general),
            FormFields.Row(T("Anmeldung", "Sign-in"), T("Anmelden öffnet den Server im Browser: dort meldest du dich wie gewohnt an und lässt diese App auf diesem Computer zu. Abmelden geht auch auf dem Server unter Einstellungen › Sicherheit › Geräte.", "Sign in opens the server in the browser: sign in there as usual and allow this app on this computer. You can also sign out on the server under Settings › Security › Devices."), _signInState, isLast: true),
        ]);

        _layout.Extra.Children.AddRange([_signIn, _check]);
        _signIn.Click += async (_, _) =>
        {
            if (await PersistAsync() is { } account)
            {
                await SignInOrOutAsync(this, account, _layout.Message.Show);
                Load(account.Id);
            }
        };
        _check.Click += async (_, _) =>
        {
            try
            {
                var result = await DeskServers.CheckAsync(_url.Text ?? "");
                _layout.Message.Show(result.Message, result.IsDeskServer ? InfoSeverity.Success : InfoSeverity.Warning);
            }
            catch (BusinessException exception)
            {
                _layout.Fields.ShowError(nameof(DeskServerAccount.ServerUrl), exception.Message);
            }
        };
        _layout.Save.Click += async (_, _) =>
        {
            if (await PersistAsync() is { } saved)
            {
                Closed?.Invoke(F("„{0}“ wurde gespeichert.", "“{0}” was saved.", saved.Name));
            }
        };
        _layout.Back.Click += (_, _) => Closed?.Invoke(null);
        _layout.Delete.Content = new IconLabel { Icon = "trash", Text = T("Entfernen", "Remove") };
        _layout.Delete.Click += async (_, _) =>
        {
            if (_existing is { } account && await DeleteAsync(this, account, _layout.Message.Show))
            {
                Closed?.Invoke(F("„{0}“ wurde entfernt.", "“{0}” was removed.", account.Name));
            }
        };
        Content = _layout;
    }

    /// <summary>The form is done (saved, removed, back): the message for the page it returns to, or null.</summary>
    public Action<string?>? Closed { get; set; }

    public EditLayout Layout => _layout;

    public TextBox NameBox => _name;

    public TextBox UrlBox => _url;

    public void Load(Guid? serverId)
    {
        _layout.Reset();
        _existing = serverId is { } id ? DeskServers.Find(id) : null;
        _name.Text = _existing?.Name ?? "";
        _url.Text = _existing?.ServerUrl ?? "";
        _layout.SetHead("server", _existing?.Name ?? T("Server hinzufügen", "Add server"), _existing?.ServerUrl ?? T("MatGate oder MatDesk", "MatGate or MatDesk"));
        // the built-in master: its address is fixed and it cannot be removed (hide what does not apply); name, sign-in and default work as for every account
        var master = DeskServers.IsMaster(_existing);
        _url.IsReadOnly = master;
        _urlField.Hint = master ? T("Fest eingebaut: der Hauptserver dieser App und von QuickDesk. Die Adresse lässt sich nicht ändern und der Server nicht entfernen – umbenennen geht.", "Built in: the master server of this app and of QuickDesk. The address can’t be changed and the server can’t be removed – renaming works.") : UrlHint;
        _layout.Delete.IsVisible = _existing is not null && !master;
        var allowed = !AccessPolicy.IsConfigurationLocked && !AccessPolicy.AreServersDisabled;
        _layout.Save.IsEnabled = _check.IsEnabled = allowed;
        _signIn.IsEnabled = !AccessPolicy.AreServersDisabled && (allowed || _existing is not null);
        _layout.Delete.IsEnabled = !AccessPolicy.IsConfigurationLocked;
        var signedIn = _existing?.IsSignedIn == true;
        _signIn.Content = new IconLabel { Icon = signedIn ? "logout" : "login", Text = signedIn ? T("Abmelden", "Sign out") : T("Anmelden", "Sign in") };
        _signInState.Text = signedIn
            ? F("Angemeldet als {0} ({1}) – dieser Computer heißt dort „{2}“.", "Signed in as {0} ({1}) – this computer is called “{2}” there.", _existing!.DisplayName.Length > 0 ? _existing.DisplayName : _existing.UserName, _existing.UserName, Core.Infrastructure.AppInfo.MachineName)
            : T("Nicht angemeldet.", "Not signed in.");
    }

    /// <summary>Signs in (browser) or out, with the messages on <paramref name="show"/>.</summary>
    public static async Task SignInOrOutAsync(Control owner, DeskServerAccount account, Action<string, InfoSeverity> show)
    {
        try
        {
            if (account.IsSignedIn)
            {
                if (!await ConfirmDialog.AskAsync(Ui.WindowOf(owner), T("Abmelden?", "Sign out?"),
                        F("Dieser Computer wird bei „{0}“ abgemeldet. Zu anderen PCs verbindest du dann erst nach einer neuen Anmeldung wieder.", "This computer is signed out of “{0}”. You can then connect to other PCs only after signing in again.", account.Name),
                        T("Abmelden", "Sign out")))
                {
                    return;
                }

                await DeskServers.SignOutAsync(account.Id);
                show(F("Bei „{0}“ abgemeldet.", "Signed out of “{0}”.", account.Name), InfoSeverity.Success);
                return;
            }

            show(F("Bitte im Browser bei „{0}“ anmelden und diese App zulassen …", "Please sign in to “{0}” in the browser and allow this app …", account.Name), InfoSeverity.Info);
            var signedIn = await DeskServers.SignInAsync(account.Id, Ui.OpenExternal);
            show(F("Bei „{0}“ angemeldet als {1}.", "Signed in to “{0}” as {1}.", account.Name, signedIn.DisplayName.Length > 0 ? signedIn.DisplayName : signedIn.UserName), InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            show(exception.Message, InfoSeverity.Error);
        }
    }

    public static async Task<bool> DeleteAsync(Control owner, DeskServerAccount account, Action<string, InfoSeverity> show)
    {
        var message = F("„{0}“ wird von diesem Computer entfernt.", "“{0}” is removed from this computer.", account.Name) + (account.IsSignedIn ? T(" Dieser Computer meldet sich dort ab.", " This computer signs out there.") : T(" Auf dem Server selbst ändert sich nichts.", " Nothing changes on the server itself."));
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(owner), T("Server entfernen?", "Remove server?"), message, T("Entfernen", "Remove"), isDestructive: true))
        {
            return false;
        }

        try
        {
            if (account.IsSignedIn)
            {
                await DeskServers.SignOutAsync(account.Id);
            }

            DeskServers.Delete(account.Id);
            show(F("„{0}“ wurde entfernt.", "“{0}” was removed.", account.Name), InfoSeverity.Success);
            return true;
        }
        catch (BusinessException exception)
        {
            show(exception.Message, InfoSeverity.Error);
            return false;
        }
    }

    // Saves the form (a new server needs to exist before it can sign in); null when a field is wrong.
    private async Task<DeskServerAccount?> PersistAsync()
    {
        if (_existing is not null && AccessPolicy.IsConfigurationLocked)
        {
            return _existing;
        }

        DeskServerAccount? saved = null;
        var draft = (_existing ?? new DeskServerAccount()) with { Name = _name.Text ?? "", ServerUrl = _url.Text ?? "" };
        return await _layout.RunAsync(async () => saved = await DeskServers.SaveAsync(draft)) ? _existing = saved : null;
    }
}

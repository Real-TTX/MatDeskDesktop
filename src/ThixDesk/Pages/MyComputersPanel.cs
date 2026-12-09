using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Avalonia.Layout;
using Avalonia.Media;
using Mat.Remote.Contracts.Desk;
using MatDesktop;
using ThixDesk.Controls;
using ThixDesk.Core.Business;
using ThixDesk.Core.Models;
using ThixDesk.Dialogs;
using ThixDesk.Sessions;

namespace ThixDesk.Pages;

/// <summary>
/// "Meine Computer" on the right side of the start page (docs/thixdesk-plan.md, step 11 C): the devices of every signed-in server account (name, fixed ID, system, online, last seen) and the remembered
/// computers (favourites) in one list - merged by (server address, Desk-ID, <see cref="MyComputers"/>) -, in groups that fold, with a search, an order (name / last connected) and "Online zuerst".
/// Per entry: Verbinden (the entry's standard mode, else the page's choice), Steuern, Nur ansehen, Umbenennen, In Gruppe …, Notiz …, Standardmodus …, Merken / Vergessen, Gerät entfernen (a device of this account;
/// the agent removes itself when it is connected) and, in a running QuickDesk session, "Dauerhaften Zugriff anbieten". What the servers said is kept; the list is drawn again at every change of the favourites
/// without asking them. The page that holds it connects (<see cref="ConnectRequested"/>) - it knows the mode choice.
/// </summary>
public sealed class MyComputersPanel : UserControl
{
    private readonly TextBox _search = new() { Watermark = "Suchen: Name, ID, Notiz, Gruppe …", MinWidth = 220 };
    private readonly ComboBox _sort = new() { MinWidth = 170, ItemsSource = new[] { "Nach Name", "Zuletzt verbunden" }, SelectedIndex = 0 };
    private readonly ToggleSwitch _onlineFirst = new() { OnContent = "", OffContent = "" };
    private readonly Button _newGroup = Ui.Button("plus", "Neue Gruppe");
    private readonly Button _refresh = Ui.Button("refresh", "Aktualisieren");
    private readonly StackPanel _sections = new() { Spacing = 4 };
    private readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly InfoBar _problems = new() { Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center };
    private IReadOnlyList<ServerComputers> _answers = [];
    private IReadOnlyList<MyComputer> _computers = [];
    private CancellationTokenSource? _loading;
    private bool _settingControls;
    private string _askedFor = "";

    public MyComputersPanel()
    {
        _hint.Themed("MatText.Muted");
        _count.Themed("MatText.Muted");
        AutomationProperties.SetName(_search, "Computer suchen");
        AutomationProperties.SetName(_sort, "Sortierung");
        AutomationProperties.SetName(_onlineFirst, "Online zuerst");
        AutomationProperties.SetName(_sections, "Meine Computer");
        _search.TextChanged += (_, _) => Render();
        _sort.SelectionChanged += (_, _) =>
        {
            if (!_settingControls)
            {
                SettingsService.Remember(settings => settings with { ComputersSort = _sort.SelectedIndex == 1 ? "recent" : "name" });
                Render();
            }
        };
        _onlineFirst.IsCheckedChanged += (_, _) =>
        {
            if (!_settingControls)
            {
                SettingsService.Remember(settings => settings with { ComputersOnlineFirst = _onlineFirst.IsChecked == true });
                Render();
            }
        };
        _newGroup.Click += async (_, _) => await NewGroupAsync();
        _refresh.Click += (_, _) => _ = LoadAsync();
        ToolTip.SetTip(_newGroup, "Eine Gruppe anlegen (zum Beispiel „Büro“ oder „Kunden“) – sie steht auf allen deinen Computern.");

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        head.Children.Add(Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _newGroup, _refresh } }, Dock.Right));
        head.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { new TextBlock { Text = "Meine Computer", FontWeight = FontWeight.SemiBold, FontSize = MatTokens.Type.FsLg, VerticalAlignment = VerticalAlignment.Center }, _count } });

        var tools = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        tools.Children.Add(new Border { Margin = new Thickness(0, 0, 10, 4), Child = _search });
        tools.Children.Add(new Border { Margin = new Thickness(0, 0, 10, 4), Child = _sort });
        tools.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 0, 4), Children = { _onlineFirst, new TextBlock { Text = "Online zuerst", VerticalAlignment = VerticalAlignment.Center } } });

        Content = new StackPanel { Children = { head, tools, _problems, _sections, _hint } };
        IsVisible = false;
    }

    /// <summary>The page connects: the computer and the mode wanted ("control", "view"), null = the entry's standard mode, else the page's choice.</summary>
    public event Action<MyComputer, string?>? ConnectRequested;

    /// <summary>Something to tell the person (a refusal, "Gemerkt").</summary>
    public event Action<string, InfoSeverity>? Told;

    /// <summary>The mode the page chose (Steuern / Nur ansehen).</summary>
    public Func<string> PageMode { get; set; } = () => DeskModes.Control;

    // ---- for the page and for the tests ----

    public TextBox SearchBox => _search;

    public ComboBox SortChoice => _sort;

    public ToggleSwitch OnlineFirstSwitch => _onlineFirst;

    public Button NewGroupButton => _newGroup;

    public Button RefreshButton => _refresh;

    public Panel SectionsPanel => _sections;

    public InfoBar Problems => _problems;

    /// <summary>The words under the list when there is nothing to show.</summary>
    public string HintText => _hint.IsVisible ? _hint.Text ?? "" : "";

    /// <summary>The computers as merged (tests).</summary>
    public IReadOnlyList<MyComputer> Computers => _computers;

    /// <summary>The sections as drawn now (tests): the group (null = Ohne Gruppe) and its computers in order.</summary>
    public IReadOnlyList<ComputerSection> ShownSections { get; private set; } = [];

    /// <summary>The row of a computer as drawn (tests); null when it is not shown.</summary>
    public Control? RowOf(string deskId) => _sections.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control.Tag is MyComputer computer && computer.DeskId == deskId);

    /// <summary>The button "Verbinden" / "Ansehen" of a row (tests).</summary>
    public Button? ConnectButtonOf(string deskId) => RowOf(deskId)?.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.Tag as string == "connect");

    /// <summary>The menu button of a row (tests).</summary>
    public Button? MenuButtonOf(string deskId) => RowOf(deskId)?.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.Tag as string == "menu");

    /// <summary>The entries of the menu of a row as buttons (tests), made as when the menu opens.</summary>
    public IReadOnlyList<Button> MenuEntriesOf(string deskId) =>
        MenuButtonOf(deskId) is { Flyout: Flyout flyout } && flyout.Content is Panel panel ? [.. panel.Children.OfType<Button>()] : [];

    /// <summary>Raises the opening of the menu of a row (tests): its entries are made for what is true now.</summary>
    public void OpenMenuOf(string deskId)
    {
        if (MenuButtonOf(deskId) is { Flyout: Flyout flyout })
        {
            FillMenu(flyout, _computers.First(computer => computer.DeskId == deskId));
        }
    }

    // ---- loading and drawing ----

    private static string SignedInKey() => string.Join(",", DeskServers.Accounts().Where(account => account.IsSignedIn).Select(account => account.Id.ToString("N")).Order());

    /// <summary>Asks the servers and draws the list. The last call wins when two overlap.</summary>
    public async Task LoadAsync()
    {
        _loading?.Cancel();
        var loading = _loading = new CancellationTokenSource();
        _askedFor = SignedInKey();
        IReadOnlyList<ServerComputers> answers;
        try
        {
            answers = await MyComputers.AskAllAsync(loading.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (loading.IsCancellationRequested)
        {
            return;
        }

        _answers = answers;
        Render();
    }

    /// <summary>Draws the list from what the servers said and the settings now (no request).</summary>
    public void Render()
    {
        var settings = SettingsService.Get();
        if (SignedInKey() != _askedFor)
        {
            // a server was signed in or out: what it knows has to be asked for
            _ = LoadAsync();
        }

        var view = MyComputers.Merge(settings, _answers);
        _computers = view.Computers;
        var any = settings.Servers.Count > 0;
        IsVisible = any;

        _settingControls = true;
        _sort.SelectedIndex = settings.ComputersSort == "recent" ? 1 : 0;
        _onlineFirst.IsChecked = settings.ComputersOnlineFirst;
        _settingControls = false;
        _newGroup.IsEnabled = !AccessPolicy.IsConfigurationLocked;

        if (view.Problems.Count > 0)
        {
            var lines = view.Problems.Select(problem => DeskServers.Find(problem.Key) is { } account ? $"„{account.Name}“: {problem.Value}" : problem.Value);
            _problems.Show("Nicht alle Server haben geantwortet – deren Computer zeigen den Stand, den ThixDesk kennt (online/offline unbekannt). " + string.Join(" ", lines), InfoSeverity.Warning);
        }
        else
        {
            _problems.Hide();
        }

        var query = _search.Text ?? "";
        ShownSections = MyComputers.Sections(settings, _computers, query);
        _sections.Children.Clear();
        var grouped = settings.Groups.Count > 0;
        foreach (var section in ShownSections)
        {
            _sections.Children.Add(SectionHead(section, grouped));
            if (!section.Collapsed)
            {
                foreach (var computer in section.Computers)
                {
                    _sections.Children.Add(Row(computer));
                }
            }
        }

        var shown = ShownSections.Sum(section => section.Computers.Count);
        _count.Text = _computers.Count == 0 ? "" : query.Trim().Length > 0 ? $"{shown} von {_computers.Count}" : _computers.Count == 1 ? "1 Computer" : $"{_computers.Count} Computer";
        var signedIn = settings.Servers.Any(server => server.IsSignedIn);
        _hint.IsVisible = shown == 0;
        _hint.Text = shown > 0 ? "" : query.Trim().Length > 0
            ? "Nichts gefunden."
            : !signedIn
                ? "Melde dich bei einem Server an – dann stehen hier die PCs, die du dort eingerichtet hast, und die, die du dir merkst."
                : "Noch kein Computer. Richte links „Unbeaufsichtigter Zugriff“ für einen PC ein, biete in einer QuickDesk-Sitzung „Dauerhaften Zugriff“ an oder merke dir einen Computer mit „Merken“.";
    }

    // ---- sections ----

    private Control SectionHead(ComputerSection section, bool grouped)
    {
        if (section.Group is null && !grouped)
        {
            return new Panel();
        }

        var group = section.Group;
        var name = group?.Shown ?? "Ohne Gruppe";
        var toggle = new Button { Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new MatIcon { Icon = section.Collapsed ? "chevron-right" : "chevron-down", Size = 16 }, new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center }, new TextBlock { Text = $"({section.Computers.Count})", VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.Muted") } }, HorizontalAlignment = HorizontalAlignment.Left };
        toggle.Tag = group is null ? "group-none" : "group-toggle";
        AutomationProperties.SetName(toggle, $"Gruppe {name} {(section.Collapsed ? "aufklappen" : "zuklappen")}");
        toggle.Click += (_, _) =>
        {
            if (group is not null)
            {
                DeskComputers.SetCollapsed(group.Id, !section.Collapsed);
                Render();
            }
        };
        var head = new DockPanel { Margin = new Thickness(0, 10, 0, 2) };
        if (group is not null)
        {
            var menu = new Button { Content = new MatIcon { Icon = "more-horizontal", Size = 16 }, Tag = "group-menu" };
            AutomationProperties.SetName(menu, $"Gruppe {name}: Aktionen");
            var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight };
            var panel = MenuPanel();
            panel.Children.Add(MenuEntry(flyout, "edit", "Umbenennen …", async () => await RenameGroupAsync(group)));
            panel.Children.Add(MenuEntry(flyout, "arrow-up", "Nach oben", () => MoveGroup(group, -1)));
            panel.Children.Add(MenuEntry(flyout, "arrow-down", "Nach unten", () => MoveGroup(group, 1)));
            panel.Children.Add(MenuEntry(flyout, "trash", "Gruppe löschen", async () => await DeleteGroupAsync(group)));
            flyout.Content = panel;
            menu.Flyout = flyout;
            head.Children.Add(Ui.Docked(menu, Dock.Right));
        }

        head.Children.Add(toggle);
        return head;
    }

    // ---- a row ----

    private Control Row(MyComputer computer)
    {
        var details = new List<string> { computer.FormattedId };
        if (computer.OsName.Length > 0)
        {
            details.Add(computer.OsName);
        }

        details.Add(computer.ServerName);
        details.Add(KindText(computer));
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new TextBlock { Text = computer.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center } } };
        title.Children.Add(StateOf(computer));
        var lines = new StackPanel
        {
            Margin = new Thickness(14, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 2,
            Children =
            {
                title,
                new TextBlock { Text = string.Join(" · ", details), TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12 }.Themed("MatText.Muted"),
                new TextBlock { Text = SeenLine(computer), TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12 }.Themed("MatText.Faint"),
            },
        };
        if (computer.Note is { Length: > 0 } note)
        {
            lines.Children.Add(new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12, FontStyle = FontStyle.Italic }.Themed("MatText.Muted"));
        }

        var mode = EffectiveMode(computer);
        var viewing = mode == DeskModes.View;
        var connect = Ui.Button(viewing ? "eye" : "play", viewing ? "Ansehen" : "Verbinden", computer.Busy ? null : "MatButton.Primary");
        connect.IsEnabled = !computer.Busy;
        connect.Tag = "connect";
        AutomationProperties.SetName(connect, viewing ? $"{computer.Name} ansehen" : $"Mit {computer.Name} verbinden");
        connect.Click += (_, _) => Connect(computer, null);

        var menu = new Button { Content = new MatIcon { Icon = "more-horizontal", Size = 18 }, Tag = "menu" };
        AutomationProperties.SetName(menu, $"{computer.Name}: weitere Aktionen");
        ToolTip.SetTip(menu, "Steuern, Nur ansehen, Umbenennen, Gruppe, Notiz …");
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        flyout.Opening += (_, _) => FillMenu(flyout, computer);
        flyout.Content = MenuPanel();
        FillMenu(flyout, computer);
        menu.Flyout = flyout;

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        if (computer.Busy)
        {
            right.Children.Add(new StatePill(computer.ActiveMode == DeskModes.View ? "Wird angesehen" : computer.ActiveMode == DeskModes.Control ? "Wird gesteuert" : "Besetzt", "users", Tone.Warning));
        }

        right.Children.Add(connect);
        right.Children.Add(menu);

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), MinHeight = 60, Tag = computer, Margin = new Thickness(0, 2) };
        row.Children.Add(Ui.IconTile(computer.Os == "macos" ? "monitor" : "monitor", 38, 19));
        row.Children.Add(Ui.Cell(lines, 0, 1));
        row.Children.Add(Ui.Cell(right, 0, 2));
        AutomationProperties.SetName(row, computer.Name);
        return new Border { Child = row, Padding = new Thickness(10, 4), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Tag = computer }
            .Use(Border.BorderBrushProperty, "Mat.Border").Use(Border.BackgroundProperty, "Mat.Bg");
    }

    private string EffectiveMode(MyComputer computer) => computer.Mode ?? PageMode();

    private static string KindText(MyComputer computer) => computer.Source switch
    {
        ComputerSource.OwnDevice when computer.Origin == DeviceOrigins.QuickDesk => computer.Supporter is { Length: > 0 } who ? $"Gerät (von {who} über QuickDesk eingerichtet)" : "Gerät (über QuickDesk eingerichtet)",
        ComputerSource.OwnDevice when computer.Origin == DeviceOrigins.ThixDesk => "Gerät (mit ThixDesk eingerichtet)",
        ComputerSource.OwnDevice => "Gerät",
        ComputerSource.SharedDevice => "Gerät (über den Server erreichbar)",
        ComputerSource.QuickHost => "QuickDesk",
        _ => "gemerkt",
    };

    private static Control StateOf(MyComputer computer) => computer.Online switch
    {
        true => new StatePill("online", "check", Tone.Success),
        false => new StatePill("offline", "x-circle", Tone.Muted),
        _ => new StatePill("unbekannt", "help-circle", Tone.Muted),
    };

    private static string SeenLine(MyComputer computer)
    {
        var parts = new List<string>();
        if (computer.Online != true && computer.LastSeen is { } seen)
        {
            parts.Add($"zuletzt gesehen {Formats.Ago(seen)}");
        }

        if (computer.LastConnected is { } connected)
        {
            parts.Add($"zuletzt verbunden {Formats.Ago(connected)}");
        }

        if (computer.Mode is { } mode)
        {
            parts.Add($"Standard: {(mode == DeskModes.View ? "Nur ansehen" : "Steuern")}");
        }

        return parts.Count == 0 ? (computer.Online == true ? "nicht verbunden bisher" : "") : string.Join(" · ", parts);
    }

    // ---- the menu of a row ----

    private static StackPanel MenuPanel() => new() { Spacing = 2, MinWidth = 240 };

    private void FillMenu(Flyout flyout, MyComputer computer)
    {
        var panel = flyout.Content as StackPanel ?? MenuPanel();
        flyout.Content = panel;
        panel.Children.Clear();
        panel.Children.Add(MenuEntry(flyout, "play", "Steuern", () => Connect(computer, DeskModes.Control)));
        var view = MenuEntry(flyout, "eye", "Nur ansehen", () => Connect(computer, DeskModes.View));
        view.IsEnabled = computer.ViewMode;
        if (!computer.ViewMode)
        {
            ToolTip.SetTip(view, DeskModeWords.HostCannotView);
        }

        panel.Children.Add(view);
        panel.Children.Add(MenuEntry(flyout, "edit", "Umbenennen …", async () => await RenameAsync(computer)));
        panel.Children.Add(MenuEntry(flyout, "folder", "In Gruppe …", async () => await MoveToGroupAsync(computer)));
        panel.Children.Add(MenuEntry(flyout, "file-text", "Notiz …", async () => await NoteAsync(computer)));
        panel.Children.Add(MenuEntry(flyout, "sliders", "Standardmodus …", async () => await DefaultModeAsync(computer)));
        panel.Children.Add(computer.IsRemembered
            ? MenuEntry(flyout, "x", "Vergessen", () => Forget(computer))
            : MenuEntry(flyout, "star", "Merken", async () => await RememberAsync(computer)));
        if (computer.CanRemoveDevice)
        {
            panel.Children.Add(MenuEntry(flyout, "trash", "Gerät entfernen …", async () => await RemoveDeviceAsync(computer)));
        }

        if (RunningQuickDesk(computer) is not null)
        {
            panel.Children.Add(MenuEntry(flyout, "shield", DeskPermanentWords.Offer, () => OfferPermanent(computer)));
        }
    }

    private static Button MenuEntry(Flyout flyout, string icon, string text, Action action) => MenuEntry(flyout, icon, text, () =>
    {
        action();
        return Task.CompletedTask;
    });

    private static Button MenuEntry(Flyout flyout, string icon, string text, Func<Task> action)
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

    // ---- actions ----

    /// <summary>Connects: <paramref name="mode"/> null = the entry's standard mode, else the page's choice.</summary>
    public void Connect(MyComputer computer, string? mode) => ConnectRequested?.Invoke(computer, mode);

    private Window? Owner => Ui.WindowOf(this);

    private void Tell(string message, InfoSeverity severity) => Told?.Invoke(message, severity);

    private void Run(Action action)
    {
        try
        {
            action();
        }
        catch (BusinessException exception)
        {
            Tell(exception.Message, InfoSeverity.Error);
        }
    }

    public async Task RenameAsync(MyComputer computer)
    {
        var name = await PromptDialog.AskAsync(Owner, "Computer umbenennen", $"Name für {computer.FormattedId}", computer.Name, "Umbenennen");
        if (name is not null)
        {
            Run(() => MyComputers.Rename(computer, name));
        }
    }

    public async Task RememberAsync(MyComputer computer)
    {
        var name = await PromptDialog.AskAsync(Owner, "Als Favorit merken", $"Name für {computer.FormattedId} (zum Beispiel „Büro Frau Müller“)", computer.Name, "Merken");
        if (name is null)
        {
            return;
        }

        Run(() =>
        {
            MyComputers.Remember(computer, name);
            RememberPrompt.Withdraw(computer.ServerId, computer.DeskId);
            Tell("Gemerkt – der Computer steht jetzt auf allen Computern, die mit derselben ThixCloud verbunden sind.", InfoSeverity.Success);
        });
    }

    public void Forget(MyComputer computer) => Run(() =>
    {
        MyComputers.Forget(computer);
        Tell($"{computer.Name} ist vergessen." + (computer.CanRemoveDevice ? " Das Gerät steht weiter in der Liste, solange es beim Server eingerichtet ist." : ""), InfoSeverity.Info);
    });

    /// <summary>"In Gruppe …": a choice of "Ohne Gruppe", the groups and "Neue Gruppe …".</summary>
    public async Task MoveToGroupAsync(MyComputer computer)
    {
        var groups = DeskComputers.Groups();
        var options = new List<string> { "Ohne Gruppe" };
        options.AddRange(groups.Select(group => group.Shown));
        options.Add("Neue Gruppe …");
        var current = computer.GroupId is { } id ? groups.ToList().FindIndex(group => group.Id == id) + 1 : 0;
        var index = await ChoiceDialog.AskAsync(Owner, "In Gruppe", $"Gruppe für {computer.Name}", options, Math.Max(0, current), "Verschieben");
        if (index is not { } chosen)
        {
            return;
        }

        if (chosen == options.Count - 1)
        {
            var name = await PromptDialog.AskAsync(Owner, "Neue Gruppe", "Name der Gruppe", "", "Anlegen");
            if (name is null)
            {
                return;
            }

            Run(() => MyComputers.MoveToGroup(computer, DeskComputers.AddGroup(name).Id));
            return;
        }

        Run(() => MyComputers.MoveToGroup(computer, chosen == 0 ? null : groups[chosen - 1].Id));
    }

    public async Task NoteAsync(MyComputer computer)
    {
        var note = await PromptDialog.AskAsync(Owner, "Notiz", $"Notiz zu {computer.Name} (höchstens {DeskComputers.MaxNoteLength} Zeichen; leer = keine)", computer.Note ?? "", "Speichern");
        if (note is not null)
        {
            Run(() => MyComputers.SetNote(computer, note));
        }
    }

    /// <summary>"Standardmodus …": what "Verbinden" does for this entry - the page's choice, always Steuern, or always Nur ansehen.</summary>
    public async Task DefaultModeAsync(MyComputer computer)
    {
        string[] options = ["Wie die Wahl der Seite (Steuern | Nur ansehen)", "Immer steuern", "Immer nur ansehen"];
        var index = await ChoiceDialog.AskAsync(Owner, "Standardmodus", $"Was „Verbinden“ bei {computer.Name} tut", options, computer.Mode == DeskModes.Control ? 1 : computer.Mode == DeskModes.View ? 2 : 0, "Speichern");
        if (index is { } chosen)
        {
            Run(() => MyComputers.SetMode(computer, chosen == 1 ? DeskModes.Control : chosen == 2 ? DeskModes.View : null));
        }
    }

    public async Task RemoveDeviceAsync(MyComputer computer)
    {
        var yes = await ConfirmDialog.AskAsync(Owner, "Gerät entfernen",
            $"„{computer.Name}“ ({computer.FormattedId}) wird beim Server „{computer.ServerName}“ entfernt. Ist der Agent auf dem PC verbunden, deinstalliert er sich dabei selbst; sonst bleibt er ohne Zugang zurück und lässt sich dort in der Programmliste entfernen. Danach ist der PC nicht mehr ohne Nachfrage erreichbar.",
            "Entfernen", isDestructive: true);
        if (!yes)
        {
            return;
        }

        try
        {
            await MyComputers.RemoveDeviceAsync(computer);
            Tell($"{computer.Name} ist entfernt.", InfoSeverity.Success);
            await LoadAsync();
        }
        catch (BusinessException exception)
        {
            Tell(exception.Message, InfoSeverity.Error);
        }
    }

    // The running session with this computer that can be offered permanent access (a QuickDesk host, the server carries it).
    private static SessionView? RunningQuickDesk(MyComputer computer) =>
        SessionHub.OpenSessions.FirstOrDefault(view => view.Target.ServerId == computer.ServerId && view.Target.DeskId == computer.DeskId && view.OfferPermanentButton.IsVisible);

    /// <summary>"Dauerhaften Zugriff anbieten" for the running QuickDesk session with this computer.</summary>
    public void OfferPermanent(MyComputer computer)
    {
        if (RunningQuickDesk(computer) is not { } view)
        {
            Tell("Dauerhaften Zugriff lässt sich nur in einer laufenden QuickDesk-Sitzung anbieten (und nur, wenn der Server das kann).", InfoSeverity.Warning);
            return;
        }

        SessionHub.Show(view);
        view.OfferPermanentNow();
    }

    // ---- groups ----

    public async Task NewGroupAsync()
    {
        var name = await PromptDialog.AskAsync(Owner, "Neue Gruppe", "Name der Gruppe (zum Beispiel „Büro“)", "", "Anlegen");
        if (name is not null)
        {
            Run(() => DeskComputers.AddGroup(name));
        }
    }

    public async Task RenameGroupAsync(DeskGroup group)
    {
        var name = await PromptDialog.AskAsync(Owner, "Gruppe umbenennen", "Name der Gruppe", group.Name, "Umbenennen");
        if (name is not null)
        {
            Run(() => DeskComputers.RenameGroup(group.Id, name));
        }
    }

    public void MoveGroup(DeskGroup group, int direction) => Run(() => DeskComputers.MoveGroup(group.Id, direction));

    public async Task DeleteGroupAsync(DeskGroup group)
    {
        var yes = await ConfirmDialog.AskAsync(Owner, "Gruppe löschen", $"Die Gruppe „{group.Name}“ wird gelöscht. Die Computer darin bleiben erhalten und stehen danach unter „Ohne Gruppe“.", "Löschen", isDestructive: true);
        if (yes)
        {
            Run(() => DeskComputers.DeleteGroup(group.Id));
        }
    }
}

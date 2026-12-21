using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.VisualTree;
using Avalonia.Layout;
using Avalonia.Media;
using Mat.Remote.Contracts.Desk;
using MatDesktop;
using MatDesk.Look;
using MatDesk.Controls;
using MatDesk.Core.Business;
using MatDesk.Core.Models;
using MatDesk.Dialogs;
using MatDesk.Sessions;

namespace MatDesk.Pages;

/// <summary>
/// "Meine Computer" under the two tiles of the start page, over the whole width (docs/matdesk-plan.md, step 11 C): the devices of every signed-in server account (name, fixed ID, system, online, last seen) and
/// the remembered computers (favourites) in one list - merged by (server address, Desk-ID, <see cref="MyComputers"/>) -, in groups whose narrow heads fold, ONE line per computer (a second small one only for a
/// note). The head has the count, the search, the order and "Online zuerst" (in the menu of the order button), "Neue Gruppe" and "Aktualisieren". On top, while somebody waits, the group "Wartet jetzt": the
/// QuickDesk hosts that wait for this user on the chosen server (the page owns that list, <see cref="AttachWaiting"/>). Per entry: Verbinden (the entry's standard mode, else the page's choice) and "…" with
/// Steuern, Nur ansehen, Umbenennen, In Gruppe …, Notiz …, Standardmodus …, Merken / Vergessen, Gerät entfernen (a device of this account; the agent removes itself when it is connected) and, in a running
/// QuickDesk session, "Dauerhaften Zugriff anbieten". Without a server, without a sign-in or without computers it says so in one line. What the servers said is kept; the list is drawn again at every change of
/// the favourites without asking them. The page that holds it connects (<see cref="ConnectRequested"/>) - it knows the mode choice.
/// </summary>
public sealed class MyComputersPanel : UserControl
{
    /// <summary>The width from which the search stands in the head; below it gets a line of its own.</summary>
    private const double SearchInHeadFrom = 600;

    /// <summary>The width of the list under which its rows give the name the room: the state as its dot, "Verbinden" as its icon (the words are their tips).</summary>
    public const double NarrowRowsBelow = 760;

    private bool _narrowRows;

    private readonly TextBox _search = new() { Watermark = T("Suchen: Name, ID, Notiz, Gruppe …", "Search: name, ID, note, group …"), MinWidth = 120, MaxWidth = 300 };
    private readonly ComboBox _sort = new() { MinWidth = 200, ItemsSource = new[] { T("Nach Name", "By name"), T("Zuletzt verbunden", "Last connected") }, SelectedIndex = 0 };
    private readonly ToggleSwitch _onlineFirst = new() { OnContent = "", OffContent = "" };
    private readonly Button _order = Menus.IconButton("sort", T("Sortierung", "Sort order"), T("Sortierung und „Online zuerst“", "Sort order and “Online first”"));
    private readonly Button _newGroup = Menus.IconButton("folder", T("Neue Gruppe", "New group"), T("Neue Gruppe anlegen (zum Beispiel „Büro“ oder „Kunden“) – sie steht auf allen deinen Computern.", "Create a new group (for example “Office” or “Customers”) – it shows on all your computers."));
    private readonly Button _refresh = Menus.IconButton("refresh", T("Aktualisieren", "Refresh"), T("Die Server noch einmal fragen", "Ask the servers again"));
    private readonly Grid _head = new();
    private readonly StackPanel _tools;
    private readonly StackPanel _title;
    private readonly StackPanel _sections = new();
    private readonly StackPanel _waiting = new() { IsVisible = false };
    private readonly Border _empty = new() { Padding = new Thickness(12, 12), IsVisible = false };
    private readonly TextBlock _emptyTitle = new();
    private readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _setUpServer = Menus.Small("server", T("Server einrichten", "Set up server"), DeskLook.SoftButton);
    private readonly InfoBar _problems = new() { Margin = new Thickness(0, 0, 0, 8) };
    private IReadOnlyDictionary<Guid, string> _serverProblems = new Dictionary<Guid, string>();
    private (Guid ServerId, string Text)? _waitingProblem;
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center };
    private IReadOnlyList<ServerComputers> _answers = [];
    private IReadOnlyList<MyComputer> _computers = [];
    private CancellationTokenSource? _loading;
    private bool _settingControls;
    private bool _waitingFolded;
    private int _waitingCount;
    private ListBox? _waitingList;
    private Button? _waitingToggle;
    private string _askedFor = "";

    public MyComputersPanel()
    {
        _hint.Themed("MatText.Muted");
        _count.Themed("MatText.Muted");
        _search.Themed("MatSearchBox");
        AutomationProperties.SetName(_search, T("Computer suchen", "Search computers"));
        AutomationProperties.SetName(_sort, T("Sortierung", "Sort order"));
        AutomationProperties.SetName(_onlineFirst, T("Online zuerst", "Online first"));
        AutomationProperties.SetName(_sections, T("Meine Computer", "My computers"));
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
        _refresh.Click += (_, _) =>
        {
            _ = LoadAsync();
            RefreshRequested?.Invoke();
        };
        _setUpServer.Click += (_, _) => Ui.MainOf(this)?.ShowServerForm(null);

        var orderPanel = Menus.Panel(230);
        orderPanel.Spacing = 8;
        orderPanel.Children.Add(Ui.Colored(T("Sortierung", "Sort order"), "Mat.TextMuted", 12));
        orderPanel.Children.Add(_sort);
        orderPanel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _onlineFirst, new TextBlock { Text = T("Online zuerst", "Online first"), VerticalAlignment = VerticalAlignment.Center } } });
        _order.Flyout = Menus.Flyout(orderPanel);

        _tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { _order, _newGroup, _refresh } };
        _title = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { new TextBlock { Text = T("Meine Computer", "My computers"), FontWeight = FontWeight.SemiBold, FontSize = DeskLook.Type.Card, VerticalAlignment = VerticalAlignment.Center }.Use(TextBlock.ForegroundProperty, "Mat.Text"), _count },
        };
        ArrangeHead(double.MaxValue);
        SizeChanged += (_, e) =>
        {
            ArrangeHead(e.NewSize.Width);
            SetNarrowRows(e.NewSize.Width < NarrowRowsBelow);
        };

        // the empty state: a tile with the icon, a short title over the sentence, the way out at the right where there is one
        _empty.Child = DeskLook.Empty("monitor", _emptyTitle, _hint, _setUpServer);

        // the rows stand in one card without lines between them: each answers the pointer with its own rounded surface
        var frame = DeskLook.Card(new StackPanel { Spacing = 1, Children = { _waiting, _sections, _empty } }, new Thickness(6));
        Content = new StackPanel { Children = { _head, _problems, frame } };
        // step 14 A: a server's list of saved computers changed (read again, or changed here): drawn again without asking the servers
        Ui.WhileShown(this, () => DeskComputerBooks.Changed += OnBooksChanged, () => DeskComputerBooks.Changed -= OnBooksChanged, () => { });
    }

    /// <summary>Whether the rows show their short forms because the list is narrow (tests, and the page for its waiting rows).</summary>
    public bool NarrowRows => _narrowRows;

    /// <summary>The rows changed between their long and their short forms (the page draws its waiting rows again).</summary>
    public event Action? NarrowRowsChanged;

    private void SetNarrowRows(bool narrow)
    {
        if (narrow == _narrowRows)
        {
            return;
        }

        _narrowRows = narrow;
        Render();
        NarrowRowsChanged?.Invoke();
    }

    /// <summary>The page connects: the computer and the mode wanted ("control", "view"), null = the entry's standard mode, else the page's choice.</summary>
    public event Action<MyComputer, string?>? ConnectRequested;

    /// <summary>Something to tell the person (a refusal, "Gemerkt").</summary>
    public event Action<string, InfoSeverity>? Told;

    /// <summary>"Aktualisieren" was clicked: the page reads its waiting sessions again too.</summary>
    public event Action? RefreshRequested;

    /// <summary>The mode the page chose (Steuern / Nur ansehen).</summary>
    public Func<string> PageMode { get; set; } = () => DeskModes.Control;

    // ---- for the page and for the tests ----

    public TextBox SearchBox => _search;

    public ComboBox SortChoice => _sort;

    public ToggleSwitch OnlineFirstSwitch => _onlineFirst;

    /// <summary>The button whose menu holds the order and "Online zuerst".</summary>
    public Button OrderButton => _order;

    public Button NewGroupButton => _newGroup;

    public Button RefreshButton => _refresh;

    /// <summary>"Server einrichten" of the empty list without a server.</summary>
    public Button SetUpServerButton => _setUpServer;

    public Panel SectionsPanel => _sections;

    public InfoBar Problems => _problems;

    /// <summary>The words of the list when there is nothing to show.</summary>
    public string HintText => _empty.IsVisible ? $"{_emptyTitle.Text} {_hint.Text}" : "";

    /// <summary>The head of the group "Wartet jetzt" (tests); visible while somebody waits.</summary>
    public Control WaitingGroup => _waiting;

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

    // ---- the head ----

    private void ArrangeHead(double width)
    {
        var inHead = width >= SearchInHeadFrom;
        var shape = inHead ? "wide" : "narrow";
        if (_head.Tag as string == shape)
        {
            return;
        }

        _head.Tag = shape;
        _head.Children.Clear();
        _head.ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto");
        _head.RowDefinitions = new RowDefinitions(inHead ? "Auto" : "Auto,Auto");
        _head.Margin = new Thickness(0, 0, 0, 8);
        _head.Children.Add(Ui.Cell(_title, 0, 0));
        _head.Children.Add(Ui.Cell(_tools, 0, 2));
        _search.HorizontalAlignment = inHead ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        _search.MaxWidth = inHead ? 300 : double.PositiveInfinity;
        _search.Margin = inHead ? new Thickness(16, 0, 8, 0) : new Thickness(0, 8, 0, 0);
        _head.Children.Add(inHead ? Ui.Cell(_search, 0, 1) : Ui.Cell(_search, 1, 0, 3));
    }

    // ---- "Wartet jetzt" ----

    /// <summary>The waiting sessions of the page (a list it fills and connects from): they stand on top as the group "Wartet jetzt". What went wrong reading them is <see cref="SetWaitingProblem"/>.</summary>
    public void AttachWaiting(ListBox list)
    {
        _waitingList = list;
        list.Margin = new Thickness(0);
        _waitingToggle = GroupToggle(T("Wartet jetzt", "Waiting now"), 0, false, "waiting-toggle");
        _waitingToggle.Click += (_, _) =>
        {
            _waitingFolded = !_waitingFolded;
            ShowWaitingGroup();
        };
        ToolTip.SetTip(_waitingToggle, T("PCs, die gerade mit einem QuickDesk deiner Einladungen auf dich warten (über den Server bei „Anderen PC fernsteuern“)", "PCs waiting for you right now with a QuickDesk of your invitations (through the server under “Control another PC”)"));
        _waiting.Children.Add(GroupHead(_waitingToggle, null, Tone.Accent));
        _waiting.Children.Add(list);
        ShowWaitingGroup();
    }

    /// <summary>How many wait now (0: the group is not there).</summary>
    public void SetWaiting(int count)
    {
        _waitingCount = count;
        ShowWaitingGroup();
        ShowEmpty();
    }

    /// <summary>What went wrong reading the waiting sessions of a server (null: nothing). It joins the bar of the servers that did not answer - once per server.</summary>
    public void SetWaitingProblem(Guid? serverId, string? text)
    {
        _waitingProblem = serverId is { } id && text is { Length: > 0 } ? (id, text) : null;
        ShowProblems();
    }

    // One bar over the list for every server that did not answer: what the list asked and what the waiting sessions asked (a server both said something about is named once).
    private void ShowProblems()
    {
        var lines = _serverProblems.Select(problem => Named(problem.Key, problem.Value)).ToList();
        if (_waitingProblem is { } waiting && !_serverProblems.ContainsKey(waiting.ServerId))
        {
            lines.Add(Named(waiting.ServerId, waiting.Text));
        }

        if (lines.Count == 0)
        {
            _problems.Hide();
            return;
        }

        var lead = _serverProblems.Count > 0 ? T("Nicht alle Server haben geantwortet – deren Computer zeigen den Stand, den diese App kennt (online/offline unbekannt). ", "Not all servers answered – their computers show what this app knows (online/offline unknown). ") : "";
        _problems.Show(lead + string.Join(" ", lines), InfoSeverity.Warning);
    }

    // "„Büro“: <what went wrong>" - unless the words name the server already.
    private static string Named(Guid serverId, string text) =>
        DeskServers.Find(serverId) is { } account && !text.Contains($"„{account.Name}“", StringComparison.Ordinal) && !text.Contains($"“{account.Name}”", StringComparison.Ordinal) ? F("„{0}“: {1}", "“{0}”: {1}", account.Name, text) : text;

    // The list stays where it is (the keyboard may be on one of its rows): only the head and what is shown change.
    private void ShowWaitingGroup()
    {
        _waiting.IsVisible = _waitingCount > 0 && _waitingList is not null;
        if (_waitingToggle is null || _waitingList is null)
        {
            return;
        }

        _waitingToggle.Content = ToggleContent(T("Wartet jetzt", "Waiting now"), _waitingCount, _waitingFolded);
        AutomationProperties.SetName(_waitingToggle, _waitingFolded ? T("Gruppe Wartet jetzt aufklappen", "Expand group Waiting now") : T("Gruppe Wartet jetzt zuklappen", "Collapse group Waiting now"));
        _waitingList.IsVisible = !_waitingFolded;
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

        _settingControls = true;
        _sort.SelectedIndex = settings.ComputersSort == "recent" ? 1 : 0;
        _onlineFirst.IsChecked = settings.ComputersOnlineFirst;
        _settingControls = false;
        _newGroup.IsEnabled = !AccessPolicy.IsConfigurationLocked && settings.Servers.Count > 0;
        _search.IsEnabled = _order.IsEnabled = _refresh.IsEnabled = settings.Servers.Count > 0;

        _serverProblems = view.Problems;
        ShowProblems();

        var query = _search.Text ?? "";
        ShownSections = MyComputers.Sections(settings, _computers, query);
        _sections.Children.Clear();
        var grouped = ShownSections.Any(section => section.Group is not null) || MyComputers.GroupViews(settings).Count > 0;
        foreach (var section in ShownSections)
        {
            if (SectionHead(section, grouped) is { } head)
            {
                _sections.Children.Add(head);
            }

            if (!section.Collapsed)
            {
                foreach (var computer in section.Computers)
                {
                    _sections.Children.Add(Row(computer));
                }
            }
        }

        var shown = ShownSections.Sum(section => section.Computers.Count);
        _count.Text = _computers.Count == 0 ? "" : query.Trim().Length > 0 ? F("{0} von {1}", "{0} of {1}", shown, _computers.Count) : _computers.Count == 1 ? T("1 Computer", "1 computer") : F("{0} Computer", "{0} computers", _computers.Count);
        ShowEmpty();
    }

    // One line in the list when there is nothing (else) to show: no server (with "Server einrichten"), not signed in, nothing found, no computer yet.
    private void ShowEmpty()
    {
        var settings = SettingsService.Get();
        var query = (_search.Text ?? "").Trim();
        var shown = ShownSections.Sum(section => section.Computers.Count);
        var anyServer = settings.Servers.Count > 0;
        var signedIn = settings.Servers.Any(server => server.IsSignedIn);
        _setUpServer.IsVisible = !anyServer && !AccessPolicy.AreServersDisabled;
        (_emptyTitle.Text, _hint.Text) = !anyServer
            ? (T("Noch kein Server eingerichtet", "No server set up yet"), T("Diese App verbindet immer über einen Server (MatGate oder einen MatDesk-Server).", "This app always connects through a server (MatGate or a MatDesk server)."))
            : shown > 0 ? ("", "")
            : query.Length > 0 ? (T("Nichts gefunden.", "Nothing found."), T("Gesucht wird in Name, ID, Notiz und Gruppe.", "The search looks at name, ID, note and group."))
            : !signedIn
                ? (T("Nicht angemeldet", "Not signed in"), T("Melde dich bei deinem Server an („Anmelden“ bei „Anderen PC fernsteuern“) – dann stehen hier die PCs, die du dort eingerichtet hast, und die, die du dir merkst.", "Sign in to your server (“Sign in” under “Control another PC”) – then the PCs you set up there and the ones you remember show here."))
                : (T("Noch kein Computer", "No computer yet"), T("Richte „Unbeaufsichtigter Zugriff“ ein („Zugriff auf diesen PC“ › „Optionen“), biete in einer QuickDesk-Sitzung „Dauerhaften Zugriff“ an oder merke dir einen Computer mit „Merken“.", "Set up “Unattended access” (“Access to this PC” › “Options”), offer “Permanent access” in a QuickDesk session or remember a computer with “Remember”."));
        _empty.IsVisible = _hint.Text.Length > 0;
    }

    // ---- sections ----

    private static Button GroupToggle(string name, int count, bool collapsed, string tag)
    {
        var toggle = new Button
        {
            Content = ToggleContent(name, count, collapsed),
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(6, 0),
            MinHeight = 28,
            Height = 28,
            FontSize = MatTokens.Type.FsSm,
            Tag = tag,
        };
        toggle.Themed("MatButton.Ghost");
        toggle.Use(Avalonia.Controls.Primitives.TemplatedControl.ForegroundProperty, "Mat.Text");
        AutomationProperties.SetName(toggle, collapsed ? F("Gruppe {0} aufklappen", "Expand group {0}", name) : F("Gruppe {0} zuklappen", "Collapse group {0}", name));
        return toggle;
    }

    private static StackPanel ToggleContent(string name, int count, bool collapsed) => new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 6,
        Children =
        {
            new MatIcon { Icon = collapsed ? "chevron-right" : "chevron-down", Size = 14 },
            new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center },
            new TextBlock { Text = $"{count}", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.Normal, FontSize = 11.5, Opacity = 0.8 },
        },
    };

    // The head of a group: no bar - the toggle with the count in the muted colour (the waiting ones in the accent's text) and the group's menu at the right; air above it parts the groups.
    private static Border GroupHead(Button toggle, Button? menu, Tone tone)
    {
        var dock = new DockPanel();
        if (menu is not null)
        {
            dock.Children.Add(Ui.Docked(menu, Dock.Right));
        }

        dock.Children.Add(toggle);
        var head = new Border { Child = dock, Padding = new Thickness(2, 6, 6, 0), MinHeight = 32 };
        toggle.Use(Avalonia.Controls.Primitives.TemplatedControl.ForegroundProperty, tone == Tone.Accent ? "Mat.AccentText" : "Mat.TextMuted");
        return head;
    }

    private Control? SectionHead(ComputerSection section, bool grouped)
    {
        if (section.Group is null && !grouped)
        {
            return null;
        }

        var group = section.Group;
        var name = group?.Shown ?? T("Ohne Gruppe", "No group");
        var toggle = GroupToggle(name, section.Computers.Count, section.Collapsed, group is null ? "group-none" : "group-toggle");
        toggle.Click += (_, _) =>
        {
            if (group is not null)
            {
                DeskComputers.SetCollapsed(group.Id, !section.Collapsed);
                Render();
            }
        };
        Button? menu = null;
        if (group is not null && section.View is { } view)
        {
            menu = Menus.IconButton("more-horizontal", F("Gruppe {0}: Aktionen", "Group {0}: actions", name), T("Umbenennen, verschieben, Profil, löschen", "Rename, move, profile, delete"));
            menu.Height = menu.Width = 32;
            menu.Tag = "group-menu";
            var panel = Menus.Panel();
            var flyout = Menus.Flyout(panel);
            panel.Children.Add(Menus.Entry(flyout, "edit", T("Umbenennen …", "Rename …"), async () => await RenameGroupAsync(view)));
            panel.Children.Add(Menus.Entry(flyout, "arrow-up", T("Nach oben", "Move up"), async () => await MoveGroupAsync(view, -1)));
            panel.Children.Add(Menus.Entry(flyout, "arrow-down", T("Nach unten", "Move down"), async () => await MoveGroupAsync(view, 1)));
            if (view.Parts.Count > 0)
            {
                // step 14 A: a group of a server's list can have a profile for its computers
                panel.Children.Add(Menus.Entry(flyout, "layers", DeskSettingsWords.Say("groupProfile"), async () => await GroupProfileAsync(view)));
            }

            panel.Children.Add(Menus.Entry(flyout, "trash", T("Gruppe löschen", "Delete group"), async () => await DeleteGroupAsync(view)));
            menu.Flyout = flyout;
        }

        return GroupHead(toggle, menu, Tone.Muted);
    }

    // ---- a row ----

    // One line: the system's tile, the name (large), the ID as a chip and the system and server in the muted colour; the state as a chip in a column of its own, then "Verbinden" (soft at rest,
    // the accent under the pointer or with the keyboard in the row) and "…". Everything else the list knows - how it came to be, when it was seen and connected, the standard mode - is the tip of the row.
    private Control Row(MyComputer computer)
    {
        var details = new List<string> { computer.FormattedId };
        if (computer.SystemText.Length > 0)
        {
            details.Add(computer.SystemText);
        }

        details.Add(computer.ServerName);
        details.Add(KindText(computer));
        if (computer.ViewOnly)
        {
            details.Add(DeskHosts.ViewOnlyTip);
        }

        details.AddRange(SeenParts(computer));

        var name = new TextBlock { Text = computer.Name, FontWeight = FontWeight.SemiBold, FontSize = 14.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 280, Margin = new Thickness(12, 0, 10, 0) };
        name.Use(TextBlock.ForegroundProperty, "Mat.Text");
        var id = DeskLook.Chip(computer.FormattedId, mono: true);
        id.Margin = new Thickness(0, 0, 10, 0);
        var where = computer.SystemText.Length > 0 ? $"{computer.SystemText} · {computer.ServerName}" : computer.ServerName;
        var line = new TextBlock { Text = where, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = DeskLook.Type.Small, VerticalAlignment = VerticalAlignment.Center };
        line.Use(TextBlock.ForegroundProperty, "Mat.TextFaint");
        line.TextWrapping = TextWrapping.NoWrap;

        // step 17: a host that can only be watched is connected in "view", whatever its standard mode or the page's choice
        var mode = DeskHosts.ModeFor(EffectiveMode(computer), computer.ViewOnly);
        var viewing = mode == DeskModes.View;
        var connect = RowAction(viewing ? "eye" : "play", viewing ? DeskHosts.ViewAction : T("Verbinden", "Connect"), _narrowRows);
        connect.IsEnabled = !computer.Busy;
        connect.Tag = "connect";
        AutomationProperties.SetName(connect, viewing ? F("{0} ansehen", "View {0}", computer.Name) : F("Mit {0} verbinden", "Connect to {0}", computer.Name));
        connect.Click += (_, _) => Connect(computer, null);

        var menu = Menus.IconButton("more-horizontal", F("{0}: weitere Aktionen", "{0}: more actions", computer.Name), T("Steuern, Nur ansehen, Umbenennen, Gruppe, Notiz …", "Control, View only, Rename, Group, Note …"), 18);
        menu.Width = menu.Height = 32;
        menu.Tag = "menu";
        var flyout = Menus.Flyout(Menus.Panel());
        flyout.Opening += (_, _) => FillMenu(flyout, computer);
        FillMenu(flyout, computer);
        menu.Flyout = flyout;

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        if (computer.ViewOnly)
        {
            right.Children.Add(ViewOnlyPill(_narrowRows));
        }

        if (computer.Busy)
        {
            right.Children.Add(new StatePill(computer.ActiveMode == DeskModes.View ? T("Wird angesehen", "Being viewed") : computer.ActiveMode == DeskModes.Control ? T("Wird gesteuert", "Being controlled") : T("Besetzt", "Busy"), "users", Tone.Warning));
        }

        right.Children.Add(StateOf(computer, _narrowRows));
        right.Children.Add(connect);
        right.Children.Add(menu);

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), RowDefinitions = new RowDefinitions(computer.Note is { Length: > 0 } ? "Auto,Auto" : "*"), Tag = computer };
        var icon = HostIcon(computer.Device, "Mat.TextMuted");
        Grid.SetRowSpan(icon, 2);
        row.Children.Add(icon);
        // the name takes what it needs and gives way (trimmed) where the row is narrow; the chip and the muted words after it take the rest
        row.Children.Add(Ui.Cell(new DockPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Ui.Docked(name, Dock.Left), Ui.Docked(id, Dock.Left), line } }, 0, 1));
        row.Children.Add(Ui.Cell(right, 0, 2));
        Grid.SetRowSpan(right, 2);
        if (computer.Note is { Length: > 0 } note)
        {
            var noteLine = new TextBlock { Text = note, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, FontSize = 12, Margin = new Thickness(12, 1, 0, 1) };
            noteLine.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
            noteLine.TextWrapping = TextWrapping.NoWrap;
            ToolTip.SetTip(noteLine, note);
            row.Children.Add(Ui.Cell(noteLine, 1, 1));
        }

        AutomationProperties.SetName(row, computer.Name);
        var frame = new Border { Child = row, Padding = new Thickness(8, 5, 6, 5), MinHeight = 44, Tag = computer, Classes = { DeskLook.Row } };
        ToolTip.SetTip(frame, string.Join("\n", details.Prepend(computer.Name)));
        // what the tip says, also for the keyboard and a screen reader; the actions have their own tips (the tip of the row stays off them)
        AutomationProperties.SetHelpText(frame, string.Join(", ", details));
        ToolTip.SetTip(connect, computer.ViewOnly ? $"{AutomationProperties.GetName(connect)} – {DeskHosts.ViewOnlyTip}" : AutomationProperties.GetName(connect));
        ToolTip.SetPlacement(frame, PlacementMode.Pointer);
        return frame;
    }

    /// <summary>
    /// The tile at the start of a row (step 17): a PC's monitor, the phone for a phone or a tablet (MatDesktop's icons have no tablet of its own; the words of the row tell the two apart) - what the host is
    /// is its automation name and its tip.
    /// </summary>
    internal static Border HostIcon(string device, string foreground)
    {
        var mobile = DeskHosts.IsMobile(device);
        var icon = Ui.IconTile(mobile ? "smartphone" : "monitor", 32, 16, "Mat.Surface2", foreground);
        icon.CornerRadius = new CornerRadius(9);
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.Tag = mobile ? "host-mobile" : "host-pc";
        AutomationProperties.SetName(icon, DeskHosts.DeviceName(device));
        if (mobile)
        {
            ToolTip.SetTip(icon, DeskHosts.DeviceName(device));
        }

        return icon;
    }

    /// <summary>The badge of a host that can only be watched (step 17): "Nur ansehen" with the eye, why in its tip; where the rows are narrow the eye alone.</summary>
    internal static StatePill ViewOnlyPill(bool narrow)
    {
        var pill = new StatePill(narrow ? "" : DeskHosts.ViewOnlyBadge, "eye", Tone.Info) { Tag = "view-only" };
        if (narrow)
        {
            pill.Padding = new Thickness(8, 5, 1, 5);
        }

        ToolTip.SetTip(pill, DeskHosts.ViewOnlyTip);
        AutomationProperties.SetName(pill, DeskHosts.ViewOnlyBadge);
        return pill;
    }

    /// <summary>The action of a row: soft in the accent's tint at rest, filled with the accent while its row is under the pointer or holds the keyboard.</summary>
    internal static Button RowAction(string icon, string text, bool iconOnly = false)
    {
        var button = Menus.Small(icon, text, DeskLook.QuietButton);
        if (iconOnly && button.Content is IconLabel label)
        {
            label.IsTextVisible = false;
            ToolTip.SetTip(button, text);
            button.Padding = new Thickness(9, 0);
        }

        button.Classes.Add(DeskLook.RowAction);
        button.MinHeight = 32;
        button.Height = 32;
        return button;
    }

    private string EffectiveMode(MyComputer computer) => computer.Mode ?? PageMode();

    private static string KindText(MyComputer computer) => computer.Source switch
    {
        ComputerSource.OwnDevice when computer.Origin == DeviceOrigins.QuickDesk => computer.Supporter is { Length: > 0 } who ? F("Gerät (von {0} über QuickDesk eingerichtet)", "Device (set up by {0} through QuickDesk)", who) : T("Gerät (über QuickDesk eingerichtet)", "Device (set up through QuickDesk)"),
        ComputerSource.OwnDevice when computer.Origin == DeviceOrigins.ThixDesk => T("Gerät (mit der App MatDesk eingerichtet)", "Device (set up with the MatDesk app)"),
        ComputerSource.OwnDevice => T("Gerät", "Device"),
        ComputerSource.SharedDevice => T("Gerät (über den Server erreichbar)", "Device (reachable through the server)"),
        ComputerSource.QuickHost => "QuickDesk",
        _ => T("gemerkt", "remembered"),
    };

    // The dot and the word: green "online", grey "offline", hollow "unbekannt"; the tip says when it was last seen.
    private static Control StateOf(MyComputer computer, bool dotOnly = false)
    {
        var (word, fill, text, tint) = computer.Online switch
        {
            true => ("online", "Mat.Success", "Mat.SuccessText", "Mat.SuccessBg"),
            false => ("offline", "Mat.TextFaint", "Mat.TextMuted", "Mat.Surface2"),
            _ => (T("unbekannt", "unknown"), "Mat.BorderStrong", "Mat.TextMuted", "Mat.Surface2"),
        };
        var dot = new Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center }.Use(Shape.FillProperty, fill);
        var words = new TextBlock { Text = word, FontSize = 11.5, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center }.Use(TextBlock.ForegroundProperty, text);
        var state = new Border
        {
            Padding = new Thickness(8, 2, 9, 2),
            MinHeight = 22,
            MinWidth = dotOnly ? 0 : 84,
            CornerRadius = new CornerRadius(999),
            VerticalAlignment = VerticalAlignment.Center,
            Child = dotOnly ? dot : new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { dot, words } },
        }.Use(Border.BackgroundProperty, tint);
        ToolTip.SetTip(state, MyComputers.SeenText(computer, Formats.Ago));
        AutomationProperties.SetName(state, word);
        return state;
    }

    private static List<string> SeenParts(MyComputer computer)
    {
        var parts = new List<string>();
        if (computer.Online != true && computer.LastSeen is { } seen)
        {
            parts.Add(F("zuletzt gesehen {0}", "last seen {0}", Formats.Ago(seen)));
        }

        if (computer.LastConnected is { } connected)
        {
            parts.Add(F("zuletzt verbunden {0}", "last connected {0}", Formats.Ago(connected)));
        }

        if (computer.Mode is { } mode)
        {
            parts.Add(mode == DeskModes.View ? T("Standard: Nur ansehen", "Default: View only") : T("Standard: Steuern", "Default: Control"));
        }

        return parts;
    }

    // ---- the menu of a row ----

    private void FillMenu(Flyout flyout, MyComputer computer)
    {
        var panel = flyout.Content as StackPanel ?? Menus.Panel();
        flyout.Content = panel;
        panel.Children.Clear();
        if (computer.Modes is [DeskModes.View])
        {
            // step 17: a host that can only be watched has no choice - "Ansehen" alone
            var only = Menus.Entry(flyout, "eye", DeskHosts.ViewAction, () => Connect(computer, DeskModes.View));
            ToolTip.SetTip(only, DeskHosts.ViewOnlyTip);
            panel.Children.Add(only);
        }
        else
        {
            panel.Children.Add(Menus.Entry(flyout, "play", T("Steuern", "Control"), () => Connect(computer, DeskModes.Control)));
            var view = Menus.Entry(flyout, "eye", T("Nur ansehen", "View only"), () => Connect(computer, DeskModes.View));
            view.IsEnabled = computer.Modes.Contains(DeskModes.View);
            if (!view.IsEnabled)
            {
                ToolTip.SetTip(view, DeskModeWords.HostCannotView);
            }

            panel.Children.Add(view);
        }

        panel.Children.Add(Menus.Entry(flyout, "edit", T("Umbenennen …", "Rename …"), async () => await RenameAsync(computer)));
        panel.Children.Add(Menus.Entry(flyout, "folder", T("In Gruppe …", "To group …"), async () => await MoveToGroupAsync(computer)));
        panel.Children.Add(Menus.Entry(flyout, "file-text", T("Notiz …", "Note …"), async () => await NoteAsync(computer)));
        if (computer.FromServerList)
        {
            // step 14 A: the server keeps settings per computer - profile, mode, monitor, quality … in one dialog
            panel.Children.Add(Menus.Entry(flyout, "sliders", DeskSettingsWords.Say("settingsForMenu"), async () => await SettingsAsync(computer)));
        }
        else
        {
            panel.Children.Add(Menus.Entry(flyout, "sliders", T("Standardmodus …", "Default mode …"), async () => await DefaultModeAsync(computer)));
        }

        panel.Children.Add(computer.IsRemembered
            ? Menus.Entry(flyout, "x", T("Vergessen", "Forget"), async () => await ForgetAsync(computer))
            : Menus.Entry(flyout, "star", T("Merken", "Remember"), async () => await RememberAsync(computer)));
        if (computer.CanRemoveDevice)
        {
            panel.Children.Add(Menus.Entry(flyout, "trash", T("Gerät entfernen …", "Remove device …"), async () => await RemoveDeviceAsync(computer)));
        }

        if (RunningQuickDesk(computer) is not null)
        {
            panel.Children.Add(Menus.Entry(flyout, "shield", DeskPermanentWords.Offer, () => OfferPermanent(computer)));
        }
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

    private async Task RunAsync(Func<Task> action, string? done = null)
    {
        try
        {
            await action();
            if (done is not null)
            {
                Tell(done, InfoSeverity.Success);
            }
        }
        catch (BusinessException exception)
        {
            Tell(exception.Message, InfoSeverity.Error);
        }
    }

    public async Task RenameAsync(MyComputer computer)
    {
        var name = await PromptDialog.AskAsync(Owner, T("Computer umbenennen", "Rename computer"), F("Name für {0}", "Name for {0}", computer.FormattedId), computer.Name, T("Umbenennen", "Rename"));
        if (name is not null)
        {
            await RunAsync(() => MyComputers.RenameAsync(computer, name));
        }
    }

    public async Task RememberAsync(MyComputer computer)
    {
        var name = await PromptDialog.AskAsync(Owner, T("Als Favorit merken", "Remember as favorite"), F("Name für {0} (zum Beispiel „Büro Frau Müller“)", "Name for {0} (for example “Ms. Miller’s office”)", computer.FormattedId), computer.Name, T("Merken", "Remember"));
        if (name is null)
        {
            return;
        }

        await RunAsync(async () =>
        {
            await MyComputers.RememberAsync(computer, name);
            RememberPrompt.Withdraw(computer.ServerId, computer.DeskId);
            Tell(computer.FromServerList
                ? F("Gemerkt – der Computer steht jetzt bei „{0}“ in deiner Liste (auch im Browser).", "Remembered – the computer is now in your list on “{0}” (in the browser too).", computer.ServerName)
                : T("Gemerkt – der Computer steht jetzt auf allen Computern, die mit derselben MatCloud verbunden sind.", "Remembered – the computer now shows on all computers connected to the same MatCloud."), InfoSeverity.Success);
        });
    }

    public Task ForgetAsync(MyComputer computer) => RunAsync(async () =>
    {
        await MyComputers.ForgetAsync(computer);
        Tell(F("{0} ist vergessen.", "{0} is forgotten.", computer.Name) + (computer.CanRemoveDevice ? T(" Das Gerät steht weiter in der Liste, solange es beim Server eingerichtet ist.", " The device stays in the list as long as it is set up on the server.") : ""), InfoSeverity.Info);
    });

    /// <summary>"In Gruppe …": a choice of "Ohne Gruppe", the groups and "Neue Gruppe …".</summary>
    public async Task MoveToGroupAsync(MyComputer computer)
    {
        var views = MyComputers.GroupViews(SettingsService.Get());
        var options = new List<string> { T("Ohne Gruppe", "No group") };
        options.AddRange(views.Select(view => view.Name));
        options.Add(T("Neue Gruppe …", "New group …"));
        var current = views.ToList().FindIndex(view => view.Holds(computer)) + 1;
        var index = await ChoiceDialog.AskAsync(Owner, T("In Gruppe", "To group"), F("Gruppe für {0}", "Group for {0}", computer.Name), options, Math.Max(0, current), T("Verschieben", "Move"));
        if (index is not { } chosen)
        {
            return;
        }

        if (chosen == options.Count - 1)
        {
            var name = await PromptDialog.AskAsync(Owner, T("Neue Gruppe", "New group"), T("Name der Gruppe", "Name of the group"), "", T("Anlegen", "Create"));
            if (name is null)
            {
                return;
            }

            await RunAsync(() => MyComputers.MoveToNewGroupAsync(computer, name));
            return;
        }

        await RunAsync(() => MyComputers.MoveToGroupAsync(computer, chosen == 0 ? null : views[chosen - 1]));
    }

    public async Task NoteAsync(MyComputer computer)
    {
        var note = await PromptDialog.AskAsync(Owner, T("Notiz", "Note"), F("Notiz zu {0} (höchstens {1} Zeichen; leer = keine)", "Note on {0} (at most {1} characters; empty = none)", computer.Name, DeskComputers.MaxNoteLength), computer.Note ?? "", T("Speichern", "Save"));
        if (note is not null)
        {
            await RunAsync(() => MyComputers.SetNoteAsync(computer, note));
        }
    }

    /// <summary>"Standardmodus …": what "Verbinden" does for this entry - the page's choice, always Steuern, or always Nur ansehen.</summary>
    public async Task DefaultModeAsync(MyComputer computer)
    {
        string[] options = [T("Wie die Wahl der Seite (Steuern | Nur ansehen)", "Like the choice on the page (Control | View only)"), T("Immer steuern", "Always control"), T("Immer nur ansehen", "Always view only")];
        var index = await ChoiceDialog.AskAsync(Owner, T("Standardmodus", "Default mode"), F("Was „Verbinden“ bei {0} tut", "What “Connect” does for {0}", computer.Name), options, computer.Mode == DeskModes.Control ? 1 : computer.Mode == DeskModes.View ? 2 : 0, T("Speichern", "Save"));
        if (index is { } chosen)
        {
            await RunAsync(() => MyComputers.SetModeAsync(computer, chosen == 1 ? DeskModes.Control : chosen == 2 ? DeskModes.View : null));
        }
    }

    /// <summary>Step 14 A: "Einstellungen für &lt;Computer&gt;" (profile, mode, monitor, resolution, quality, picture, exchange, full screen, USB).</summary>
    public async Task SettingsAsync(MyComputer computer)
    {
        if (await ComputerSettingsDialog.ShowAsync(Owner, computer))
        {
            Tell(DeskSettingsWords.Say("saved", computer.Name), InfoSeverity.Success);
        }
    }

    public async Task RemoveDeviceAsync(MyComputer computer)
    {
        var yes = await ConfirmDialog.AskAsync(Owner, T("Gerät entfernen", "Remove device"),
            F("„{0}“ ({1}) wird beim Server „{2}“ entfernt. Ist der Agent auf dem PC verbunden, deinstalliert er sich dabei selbst; sonst bleibt er ohne Zugang zurück und lässt sich dort in der Programmliste entfernen. Danach ist der PC nicht mehr ohne Nachfrage erreichbar.", "“{0}” ({1}) is removed from the server “{2}”. If the agent on the PC is connected, it uninstalls itself; otherwise it stays behind without access and can be removed there in the list of programs. After that the PC can no longer be reached without asking.", computer.Name, computer.FormattedId, computer.ServerName),
            T("Entfernen", "Remove"), isDestructive: true);
        if (!yes)
        {
            return;
        }

        try
        {
            await MyComputers.RemoveDeviceAsync(computer);
            Tell(F("{0} ist entfernt.", "{0} is removed.", computer.Name), InfoSeverity.Success);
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
            Tell(T("Dauerhaften Zugriff lässt sich nur in einer laufenden QuickDesk-Sitzung anbieten (und nur, wenn der Server das kann).", "Permanent access can only be offered in a running QuickDesk session (and only if the server supports it)."), InfoSeverity.Warning);
            return;
        }

        SessionHub.Show(view);
        view.OfferPermanentNow();
    }


    // ---- groups ----

    private void OnBooksChanged() => Ui.Post(Render);

    public async Task NewGroupAsync()
    {
        var name = await PromptDialog.AskAsync(Owner, T("Neue Gruppe", "New group"), T("Name der Gruppe (zum Beispiel „Büro“)", "Name of the group (for example “Office”)"), "", T("Anlegen", "Create"));
        if (name is not null)
        {
            Run(() => DeskComputers.AddGroup(name));
        }
    }

    public async Task RenameGroupAsync(ComputerGroupView view)
    {
        var name = await PromptDialog.AskAsync(Owner, T("Gruppe umbenennen", "Rename group"), T("Name der Gruppe", "Name of the group"), view.Name, T("Umbenennen", "Rename"));
        if (name is not null)
        {
            await RunAsync(() => MyComputers.RenameGroupAsync(view, name));
        }
    }

    public Task MoveGroupAsync(ComputerGroupView view, int direction) => RunAsync(() => MyComputers.MoveGroupAsync(view, direction));

    public async Task DeleteGroupAsync(ComputerGroupView view)
    {
        var yes = await ConfirmDialog.AskAsync(Owner, T("Gruppe löschen", "Delete group"), F("Die Gruppe „{0}“ wird gelöscht. Die Computer darin bleiben erhalten und stehen danach unter „Ohne Gruppe“.", "The group “{0}” is deleted. The computers in it are kept and then show under “No group”.", view.Name), T("Löschen", "Delete"), isDestructive: true);
        if (yes)
        {
            await RunAsync(() => MyComputers.DeleteGroupAsync(view));
        }
    }

    /// <summary>Step 14 A: "Profil der Gruppe …" - the profile of the computers of the group that have none of their own (asked per server when the group is on several).</summary>
    public async Task GroupProfileAsync(ComputerGroupView view)
    {
        var part = view.Parts[0];
        if (view.Parts.Count > 1)
        {
            var servers = view.Parts.Select(item => DeskServers.Find(item.ServerId)?.Name ?? "?").ToList();
            if (await ChoiceDialog.AskAsync(Owner, DeskSettingsWords.Say("groupProfile").TrimEnd(' ', '…'), DeskSettingsWords.Say("whichServer"), servers, 0, T("Weiter", "Next")) is not { } which)
            {
                return;
            }

            part = view.Parts[which];
        }

        var profiles = DeskComputerBooks.Profiles(part.ServerId);
        var options = new List<string> { DeskSettingsWords.Say("profileNone") };
        options.AddRange(profiles.Select(profile => profile.IsDefault ? $"{profile.Name} ({DeskSettingsWords.Say("defaultProfile")})" : profile.Name));
        var current = part.ProfileId is { } id ? profiles.ToList().FindIndex(profile => profile.Id == id) + 1 : 0;
        var chosen = await ChoiceDialog.AskAsync(Owner, DeskSettingsWords.Say("groupProfile").TrimEnd(' ', '…'), DeskSettingsWords.Say("groupProfileText", view.Name), options, Math.Max(0, current), DeskSettingsWords.Say("save"));
        if (chosen is { } index)
        {
            await RunAsync(() => MyComputers.SetGroupProfileAsync(part, index == 0 ? null : profiles[index - 1].Id));
        }
    }
}

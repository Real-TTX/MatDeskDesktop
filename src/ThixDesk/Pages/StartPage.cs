using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Mat.Remote.Contracts.Desk;
using MatDesktop;
using ThixDesk.Controls;
using ThixDesk.Core.Business;
using ThixDesk.Core.Infrastructure;
using ThixDesk.Core.Models;
using ThixDesk.Dialogs;
using ThixDesk.Sessions;

namespace ThixDesk.Pages;

/// <summary>
/// The start page: TWO directions, always both on the page, side by side (one under the other in a narrow window) and told apart at a glance (docs/thixdesk-plan.md, step 10 D; <see cref="DirectionCard"/>).
/// Left, "Zugriff auf diesen PC erlauben" = incoming (<see cref="SharePanel"/>: the ID and the password of this computer, the question before every access, who is let in and in which mode, and
/// "Unbeaufsichtigter Zugriff"). Right, "Anderen PC fernsteuern" = outgoing: the server to go through, the Desk-ID of the other computer, the mode (<see cref="ModeChoice"/>: "Steuern" or "Nur ansehen"),
/// Verbinden; "Merken" keeps it as a favourite, which ThixCloud carries to every computer; below, the favourites, the waiting sessions of that server (hosts that started a QuickDesk with this user's invitation,
/// devices this user may connect to) and "QuickDesk erstellen" (an invitation: its code and where the program is loaded from). The mode counts for every "Verbinden" of the right side.
/// </summary>
public sealed class StartPage : UserControl
{
    private static readonly TimeSpan SessionsEvery = TimeSpan.FromSeconds(15);

    /// <summary>The width of the page (without its margins) from which the two columns stand side by side.</summary>
    private const double TwoColumnsFrom = 1000;

    private readonly ComboBox _server = new() { MinWidth = 240 };
    private readonly StatePill _serverState = new();
    private readonly Button _serverSignIn = Ui.Button("login", "Anmelden");
    private readonly TextBox _id = new() { Watermark = "123 456 789", MaxLength = 24, MinWidth = 220, FontSize = MatTokens.Type.FsXl, FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace") };
    private readonly Button _connect = Ui.Button("play", "Verbinden", "MatButton.Primary");
    private readonly Button _remember = Ui.Button("star", "Merken");
    private readonly InfoBar _message = new();
    private readonly MyComputersPanel _computers = new();
    private readonly Border _rememberBar = new() { IsVisible = false, Padding = new Thickness(16, 12), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 16) };
    private readonly TextBlock _rememberText = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
    private readonly TextBox _rememberName = new() { MinWidth = 220, MaxLength = 80, Watermark = "Name" };
    private readonly Button _rememberYes = Ui.Button("star", "Merken", "MatButton.Primary");
    private readonly Button _rememberLater = Ui.Button("clock", "Nicht jetzt");
    private readonly Button _rememberNever = Ui.Button("x", "Nie fragen");
    private readonly InfoBar _sessionsMessage = new();
    private readonly ListBox _sessions = new();
    private readonly TextBlock _sessionsHint = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _refresh = Ui.Button("refresh", "Aktualisieren");
    private readonly Button _quickDesk = Ui.Button("plus", "QuickDesk erstellen");
    private readonly ContentControl _invite = new();
    private readonly DispatcherTimer _timer = new() { Interval = SessionsEvery };
    private readonly MatFormField _idField = new() { Label = "Desk-ID des anderen PCs" };
    private readonly ModeChoice _mode = new();
    private Border _controlHead = new();
    private readonly SharePanel _share;
    private CancellationTokenSource? _loading;

    public StartPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");

        _server.DisplayMemberBinding = new Avalonia.Data.Binding(nameof(DeskServerAccount.Name));
        AutomationProperties.SetName(_server, "Server");
        _server.SelectionChanged += (_, _) =>
        {
            ShowServerState();
            _computers.Render();
            _ = ShowModeAvailabilityAsync();
            _ = LoadSessionsAsync();
        };
        _serverSignIn.Click += async (_, _) =>
        {
            if (Server is { } account)
            {
                await ServerForm.SignInOrOutAsync(this, account, _message.Show);
                Refresh();
            }
        };
        _mode.ModeChanged += (_, _) =>
        {
            LoadSessionsRows();
            _computers.Render();
            _connect.Content = new IconLabel { Icon = _mode.Mode == DeskModes.View ? "eye" : "play", Text = _mode.Mode == DeskModes.View ? "Ansehen" : "Verbinden" };
        };
        AutomationProperties.SetName(_id, "Desk-ID");
        _idField.Content = _id;
        _id.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                _ = ConnectToIdAsync();
            }
        };
        _connect.IsDefault = true;
        _connect.Click += (_, _) => _ = ConnectToIdAsync();
        _remember.Click += async (_, _) => await RememberAsync();
        ToolTip.SetTip(_remember, "Diesen Computer als Favorit merken – er steht dann auch auf deinen anderen Computern in der Liste.");
        _refresh.Click += (_, _) => _ = LoadSessionsAsync();
        _computers.PageMode = () => _mode.Mode;
        _computers.ConnectRequested += (computer, mode) => _ = ConnectComputerAsync(computer, mode);
        _computers.Told += (text, severity) => _message.Show(text, severity);
        _quickDesk.Click += async (_, _) => await CreateInviteAsync();

        _sessions.Themed("MatList");
        _sessions.ItemContainerTheme = Ui.Theme("MatCardRow");
        _sessions.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<DeskSessionEntry>((item, _) => item is null ? new Panel() : Row(item), supportsRecycling: false);
        AutomationProperties.SetName(_sessions, "Wartende Sitzungen");
        _sessions.DoubleTapped += async (_, _) =>
        {
            if (_sessions.SelectedItem is DeskSessionEntry entry)
            {
                await ConnectAsync(entry.DeskId, entry.Name);
            }
        };
        _sessions.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && _sessions.SelectedItem is DeskSessionEntry entry)
            {
                e.Handled = true;
                await ConnectAsync(entry.DeskId, entry.Name);
            }
        };
        _sessionsHint.Themed("MatText.Muted");

        // Two columns like TeamViewer where there is room; in a narrower window one under the other (the working column first).
        _share = new SharePanel();
        var share = _share;
        var control = BuildControlColumn();
        var columns = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        void Arrange(double width)
        {
            var two = width >= TwoColumnsFrom;
            columns.ColumnDefinitions = new ColumnDefinitions(two ? "*,28,*" : "*");
            columns.RowDefinitions = new RowDefinitions(two ? "Auto" : "Auto,24,Auto");
            columns.MaxWidth = two ? 1180 : 760;
            columns.Children.Clear();
            columns.Children.Add(two ? Ui.Cell(share, 0, 0) : Ui.Cell(share, 2, 0));
            columns.Children.Add(two ? Ui.Cell(control, 0, 2) : Ui.Cell(control, 0, 0));
        }

        Arrange(double.MaxValue);
        SizeChanged += (_, e) => Arrange(e.NewSize.Width - 72);

        var page = new StackPanel { Margin = new Thickness(36, 28, 36, 28), Spacing = 6 };
        page.Children.Add(new TextBlock { Text = "ThixDesk" }.Themed("MatText.PageTitle"));
        page.Children.Add(new TextBlock
        {
            Text = "Einen anderen PC über seine ID und sein Kennwort sehen und steuern – oder den eigenen PC freigeben. Verbunden wird über deinen Server.",
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 900,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 18),
        }.Themed("MatText.Muted"));
        page.Children.Add(_rememberBar);
        page.Children.Add(columns);
        Content = new ScrollViewer { Content = page, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

        _timer.Tick += (_, _) =>
        {
            _ = LoadSessionsAsync();
            _ = _computers.LoadAsync();
        };
        BuildRememberBar();
        Ui.WhileShown(this, () =>
        {
            SettingsService.Changed += OnChanged;
            MyComputers.Changed += OnComputersChanged;
            RememberPrompt.Changed += OnRememberChanged;
            _timer.Start();
        }, () =>
        {
            SettingsService.Changed -= OnChanged;
            MyComputers.Changed -= OnComputersChanged;
            RememberPrompt.Changed -= OnRememberChanged;
            _timer.Stop();
        }, Refresh);
    }

    /// <summary>The left column: "Diesen PC freigeben" and "Unbeaufsichtigter Zugriff".</summary>
    public SharePanel Share => _share;

    /// <summary>"Steuern | Nur ansehen" of the right side (tests).</summary>
    public ModeChoice Mode => _mode;

    /// <summary>The heading of the right card (tests).</summary>
    public Border ControlHead => _controlHead;

    public ComboBox ServerChoice => _server;

    public TextBox IdBox => _id;

    public Button ConnectButton => _connect;

    public Button QuickDeskButton => _quickDesk;

    public Button RememberButton => _remember;

    /// <summary>"Meine Computer" (the devices and the remembered computers).</summary>
    public MyComputersPanel Computers => _computers;

    /// <summary>The bar "Diesen Computer merken?" (tests); visible while the question is open.</summary>
    public Border RememberBar => _rememberBar;

    public Button RememberYesButton => _rememberYes;

    public Button RememberLaterButton => _rememberLater;

    public Button RememberNeverButton => _rememberNever;

    public TextBox RememberNameBox => _rememberName;

    public string RememberText => _rememberText.Text ?? "";

    public ListBox Sessions => _sessions;

    public InfoBar Message => _message;

    public MatFormField IdField => _idField;

    /// <summary>The invitation just made, as a card (tests); null before.</summary>
    public Control? InviteCard => _invite.Content as Control;

    public DeskServerAccount? Server => _server.SelectedItem as DeskServerAccount;

    public void ShowMessage(string text, InfoSeverity severity) => _message.Show(text, severity);

    // ---- the columns ----

    private Control BuildControlColumn()
    {
        var serverRow = new DockPanel { Margin = new Thickness(0, 0, 0, 14), LastChildFill = false };
        serverRow.Children.Add(Ui.Docked(_server, Dock.Left));
        serverRow.Children.Add(Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(12, 0, 0, 0), Children = { _serverState, _serverSignIn } }, Dock.Left));

        var idRow = new DockPanel { LastChildFill = false };
        idRow.Children.Add(Ui.Docked(_idField, Dock.Left));
        idRow.Children.Add(Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(12, 25, 0, 0), VerticalAlignment = VerticalAlignment.Top, Children = { _connect, _remember } }, Dock.Left));
        var modeRow = new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { Ui.Colored("Wie verbinden?", "Mat.TextMuted", 12), new Border { Margin = new Thickness(0, 4, 0, 0), Child = _mode } } };

        var sessionsHead = new DockPanel { Margin = new Thickness(0, 22, 0, 6) };
        sessionsHead.Children.Add(Ui.Docked(_refresh, Dock.Right));
        sessionsHead.Children.Add(new TextBlock { Text = "Wartende Sitzungen", FontWeight = FontWeight.SemiBold, FontSize = MatTokens.Type.FsLg, VerticalAlignment = VerticalAlignment.Center });

        var list = new Panel { MinHeight = 60, Children = { _sessions, _sessionsHint } };
        var card = DirectionCard.Build(Direction.Outgoing, "Gib die ID des anderen PCs ein – oder wähle einen der wartenden. Du entscheidest vorher, ob du nur zusehen oder auch steuern willst.",
            [
                serverRow,
                idRow,
                modeRow,
                new Border { Margin = new Thickness(0, 6, 0, 0), Child = _message },
                new Border { Margin = new Thickness(0, 18, 0, 0), Child = _computers },
                sessionsHead,
                _sessionsMessage,
                list,
                new StackPanel { Margin = new Thickness(0, 14, 0, 0), Spacing = 12, Children = { new ActionBar { Children = { _quickDesk } }, _invite } },
            ], out _controlHead);
        return card;
    }

    // ---- state ----

    private void OnChanged(object? sender, AppSettings settings) => Ui.Post(Refresh);

    private void OnComputersChanged() => Ui.Post(() => _ = _computers.LoadAsync());

    private void OnRememberChanged() => Ui.Post(ShowRememberBar);

    // ---- "Diesen Computer merken?" ----

    private void BuildRememberBar()
    {
        _rememberBar.Use(Border.BackgroundProperty, "Mat.AccentSoft").Use(Border.BorderBrushProperty, "Mat.Border");
        _rememberText.Use(TextBlock.ForegroundProperty, "Mat.Text");
        AutomationProperties.SetName(_rememberName, "Name des Computers");
        AutomationProperties.SetName(_rememberBar, "Diesen Computer merken?");
        _rememberYes.Click += (_, _) => RememberAnswer(accept: true);
        _rememberLater.Click += (_, _) => RememberAnswer(accept: false);
        _rememberNever.Click += (_, _) => RememberNever();
        ToolTip.SetTip(_rememberNever, "Nach einer Sitzung nicht mehr fragen (wieder einschalten: Einstellungen › Sitzungen).");
        _rememberName.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                RememberAnswer(accept: true);
            }
        };
        _rememberBar.Child = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                _rememberText,
                new WrapPanel { Children = { new Border { Margin = new Thickness(0, 0, 10, 4), Child = _rememberName }, new Border { Margin = new Thickness(0, 0, 8, 4), Child = _rememberYes }, new Border { Margin = new Thickness(0, 0, 8, 4), Child = _rememberLater }, new Border { Margin = new Thickness(0, 0, 0, 4), Child = _rememberNever } } },
            },
        };
        ShowRememberBar();
    }

    private void ShowRememberBar()
    {
        if (RememberPrompt.Pending is not { } question)
        {
            _rememberBar.IsVisible = false;
            return;
        }

        _rememberText.Text = $"Diesen Computer merken? {DeskApi.FormatId(question.DeskId)} über „{question.ServerName}“ – dann steht er in „Meine Computer“, auch auf deinen anderen Computern.";
        _rememberName.Text = question.SuggestedName;
        _rememberBar.IsVisible = true;
    }

    private void RememberAnswer(bool accept)
    {
        try
        {
            if (accept)
            {
                RememberPrompt.Accept(_rememberName.Text);
                _message.Show("Gemerkt. Der Computer steht jetzt in „Meine Computer“.", InfoSeverity.Success);
            }
            else
            {
                RememberPrompt.Dismiss();
            }
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }

        ShowRememberBar();
    }

    private void RememberNever()
    {
        try
        {
            RememberPrompt.Never();
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }

        ShowRememberBar();
    }

    /// <summary>Shows the servers (again after every change of the settings) and loads the waiting sessions of the chosen one.</summary>
    public void Refresh()
    {
        var accounts = DeskServers.Accounts().OrderBy(account => account.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var chosen = Server?.Id ?? DeskServers.Default()?.Id;
        _server.ItemsSource = accounts;
        _server.SelectedItem = accounts.FirstOrDefault(account => account.Id == chosen) ?? accounts.FirstOrDefault();
        var any = accounts.Count > 0;
        _server.IsVisible = any;
        _idField.IsEnabled = _connect.IsEnabled = _remember.IsEnabled = any;
        _quickDesk.IsEnabled = false;
        ShowServerState();
        _computers.Render();
        _ = ShowModeAvailabilityAsync();
        if (!any)
        {
            _mode.SetViewAvailable(false, "Erst einen Server einrichten.");
            _message.Show("ThixDesk braucht einen Server (Matgate oder MatDesk), über den es verbindet. Trag ihn unter Einstellungen › Server ein.", InfoSeverity.Info);
            _sessions.ItemsSource = null;
            _sessionsHint.Text = "";
        }

        _ = LoadSessionsAsync();
    }

    private void ShowServerState()
    {
        var account = Server;
        _serverState.IsVisible = _serverSignIn.IsVisible = account is not null;
        if (account is null)
        {
            return;
        }

        if (account.IsSignedIn)
        {
            _serverState.Show("Angemeldet", "check", Tone.Success);
            ToolTip.SetTip(_serverState, account.DisplayName.Length > 0 ? $"Angemeldet als {account.DisplayName}" : $"Angemeldet als {account.UserName}");
            _serverSignIn.IsVisible = false;
        }
        else
        {
            _serverState.Show("Nicht angemeldet", "help-circle", Tone.Warning);
            ToolTip.SetTip(_serverState, null);
            _serverSignIn.IsVisible = !AccessPolicy.AreServersDisabled;
        }

        _quickDesk.IsEnabled = account.IsSignedIn && account.QuickDeskMode != DeskApi.QuickOff;
        ToolTip.SetTip(_quickDesk, account.IsSignedIn
            ? account.QuickDeskMode == DeskApi.QuickOff ? "Dieser Server erlaubt keine QuickDesk-Programme." : null
            : "Zuerst beim Server anmelden.");
    }

    /// <summary>Reads the waiting sessions of the chosen server (no more than one read at a time; the last one wins).</summary>
    public async Task LoadSessionsAsync()
    {
        _loading?.Cancel();
        var account = Server;
        _sessionsMessage.Hide();
        if (account is null)
        {
            return;
        }

        if (!account.IsSignedIn)
        {
            _sessions.ItemsSource = null;
            _sessionsHint.Text = $"Melde dich bei „{account.Name}“ an, dann siehst du hier die PCs, die auf dich warten.";
            _sessionsHint.IsVisible = true;
            return;
        }

        var loading = _loading = new CancellationTokenSource();
        try
        {
            var entries = await DeskClient.SessionsAsync(account.Id, loading.Token);
            if (loading.IsCancellationRequested)
            {
                return;
            }

            var selected = (_sessions.SelectedItem as DeskSessionEntry)?.DeskId;
            // devices are in "Meine Computer"; the waiting sessions are the QuickDesk hosts
            IReadOnlyList<DeskSessionEntry> waiting = [.. entries.Where(entry => entry.Kind != "device")];
            Ui.ShowItems(_sessions, waiting, waiting.FirstOrDefault(entry => entry.DeskId == selected));
            _sessionsHint.Text = waiting.Count == 0
                ? "Im Moment wartet kein PC auf dich. Erstelle ein QuickDesk-Programm und schick es dem, den du unterstützen willst – oder gib oben eine ID ein."
                : "";
            _sessionsHint.IsVisible = waiting.Count == 0;
        }
        catch (OperationCanceledException)
        {
        }
        catch (BusinessException exception)
        {
            if (!loading.IsCancellationRequested)
            {
                _sessions.ItemsSource = null;
                _sessionsHint.IsVisible = false;
                _sessionsMessage.Show(exception.Message, InfoSeverity.Warning);
                ShowServerState();
            }
        }
    }

    // ---- the mode ----

    /// <summary>"Nur ansehen" only where the server carries the modes (<see cref="DeskApi.FeatureViewMode"/>); an older server is said to be one, and the choice goes back to "Steuern".</summary>
    private async Task ShowModeAvailabilityAsync()
    {
        var account = Server;
        if (account is null)
        {
            // between two selections of the list (its source is replaced): nothing to say yet
            return;
        }

        try
        {
            var info = await DeskServers.InfoAsync(account);
            if (account.Id != Server?.Id)
            {
                return;
            }

            // Not reachable now: the choice stays as it is (the connection says what is wrong).
            if (info is not null)
            {
                _mode.SetViewAvailable(DeskServers.Carries(info, DeskApi.FeatureViewMode), $"„{account.Name}“ kennt „Nur ansehen“ nicht (der Server ist zu alt).");
            }
        }
        catch (Exception exception) when (exception is BusinessException or HttpRequestException or OperationCanceledException)
        {
        }
    }

    /// <summary>The rows are drawn again when the mode changes (the button of a row that cannot be watched says so).</summary>
    private void LoadSessionsRows()
    {
        var selected = _sessions.SelectedItem;
        var entries = _sessions.ItemsSource as IReadOnlyList<DeskSessionEntry>;
        if (entries is not null)
        {
            Ui.ShowItems(_sessions, [.. entries], selected as DeskSessionEntry);
        }
    }

    // ---- remembering ----


    /// <summary>Keeps the Desk-ID in the box as a favourite; the name is asked (the one the server knows is the suggestion).</summary>
    private async Task RememberAsync()
    {
        _idField.Error = null;
        if (Server is not { } account)
        {
            return;
        }

        if (DeskApi.ParseId(_id.Text) is not { } deskId)
        {
            _idField.Error = "Gib zuerst die Desk-ID des Computers ein, den du merken willst (neun Ziffern).";
            _id.Focus();
            return;
        }

        var suggestion = DeskFavorites.Find(account.Id, deskId)?.Name
            ?? (_sessions.ItemsSource as IEnumerable<DeskSessionEntry>)?.FirstOrDefault(entry => entry.DeskId == deskId)?.Name ?? "";
        var name = await PromptDialog.AskAsync(Ui.WindowOf(this), "Als Favorit merken", $"Name für {DeskApi.FormatId(deskId)} (zum Beispiel „Büro Frau Müller“)", suggestion, "Merken");
        if (name is null)
        {
            return;
        }

        try
        {
            DeskFavorites.Save(account.Id, deskId, name);
            RememberPrompt.Withdraw(account.Id, deskId);
            _message.Show("Gemerkt. Der Favorit steht jetzt in der Liste – auf allen Computern, die mit derselben ThixCloud verbunden sind.", InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    // ---- connecting ----

    private async Task ConnectToIdAsync()
    {
        _idField.Error = null;
        if (DeskApi.ParseId(_id.Text) is not { } deskId)
        {
            _idField.Error = "Die Desk-ID hat neun Ziffern, zum Beispiel 123 456 789.";
            _id.Focus();
            return;
        }

        await ConnectAsync(deskId, null);
    }

    private async Task ConnectAsync(string deskId, string? name)
    {
        _message.Hide();
        if (Server is not { } account)
        {
            _message.Show("Bitte zuerst einen Server wählen (Einstellungen › Server).", InfoSeverity.Warning);
            return;
        }

        // Where the server named the computer (the list), its name leads; typed by hand it is its ID.
        var known = (_sessions.ItemsSource as IEnumerable<DeskSessionEntry>)?.FirstOrDefault(entry => entry.DeskId == deskId);
        await OpenAsync(account, deskId, name ?? known?.Name, _mode.Mode, known is null ? null : known.ViewMode, known?.Kind);
    }

    /// <summary>A computer of "Meine Computer": <paramref name="mode"/> null = its standard mode, else the choice of the page. The server of the entry counts, not the one chosen above.</summary>
    private async Task ConnectComputerAsync(MyComputer computer, string? mode)
    {
        _message.Hide();
        if (DeskServers.Find(computer.ServerId) is not { } account)
        {
            _message.Show("Der Server dieses Computers ist nicht mehr eingerichtet.", InfoSeverity.Warning);
            return;
        }

        var kind = computer.Source switch
        {
            ComputerSource.OwnDevice or ComputerSource.SharedDevice => "device",
            ComputerSource.QuickHost => "quick",
            _ => null,
        };
        // a device is known to carry the modes; a favourite that nobody listed is asked (view_unsupported says no)
        await OpenAsync(account, computer.DeskId, computer.Name, mode ?? computer.Mode ?? _mode.Mode, computer.Source == ComputerSource.Favorite ? null : computer.ViewMode, kind);
    }

    private async Task OpenAsync(DeskServerAccount account, string deskId, string? name, string mode, bool? hostCanView, string? hostKind)
    {
        if (!account.IsSignedIn)
        {
            _message.Show($"Dieser Computer ist bei „{account.Name}“ nicht angemeldet. Melde dich an, dann kannst du verbinden.", InfoSeverity.Warning);
            return;
        }

        // The list says whether a host can be watched without steering (an older program cannot): said now, instead of after a round trip. An ID without a list entry just asks (view_unsupported says no).
        if (mode == DeskModes.View && hostCanView == false && DeskServers.Carries(await DeskServers.InfoAsync(account), DeskApi.FeatureViewMode))
        {
            _message.Show(DeskModeWords.HostCannotView, InfoSeverity.Warning);
            return;
        }

        // One session per computer: an open one is shown - in the mode it has, which is said when it is not the one chosen now.
        if (SessionHub.OpenSessions.FirstOrDefault(open => open.Target.ServerId == account.Id && open.Target.DeskId == deskId) is { } running && running.IsViewOnly != (mode == DeskModes.View))
        {
            _message.Show($"Mit {running.Target.Title} besteht schon eine Sitzung ({running.DirectionText}) – sie wird gezeigt. Wenn Sie anders verbinden wollen, beenden Sie sie zuerst.", InfoSeverity.Info);
        }

        SessionHub.Open(new DeskTarget(account.Id, account.Name, deskId, name ?? "") { Mode = mode, HostKind = hostKind });
    }

    private Control Row(DeskSessionEntry entry)
    {
        var details = new List<string> { DeskApi.FormatId(entry.DeskId), entry.Os == "macos" ? "macOS" : entry.Os == "windows" ? "Windows" : entry.Os };
        if (entry.Invite is { Length: > 0 } invite)
        {
            details.Add($"Einladung {invite}");
        }

        details.Add(entry.Kind == "device" ? "Gerät" : "QuickDesk");
        if (!entry.ViewMode)
        {
            details.Add("nur steuern");
        }
        var text = new StackPanel
        {
            Margin = new Thickness(14, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 2,
            Children =
            {
                new TextBlock { Text = entry.Name.Length > 0 ? entry.Name : DeskApi.FormatId(entry.DeskId), FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = string.Join(" · ", details), TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12 }.Themed("MatText.Muted"),
                new TextBlock { Text = $"wartet seit {Formats.When(entry.Since)}", TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12 }.Themed("MatText.Faint"),
            },
        };
        var viewing = _mode.Mode == DeskModes.View;
        var connect = Ui.Button(viewing ? "eye" : "play", viewing ? "Ansehen" : "Verbinden", entry.Busy ? null : "MatButton.Primary");
        connect.IsEnabled = !entry.Busy;
        AutomationProperties.SetName(connect, viewing ? $"{entry.Name} ansehen" : $"Mit {entry.Name} verbinden");
        if (viewing && !entry.ViewMode)
        {
            // an older program on the other side cannot hold "Nur ansehen": the click says so in words
            ToolTip.SetTip(connect, DeskModeWords.HostCannotView);
        }
        connect.Click += async (_, _) => await ConnectAsync(entry.DeskId, entry.Name);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        if (entry.Busy)
        {
            right.Children.Add(new StatePill(entry.ActiveMode == DeskModes.View ? "Wird angesehen" : entry.ActiveMode == DeskModes.Control ? "Wird gesteuert" : "Besetzt", "users", Tone.Warning));
        }

        right.Children.Add(connect);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), MinHeight = 56 };
        row.Children.Add(Ui.IconTile("monitor", 38, 19));
        row.Children.Add(Ui.Cell(text, 0, 1));
        row.Children.Add(Ui.Cell(right, 0, 2));
        return row;
    }

    // ---- QuickDesk ----

    private async Task CreateInviteAsync()
    {
        if (Server is not { IsSignedIn: true })
        {
            return;
        }

        var note = await PromptDialog.AskAsync(Ui.WindowOf(this), "QuickDesk erstellen",
            "Für wen? (Notiz, nur für dich – zum Beispiel „Frau Müller“)", "", "Erstellen");
        if (note is not null)
        {
            await MakeInviteAsync(note);
        }
    }

    /// <summary>Asks the server for an invitation (the note is for the supporter) and shows its card.</summary>
    internal async Task MakeInviteAsync(string note)
    {
        if (Server is not { IsSignedIn: true } account)
        {
            return;
        }

        _quickDesk.IsEnabled = false;
        try
        {
            var invite = await DeskClient.CreateInviteAsync(account.Id, note);
            _invite.Content = InviteCardOf(account, invite, note.Trim());
            _message.Hide();
            await LoadSessionsAsync();
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            ShowServerState();
        }
    }


    /// <summary>The systems an invitation offers the program for, in the order of the card, each with its name.</summary>
    internal static IReadOnlyList<(string Os, string Label)> DownloadSystems(InviteResponse invite)
    {
        var known = new[] { ("windows", "Windows"), ("macos", "macOS (Apple Silicon)"), ("macos-x64", "macOS (Intel)") };
        var offered = known.Where(system => invite.Downloads.ContainsKey(system.Item1)).ToList();
        return offered.Count > 0 ? offered : [("windows", "Windows"), ("macos", "macOS (Apple Silicon)")];
    }

    /// <summary>Loads the program into the Downloads folder and says where it is (it keeps the name the server gave it: the address is in it).</summary>
    private async Task DownloadAsync(DeskServerAccount account, InviteResponse invite, string os, string label)
    {
        try
        {
            _message.Show($"Lade QuickDesk für {label} …", InfoSeverity.Info);
            var path = await DeskClient.DownloadQuickDeskAsync(account.Id, invite, os, DeskClient.DownloadsFolder);
            _message.Show($"QuickDesk für {label} ist in „{Path.GetFileName(path)}“ gespeichert (Ordner Downloads). Schick diese Datei dem anderen – sie trägt die Adresse „{account.Name}“ und die Einladung in ihrem Namen, also nicht umbenennen.", InfoSeverity.Success);
            DownloadedFile = path;
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    /// <summary>The file of the last download (tests, and "im Ordner zeigen").</summary>
    internal string? DownloadedFile { get; private set; }

    /// <summary>The invitation: its code, the link of the program for each system with "Kopieren", and what happens next.</summary>
    private Control InviteCardOf(DeskServerAccount account, InviteResponse invite, string note)
    {
        var code = new SelectableTextBlock { Text = invite.Code, FontSize = 28, FontWeight = FontWeight.SemiBold, LetterSpacing = 4, FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace") }
            .Use(SelectableTextBlock.ForegroundProperty, "Mat.AccentText");
        AutomationProperties.SetName(code, "Code der Einladung");
        var links = new StackPanel { Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        foreach (var (os, label) in DownloadSystems(invite))
        {
            var address = DeskClient.DownloadAddress(account, invite, os);
            var text = new TextBlock { Text = address, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }.Use(TextBlock.ForegroundProperty, "Mat.Text");
            ToolTip.SetTip(text, address);
            var copy = Ui.Button("copy", "Kopieren");
            AutomationProperties.SetName(copy, $"Link für {label} kopieren");
            copy.Click += async (_, _) => await Ui.CopyTextAsync(this, address);
            var download = Ui.Button("download", "Herunterladen");
            AutomationProperties.SetName(download, $"QuickDesk für {label} herunterladen");
            download.Click += async (_, _) => await DownloadAsync(account, invite, os, label);
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*,Auto,Auto") };
            line.Children.Add(Ui.Cell(Ui.Colored(label, "Mat.TextMuted", 12.5), 0, 0));
            line.Children.Add(Ui.Cell(text, 0, 1));
            line.Children.Add(Ui.Cell(new Border { Margin = new Thickness(10, 0, 0, 0), Child = download }, 0, 2));
            line.Children.Add(Ui.Cell(new Border { Margin = new Thickness(8, 0, 0, 0), Child = copy }, 0, 3));
            links.Children.Add(line);
        }

        var head = note.Length > 0 ? $"Einladung für {note}" : "Neue Einladung";
        var content = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                Ui.Colored(head, "Mat.TextMuted", 12.5),
                code,
                links,
                new TextBlock
                {
                    Text = $"Schick den Link dem anderen. Sobald das Programm dort läuft, erscheint der PC oben unter „Wartende Sitzungen“ – ohne ID eintippen. Der Code gilt bis {Formats.When(invite.Expires)}. Das Programm ist ohne Installation und endet mit dem Schließen; der andere wird vor jedem Zugriff gefragt.",
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 10, 0, 0),
                }.Themed("MatText.Muted"),
            },
        };
        return new Border { Child = content, Padding = new Thickness(18), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1) }
            .Use(Border.BackgroundProperty, "Mat.Bg").Use(Border.BorderBrushProperty, "Mat.Border");
    }
}

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Mat.Remote.Contracts.Desk;
using MatDesktop;
using MatDesk.Look;
using MatDesk.Controls;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;
using MatDesk.Dialogs;
using MatDesk.Sessions;

namespace MatDesk.Pages;

/// <summary>
/// The start page, compact: on top TWO flat tiles for the two directions, side by side from 720 px of page width (one under the other below, the outgoing one first), told apart at a glance
/// (docs/matdesk-plan.md, step 10 D; <see cref="DirectionCard"/>). Left, "Zugriff auf diesen PC" = incoming (<see cref="SharePanel"/>: the state and the switch, the ID and the password of this computer,
/// what is allowed besides, the session that comes in; "Optionen" opens the rest of that side under the tiles). Right, "Anderen PC fernsteuern" = outgoing: the server to go through (with its sign-in) in the
/// head, the Desk-ID of the other computer and "Verbinden", the mode (<see cref="ModeChoice"/>: "Steuern" or "Nur ansehen"), "Merken" (a favourite, which MatCloud carries to every computer) and
/// "QuickDesk" (an invitation: its card with the links comes under the tiles). Under all of it, over the whole width, the bar "Diesen Computer merken?" when it asks and "Meine Computer"
/// (<see cref="MyComputersPanel"/>) - with the group "Wartet jetzt" on top: the QuickDesk hosts that wait on the chosen server. The mode counts for every "Verbinden" of the page.
/// </summary>
public sealed class StartPage : UserControl
{
    private static readonly TimeSpan SessionsEvery = TimeSpan.FromSeconds(15);

    /// <summary>The width of the page (without its margins) from which the two tiles stand side by side.</summary>
    public const double TwoColumnsFrom = 780;

    private readonly ComboBox _server = new() { MinWidth = 150, MaxWidth = 210, MinHeight = 30, Height = 30, FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _noServer = new() { Text = T("kein Server", "no server"), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
    private readonly Border _serverState = new() { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), VerticalAlignment = VerticalAlignment.Center };
    private readonly MatIcon _serverStateIcon = new() { Size = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _serverSignIn = Menus.IconButton("login", T("Anmelden", "Sign in"), iconSize: 14);
    private readonly TextBox _id = new() { Watermark = T("Desk-ID des anderen PCs", "Desk ID of the other PC"), MaxLength = 24, MinWidth = 160, FontSize = 17, MinHeight = 38, VerticalContentAlignment = VerticalAlignment.Center, FontFeatures = new FontFeatureCollection { FontFeature.Parse("tnum") } };
    private readonly Button _connect = Ui.Button("play", T("Verbinden", "Connect"), "MatButton.Primary");
    private readonly Button _remember = Menus.Small("star", T("Merken", "Remember"));
    private readonly Button _quickDesk = Menus.Small("plus", "QuickDesk");
    private readonly InfoBar _message = new() { Margin = new Thickness(0, 12, 0, 0) };
    private readonly MyComputersPanel _computers = new();
    private readonly Border _rememberBar = new() { IsVisible = false, Padding = new Thickness(16, 10), CornerRadius = new CornerRadius(DeskLook.CardRadius), Margin = new Thickness(0, 16, 0, 0) };
    private readonly TextBlock _rememberText = new() { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBox _rememberName = new() { MinWidth = 180, MaxLength = 80, Watermark = T("Name", "Name") };
    private readonly Button _rememberYes = Menus.Small("star", T("Merken", "Remember"), "MatButton.Primary");
    private readonly Button _rememberLater = Menus.Small("clock", T("Nicht jetzt", "Not now"));
    private readonly Button _rememberNever = Menus.Small("x", T("Nie fragen", "Never ask"));
    private readonly ListBox _sessions = new();
    private readonly ContentControl _invite = new();
    private readonly InvitesPanel _invites = new();
    private string? _shownInvite;
    private readonly DispatcherTimer _timer = new() { Interval = SessionsEvery };
    private readonly MatFormField _idField = new() { Margin = new Thickness(0) };
    private readonly ModeChoice _mode = new();
    private readonly Grid _tiles = new();
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private Border _controlHead = new();
    private Border _controlMark = new();
    private TextBlock _controlTitle = new();
    private bool _controlNarrow;
    private SplitRow _modeRow = null!;
    private readonly SharePanel _share;
    private readonly Control _control;
    private CancellationTokenSource? _loading;

    public StartPage()
    {
        this.Use(BackgroundProperty, "Mat.Bg");

        _server.DisplayMemberBinding = new Avalonia.Data.Binding(nameof(DeskServerAccount.Name));
        AutomationProperties.SetName(_server, "Server");
        ToolTip.SetTip(_server, T("Über welchen Server verbunden wird", "Which server to connect through"));
        _noServer.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        _serverState.Child = _serverStateIcon;
        _server.SelectionChanged += (_, _) =>
        {
            ShowServerState();
            _computers.Render();
            _ = ShowModeAvailabilityAsync();
            _ = LoadSessionsAsync();
        };
        AutomationProperties.SetName(_serverSignIn, T("Anmelden", "Sign in"));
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
            _connect.Content = new IconLabel { Icon = _mode.Mode == DeskModes.View ? "eye" : "play", Text = _mode.Mode == DeskModes.View ? T("Ansehen", "View") : T("Verbinden", "Connect") };
        };
        AutomationProperties.SetName(_id, T("Desk-ID", "Desk ID"));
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
        ToolTip.SetTip(_remember, T("Diesen Computer als Favorit merken – er steht dann auch auf deinen anderen Computern in der Liste.", "Remember this computer as a favorite – it then also shows in the list on your other computers."));
        AutomationProperties.SetName(_quickDesk, T("QuickDesk erstellen", "Create QuickDesk"));
        ToolTip.SetShowOnDisabled(_quickDesk, true);
        _computers.PageMode = () => _mode.Mode;
        _computers.ConnectRequested += (computer, mode) => _ = ConnectComputerAsync(computer, mode);
        _computers.Told += (text, severity) => _message.Show(text, severity);
        _computers.RefreshRequested += () => _ = LoadSessionsAsync();
        _computers.NarrowRowsChanged += LoadSessionsRows;
        _quickDesk.Click += async (_, _) => await CreateInviteAsync();
        _invites.Told += (text, severity) => _message.Show(text, severity);
        _invites.ShowRequested += (account, invite) => ShowInviteCard(account, invite);
        _invites.Deleted += code =>
        {
            if (_shownInvite == code)
            {
                _invite.Content = null;
                _shownInvite = null;
            }
        };

        BuildWaitingList();

        // The two tiles side by side where there is room; in a narrower window one under the other (the working one first).
        _share = new SharePanel();
        _share.OptionsToggled += open =>
        {
            if (open)
            {
                Dispatcher.UIThread.Post(() => _share.OptionsArea.BringIntoView(), DispatcherPriority.Background);
            }
        };
        _control = BuildControlTile();
        Arrange(double.MaxValue);
        SizeChanged += (_, e) => Arrange(e.NewSize.Width - 64);

        _share.OptionsArea.Margin = new Thickness(0, 12, 0, 0);
        var page = new StackPanel();
        page.Children.Add(new TextBlock { Text = AppInfo.DisplayName, Margin = new Thickness(0, 0, 0, 14) }.Themed("MatText.PageTitle"));
        page.Children.Add(_tiles);
        page.Children.Add(new MatDesk.Share.MacAccessCard(AppInfo.DisplayName, MatDesk.Core.Platform.MacAccess.Bundle(Environment.ProcessPath)) { Margin = new Thickness(0, 12, 0, 0) });
        page.Children.Add(_share.IncomingBox);
        page.Children.Add(_share.OptionsArea);
        page.Children.Add(_message);
        page.Children.Add(_invite);
        page.Children.Add(_invites);
        page.Children.Add(_rememberBar);
        page.Children.Add(new Border { Margin = new Thickness(0, 20, 0, 0), Child = _computers });
        // as wide as the window allows, up to 1240 px, at the left
        var column = new Grid { Margin = new Thickness(32, 22, 32, 28), ColumnDefinitions = { new ColumnDefinition(GridLength.Star) { MaxWidth = 1240 } } };
        column.Children.Add(page);
        _scroll.Content = column;
        Content = _scroll;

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

    /// <summary>The left tile: "Diesen PC freigeben" with its options and "Unbeaufsichtigter Zugriff".</summary>
    public SharePanel Share => _share;

    /// <summary>"Steuern | Nur ansehen" of the right tile (tests).</summary>
    public ModeChoice Mode => _mode;

    /// <summary>The head of the right tile (tests).</summary>
    public Border ControlHead => _controlHead;

    /// <summary>The tinted mark of the right tile's direction (tests).</summary>
    public Border ControlMark => _controlMark;

    /// <summary>The right tile (tests).</summary>
    public Control ControlTile => _control;

    /// <summary>Whether the two tiles stand side by side now (tests).</summary>
    public bool TilesSideBySide => _tiles.ColumnDefinitions.Count > 1;

    public ComboBox ServerChoice => _server;

    public TextBox IdBox => _id;

    public Button ConnectButton => _connect;

    public Button QuickDeskButton => _quickDesk;

    public Button RememberButton => _remember;

    /// <summary>The sign-in of the chosen server in the head of the right tile (shown while it is not signed in).</summary>
    public Button SignInButton => _serverSignIn;

    /// <summary>"Meine Computer" (the devices, the remembered computers and, on top, the waiting ones).</summary>
    public MyComputersPanel Computers => _computers;

    /// <summary>The bar "Diesen Computer merken?" (tests); visible while the question is open.</summary>
    public Border RememberBar => _rememberBar;

    public Button RememberYesButton => _rememberYes;

    public Button RememberLaterButton => _rememberLater;

    public Button RememberNeverButton => _rememberNever;

    public TextBox RememberNameBox => _rememberName;

    public string RememberText => _rememberText.Text ?? "";

    /// <summary>The waiting sessions of the chosen server: the group "Wartet jetzt" of "Meine Computer".</summary>
    public ListBox Sessions => _sessions;

    public InfoBar Message => _message;

    public MatFormField IdField => _idField;

    /// <summary>The invitation just made, as a card (tests); null before.</summary>
    public Control? InviteCard => _invite.Content as Control;

    /// <summary>"Gültige Einladungen": the user's invitations on the chosen server that still count, with "Löschen".</summary>
    public InvitesPanel Invites => _invites;

    public DeskServerAccount? Server => _server.SelectedItem as DeskServerAccount;

    public void ShowMessage(string text, InfoSeverity severity) => _message.Show(text, severity);

    // ---- the tiles ----

    private void Arrange(double width)
    {
        var two = width >= TwoColumnsFrom;
        if (_tiles.Children.Count > 0 && TilesSideBySide == two)
        {
            return;
        }

        _tiles.ColumnDefinitions = new ColumnDefinitions(two ? "*,16,*" : "*");
        _tiles.RowDefinitions = new RowDefinitions(two ? "Auto" : "Auto,12,Auto");
        _tiles.Children.Clear();
        _tiles.Children.Add(two ? Ui.Cell(_share, 0, 0) : Ui.Cell(_share, 2, 0));
        _tiles.Children.Add(two ? Ui.Cell(_control, 0, 2) : Ui.Cell(_control, 0, 0));
    }

    private Control BuildControlTile()
    {
        // not signed in: the round mark itself is the way to sign in (in the tint of a warning), so the head stays as wide as when signed in
        _serverSignIn.Width = _serverSignIn.Height = _serverSignIn.MinHeight = 26;
        _serverSignIn.MinWidth = 26;
        _serverSignIn.Padding = new Thickness(0);
        _serverSignIn.CornerRadius = new CornerRadius(13);
        _serverSignIn.Use(TemplatedControl.BackgroundProperty, Tones.Background(Tone.Warning));
        _serverSignIn.Use(TemplatedControl.ForegroundProperty, Tones.Text(Tone.Warning));
        var server = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { _noServer, _server, _serverState, _serverSignIn } };

        var idRow = new DockPanel { Children = { Ui.Docked(new Border { Margin = new Thickness(8, 0, 0, 0), Child = _connect, VerticalAlignment = VerticalAlignment.Top }, Dock.Right), _idField } };
        _connect.MinHeight = 36;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { _remember, _quickDesk } };
        // where the tile is narrow "Merken" and "QuickDesk" show their icons only (the words are their tips), the heading is smaller and the server choice narrower
        var modeRow = _modeRow = new SplitRow(_mode, actions) { Gap = 10, Shorten = SetControlNarrow };

        var tile = DirectionCard.Build(Direction.Outgoing, [idRow, modeRow], out _controlHead, out _controlTitle, out _controlMark, right: server);
        tile.VerticalAlignment = VerticalAlignment.Stretch;
        return tile;
    }

    private void SetControlNarrow(bool narrow)
    {
        _controlNarrow = narrow;
        foreach (var button in new[] { _remember, _quickDesk })
        {
            if (button.Content is IconLabel label)
            {
                label.IsTextVisible = !narrow;
            }
        }

        _server.MinWidth = narrow ? 110 : 150;
        _server.MaxWidth = narrow ? 124 : 210;
        _id.Watermark = narrow ? T("Desk-ID", "Desk ID") : T("Desk-ID des anderen PCs", "Desk ID of the other PC");
        ShowServerState();
        DirectionCard.SetNarrow(_controlTitle, narrow);
    }

    /// <summary>Whether the right tile shows its short forms because it is narrow (tests).</summary>
    public bool ControlTileNarrow => _controlNarrow;

    /// <summary>Whether the mode and its buttons stand in one line (tests).</summary>
    public bool ControlRowsInOneLine => _modeRow.IsOneLine;

    // "Wartet jetzt": compact rows like those of the list, the keyboard (Enter) and a double click connect.
    private void BuildWaitingList()
    {
        _sessions.Themed("MatList");
        _sessions.ItemContainerTheme = Ui.Theme("MatCardRow");
        _sessions.Styles.Add(new Style(selector => selector.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(Layoutable.MarginProperty, new Thickness(0, 0, 0, 1)),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(8, 5, 6, 5)),
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(DeskLook.RowRadius)),
                new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0)),
                new Setter(Layoutable.MinHeightProperty, 44d),
            },
        });
        _sessions.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<DeskSessionEntry>((item, _) => item is null ? new Panel() : Row(item), supportsRecycling: false);
        AutomationProperties.SetName(_sessions, T("Wartet jetzt", "Waiting now"));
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
        _computers.AttachWaiting(_sessions);
    }

    // ---- state ----

    private void OnChanged(object? sender, AppSettings settings) => Ui.Post(Refresh);

    private void OnComputersChanged() => Ui.Post(() => _ = _computers.LoadAsync());

    private void OnRememberChanged() => Ui.Post(ShowRememberBar);

    // ---- "Diesen Computer merken?" ----

    private void BuildRememberBar()
    {
        _rememberBar.Use(Border.BackgroundProperty, "Mat.AccentSoft");
        _rememberText.Use(TextBlock.ForegroundProperty, "Mat.Text");
        AutomationProperties.SetName(_rememberName, T("Name des Computers", "Name of the computer"));
        AutomationProperties.SetName(_rememberBar, T("Diesen Computer merken?", "Remember this computer?"));
        _rememberYes.Click += async (_, _) => await RememberAnswerAsync(accept: true);
        _rememberLater.Click += async (_, _) => await RememberAnswerAsync(accept: false);
        _rememberNever.Click += (_, _) => RememberNever();
        ToolTip.SetTip(_rememberNever, T("Nach einer Sitzung nicht mehr fragen (wieder einschalten: Einstellungen › Sitzungen).", "Don’t ask after a session any more (turn it back on: Settings › Sessions)."));
        _rememberName.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                _ = RememberAnswerAsync(accept: true);
            }
        };
        var icon = new MatIcon { Icon = "star", Size = 16, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.AccentText");
        var question = new DockPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Ui.Docked(icon, Dock.Left), _rememberText } };
        var answers = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _rememberName, _rememberYes, _rememberLater, _rememberNever } };
        _rememberBar.Child = new SplitRow(question, answers) { Gap = 14 };
        ShowRememberBar();
    }

    private void ShowRememberBar()
    {
        if (RememberPrompt.Pending is not { } question)
        {
            _rememberBar.IsVisible = false;
            return;
        }

        _rememberText.Text = F("Diesen Computer merken? {0} über „{1}“", "Remember this computer? {0} through “{1}”", DeskApi.FormatId(question.DeskId), question.ServerName);
        ToolTip.SetTip(_rememberBar, T("Dann steht er in „Meine Computer“, auch auf deinen anderen Computern.", "Then it shows in “My computers”, also on your other computers."));
        _rememberName.Text = question.SuggestedName;
        _rememberBar.IsVisible = true;
    }

    private async Task RememberAnswerAsync(bool accept)
    {
        try
        {
            if (accept)
            {
                await RememberPrompt.AcceptAsync(_rememberName.Text);
                _message.Show(T("Gemerkt. Der Computer steht jetzt in „Meine Computer“.", "Remembered. The computer is now in “My computers”."), InfoSeverity.Success);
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
        _noServer.IsVisible = !any;
        _idField.IsEnabled = _connect.IsEnabled = _remember.IsEnabled = any;
        _quickDesk.IsEnabled = false;
        ShowServerState();
        _computers.Render();
        _ = ShowModeAvailabilityAsync();
        if (!any)
        {
            // "Meine Computer" says where to set one up (one line with "Server einrichten")
            _mode.SetViewAvailable(false, T("Erst einen Server einrichten.", "Set up a server first."));
            _sessions.ItemsSource = null;
            _computers.SetWaiting(0);
            ToolTip.SetTip(_quickDesk, T("Erst einen Server einrichten.", "Set up a server first."));
        }

        _ = LoadSessionsAsync();
    }

    // The sign-in of the chosen server as a small round mark in its tone (the words are its name and its tip).
    private void ShowSignedIn(string word, string icon, Tone tone)
    {
        _serverStateIcon.Icon = icon;
        _serverStateIcon.Use(MatIcon.ForegroundProperty, Tones.Text(tone));
        _serverState.Use(Border.BackgroundProperty, Tones.Background(tone));
        AutomationProperties.SetName(_serverState, word);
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
            ShowSignedIn(T("Angemeldet", "Signed in"), "check", Tone.Success);
            ToolTip.SetTip(_serverState, F("Angemeldet als {0}", "Signed in as {0}", account.DisplayName.Length > 0 ? account.DisplayName : account.UserName));
            _serverSignIn.IsVisible = false;
            // a narrow tile leaves out the mark of the normal case (the tip of the server choice says it), so that the heading keeps its room
            _serverState.IsVisible = !_controlNarrow;
            ToolTip.SetTip(_server, F("Über welchen Server verbunden wird – {0}", "Which server to connect through – {0}", ToolTip.GetTip(_serverState)));
        }
        else
        {
            // the mark is the button "Anmelden" (where the servers may be changed); else it only says so
            ShowSignedIn(T("Nicht angemeldet", "Not signed in"), "alert", Tone.Warning);
            ToolTip.SetTip(_serverState, F("Dieser Computer ist bei „{0}“ nicht angemeldet.", "This computer is not signed in to “{0}”.", account.Name));
            ToolTip.SetTip(_serverSignIn, F("Nicht angemeldet bei „{0}“ – anmelden", "Not signed in to “{0}” – sign in", account.Name));
            _serverSignIn.IsVisible = !AccessPolicy.AreServersDisabled;
            _serverState.IsVisible = !_serverSignIn.IsVisible;
            ToolTip.SetTip(_server, T("Über welchen Server verbunden wird – nicht angemeldet", "Which server to connect through – not signed in"));
        }

        _quickDesk.IsEnabled = account.IsSignedIn && account.QuickDeskMode != DeskApi.QuickOff;
        ToolTip.SetTip(_quickDesk, account.IsSignedIn
            ? account.QuickDeskMode == DeskApi.QuickOff ? T("Dieser Server erlaubt keine QuickDesk-Programme.", "This server does not allow QuickDesk programs.") : T("QuickDesk erstellen: ein Programm ohne Installation für den, dem du helfen willst – sein PC erscheint dann unter „Wartet jetzt“.", "Create QuickDesk: a program without installation for the person you want to help – their PC then shows under “Waiting now”.")
            : T("Zuerst beim Server anmelden.", "Sign in to the server first."));
    }

    /// <summary>Reads the waiting sessions of the chosen server (no more than one read at a time; the last one wins).</summary>
    public async Task LoadSessionsAsync()
    {
        _loading?.Cancel();
        var account = Server;
        if (account is null || !account.IsSignedIn)
        {
            _computers.SetWaitingProblem(null, null);
        }

        if (account is null || !account.IsSignedIn)
        {
            _ = _invites.LoadAsync(null);
        }

        if (account is null)
        {
            return;
        }

        if (!account.IsSignedIn)
        {
            // "Meine Computer" says to sign in (in one line)
            _sessions.ItemsSource = null;
            _computers.SetWaiting(0);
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

            _ = _invites.LoadAsync(account);
            var selected = (_sessions.SelectedItem as DeskSessionEntry)?.DeskId;
            // devices are in "Meine Computer"; the waiting sessions are the QuickDesk hosts
            IReadOnlyList<DeskSessionEntry> waiting = [.. entries.Where(entry => entry.Kind != "device")];
            _computers.SetWaiting(waiting.Count);
            _computers.SetWaitingProblem(null, null);
            Ui.ShowItems(_sessions, waiting, waiting.FirstOrDefault(entry => entry.DeskId == selected));
        }
        catch (OperationCanceledException)
        {
        }
        catch (BusinessException exception)
        {
            if (!loading.IsCancellationRequested)
            {
                _sessions.ItemsSource = null;
                _computers.SetWaiting(0);
                _computers.SetWaitingProblem(account.Id, exception.Message);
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
                _mode.SetViewAvailable(DeskServers.Carries(info, DeskApi.FeatureViewMode), F("„{0}“ kennt „Nur ansehen“ nicht (der Server ist zu alt).", "“{0}” does not know “View only” (the server is too old).", account.Name));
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
            _idField.Error = T("Gib zuerst die Desk-ID des Computers ein, den du merken willst (neun Ziffern).", "First enter the Desk ID of the computer you want to remember (nine digits).");
            _id.Focus();
            return;
        }

        var suggestion = DeskComputerBooks.Find(account.Id, deskId)?.Name ?? DeskFavorites.Find(account.Id, deskId)?.Name
            ?? (_sessions.ItemsSource as IEnumerable<DeskSessionEntry>)?.FirstOrDefault(entry => entry.DeskId == deskId)?.Name ?? "";
        var name = await PromptDialog.AskAsync(Ui.WindowOf(this), T("Als Favorit merken", "Remember as favorite"), F("Name für {0} (zum Beispiel „Büro Frau Müller“)", "Name for {0} (for example “Ms. Miller’s office”)", DeskApi.FormatId(deskId)), suggestion, T("Merken", "Remember"));
        if (name is null)
        {
            return;
        }

        try
        {
            await MyComputers.RememberAsync(account.Id, deskId, name);
            RememberPrompt.Withdraw(account.Id, deskId);
            _message.Show(T("Gemerkt. Der Favorit steht jetzt in der Liste – auf allen Computern, die mit derselben MatCloud verbunden sind.", "Remembered. The favorite is now in the list – on all computers connected to the same MatCloud."), InfoSeverity.Success);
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
            _idField.Error = T("Die Desk-ID hat neun Ziffern, zum Beispiel 123 456 789.", "The Desk ID has nine digits, for example 123 456 789.");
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
            _message.Show(T("Bitte zuerst einen Server wählen (Einstellungen › Server).", "Please choose a server first (Settings › Server)."), InfoSeverity.Warning);
            return;
        }

        // Where the server named the computer (the list), its name leads; typed by hand it is its ID.
        var known = (_sessions.ItemsSource as IEnumerable<DeskSessionEntry>)?.FirstOrDefault(entry => entry.DeskId == deskId);
        await OpenAsync(account, deskId, name ?? known?.Name, _mode.Mode, known is null ? null : known.ViewMode, known?.Kind, known?.ViewOnly == true, known is null ? null : DeskHosts.DeviceOf(known));
    }

    /// <summary>A computer of "Meine Computer": <paramref name="mode"/> null = its standard mode, else the choice of the page. The server of the entry counts, not the one chosen above.</summary>
    private async Task ConnectComputerAsync(MyComputer computer, string? mode)
    {
        _message.Hide();
        if (DeskServers.Find(computer.ServerId) is not { } account)
        {
            _message.Show(T("Der Server dieses Computers ist nicht mehr eingerichtet.", "The server of this computer is no longer set up."), InfoSeverity.Warning);
            return;
        }

        var kind = computer.Source switch
        {
            ComputerSource.OwnDevice or ComputerSource.SharedDevice => "device",
            ComputerSource.QuickHost => "quick",
            _ => null,
        };
        // a device is known to carry the modes; a favourite that nobody listed is asked (view_unsupported says no)
        await OpenAsync(account, computer.DeskId, computer.Name, mode ?? computer.Mode ?? _mode.Mode, computer.Source == ComputerSource.Favorite ? null : computer.ViewMode, kind,
            computer.ViewOnly, computer.Source == ComputerSource.Favorite ? null : computer.Device);
    }

    /// <summary>
    /// Opens the session (or shows the open one). <paramref name="hostViewOnly"/> (step 17, from the list): the host can only be watched - asked for in "view" whatever was chosen (<see cref="DeskHosts.ModeFor"/>);
    /// <paramref name="hostDevice"/>: what the host is, null when not known.
    /// </summary>
    private async Task OpenAsync(DeskServerAccount account, string deskId, string? name, string mode, bool? hostCanView, string? hostKind, bool hostViewOnly = false, string? hostDevice = null)
    {
        mode = DeskHosts.ModeFor(mode, hostViewOnly);
        // Step 13: without a sign-in the session runs anonymously - when the server lists "anonymous" and the computer is not a device of the unattended access (a device always needs
        // an account with a right). Signed in, everything is as before (no limit).
        var anonymous = false;
        if (!account.IsSignedIn)
        {
            var allows = DeskServers.Carries(await DeskServers.InfoAsync(account), DeskApi.FeatureAnonymous);
            var device = hostKind == "device";
            if (!allows || device)
            {
                _message.Show(DeskAnonymousWords.NotSignedIn(account.Name, allows, device), InfoSeverity.Warning);
                return;
            }

            anonymous = true;
        }

        // The list says whether a host can be watched without steering (an older program cannot): said now, instead of after a round trip. An ID without a list entry just asks (view_unsupported says no).
        if (DeskHosts.CannotView(mode, hostCanView, hostViewOnly) && DeskServers.Carries(await DeskServers.InfoAsync(account), DeskApi.FeatureViewMode))
        {
            _message.Show(DeskModeWords.HostCannotView, InfoSeverity.Warning);
            return;
        }

        // One session per computer: an open one is shown - in the mode it has, which is said when it is not the one chosen now.
        if (SessionHub.OpenSessions.FirstOrDefault(open => open.Target.ServerId == account.Id && open.Target.DeskId == deskId) is { } running && running.IsViewOnly != (mode == DeskModes.View))
        {
            _message.Show(F("Mit {0} besteht schon eine Sitzung ({1}) – sie wird gezeigt. Wenn Sie anders verbinden wollen, beenden Sie sie zuerst.", "There is already a session with {0} ({1}) – it is shown. If you want to connect differently, end it first.", running.Target.Title, running.DirectionText), InfoSeverity.Info);
        }

        SessionHub.Open(new DeskTarget(account.Id, account.Name, deskId, name ?? "") { Mode = mode, HostKind = hostKind, Anonymous = anonymous, HostViewOnly = hostViewOnly, HostDevice = hostDevice });
    }

    // A waiting host in one line, like a computer of the list: the name, the ID as a chip, what it is and since when in the muted colour, busy, Verbinden / Ansehen (soft until the row is pointed at).
    private Control Row(DeskSessionEntry entry)
    {
        // step 17: what the host is - a PC, or a phone or tablet (QuickDesk on the iPhone/iPad) that can only be watched
        var device = DeskHosts.DeviceOf(entry);
        var system = DeskHosts.Describe(entry.Os, device);
        var kind = entry.Kind == "device" ? T("Gerät", "Device") : "QuickDesk";
        var waitingSince = F("wartet seit {0}", "waiting since {0}", Formats.When(entry.Since));
        var details = new List<string> { DeskApi.FormatId(entry.DeskId) };
        if (system.Length > 0)
        {
            details.Add(system);
        }

        if (entry.Invite is { Length: > 0 } invite)
        {
            details.Add(F("Einladung {0}", "Invitation {0}", invite));
        }

        details.Add(kind);
        if (entry.ViewOnly)
        {
            details.Add(DeskHosts.ViewOnlyTip);
        }
        else if (!entry.ViewMode)
        {
            details.Add(T("nur steuern", "control only"));
        }

        details.Add(waitingSince);
        var name = new TextBlock { Text = entry.Name.Length > 0 ? entry.Name : DeskApi.FormatId(entry.DeskId), FontWeight = FontWeight.SemiBold, FontSize = 14.5, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 280, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 10, 0) };
        name.Use(TextBlock.ForegroundProperty, "Mat.Text");
        var id = DeskLook.Chip(DeskApi.FormatId(entry.DeskId), mono: true);
        id.Margin = new Thickness(0, 0, 10, 0);
        var line = new TextBlock { Text = string.Join(" · ", new[] { system, kind, waitingSince }.Where(part => part.Length > 0)), TextTrimming = TextTrimming.CharacterEllipsis, FontSize = DeskLook.Type.Small, VerticalAlignment = VerticalAlignment.Center };
        line.Use(TextBlock.ForegroundProperty, "Mat.TextFaint");
        line.TextWrapping = TextWrapping.NoWrap;
        ToolTip.SetTip(line, string.Join("\n", details));

        // a host that can only be watched is connected in "view", whatever the page's choice
        var viewing = DeskHosts.ModeFor(_mode.Mode, entry.ViewOnly) == DeskModes.View;
        var connect = MyComputersPanel.RowAction(viewing ? "eye" : "play", viewing ? DeskHosts.ViewAction : T("Verbinden", "Connect"), _computers.NarrowRows);
        connect.IsEnabled = !entry.Busy;
        connect.Tag = "connect";
        AutomationProperties.SetName(connect, viewing ? F("{0} ansehen", "View {0}", entry.Name) : F("Mit {0} verbinden", "Connect to {0}", entry.Name));
        if (entry.ViewOnly)
        {
            ToolTip.SetTip(connect, DeskHosts.ViewOnlyTip);
        }
        else if (viewing && !entry.ViewMode)
        {
            // an older program on the other side cannot hold "Nur ansehen": the click says so in words
            ToolTip.SetTip(connect, DeskModeWords.HostCannotView);
        }

        connect.Click += async (_, _) => await ConnectAsync(entry.DeskId, entry.Name);
        // the right margin is the room of the "…" of the computers below: the buttons stand in one column
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 38, 0) };
        if (entry.ViewOnly)
        {
            right.Children.Add(MyComputersPanel.ViewOnlyPill(_computers.NarrowRows));
        }

        if (DeskQueueWords.TakenBy(entry) is { } taken)
        {
            // step 16: another supporter of the organisation has it (connected, or asking for at most 30 s) - so that two do not call the same customer
            var pill = new StatePill(taken, "user", Tone.Warning) { MaxWidth = 240 };
            ToolTip.SetTip(pill, DeskQueueWords.TakenByTip(entry));
            AutomationProperties.SetName(pill, taken);
            right.Children.Add(pill);
            details.Add(taken);
            ToolTip.SetTip(line, string.Join("\n", details));
        }
        else if (entry.Busy)
        {
            right.Children.Add(new StatePill(entry.ActiveMode == DeskModes.View ? T("Wird angesehen", "Being viewed") : entry.ActiveMode == DeskModes.Control ? T("Wird gesteuert", "Being controlled") : T("Besetzt", "Busy"), "users", Tone.Warning));
        }

        right.Children.Add(connect);
        var icon = MyComputersPanel.HostIcon(device, "Mat.AccentText");
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        row.Children.Add(icon);
        row.Children.Add(Ui.Cell(new DockPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Ui.Docked(name, Dock.Left), Ui.Docked(id, Dock.Left), line } }, 0, 1));
        row.Children.Add(Ui.Cell(right, 0, 2));
        return row;
    }

    // ---- QuickDesk ----

    private async Task CreateInviteAsync()
    {
        if (Server is not { IsSignedIn: true } account)
        {
            return;
        }

        var note = await PromptDialog.AskAsync(Ui.WindowOf(this), T("QuickDesk erstellen", "Create QuickDesk"),
            T("Für wen? (Notiz, nur für dich – zum Beispiel „Frau Müller“)", "For whom? (A note just for you – for example “Ms. Miller”)"), "", T("Erstellen", "Create"));
        if (note is null)
        {
            return;
        }

        // Step 16: on a server with designs the supporter chooses one when the organisation has more than one (its default preselected); one design or none: nothing is asked
        // and nothing sent (the server takes the default).
        DeskDesignChoice? design = null;
        if (DeskServers.Carries(await DeskServers.InfoAsync(account), DeskApi.FeatureBrand))
        {
            IReadOnlyList<DeskDesignChoice> designs;
            try
            {
                designs = await DeskClient.DesignsAsync(account.Id);
            }
            catch (BusinessException exception)
            {
                _message.Show(exception.Message, InfoSeverity.Error);
                ShowServerState();
                return;
            }

            if (designs.Count > 1)
            {
                var index = await ChoiceDialog.AskAsync(Ui.WindowOf(this), DeskQueueWords.ChooseDesignTitle, DeskQueueWords.ChooseDesignLabel,
                    [.. designs.Select(DeskQueueWords.DesignOption)], Math.Max(0, designs.ToList().FindIndex(choice => choice.IsDefault)), T("Erstellen", "Create"));
                if (index is not { } chosen)
                {
                    return;
                }

                design = designs[chosen];
            }
        }

        await MakeInviteAsync(note, design);
    }

    /// <summary>Asks the server for an invitation (the note is for the supporter; <paramref name="design"/> = the chosen design, null = the server's default) and shows its card.</summary>
    internal async Task MakeInviteAsync(string note, DeskDesignChoice? design = null)
    {
        if (Server is not { IsSignedIn: true } account)
        {
            return;
        }

        _quickDesk.IsEnabled = false;
        try
        {
            var invite = await DeskClient.CreateInviteAsync(account.Id, note, designId: design?.Id);
            var brand = DeskServers.Carries(await DeskServers.InfoAsync(account), DeskApi.FeatureBrand);
            _invite.Content = InviteCardOf(account, invite, note.Trim(), brand, design);
            _shownInvite = invite.Code;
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

    /// <summary>"Anzeigen" in "Gültige Einladungen": the card of that invitation again (its note; the design is not known any more, so the card names none).</summary>
    private void ShowInviteCard(DeskServerAccount account, InviteResponse invite)
    {
        _invite.Content = InviteCardOf(account, invite, invite.Note ?? "");
        _shownInvite = invite.Code;
        Dispatcher.UIThread.Post(() => (_invite.Content as Control)?.BringIntoView(), DispatcherPriority.Background);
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
            _message.Show(F("Lade QuickDesk für {0} …", "Downloading QuickDesk for {0} …", label), InfoSeverity.Info);
            var path = await DeskClient.DownloadQuickDeskAsync(account.Id, invite, os, DeskClient.DownloadsFolder);
            _message.Show(F("QuickDesk für {0} ist in „{1}“ gespeichert (Ordner Downloads). Schick diese Datei dem anderen – sie trägt die Adresse „{2}“ und die Einladung in ihrem Namen, also nicht umbenennen.", "QuickDesk for {0} is saved as “{1}” (Downloads folder). Send this file to the other person – its name carries the address “{2}” and the invitation, so don’t rename it.", label, Path.GetFileName(path), account.Name), InfoSeverity.Success);
            DownloadedFile = path;
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    /// <summary>The file of the last download (tests, and "im Ordner zeigen").</summary>
    internal string? DownloadedFile { get; private set; }

    /// <summary>The invitation under the tiles: its code, the link of the program for each system with "Herunterladen" and "Kopieren", and what happens next; "Schließen" puts it away.</summary>
    private Control InviteCardOf(DeskServerAccount account, InviteResponse invite, string note, bool brand = false, DeskDesignChoice? design = null)
    {
        var code = new SelectableTextBlock { Text = invite.Code, FontSize = 24, FontWeight = FontWeight.SemiBold, LetterSpacing = 4, FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace") }
            .Use(SelectableTextBlock.ForegroundProperty, "Mat.AccentText");
        AutomationProperties.SetName(code, T("Code der Einladung", "Invitation code"));
        var links = new StackPanel { Spacing = 6, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var (os, label) in DownloadSystems(invite))
        {
            var address = DeskClient.DownloadAddress(account, invite, os);
            var text = new TextBlock { Text = address, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }.Use(TextBlock.ForegroundProperty, "Mat.Text");
            ToolTip.SetTip(text, address);
            var copy = Menus.Small("copy", T("Kopieren", "Copy"));
            AutomationProperties.SetName(copy, F("Link für {0} kopieren", "Copy link for {0}", label));
            copy.Click += async (_, _) => await Ui.CopyTextAsync(this, address);
            var download = Menus.Small("download", T("Herunterladen", "Download"));
            AutomationProperties.SetName(download, F("QuickDesk für {0} herunterladen", "Download QuickDesk for {0}", label));
            download.Click += async (_, _) => await DownloadAsync(account, invite, os, label);
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*,Auto,Auto") };
            line.Children.Add(Ui.Cell(Ui.Colored(label, "Mat.TextMuted", 12.5), 0, 0));
            line.Children.Add(Ui.Cell(text, 0, 1));
            line.Children.Add(Ui.Cell(new Border { Margin = new Thickness(10, 0, 0, 0), Child = download }, 0, 2));
            line.Children.Add(Ui.Cell(new Border { Margin = new Thickness(6, 0, 0, 0), Child = copy }, 0, 3));
            links.Children.Add(line);
        }

        var close = Menus.IconButton("x", T("Einladung schließen", "Close invitation"), T("Schließen (die Einladung gilt weiter)", "Close (the invitation stays valid)"));
        close.Click += (_, _) =>
        {
            _invite.Content = null;
            _shownInvite = null;
        };
        var head = new DockPanel
        {
            Children =
            {
                Ui.Docked(close, Dock.Right),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Children = { Ui.Colored(note.Length > 0 ? F("Einladung für {0}", "Invitation for {0}", note) : T("Neue Einladung", "New invitation"), "Mat.TextMuted", 12.5), code } },
            },
        };
        var content = new StackPanel
        {
            Spacing = 2,
            Children =
            {
                head,
                links,
                new TextBlock
                {
                    Text = F("Schick den Link dem anderen. Sobald das Programm dort läuft, erscheint der PC unten unter „Wartet jetzt“ – ohne ID eintippen. Der Code gilt bis {0}. Das Programm ist ohne Installation und endet mit dem Schließen; der andere wird vor jedem Zugriff gefragt.", "Send the link to the other person. As soon as the program runs there, the PC shows below under “Waiting now” – no ID to type. The code is valid until {0}. The program needs no installation and ends when closed; the other person is asked before every access.", Formats.When(invite.Expires)),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 8, 0, 0),
                }.Themed("MatText.Muted"),
            },
        };
        if (brand)
        {
            // step 16: the design chosen (or the organisation's default); firm, team, designs and permanent links are kept in the browser
            var manage = Menus.Small("external", DeskQueueWords.ManageOrganisation, DeskLook.QuietButton);
            AutomationProperties.SetName(manage, DeskQueueWords.ManageOrganisation);
            ToolTip.SetTip(manage, DeskQueueWords.OrganisationAddress(account.ServerUrl));
            manage.Click += (_, _) => Ui.OpenExternal(DeskQueueWords.OrganisationAddress(account.ServerUrl));
            var designLine = new TextBlock { Text = DeskQueueWords.DesignLine(design), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.Muted");
            content.Children.Add(new DockPanel { Margin = new Thickness(0, 8, 0, 0), Children = { Ui.Docked(new Border { Margin = new Thickness(10, 0, 0, 0), Child = manage }, Dock.Right), designLine } });
        }

        var card = DeskLook.Card(content, new Thickness(18, 12, 14, 16));
        card.Margin = new Thickness(0, 16, 0, 0);
        return card;
    }
}

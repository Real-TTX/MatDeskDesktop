using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent.Desk;
using MatDesktop;
using ThixDesk.Controls;
using ThixDesk.Core.Business;
using ThixDesk.Core.Infrastructure;
using ThixDesk.Core.Models;
using ThixDesk.Dialogs;
using ThixDesk.Share;

namespace ThixDesk.Pages;

/// <summary>
/// "Zugriff auf diesen PC" = INCOMING (docs/thixdesk-plan.md, step 9.3 and 10 D), the left tile of the start page (a flat <see cref="DirectionCard"/>): in its head the state ("Bereit", "Verbinde …", "Aus", who is
/// asking or inside) and the switch "Diesen PC freigeben"; then this computer's Desk-ID - large, the same at every start (what that means is the tip of the small "i") - and its password with "Kopieren"
/// (both, or one of them), "Neues Kennwort" and "Optionen"; a small line of what the one who watches may do besides (clipboard, files, sound) and whether "Unbeaufsichtigter Zugriff" is on. Problems stay
/// visible in the tile (the fixed ID is busy, the server refused, the connection is lost, an agent nobody knows); so does the session that comes in (who, in which mode, "Nur noch ansehen lassen", "Beenden").
/// "Optionen" opens <see cref="OptionsArea"/>, which the page puts under both tiles: the server to go through, the three switches with their words and the last uses, the hint about handing on ID and password, and
/// "Unbeaufsichtigter Zugriff" - the switch that sets this computer up as a device of the signed-in account (the agent as a service; administrator rights, said before they are asked for), the group, "Agent
/// entfernen". While that agent is connected it holds this computer's ID, and the tile shows the ID and the state of the agent instead of starting a second host. The business is <see cref="ShareThisPc"/> and
/// <see cref="UnattendedAccess"/>; this only shows and asks.
/// </summary>
public sealed class SharePanel : UserControl
{
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Menlo, monospace");
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(20);

    /// <summary>The width of the options from which the share and the unattended access stand side by side.</summary>
    private const double OptionsTwoColumnsFrom = 760;

    // the tile
    private readonly ToggleSwitch _share = new() { OnContent = "", OffContent = "", MinWidth = 0 };
    private readonly StatePill _state = new();
    private readonly TextBlock _id = new() { FontSize = 24, FontWeight = FontWeight.SemiBold, FontFamily = Mono, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _password = new() { FontSize = 18, FontFamily = Mono, VerticalAlignment = VerticalAlignment.Center };
    private readonly MatIcon _idInfo = new() { Icon = "info", Size = 13, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _copy = Menus.IconButton("copy", "Kopieren", "Kopieren: ID und Kennwort, oder nur eins davon");
    private readonly Flyout _copyMenu;
    private readonly Button _copyBoth;
    private readonly Button _copyId;
    private readonly Button _copyPassword;
    private readonly Button _newPassword = Menus.IconButton("refresh", "Neues Kennwort", "Neues Kennwort würfeln: das alte öffnet nichts mehr. Eine laufende Sitzung bleibt.");
    private readonly Button _options = Menus.Small("sliders", "Optionen");
    private readonly WrapPanel _facts = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _problems = new() { Spacing = 4, IsVisible = false };
    private readonly InfoBar _message = new() { Margin = new Thickness(0) };
    private readonly Border _incoming = new() { Padding = new Thickness(12, 8), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), IsVisible = false };
    private readonly TextBlock _incomingText = new() { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _incomingNote = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, IsVisible = false };
    private readonly StatePill _incomingMode = new();
    private readonly Button _revoke = Menus.Small("eye", "Nur noch ansehen lassen");
    private readonly Button _endSession = Menus.Small("power", "Beenden", "MatButton.Danger");
    private Border _head = new();

    // the options
    private readonly Border _optionsArea = new() { IsVisible = false, Padding = new Thickness(18, 14, 18, 18) };
    private readonly Grid _optionsGrid = new();
    private readonly StackPanel _shareColumn = new() { Spacing = 10 };
    private readonly StackPanel _unattendedColumn = new() { Spacing = 8 };
    private readonly ComboBox _server = new() { MinWidth = 240 };
    private readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ToggleSwitch _allowClipboard = new() { OnContent = "", OffContent = "" };
    private readonly ToggleSwitch _allowFiles = new() { OnContent = "", OffContent = "" };
    private readonly ToggleSwitch _allowAudio = new() { OnContent = "", OffContent = "" };
    private readonly StackPanel _allowance = new() { Spacing = 6 };
    private readonly TextBlock _allowanceOff = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly StackPanel _notices = new() { Spacing = 2 };
    private readonly InfoBar _orphan = new() { Margin = new Thickness(0) };
    private readonly Button _removeOrphan = Ui.Button("trash", "Agent entfernen");
    private readonly ToggleSwitch _unattended = new() { OnContent = "", OffContent = "" };
    private readonly StatePill _unattendedState = new();
    private readonly ComboBox _group = new() { MinWidth = 240 };
    private readonly StackPanel _groupRow = new() { Spacing = 4, IsVisible = false };
    private readonly TextBlock _unattendedHint = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _progress = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly InfoBar _unattendedMessage = new() { Margin = new Thickness(0) };
    private readonly StackPanel _unattendedId = new() { Spacing = 2, IsVisible = false };
    private readonly TextBlock _unattendedIdText = new() { FontSize = 20, FontWeight = FontWeight.SemiBold, FontFamily = Mono };

    private readonly Avalonia.Threading.DispatcherTimer _timer = new() { Interval = Every };
    private string _fixedNote = "";
    private string _shareProblem = "";
    private string _unattendedShort = "aus";
    private Tone _unattendedTone = Tone.Muted;
    private bool _updating;
    private bool _busy;
    private CancellationTokenSource? _statusLoading;

    public SharePanel()
    {
        AutomationProperties.SetName(_server, "Server für die Freigabe");
        AutomationProperties.SetName(_share, "Diesen PC freigeben");
        ToolTip.SetTip(_share, "Diesen PC freigeben");
        AutomationProperties.SetName(_unattended, "Unbeaufsichtigter Zugriff");
        AutomationProperties.SetName(_group, "Das Gerät gehört");
        AutomationProperties.SetName(_id, "Deine Desk-ID");
        AutomationProperties.SetName(_password, "Dein Kennwort");
        AutomationProperties.SetName(_allowClipboard, "Zwischenablage für den, der zusieht");
        AutomationProperties.SetName(_allowFiles, "Dateien von dem, der zusieht, empfangen");
        AutomationProperties.SetName(_allowAudio, "Ton für den, der zusieht");
        AutomationProperties.SetName(_options, "Optionen");
        ToolTip.SetTip(_options, "Server, Zwischenablage, Dateien, Ton und der unbeaufsichtigte Zugriff");
        _server.DisplayMemberBinding = new Avalonia.Data.Binding(nameof(DeskServerAccount.Name));
        foreach (var toggle in new[] { _allowClipboard, _allowFiles, _allowAudio })
        {
            toggle.IsCheckedChanged += (_, _) =>
            {
                if (!_updating)
                {
                    ShareThisPc.SetAllowed(_allowClipboard.IsChecked == true, _allowFiles.IsChecked == true, _allowAudio.IsChecked == true);
                }
            };
        }

        var copyPanel = Menus.Panel(220);
        _copyMenu = Menus.Flyout(copyPanel);
        _copyBoth = Menus.Entry(_copyMenu, "copy", "ID und Kennwort kopieren", async () => await Ui.CopyTextAsync(this, $"ID: {ShareThisPc.State.FormattedId}\nKennwort: {ShareThisPc.State.Password}"));
        _copyId = Menus.Entry(_copyMenu, "copy", "Nur die ID kopieren", async () => await Ui.CopyTextAsync(this, ShareThisPc.State.DeskId ?? ""));
        _copyPassword = Menus.Entry(_copyMenu, "key", "Nur das Kennwort kopieren", async () => await Ui.CopyTextAsync(this, ShareThisPc.State.Password));
        copyPanel.Children.Add(_copyBoth);
        copyPanel.Children.Add(_copyId);
        copyPanel.Children.Add(_copyPassword);
        _copy.Flyout = _copyMenu;

        _removeOrphan.Click += async (_, _) => await RemoveOrphanAsync();
        _revoke.Click += async (_, _) => await ShareThisPc.RevokeControlAsync();
        _endSession.Click += async (_, _) => await ShareThisPc.EndSessionAsync();
        ToolTip.SetTip(_revoke, "Nimmt Maus und Tastatur zurück – der andere sieht weiter zu, die Sitzung bleibt.");
        _incomingNote.Use(TextBlock.ForegroundProperty, "Mat.Text");
        AutomationProperties.SetName(_incoming, "Eingehende Sitzung");
        _hint.Themed("MatText.Muted");
        _unattendedHint.Themed("MatText.Muted");
        _progress.Themed("MatText.Muted");
        _allowanceOff.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        _idInfo.Use(MatIcon.ForegroundProperty, "Mat.TextMuted");

        _server.SelectionChanged += (_, _) =>
        {
            if (!_updating)
            {
                ShowUnattended();
                _ = LoadGroupsAsync();
            }
        };
        _share.IsCheckedChanged += async (_, _) =>
        {
            if (!_updating)
            {
                await ToggleShareAsync();
            }
        };
        _newPassword.Click += (_, _) => ShareThisPc.NewPassword();
        _options.Click += (_, _) => OptionsOpen = !OptionsOpen;
        _unattended.IsCheckedChanged += async (_, _) =>
        {
            if (!_updating)
            {
                await ToggleUnattendedAsync();
            }
        };

        Content = Build();
        BuildOptions();
        _timer.Tick += (_, _) => _ = ShowUnattendedStatusAsync();
        Ui.WhileShown(this, () =>
        {
            ShareThisPc.Changed += OnShareChanged;
            SettingsService.Changed += OnSettingsChanged;
            _timer.Start();
        }, () =>
        {
            ShareThisPc.Changed -= OnShareChanged;
            SettingsService.Changed -= OnSettingsChanged;
            _timer.Stop();
        }, Refresh);
    }

    /// <summary>The options of this side ("Optionen"): the page puts them under both tiles, over the whole width. Hidden until opened.</summary>
    public Control OptionsArea => _optionsArea;

    /// <summary>Whether the options are open ("Optionen" toggles it).</summary>
    public bool OptionsOpen
    {
        get => _optionsArea.IsVisible;
        set
        {
            _optionsArea.IsVisible = value;
            MarkOptions();
            OptionsToggled?.Invoke(value);
        }
    }

    /// <summary>The options were opened or closed (the page brings them into view).</summary>
    public event Action<bool>? OptionsToggled;

    /// <summary>"Optionen" (tests).</summary>
    public Button OptionsButton => _options;

    /// <summary>"Nur noch ansehen lassen": takes the control back from the one who steers (tests).</summary>
    public Button RevokeButton => _revoke;

    /// <summary>"Beenden": ends the session in progress (tests).</summary>
    public Button EndSessionButton => _endSession;

    /// <summary>The box of the session that comes in (who, which mode): shown while somebody asks or is let in (tests).</summary>
    public Border IncomingBox => _incoming;

    public string IncomingText => _incoming.IsVisible ? _incomingText.Text ?? "" : "";

    public string IncomingNote => _incomingNote.IsVisible ? _incomingNote.Text ?? "" : "";

    public string IncomingModeText => _incoming.IsVisible ? _incomingMode.Text : "";

    /// <summary>What the ID is (it stays the ID of this PC, or it is one for this start only): the tip of the "i" at the ID, or - when the fixed ID is busy - a visible line (tests).</summary>
    public string FixedIdNote => _idInfo.IsVisible ? _fixedNote : "";

    /// <summary>The lines of the tile that say a problem (tests): the fixed ID is busy, the server refused, the connection is lost, an unknown agent.</summary>
    public IReadOnlyList<string> ProblemLines => _problems.IsVisible ? [.. _problems.Children.OfType<Control>().Select(line => ToolTip.GetTip(line) as string ?? "")] : [];

    /// <summary>The small line of the tile: what the one who watches may do besides, and the unattended access (tests).</summary>
    public string FactsText => string.Join(" ", _facts.Children.OfType<Panel>().SelectMany(panel => panel.Children.OfType<TextBlock>()).Select(text => text.Text));

    /// <summary>The words about the state of the share in the options (tests).</summary>
    public string HintText => _hint.IsVisible ? _hint.Text ?? "" : "";

    /// <summary>The head of the tile: the heading, the arrow, the tint (tests).</summary>
    public Border Head => _head;

    public ComboBox ServerChoice => _server;

    public ToggleSwitch ShareSwitch => _share;

    public ToggleSwitch UnattendedSwitch => _unattended;

    /// <summary>The three switches of what the one who watches may do besides looking and steering (tests): clipboard, files, sound.</summary>
    public (ToggleSwitch Clipboard, ToggleSwitch Files, ToggleSwitch Audio) AllowSwitches => (_allowClipboard, _allowFiles, _allowAudio);

    /// <summary>The lines of what the one who watches did with the clipboard, the sound or files (tests).</summary>
    public IReadOnlyList<string> NoticeLines => [.. _notices.Children.OfType<TextBlock>().Select(block => block.Text ?? "")];

    /// <summary>"Agent entfernen": an agent is on this computer that ThixDesk has no state for (tests).</summary>
    public Button RemoveAgentButton => _removeOrphan;

    public InfoBar AgentMessage => _orphan;

    public ComboBox GroupChoice => _group;

    /// <summary>"Kopieren": its menu has "ID und Kennwort kopieren", "Nur die ID kopieren", "Nur das Kennwort kopieren".</summary>
    public Button CopyButton => _copy;

    public Button CopyBothButton => _copyBoth;

    public Button NewPasswordButton => _newPassword;

    public Button CopyPasswordButton => _copyPassword;

    public Button CopyIdButton => _copyId;

    public TextBlock IdText => _id;

    public TextBlock PasswordText => _password;

    /// <summary>The ID shown for the unattended access in the options (tests).</summary>
    public string UnattendedIdShown => _unattendedId.IsVisible ? _unattendedIdText.Text ?? "" : "";

    public StatePill ShareState => _state;

    public StatePill UnattendedState => _unattendedState;

    public InfoBar Message => _message;

    public InfoBar UnattendedMessage => _unattendedMessage;

    public TextBlock Progress => _progress;

    public DeskServerAccount? Server => _server.SelectedItem as DeskServerAccount;

    /// <summary>The group chosen for "Unbeaufsichtigter Zugriff"; null: the account alone.</summary>
    public Guid? ChosenGroup => (_group.SelectedItem as GroupItem)?.Id;

    private sealed record GroupItem(Guid? Id, string Name, string? GroupName = null)
    {
        public override string ToString() => Name;
    }

    // ---- layout: the tile ----

    private Control Build()
    {
        // row 2: the ID (with the "i" that says what it is) and the password, the tools at the right
        var idLabel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { Ui.Colored("Ihre ID", "Mat.TextMuted", 11.5), _idInfo } };
        var idBlock = new StackPanel { Spacing = 0, Margin = new Thickness(0, 0, 22, 0), Children = { idLabel, _id } };
        var passwordBlock = new StackPanel { Spacing = 0, Children = { Ui.Colored("Kennwort", "Mat.TextMuted", 11.5), new Border { MinHeight = 32, Child = _password } } };
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Bottom, Children = { _copy, _newPassword, new Border { Width = 6 }, _options } };
        var codes = new WrapPanel { Children = { idBlock, passwordBlock } };
        var row = new DockPanel { Children = { Ui.Docked(tools, Dock.Right), codes } };

        // row 3: what is allowed besides, and the unattended access
        ToolTip.SetTip(_facts, "Was der, der zusieht, zusätzlich darf, und ob der unbeaufsichtigte Zugriff an ist – ändern unter „Optionen“.");

        BuildIncoming();
        return DirectionCard.Build(Direction.Incoming,
            [
                row,
                _facts,
                _problems,
                _incoming,
                _message,
            ], out _head, beside: _state, right: _share);
    }

    // The session that comes in: who, in which mode, and what the person can do about it - one compact box.
    private void BuildIncoming()
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { _revoke, _endSession } };
        var who = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new Border { Margin = new Thickness(0, 0, 8, 0), Child = _incomingText }, _incomingMode } };
        _incoming.Child = new StackPanel
        {
            Spacing = 4,
            Children = { new DockPanel { Children = { Ui.Docked(new Border { Margin = new Thickness(8, 0, 0, 0), Child = buttons }, Dock.Right), who } }, _incomingNote },
        };
        _incoming.Use(Border.BackgroundProperty, "Mat.DangerBg");
        _incoming.Use(Border.BorderBrushProperty, "Mat.Danger");
        _incomingText.Use(TextBlock.ForegroundProperty, "Mat.DangerText");
    }

    // ---- layout: the options ----

    private void BuildOptions()
    {
        _optionsArea.Themed("MatCard");
        _optionsArea.Padding = new Thickness(18, 12, 18, 18);
        _optionsArea.Use(Border.BorderBrushProperty, Tones.Strong(Tone.Info));
        AutomationProperties.SetName(_optionsArea, "Optionen: Zugriff auf diesen PC");
        var close = Menus.IconButton("x", "Optionen schließen");
        close.Click += (_, _) => OptionsOpen = false;
        var title = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Ui.IconTile("sliders", 26, 14, Tones.Background(Tone.Info), Tones.Text(Tone.Info)),
                Ui.Colored("Optionen – Zugriff auf diesen PC", Tones.Text(Tone.Info), MatTokens.Type.FsLg, FontWeight.SemiBold),
            },
        };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10), Children = { Ui.Docked(close, Dock.Right), title } };

        // the share: the server, what the one who watches may do besides, the last uses, the hint
        _allowance.Children.Add(Ui.Colored("Das darf, wer zusieht, zusätzlich", "Mat.TextMuted", 12));
        _allowance.Children.Add(AllowRow("clipboard", "Zwischenablage", "Text und Bilder, die du oder der andere kopiert, werden ausgetauscht.", _allowClipboard));
        _allowance.Children.Add(AllowRow("download", "Dateien empfangen", "Er kann dir Dateien schicken – sie landen nur im Ordner Downloads.", _allowFiles));
        _allowance.Children.Add(AllowRow("volume", "Ton", "Er hört den Ton dieses PCs mit.", _allowAudio));
        _allowance.Children.Add(_notices);
        _shareColumn.Children.Add(ColumnTitle("Freigabe"));
        _shareColumn.Children.Add(new StackPanel { Spacing = 4, Children = { Ui.Colored("Über welchen Server", "Mat.TextMuted", 12), _server } });
        _shareColumn.Children.Add(_allowance);
        _shareColumn.Children.Add(_allowanceOff);
        _shareColumn.Children.Add(_hint);

        // the unattended access: the switch with its state, what it does, the group, the ID, progress and problems, an agent nobody knows
        _groupRow.Children.Add(Ui.Colored("Das Gerät gehört", "Mat.TextMuted", 12));
        _groupRow.Children.Add(_group);
        _unattendedId.Children.Add(Ui.Colored("ID dieses PCs für den unbeaufsichtigten Zugriff", "Mat.TextMuted", 12));
        _unattendedId.Children.Add(_unattendedIdText);
        var unattendedRow = new DockPanel
        {
            Children =
            {
                Ui.Docked(_unattended, Dock.Right),
                new WrapPanel { Children = { new Border { Margin = new Thickness(0, 0, 10, 0), Child = ColumnTitle("Unbeaufsichtigter Zugriff") }, _unattendedState } },
            },
        };
        _unattendedColumn.Children.Add(unattendedRow);
        _unattendedColumn.Children.Add(_unattendedHint);
        _unattendedColumn.Children.Add(_groupRow);
        _unattendedColumn.Children.Add(_unattendedId);
        _unattendedColumn.Children.Add(_progress);
        _unattendedColumn.Children.Add(_unattendedMessage);
        _unattendedColumn.Children.Add(_orphan);
        _unattendedColumn.Children.Add(_removeOrphan);
        _removeOrphan.HorizontalAlignment = HorizontalAlignment.Left;

        ArrangeOptions(double.MaxValue);
        _optionsArea.SizeChanged += (_, e) => ArrangeOptions(e.NewSize.Width - 36);
        _optionsArea.Child = new StackPanel { Children = { head, _optionsGrid } };
    }

    private void ArrangeOptions(double width)
    {
        var two = width >= OptionsTwoColumnsFrom;
        var shape = two ? "two" : "one";
        if (_optionsGrid.Tag as string == shape)
        {
            return;
        }

        _optionsGrid.Tag = shape;
        _optionsGrid.ColumnDefinitions = new ColumnDefinitions(two ? "*,32,*" : "*");
        _optionsGrid.RowDefinitions = new RowDefinitions(two ? "Auto" : "Auto,20,Auto");
        _optionsGrid.Children.Clear();
        _optionsGrid.Children.Add(Ui.Cell(_shareColumn, 0, 0));
        _optionsGrid.Children.Add(two ? Ui.Cell(_unattendedColumn, 0, 2) : Ui.Cell(_unattendedColumn, 2, 0));
    }

    private static TextBlock ColumnTitle(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, FontSize = MatTokens.Type.FsMd, VerticalAlignment = VerticalAlignment.Center };

    private static Control AllowRow(string icon, string title, string description, ToggleSwitch toggle)
    {
        var glyph = new MatIcon { Icon = icon, Size = 15, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 8, 0) }.Use(MatIcon.ForegroundProperty, "Mat.TextMuted");
        var text = new StackPanel
        {
            Spacing = 0,
            Children =
            {
                new TextBlock { Text = title }.Use(TextBlock.ForegroundProperty, "Mat.Text"),
                new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, FontSize = 12 }.Use(TextBlock.ForegroundProperty, "Mat.TextMuted"),
            },
        };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 4 };
        grid.Children.Add(glyph);
        grid.Children.Add(Ui.Cell(text, 0, 1));
        toggle.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(Ui.Cell(toggle, 0, 2));
        return grid;
    }

    private void MarkOptions()
    {
        if (_optionsArea.IsVisible)
        {
            _options.Use(TemplatedControl.BackgroundProperty, "Mat.AccentSoft");
            _options.Use(TemplatedControl.ForegroundProperty, "Mat.AccentText");
        }
        else
        {
            _options.ClearValue(TemplatedControl.BackgroundProperty);
            _options.ClearValue(TemplatedControl.ForegroundProperty);
        }
    }

    // ---- state ----

    private void OnShareChanged() => Ui.Post(ShowShare);

    private void OnSettingsChanged(object? sender, AppSettings settings) => Ui.Post(() =>
    {
        ShowShare();
        ShowUnattended();
        ShowServers();
    });

    /// <summary>Shows everything again: the servers, the share, "Unbeaufsichtigter Zugriff".</summary>
    public void Refresh()
    {
        ShowServers();
        ShowShare();
        ShowUnattended();
        _ = LoadGroupsAsync();
        _ = ShowUnattendedStatusAsync();
    }

    private void ShowServers()
    {
        var accounts = DeskServers.Accounts().OrderBy(account => account.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var settings = SettingsService.Get();
        var running = ShareThisPc.State.ServerId;
        var chosen = running ?? Server?.Id ?? settings.ShareServerId ?? DeskServers.Default()?.Id;
        _updating = true;
        try
        {
            if (!_server.ItemsSource?.Cast<DeskServerAccount>().Select(account => account.Id).SequenceEqual(accounts.Select(account => account.Id)) ?? true)
            {
                _server.ItemsSource = accounts;
            }

            _server.SelectedItem = accounts.FirstOrDefault(account => account.Id == chosen) ?? accounts.FirstOrDefault();
        }
        finally
        {
            _updating = false;
        }
    }

    /// <summary>The attended share: the switch, the state, ID and password, the words about it.</summary>
    private void ShowShare()
    {
        var state = ShareThisPc.State;
        var allowed = !AccessPolicy.IsSharingDisabled;
        var any = DeskServers.Accounts().Count > 0;
        _updating = true;
        try
        {
            _share.IsChecked = state.IsOn;
        }
        finally
        {
            _updating = false;
        }

        _share.IsEnabled = allowed && any && !_busy;
        _server.IsEnabled = !state.IsOn && !_busy;
        _server.IsVisible = any;
        var showCode = state.IsOn && state.DeskId is not null;
        var agent = state.Phase == SharePhase.Agent;
        _id.Text = showCode ? state.FormattedId : "––– ––– –––";
        _password.Text = showCode && !agent ? string.Join(' ', state.Password.ToCharArray()) : agent ? "kein Kennwort" : "– – – – – –";
        _password.FontSize = agent ? 14 : 18;
        _fixedNote = agent
            ? "Diese ID gehört dem unbeaufsichtigten Zugriff dieses PCs: sein Agent läuft und hält sie."
            : state.FixedIdBusy ? ShareThisPc.FixedIdBusyText
            : state.IdIsFixed ? $"Das ist die ID dieses PCs: bei jedem Start dieselbe, solange {state.IdKeptDays ?? 90} Tage nicht ohne Nutzung vergehen. Das Kennwort ist bei jedem Start neu." : "";
        _idInfo.IsVisible = showCode && _fixedNote.Length > 0;
        ToolTip.SetTip(_idInfo, _fixedNote);
        AutomationProperties.SetHelpText(_id, _fixedNote);
        _id.Use(TextBlock.ForegroundProperty, showCode ? "Mat.Text" : "Mat.TextFaint");
        _password.Use(TextBlock.ForegroundProperty, showCode && !agent ? "Mat.Text" : "Mat.TextFaint");
        _copy.IsEnabled = _copyId.IsEnabled = showCode;
        _copyPassword.IsEnabled = _copyBoth.IsEnabled = _newPassword.IsEnabled = showCode && !agent;
        ShowIncoming(state);
        _updating = true;
        try
        {
            _allowClipboard.IsChecked = state.Allowed.Clipboard;
            _allowFiles.IsChecked = state.Allowed.Files;
            _allowAudio.IsChecked = state.Allowed.Audio;
        }
        finally
        {
            _updating = false;
        }

        _allowance.IsVisible = state.IsOn && !agent;
        _allowanceOff.IsVisible = !_allowance.IsVisible;
        _allowanceOff.Text = agent
            ? "Solange der Agent die ID hält, gelten die Regeln des unbeaufsichtigten Zugriffs."
            : "Zwischenablage, Dateien und Ton für den, der zusieht, stellst du hier ein, sobald die Freigabe an ist.";
        _notices.Children.Clear();
        foreach (var entry in ShareThisPc.RecentNotices)
        {
            var line = ShareNotices.Describe(entry.Notice, entry.Viewer);
            if (line.Length > 0)
            {
                _notices.Children.Add(new TextBlock { Text = $"{entry.Time:HH:mm}  {line}", TextWrapping = TextWrapping.Wrap, FontSize = 12 }.Use(TextBlock.ForegroundProperty, "Mat.Text"));
            }
        }

        _shareProblem = "";
        switch (state.Phase)
        {
            case SharePhase.Off:
                _state.Show("Aus", "lock", Tone.Muted);
                ToolTip.SetTip(_state, null);
                _hint.Text = !allowed
                    ? "Ein Administrator hat das Freigeben dieses PCs ausgeschaltet."
                    : !any
                        ? "ThixDesk braucht einen Server (Matgate oder MatDesk), über den es freigibt – trag ihn unter Einstellungen › Server ein."
                        : "Solange der Schalter an ist und ThixDesk läuft, steht oben die ID dieses PCs mit einem Kennwort. Wer beides kennt, kann fragen – und bekommt erst nach deinem Ja etwas zu sehen.";
                _shareProblem = !allowed ? _hint.Text : !any ? "Erst einen Server einrichten (Einstellungen › Server)." : "";
                break;
            case SharePhase.Connecting:
                _state.Show("Verbinde …", "refresh", Tone.Info);
                ToolTip.SetTip(_state, null);
                _hint.Text = state.Problem ?? "";
                _shareProblem = state.Problem ?? "";
                break;
            case SharePhase.Online:
                _state.Show("Bereit", "check", Tone.Success);
                ToolTip.SetTip(_state, "Bereit – wartet auf jemanden");
                _hint.Text = "Gib die ID und das Kennwort nur weiter, wenn du den anderen kennst. Jeder Zugriff wird bei dir erfragt; mit „Beenden“ in der roten Leiste beendest du eine Sitzung.";
                break;
            case SharePhase.Asking:
                _state.Show($"{state.Viewer} möchte {(state.AskedMode == DeskModes.View ? "ansehen" : "steuern")}", "alert", Tone.Warning);
                ToolTip.SetTip(_state, null);
                _hint.Text = "";
                break;
            case SharePhase.Watching:
                _state.Show(state.IsViewing ? $"{state.Viewer} sieht deinen Bildschirm" : $"{state.Viewer} steuert deinen PC", state.IsViewing ? "eye" : "keyboard", Tone.Danger);
                ToolTip.SetTip(_state, null);
                _hint.Text = "Ein roter Rahmen und eine Leiste zeigen das auf jedem Bildschirm. „Beenden“ in der Leiste beendet die Sitzung" + (state.IsViewing ? "." : "; „Nur noch ansehen lassen“ nimmt ihm Maus und Tastatur wieder weg.");
                break;
            case SharePhase.Agent:
                _state.Show("Über den Agent erreichbar", "check", Tone.Success);
                ToolTip.SetTip(_state, "Erreichbar über den unbeaufsichtigten Zugriff");
                _hint.Text = $"Der Agent dieses PCs ist mit „{state.ServerName}“ verbunden und hält diese ID – ThixDesk meldet keinen zweiten Host mit derselben ID an. Wer zugreifen darf, steht beim unbeaufsichtigten Zugriff (dein Konto, die Gruppe). Ein Kennwort gibt es dafür nicht. Geht der Agent weg, übernimmt ThixDesk die ID.";
                break;
            case SharePhase.Reconnecting when state.DeskId is null:
                // ThixDesk started with the switch on and the server was not there (yet): it keeps trying.
                _state.Show("Wartet auf den Server", "refresh", Tone.Warning);
                ToolTip.SetTip(_state, null);
                _hint.Text = $"{state.Problem} ThixDesk versucht es weiter; der Schalter bleibt an.";
                _shareProblem = _hint.Text;
                break;
            case SharePhase.Reconnecting:
                _state.Show("Verbindung unterbrochen", "refresh", Tone.Warning);
                ToolTip.SetTip(_state, null);
                _hint.Text = "ThixDesk verbindet sich wieder; die ID bleibt zwei Minuten deine.";
                _shareProblem = _hint.Text;
                break;
            default:
                _state.Show("Nicht möglich", "x-circle", Tone.Danger);
                ToolTip.SetTip(_state, null);
                _hint.Text = state.Problem ?? "Der Server hat diesen PC abgewiesen.";
                _shareProblem = _hint.Text;
                break;
        }

        _hint.IsVisible = _hint.Text.Length > 0;
        ShowFacts();
        ShowProblems();
    }

    // Who comes in and how: "Anna sieht Ihren Bildschirm" / "Anna steuert Ihren PC" with the mode, what is asked right now, the two buttons.
    private void ShowIncoming(ShareState state)
    {
        var asking = state.Phase == SharePhase.Asking;
        var inside = state.Phase == SharePhase.Watching;
        _incoming.IsVisible = asking || inside;
        if (!_incoming.IsVisible)
        {
            return;
        }

        var who = state.Viewer ?? "Jemand";
        if (asking)
        {
            var view = state.AskedMode == DeskModes.View;
            _incomingText.Text = view ? $"{who} möchte Ihren Bildschirm ansehen" : $"{who} möchte Ihren PC steuern";
            _incomingMode.Show(view ? "Nur ansehen" : "Steuern", view ? "eye" : "keyboard", Tone.Muted);
            _incomingNote.Text = "Die Frage steht auf dem Bildschirm: „Zulassen“ oder „Ablehnen“.";
            _incomingNote.IsVisible = true;
            _revoke.IsVisible = false;
            _endSession.IsVisible = false;
            return;
        }

        var viewing = state.IsViewing;
        _incomingText.Text = SessionOverlay.Describe(who, viewing ? DeskModes.View : DeskModes.Control, false);
        _incomingMode.Show(viewing ? "Nur ansehen" : "Steuert", viewing ? "eye" : "keyboard", Tone.Muted);
        _incomingNote.Text = state.ControlRequested ? $"{who} möchte jetzt steuern – die Frage steht auf dem Bildschirm (ohne Antwort gilt: nein)." : "";
        _incomingNote.IsVisible = _incomingNote.Text.Length > 0;
        _revoke.IsVisible = state.IsSteered;
        _endSession.IsVisible = true;
    }

    // The small line of the tile: "Erlaubt: Zwischenablage · Dateien · Ton" (while shared) and "Unbeaufsichtigt: an/aus".
    private void ShowFacts()
    {
        var state = ShareThisPc.State;
        _facts.Children.Clear();
        if (state.IsOn && state.Phase != SharePhase.Agent)
        {
            var allowed = state.Allowed;
            var parts = new List<(string Icon, string Text)>();
            if (allowed.Clipboard)
            {
                parts.Add(("clipboard", "Zwischenablage"));
            }

            if (allowed.Files)
            {
                parts.Add(("download", "Dateien"));
            }

            if (allowed.Audio)
            {
                parts.Add(("volume", "Ton"));
            }

            _facts.Children.Add(Fact(null, "Erlaubt:", "Mat.TextMuted"));
            if (parts.Count == 0)
            {
                _facts.Children.Add(Fact("eye", "nur das Bild", "Mat.Text"));
            }

            foreach (var (icon, text) in parts)
            {
                _facts.Children.Add(Fact(icon, text, "Mat.Text"));
            }

            _facts.Children.Add(Fact(null, "·", "Mat.TextFaint"));
        }

        _facts.Children.Add(Fact("shield", $"Unbeaufsichtigt: {_unattendedShort}", _unattendedTone == Tone.Muted ? "Mat.TextMuted" : Tones.Text(_unattendedTone)));
    }

    private static StackPanel Fact(string? icon, string text, string colour)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        if (icon is not null)
        {
            panel.Children.Add(new MatIcon { Icon = icon, Size = 13, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, colour));
        }

        panel.Children.Add(new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }.Use(TextBlock.ForegroundProperty, colour));
        return panel;
    }

    // What is wrong stays in the tile, short (the whole sentence is the tip): the fixed ID is busy, the share's problem, an agent nobody knows.
    private void ShowProblems()
    {
        _problems.Children.Clear();
        var state = ShareThisPc.State;
        if (state.IsOn && state.DeskId is not null && state.FixedIdBusy && state.Phase != SharePhase.Agent)
        {
            _problems.Children.Add(ProblemLine("Die feste ID ist gerade belegt – diese ID gilt nur für diesen Start.", ShareThisPc.FixedIdBusyText, Tone.Warning));
        }

        if (_shareProblem.Length > 0)
        {
            _problems.Children.Add(ProblemLine(_shareProblem, _shareProblem, state.Phase is SharePhase.Off or SharePhase.Connecting ? Tone.Muted : Tone.Warning));
        }

        if (UnattendedAccess.HasUnknownAgent && !AccessPolicy.IsUnattendedDisabled)
        {
            _problems.Children.Add(ProblemLine("Auf diesem PC läuft ein Matgate-Agent, von dem ThixDesk nichts weiß – „Optionen“.", _orphan.Text ?? "", Tone.Warning));
        }

        _problems.IsVisible = _problems.Children.Count > 0;
    }

    private static Control ProblemLine(string text, string whole, Tone tone)
    {
        var colour = tone == Tone.Muted ? "Mat.TextMuted" : Tones.Text(tone);
        var line = new DockPanel
        {
            Children =
            {
                Ui.Docked(new MatIcon { Icon = tone == Tone.Muted ? "info" : "alert", Size = 14, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 6, 0) }.Use(MatIcon.ForegroundProperty, colour), Dock.Left),
                new TextBlock { Text = text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis }.Use(TextBlock.ForegroundProperty, colour),
            },
        };
        ToolTip.SetTip(line, whole);
        return line;
    }

    /// <summary>The unattended access: what is set up, and what could be.</summary>
    private void ShowUnattended()
    {
        var state = UnattendedAccess.Current;
        var account = Server;
        var available = UnattendedAccess.IsAvailableHere;
        var allowed = !AccessPolicy.IsUnattendedDisabled && !AccessPolicy.IsSharingDisabled;
        _updating = true;
        try
        {
            _unattended.IsChecked = state is { ServerRemovalPending: false };
        }
        finally
        {
            _updating = false;
        }

        var on = _unattended.IsChecked == true;
        ShowOrphan();
        _unattended.IsEnabled = available && allowed && !_busy && (on || (account is { IsSignedIn: true } && state is null));
        _groupRow.IsVisible = !on && _group.ItemCount > 1;
        _unattendedId.IsVisible = on && state is not null;
        _unattendedIdText.Text = state is null ? "" : DeskApi.FormatId(state.DeskId);
        if (!available)
        {
            ShowUnattendedState("Nicht verfügbar", "x-circle", Tone.Muted, "nicht verfügbar");
            _unattendedHint.Text = "Den unbeaufsichtigten Zugriff gibt es für Windows (x64) und macOS.";
            return;
        }

        if (!allowed)
        {
            ShowUnattendedState("Gesperrt", "lock", Tone.Muted, "gesperrt");
            _unattendedHint.Text = "Ein Administrator hat den unbeaufsichtigten Zugriff ausgeschaltet.";
            return;
        }

        if (state is { ServerRemovalPending: true })
        {
            ShowUnattendedState("Wird abgebaut", "refresh", Tone.Warning, "wird abgebaut");
            _unattendedHint.Text = "Der Agent ist entfernt; der Server wurde nicht erreicht. ThixDesk versucht es beim nächsten Start noch einmal.";
            return;
        }

        if (on && state is not null)
        {
            var server = DeskServers.Find(state.ServerId);
            ShowUnattendedState("Eingerichtet", "check", Tone.Success, "an");
            _unattendedHint.Text = $"Dieser PC ist über „{server?.Name ?? "den Server"}“ jederzeit erreichbar – ohne dass jemand davor sitzt: {(state.Assigned == DeviceAssignment.Group ? $"für die Mitglieder der Gruppe „{state.GroupName}“" : "mit deinem Konto")} – und für die Administratoren des Servers, die dort jede Verbindung benutzen dürfen. Der Agent läuft als Dienst; sein Symbol im Infobereich zeigt, wenn jemand zusieht. Ausschalten entfernt ihn wieder.";
            return;
        }

        ShowUnattendedState("Aus", "lock", Tone.Muted, "aus");
        _unattendedHint.Text = account is null
            ? "Zuerst einen Server einrichten."
            : !account.IsSignedIn
                ? $"Zuerst bei „{account.Name}“ anmelden: Der PC wird auf dem Server deinem Konto zugeordnet."
                : "Dieser PC lässt sich dann von deinem Konto aus steuern, ohne dass jemand davor sitzt: auch bei gesperrtem Bildschirm und nach einem Neustart. Dazu richtet ThixDesk den Matgate-Agent als Dienst ein – das braucht Administratorrechte (Windows fragt, macOS fragt nach dem Kennwort).";
    }

    // The pill in the options and the short word in the tile ("Unbeaufsichtigt: an").
    private void ShowUnattendedState(string text, string icon, Tone tone, string word)
    {
        _unattendedState.Show(text, icon, tone);
        _unattendedShort = word;
        _unattendedTone = tone == Tone.Success ? Tone.Muted : tone;
        ShowFacts();
    }

    /// <summary>An agent is here that ThixDesk has no state for (settings lost, a setup that was interrupted): say so and offer to remove it.</summary>
    private void ShowOrphan()
    {
        var unknown = UnattendedAccess.HasUnknownAgent && !AccessPolicy.IsUnattendedDisabled;
        _removeOrphan.IsVisible = unknown;
        if (unknown)
        {
            _orphan.Show("Auf diesem PC läuft ein Matgate-Agent, von dem ThixDesk nichts mehr weiß (die Einstellungen sind verloren oder ein Einrichten wurde unterbrochen). Wurde er von ThixDesk eingerichtet, kann er so entfernt werden; ein von Hand installierter bleibt.", InfoSeverity.Warning);
        }
        else if (_orphan.IsVisible && _orphan.Text?.StartsWith("Auf diesem PC läuft", StringComparison.Ordinal) == true)
        {
            _orphan.Hide();
        }

        ShowProblems();
    }

    private async Task RemoveOrphanAsync()
    {
        _unattendedMessage.Hide();
        _busy = true;
        _removeOrphan.IsEnabled = false;
        try
        {
            var text = await UnattendedAccess.RemoveUnknownAgentAsync();
            _orphan.Hide();
            _unattendedMessage.Show(text, InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _unattendedMessage.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            _busy = false;
            _removeOrphan.IsEnabled = true;
            ShowUnattended();
        }
    }

    /// <summary>Asks the server whether it sees the agent (every twenty seconds while the panel is shown).</summary>
    private async Task ShowUnattendedStatusAsync()
    {
        _statusLoading?.Cancel();
        if (UnattendedAccess.Current is not { ServerRemovalPending: false } || _busy)
        {
            return;
        }

        var loading = _statusLoading = new CancellationTokenSource();
        try
        {
            var status = await UnattendedAccess.StatusAsync(askServer: true, loading.Token);
            if (loading.IsCancellationRequested || _busy)
            {
                return;
            }

            if (status.Problem is not null)
            {
                ShowUnattendedState("Eingerichtet", "alert", Tone.Warning, "an – mit Problem");
                _unattendedMessage.Show(status.Problem, InfoSeverity.Warning);
            }
            else if (status.Online == true)
            {
                ShowUnattendedState("Eingerichtet – der Agent ist verbunden", "check", Tone.Success, "an");
                _unattendedMessage.Hide();
            }
            else if (status.Online == false)
            {
                ShowUnattendedState("Eingerichtet – der Agent ist nicht verbunden", "alert", Tone.Warning, "an – Agent nicht verbunden");
                _unattendedMessage.Show("Der Server sieht den Agent im Moment nicht. Ist dieser PC aus oder offline? Läuft der Dienst „Matgate Agent“?", InfoSeverity.Warning);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task LoadGroupsAsync()
    {
        var account = Server;
        var choices = new List<GroupItem> { new(null, "Nur meinem Konto") };
        if (account is { IsSignedIn: true } && UnattendedAccess.IsAvailableHere && UnattendedAccess.Current is null)
        {
            try
            {
                choices.AddRange((await UnattendedAccess.GroupsAsync(account.Id)).Select(group => new GroupItem(group.Id, $"Der Gruppe „{group.Name}“", group.Name)));
            }
            catch (BusinessException)
            {
                // an older server, or not reachable: the account alone
            }
        }

        _updating = true;
        try
        {
            var before = ChosenGroup;
            _group.ItemsSource = choices;
            _group.SelectedItem = choices.FirstOrDefault(choice => choice.Id == before) ?? choices[0];
        }
        finally
        {
            _updating = false;
        }

        _groupRow.IsVisible = UnattendedAccess.Current is null && choices.Count > 1;
    }

    // ---- the switches ----

    private async Task ToggleShareAsync()
    {
        _message.Hide();
        try
        {
            if (_share.IsChecked == true)
            {
                if (Server is not { } account)
                {
                    throw new BusinessException("Zuerst einen Server einrichten (Einstellungen › Server).");
                }

                _busy = true;
                _share.IsEnabled = false;
                await ShareThisPc.StartAsync(account.Id);
            }
            else
            {
                ShareThisPc.Stop();
            }
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            _busy = false;
            ShowShare();
        }
    }

    private async Task ToggleUnattendedAsync()
    {
        _unattendedMessage.Hide();
        var turnOn = _unattended.IsChecked == true;
        try
        {
            if (turnOn)
            {
                if (Server is not { } account)
                {
                    throw new BusinessException("Zuerst einen Server einrichten (Einstellungen › Server).");
                }

                var group = ChosenGroup;
                var who = group is null ? $"„{account.DisplayName.NullIfEmpty() ?? account.UserName.NullIfEmpty() ?? "dein Konto"}“" : $"die Mitglieder der Gruppe „{(_group.SelectedItem as GroupItem)?.GroupName}“";
                var agreed = await ConfirmDialog.AskAsync(Ui.WindowOf(this), "Unbeaufsichtigten Zugriff einrichten?",
                    $"Dieser PC ist danach über „{account.Name}“ jederzeit erreichbar, auch ohne dass jemand davor sitzt – für {who} und für die Administratoren dieses Servers (sie dürfen dort jede Verbindung benutzen). ThixDesk richtet dafür den Matgate-Agent als Dienst ein und fragt dazu nach Administratorrechten. Der Agent zeigt nur den Bildschirm und nimmt keine Programme vom Server an. Mit dem Schalter lässt es sich wieder ausschalten.",
                    "Einrichten");
                if (!agreed)
                {
                    return;
                }

                try
                {
                    await RunBusyAsync(progress => UnattendedAccess.EnableAsync(account.Id, group, progress));
                }
                catch (ReplacementNeededException needed)
                {
                    // The agent on this PC is somebody else's (a supporter's permanent access, another server): it said so and changed nothing. Only the user's yes repeats the setup with --replace.
                    var replace = await ConfirmDialog.AskAsync(Ui.WindowOf(this), "Bestehende Fernwartung ersetzen?",
                        $"Auf diesem PC ist schon {needed.Existing ?? "eine andere Fernwartung"} eingerichtet (Matgate-Agent). Wenn Sie fortfahren, wird sie durch den unbeaufsichtigten Zugriff über „{account.Name}“ ersetzt. Die bisherige Person kann dann nicht mehr auf diesen PC zugreifen; ihr Eintrag bleibt auf deren Server stehen, sie kann ihn dort entfernen.",
                        "Ersetzen");
                    if (!replace)
                    {
                        _unattendedMessage.Show("Nichts geändert: die bestehende Fernwartung bleibt.", InfoSeverity.Info);
                        return;
                    }

                    await RunBusyAsync(progress => UnattendedAccess.EnableAsync(account.Id, group, progress, replace: true));
                }
            }
            else
            {
                await RunBusyAsync(progress => UnattendedAccess.DisableAsync(progress));
            }
        }
        catch (BusinessException exception)
        {
            _unattendedMessage.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            ShowUnattended();
            _ = LoadGroupsAsync();
            _ = ShowUnattendedStatusAsync();
        }
    }

    private async Task RunBusyAsync(Func<Action<string>, Task<UnattendedStatus>> work)
    {
        _busy = true;
        _unattended.IsEnabled = false;
        _progress.IsVisible = true;
        try
        {
            var status = await work(text => Ui.Post(() => _progress.Text = text));
            if (status.Problem is not null && status.IsOn)
            {
                _unattendedMessage.Show(status.Problem, InfoSeverity.Warning);
            }
        }
        finally
        {
            _busy = false;
            _progress.IsVisible = false;
            _progress.Text = "";
        }
    }
}

internal static class StringExtensions
{
    public static string? NullIfEmpty(this string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
}

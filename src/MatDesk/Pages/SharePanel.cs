using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent.Desk;
using MatDesktop;
using MatDesk.Look;
using MatDesk.Controls;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;
using MatDesk.Dialogs;
using MatDesk.Share;

namespace MatDesk.Pages;

/// <summary>
/// "Zugriff auf diesen PC" = INCOMING (docs/matdesk-plan.md, step 9.3 and 10 D), the left tile of the start page (a flat <see cref="DirectionCard"/>): in its head the state in a word or two ("Bereit", "Verbinde …",
/// "Aus", "Anfrage", "Wird gesteuert" - the sentence is its tip) and the switch "Diesen PC freigeben"; then this computer's Desk-ID - large, the same at every start (what that means is the tip of the small "i") - and its
/// password with "Kopieren" (both, or one of them), "Neues Kennwort" and "Optionen"; a small line of what the one who watches may do besides (clipboard, files, sound) and whether "Unbeaufsichtigter Zugriff" is on.
/// Where the tile is narrow, "Optionen" and what is allowed show their icons only (<see cref="SplitRow.Shorten"/>). Problems stay visible in the tile, one short line each with the whole sentence as the tip (the
/// fixed ID is busy, the server refused, the switch did not work, the connection is lost, an agent nobody knows). The session that comes in (who, in which mode, "Nur noch ansehen lassen", "Beenden") is
/// <see cref="IncomingBox"/>, which the page puts right under the tiles.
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

    private const double PasswordSize = 18;

    /// <summary>The own ID: as large as the flat tile allows (owner, 11.12.2026: "Die eigene ID muss auch größer sein! Grundsätzlich.").</summary>
    public const double IdSize = 28;

    /// <summary>The ID and the password in a narrow tile (the short forms, see SplitRow.Shorten): still larger than before, the tile stays flat.</summary>
    public const double IdSizeNarrow = 24;

    private const double PasswordSizeNarrow = 16;

    // the tile
    private readonly ToggleSwitch _share = new() { OnContent = "", OffContent = "", MinWidth = 0 };
    private readonly StatePill _state = new();
    private readonly TextBlock _id = new() { FontSize = IdSize, FontWeight = FontWeight.Bold, LetterSpacing = 0.5, FontFeatures = new FontFeatureCollection { FontFeature.Parse("tnum") }, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _password = new() { FontSize = PasswordSize, FontFamily = Mono, LetterSpacing = 3, VerticalAlignment = VerticalAlignment.Center };
    private readonly MatIcon _idInfo = new() { Icon = "info", Size = 13, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _copy = Menus.IconButton("copy", T("Kopieren", "Copy"), T("Kopieren: ID und Kennwort, oder nur eins davon", "Copy: ID and password, or just one of them"));
    private readonly Flyout _copyMenu;
    private readonly Button _copyBoth;
    private readonly Button _copyId;
    private readonly Button _copyPassword;
    private readonly Button _newPassword = Menus.IconButton("refresh", T("Neues Kennwort", "New password"), T("Neues Kennwort würfeln: das alte öffnet nichts mehr. Eine laufende Sitzung bleibt.", "Roll a new password: the old one no longer opens anything. A running session stays."));
    private readonly Button _options = Menus.Small("sliders", T("Optionen", "Options"));
    private readonly WrapPanel _facts = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _problems = new() { Spacing = 2, IsVisible = false };
    private readonly Border _incoming = new() { Padding = new Thickness(14, 8), CornerRadius = new CornerRadius(DeskLook.CardRadius), IsVisible = false, Margin = new Thickness(0, 12, 0, 0) };
    private readonly TextBlock _incomingText = new() { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _incomingNote = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, IsVisible = false };
    private readonly StatePill _incomingMode = new();
    private readonly Button _revoke = Menus.Small("eye", T("Nur noch ansehen lassen", "Allow viewing only"));
    private readonly Button _endSession = Menus.Small("power", T("Beenden", "End"), "MatButton.Danger");
    private Border _head = new();
    private Border _mark = new();
    private TextBlock _title = new();
    private SplitRow _codesRow = null!;
    private bool _narrow;
    private readonly Border _toolsGap = new() { Width = 4 };

    // the options
    private readonly Border _optionsArea = new() { IsVisible = false, Padding = new Thickness(18, 14, 18, 18) };
    private readonly Grid _optionsGrid = new();
    private readonly StackPanel _shareColumn = new() { Spacing = 10 };
    private readonly StackPanel _unattendedColumn = new() { Spacing = 8 };
    private readonly ComboBox _server = new() { MinWidth = 240 };
    private readonly TextBlock _serverLabel = Ui.Colored(T("Über welchen Server", "Through which server"), "Mat.TextMuted", 12);
    private readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ToggleSwitch _allowClipboard = new() { OnContent = "", OffContent = "" };
    private readonly ToggleSwitch _allowFiles = new() { OnContent = "", OffContent = "" };
    private readonly ToggleSwitch _allowAudio = new() { OnContent = "", OffContent = "" };
    private readonly ToggleSwitch _allowUsb = new() { OnContent = "", OffContent = "" };
    private Control? _allowUsbRow;
    private readonly StackPanel _allowance = new() { Spacing = 6 };
    private readonly TextBlock _allowanceOff = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly StackPanel _notices = new() { Spacing = 2 };
    private readonly InfoBar _orphan = new() { Margin = new Thickness(0) };
    private readonly Button _removeOrphan = Ui.Button("trash", T("Agent entfernen", "Remove agent"));
    private readonly ToggleSwitch _unattended = new() { OnContent = "", OffContent = "" };
    private readonly StatePill _unattendedState = new();
    private readonly ComboBox _group = new() { MinWidth = 240 };
    private readonly StackPanel _groupRow = new() { Spacing = 4, IsVisible = false };
    private readonly TextBlock _unattendedHint = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _progress = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly InfoBar _unattendedMessage = new() { Margin = new Thickness(0) };
    private readonly StackPanel _unattendedId = new() { Spacing = 2, IsVisible = false };
    private readonly TextBlock _unattendedIdText = new() { FontSize = 28, FontWeight = FontWeight.Bold, FontFeatures = new FontFeatureCollection { FontFeature.Parse("tnum") } };

    private readonly Avalonia.Threading.DispatcherTimer _timer = new() { Interval = Every };
    private readonly Avalonia.Threading.DispatcherTimer _countdown = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _incomingCounting;
    private string _fixedNote = "";
    private string _shareProblem = "";
    private string _shareProblemShort = "";
    private string _switchError = "";
    private string _unattendedShort = T("aus", "off");
    private Tone _unattendedTone = Tone.Muted;
    private bool _updating;
    private bool _busy;
    private CancellationTokenSource? _statusLoading;

    public SharePanel()
    {
        AutomationProperties.SetName(_server, T("Server für die Freigabe", "Server for sharing"));
        AutomationProperties.SetName(_share, T("Diesen PC freigeben", "Share this PC"));
        ToolTip.SetTip(_share, T("Diesen PC freigeben", "Share this PC"));
        AutomationProperties.SetName(_unattended, T("Unbeaufsichtigter Zugriff", "Unattended access"));
        AutomationProperties.SetName(_group, T("Das Gerät gehört", "The device belongs to"));
        AutomationProperties.SetName(_id, T("Deine Desk-ID", "Your Desk ID"));
        AutomationProperties.SetName(_password, T("Dein Kennwort", "Your password"));
        AutomationProperties.SetName(_allowClipboard, T("Zwischenablage für den, der zusieht", "Clipboard for the one watching"));
        AutomationProperties.SetName(_allowFiles, T("Dateien von dem, der zusieht, empfangen", "Receive files from the one watching"));
        AutomationProperties.SetName(_allowAudio, T("Ton für den, der zusieht", "Sound for the one watching"));
        AutomationProperties.SetName(_allowUsb, T("USB-Geräte dessen, der steuert", "USB devices of the one controlling"));
        AutomationProperties.SetName(_options, T("Optionen", "Options"));
        ToolTip.SetTip(_options, T("Server, Zwischenablage, Dateien, Ton und der unbeaufsichtigte Zugriff", "Server, clipboard, files, sound and unattended access"));
        _server.DisplayMemberBinding = new Avalonia.Data.Binding(nameof(DeskServerAccount.Name));
        foreach (var toggle in new[] { _allowClipboard, _allowFiles, _allowAudio, _allowUsb })
        {
            toggle.IsCheckedChanged += (_, _) =>
            {
                if (!_updating)
                {
                    ShareThisPc.SetAllowed(_allowClipboard.IsChecked == true, _allowFiles.IsChecked == true, _allowAudio.IsChecked == true, _allowUsb.IsChecked == true);
                }
            };
        }

        var copyPanel = Menus.Panel(220);
        _copyMenu = Menus.Flyout(copyPanel);
        _copyBoth = Menus.Entry(_copyMenu, "copy", T("ID und Kennwort kopieren", "Copy ID and password"), async () => await Ui.CopyTextAsync(this, F("ID: {0}\nKennwort: {1}", "ID: {0}\nPassword: {1}", ShareThisPc.State.FormattedId, ShareThisPc.State.Password)));
        _copyId = Menus.Entry(_copyMenu, "copy", T("Nur die ID kopieren", "Copy ID only"), async () => await Ui.CopyTextAsync(this, ShareThisPc.State.DeskId ?? ""));
        _copyPassword = Menus.Entry(_copyMenu, "key", T("Nur das Kennwort kopieren", "Copy password only"), async () => await Ui.CopyTextAsync(this, ShareThisPc.State.Password));
        copyPanel.Children.Add(_copyBoth);
        copyPanel.Children.Add(_copyId);
        copyPanel.Children.Add(_copyPassword);
        _copy.Flyout = _copyMenu;

        _removeOrphan.Click += async (_, _) => await RemoveOrphanAsync();
        _revoke.Click += async (_, _) => await ShareThisPc.RevokeControlAsync();
        _endSession.Click += async (_, _) => await ShareThisPc.EndSessionAsync();
        ToolTip.SetTip(_revoke, T("Nimmt Maus und Tastatur zurück – der andere sieht weiter zu, die Sitzung bleibt.", "Takes back mouse and keyboard – the other person keeps watching, the session stays."));
        _incomingNote.Use(TextBlock.ForegroundProperty, "Mat.Text");
        AutomationProperties.SetName(_incoming, T("Eingehende Sitzung", "Incoming session"));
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
        _countdown.Tick += (_, _) => Tick();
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
            _countdown.Stop();
        }, Refresh);
    }

    /// <summary>The countdown of an anonymous session that is in (step 13): the box under the tiles says the time that is left (tests call it - headless no timer runs).</summary>
    public void Tick()
    {
        if (!_incomingCounting)
        {
            _countdown.Stop();
            return;
        }

        var state = ShareThisPc.State;
        ShowIncoming(state);
        if (state.Phase == SharePhase.Watching)
        {
            ShowWatchingTip(state); // the state's tip says the time left too
        }
    }

    /// <summary>Whether the countdown of an anonymous session runs (tests).</summary>
    public bool IsCounting => _countdown.IsEnabled;

    /// <summary>The tip of the state in the head of the tile (tests).</summary>
    public string StateTip => ToolTip.GetTip(_state) as string ?? "";

    // The tip of the state while somebody is in: the sentence of the bar ("ANONYME VERBINDUNG · noch 12:41 – Anonym steuert Ihren PC" for an anonymous viewer).
    private void ShowWatchingTip(ShareState state) =>
        ToolTip.SetTip(_state, SessionOverlay.Describe(state.Viewer ?? T("Jemand", "Somebody"), state.IsViewing ? DeskModes.View : DeskModes.Control, false, state.Anonymous, state.Until));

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

    /// <summary>
    /// The box of the session that comes in (who, which mode, "Nur noch ansehen lassen", "Beenden"): shown while somebody asks or is let in. The page puts it right under the tiles, over the whole width, so that
    /// the words have room and the tiles stay flat.
    /// </summary>
    public Border IncomingBox => _incoming;

    public string IncomingText => _incoming.IsVisible ? _incomingText.Text ?? "" : "";

    public string IncomingNote => _incomingNote.IsVisible ? _incomingNote.Text ?? "" : "";

    public string IncomingModeText => _incoming.IsVisible ? _incomingMode.Text : "";

    /// <summary>What the ID is (it stays the ID of this PC, or it is one for this start only): the tip of the "i" at the ID, or - when the fixed ID is busy - a visible line (tests).</summary>
    public string FixedIdNote => _idInfo.IsVisible ? _fixedNote : "";

    /// <summary>The lines of the tile that say a problem (tests): the fixed ID is busy, the server refused, the connection is lost, an unknown agent.</summary>
    public IReadOnlyList<string> ProblemLines => _problems.IsVisible ? [.. _problems.Children.OfType<Control>().Select(line => ToolTip.GetTip(line) as string ?? "")] : [];

    /// <summary>The controls of the rows built from children - facts, problems, notices (tests: they stay the same while what they show does not change).</summary>
    public IReadOnlyList<Control> RowControls => [.. _facts.Children, .. _problems.Children, .. _notices.Children];

    /// <summary>The short words of those lines as they stand in the tile (tests).</summary>
    public IReadOnlyList<string> ProblemWords => _problems.IsVisible ? [.. _problems.Children.OfType<Control>().Select(line => line.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault()?.Text ?? "")] : [];

    /// <summary>Whether the rows of the tile show their short forms ("Optionen" and what is allowed as icons only, a smaller heading) because the tile is narrow (tests).</summary>
    public bool IsNarrow => _narrow;

    /// <summary>Whether ID, password and the tools stand in one line (tests).</summary>
    public bool CodesInOneLine => _codesRow.IsOneLine;

    /// <summary>Whether "Über welchen Server" stands in the options (only with a server to choose; tests).</summary>
    public bool ServerLabelShown => _serverLabel.IsVisible;

    /// <summary>The small line of the tile: what the one who watches may do besides, and the unattended access (tests).</summary>
    public string FactsText => string.Join(" ", _facts.Children.OfType<Panel>().SelectMany(panel => panel.Children.OfType<TextBlock>()).Select(text => text.Text));

    /// <summary>The words about the state of the share in the options (tests).</summary>
    public string HintText => _hint.IsVisible ? _hint.Text ?? "" : "";

    /// <summary>The head of the tile: the heading, the arrow, the tint (tests).</summary>
    public Border Head => _head;

    /// <summary>The tinted mark of the direction in the head (tests).</summary>
    public Border HeadMark => _mark;

    public ComboBox ServerChoice => _server;

    public ToggleSwitch ShareSwitch => _share;

    public ToggleSwitch UnattendedSwitch => _unattended;

    /// <summary>The three switches of what the one who watches may do besides looking and steering (tests): clipboard, files, sound.</summary>
    public (ToggleSwitch Clipboard, ToggleSwitch Files, ToggleSwitch Audio) AllowSwitches => (_allowClipboard, _allowFiles, _allowAudio);

    /// <summary>Step 14 B: the switch "USB-Geräte" (tests) - shown where the host takes USB devices (Windows).</summary>
    public ToggleSwitch AllowUsbSwitch => _allowUsb;

    /// <summary>The lines of what the one who watches did with the clipboard, the sound or files (tests).</summary>
    public IReadOnlyList<string> NoticeLines => [.. _notices.Children.OfType<TextBlock>().Select(block => block.Text ?? "")];

    /// <summary>"Agent entfernen": an agent is on this computer that MatDesk has no state for (tests).</summary>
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

    public InfoBar UnattendedMessage => _unattendedMessage;

    public TextBlock Progress => _progress;

    public DeskServerAccount? Server => _server.SelectedItem is DeskServerAccount shown ? DeskServers.Find(shown.Id) ?? shown : null;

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
        var idLabel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { DeskLook.Label(T("Ihre ID", "Your ID")), _idInfo } };
        var idBlock = new StackPanel { Spacing = 0, Margin = new Thickness(0, 0, 12, 0), Children = { idLabel, _id } };
        var passwordBlock = new StackPanel { Spacing = 0, Children = { DeskLook.Label(T("Kennwort", "Password")), new Border { MinHeight = 32, Child = _password } } };
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Bottom, Children = { _copy, _newPassword, _toolsGap, _options } };
        // ID and password always side by side; where the tile is narrow "Optionen" and what is allowed show only their icons (the words are their tips) and the heading is smaller - the tools go under
        // the codes only when even that does not fit
        var codes = new StackPanel { Orientation = Orientation.Horizontal, Children = { idBlock, passwordBlock } };
        _codesRow = new SplitRow(codes, tools) { Gap = 8, Shorten = SetNarrow };

        // row 3: what is allowed besides, and the unattended access
        ToolTip.SetTip(_facts, T("Was der, der zusieht, zusätzlich darf, und ob der unbeaufsichtigte Zugriff an ist – ändern unter „Optionen“.", "What the one watching may do besides, and whether unattended access is on – change it under “Options”."));

        BuildIncoming();
        return DirectionCard.Build(Direction.Incoming,
            [
                _codesRow,
                _facts,
                _problems,
            ], out _head, out _title, out _mark, beside: _state, right: _share);
    }

    // The short forms of a narrow tile (see SplitRow.Shorten).
    private void SetNarrow(bool narrow)
    {
        _narrow = narrow;
        _id.FontSize = narrow ? IdSizeNarrow : IdSize;
        if (_password.FontSize >= PasswordSizeNarrow)
        {
            _password.FontSize = narrow ? PasswordSizeNarrow : PasswordSize;
        }

        if (_options.Content is IconLabel label)
        {
            label.IsTextVisible = !narrow;
        }

        _toolsGap.IsVisible = !narrow;
        _options.Padding = narrow ? new Thickness(8, 0) : new Thickness(10, 0);
        DirectionCard.SetNarrow(_title, narrow);
        ShowFacts();
    }

    // The session that comes in: who, in which mode, and what the person can do about it - one line where there is room (the buttons go under the words where there is not), the page puts it under the tiles.
    private void BuildIncoming()
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { _revoke, _endSession } };
        var arrow = new MatIcon { Icon = "arrow-down", Size = 15, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) }.Use(MatIcon.ForegroundProperty, "Mat.DangerText");
        ToolTip.SetTip(arrow, T("Anderer PC → Dieser PC", "Other PC → This PC"));
        _incomingText.TextWrapping = TextWrapping.NoWrap;
        _incomingText.TextTrimming = TextTrimming.CharacterEllipsis;
        _incomingText.Margin = new Thickness(0, 0, 8, 0);
        _incomingMode.HorizontalAlignment = HorizontalAlignment.Left;
        var who = new DockPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Ui.Docked(arrow, Dock.Left), Ui.Docked(_incomingText, Dock.Left), _incomingMode } };
        _incoming.Child = new StackPanel
        {
            Spacing = 4,
            Children = { new SplitRow(who, buttons) { Gap = 12 }, _incomingNote },
        };
        _incoming.Use(Border.BackgroundProperty, "Mat.DangerBg");
        _incomingText.Use(TextBlock.ForegroundProperty, "Mat.DangerText");
    }

    // ---- layout: the options ----

    private void BuildOptions()
    {
        _optionsArea.Themed(DeskLook.CardTheme);
        _optionsArea.Padding = new Thickness(18, 12, 18, 18);
        AutomationProperties.SetName(_optionsArea, T("Optionen: Zugriff auf diesen PC", "Options: Access to this PC"));
        var close = Menus.IconButton("x", T("Optionen schließen", "Close options"));
        close.Click += (_, _) => OptionsOpen = false;
        var title = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Ui.IconTile("sliders", 26, 14, Tones.Background(Tone.Info), Tones.Text(Tone.Info)),
                Ui.Colored(T("Optionen – Zugriff auf diesen PC", "Options – Access to this PC"), "Mat.Text", DeskLook.Type.Card, FontWeight.SemiBold),
            },
        };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10), Children = { Ui.Docked(close, Dock.Right), title } };

        // the share: the server, what the one who watches may do besides, the last uses, the hint
        _allowance.Children.Add(Ui.Colored(T("Das darf, wer zusieht, zusätzlich", "What the one watching may also do"), "Mat.TextMuted", 12));
        _allowance.Children.Add(AllowRow("clipboard", T("Zwischenablage", "Clipboard"), T("Text und Bilder, die du oder der andere kopiert, werden ausgetauscht.", "Text and pictures that you or the other person copy are exchanged."), _allowClipboard));
        _allowance.Children.Add(AllowRow("download", T("Dateien empfangen", "Receive files"), T("Er kann dir Dateien schicken – sie landen nur im Ordner Downloads.", "They can send you files – they only land in the Downloads folder."), _allowFiles));
        _allowance.Children.Add(AllowRow("bell", T("Ton", "Sound"), T("Er hört den Ton dieses PCs mit.", "They hear the sound of this PC."), _allowAudio));
        _allowUsbRow = AllowRow("plug", T("USB-Geräte", "USB devices"), T("Wer steuert, darf USB-Geräte seines PCs hier anschließen – jedes Gerät wird einzeln gefragt, Tastaturen und Mäuse nie.", "The one controlling may attach USB devices of their PC here – you are asked for each device, never for keyboards and mice."), _allowUsb);
        _allowUsbRow.IsVisible = OperatingSystem.IsWindows();
        _allowance.Children.Add(_allowUsbRow);
        _allowance.Children.Add(_notices);
        _shareColumn.Children.Add(ColumnTitle(T("Freigabe", "Sharing")));
        _shareColumn.Children.Add(new StackPanel { Spacing = 4, Children = { _serverLabel, _server } });
        _shareColumn.Children.Add(_allowance);
        _shareColumn.Children.Add(_allowanceOff);
        _shareColumn.Children.Add(_hint);

        // the unattended access: the switch with its state, what it does, the group, the ID, progress and problems, an agent nobody knows
        _groupRow.Children.Add(Ui.Colored(T("Das Gerät gehört", "The device belongs to"), "Mat.TextMuted", 12));
        _groupRow.Children.Add(_group);
        _unattendedId.Children.Add(Ui.Colored(T("ID dieses PCs für den unbeaufsichtigten Zugriff", "ID of this PC for unattended access"), "Mat.TextMuted", 12));
        _unattendedId.Children.Add(_unattendedIdText);
        var unattendedRow = new DockPanel
        {
            Children =
            {
                Ui.Docked(_unattended, Dock.Right),
                new WrapPanel { Children = { new Border { Margin = new Thickness(0, 0, 10, 0), Child = ColumnTitle(T("Unbeaufsichtigter Zugriff", "Unattended access")) }, _unattendedState } },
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

    // ShareThisPc.Changed comes from any thread and often in bursts (every try while the server is away, every notice): one ShowShare waits at most -
    // the later ones are covered by it, since it reads the state when it runs. Posting one per event let the queue grow faster than a slow machine drew it
    // (the UI tests hung on the macOS runner with a retry every 50 ms, 12.12.2026).
    private int _shareShowPosted;

    private void OnShareChanged()
    {
        if (Interlocked.Exchange(ref _shareShowPosted, 1) == 1)
        {
            return;
        }

        Ui.Post(() =>
        {
            Volatile.Write(ref _shareShowPosted, 0);
            ShowShare();
        });
    }

    // What the rows built from children show now: they are built again only when it changed (a rebuild attaches new controls every time).
    private string? _noticesKey;
    private string? _factsKey;
    private string? _problemsKey;

    private static bool Unchanged(ref string? key, string next)
    {
        if (key == next)
        {
            return true;
        }

        key = next;
        return false;
    }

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
            // The same accounts (by id) keep the shown list; an account that changed (the master's version after the start, a sign-in) is a NEW record that is not in that list, so the
            // selection is made from the list that is shown - selecting the new record would leave the choice empty ("Zuerst einen Server einrichten" with the master there).
            var shown = _server.ItemsSource?.Cast<DeskServerAccount>().ToList();
            if (shown is null || !shown.Select(account => account.Id).SequenceEqual(accounts.Select(account => account.Id)))
            {
                _server.ItemsSource = accounts;
                shown = accounts;
            }

            _server.SelectedItem = shown.FirstOrDefault(account => account.Id == chosen) ?? shown.FirstOrDefault();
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
        _server.IsVisible = _serverLabel.IsVisible = any;
        var showCode = state.IsOn && state.DeskId is not null;
        var agent = state.Phase == SharePhase.Agent;
        _id.Text = showCode ? state.FormattedId : "––– ––– –––";
        _password.Text = showCode && !agent ? state.Password : agent ? T("kein Kennwort", "no password") : "––––––";
        _password.FontSize = agent ? 14 : _narrow ? PasswordSizeNarrow : PasswordSize;
        _password.LetterSpacing = agent ? 0 : 3;
        _fixedNote = agent
            ? T("Diese ID gehört dem unbeaufsichtigten Zugriff dieses PCs: sein Agent läuft und hält sie.", "This ID belongs to the unattended access of this PC: its agent is running and holds it.")
            : state.FixedIdBusy ? ShareThisPc.FixedIdBusyText
            : state.IdIsFixed ? F("Das ist die ID dieses PCs: bei jedem Start dieselbe, solange {0} Tage nicht ohne Nutzung vergehen. Das Kennwort ist bei jedem Start neu.", "This is the ID of this PC: the same at every start, as long as {0} days don’t pass without use. The password is new at every start.", state.IdKeptDays ?? 90) : "";
        _idInfo.IsVisible = showCode && _fixedNote.Length > 0;
        ToolTip.SetTip(_idInfo, _fixedNote);
        AutomationProperties.SetHelpText(_id, _fixedNote);
        _id.Use(TextBlock.ForegroundProperty, showCode ? "Mat.AccentText" : "Mat.TextFaint");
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
            _allowUsb.IsChecked = state.Allowed.Usb;
        }
        finally
        {
            _updating = false;
        }

        _allowance.IsVisible = state.IsOn && !agent;
        _allowanceOff.IsVisible = !_allowance.IsVisible;
        _allowanceOff.Text = agent
            ? T("Solange der Agent die ID hält, gelten die Regeln des unbeaufsichtigten Zugriffs.", "As long as the agent holds the ID, the rules of unattended access apply.")
            : T("Zwischenablage, Dateien und Ton für den, der zusieht, stellst du hier ein, sobald die Freigabe an ist.", "You set clipboard, files and sound for the one watching here once sharing is on.");
        var notices = ShareThisPc.RecentNotices
            .Select(entry => (entry.Time, Line: ShareNotices.Describe(entry.Notice, entry.Anonymous ? AnonymousWords.Name : entry.Viewer)))
            .Where(entry => entry.Line.Length > 0)
            .Select(entry => $"{entry.Time:HH:mm}  {entry.Line}")
            .ToList();
        if (!Unchanged(ref _noticesKey, string.Join("\n", notices)))
        {
            _notices.Children.Clear();
            foreach (var notice in notices)
            {
                _notices.Children.Add(new TextBlock { Text = notice, TextWrapping = TextWrapping.Wrap, FontSize = 12 }.Use(TextBlock.ForegroundProperty, "Mat.Text"));
            }
        }

        _shareProblem = _shareProblemShort = "";
        switch (state.Phase)
        {
            case SharePhase.Off:
                _state.Show(T("Aus", "Off"), "lock", Tone.Muted);
                ToolTip.SetTip(_state, null);
                _hint.Text = !allowed
                    ? T("Ein Administrator hat das Freigeben dieses PCs ausgeschaltet.", "An administrator has turned off sharing this PC.")
                    : !any
                        ? T("Diese App braucht einen Server (MatGate oder MatDesk), über den sie freigibt – trag ihn unter Einstellungen › Server ein.", "This app needs a server (MatGate or MatDesk) to share through – add it under Settings › Server.")
                        : T("Solange der Schalter an ist und MatDesk läuft, steht oben die ID dieses PCs mit einem Kennwort. Wer beides kennt, kann fragen – und bekommt erst nach deinem Ja etwas zu sehen.", "As long as the switch is on and MatDesk is running, the ID of this PC and a password are shown above. Whoever knows both can ask – and sees nothing until you say yes.");
                (_shareProblemShort, _shareProblem) = !allowed ? (T("Vom Administrator gesperrt", "Blocked by the administrator"), _hint.Text) : !any ? (T("Erst einen Server einrichten (Einstellungen › Server)", "Set up a server first (Settings › Server)"), _hint.Text) : ("", "");
                break;
            case SharePhase.Connecting:
                _state.Show(T("Verbinde …", "Connecting …"), "refresh", Tone.Info);
                ToolTip.SetTip(_state, null);
                _hint.Text = state.Problem ?? "";
                (_shareProblemShort, _shareProblem) = (Shortened(state.Problem ?? ""), state.Problem ?? "");
                break;
            case SharePhase.Online:
                _state.Show(T("Bereit", "Ready"), "check", Tone.Success);
                ToolTip.SetTip(_state, T("Bereit – wartet auf jemanden", "Ready – waiting for somebody"));
                _hint.Text = T("Gib die ID und das Kennwort nur weiter, wenn du den anderen kennst. Jeder Zugriff wird bei dir erfragt; mit „Beenden“ in der roten Leiste beendest du eine Sitzung.", "Only pass on the ID and password if you know the other person. You are asked before every access; “End” in the red bar ends a session.");
                break;
            case SharePhase.Asking:
                // short: who asks and for what is in the box under the tiles (and the tip)
                _state.Show(T("Anfrage", "Request"), "alert", Tone.Warning);
                ToolTip.SetTip(_state, (state.Anonymous ? AnonymousWords.Banner + " – " : "") + (state.AskedMode == DeskModes.View
                    ? F("{0} möchte Ihren Bildschirm ansehen", "{0} wants to view your screen", AnonymousWords.Who(state.Viewer, state.Anonymous))
                    : F("{0} möchte Ihren PC steuern", "{0} wants to control your PC", AnonymousWords.Who(state.Viewer, state.Anonymous))));
                _hint.Text = "";
                break;
            case SharePhase.Watching:
                _state.Show(state.IsViewing ? T("Wird angesehen", "Being viewed") : T("Wird gesteuert", "Being controlled"), state.IsViewing ? "eye" : "keyboard", Tone.Danger);
                ShowWatchingTip(state);
                _hint.Text = T("Ein roter Rahmen und eine Leiste zeigen das auf jedem Bildschirm. „Beenden“ in der Leiste beendet die Sitzung", "A red frame and a bar show this on every screen. “End” in the bar ends the session") + (state.IsViewing ? "." : T("; „Nur noch ansehen lassen“ nimmt ihm Maus und Tastatur wieder weg.", "; “Allow viewing only” takes mouse and keyboard away from them again."));
                break;
            case SharePhase.Agent:
                _state.Show(T("Über den Agent erreichbar", "Reachable through the agent"), "check", Tone.Success);
                ToolTip.SetTip(_state, T("Erreichbar über den unbeaufsichtigten Zugriff", "Reachable through unattended access"));
                _hint.Text = F("Der Agent dieses PCs ist mit „{0}“ verbunden und hält diese ID – diese App meldet keinen zweiten Host mit derselben ID an. Wer zugreifen darf, steht beim unbeaufsichtigten Zugriff (dein Konto, die Gruppe). Ein Kennwort gibt es dafür nicht. Geht der Agent weg, übernimmt die App die ID.", "The agent of this PC is connected to “{0}” and holds this ID – this app does not register a second host with the same ID. Who may access it is set under unattended access (your account, the group). There is no password for it. If the agent goes away, the app takes over the ID.", state.ServerName);
                break;
            case SharePhase.Reconnecting when state.DeskId is null:
                // MatDesk started with the switch on and the server was not there (yet): it keeps trying.
                _state.Show(T("Wartet auf den Server", "Waiting for the server"), "refresh", Tone.Warning);
                ToolTip.SetTip(_state, null);
                _hint.Text = F("{0} Die App versucht es weiter; der Schalter bleibt an.", "{0} The app keeps trying; the switch stays on.", state.Problem);
                (_shareProblemShort, _shareProblem) = (T("Server antwortet nicht – wird weiter versucht", "Server not responding – still trying"), _hint.Text);
                break;
            case SharePhase.Reconnecting:
                _state.Show(T("Verbindung unterbrochen", "Connection interrupted"), "refresh", Tone.Warning);
                ToolTip.SetTip(_state, null);
                _hint.Text = T("Die App verbindet sich wieder; die ID bleibt zwei Minuten deine.", "The app is reconnecting; the ID stays yours for two minutes.");
                (_shareProblemShort, _shareProblem) = (T("Verbindet sich wieder – die ID bleibt zwei Minuten", "Reconnecting – the ID stays for two minutes"), _hint.Text);
                break;
            default:
                _state.Show(T("Nicht möglich", "Not possible"), "x-circle", Tone.Danger);
                ToolTip.SetTip(_state, null);
                _hint.Text = state.Problem ?? T("Der Server hat diesen PC abgewiesen.", "The server refused this PC.");
                (_shareProblemShort, _shareProblem) = (T("Der Server lässt die Freigabe nicht zu", "The server does not allow sharing"), _hint.Text);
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

        // the countdown runs only while an anonymous session is in - it stops as soon as that session ends (the box is gone then)
        _incomingCounting = inside && state.Anonymous;
        if (!_incomingCounting)
        {
            _countdown.Stop();
        }

        if (!_incoming.IsVisible)
        {
            return;
        }

        // Step 13: an anonymous viewer is "Anonym" behind "ANONYME VERBINDUNG" (with the time that is left once he is in), never the name the server passed on.
        var who = AnonymousWords.Who(state.Viewer, state.Anonymous);
        if (asking)
        {
            var view = state.AskedMode == DeskModes.View;
            _incomingText.Text = (state.Anonymous ? AnonymousWords.Banner + " – " : "") + (view ? F("{0} möchte Ihren Bildschirm ansehen", "{0} wants to view your screen", who) : F("{0} möchte Ihren PC steuern", "{0} wants to control your PC", who));
            ToolTip.SetTip(_incomingText, _incomingText.Text);
            _incomingMode.Show(view ? T("Nur ansehen", "View only") : T("Steuern", "Control"), view ? "eye" : "keyboard", Tone.Muted);
            _incomingNote.Text = T("Die Frage steht auf dem Bildschirm: „Zulassen“ oder „Ablehnen“.", "The question is on the screen: “Allow” or “Decline”.");
            _incomingNote.IsVisible = true;
            _revoke.IsVisible = false;
            _endSession.IsVisible = false;
            return;
        }

        var viewing = state.IsViewing;
        _incomingText.Text = SessionOverlay.Describe(who, viewing ? DeskModes.View : DeskModes.Control, false, state.Anonymous, state.Until);
        ToolTip.SetTip(_incomingText, _incomingText.Text);
        if (_incomingCounting)
        {
            _countdown.Start();
        }
        _incomingMode.Show(viewing ? T("Nur ansehen", "View only") : T("Steuert", "Controlling"), viewing ? "eye" : "keyboard", Tone.Muted);
        _incomingNote.Text = state.ControlRequested ? F("{0} möchte jetzt steuern – die Frage steht auf dem Bildschirm (ohne Antwort gilt: nein).", "{0} wants to take control now – the question is on the screen (no answer means no).", who) : "";
        _incomingNote.IsVisible = _incomingNote.Text.Length > 0;
        _revoke.IsVisible = state.IsSteered;
        _endSession.IsVisible = true;
    }

    // The small line of the tile: "Erlaubt: Zwischenablage · Dateien · Ton" (while shared) and "Unbeaufsichtigt: an/aus".
    private void ShowFacts()
    {
        var state = ShareThisPc.State;
        var withAllowed = state.IsOn && state.Phase != SharePhase.Agent;
        if (Unchanged(ref _factsKey, $"{withAllowed}|{state.Allowed}|{_narrow}|{_unattendedShort}|{_unattendedTone}"))
        {
            return;
        }

        _facts.Children.Clear();
        if (withAllowed)
        {
            var allowed = state.Allowed;
            var parts = new List<(string Icon, string Text)>();
            if (allowed.Clipboard)
            {
                parts.Add(("clipboard", T("Zwischenablage", "Clipboard")));
            }

            if (allowed.Files)
            {
                parts.Add(("download", T("Dateien", "Files")));
            }

            if (allowed.Audio)
            {
                parts.Add(("bell", T("Ton", "Sound")));
            }

            _facts.Children.Add(Fact(null, T("Erlaubt:", "Allowed:"), "Mat.TextMuted"));
            if (parts.Count == 0)
            {
                _facts.Children.Add(Fact("eye", T("nur das Bild", "picture only"), "Mat.Text"));
            }

            foreach (var (icon, text) in parts)
            {
                // a narrow tile shows the icons only; the word is their tip
                _facts.Children.Add(Fact(icon, text, "Mat.Text", wordShown: !_narrow));
            }

            _facts.Children.Add(Fact(null, "·", "Mat.TextFaint"));
        }

        _facts.Children.Add(Fact("shield", F("Unbeaufsichtigt: {0}", "Unattended: {0}", _unattendedShort), _unattendedTone == Tone.Muted ? "Mat.TextMuted" : Tones.Text(_unattendedTone)));
    }

    private static StackPanel Fact(string? icon, string text, string colour, bool wordShown = true)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        if (icon is not null)
        {
            panel.Children.Add(new MatIcon { Icon = icon, Size = 13, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, colour));
        }

        panel.Children.Add(new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, IsVisible = wordShown }.Use(TextBlock.ForegroundProperty, colour));
        if (!wordShown)
        {
            ToolTip.SetTip(panel, text);
            AutomationProperties.SetName(panel, text);
        }

        return panel;
    }

    // What is wrong stays in the tile, in one short line each (the whole sentence is the tip): the fixed ID is busy, the share's problem, the switch that did not work, an agent nobody knows.
    private void ShowProblems()
    {
        var lines = new List<(string Text, string Whole, Tone Tone)>();
        var state = ShareThisPc.State;
        if (state.IsOn && state.DeskId is not null && state.FixedIdBusy && state.Phase != SharePhase.Agent)
        {
            lines.Add((T("Feste ID belegt – diese ID gilt nur für diesen Start", "Fixed ID in use – this ID is for this start only"), ShareThisPc.FixedIdBusyText, Tone.Warning));
        }

        if (_shareProblem.Length > 0)
        {
            lines.Add((_shareProblemShort.Length > 0 ? _shareProblemShort : Shortened(_shareProblem), _shareProblem, state.Phase is SharePhase.Off or SharePhase.Connecting ? Tone.Muted : Tone.Warning));
        }

        if (_switchError.Length > 0)
        {
            lines.Add((T("Nicht freigegeben: ", "Not shared: ") + Shortened(_switchError), _switchError, Tone.Danger));
        }

        if (UnattendedAccess.HasUnknownAgent && !AccessPolicy.IsUnattendedDisabled)
        {
            lines.Add((T("Unbekannter MatGate-Agent auf diesem PC – „Optionen“", "Unknown MatGate agent on this PC – “Options”"), _orphan.Text ?? "", Tone.Warning));
        }

        if (!Unchanged(ref _problemsKey, string.Join("\n", lines.Select(line => $"{line.Tone}|{line.Text}|{line.Whole}"))))
        {
            _problems.Children.Clear();
            foreach (var (text, whole, tone) in lines)
            {
                _problems.Children.Add(ProblemLine(text, whole, tone));
            }
        }

        _problems.IsVisible = lines.Count > 0;
    }

    /// <summary>The first part of a sentence (up to a bracket, a dash, a semicolon or the end of the first sentence): what fits into one short line; the whole sentence is the tip.</summary>
    internal static string Shortened(string sentence)
    {
        var text = sentence.Trim();
        var cut = new[] { " (", " – ", "; ", ". " }.Select(mark => text.IndexOf(mark, StringComparison.Ordinal)).Where(index => index > 0).DefaultIfEmpty(-1).Min();
        text = cut > 0 ? text[..cut] : text;
        return text.TrimEnd('.', ' ');
    }

    private static Control ProblemLine(string text, string whole, Tone tone)
    {
        var colour = tone == Tone.Muted ? "Mat.TextMuted" : Tones.Text(tone);
        var line = new DockPanel
        {
            Children =
            {
                Ui.Docked(new MatIcon { Icon = tone == Tone.Muted ? "info" : "alert", Size = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) }.Use(MatIcon.ForegroundProperty, colour), Dock.Left),
                new TextBlock { Text = text, FontSize = 12.5, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis }.Use(TextBlock.ForegroundProperty, colour),
            },
        };
        ToolTip.SetTip(line, whole);
        AutomationProperties.SetHelpText(line, whole);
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
            ShowUnattendedState(T("Nicht verfügbar", "Not available"), "x-circle", Tone.Muted, T("nicht verfügbar", "not available"));
            _unattendedHint.Text = T("Den unbeaufsichtigten Zugriff gibt es für Windows (x64) und macOS.", "Unattended access is available for Windows (x64) and macOS.");
            return;
        }

        if (!allowed)
        {
            ShowUnattendedState(T("Gesperrt", "Blocked"), "lock", Tone.Muted, T("gesperrt", "blocked"));
            _unattendedHint.Text = T("Ein Administrator hat den unbeaufsichtigten Zugriff ausgeschaltet.", "An administrator has turned off unattended access.");
            return;
        }

        if (state is { ServerRemovalPending: true })
        {
            ShowUnattendedState(T("Wird abgebaut", "Being removed"), "refresh", Tone.Warning, T("wird abgebaut", "being removed"));
            _unattendedHint.Text = T("Der Agent ist entfernt; der Server wurde nicht erreicht. Die App versucht es beim nächsten Start noch einmal.", "The agent has been removed; the server could not be reached. The app will try again at the next start.");
            return;
        }

        if (on && state is not null)
        {
            var server = DeskServers.Find(state.ServerId);
            ShowUnattendedState(T("Eingerichtet", "Set up"), "check", Tone.Success, T("an", "on"));
            _unattendedHint.Text = F("Dieser PC ist über „{0}“ jederzeit erreichbar – ohne dass jemand davor sitzt: {1} – und für die Administratoren des Servers, die dort jede Verbindung benutzen dürfen. Der Agent läuft als Dienst; sein Symbol im Infobereich zeigt, wenn jemand zusieht. Ausschalten entfernt ihn wieder.",
                "This PC can be reached through “{0}” at any time – without anybody sitting in front of it: {1} – and for the administrators of the server, who may use every connection there. The agent runs as a service; its icon in the notification area shows when somebody is watching. Turning it off removes it again.",
                server?.Name ?? T("den Server", "the server"),
                state.Assigned == DeviceAssignment.Group ? F("für die Mitglieder der Gruppe „{0}“", "for the members of the group “{0}”", state.GroupName) : T("mit deinem Konto", "with your account"));
            return;
        }

        ShowUnattendedState(T("Aus", "Off"), "lock", Tone.Muted, T("aus", "off"));
        _unattendedHint.Text = account is null
            ? T("Zuerst einen Server einrichten.", "Set up a server first.")
            : !account.IsSignedIn
                ? F("Zuerst bei „{0}“ anmelden: Der PC wird auf dem Server deinem Konto zugeordnet.", "Sign in to “{0}” first: the PC is assigned to your account on the server.", account.Name)
                : T("Dieser PC lässt sich dann von deinem Konto aus steuern, ohne dass jemand davor sitzt: auch bei gesperrtem Bildschirm und nach einem Neustart. Dazu richtet die App den MatGate-Agent als Dienst ein – das braucht Administratorrechte (Windows fragt, macOS fragt nach dem Kennwort).", "This PC can then be controlled from your account without anybody sitting in front of it: even with a locked screen and after a restart. For this the app sets up the MatGate agent as a service – that needs administrator rights (Windows asks, macOS asks for the password).");
    }

    // The pill in the options and the short word in the tile ("Unbeaufsichtigt: an").
    private void ShowUnattendedState(string text, string icon, Tone tone, string word)
    {
        _unattendedState.Show(text, icon, tone);
        _unattendedShort = word;
        _unattendedTone = tone == Tone.Success ? Tone.Muted : tone;
        ShowFacts();
    }

    /// <summary>An agent is here that MatDesk has no state for (settings lost, a setup that was interrupted): say so and offer to remove it.</summary>
    private void ShowOrphan()
    {
        var unknown = UnattendedAccess.HasUnknownAgent && !AccessPolicy.IsUnattendedDisabled;
        _removeOrphan.IsVisible = unknown;
        if (unknown)
        {
            _orphan.Show(T("Auf diesem PC läuft ein MatGate-Agent, von dem diese App nichts mehr weiß (die Einstellungen sind verloren oder ein Einrichten wurde unterbrochen). Wurde er von dieser App eingerichtet, kann er so entfernt werden; ein von Hand installierter bleibt.", "A MatGate agent is running on this PC that this app no longer knows about (the settings were lost or a setup was interrupted). If this app set it up, it can be removed here; one installed by hand stays."), InfoSeverity.Warning);
        }
        else if (_orphan.IsVisible && _orphan.Text?.StartsWith(T("Auf diesem PC läuft", "A MatGate agent is running on this PC"), StringComparison.Ordinal) == true)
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
                ShowUnattendedState(T("Eingerichtet", "Set up"), "alert", Tone.Warning, T("an – mit Problem", "on – with a problem"));
                _unattendedMessage.Show(status.Problem, InfoSeverity.Warning);
            }
            else if (status.Online == true)
            {
                ShowUnattendedState(T("Eingerichtet – der Agent ist verbunden", "Set up – the agent is connected"), "check", Tone.Success, T("an", "on"));
                _unattendedMessage.Hide();
            }
            else if (status.Online == false)
            {
                ShowUnattendedState(T("Eingerichtet – der Agent ist nicht verbunden", "Set up – the agent is not connected"), "alert", Tone.Warning, T("an – Agent nicht verbunden", "on – agent not connected"));
                _unattendedMessage.Show(T("Der Server sieht den Agent im Moment nicht. Ist dieser PC aus oder offline? Läuft der Dienst „Matgate Agent“?", "The server does not see the agent right now. Is this PC off or offline? Is the “Matgate Agent” service running?"), InfoSeverity.Warning);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task LoadGroupsAsync()
    {
        var account = Server;
        var choices = new List<GroupItem> { new(null, T("Nur meinem Konto", "Only my account")) };
        if (account is { IsSignedIn: true } && UnattendedAccess.IsAvailableHere && UnattendedAccess.Current is null)
        {
            try
            {
                choices.AddRange((await UnattendedAccess.GroupsAsync(account.Id)).Select(group => new GroupItem(group.Id, F("Der Gruppe „{0}“", "The group “{0}”", group.Name), group.Name)));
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
        _switchError = "";
        try
        {
            if (_share.IsChecked == true)
            {
                if ((Server ?? DeskServers.Default()) is not { } account)
                {
                    throw new BusinessException(T("Zuerst einen Server einrichten (Einstellungen › Server).", "Set up a server first (Settings › Server)."));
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
            // In the log too: the tile shows it in one short line, and a report of "it did not switch on" needs the whole sentence.
            Log.Warning($"Share this PC could not be switched on: {exception.Message}");
            _switchError = exception.Message;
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
                    throw new BusinessException(T("Zuerst einen Server einrichten (Einstellungen › Server).", "Set up a server first (Settings › Server)."));
                }

                var group = ChosenGroup;
                var who = group is null ? T("„", "“") + (account.DisplayName.NullIfEmpty() ?? account.UserName.NullIfEmpty() ?? T("dein Konto", "your account")) + T("“", "”") : F("die Mitglieder der Gruppe „{0}“", "the members of the group “{0}”", (_group.SelectedItem as GroupItem)?.GroupName);
                var agreed = await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Unbeaufsichtigten Zugriff einrichten?", "Set up unattended access?"),
                    F("Dieser PC ist danach über „{0}“ jederzeit erreichbar, auch ohne dass jemand davor sitzt – für {1} und für die Administratoren dieses Servers (sie dürfen dort jede Verbindung benutzen). Diese App richtet dafür den MatGate-Agent als Dienst ein und fragt dazu nach Administratorrechten. Der Agent zeigt nur den Bildschirm und nimmt keine Programme vom Server an. Mit dem Schalter lässt es sich wieder ausschalten.",
                        "This PC can then be reached through “{0}” at any time, even without anybody sitting in front of it – for {1} and for the administrators of this server (they may use every connection there). For this the app sets up the MatGate agent as a service and asks for administrator rights. The agent only shows the screen and takes no programs from the server. The switch turns it off again.",
                        account.Name, who),
                    T("Einrichten", "Set up"));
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
                    var replace = await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Bestehende Fernwartung ersetzen?", "Replace existing remote support?"),
                        F("Auf diesem PC ist schon {0} eingerichtet (MatGate-Agent). Wenn Sie fortfahren, wird sie durch den unbeaufsichtigten Zugriff über „{1}“ ersetzt. Die bisherige Person kann dann nicht mehr auf diesen PC zugreifen; ihr Eintrag bleibt auf deren Server stehen, sie kann ihn dort entfernen.",
                            "{0} is already set up on this PC (MatGate agent). If you continue, it is replaced by unattended access through “{1}”. The previous person can then no longer access this PC; their entry stays on their server, they can remove it there.",
                            needed.Existing ?? T("eine andere Fernwartung", "Another remote support"), account.Name),
                        T("Ersetzen", "Replace"));
                    if (!replace)
                    {
                        _unattendedMessage.Show(T("Nichts geändert: die bestehende Fernwartung bleibt.", "Nothing changed: the existing remote support stays."), InfoSeverity.Info);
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

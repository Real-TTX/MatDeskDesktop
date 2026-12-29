using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Mat.Remote.Contracts.Desk;
using MatDesktop;
using Matgate.Agent.Desk;
using QuickDesk.Business;
using MatDesk.Core.Business;
using MatDesk.Core.Platform;
using MatDesk.Share;
using MatDesk.Look;

namespace QuickDesk.Windows;

/// <summary>
/// The one window of QuickDesk: whom the person is connected to (the server's ADDRESS large - the one thing nobody can choose freely - and what the server or the file name calls itself small under it), the ID and the session password to tell the
/// supporter, what is going on, and "Beenden". Without a server in the file name it connects to the master server (desk.matcloud.info) at once; "Andere Adresse" asks for "Adresse Ihres Supports" (not remembered).
/// It also asks the question before an access (<see cref="MatDesk.Share.AccessDialog"/>) and puts up the red bar while somebody watches
/// (<see cref="MatDesk.Share.SessionOverlay"/>). Closing the window ends QuickDesk entirely - the host is stopped, the bar is taken down, nothing stays behind.
/// </summary>
public sealed class QuickDeskWindow : MatWindow
{
    private readonly Func<QuickDeskName, QuickDeskAsks, IQuickDeskHost> _makeHost;
    private readonly Func<Uri, CancellationToken, Task<DeskInfo?>> _lookUp;
    private readonly SessionOverlay _overlay;
    /// <summary>The ID is THE thing of the window (owner, 11.12.2026: "Die eigene ID muss auch größer sein! Grundsätzlich."): as large as fits the window's width in one line.</summary>
    public const double IdFontSize = 50;

    private const double WindowWidth = 460;

    private readonly TextBlock _serverHost = new() { FontSize = 22, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2 };
    private readonly TextBlock _serverClaim = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2 };
    private readonly TextBlock _serverLabel = Ui.Colored(T("Sie sind verbunden mit", "You are connected to"), "Mat.TextMuted", MatTokens.Type.FsXs);
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Avalonia.Controls.Shapes.Ellipse _statusDot = new() { Width = 9, Height = 9, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _problem = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    private readonly SelectableTextBlock _id = new()
    {
        FontSize = IdFontSize,
        FontWeight = FontWeight.Bold,
        LetterSpacing = 1,
        FontFeatures = new FontFeatureCollection { FontFeature.Parse("tnum") },
        HorizontalAlignment = HorizontalAlignment.Center,
        TextAlignment = TextAlignment.Center,
    };
    private readonly SelectableTextBlock _password = new() { FontSize = 30, FontWeight = FontWeight.SemiBold, FontFamily = Ui.Mono, LetterSpacing = 3, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _copyId = Ui.IconButton("copy", T("ID kopieren", "Copy ID"));
    private readonly Button _copyPassword = Ui.IconButton("copy", T("Kennwort kopieren", "Copy password"));
    private readonly Button _newPassword = Ui.IconButton("refresh", T("Neues Kennwort", "New password"));
    private readonly TextBlock _invitedNote = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, FontSize = MatTokens.Type.FsSm, IsVisible = false };
    private readonly StackPanel _moreHints = new() { Spacing = 8, IsVisible = false };
    private readonly Button _moreButton = Ui.Button("chevron-down", T("Mehr dazu", "Learn more"), "MatButton.Link");
    private readonly TextBlock _platformHint = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
    private readonly Button _quit = Ui.Button("power", T("Beenden", "Quit"));
    private readonly Button _otherAddress = Ui.Button("edit", T("Andere Adresse", "Other address"));
    private readonly Button _revoke = Ui.Button("eye", T("Nur noch ansehen lassen", "Switch to view only"), MatDesk.Look.DeskLook.QuietButton);
    private readonly TextBlock _fixedNote = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly ToggleSwitch _shareClipboard = new() { OnContent = "", OffContent = "" };
    private readonly ToggleSwitch _shareFiles = new() { OnContent = "", OffContent = "" };
    private readonly ToggleSwitch _shareAudio = new() { OnContent = "", OffContent = "" };
    private readonly ToggleSwitch _shareUsb = new() { OnContent = "", OffContent = "" };
    private readonly Control _shareUsbRow;
    private readonly StackPanel _usbDevices = new() { Spacing = 6, IsVisible = false };
    private readonly StackPanel _notices = new() { Spacing = 4 };
    private readonly Control _sharePanel;
    private readonly List<string> _noticeLines = [];
    private bool _settingShare;
    private string? _viewerName;
    private QuickDeskState? _rendered;
    private readonly DispatcherTimer _countdown = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly TextBox _address = new() { Watermark = "support.example.com", MinWidth = 280 };
    private readonly Button _connect = Ui.Button("plug", T("Verbinden", "Connect"), "MatButton.Primary");
    private readonly TextBlock _addressError = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Control _connectionPanel;
    private readonly Control _addressPanel;
    private readonly Control _hint;
    private readonly Border _permanentCard;
    private readonly TextBlock _permanentTitle = new() { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _permanentText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Image _headLogo = new() { Source = Ui.Logo, Width = 30, Height = 30 };
    private readonly TextBlock _headName = new() { Text = "QuickDesk", FontSize = MatTokens.Type.FsXl, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _welcome = new() { Text = "", TextWrapping = TextWrapping.Wrap, FontSize = MatTokens.Type.FsMd, Margin = new Thickness(0, 12, 0, 0), IsVisible = false };
    private readonly TextBlock _brandNote = new() { Text = "", TextWrapping = TextWrapping.Wrap, FontSize = MatTokens.Type.FsSm };
    private readonly WrapPanel _contacts = new() { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
    private readonly Border _brandCard;
    private readonly TextBlock _poweredBy = new() { Text = PoweredByText, FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0), IsVisible = false };
    private QuickDeskBrandData? _brand;
    private bool _addressChanged;
    private IQuickDeskHost? _host;
    private QuickDeskPhase _shown = QuickDeskPhase.NeedAddress;
    private bool _ended;
    private bool _typed;
    private bool _onMaster;
    private CancellationTokenSource? _checking;

    /// <param name="target">what the file name said; null = ask for the address</param>
    /// <param name="makeHost">makes the host for a server (tests give a fake)</param>
    /// <param name="lookUp">asks a typed address what it is (<c>/app/api/desk/info</c>); tests give a fake</param>
    /// <param name="master">where to connect at once when the file name names no server (the program gives <see cref="QuickDeskName.MasterUrl"/>, tests a fake); null = ask for the address</param>
    public QuickDeskWindow(QuickDeskName? target, Func<QuickDeskName, QuickDeskAsks, IQuickDeskHost> makeHost, Func<Uri, CancellationToken, Task<DeskInfo?>>? lookUp = null, Uri? master = null)
    {
        _makeHost = makeHost;
        _lookUp = lookUp ?? ((server, token) => QuickDeskInfo.LookUpAsync(server, token));
        _overlay = new SessionOverlay(() => Screens.All, EndQuickDesk, share => _host?.SetShare(share.Clipboard, share.Files, share.Audio, share.Usb), revoke: () => _ = _host?.RevokeControlAsync(),
            detachUsb: id => _ = _host?.DetachUsbAsync(id));
        Title = "QuickDesk";
        Width = WindowWidth;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        this.Use(BackgroundProperty, "Mat.Bg");

        _serverClaim.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        _status.Use(TextBlock.ForegroundProperty, "Mat.Text");
        _problem.Use(TextBlock.ForegroundProperty, "Mat.WarningText");
        _id.Use(SelectableTextBlock.ForegroundProperty, "Mat.AccentText");
        _password.Use(SelectableTextBlock.ForegroundProperty, "Mat.Text");
        _addressError.Use(TextBlock.ForegroundProperty, "Mat.DangerText");
        AutomationProperties.SetName(_serverHost, T("Adresse Ihres Supports", "Your support’s address"));
        AutomationProperties.SetName(_id, T("Ihre ID", "Your ID"));
        AutomationProperties.SetName(_password, T("Kennwort", "Password"));
        AutomationProperties.SetName(_address, T("Adresse Ihres Supports", "Your support’s address"));

        _copyId.Click += async (_, _) =>
        {
            if (DeskApi.ParseId(_id.Text) is { } id)
            {
                await Ui.CopyTextAsync(this, DeskApi.FormatId(id));
            }
        };
        _copyPassword.Click += async (_, _) => await Ui.CopyTextAsync(this, _password.Text ?? "");
        _newPassword.Click += (_, _) => _host?.NewPassword();
        _quit.Click += (_, _) => EndQuickDesk();
        _countdown.Tick += (_, _) => Tick();
        _revoke.Click += async (_, _) =>
        {
            if (_host is not null)
            {
                await _host.RevokeControlAsync();
            }
        };
        ToolTip.SetTip(_revoke, T("Nimmt Maus und Tastatur zurück – Ihr Support sieht weiter zu, die Sitzung bleibt.", "Takes back the mouse and keyboard – your support keeps watching, the session stays."));
        _fixedNote.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        _otherAddress.Click += (_, _) => AskForAddressAgain();
        _connect.IsDefault = true;
        _connect.Click += (_, _) => ConnectToTypedAddress();
        _address.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                ConnectToTypedAddress();
            }
        };

        // Head: the logo and the name (a design's logo and shown name - step 16); under it whom QuickDesk is connected to (the address - nobody can choose it freely, no design changes it - with
        // what the server calls itself).
        var header = new DockPanel
        {
            Children =
            {
                Ui.Docked(new Border { Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center, Child = _headLogo }, Dock.Left),
                _headName,
            },
        };
        _headName.Use(TextBlock.ForegroundProperty, "Mat.Text");
        _welcome.Use(TextBlock.ForegroundProperty, "Mat.Text");
        _brandNote.Use(TextBlock.ForegroundProperty, "Mat.Text");
        _poweredBy.Use(TextBlock.ForegroundProperty, "Mat.TextFaint");
        AutomationProperties.SetName(_welcome, T("Begrüßung", "Welcome"));
        AutomationProperties.SetName(_brandNote, T("Hinweis Ihres Supports", "Note from your support"));
        _brandCard = Card(new StackPanel { Spacing = 10, Children = { _brandNote, _contacts } }, padding: 16);
        _brandCard.Margin = new Thickness(0, 12, 0, 0);
        _brandCard.IsVisible = false;
        var shield = new MatIcon { Icon = "shield", Size = 18, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 10, 0) }.Use(MatIcon.ForegroundProperty, "Mat.TextMuted");
        var server = new DockPanel
        {
            Margin = new Thickness(0, 16, 0, 0),
            Children = { Ui.Docked(shield, Dock.Left), new StackPanel { Spacing = 1, Children = { _serverLabel, _serverHost, _serverClaim } } },
        };

        _addressPanel = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(0, 18, 0, 0),
            Children =
            {
                Ui.Colored(T("Tragen Sie die Adresse ein, die Ihnen Ihr Support genannt hat (zum Beispiel support.firma.de). QuickDesk merkt sie sich nicht.", "Enter the address your support gave you (for example support.example.com). QuickDesk does not remember it."), "Mat.Text"),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _address, _connect } },
                _addressError,
            },
        };

        // The ID: large, in the accent, in the middle of the card; the copy button beside it does not move it off the centre (the same width on the left stays empty).
        var idLine = new Grid { ColumnDefinitions = new ColumnDefinitions("40,*,40"), Margin = new Thickness(0, 2, 0, 0) };
        idLine.Children.Add(_id);
        Grid.SetColumn(_id, 1);
        idLine.Children.Add(_copyId);
        Grid.SetColumn(_copyId, 2);
        var idRow = new StackPanel
        {
            Spacing = 0,
            Children =
            {
                Caps(T("Ihre ID", "Your ID")),
                idLine,
                _fixedNote,
            },
        };
        _fixedNote.TextAlignment = TextAlignment.Center;
        _fixedNote.Margin = new Thickness(0, 2, 0, 0);
        var passwordRow = new StackPanel
        {
            Spacing = 2,
            Margin = new Thickness(0, 16, 0, 0),
            Children =
            {
                Caps(T("Kennwort", "Password")),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, Children = { _password, new Border { Width = 6 }, _copyPassword, _newPassword } },
            },
        };
        AutomationProperties.SetName(_shareClipboard, T("Zwischenablage für Ihren Support", "Clipboard for your support"));
        AutomationProperties.SetName(_shareFiles, T("Dateien von Ihrem Support empfangen", "Receive files from your support"));
        AutomationProperties.SetName(_shareAudio, T("Ton für Ihren Support", "Sound for your support"));
        AutomationProperties.SetName(_shareUsb, UsbHostWords.SwitchTip);
        foreach (var toggle in new[] { _shareClipboard, _shareFiles, _shareAudio, _shareUsb })
        {
            toggle.IsCheckedChanged += (_, _) =>
            {
                if (!_settingShare)
                {
                    _host?.SetShare(_shareClipboard.IsChecked == true, _shareFiles.IsChecked == true, _shareAudio.IsChecked == true, _shareUsb.IsChecked == true);
                }
            };
        }

        // step 14 B: only where this program takes USB devices (Windows): each one is asked, "Trennen" here and in the red bar
        _shareUsbRow = ShareRow("plug", UsbHostWords.Switch, UsbHostWords.German ? "Jedes Gerät wird einzeln gefragt; Tastaturen und Mäuse nie." : "Each device is asked for; never keyboards or mice.", _shareUsb);
        _shareUsbRow.IsVisible = false;
        _sharePanel = Card(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = T("Das darf Ihr Support zusätzlich", "Your support may also"), FontWeight = FontWeight.SemiBold }.Use(TextBlock.ForegroundProperty, "Mat.Text"),
                ShareRow("clipboard", T("Zwischenablage", "Clipboard"), T("Kopierter Text und Bilder werden ausgetauscht.", "Copied text and pictures are exchanged."), _shareClipboard),
                ShareRow("download", T("Dateien empfangen", "Receive files"), T("Nur in Ihren Ordner Downloads.", "Only into your Downloads folder."), _shareFiles),
                ShareRow("bell", T("Ton", "Sound"), T("Ihr Support hört den Ton Ihres Computers.", "Your support hears your computer’s sound."), _shareAudio),
                _shareUsbRow,
                _usbDevices,
                _notices,
            },
        }, padding: 16);
        _sharePanel.Margin = new Thickness(0, 12, 0, 0);
        _permanentTitle.Use(TextBlock.ForegroundProperty, "Mat.Text");
        _permanentText.Use(TextBlock.ForegroundProperty, "Mat.Text");
        _permanentCard = Card(new StackPanel { Spacing = 6, Children = { _permanentTitle, _permanentText } });
        _permanentCard.Margin = new Thickness(0, 12, 0, 0);
        _permanentCard.IsVisible = false;
        AutomationProperties.SetName(_permanentCard, T("Dauerhafter Zugriff", "Permanent access"));
        // The short promise in one line; the whole explanation behind "Mehr dazu".
        _invitedNote.Use(TextBlock.ForegroundProperty, "Mat.Text");
        _platformHint.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        _moreHints.Children.Add(Ui.Colored(SafetyText, "Mat.TextMuted", 12.5));
        _moreHints.Children.Add(_platformHint);
        _moreButton.Padding = new Thickness(0);
        _moreButton.Click += (_, _) => ShowMoreHints(!_moreHints.IsVisible);
        var promise = new DockPanel
        {
            Children =
            {
                Ui.Docked(new MatIcon { Icon = "lock", Size = 15, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 8, 0) }.Use(MatIcon.ForegroundProperty, "Mat.TextMuted"), Dock.Left),
                Ui.Docked(new Border { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top, Child = _moreButton }, Dock.Right),
                Ui.Colored(PromiseText, "Mat.TextMuted", 12.5),
            },
        };
        _hint = new StackPanel { Spacing = 8, Margin = new Thickness(2, 14, 2, 0), Children = { promise, _moreHints } };

        // The card of the codes: the state with its dot, the ID large, the password, what the support may not yet do (revoke), a problem.
        // A DockPanel, not a horizontal StackPanel: a long state (an anonymous session with its time, a broken connection) wraps inside the card instead of running out of it.
        _statusDot.VerticalAlignment = VerticalAlignment.Top;
        _statusDot.Margin = new Thickness(0, 6, 8, 0);
        DockPanel.SetDock(_statusDot, Dock.Left);
        var state = new DockPanel { HorizontalAlignment = HorizontalAlignment.Center, LastChildFill = true, Children = { _statusDot, _status } };
        var codes = new Border
        {
            CornerRadius = new CornerRadius(DeskLook.CardRadius + 2),
            Padding = new Thickness(20, 18, 20, 22),
            Child = new StackPanel
            {
                Children =
                {
                    state,
                    _invitedNote,
                    _problem,
                    new Border { Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Child = _revoke },
                    new Border { Margin = new Thickness(0, 14, 0, 0), Child = idRow },
                    passwordRow,
                },
            },
        }.Use(Border.BackgroundProperty, "Mat.Surface").Elevate(Lift.Raised);
        _invitedNote.Margin = new Thickness(0, 6, 0, 0);
        _connectionPanel = new StackPanel { Margin = new Thickness(0, 16, 0, 0), Children = { new MacAccessCard("QuickDesk", MacAccess.Bundle(Environment.ProcessPath)) { Margin = new Thickness(0, 0, 0, 12) }, codes, _brandCard, _permanentCard, _sharePanel, _hint } };

        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 18, 0, 0), Children = { _quit, _otherAddress } };
        // In a scroll viewer, as high as the content but never higher than the screen (an RDP window of 812 px cut "Beenden" off).
        Content = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = new StackPanel { Margin = new Thickness(24, 20, 24, 22), Children = { header, _welcome, server, _addressPanel, _connectionPanel, footer, _poweredBy } },
        };
        Opened += (_, _) => MaxHeight = Math.Max(400, WorkArea().Height - 24);

        // While the installer runs (the person answers the question for administrator rights) the window stays: closing it would leave a setup nobody can see.
        Closing += (_, e) =>
        {
            if (!_ended && _host?.State.Permanent is { Step: DeskPermanentStep.Installing })
            {
                e.Cancel = true;
            }
        };
        Closed += (_, _) => Finish();
        Render(new QuickDeskState(QuickDeskPhase.NeedAddress, "", "", null, "", null, null, false));
        if (target is not null)
        {
            Connect(target);
        }
        else if (master is not null)
        {
            // No server in the file name: the master at once (no invitation, no name of a support); "Andere Adresse" lets the person type another one.
            _onMaster = true;
            Connect(QuickDeskName.Create(master, null, null));
        }
        else
        {
            Opened += (_, _) => _address.Focus();
        }
    }

    /// <summary>The overlay (tests).</summary>
    public SessionOverlay Overlay => _overlay;

    public IQuickDeskHost? Host => _host;

    public QuickDeskPhase Phase => _shown;

    /// <summary>The small line over the address ("Sie sind verbunden mit" / "Nicht verbunden mit"); empty while it is hidden.</summary>
    public string ServerLabelText => _serverLabel.IsVisible ? _serverLabel.Text ?? "" : "";

    /// <summary>The server's address, the large line.</summary>
    public string ServerHostText => _serverHost.Text ?? "";

    /// <summary>What the server or the file name calls itself, the small line under it (empty when it says nothing).</summary>
    public string ServerClaimText => _serverClaim.IsVisible ? _serverClaim.Text ?? "" : "";

    public Button OtherAddressButton => _otherAddress;

    public string StatusText => _status.Text ?? "";

    public string ProblemText => _problem.IsVisible ? _problem.Text ?? "" : "";

    public string IdText => _id.Text ?? "";

    public string PasswordText => _password.Text ?? "";

    public bool IsAddressPanelVisible => _addressPanel.IsVisible;

    public TextBox AddressBox => _address;

    public Button ConnectButton => _connect;

    public Button NewPasswordButton => _newPassword;

    public Button QuitButton => _quit;

    public TextBlock AddressError => _addressError;

    /// <summary>The question to the person at the screen: opens <see cref="AccessDialog"/> and waits for its answer. Called from the host's thread.</summary>
    public Task<bool> AskAsync(DeskRequest request) => Dispatcher.UIThread.InvokeAsync(async () =>
    {
        // step 16: the design's addition stands under the fixed sentence of the question (never instead of it)
        var dialog = new AccessDialog(request, _host?.State.ServerAddress ?? "", questionNote: _brand?.Brand.QuestionNote);
        Dialog = dialog;
        dialog.Show();
        var answer = await dialog.Answered;
        Dialog = null;
        return answer;
    });


    /// <summary>The question "Dauerhaften Zugriff erlauben?": opens <see cref="PermanentDialog"/> (always on top, default "Ablehnen") and waits for its answer. Called from the host's thread.</summary>
    public Task<bool> AskPermanentAsync(DeskPermanentRequest request) => Dispatcher.UIThread.InvokeAsync(async () =>
    {
        var dialog = new PermanentDialog(request, _host?.State.ServerAddress ?? "");
        PermanentQuestion = dialog;
        dialog.Show();
        var answer = await dialog.Answered;
        PermanentQuestion = null;
        return answer;
    });

    /// <summary>Step 14 B: the question before a USB device of the supporter is attached: opens <see cref="UsbDialog"/> (always on top, default "Ablehnen") and waits for its answer. Called from the host's thread.</summary>
    public Task<bool> AskUsbAsync(DeskUsbRequest request, CancellationToken cancelled) => Dispatcher.UIThread.InvokeAsync(async () =>
    {
        var dialog = new UsbDialog(request, "QuickDesk", cancelled);
        UsbQuestion = dialog;
        dialog.Show();
        var answer = await dialog.Answered;
        UsbQuestion = null;
        return answer;
    });

    /// <summary>The USB question on the screen now (tests answer it).</summary>
    public UsbDialog? UsbQuestion { get; private set; }

    /// <summary>The question about permanent access on the screen now (tests answer it).</summary>
    public PermanentDialog? PermanentQuestion { get; private set; }

    /// <summary>The card of the window that tells where permanent access is (tests): visible while the installer runs and after it.</summary>
    public Control PermanentCard => _permanentCard;

    public string PermanentTitle => _permanentTitle.Text ?? "";

    public string PermanentText => _permanentText.Text ?? "";

    /// <summary>The question on the screen now (tests answer it).</summary>
    public AccessDialog? Dialog { get; private set; }

    /// <summary>The one line under the codes: what always holds.</summary>
    public static string PromiseText => T("Sie werden vor jedem Zugriff gefragt. Schließen beendet alles.", "You are asked before every access. Closing ends everything.");

    /// <summary>The whole explanation behind "Mehr dazu".</summary>
    public static string SafetyText => T("Bevor jemand Ihren Bildschirm sieht, werden Sie immer gefragt – die Frage nennt, ob er nur ansehen oder auch steuern möchte. Wer nur ansieht, kann später fragen, ob er steuern darf; Sie entscheiden jedes Mal und können die Steuerung jederzeit zurücknehmen. Wenn Sie dieses Fenster schließen, ist alles beendet. QuickDesk installiert von sich aus nichts: nur wenn Ihr Support „Dauerhaften Zugriff“ anbietet und Sie in einem eigenen Fenster ausdrücklich zustimmen, wird ein Programm eingerichtet – sonst bleibt nichts zurück.",
        "Before anyone sees your screen, you are always asked – the question says whether they only want to view or also to control. Someone who only views can ask later whether they may control; you decide every time and can take control back at any time. When you close this window, everything ends. QuickDesk installs nothing by itself: a program is set up only when your support offers “Permanent access” and you explicitly agree in a window of its own – otherwise nothing is left behind.");

    /// <summary>"Mehr dazu" / "Weniger" (tests).</summary>
    public Button MoreButton => _moreButton;

    /// <summary>Whether the whole explanation is open (tests).</summary>
    public bool MoreHintsShown => _moreHints.IsVisible;

    private void ShowMoreHints(bool shown)
    {
        _moreHints.IsVisible = shown;
        if (_moreButton.Content is StackPanel { Children: [MatIcon icon, TextBlock text] })
        {
            icon.Icon = shown ? "chevron-up" : "chevron-down";
            text.Text = shown ? T("Weniger", "Less") : T("Mehr dazu", "Learn more");
        }

        Avalonia.Automation.AutomationProperties.SetName(_moreButton, shown ? T("Weniger", "Less") : T("Mehr dazu", "Learn more"));
    }

    /// <summary>A small heading in capitals over a code ("IHRE ID", "KENNWORT").</summary>
    private static TextBlock Caps(string text)
    {
        var block = Ui.Colored(text.ToUpperInvariant(), "Mat.TextMuted", 11.5, FontWeight.SemiBold, wrap: false);
        block.LetterSpacing = 1.2;
        block.HorizontalAlignment = HorizontalAlignment.Center;
        return block;
    }

    private static Control ShareRow(string icon, string title, string description, ToggleSwitch toggle)
    {
        var text = new StackPanel
        {
            Spacing = 1,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = title, FontWeight = FontWeight.Medium }.Use(TextBlock.ForegroundProperty, "Mat.Text"),
                new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, FontSize = 12 }.Use(TextBlock.ForegroundProperty, "Mat.TextMuted"),
            },
        };
        var symbol = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(8),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new MatIcon { Icon = icon, Size = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.AccentText"),
        }.Use(Border.BackgroundProperty, "Mat.AccentSoft");
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12 };
        grid.Children.Add(symbol);
        grid.Children.Add(text);
        Grid.SetColumn(text, 1);
        Grid.SetColumn(toggle, 2);
        toggle.VerticalAlignment = VerticalAlignment.Center;
        toggle.MinWidth = 0;
        grid.Children.Add(toggle);
        return grid;
    }

    private static Border Card(Control content, double padding = 20) =>
        DeskLook.Card(content, new Thickness(padding));

    private async void ConnectToTypedAddress()
    {
        _addressError.Text = "";
        if (QuickDeskInfo.FromTypedAddress(_address.Text) is not { } target)
        {
            _addressError.Text = T("Das ist keine gültige Adresse. Beispiel: support.firma.de", "That is not a valid address. Example: support.example.com");
            _address.Focus();
            return;
        }

        // A typed address may be a mistake (a typing error, a parked page): ask it what it is before the program waits for it for ever.
        _connect.IsEnabled = false;
        _address.IsEnabled = false;
        _addressError.Text = T("Prüfe die Adresse …", "Checking the address …");
        _checking?.Cancel();
        var checking = _checking = new CancellationTokenSource();
        DeskInfo? info = null;
        try
        {
            info = await _lookUp(target.Server, checking.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (!_ended && !checking.IsCancellationRequested)
            {
                _connect.IsEnabled = true;
                _address.IsEnabled = true;
            }
        }

        if (_ended || checking.IsCancellationRequested)
        {
            return;
        }

        if (info is null)
        {
            _addressError.Text = T("Unter dieser Adresse antwortet kein QuickDesk-Server. Prüfen Sie die Adresse und Ihre Internetverbindung.", "No QuickDesk server answers at this address. Check the address and your internet connection.");
            _address.Focus();
            return;
        }

        _addressError.Text = "";
        _typed = true;
        Connect(target);
    }

    /// <summary>"Andere Adresse": drops the host of a typed address and asks again.</summary>
    private void AskForAddressAgain()
    {
        var host = _host;
        _host = null;
        host?.Stop();
        Dialog?.Close();
        PermanentQuestion?.Close();
        _typed = false;
        _onMaster = false;
        // the design belongs to the code of the file name, not to an address the person types
        _addressChanged = true;
        ApplyBrand(null);
        Render(new QuickDeskState(QuickDeskPhase.NeedAddress, "", "", null, "", null, null, false));
        _address.Focus();
    }

    private void Connect(QuickDeskName target)
    {
        try
        {
            _host = _makeHost(target, new QuickDeskAsks(AskAsync, AskPermanentAsync, OperatingSystem.IsWindows() ? AskUsbAsync : null));
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or PlatformNotSupportedException or DllNotFoundException)
        {
            var address = QuickDeskInfo.AddressOf(target.Server);
            Render(new QuickDeskState(QuickDeskPhase.Failed, address, address, null, "", null, T("QuickDesk kann auf diesem Computer nicht starten: ", "QuickDesk can’t start on this computer: ") + exception.Message, false));
            return;
        }

        _host.Changed += () => Dispatcher.UIThread.Post(OnHostChanged);
        _host.Notice += notice => Dispatcher.UIThread.Post(() => OnNotice(notice));
        Render(_host.State with { Phase = QuickDeskPhase.Connecting });
        _host.Start();
    }

    private void OnHostChanged()
    {
        if (_host is null || _ended)
        {
            return;
        }

        Render(_host.State);
    }

    /// <summary>Shows a state: texts, which parts are there, and the bar while somebody watches.</summary>
    internal void Render(QuickDeskState state)
    {
        _shown = state.Phase;
        var needAddress = state.Phase == QuickDeskPhase.NeedAddress;
        _addressPanel.IsVisible = needAddress;
        _connectionPanel.IsVisible = !needAddress;
        _serverHost.Text = needAddress ? T("Wo ist Ihr Support?", "Where is your support?") : state.ServerAddress;
        _serverLabel.IsVisible = !needAddress;
        // refused or ended: not "verbunden" (the status under it says why)
        _serverLabel.Text = state.Phase is QuickDeskPhase.Failed or QuickDeskPhase.Stopped ? T("Nicht verbunden mit", "Not connected to") : T("Sie sind verbunden mit", "You are connected to");
        var claim = needAddress || state.ServerName.Length == 0 || state.ServerName.Equals(state.ServerAddress, StringComparison.OrdinalIgnoreCase) ? "" : F("nennt sich „{0}“", "calls itself “{0}”", state.ServerName);
        _serverClaim.Text = claim;
        _serverClaim.IsVisible = claim.Length > 0;
        // a typed address can be left while it does not work; the master (no address in the file name) also while it does: the person may have been told another address
        _otherAddress.IsVisible = (_typed && state.Phase is QuickDeskPhase.Connecting or QuickDeskPhase.Reconnecting or QuickDeskPhase.Failed)
            || (_onMaster && state.Phase is QuickDeskPhase.Connecting or QuickDeskPhase.Online or QuickDeskPhase.Reconnecting or QuickDeskPhase.Failed);

        var online = state.Phase is QuickDeskPhase.Online or QuickDeskPhase.Asking or QuickDeskPhase.Watching or QuickDeskPhase.Reconnecting && state.DeskId is not null;
        _id.Text = online && state.DeskId is { } id ? DeskApi.FormatId(id) : "––– ––– –––";
        _password.Text = online ? state.Password : "– – – – – –";
        _copyId.IsEnabled = _copyPassword.IsEnabled = _newPassword.IsEnabled = online && state.Phase != QuickDeskPhase.Reconnecting;
        _status.Text = state.Phase switch
        {
            // the master is nobody's support (no invitation, no name)
            QuickDeskPhase.Connecting => _onMaster ? T("Verbinde mit dem Server …", "Connecting to the server …") : T("Verbinde mit Ihrem Support …", "Connecting to your support …"),
            QuickDeskPhase.Online => T("Bereit. Nennen Sie Ihrem Support ID und Kennwort.", "Ready. Tell your support the ID and password."),
            QuickDeskPhase.Asking => AskingText(state),
            QuickDeskPhase.Watching => WatchingText(state),
            QuickDeskPhase.Reconnecting => T("Die Verbindung ist abgebrochen – QuickDesk verbindet neu. Die ID bleibt zwei Minuten gültig.", "The connection was lost – QuickDesk is reconnecting. The ID stays valid for two minutes."),
            QuickDeskPhase.Failed => T("Der Server nimmt dieses Programm nicht an.", "The server does not accept this program."),
            QuickDeskPhase.Stopped => T("Beendet.", "Ended."),
            _ => "",
        };
        _statusDot.Use(Avalonia.Controls.Shapes.Shape.FillProperty, DotColour(state.Phase));
        _status.TextAlignment = TextAlignment.Left;
        _id.Use(SelectableTextBlock.ForegroundProperty, online ? "Mat.AccentText" : "Mat.TextFaint");
        _fixedNote.Text = state.FixedIdBusy && online ? QuickDeskInfo.FixedIdBusyText : state.IdIsFixed && online ? F("Die ID dieses Computers: bei jedem Start dieselbe ({0} Tage ab der letzten Nutzung). Das Kennwort ist bei jedem Start neu.", "This computer’s ID: the same at every start ({0} days from the last use). The password is new at every start.", state.IdKeptDays ?? 90) : "";
        _fixedNote.IsVisible = _fixedNote.Text.Length > 0;
        _revoke.IsVisible = state.Phase == QuickDeskPhase.Watching && state.ViewerMode != DeskModes.View;
        _problem.Text = QuickDeskInfo.ProblemForWindow(state.Problem, _otherAddress.IsVisible) ?? "";
        _problem.IsVisible = !string.IsNullOrEmpty(state.Problem);
        _problem.Margin = new Thickness(0, 6, 0, 0);

        MacAccess.Watch(state.Phase is QuickDeskPhase.Online or QuickDeskPhase.Asking or QuickDeskPhase.Watching or QuickDeskPhase.Reconnecting);
        _sharePanel.IsVisible = state.Phase is QuickDeskPhase.Online or QuickDeskPhase.Asking or QuickDeskPhase.Watching or QuickDeskPhase.Reconnecting;
        _settingShare = true;
        _shareClipboard.IsChecked = state.Share.Clipboard;
        _shareFiles.IsChecked = state.Share.Files;
        _shareAudio.IsChecked = state.Share.Audio;
        _shareUsb.IsChecked = state.Share.Usb;
        _settingShare = false;
        _shareUsbRow.IsVisible = state.UsbOffered;
        _overlay.UsbOffered = state.UsbOffered;
        _overlay.ShowShare(new ShareSwitches(state.Share.Clipboard, state.Share.Files, state.Share.Audio, state.Share.Usb));
        ShowUsbDevices(state.UsbDevices);

        ShowHints(state);
        ShowPermanent(state);
        if (state.Phase == QuickDeskPhase.Watching)
        {
            _overlay.Show(state.ShownViewer, state.ViewerMode ?? DeskModes.Control, state.ControlRequested, state.ViewedMonitor, state.Anonymous, state.Until);
        }
        else
        {
            _overlay.Hide();
        }

        _rendered = state;
        if (state.Phase == QuickDeskPhase.Watching && state.Anonymous)
        {
            _countdown.Start();
        }
        else
        {
            _countdown.Stop();
        }

        if (state.Phase != QuickDeskPhase.Watching)
        {
            _viewerName = null;
        }
        else
        {
            _viewerName = state.ShownViewer;
        }
    }

    // What the support did with the clipboard, the sound or files: a line in the bar over the whole screen and in the list of the window (the last five).
    private void OnNotice(DeskNotice notice)
    {
        if (_ended)
        {
            return;
        }

        var line = QuickDeskNotices.Describe(notice, _viewerName);
        if (line.Length == 0)
        {
            return;
        }

        _overlay.ShowNotice(line);
        _noticeLines.Add($"{DateTime.Now:HH:mm}  {line}");
        if (_noticeLines.Count > 5)
        {
            _noticeLines.RemoveAt(0);
        }

        _notices.Children.Clear();
        foreach (var entry in _noticeLines)
        {
            _notices.Children.Add(new TextBlock { Text = entry, TextWrapping = TextWrapping.Wrap, FontSize = 12 }.Use(TextBlock.ForegroundProperty, "Mat.Text"));
        }
    }

    // Step 14 B: the USB devices of the support - one row each, "USB: SanDisk Stick von Anna Meier" with "Trennen" - in the window and in the red bar.
    private void ShowUsbDevices(IReadOnlyList<DeskUsbDevice> devices)
    {
        _overlay.ShowUsb(devices);
        var lines = devices.Select(UsbHostWords.Line).ToList();
        if (lines.SequenceEqual(UsbLines))
        {
            return;
        }

        UsbLines = lines;
        _usbDevices.Children.Clear();
        foreach (var device in devices)
        {
            var detach = Ui.Button("x", UsbHostWords.Detach);
            var id = device.Id;
            detach.Click += (_, _) => _ = _host?.DetachUsbAsync(id);
            AutomationProperties.SetName(detach, UsbHostWords.Detach + ": " + UsbHostWords.Line(device));
            _usbDevices.Children.Add(new DockPanel
            {
                Children =
                {
                    Ui.Docked(detach, Dock.Right),
                    new TextBlock { Text = UsbHostWords.Line(device), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.Medium }.Use(TextBlock.ForegroundProperty, "Mat.Text"),
                },
            });
        }

        _usbDevices.IsVisible = devices.Count > 0;
    }

    /// <summary>Step 14 B: the rows of the USB devices of the support (tests).</summary>
    public IReadOnlyList<string> UsbLines { get; private set; } = [];

    /// <summary>The "Trennen" buttons of those rows (tests).</summary>
    public IReadOnlyList<Button> UsbDetachButtons => [.. _usbDevices.Children.OfType<DockPanel>().SelectMany(row => row.Children.OfType<Button>())];

    /// <summary>The switch "USB-Geräte" of the window and its row (tests).</summary>
    public ToggleSwitch UsbSwitch => _shareUsb;

    public Control UsbSwitchRow => _shareUsbRow;

    /// <summary>The lines of what the support did, newest last (tests).</summary>
    public IReadOnlyList<string> NoticeLines => _noticeLines;

    /// <summary>The three switches of the window (tests): clipboard, files, sound.</summary>
    public (ToggleSwitch Clipboard, ToggleSwitch Files, ToggleSwitch Audio) ShareSwitches => (_shareClipboard, _shareFiles, _shareAudio);

    /// <summary>What the window says while a question is on the screen: the first one of a session (watch or steer) or the request of a watcher to steer now.</summary>
    /// An anonymous viewer (step 13) is "Anonym" behind "ANONYME VERBINDUNG", never the name the server passed on.
    internal static string AskingText(QuickDeskState state)
    {
        var who = state.ShownViewer;
        var text = state.AskedKind == DeskRequestKind.ControlRequest
            ? F("{0} sieht Ihren Bildschirm und möchte jetzt steuern.", "{0} is viewing your screen and wants to control it now.", who)
            : state.AskedMode == DeskModes.View ? F("{0} möchte Ihren Bildschirm ansehen.", "{0} wants to view your screen.", who) : F("{0} möchte Ihren PC steuern.", "{0} wants to control your PC.", who);
        return state.Anonymous ? $"{AnonymousWords.Banner} – {text}" : text;
    }

    /// <summary>What the window says while somebody is let in; for an anonymous viewer (step 13) "ANONYME VERBINDUNG · noch 12:41 – Anonym steuert gerade Ihren PC." (counted down every second).</summary>
    internal static string WatchingText(QuickDeskState state)
    {
        var who = state.ShownViewer;
        var text = state.ViewerMode == DeskModes.View ? F("{0} sieht gerade Ihren Bildschirm.", "{0} is viewing your screen.", who) : F("{0} steuert gerade Ihren PC.", "{0} is controlling your PC.", who) + (state.ControlRequested ? T(" Steuerung angefragt.", " Control requested.") : "");
        return state.Anonymous ? $"{AnonymousWords.Headline(state.Until)} – {text}" : text;
    }

    /// <summary>The countdown of an anonymous session runs (tests).</summary>
    public bool IsCounting => _countdown.IsEnabled;

    /// <summary>The countdown's tick: the status line with the time that is left (tests call it - headless no timer runs). The bar has its own (<see cref="SessionOverlay.Tick"/>).</summary>
    public void Tick()
    {
        if (_rendered is { Phase: QuickDeskPhase.Watching, Anonymous: true } state)
        {
            _status.Text = WatchingText(state);
        }
    }

    /// <summary>The button "Nur noch ansehen lassen" of the window (tests); it shows while somebody steers.</summary>
    public Button RevokeButton => _revoke;

    /// <summary>The note under the ID: it stays this PC's (tests).</summary>
    public string FixedIdNote => _fixedNote.IsVisible ? _fixedNote.Text ?? "" : "";

    /// <summary>Under "Beenden" while a design is shown - the fixed line no design can take away (plan, step 16: "Bereitgestellt mit MatDesk").</summary>
    public static string PoweredByText => T("Bereitgestellt mit MatDesk", "Provided with MatDesk");

    /// <summary>The design shown now (step 16); null = the look of MatDesk.</summary>
    public QuickDeskBrandData? Brand => _brand;

    /// <summary>The name in the head: "QuickDesk", or the design's shown name (tests).</summary>
    public string HeadName => _headName.Text ?? "";

    /// <summary>The head shows the design's logo, not QuickDesk's (tests).</summary>
    public bool ShowsBrandLogo => !ReferenceEquals(_headLogo.Source, Ui.Logo);

    public string WelcomeText => _welcome.IsVisible ? _welcome.Text ?? "" : "";

    public string BrandNoteText => _brandCard.IsVisible && _brandNote.IsVisible ? _brandNote.Text ?? "" : "";

    /// <summary>The contact buttons of the design ("Anrufen", "E-Mail", "Website"), each with the address it opens (tests).</summary>
    public IReadOnlyList<Button> ContactButtons => _brandCard.IsVisible ? [.. _contacts.Children.OfType<Button>()] : [];

    public string PoweredBy => _poweredBy.IsVisible ? _poweredBy.Text ?? "" : "";

    /// <summary>
    /// Step 16: shows a design - or, with null, MatDesk's look again. The accent (one per mode, <see cref="BrandLook"/>), the head (logo + shown name instead of QuickDesk's), the window's title
    /// "&lt;Name&gt; – QuickDesk", the welcome, the customer note and the contact buttons; the question gets the design's addition under its fixed sentence. What stays as it is, whatever the design:
    /// the server's address ("Sie sind verbunden mit …"), "Bereitgestellt mit MatDesk", the question's fixed sentence with "Ablehnen" as the default, the red bar, "ANONYME VERBINDUNG" and the
    /// notices of files, clipboard and USB. Called on the UI thread, before the window is shown or whenever the design arrives.
    /// </summary>
    public void ApplyBrand(QuickDeskBrandData? data)
    {
        var brand = data?.Brand.Clean();
        _brand = brand is null ? null : data! with { Brand = brand };
        if (Application.Current is { } app)
        {
            BrandLook.Apply(app, brand?.Accent);
        }

        _headName.Text = brand?.Name ?? "QuickDesk";
        _headLogo.Source = LogoOf(_brand?.Logo) ?? Ui.Logo;
        _headLogo.Width = _headLogo.Height = ReferenceEquals(_headLogo.Source, Ui.Logo) ? 30 : 40;
        AutomationProperties.SetName(_headLogo, brand is null ? "QuickDesk" : "Logo " + brand.Name);
        Title = brand is null ? "QuickDesk" : $"{brand.Name} – QuickDesk";
        _welcome.Text = brand?.Welcome ?? "";
        _welcome.IsVisible = brand?.Welcome is not null;
        _brandNote.Text = brand?.Note ?? "";
        _brandNote.IsVisible = brand?.Note is not null;
        _contacts.Children.Clear();
        if (brand?.Contact is { } contact)
        {
            if (contact.Phone is { } phone)
            {
                _contacts.Children.Add(ContactButton("smartphone", T("Anrufen", "Call"), "tel:" + new string(phone.Where(character => char.IsAsciiDigit(character) || character == '+').ToArray()), phone));
            }

            if (contact.Email is { } email)
            {
                _contacts.Children.Add(ContactButton("mail", T("E-Mail", "Email"), "mailto:" + email, email));
            }

            if (contact.Web is { } web)
            {
                _contacts.Children.Add(ContactButton("globe", "Website", web, web));
            }
        }

        _contacts.IsVisible = _contacts.Children.Count > 0;
        _brandCard.IsVisible = _brandNote.IsVisible || _contacts.IsVisible;
        _poweredBy.IsVisible = brand is not null;
    }

    /// <summary>
    /// The design that is being loaded (<see cref="QuickDeskBrand.Begin"/>): applied at once when it is there, else when it arrives - unless the person went to another address meanwhile. A load that
    /// failed is no design.
    /// </summary>
    public void UseBrand(Task<QuickDeskBrandData?> loading)
    {
        if (loading.IsCompleted)
        {
            if (loading.IsCompletedSuccessfully && loading.Result is { } now)
            {
                ApplyBrand(now);
            }

            return;
        }

        loading.ContinueWith(done => Dispatcher.UIThread.Post(() =>
        {
            if (!_ended && !_addressChanged && !_typed && !_onMaster && done.IsCompletedSuccessfully && done.Result is { } later)
            {
                ApplyBrand(later);
            }
        }), TaskScheduler.Default);
    }

    private static Button ContactButton(string icon, string text, string address, string shown)
    {
        var button = Ui.Button(icon, text, DeskLook.QuietButton);
        ToolTip.SetTip(button, shown);
        AutomationProperties.SetName(button, $"{text}: {shown}");
        button.Tag = address;
        button.Click += (_, _) => Ui.OpenExternal(address);
        return button;
    }

    // The design's logo, checked again before it is decoded (size, PNG signature, dimensions); null when there is none or it cannot be read.
    private static Avalonia.Media.Imaging.Bitmap? LogoOf(byte[]? png)
    {
        if (png is null || !QuickDeskBrand.IsAcceptableLogo(png))
        {
            return null;
        }

        try
        {
            using var stream = new MemoryStream(png, writable: false);
            return new Avalonia.Media.Imaging.Bitmap(stream);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException or NotSupportedException)
        {
            return null;
        }
    }


    // "Dauerhafter Zugriff" (step 11 B): while the installer runs, after it, and when it failed - in words, with how to remove it again.
    private void ShowPermanent(QuickDeskState state)
    {
        var permanent = state.Permanent;
        _quit.IsEnabled = permanent?.Step != DeskPermanentStep.Installing;
        ToolTip.SetTip(_quit, permanent?.Step == DeskPermanentStep.Installing ? T("Die Einrichtung läuft – bitte erst die Rückfrage nach Administratorrechten beantworten.", "Setup is running – please answer the request for administrator rights first.") : null);
        var who = permanent?.Supporter is { Length: > 0 } name ? name : T("Ihr Support", "Your support");
        switch (permanent?.Step)
        {
            case DeskPermanentStep.Installing:
                _permanentTitle.Text = F("Dauerhafter Zugriff für {0} wird eingerichtet …", "Setting up permanent access for {0} …", who);
                _permanentText.Text = T("Beantworten Sie jetzt die Rückfrage nach Administratorrechten (Windows: „Möchten Sie zulassen, dass diese App Änderungen vornimmt?“, macOS: das Kennwortfenster). Wenn Sie sie abbrechen, wird nichts eingerichtet.", "Now answer the request for administrator rights (Windows: “Do you want to allow this app to make changes to your device?”, macOS: the password window). If you cancel it, nothing is set up.");
                break;
            case DeskPermanentStep.Done:
                _permanentTitle.Text = T("Dauerhafter Zugriff ist eingerichtet", "Permanent access is set up");
                _permanentText.Text = F("{0} kann diesen PC künftig ohne Nachfrage erreichen – auch wenn QuickDesk nicht läuft. Sie sehen jederzeit, wenn jemand zusieht (rote Leiste oben). ", "{0} can reach this PC without asking from now on – even when QuickDesk is not running. You always see when someone is watching (red bar at the top). ", who) + RemovalText(who, state.ServerName);
                break;
            case DeskPermanentStep.Failed:
                var message = permanent.Result?.Message is { Length: > 0 } said ? said : T("Die Einrichtung ist fehlgeschlagen.", "The setup failed.");
                _permanentTitle.Text = T("Dauerhafter Zugriff wurde nicht eingerichtet", "Permanent access was not set up");
                // the message is Mat.Agent's (German); one that says nothing was set up needs no second sentence
                _permanentText.Text = message + (message.Contains("nichts eingerichtet", StringComparison.Ordinal) ? "" : T(" Es ist nichts zurückgeblieben.", " Nothing was left behind."));
                break;
        }

        _permanentCard.IsVisible = permanent?.Step is DeskPermanentStep.Installing or DeskPermanentStep.Done or DeskPermanentStep.Failed;
    }

    /// <summary>How the customer takes it away again: the entry in the list of apps (Windows) or the file in the Programs folder (macOS).</summary>
    internal static string RemovalText(string supporter, string server) => OperatingSystem.IsMacOS()
        ? T("Entfernen: „Fernwartung entfernen (Matgate Agent)“ im Ordner Programme doppelklicken.", "To remove: double-click “Fernwartung entfernen (Matgate Agent)” in the Applications folder.")
        // the name in quotes is the agent's own entry in the list of apps (Matgate, German)
        : F("Entfernen: Einstellungen › Apps › „Matgate Agent – Fernwartung durch {0}“ deinstallieren.", "To remove: Settings › Apps › uninstall “Matgate Agent – Fernwartung durch {0}”.", supporter + (server.Length > 0 ? $" ({server})" : ""));

    private void ShowHints(QuickDeskState state)
    {
        _hint.IsVisible = state.Phase is not (QuickDeskPhase.NeedAddress or QuickDeskPhase.Failed or QuickDeskPhase.Stopped);
        _invitedNote.Text = InvitedText;
        _invitedNote.IsVisible = state.Invited && state.Phase is QuickDeskPhase.Online or QuickDeskPhase.Reconnecting;
        _platformHint.Text = OperatingSystem.IsMacOS()
            ? T("macOS zeigt Ihrem Support den Bildschirm erst, wenn Sie es in den Systemeinstellungen erlaubt haben.", "macOS shows your support the screen only after you allowed it in System Settings.")
            : T("Fenster, die mit Administratorrechten laufen (zum Beispiel die Windows-Abfrage „Benutzerkontensteuerung“), bleiben für Ihren Support schwarz.", "Windows that run with administrator rights (for example the Windows “User Account Control” prompt) stay black for your support.");
    }

    /// <summary>Under the state when the support sent this very file: nothing to tell.</summary>
    public static string InvitedText => T("Ihr Support sieht Sie bereits in seiner Liste – Sie müssen nichts nennen, er meldet sich bei Ihnen.", "Your support already sees you in their list – you don’t need to tell them anything, they will get in touch with you.");

    /// <summary>The colour of the dot beside the state: green ready, amber on the way, red while somebody watches or when it failed.</summary>
    internal static string DotColour(QuickDeskPhase phase) => phase switch
    {
        QuickDeskPhase.Online => "Mat.Success",
        QuickDeskPhase.Watching or QuickDeskPhase.Asking => "Mat.Danger",
        QuickDeskPhase.Failed or QuickDeskPhase.Stopped => "Mat.TextFaint",
        _ => "Mat.Warning",
    };

    /// <summary>"Beenden": the session ends with the program.</summary>
    public void EndQuickDesk() => Close();

    private void Finish()
    {
        if (_ended)
        {
            return;
        }

        _ended = true;
        _checking?.Cancel();
        _countdown.Stop();
        _overlay.Hide();
        Dialog?.Close();
        PermanentQuestion?.Close();
        MacAccess.Watch(false);
        _host?.Stop();
    }
}

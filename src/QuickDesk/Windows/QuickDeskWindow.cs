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
using ThixDesk.Core.Business;
using ThixDesk.Share;

namespace QuickDesk.Windows;

/// <summary>
/// The one window of QuickDesk: whom the person is connected to (the server's ADDRESS large - the one thing nobody can choose freely - and what the server or the file name calls itself small under it), the ID and the session password to tell the
/// supporter, what is going on, and "Beenden". Without a server in the file name it connects to the master server (desk.thixapps.de) at once; "Andere Adresse" asks for "Adresse Ihres Supports" (not remembered).
/// It also asks the question before an access (<see cref="ThixDesk.Share.AccessDialog"/>) and puts up the red frame and the bar while somebody watches
/// (<see cref="ThixDesk.Share.SessionOverlay"/>). Closing the window ends QuickDesk entirely - the host is stopped, the frame is taken down, nothing stays behind.
/// </summary>
public sealed class QuickDeskWindow : MatWindow
{
    private readonly Func<QuickDeskName, QuickDeskAsks, IQuickDeskHost> _makeHost;
    private readonly Func<Uri, CancellationToken, Task<DeskInfo?>> _lookUp;
    private readonly SessionOverlay _overlay;
    private readonly TextBlock _serverHost = new() { FontSize = 28, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2 };
    private readonly TextBlock _serverClaim = new() { TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2 };
    private readonly TextBlock _serverLabel = Ui.Colored("Sie sind verbunden mit", "Mat.TextMuted", 12.5);
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _problem = new() { TextWrapping = TextWrapping.Wrap };
    private readonly SelectableTextBlock _id = new() { FontSize = 34, FontWeight = FontWeight.SemiBold, FontFamily = Ui.Mono };
    private readonly SelectableTextBlock _password = new() { FontSize = 26, FontFamily = Ui.Mono };
    private readonly Button _copyId = Ui.Button("copy", "Kopieren");
    private readonly Button _copyPassword = Ui.Button("copy", "Kopieren");
    private readonly Button _newPassword = Ui.Button("refresh", "Neues Kennwort");
    private readonly Button _quit = Ui.Button("power", "Beenden");
    private readonly Button _otherAddress = Ui.Button("edit", "Andere Adresse");
    private readonly Button _revoke = Ui.Button("eye", "Nur noch ansehen lassen");
    private readonly TextBlock _fixedNote = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly ToggleSwitch _shareClipboard = new() { OnContent = "", OffContent = "" };
    private readonly ToggleSwitch _shareFiles = new() { OnContent = "", OffContent = "" };
    private readonly ToggleSwitch _shareAudio = new() { OnContent = "", OffContent = "" };
    private readonly StackPanel _notices = new() { Spacing = 4 };
    private readonly Control _sharePanel;
    private readonly List<string> _noticeLines = [];
    private bool _settingShare;
    private string? _viewerName;
    private readonly TextBox _address = new() { Watermark = "support.example.com", MinWidth = 280 };
    private readonly Button _connect = Ui.Button("plug", "Verbinden", "MatButton.Primary");
    private readonly TextBlock _addressError = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Control _connectionPanel;
    private readonly Control _addressPanel;
    private readonly Control _hint;
    private readonly Border _permanentCard;
    private readonly TextBlock _permanentTitle = new() { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _permanentText = new() { TextWrapping = TextWrapping.Wrap };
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
        _overlay = new SessionOverlay(() => Screens.All, EndQuickDesk, share => _host?.SetShare(share.Clipboard, share.Files, share.Audio), revoke: () => _ = _host?.RevokeControlAsync());
        Title = "QuickDesk";
        Width = 540;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        this.Use(BackgroundProperty, "Mat.Surface");

        _serverClaim.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        _status.Use(TextBlock.ForegroundProperty, "Mat.Text");
        _problem.Use(TextBlock.ForegroundProperty, "Mat.WarningText");
        _id.Use(SelectableTextBlock.ForegroundProperty, "Mat.AccentText");
        _password.Use(SelectableTextBlock.ForegroundProperty, "Mat.Text");
        _addressError.Use(TextBlock.ForegroundProperty, "Mat.DangerText");
        AutomationProperties.SetName(_serverHost, "Adresse Ihres Supports");
        AutomationProperties.SetName(_id, "Ihre ID");
        AutomationProperties.SetName(_password, "Kennwort");
        AutomationProperties.SetName(_address, "Adresse Ihres Supports");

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
        _revoke.Click += async (_, _) =>
        {
            if (_host is not null)
            {
                await _host.RevokeControlAsync();
            }
        };
        ToolTip.SetTip(_revoke, "Nimmt Maus und Tastatur zurück – Ihr Support sieht weiter zu, die Sitzung bleibt.");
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

        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Children =
            {
                new Image { Source = Ui.Logo, Width = 36, Height = 36 },
                new TextBlock { Text = "QuickDesk", FontSize = MatTokens.Type.FsXl, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center },
            },
        };
        var server = new StackPanel
        {
            Spacing = 2,
            Margin = new Thickness(0, 20, 0, 0),
            Children = { _serverLabel, _serverHost, _serverClaim },
        };

        _addressPanel = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(0, 18, 0, 0),
            Children =
            {
                Ui.Colored("Tragen Sie die Adresse ein, die Ihnen Ihr Support genannt hat (zum Beispiel support.firma.de). QuickDesk merkt sie sich nicht.", "Mat.Text"),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _address, _connect } },
                _addressError,
            },
        };

        var idRow = new StackPanel { Spacing = 2, Children = { Ui.Colored("Ihre ID", "Mat.TextMuted", 12.5), new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Children = { _id, new Border { VerticalAlignment = VerticalAlignment.Center, Child = _copyId } } }, _fixedNote } };
        var passwordRow = new StackPanel
        {
            Spacing = 2,
            Margin = new Thickness(0, 12, 0, 0),
            Children =
            {
                Ui.Colored("Kennwort", "Mat.TextMuted", 12.5),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Children = { _password, new Border { VerticalAlignment = VerticalAlignment.Center, Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _copyPassword, _newPassword } } } } },
            },
        };
        AutomationProperties.SetName(_shareClipboard, "Zwischenablage für Ihren Support");
        AutomationProperties.SetName(_shareFiles, "Dateien von Ihrem Support empfangen");
        AutomationProperties.SetName(_shareAudio, "Ton für Ihren Support");
        foreach (var toggle in new[] { _shareClipboard, _shareFiles, _shareAudio })
        {
            toggle.IsCheckedChanged += (_, _) =>
            {
                if (!_settingShare)
                {
                    _host?.SetShare(_shareClipboard.IsChecked == true, _shareFiles.IsChecked == true, _shareAudio.IsChecked == true);
                }
            };
        }

        _sharePanel = Card(new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = "Das darf Ihr Support zusätzlich", FontWeight = FontWeight.SemiBold }.Use(TextBlock.ForegroundProperty, "Mat.Text"),
                ShareRow("Zwischenablage", "Text und Bilder, die Sie oder Ihr Support kopieren, werden ausgetauscht.", _shareClipboard),
                ShareRow("Dateien empfangen", "Ihr Support kann Dateien schicken. Sie landen im Ordner Downloads – nirgendwo sonst.", _shareFiles),
                ShareRow("Ton", "Ihr Support hört den Ton Ihres Computers mit.", _shareAudio),
                _notices,
            },
        });
        _sharePanel.Margin = new Thickness(0, 12, 0, 0);
        _permanentTitle.Use(TextBlock.ForegroundProperty, "Mat.Text");
        _permanentText.Use(TextBlock.ForegroundProperty, "Mat.Text");
        _permanentCard = Card(new StackPanel { Spacing = 6, Children = { _permanentTitle, _permanentText } });
        _permanentCard.Margin = new Thickness(0, 12, 0, 0);
        _permanentCard.IsVisible = false;
        AutomationProperties.SetName(_permanentCard, "Dauerhafter Zugriff");
        _hint = new StackPanel { Spacing = 8, Margin = new Thickness(0, 16, 0, 0) };
        _connectionPanel = new StackPanel { Margin = new Thickness(0, 18, 0, 0), Children = { Card(new StackPanel { Children = { _status, _problem, new Border { Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Child = _revoke }, new Border { Margin = new Thickness(0, 14, 0, 0), Child = idRow }, passwordRow } }), _permanentCard, _sharePanel, _hint } };

        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 20, 0, 0), Children = { _quit, _otherAddress } };
        Content = new StackPanel { Margin = new Thickness(28, 24), Children = { header, server, _addressPanel, _connectionPanel, footer } };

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
        var dialog = new AccessDialog(request, _host?.State.ServerAddress ?? "");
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

    /// <summary>The question about permanent access on the screen now (tests answer it).</summary>
    public PermanentDialog? PermanentQuestion { get; private set; }

    /// <summary>The card of the window that tells where permanent access is (tests): visible while the installer runs and after it.</summary>
    public Control PermanentCard => _permanentCard;

    public string PermanentTitle => _permanentTitle.Text ?? "";

    public string PermanentText => _permanentText.Text ?? "";

    /// <summary>The question on the screen now (tests answer it).</summary>
    public AccessDialog? Dialog { get; private set; }

    private static Control ShareRow(string title, string description, ToggleSwitch toggle)
    {
        var text = new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new TextBlock { Text = title }.Use(TextBlock.ForegroundProperty, "Mat.Text"),
                new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, FontSize = 12 }.Use(TextBlock.ForegroundProperty, "Mat.TextMuted"),
            },
        };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        grid.Children.Add(text);
        Grid.SetColumn(toggle, 1);
        toggle.VerticalAlignment = VerticalAlignment.Top;
        grid.Children.Add(toggle);
        return grid;
    }

    private static Border Card(Control content) =>
        new Border { Child = content, Padding = new Thickness(20) }.Themed("MatCard");

    private async void ConnectToTypedAddress()
    {
        _addressError.Text = "";
        if (QuickDeskInfo.FromTypedAddress(_address.Text) is not { } target)
        {
            _addressError.Text = "Das ist keine gültige Adresse. Beispiel: support.firma.de";
            _address.Focus();
            return;
        }

        // A typed address may be a mistake (a typing error, a parked page): ask it what it is before the program waits for it for ever.
        _connect.IsEnabled = false;
        _address.IsEnabled = false;
        _addressError.Text = "Prüfe die Adresse …";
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
            _addressError.Text = "Unter dieser Adresse antwortet kein QuickDesk-Server. Prüfen Sie die Adresse und Ihre Internetverbindung.";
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
        Render(new QuickDeskState(QuickDeskPhase.NeedAddress, "", "", null, "", null, null, false));
        _address.Focus();
    }

    private void Connect(QuickDeskName target)
    {
        try
        {
            _host = _makeHost(target, new QuickDeskAsks(AskAsync, AskPermanentAsync));
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or PlatformNotSupportedException or DllNotFoundException)
        {
            var address = QuickDeskInfo.AddressOf(target.Server);
            Render(new QuickDeskState(QuickDeskPhase.Failed, address, address, null, "", null, "QuickDesk kann auf diesem Computer nicht starten: " + exception.Message, false));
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

    /// <summary>Shows a state: texts, which parts are there, and the frame and the bar while somebody watches.</summary>
    internal void Render(QuickDeskState state)
    {
        _shown = state.Phase;
        var needAddress = state.Phase == QuickDeskPhase.NeedAddress;
        _addressPanel.IsVisible = needAddress;
        _connectionPanel.IsVisible = !needAddress;
        _serverHost.Text = needAddress ? "Wo ist Ihr Support?" : state.ServerAddress;
        _serverLabel.IsVisible = !needAddress;
        // refused or ended: not "verbunden" (the status under it says why)
        _serverLabel.Text = state.Phase is QuickDeskPhase.Failed or QuickDeskPhase.Stopped ? "Nicht verbunden mit" : "Sie sind verbunden mit";
        var claim = needAddress || state.ServerName.Length == 0 || state.ServerName.Equals(state.ServerAddress, StringComparison.OrdinalIgnoreCase) ? "" : $"nennt sich „{state.ServerName}“";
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
            QuickDeskPhase.Connecting => _onMaster ? "Verbinde mit dem Server …" : "Verbinde mit Ihrem Support …",
            QuickDeskPhase.Online => "Bereit. Nennen Sie Ihrem Support die ID und das Kennwort.",
            QuickDeskPhase.Asking => AskingText(state),
            QuickDeskPhase.Watching => state.ViewerMode == DeskModes.View ? $"{state.Viewer} sieht gerade Ihren Bildschirm." : $"{state.Viewer} steuert gerade Ihren PC." + (state.ControlRequested ? " Steuerung angefragt." : ""),
            QuickDeskPhase.Reconnecting => "Die Verbindung ist abgebrochen – QuickDesk verbindet neu. Die ID bleibt zwei Minuten gültig.",
            QuickDeskPhase.Failed => "Der Server nimmt dieses Programm nicht an.",
            QuickDeskPhase.Stopped => "Beendet.",
            _ => "",
        };
        _fixedNote.Text = state.FixedIdBusy && online ? QuickDeskInfo.FixedIdBusyText : state.IdIsFixed && online ? $"Das ist die ID dieses Computers: bei jedem Start dieselbe, solange {state.IdKeptDays ?? 90} Tage nicht ohne Nutzung vergehen. Das Kennwort ist bei jedem Start neu." : "";
        _fixedNote.IsVisible = _fixedNote.Text.Length > 0;
        _revoke.IsVisible = state.Phase == QuickDeskPhase.Watching && state.ViewerMode != DeskModes.View;
        _problem.Text = QuickDeskInfo.ProblemForWindow(state.Problem, _otherAddress.IsVisible) ?? "";
        _problem.IsVisible = !string.IsNullOrEmpty(state.Problem);
        _problem.Margin = new Thickness(0, 6, 0, 0);

        _sharePanel.IsVisible = state.Phase is QuickDeskPhase.Online or QuickDeskPhase.Asking or QuickDeskPhase.Watching or QuickDeskPhase.Reconnecting;
        _settingShare = true;
        _shareClipboard.IsChecked = state.Share.Clipboard;
        _shareFiles.IsChecked = state.Share.Files;
        _shareAudio.IsChecked = state.Share.Audio;
        _settingShare = false;
        _overlay.ShowShare(new ShareSwitches(state.Share.Clipboard, state.Share.Files, state.Share.Audio));

        ShowHints(state);
        ShowPermanent(state);
        if (state.Phase == QuickDeskPhase.Watching)
        {
            _overlay.Show(state.Viewer ?? "Jemand", state.ViewerMode ?? DeskModes.Control, state.ControlRequested, state.ViewedMonitor);
        }
        else
        {
            _overlay.Hide();
        }

        if (state.Phase != QuickDeskPhase.Watching)
        {
            _viewerName = null;
        }
        else
        {
            _viewerName = state.Viewer;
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

    /// <summary>The lines of what the support did, newest last (tests).</summary>
    public IReadOnlyList<string> NoticeLines => _noticeLines;

    /// <summary>The three switches of the window (tests): clipboard, files, sound.</summary>
    public (ToggleSwitch Clipboard, ToggleSwitch Files, ToggleSwitch Audio) ShareSwitches => (_shareClipboard, _shareFiles, _shareAudio);

    /// <summary>What the window says while a question is on the screen: the first one of a session (watch or steer) or the request of a watcher to steer now.</summary>
    internal static string AskingText(QuickDeskState state) => state.AskedKind == DeskRequestKind.ControlRequest
        ? $"{state.Viewer} sieht Ihren Bildschirm und möchte jetzt steuern."
        : state.AskedMode == DeskModes.View ? $"{state.Viewer} möchte Ihren Bildschirm ansehen." : $"{state.Viewer} möchte Ihren PC steuern.";

    /// <summary>The button "Nur noch ansehen lassen" of the window (tests); it shows while somebody steers.</summary>
    public Button RevokeButton => _revoke;

    /// <summary>The note under the ID: it stays this PC's (tests).</summary>
    public string FixedIdNote => _fixedNote.IsVisible ? _fixedNote.Text ?? "" : "";


    // "Dauerhafter Zugriff" (step 11 B): while the installer runs, after it, and when it failed - in words, with how to remove it again.
    private void ShowPermanent(QuickDeskState state)
    {
        var permanent = state.Permanent;
        _quit.IsEnabled = permanent?.Step != DeskPermanentStep.Installing;
        ToolTip.SetTip(_quit, permanent?.Step == DeskPermanentStep.Installing ? "Die Einrichtung läuft – bitte erst die Rückfrage nach Administratorrechten beantworten." : null);
        var who = permanent?.Supporter is { Length: > 0 } name ? name : "Ihr Support";
        switch (permanent?.Step)
        {
            case DeskPermanentStep.Installing:
                _permanentTitle.Text = $"Dauerhafter Zugriff für {who} wird eingerichtet …";
                _permanentText.Text = "Beantworten Sie jetzt die Rückfrage nach Administratorrechten (Windows: „Möchten Sie zulassen, dass diese App Änderungen vornimmt?“, macOS: das Kennwortfenster). Wenn Sie sie abbrechen, wird nichts eingerichtet.";
                break;
            case DeskPermanentStep.Done:
                _permanentTitle.Text = "Dauerhafter Zugriff ist eingerichtet";
                _permanentText.Text = $"{who} kann diesen PC künftig ohne Nachfrage erreichen – auch wenn QuickDesk nicht läuft. Sie sehen jederzeit, wenn jemand zusieht (roter Rahmen). " + RemovalText(who, state.ServerName);
                break;
            case DeskPermanentStep.Failed:
                var message = permanent.Result?.Message is { Length: > 0 } said ? said : "Die Einrichtung ist fehlgeschlagen.";
                _permanentTitle.Text = "Dauerhafter Zugriff wurde nicht eingerichtet";
                _permanentText.Text = message + (message.Contains("nichts eingerichtet", StringComparison.Ordinal) ? "" : " Es ist nichts zurückgeblieben.");
                break;
        }

        _permanentCard.IsVisible = permanent?.Step is DeskPermanentStep.Installing or DeskPermanentStep.Done or DeskPermanentStep.Failed;
    }

    /// <summary>How the customer takes it away again: the entry in the list of apps (Windows) or the file in the Programs folder (macOS).</summary>
    internal static string RemovalText(string supporter, string server) => OperatingSystem.IsMacOS()
        ? "Entfernen: „Fernwartung entfernen (Matgate Agent)“ im Ordner Programme doppelklicken."
        : $"Entfernen: Einstellungen › Apps › „Matgate Agent – Fernwartung durch {supporter}{(server.Length > 0 ? $" ({server})" : "")}“ deinstallieren.";

    private void ShowHints(QuickDeskState state)
    {
        var hints = ((StackPanel)_hint).Children;
        hints.Clear();
        if (state.Phase is QuickDeskPhase.NeedAddress or QuickDeskPhase.Failed or QuickDeskPhase.Stopped)
        {
            return;
        }

        if (state.Invited)
        {
            hints.Add(Ui.Colored("Ihr Support hat Ihnen diese Datei geschickt und sieht Sie bereits in seiner Liste – Sie müssen nichts nennen, Ihr Support meldet sich bei Ihnen.", "Mat.Text"));
        }

        hints.Add(Ui.Colored("Bevor jemand Ihren Bildschirm sieht, werden Sie immer gefragt – die Frage nennt, ob er nur ansehen oder auch steuern möchte. Wer nur ansieht, kann später fragen, ob er steuern darf; Sie entscheiden jedes Mal und können die Steuerung jederzeit zurücknehmen. Wenn Sie dieses Fenster schließen, ist alles beendet. QuickDesk installiert von sich aus nichts: nur wenn Ihr Support „Dauerhaften Zugriff“ anbietet und Sie in einem eigenen Fenster ausdrücklich zustimmen, wird ein Programm eingerichtet – sonst bleibt nichts zurück.", "Mat.TextMuted", 12.5));
        hints.Add(Ui.Colored(
            OperatingSystem.IsMacOS()
                ? "Beim ersten Zugriff fragt macOS nach „Bildschirmaufnahme“ und „Bedienungshilfen“: Erlauben Sie beides unter Systemeinstellungen › Datenschutz & Sicherheit, sonst sieht Ihr Support nur einen leeren Bildschirm und kann nichts bedienen."
                : "Fenster, die mit Administratorrechten laufen (zum Beispiel die Windows-Abfrage „Benutzerkontensteuerung“), bleiben für Ihren Support schwarz.",
            "Mat.TextMuted",
            12.5));
    }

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
        _overlay.Hide();
        Dialog?.Close();
        PermanentQuestion?.Close();
        _host?.Stop();
    }
}

using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Matgate.Display;
using MatDesktop;
using Mat.Remote.Contracts.Desk;
using MatDesk.Controls;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;
using MatDesk.Dialogs;

namespace MatDesk.Sessions;

/// <summary>
/// The session with one other computer, as a tab right of the menu of the main window or in a <see cref="SessionWindow"/> of its own
/// (<see cref="SessionHub"/> puts it there and moves it between them; the session goes on). The connection is a <see cref="DeskScreen"/>
/// (Desk-API v1); this view is its <see cref="IScreenHost"/>: it draws the changed picture straight into a bitmap, shows the remote
/// pointer, and sends mouse, wheel and keys in the same messages as Matgate's page. Before the picture there is a conversation with the
/// other computer, shown as states: "Verbinde …", the password (a dialog), "Warte auf Bestätigung am anderen PC …", and - when the person
/// there says no - "Abgelehnt". A bar at the top: state, name, Strg+Alt+Entf, Vollbild, Abdocken / Andocken, Trennen / Neu verbinden, below
/// it the status bar (SessionView.Status); in full screen a bar at the top edge instead (SessionView.FullScreen).
/// </summary>
public sealed partial class SessionView : UserControl, IScreenHost
{
    private DeskTarget _target;
    private readonly Image _image = new() { Stretch = Stretch.Uniform, Focusable = true };
    private readonly Border _surface = new() { ClipToBounds = true, Focusable = true };
    private readonly TextBlock _state = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StatePill _pill = new();
    private readonly MatIcon _overlayIcon = new() { Size = 36, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _overlayTitle = new() { HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, FontSize = MatTokens.Type.FsXl, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _overlayText = new() { HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 };
    private readonly Border _overlay = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(28, 22), CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1), MaxWidth = 540 };
    private readonly Button _reconnect = Ui.Button("refresh", T("Neu verbinden", "Reconnect"), "MatButton.Primary");
    private readonly Button _secureAttention = Ui.Button("keyboard", T("Strg+Alt+Entf", "Ctrl+Alt+Del"));
    private readonly Button _fullScreen = Ui.Button("zoom-in", T("Vollbild", "Full screen"));
    private readonly Button _dock = new();
    private readonly Button _disconnect = Ui.Button("power", T("Trennen", "Disconnect"), Look.DeskLook.DangerButton);
    private readonly HashSet<PhysicalKey> _keysDown = [];
    private WriteableBitmap? _bitmap;
    private DeskScreen? _backend;
    private CancellationTokenSource? _run;
    private volatile bool _dirty;
    private int _drawPosted;
    private volatile int _wantedWidth;
    private volatile int _wantedHeight;
    private bool _isConnected;
    private bool _everConnected;
    private bool _started;
    private bool _isDocked;
    private Border _barHost = new();

    public SessionView(DeskTarget target)
    {
        _target = target;
        TakeWish();
        this.Use(BackgroundProperty, "Mat.Surface");

        _state.Text = F("{0} über „{1}“", "{0} via “{1}”", target.FormattedId, target.ServerName);
        _state.Themed("MatText.Muted");
        _reconnect.IsVisible = false;
        _reconnect.Click += (_, _) => Start();
        _secureAttention.Click += (_, _) =>
        {
            _backend?.SecureAttention();
            _surface.Focus();
        };
        _fullScreen.Click += (_, _) => ToggleFullScreen();
        _dock.Click += (_, _) => DockRequested?.Invoke(this, EventArgs.Empty);
        _disconnect.Click += (_, _) => Stop(T("Getrennt.", "Disconnected."));
        IsDocked = false;
        AutomationProperties.SetName(_surface, F("Bildschirm von {0}", "Screen of {0}", target.Title));

        // The bar above the session: state, the name of the other computer and the server it goes through; Strg+Alt+Entf, Vollbild,
        // Abdocken, Trennen. Below it the status bar (SessionView.Status).
        var (direction, badge, request, modeMessage) = BuildMode();
        var bar = new DockPanel { Margin = new Thickness(12, 7), LastChildFill = true };
        var tools = _tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { _reconnect, _controlInstead, request, BuildPermanent(), BuildText(), BuildShare(), BuildUsb(), BuildConnection(), BuildMonitors(), _secureAttention, _fullScreen, _dock, _disconnect } };
        bar.Children.Add(Ui.Docked(tools, Dock.Right));
        bar.Children.Add(Ui.Docked(new Border { Margin = new Thickness(0, 0, 12, 0), Child = _pill, VerticalAlignment = VerticalAlignment.Center }, Dock.Left));
        // The badge and the name of the other computer (it shrinks with an ellipsis when the window is narrow); the direction in words and the way it goes (the server) are in the tip, the status bar below and the tab.
        var left = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), ColumnSpacing = 10, VerticalAlignment = VerticalAlignment.Center, ClipToBounds = true };
        left.Children.Add(Ui.Cell(badge, 0, 0));
        // step 13: "Anonym · noch 12:41" beside the badge while a session without a sign-in runs
        left.Children.Add(Ui.Cell(_limitBadge, 0, 1));
        left.Children.Add(Ui.Cell(direction, 0, 2));
        bar.Children.Add(left);
        // the tools of the bar without lines: ghosts, "Trennen" in the soft tint of danger, the one main action (Neu verbinden, Stattdessen steuern) filled
        Look.DeskLook.QuietTools(bar);
        // where the bar is too narrow for every word, the tools show their icons only (the words are their tips) - the state, the mode and the name keep their room, "Trennen" its word
        // (again when tools come or go: the stack changes its size then)
        bar.SizeChanged += (_, e) => FitTools(e.NewSize.Width);
        tools.SizeChanged += (_, _) => FitTools(bar.Bounds.Width);

        _overlayTitle.Use(TextBlock.ForegroundProperty, "Mat.Text");
        _overlayText.Themed("MatText.Muted");
        _overlay.Use(Border.BackgroundProperty, "Mat.Surface");
        _overlay.Use(Border.BorderBrushProperty, "Mat.Border");
        _overlay.Child = new StackPanel { Spacing = 10, Children = { _overlayIcon, _overlayTitle, _overlayText } };
        _overlay.IsVisible = false;
        _surface.Background = Brushes.Black;
        _surface.Child = new Panel { Children = { _image, BuildPointer(), _perf, BuildPictureHint(), _overlay, _transferBar, BuildSelfHint(), BuildTextPanel(), BuildFullBar() } };

        var root = new DockPanel();
        _barHost = new Border { Child = bar, BorderThickness = new Thickness(0, 0, 0, 1), ZIndex = 1 }.Use(Border.BackgroundProperty, "Mat.Surface").Use(Border.BorderBrushProperty, "Mat.Border").Use(Border.BoxShadowProperty, Look.DeskLook.ShadowKey(Look.Lift.Card));
        root.Children.Add(Ui.Docked(_barHost, Dock.Top));
        root.Children.Add(Ui.Docked(modeMessage, Dock.Top));
        root.Children.Add(Ui.Docked(_permanentMessage, Dock.Top));
        root.Children.Add(Ui.Docked(_usbPause, Dock.Top));
        root.Children.Add(Ui.Docked(BuildStatusBar(), Dock.Bottom));
        root.Children.Add(_surface);
        Content = root;

        _surface.SizeChanged += (_, _) => RememberSize();
        _surface.PointerMoved += (_, e) =>
        {
            PointerNearTop(e);
            Pointer(e);
        };
        _surface.PointerPressed += (_, e) =>
        {
            _surface.Focus();
            Pointer(e);
            Button(e.GetCurrentPoint(_surface).Properties.PointerUpdateKind, true);
            e.Handled = true;
        };
        _surface.PointerReleased += (_, e) =>
        {
            Pointer(e);
            Button(e.GetCurrentPoint(_surface).Properties.PointerUpdateKind, false);
            e.Handled = true;
        };
        _surface.PointerWheelChanged += (_, e) =>
        {
            Pointer(e);
            Send(new JsonObject { ["t"] = "w", ["dy"] = (int)Math.Round(e.Delta.Y * 120), ["dx"] = (int)Math.Round(-e.Delta.X * 120) });
            e.Handled = true;
        };
        AddHandler(KeyDownEvent, (_, e) => Key(e, down: true), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) => Key(e, down: false), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _surface.LostFocus += (_, _) => ReleaseAll();
        _surface.GotFocus += (_, _) => _ = SyncClipboardAsync();
        DetachedFromVisualTree += (_, e) =>
        {
            SettingsService.Changed -= SettingsChanged;
            if (e.Root is Window window)
            {
                window.Activated -= WindowActivated;
            }
        };
        AttachedToVisualTree += (_, e) =>
        {
            SettingsService.Changed += SettingsChanged;
            if (e.Root is Window window)
            {
                window.Activated += WindowActivated;
            }

            ApplyOverlaySettings();

            // The first time it is shown the session starts; moving between a tab and a window only shows it elsewhere.
            RememberSize();
            if (!_started)
            {
                _started = true;
                Start();
            }
        };
    }

    /// <summary>"Vollbild" or its key: the host shows the session in full screen (a tab goes into a window of its own for it).</summary>
    public event EventHandler? FullScreenRequested;

    /// <summary>"Abdocken" (in a tab) or "Andocken" (in a window): the hub moves the session.</summary>
    public event EventHandler? DockRequested;

    /// <summary>The state changed (connecting, connected, ended): tabs and the title bar follow.</summary>
    public event EventHandler? StateChanged;

    public DeskTarget Target => _target;

    /// <summary>Shown as a tab of the main window (else in a window of its own): the button says "Abdocken" or "Andocken".</summary>
    public bool IsDocked
    {
        get => _isDocked;
        set
        {
            _isDocked = value;
            _dock.Content = new IconLabel { Icon = value ? "external" : "sidebar", Text = value ? T("Abdocken", "Undock") : T("Andocken", "Dock") };
            ToolTip.SetTip(_dock, value ? T("In einem eigenen Fenster zeigen", "Show in a window of its own") : T("Als Tab ins Hauptfenster", "Move to a tab of the main window"));
        }
    }

    /// <summary>The picture takes the mouse and every key.</summary>
    private bool IsScreen => true;

    /// <summary>The button "Abdocken" / "Andocken" (tests).</summary>
    public Button DockButton => _dock;

    public bool IsConnected => _isConnected;

    public string StateText => _pill.Text;

    /// <summary>The title and the text of what stands over the picture (tests): "Warte auf Bestätigung …", "Abgelehnt".</summary>
    public string OverlayText => _overlay.IsVisible ? $"{_overlayTitle.Text} {_overlayText.Text}".Trim() : "";

    /// <summary>The button "Neu verbinden" shows (tests).</summary>
    public bool CanReconnect => _reconnect.IsVisible;

    /// <summary>The engine has drawn a picture into the window (tests).</summary>
    public bool HasPicture => _bitmap is not null;

    /// <summary>The size of the picture in pixels (tests).</summary>
    public PixelSize PictureSize => _bitmap?.PixelSize ?? default;

    /// <summary>The way the session goes, in words (the tip of the name, the status).</summary>
    internal string RouteText() => F("Über „{0}“ – der Server reicht Bild, Maus und Tastatur zwischen den beiden PCs durch", "Via “{0}” – the server passes picture, mouse and keyboard between the two PCs", _target.ServerName);

    /// <summary>Asks (when the setting says so) before a connected session is closed; true: close it.</summary>
    public async Task<bool> ConfirmCloseAsync()
    {
        if (!_isConnected || !SettingsService.Get().ConfirmCloseSession)
        {
            return true;
        }

        return await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Sitzung trennen?", "Disconnect the session?"), F("Die Verbindung zu „{0}“ wird getrennt. Auf dem anderen PC läuft alles weiter.", "The connection to “{0}” will be closed. Everything keeps running on the other PC.", _target.Title), T("Trennen", "Disconnect"));
    }

    /// <summary>Ends the session for good (its tab or window closes).</summary>
    public void Shutdown() => Stop(null);

    /// <summary>Puts the keyboard into the session.</summary>
    public void FocusScreen() => _surface.Focus();

    // ================================================================= life cycle

    private void Start()
    {
        _run?.Cancel();
        _run = new CancellationTokenSource();
        var token = _run.Token;
        ShowState(T("Verbinde …", "Connecting…"), "refresh", Tone.Accent, T("Verbinde …", "Connecting…"), F("Verbinde mit {0} über „{1}“.", "Connecting to {0} via “{1}”.", _target.FormattedId, _target.ServerName), "refresh");
        _reconnect.IsVisible = false;
        _ = Task.Run(() => RunAsync(token), token);
    }

    private async Task RunAsync(CancellationToken token)
    {
        DeskScreen? backend = null;
        try
        {
            // H.264 when switched on and the decoder is there - fetched from Cisco's server the first time; tiles when that does not work.
            if (H264Codec.NeedsFetch)
            {
                Ui.Post(() => ShowState(T("Verbinde …", "Connecting…"), "refresh", Tone.Accent, T("Lade den H.264-Decoder …", "Loading the H.264 decoder…"), T("Beim ersten Mal lädt die App den Decoder (OpenH264) von Cisco. Das dauert einen Moment.", "The first time, the app downloads the decoder (OpenH264) from Cisco. This takes a moment."), "refresh"));
            }

            // step 14 A: the computer's settings may ask for the lossless tiles - then the decoder is not even fetched
            var decoder = _wish.Picture == DeskApi.PictureTiles ? null : await H264Codec.PrepareAsync(token);
            backend = DeskScreen.For(_target, _wantedWidth, _wantedHeight, this, new DeskScreenCallbacks
            {
                AskPassword = AskPasswordAsync,
                PhaseChanged = phase => Ui.Post(() => ShowPhase(phase)),
                PictureStarted = () => Ui.Post(HidePictureHint),
                CapabilitiesChanged = capabilities => Ui.Post(() => ApplyCapabilities(capabilities)),
                ModeChanged = change => Ui.Post(() => ApplyMode(change)),
                PermanentChanged = state => Ui.Post(() => ApplyPermanent(state)),
                TextReceived = text => Ui.Post(() => ShowText(text)),
                TextAnswered = answer => Ui.Post(() => SettleText(answer)),
                MonitorsChanged = state => Ui.Post(() => ShowMonitors(state)),
                SelfViewChanged = self => Ui.Post(() => ApplySelf(self)),
                PointerMoved = pointer => Ui.Post(() => MovePointer(pointer)),
                LimitChanged = until => Ui.Post(() => ApplyLimit(until)),
                UsbChanged = () => Ui.Post(UpdateUsb),
                UsbMessage = text => Ui.Post(() => ShowUsbMessage(text)),
            }, decoder, ScreenOptions());
            _backend = backend;
            _usbSession = new MatDesk.Core.Business.Usb.UsbSessionDevices(backend, _target);
            Ui.Post(StartLimit);
            await backend.ConnectAsync(token);
            // noted before the session counts as connected: whoever waits for that finds "zuletzt verbunden" written
            MyComputers.NoteConnected(_target.ServerId, _target.DeskId);
            _isConnected = true;
            _everConnected = true;
            backend.SoundEnabled(_soundOn);

            // The first picture is whatever the other computer showed when it opened: drawn at once, not only after the next change.
            RequestDraw();
            Ui.Post(() =>
            {
                ShowState(T("Verbunden", "Connected"), "check", Tone.Success, null);
                StartStatus();
                _surface.Focus();
                ApplyCapabilities(backend.Capabilities);
                ShowMonitors(backend.Monitors);
                ApplySelf(backend.SelfView);
                UpdateUsb();
                AwaitPicture(backend);
            });
            var reason = await backend.RunAsync(token);
            if (backend.EndReason == ScreenEnded.TimeLimit)
            {
                // step 13: the 15 minutes of an anonymous session are over - "Neu verbinden" asks for a new session (password and question again)
                Ui.Post(EndedByLimit);
            }
            else
            {
                Ui.Post(() => Ended(reason is { Length: > 0 } ? F("Die Sitzung wurde beendet: {0}", "The session was ended: {0}", reason) : T("Die Sitzung wurde beendet.", "The session was ended.")));
            }
        }
        catch (OperationCanceledException)
        {
            if (!token.IsCancellationRequested)
            {
                Ui.Post(() => Ended(T("Abgebrochen.", "Canceled.")));
            }
        }
        catch (DeskDeniedException exception)
        {
            Log.Info($"Desk session {_target.DeskId}: denied ({exception.Reason}).");
            Ui.Post(() => Denied(exception));
        }
        catch (Exception exception) when (exception is ScreenException or BusinessException or IOException or System.Net.Sockets.SocketException or InvalidOperationException)
        {
            Log.Warning($"Desk session {_target.DeskId}: {exception.GetType().Name}: {exception.Message}");
            Ui.Post(() => Ended(exception.Message));
        }
        catch (Exception exception)
        {
            // Whatever else goes wrong (a time-out, a bug): the session says so instead of staying on "Verbinde …" for ever.
            Log.Error($"Desk session {_target.DeskId}: {exception.GetType().Name}", exception);
            Ui.Post(() => Ended(F("Die Verbindung ist fehlgeschlagen: {0}", "The connection failed: {0}", exception.Message)));
        }
        finally
        {
            _isConnected = false;
            if (backend is not null)
            {
                try
                {
                    await backend.DisposeAsync();
                }
                catch (Exception exception) when (exception is IOException or ObjectDisposedException or InvalidOperationException)
                {
                    Log.Warning($"Desk session {_target.DeskId}: closing: {exception.Message}");
                }
            }

            if (ReferenceEquals(_backend, backend))
            {
                _backend = null;
            }

            // step 14 B: every device is detached with the session (the PC detaches them too); usbipd keeps its bindings (bound once per device, reached from this PC only)
            if (backend is not null)
            {
                _usbSession = null;
            }
        }
    }

    private async Task<string?> AskPasswordAsync(DeskPasswordPrompt prompt, CancellationToken cancellationToken) =>
        await Dispatcher.UIThread.InvokeAsync(() => PasswordDialog.AskAsync(Ui.WindowOf(this), _target.Title, prompt));

    private void Stop(string? message)
    {
        ReleaseAll();
        _run?.Cancel();
        _isConnected = false;
        if (message is null)
        {
            OfferRemember();
        }

        if (message is not null)
        {
            Ended(message);
        }
    }

    private void Ended(string message)
    {
        _isConnected = false;
        StopStatus();
        EndShare();
        ResetUsb();
        ResetMode();
        ResetPermanent();
        ResetScreens();
        ResetLimit();
        OfferRemember();
        ShowState(T("Getrennt", "Disconnected"), "x-circle", Tone.Muted, T("Getrennt", "Disconnected"), message, "x-circle");
        _reconnect.IsVisible = true;
    }

    /// <summary>Step 13: an anonymous session ran its 15 minutes - said so, and "Neu verbinden" (a new session: the password and the question at the other PC again).</summary>
    private void EndedByLimit()
    {
        Ended(DeskAnonymousWords.TimeLimitEnded);
        EndedByTimeLimit = true;
        ShowState(DeskAnonymousWords.TimeLimitTitle, "clock", Tone.Warning, DeskAnonymousWords.TimeLimitTitle, DeskAnonymousWords.TimeLimitEnded + T(" Mit „Neu verbinden“ beginnt eine neue – mit Kennwort und Nachfrage am anderen PC.", " “Reconnect” starts a new one – with the password and the question at the other PC again."), "clock");
        _reconnect.IsVisible = true;
    }

    /// <summary>The other computer (or the server) said no: "Abgelehnt" when the person there declined, else what went wrong.</summary>
    private void Denied(DeskDeniedException exception)
    {
        _isConnected = false;
        StopStatus();
        EndShare();
        ResetUsb();
        ResetMode();
        ResetScreens();
        ResetLimit();
        var (word, title) = exception.Reason switch
        {
            DeskDeniedReasons.ViewUnsupported => (T("Nur ansehen nicht möglich", "View only not possible"), T("„Nur ansehen“ geht hier nicht", "“View only” is not possible here")),
            DeskDeniedReasons.Declined => (T("Abgelehnt", "Declined"), T("Abgelehnt", "Declined")),
            DeskDeniedReasons.Password => (T("Kennwort falsch", "Wrong password"), T("Kennwort falsch", "Wrong password")),
            DeskDeniedReasons.Busy => (T("Besetzt", "Busy"), T("Der PC ist besetzt", "The PC is busy")),
            DeskDeniedReasons.Gone => (T("Nicht erreichbar", "Not reachable"), T("Der PC ist nicht mehr da", "The PC is no longer there")),
            DeskDeniedReasons.Timeout => (T("Keine Antwort", "No answer"), T("Niemand hat geantwortet", "Nobody answered")),
            _ => (T("Abgelehnt", "Declined"), T("Abgelehnt", "Declined")),
        };
        ShowState(word, "x-circle", Tone.Danger, title, exception.Message, "shield");
        _reconnect.IsVisible = true;
        if (exception.IsViewUnsupported)
        {
            // Said in words, and the way out is one click: the same computer, steering.
            _controlInstead.IsVisible = true;
            _reconnect.IsVisible = false;
        }
    }

    // The conversation with the other computer, step by step.
    private void ShowPhase(DeskPhase phase)
    {
        switch (phase)
        {
            case DeskPhase.Connecting:
                ShowState(T("Verbinde …", "Connecting…"), "refresh", Tone.Accent, T("Verbinde …", "Connecting…"), F("Verbinde mit {0} über „{1}“.", "Connecting to {0} via “{1}”.", _target.FormattedId, _target.ServerName), "refresh");
                break;
            case DeskPhase.Greeting:
                ShowState(T("Verbinde …", "Connecting…"), "refresh", Tone.Accent, T("Verbinde …", "Connecting…"), F("Der andere PC {0} wird gefragt.", "Asking the other PC {0}.", _target.FormattedId), "refresh");
                break;
            case DeskPhase.PasswordNeeded:
                ShowState(T("Kennwort", "Password"), "key", Tone.Accent, T("Kennwort nötig", "Password needed"), T("Das Kennwort steht auf dem Bildschirm des anderen PCs.", "The password is shown on the screen of the other PC."), "key");
                break;
            case DeskPhase.WaitingForConfirmation:
                ShowState(T("Warte auf Bestätigung", "Waiting for confirmation"), "clock", Tone.Warning, T("Warte auf Bestätigung am anderen PC …", "Waiting for confirmation at the other PC…"), IsViewOnly ? T("Die Person am anderen PC muss zulassen, dass Sie den Bildschirm ansehen. Das kann einen Moment dauern.", "The person at the other PC has to allow you to view the screen. This can take a moment.") : T("Die Person am anderen PC muss den Zugriff zulassen. Das kann einen Moment dauern.", "The person at the other PC has to allow the access. This can take a moment."), "clock");
                break;
            case DeskPhase.Opening:
                ShowState(T("Öffne Bild", "Opening picture"), "refresh", Tone.Accent, T("Zugelassen", "Allowed"), T("Das Bild wird geöffnet …", "Opening the picture…"), "check");
                break;
        }
    }

    private void ShowState(string word, string icon, Tone tone, string? title, string? text = null, string? overlayIcon = null)
    {
        _pill.Show(word, icon, tone);
        StateChanged?.Invoke(this, EventArgs.Empty);
        _overlay.IsVisible = title is not null;
        _overlayTitle.Text = title ?? "";
        _overlayText.Text = text ?? "";
        _overlayText.IsVisible = !string.IsNullOrEmpty(text);
        _overlayIcon.Icon = overlayIcon ?? icon;
        _overlayIcon.Use(MatIcon.ForegroundProperty, Tones.Strong(tone));
        _image.Opacity = title is null ? 1 : 0.35;

        // Strg+Alt+Entf and Vollbild only mean something while the picture runs (the bar has no room for more than the way back otherwise).
        _fullScreen.IsVisible = _share.IsVisible = _connection.IsVisible = title is null;
        UpdateModeButtons();
        UpdateMonitorBox();
        if (title is not null)
        {
            _usb.IsVisible = false;
            HidePictureHint();
        }
    }

    private void ToggleFullScreen()
    {
        FullScreenRequested?.Invoke(this, EventArgs.Empty);
        FocusScreen();
    }

    // ================================================================= picture

    private void RememberSize()
    {
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        _wantedWidth = Math.Max(640, (int)(_surface.Bounds.Width * scale)) & ~1;
        _wantedHeight = Math.Max(400, (int)(_surface.Bounds.Height * scale)) & ~1;
    }

    /// <summary>
    /// A part of the picture changed (any thread): one draw is posted to the UI thread at render priority; changes that arrive before it
    /// runs are drawn with it (no timer, no drawing while nothing changes).
    /// </summary>
    private void RequestDraw()
    {
        _dirty = true;
        if (Interlocked.Exchange(ref _drawPosted, 1) == 0)
        {
            Dispatcher.UIThread.Post(() =>
            {
                Interlocked.Exchange(ref _drawPosted, 0);
                DrawIfDirty();
            }, DispatcherPriority.Render);
        }
    }

    private void DrawIfDirty()
    {
        Draws++;
        if (!_dirty || _backend is not { } backend)
        {
            return;
        }

        _dirty = false;
        try
        {
            // No picture yet (the other computer is still opening): try again at the next tick - a quiet desktop sends no further change.
            if (!backend.WithFrame(CopyFrame))
            {
                Misses++;
                DispatcherTimer.RunOnce(RequestDraw, TimeSpan.FromMilliseconds(30));
            }
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IndexOutOfRangeException)
        {
            LastDrawError = $"{exception.GetType().Name}: {exception.Message}";
            Log.Warning($"Desk session {_target.DeskId}: the picture could not be drawn: {LastDrawError}");
        }
    }

    /// <summary>How often the picture was drawn (tests).</summary>
    public int Draws { get; private set; }

    /// <summary>How often a picture was wanted but the engine had none yet (tests).</summary>
    public int Misses { get; private set; }

    /// <summary>Why the last picture could not be drawn (tests, the log).</summary>
    public string? LastDrawError { get; private set; }

    /// <summary>Copies the connection's picture (BGRX, top-down) into the bitmap; a new size makes a new bitmap.</summary>
    private void CopyFrame(ReadOnlySpan<byte> bgrx, int stride, int width, int height)
    {
        if (_bitmap is null || _bitmap.PixelSize.Width != width || _bitmap.PixelSize.Height != height)
        {
            _bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, AlphaFormat.Opaque);
            _image.Source = _bitmap;
            PlacePointer();
        }

        using (var target = _bitmap.Lock())
        {
            var rowBytes = width * 4;
            for (var row = 0; row < height; row++)
            {
                var source = bgrx.Slice(row * stride, rowBytes);
                unsafe
                {
                    fixed (byte* from = source)
                    {
                        Buffer.MemoryCopy(from, (byte*)target.Address + (long)row * target.RowBytes, target.RowBytes, rowBytes);
                    }
                }
            }
        }

        _image.InvalidateVisual();
        Interlocked.Increment(ref _frames);
    }

    void IScreenHost.Dirty(int x, int y, int width, int height) => RequestDraw();

    void IScreenHost.Cursor(int hotX, int hotY, int width, int height, ReadOnlySpan<byte> rgba)
    {
        if (width <= 0 || height <= 0 || rgba.Length < width * height * 4)
        {
            return;
        }

        var pixels = rgba[..(width * height * 4)].ToArray();
        Ui.Post(() =>
        {
            try
            {
                var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Unpremul);
                using (var target = bitmap.Lock())
                {
                    for (var row = 0; row < height; row++)
                    {
                        Marshal.Copy(pixels, row * width * 4, target.Address + row * target.RowBytes, width * 4);
                    }
                }

                _surface.Cursor = new Cursor(bitmap, new PixelPoint(Math.Clamp(hotX, 0, width - 1), Math.Clamp(hotY, 0, height - 1)));
                RememberPointerShape(bitmap, Math.Clamp(hotX, 0, width - 1), Math.Clamp(hotY, 0, height - 1));
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            {
                _surface.Cursor = Avalonia.Input.Cursor.Default;
                ForgetPointerShape();
            }
        });
    }

    void IScreenHost.CursorHidden(bool hidden) =>
        Ui.Post(() => _surface.Cursor = hidden ? new Cursor(StandardCursorType.None) : Avalonia.Input.Cursor.Default);

    void IScreenHost.CursorDefault() =>
        Ui.Post(() =>
        {
            _surface.Cursor = Avalonia.Input.Cursor.Default;
            ForgetPointerShape();
        });

    void IScreenHost.Event(string op, JsonObject data, ReadOnlyMemory<byte> payload)
    {
        // What was copied on the other computer (SessionView.Share); nothing else needs an answer here.
        if (op == "screen.clip")
        {
            RemoteClipboard(data, payload);
        }
    }

    void IScreenHost.Status(string state, string? message)
    {
        if (message is { Length: > 0 })
        {
            Ui.Post(() => _state.Text = message);
        }
    }

    // The other computer never asks for a login (it is no RDP or VNC server): it asks for its session password, which is DeskScreen's.
    Task<ScreenCredentials?> IScreenHost.AskAsync(string[] need, string userName, string domain, bool failed, CancellationToken cancellationToken) =>
        Task.FromResult<ScreenCredentials?>(null);

    void IScreenHost.Audio(ReadOnlySpan<byte> pcm, int rate, int channels) => PlayAudio(pcm, rate, channels);

    (int Width, int Height) IScreenHost.WantedSize() => (0, 0);

    void IScreenHost.Log(string message) => Log.Info($"Desk session {_target.DeskId}: {message}");

    // ================================================================= input

    /// <summary>Mouse and keys as the engine takes them, straight to the session (tests type into the other computer with it).</summary>
    internal void SendInput(JsonObject message) => Send(message);

    private void Send(JsonObject message)
    {
        if (_isConnected && SendsInput)
        {
            _backend?.Input(EngineJson(message));
        }
    }

    /// <summary>
    /// A message as the other side reads it - the same as the page of Matgate sends: numbers as JSON numbers from a browser are (double), a
    /// flag (button down, extended key) is a JSON boolean (the agent reads <c>d</c> and <c>e</c> as booleans and fails on a number). A number
    /// put in from C# stays the type it was made of, and the engine's reader would take an int for 0 - so every whole number goes in as a double.
    /// </summary>
    internal static JsonObject EngineJson(JsonObject message)
    {
        foreach (var name in message.Select(property => property.Key).ToList())
        {
            if (message[name] is JsonValue value)
            {
                if (value.TryGetValue<int>(out var whole))
                {
                    message[name] = (double)whole;
                }
                else if (value.TryGetValue<long>(out var large))
                {
                    message[name] = (double)large;
                }
            }
        }

        return message;
    }

    /// <summary>The pointer in the picture's pixels (the picture is fitted into the window, centred).</summary>
    private void Pointer(PointerEventArgs e)
    {
        if (_bitmap is null)
        {
            return;
        }

        var point = e.GetPosition(_surface);
        var (width, height) = (_bitmap.PixelSize.Width, _bitmap.PixelSize.Height);
        var scale = Math.Min(_surface.Bounds.Width / width, _surface.Bounds.Height / height);
        var offsetX = (_surface.Bounds.Width - width * scale) / 2;
        var offsetY = (_surface.Bounds.Height - height * scale) / 2;
        var x = Math.Clamp((int)((point.X - offsetX) / scale), 0, width - 1);
        var y = Math.Clamp((int)((point.Y - offsetY) / scale), 0, height - 1);
        // The size of the picture the person saw: the point was computed for it (the host scales it to its monitor as it is when the move arrives).
        Send(new JsonObject { ["t"] = "m", ["x"] = x, ["y"] = y, [ScreenFrames.MoveWidth] = width, [ScreenFrames.MoveHeight] = height });
    }

    private void Button(PointerUpdateKind kind, bool down)
    {
        var button = kind switch
        {
            PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.LeftButtonReleased => 0,
            PointerUpdateKind.MiddleButtonPressed or PointerUpdateKind.MiddleButtonReleased => 1,
            PointerUpdateKind.RightButtonPressed or PointerUpdateKind.RightButtonReleased => 2,
            PointerUpdateKind.XButton1Pressed or PointerUpdateKind.XButton1Released => 3,
            PointerUpdateKind.XButton2Pressed or PointerUpdateKind.XButton2Released => 4,
            _ => -1,
        };
        if (button >= 0)
        {
            Send(new JsonObject { ["t"] = "b", ["b"] = button, ["d"] = down });
        }
    }

    private void Key(KeyEventArgs e, bool down)
    {
        if (!_isConnected || _textPanel.IsKeyboardFocusWithin || TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox)
        {
            return;
        }

        if (MonitorKey(e, down))
        {
            return;
        }

        // Ctrl+Alt+Enter (Windows) / Ctrl+Cmd+F (macOS): leave or enter full screen - the only key MatDesk keeps for itself.
        if (down && ((e.Key == Avalonia.Input.Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.KeyModifiers.HasFlag(KeyModifiers.Alt))
                     || (e.Key == Avalonia.Input.Key.F && e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.KeyModifiers.HasFlag(KeyModifiers.Meta))))
        {
            e.Handled = true;
            ToggleFullScreen();
            return;
        }

        var (scancode, extended) = KeyMap.ScancodeOf(e.PhysicalKey);
        var keysym = KeyMap.KeysymOf(e.PhysicalKey, e.KeySymbol);
        if (scancode == 0 && keysym == 0)
        {
            return;
        }

        if (down)
        {
            _keysDown.Add(e.PhysicalKey);
        }
        else
        {
            _keysDown.Remove(e.PhysicalKey);
        }

        e.Handled = true;
        Send(new JsonObject
        {
            ["t"] = "k",
            ["s"] = scancode,
            ["e"] = extended,
            ["d"] = down,
            ["ks"] = keysym,
            ["ag"] = down && e.PhysicalKey == PhysicalKey.AltRight,
        });
    }

    /// <summary>Nothing may stay pressed when the session loses the focus (Alt+Tab, a dialog, another tab).</summary>
    private void ReleaseAll()
    {
        _keysDown.Clear();
        Send(new JsonObject { ["t"] = "r" });
    }

    // ---- a narrow bar ----

    private StackPanel? _tools;
    private bool _toolsCompact;
    private double _toolsFullWidth;

    /// <summary>Whether the bar's tools show their icons only because the bar is narrow (tests).</summary>
    internal bool ToolsCompact => _toolsCompact;

    /// <summary>"Trennen" of the bar (tests).</summary>
    internal Button DisconnectButton => _disconnect;

    /// <summary>The bar above the session (tests).</summary>
    internal Border BarHost => _barHost;

    // The labels of the tools' IconLabels (all but "Trennen" and a filled main action): hidden where the words do not fit beside the state, the mode and the name (about 300 DIP).
    private void FitTools(double width)
    {
        if (_tools is null)
        {
            return;
        }

        if (!_toolsCompact)
        {
            // the width the tools want with every word: a horizontal stack measures its children without a limit (the bar cuts only the stack)
            var shown = _tools.Children.Where(child => child.IsVisible).ToList();
            _toolsFullWidth = shown.Sum(child => child.DesiredSize.Width) + Math.Max(0, shown.Count - 1) * _tools.Spacing;
        }

        if (width <= 0)
        {
            return;
        }

        var compact = _toolsFullWidth > width - 300;
        if (compact == _toolsCompact)
        {
            return;
        }

        _toolsCompact = compact;
        foreach (var button in Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(_tools).OfType<Button>())
        {
            // "Trennen" and a filled main action keep their words
            if (button == _disconnect || button.Classes.Contains(Look.DeskLook.OwnLook) || button.Content is not IconLabel label || label.Text.Length == 0)
            {
                continue;
            }

            label.IsTextVisible = !compact;
            if (ToolTip.GetTip(button) is null)
            {
                ToolTip.SetTip(button, label.Text);
            }
        }
    }
}

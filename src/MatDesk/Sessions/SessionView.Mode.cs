using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using Avalonia.Threading;
using Mat.Remote.Contracts.Desk;
using MatDesk.Controls;
using MatDesk.Core.Business;
using MatDesk.Core.Models;

namespace MatDesk.Sessions;

/// <summary>
/// The mode of a session (docs/matdesk-plan.md, step 10 B): "Steuern" (the default) or "Nur ansehen". The bar shows a badge ("Nur ansehen" / "Steuern"), and the words that give the direction ("Sie steuern MUELLER-PC" / "Sie sehen
/// MUELLER-PC") stand in the tab, the title of the window and the title bar - and while the session only watches there is "Steuerung anfordern": the person at the other computer is asked again, the answer comes in words (allowed, declined, no
/// answer in time, not possible) and the badge changes when control is given. The person there can take control back at any time; the session stays and the badge goes back to "Nur ansehen". In
/// "Nur ansehen" nothing reaches the other computer - the picture does not send the mouse or the keys, no clipboard, no file, no Strg+Alt+Entf: the viewer does not send them (this class) and
/// <see cref="DeskScreen"/> does not either; the other computer holds itself to it on its own, and so does the server.
/// </summary>
public sealed partial class SessionView
{
    private readonly StatePill _badge = new();
    private readonly StatePill _fullBadge = new();
    private readonly TextBlock _direction = new() { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _requestControl = Ui.Button("key", T("Steuerung anfordern", "Request control"));
    private readonly Button _fullRequestControl = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _controlInstead = Ui.Button("play", T("Stattdessen steuern", "Control instead"), "MatButton.Primary");
    private readonly InfoBar _modeMessage = new() { Margin = default, FadesAfter = MessageStays };
    private static readonly TimeSpan MessageStays = TimeSpan.FromSeconds(6);
    private readonly DispatcherTimer _requestGiveUp = new() { Interval = TimeSpan.FromSeconds(90) };
    private string _mode = DeskModes.Control;
    private bool _requesting;

    /// <summary>The mode of the session as it counts now: "view" or "control" (what was wanted until the other computer says).</summary>
    public string Mode => _mode;

    /// <summary>The session only watches.</summary>
    public bool IsViewOnly => _mode == DeskModes.View;

    /// <summary>"Sie steuern MUELLER-PC" or "Sie sehen MUELLER-PC": which way the session goes and what it does (tabs, window title, the bar).</summary>
    public string DirectionText => DeskModeWords.Outgoing(_mode, _target.Title);

    /// <summary>The badge in the bar: "Nur ansehen" or "Steuern" (tests).</summary>
    public string BadgeText => _badge.Text;

    /// <summary>The button "Steuerung anfordern" (tests); it shows only while the session watches and the picture runs.</summary>
    public Button RequestControlButton => _requestControl;

    /// <summary>The button of the full-screen bar that does the same (tests).</summary>
    internal Button FullRequestControlButton => _fullRequestControl;

    /// <summary>The line under the bar that says how a request went (tests).</summary>
    public InfoBar ModeMessage => _modeMessage;

    /// <summary>"Stattdessen steuern": offered when the other computer cannot be watched without steering (tests).</summary>
    public Button ControlInsteadButton => _controlInstead;

    /// <summary>
    /// Step 17: the other side can only be watched (QuickDesk on an iPhone or iPad) - the list said so (<see cref="DeskTarget.HostViewOnly"/>) or the server answered "Steuerung anfordern" with "unsupported":
    /// no "Steuerung anfordern" (<see cref="DeskHosts.CanRequestControl"/>).
    /// </summary>
    public bool HostViewOnly => _target.HostViewOnly || _backend?.HostViewOnly == true;

    /// <summary>The badge, the direction, the button for the request and the message - put into the bar and under it.</summary>
    private (Control Direction, Control Badge, Button Request, Control Message) BuildMode()
    {
        _mode = _target.WantsView ? DeskModes.View : DeskModes.Control;
        _direction.Use(TextBlock.ForegroundProperty, "Mat.Text");
        _requestControl.Click += (_, _) => RequestControl();
        ToolTip.SetTip(_requestControl, T("Fragt die Person am anderen PC, ob Sie jetzt steuern dürfen. Sie entscheidet jedes Mal.", "Asks the person at the other PC whether you may take control now. They decide every time."));
        AutomationProperties.SetName(_requestControl, T("Steuerung anfordern", "Request control"));
        _fullRequestControl.Content = new IconLabel { Icon = "key" };
        ToolTip.SetTip(_fullRequestControl, T("Steuerung anfordern", "Request control"));
        AutomationProperties.SetName(_fullRequestControl, T("Steuerung anfordern", "Request control"));
        _fullRequestControl.Click += (_, _) => RequestControl();
        _controlInstead.IsVisible = false;
        _controlInstead.Click += (_, _) => ControlInstead();
        _requestGiveUp.Tick += (_, _) =>
        {
            _requestGiveUp.Stop();
            if (_requesting)
            {
                // The host answers within a minute; this is for a connection that dropped the answer.
                EndRequest();
                _modeMessage.Show(T("Keine Antwort auf die Anfrage. Sie sehen weiter zu – Sie können es noch einmal versuchen.", "No answer to the request. You keep watching – you can try again."), InfoSeverity.Warning);
            }
        };
        _modeMessage.IsVisible = false;
        ShowMode();
        return (_direction, _badge, _requestControl, _modeMessage);
    }

    /// <summary>The other computer says (or changes) the mode (UI thread).</summary>
    private void ApplyMode(DeskModeChange change)
    {
        var before = _mode;
        _mode = change.Mode;
        if (DeskHosts.ShowsViewOnly(change))
        {
            // step 17: the server says this host can only be watched - kept for "Neu verbinden" too, so the request is not offered again
            _target = _target with { HostViewOnly = true };
            if (_backend is { } backend)
            {
                // and why there may be no picture yet
                AwaitPicture(backend);
            }
        }

        if (change.Reason != DeskModeReasons.Start)
        {
            EndRequest();
            if (DeskModeWords.Message(change, _target.Title) is { } message)
            {
                _modeMessage.Show(message, change.Reason switch
                {
                    DeskModeReasons.Granted => InfoSeverity.Success,
                    // "Dieses Gerät kann man nur ansehen." is what it is, not a failure
                    DeskModeReasons.Unsupported => InfoSeverity.Info,
                    _ => InfoSeverity.Warning,
                });
            }
        }
        else
        {
            _modeMessage.Hide();
        }

        if (before != _mode)
        {
            ReleaseAll();
        }

        ShowMode();
        ApplyCapabilities(_capabilities);
        PlacePointer();
    }

    /// <summary>The badge, the words of the direction, the buttons that only fit a mode.</summary>
    private void ShowMode()
    {
        var view = IsViewOnly;
        // In the bar the name stands next to the badge; the words of the direction are in the tab, the title of the window and the tip - where there is room.
        _direction.Text = _target.Title;
        ToolTip.SetTip(_direction, $"{DirectionText} – {RouteText()}");
        foreach (var badge in new[] { _badge, _fullBadge })
        {
            badge.Show(DeskModeWords.Badge(_mode), view ? "eye" : "keyboard", view ? Tone.Warning : Tone.Success);
            ToolTip.SetTip(badge, view && HostViewOnly
                ? DeskHosts.ViewOnlyTip
                : view
                ? T("Nur ansehen: Sie sehen den Bildschirm und hören den Ton. Maus, Tastatur, Zwischenablage und Dateien erreichen den anderen PC nicht.", "View only: you see the screen and hear the sound. Mouse, keyboard, clipboard and files do not reach the other PC.")
                : T("Steuern: Maus, Tastatur und – wenn erlaubt – Zwischenablage und Dateien gehen zum anderen PC.", "Control: mouse, keyboard and – where allowed – clipboard and files go to the other PC."));
        }

        UpdateModeButtons();
        ShowRequestState();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    // What only fits a mode: Strg+Alt+Entf steers, "Steuerung anfordern" asks to; both only while the picture runs (the states over the picture have their own buttons).
    private void UpdateModeButtons()
    {
        var running = _isConnected && !_overlay.IsVisible;
        var view = IsViewOnly;
        // step 17: a host that can only be watched is never asked
        _requestControl.IsVisible = _fullRequestControl.IsVisible = view && running && DeskHosts.CanRequestControl(HostViewOnly);
        // Sitting at the very PC (a self view, step 12): Strg+Alt+Entf would go to this PC - it waits for "Trotzdem steuern" like the mouse and the keys.
        _secureAttention.IsVisible = _fullSecureAttention.IsVisible = !view && running && !_selfView.Locked;
        _selfControl.IsVisible = !view;
        UpdatePermanentButton();
    }

    private void ShowRequestState()
    {
        _requestControl.Content = new IconLabel { Icon = _requesting ? "clock" : "key", Text = _requesting ? T("Warte auf Antwort …", "Waiting for an answer…") : T("Steuerung anfordern", "Request control"), IsTextVisible = !_wordsHidden };
        _requestControl.IsEnabled = _fullRequestControl.IsEnabled = !_requesting;
    }

    // "Steuerung anfordern": asks the other computer; the answer is a DeskModeChange (granted, declined, timeout, unsupported, notallowed).
    private void RequestControl()
    {
        if (_requesting || _backend is not { } backend || !backend.RequestControl())
        {
            return;
        }

        _requesting = true;
        _modeMessage.Show(F("{0} wird gefragt, ob Sie steuern dürfen. Sie sehen so lange weiter zu.", "Asking {0} whether you may take control. You keep watching meanwhile.", _target.Title), InfoSeverity.Info, stays: true);
        _requestGiveUp.Stop();
        _requestGiveUp.Start();
        ShowRequestState();
        FocusScreen();
    }

    private void EndRequest()
    {
        _requesting = false;
        _requestGiveUp.Stop();
        ShowRequestState();
    }

    // "Stattdessen steuern" after "Nur ansehen" was not possible: the same session again, steering.
    private void ControlInstead()
    {
        _target = _target with { Mode = DeskModes.Control };
        _controlInstead.IsVisible = false;
        _modeMessage.Hide();
        _mode = DeskModes.Control;
        ShowMode();
        Start();
    }

    /// <summary>What the badge of an ended or refused session shows again: nothing running, no request open.</summary>
    private void ResetMode()
    {
        EndRequest();
        UpdateModeButtons();
    }
}

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Mat.Remote.Contracts.Desk;
using MatDesk.Controls;
using MatDesk.Core.Business;

namespace MatDesk.Sessions;

/// <summary>
/// "Dauerhaften Zugriff anbieten" (docs/matdesk-plan.md, step 11 B): in a running session with a QuickDesk host - not with a device, which needs no offer - and only where the server lists
/// <c>quickdesk-unattended</c>, the supporter can offer that this PC is reachable without asking from now on. The button sends <c>desk.offerPermanent</c>; the customer decides in a dialog of QuickDesk
/// (default "Ablehnen"), nothing happens without their yes. The states of <c>desk.permanent</c> are told in words under the bar (<see cref="DeskPermanentWords"/>); while the offer is on its way the button
/// waits. When it is done the PC stands in "Meine Computer" (the page reloads its list).
/// </summary>
public sealed partial class SessionView
{
    private readonly Button _offerPermanent = Ui.Button("shield", DeskPermanentWords.Offer);
    private readonly InfoBar _permanentMessage = new() { Margin = default, FadesAfter = MessageStays };
    private bool _permanentOpen;
    private bool _permanentDone;

    /// <summary>The button "Dauerhaften Zugriff anbieten" (tests); it shows only in a running session with a QuickDesk host on a server that carries the feature.</summary>
    public Button OfferPermanentButton => _offerPermanent;

    /// <summary>The line under the bar that says where the offer is (tests).</summary>
    public InfoBar PermanentMessage => _permanentMessage;

    private Button BuildPermanent()
    {
        _offerPermanent.IsVisible = false;
        _permanentMessage.IsVisible = false;
        _offerPermanent.Click += (_, _) => OfferPermanentNow();
        ToolTip.SetTip(_offerPermanent, T("Fragt die Person am PC, ob dieser PC künftig ohne Nachfrage erreichbar sein darf – auch wenn QuickDesk nicht läuft. Ohne ihr Ja passiert nichts; sie entscheidet in einem eigenen Fenster.", "Asks the person at the PC whether this PC may be reached without asking from now on – even when QuickDesk is not running. Nothing happens without their yes; they decide in a window of their own."));
        AutomationProperties.SetName(_offerPermanent, DeskPermanentWords.Offer);
        return _offerPermanent;
    }

    /// <summary>The offer button shows while the picture runs, the host is not known to be a device and the server lists the feature.</summary>
    private void UpdatePermanentButton()
    {
        // step 17: not to a phone or a tablet, nor to a host that can only be watched (the agent of the unattended access runs on a PC only)
        var offered = !_permanentDone && _isConnected && !_overlay.IsVisible && _target.HostKind != "device" && !_target.Anonymous && DeskHosts.CanOfferPermanent(_target.HostDevice, HostViewOnly)
            && _backend?.ServerLists(DeskApi.FeatureQuickDeskUnattended) == true;
        _offerPermanent.IsVisible = offered;
        _offerPermanent.IsEnabled = !_permanentOpen;
        _offerPermanent.Content = new IconLabel { Icon = "shield", Text = _permanentOpen ? DeskPermanentWords.Waiting : DeskPermanentWords.Offer };
    }

    /// <summary>Makes the offer (the button does the same); false when it cannot be made now.</summary>
    public bool OfferPermanentNow()
    {
        if (_permanentOpen || !_offerPermanent.IsVisible || _backend is not { } backend || !backend.OfferPermanent())
        {
            return false;
        }

        _permanentOpen = true;
        _permanentMessage.Hide();
        UpdatePermanentButton();
        return true;
    }

    /// <summary>The server tells where the offer is (UI thread).</summary>
    private void ApplyPermanent(DeskPermanentState state)
    {
        _permanentOpen = DeskPermanentWords.IsOpen(state.State);
        if (state.State == DeskPermanentStates.Done)
        {
            // Set up for this session: a second offer would ask the customer again and the server would renew the device with a new agent token.
            _permanentDone = true;
        }

        var words = DeskPermanentWords.Of(state);
        if (words.Length > 0)
        {
            _permanentMessage.Show(words, state.State == DeskPermanentStates.Done ? InfoSeverity.Success : DeskPermanentWords.IsBad(state.State) ? InfoSeverity.Warning : InfoSeverity.Info, stays: _permanentOpen);
        }

        UpdatePermanentButton();
        if (state.State is DeskPermanentStates.Registered or DeskPermanentStates.Done)
        {
            MyComputers.NotifyChanged();
        }
    }

    /// <summary>The session that had run is over (ended, disconnected, closed): the start page may ask "Diesen Computer merken?" (once per session).</summary>
    private void OfferRemember()
    {
        if (!_everConnected)
        {
            return;
        }

        _everConnected = false;
        _ = RememberPrompt.SessionEndedAsync(_target.ServerId, _target.DeskId, _target.Name);
    }

    private void ResetPermanent()
    {
        _permanentOpen = false;
        _permanentDone = false;
        _offerPermanent.IsVisible = false;
    }
}

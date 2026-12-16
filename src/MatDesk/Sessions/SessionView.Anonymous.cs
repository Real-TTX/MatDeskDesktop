using Avalonia.Controls;
using Avalonia.Threading;
using Mat.Remote.Contracts.Desk;
using MatDesk.Controls;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;

namespace MatDesk.Sessions;

/// <summary>
/// Step 13 (docs/thixdesk-plan.md, "Anonym verbinden"): a session WITHOUT a sign-in (<see cref="Core.Models.DeskTarget.Anonymous"/>) shows a pill "Anonym · noch 12:41" in the warning tone in the bar
/// and in the full-screen bar, counted down every second to <c>desk.accepted { until }</c>; after 15 minutes the other side ends it (<c>screen.ended { reason: "time_limit" }</c>) and the end state says
/// so and offers "Neu verbinden" - a new session, with the password and the question again. "Dauerhaften Zugriff anbieten" is never offered in such a session.
/// </summary>
public sealed partial class SessionView
{
    private readonly StatePill _limitBadge = new() { IsVisible = false };
    private readonly StatePill _fullLimitBadge = new() { IsVisible = false };
    private readonly DispatcherTimer _limitTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTimeOffset? _until;
    private bool _limitWired;

    /// <summary>What the pill of an anonymous session says (tests): "Anonym · noch 12:41"; empty when there is none.</summary>
    public string LimitText => _limitBadge.IsVisible ? _limitBadge.Text : "";

    /// <summary>The pill of the full-screen bar says the same (tests).</summary>
    public string FullLimitText => _fullLimitBadge.IsVisible ? _fullLimitBadge.Text : "";

    /// <summary>The session ended because its 15 minutes were over (tests).</summary>
    public bool EndedByTimeLimit { get; private set; }

    /// <summary>The countdown's tick (tests call it - headless no timer runs): the pills say the time that is left.</summary>
    internal void TickLimit() => ShowLimit();

    /// <summary>"Neu verbinden" (tests).</summary>
    public Button ReconnectButton => _reconnect;

    /// <summary>The snapshots (<c>--snapshot</c>): a view that never connects - call before it is shown.</summary>
    internal void PrepareSnapshot() => _started = true;

    /// <summary>The snapshots: an anonymous session that runs, with the pill counting down to <paramref name="until"/> (no picture, nothing connected).</summary>
    internal void SnapshotAnonymous(DateTimeOffset until)
    {
        _isConnected = true;
        ShowState(T("Verbunden", "Connected"), "check", Tone.Success, null);
        ApplyMode(new DeskModeChange(DeskModes.Control, DeskModeReasons.Start));
        StartLimit();
        ApplyLimit(until);
        _limitTimer.Stop();
    }

    /// <summary>The snapshots: the end after the 15 minutes, with "Neu verbinden".</summary>
    internal void SnapshotTimeLimit() => EndedByLimit();

    // The pill as it stands at the start of a session: "Anonym" for an anonymous one (the time comes with the yes), nothing for any other.
    private void StartLimit()
    {
        if (!_limitWired)
        {
            _limitWired = true;
            _limitTimer.Tick += (_, _) => ShowLimit();
            ToolTip.SetTip(_limitBadge, DeskAnonymousWords.PillTip);
            ToolTip.SetTip(_fullLimitBadge, DeskAnonymousWords.PillTip);
        }

        EndedByTimeLimit = false;
        _until = null;
        _limitTimer.Stop();
        ShowLimit();
    }

    // desk.accepted { until }: from now on the pill counts down.
    private void ApplyLimit(DateTimeOffset until)
    {
        _until = until;
        _limitTimer.Start();
        ShowLimit();
    }

    private void ShowLimit()
    {
        var shown = _target.Anonymous && !EndedByTimeLimit && (_isConnected || _backend is not null);
        _limitBadge.IsVisible = _fullLimitBadge.IsVisible = shown;
        if (!shown)
        {
            _limitTimer.Stop();
            return;
        }

        var text = DeskAnonymousWords.Pill(_until, AppClock.UtcNow);
        _limitBadge.Show(text, "clock", Tone.Warning);
        _fullLimitBadge.Show(text, "clock", Tone.Warning);
    }

    // The session is over: no pill, no countdown.
    private void ResetLimit()
    {
        _until = null;
        _limitTimer.Stop();
        _limitBadge.IsVisible = _fullLimitBadge.IsVisible = false;
    }
}

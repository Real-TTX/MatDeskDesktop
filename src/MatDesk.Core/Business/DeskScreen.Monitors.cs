using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;

namespace MatDesk.Core.Business;

/// <summary>
/// What a session knows before it opens (docs/matdesk-plan.md, Desk-API "Bildschirm: Selbstansicht, Auflösung, Monitore", step 12): <see cref="SelfMark"/> = the random mark this session's window
/// carries in its title (the other computer looks for it among its windows - found, the viewer sits at that very PC); <see cref="ChosenMonitor"/> = the monitor the person chose for this
/// computer (remembered per computer, <see cref="DeskMonitorChoices"/>); <see cref="SelfSeen"/>/<see cref="SelfOverride"/>/<see cref="SelfAwayMonitor"/> = what the session before on this view
/// learnt about a self view (it stays so for the view: a new socket asks for the other monitor at once and keeps the lock or the "Trotzdem steuern").
/// Step 14 A, the settings of the computer: <see cref="Resolution"/> (<c>native</c> = null, <c>auto</c>, <c>WxH</c>: asked in the socket's address and said again with
/// <c>fitUser</c> after <c>screen.ready</c> - the person's choice, step 12), <see cref="Quality"/> (auto/high/balanced/low, <see cref="DeskConnectionChoices.HostQuality"/>) and
/// <see cref="Picture"/> (<c>tiles</c> keeps H.264 away; <c>h264</c> only where the server lists it and the decoder is there, as always).
/// </summary>
public sealed record DeskScreenOptions(string? SelfMark = null, int? ChosenMonitor = null, bool SelfSeen = false, bool SelfOverride = false, int? SelfAwayMonitor = null, string? Resolution = null, string? Quality = null, string? Picture = null)
{
    public static readonly DeskScreenOptions None = new();
}

/// <summary>A monitor of the other computer: <see cref="Index"/> 0 is its primary one; <see cref="Left"/>/<see cref="Top"/> place it on its desktop (negative: left of or above the primary).</summary>
public sealed record DeskMonitor(int Index, string Name, int Width, int Height, bool Primary, int Left, int Top)
{
    /// <summary>What the picker shows: "1: 1920×1080 · Hauptbildschirm".</summary>
    public string Label => $"{Index + 1}: {Width}×{Height}" + (Primary ? $" · {DeskScreenWords.Primary}" : "");
}

/// <summary>
/// The monitors of the other computer (by index, the primary first) and the one the picture shows (-1 while it is not known, <see cref="ScreenFrames.AllMonitors"/> while it shows all of
/// them side by side); <paramref name="AllOffered"/> = the other computer can show all in one picture.
/// </summary>
public sealed record DeskMonitorState(IReadOnlyList<DeskMonitor> Monitors, int Shown, bool AllOffered = false)
{
    public static readonly DeskMonitorState None = new([], -1);

    /// <summary>There is something to choose: two monitors or more.</summary>
    public bool Several => Monitors.Count > 1;

    /// <summary>The picture shows all monitors.</summary>
    public bool ShowsAll => Shown == ScreenFrames.AllMonitors;
}

/// <summary>
/// The viewer sits at the PC it shows (<c>screen.self</c>): <see cref="Seen"/> = it was found once in this view (it stays so), <see cref="Now"/> = it is found right now, <see cref="ViewerMonitor"/> =
/// the monitor this session's window is on (-1: not known), <see cref="Locked"/> = nothing of mouse and keys goes out (until "Trotzdem steuern": <see cref="Overridden"/>).
/// </summary>
public sealed record DeskSelfView(bool Seen, bool Now, int ViewerMonitor, bool Overridden)
{
    public static readonly DeskSelfView None = new(false, false, -1, false);

    public bool Locked => Seen && !Overridden;
}

/// <summary>The other computer's pointer: its hotspot in the picture's pixels, and whether it shows.</summary>
public readonly record struct DeskPointer(int X, int Y, bool Visible);

/// <summary>The words of step 12 (those of Matgate's browser viewer, which MatDesk shows as it is), German and English.</summary>
public static class DeskScreenWords
{
    public static string SelfView => T("Sie sehen gerade den PC, an dem Sie sitzen – das Bild zeigt sich selbst. Auflösung und Steuerung sind deshalb aus.",
        "You are looking at the PC you are sitting at – the picture shows itself. Resolution and control are therefore off.");
    public static string SelfControl => T("Trotzdem steuern", "Control anyway");
    public static string SelfControlTip => T("Maus und Tastatur gehen wieder an diesen PC – also an den, an dem Sie sitzen.", "Mouse and keyboard go to this PC again – the one you are sitting at.");
    public static string SelfControlled => T("Sie steuern den PC, an dem Sie sitzen.", "You are controlling the PC you are sitting at.");
    public static string Primary => T("Hauptbildschirm", "Main screen");
    public static string Monitor => T("Bildschirm", "Screen");
    public static string MonitorTip => T("Welcher Bildschirm des anderen PCs gezeigt wird", "Which screen of the other PC is shown");
    public static string AllMonitors => T("Alle Bildschirme", "All screens");
    public static string AllMonitorsShort => T("Alle", "All");
    public static string NextMonitor => T("Nächster Bildschirm", "Next screen");
    public static string NextMonitorTip => T("Nächster Bildschirm (Strg+Alt+Umschalt+→, zurück mit ←)", "Next screen (Ctrl+Alt+Shift+→, back with ←)");
    public static string SessionRdp => T("Remotedesktop-Sitzung", "Remote Desktop session");
}

public sealed partial class DeskScreen
{
    /// <summary>The resolution MatDesk asks for: always the other computer's own ("native"); the picture is scaled in the window. "auto" (the PC follows the window) is never asked for.</summary>
    public const string Resolution = "native";

    /// <summary>How long moves wait after this session asked for another monitor, at most (the host drops them meanwhile too, until its <c>screen.monitor</c>).</summary>
    internal static TimeSpan MonitorSwitchHold { get; set; } = TimeSpan.FromSeconds(3);

    private readonly object _monitorGate = new();
    private readonly string? _selfMark;
    private readonly int? _openMonitor;
    private int? _chosenMonitor;
    private int? _selfTarget;
    private bool _selfSeen;
    private bool _selfOverride;
    private bool _selfNow;
    private int _viewerMonitor = -1;
    private IReadOnlyList<DeskMonitor> _monitors = [];
    private int _shownMonitor = -1;
    private bool _allOffered;
    private long _moveHoldUntil;
    private string _sessionKind = "";
    private bool _resolutionSaid;

    /// <summary>A new random mark for a session's window title (<see cref="ScreenFrames.IsMark"/>: 6 to 40 letters, digits or "-").</summary>
    public static string NewSelfMark()
    {
        const string letters = "abcdefghijklmnopqrstuvwxyz0123456789";
        return "td" + new string(RandomNumberGenerator.GetItems<char>(letters, 12));
    }

    /// <summary>The mark this session's window carries in its title (null: none).</summary>
    public string? SelfMark => _selfMark;

    /// <summary>The other computer's monitors and the one shown.</summary>
    public DeskMonitorState Monitors
    {
        get
        {
            lock (_monitorGate)
            {
                return new DeskMonitorState(_monitors, _shownMonitor, _allOffered);
            }
        }
    }

    /// <summary>What is known about the viewer sitting at the PC it shows.</summary>
    public DeskSelfView SelfView
    {
        get
        {
            lock (_monitorGate)
            {
                return new DeskSelfView(_selfSeen, _selfNow, _viewerMonitor, _selfOverride);
            }
        }
    }

    /// <summary>The monitor shown instead of the viewer's own, not chosen by the person (asked for again with the next socket of the view, not remembered).</summary>
    public int? SelfAwayMonitor
    {
        get
        {
            lock (_monitorGate)
            {
                return _selfTarget;
            }
        }
    }

    /// <summary>The monitor the person chose for this computer (null: none - the primary, or another one than the viewer's own in a self view).</summary>
    public int? ChosenMonitor
    {
        get
        {
            lock (_monitorGate)
            {
                return _chosenMonitor;
            }
        }
    }

    /// <summary>The Windows session the picture is of, when the host says: "console" or "rdp" (<see cref="ScreenFrames.SessionKind"/>); "" otherwise.</summary>
    public string SessionKind
    {
        get
        {
            lock (_monitorGate)
            {
                return _sessionKind;
            }
        }
    }

    /// <summary>The viewer sits at this very PC and the person has not said "Trotzdem steuern": mouse, keys and Strg+Alt+Entf stay here (the picture would steer itself).</summary>
    public bool IsSelfLocked
    {
        get
        {
            lock (_monitorGate)
            {
                return _selfSeen && !_selfOverride;
            }
        }
    }

    /// <summary>"Trotzdem steuern": the person wants to steer the PC they sit at all the same.</summary>
    public void ControlAnyway()
    {
        lock (_monitorGate)
        {
            if (_selfOverride)
            {
                return;
            }

            _selfOverride = true;
        }

        RaiseSelf();
    }

    /// <summary>
    /// The person chose a monitor (the picker, "Nächster Bildschirm") or all of them (<see cref="ScreenFrames.AllMonitors"/>, where the other computer offers it): the other computer shows it (<c>screen.config { monitor }</c>), and it counts as their choice from now on. False: the picture does
    /// not run or there is no such monitor.
    /// </summary>
    public bool ChooseMonitor(int index)
    {
        bool request;
        lock (_monitorGate)
        {
            if (Phase != DeskPhase.Open || !HasMonitor(index))
            {
                return false;
            }

            _chosenMonitor = index;
            _selfTarget = null;
            request = index != _shownMonitor;
        }

        if (request)
        {
            RequestMonitor(index);
        }

        return true;
    }

    // There is such a monitor, or all of them can be shown at once. Under _monitorGate.
    private bool HasMonitor(int index) => index == ScreenFrames.AllMonitors ? _allOffered : _monitors.Any(monitor => monitor.Index == index);

    /// <summary>
    /// "Nächster Bildschirm" (<paramref name="step"/> 1) or the one before (-1), round the single monitors (from all of them to the first or the last); returns the monitor chosen, null when
    /// there is nothing to choose.
    /// </summary>
    public int? NextMonitor(int step = 1)
    {
        int next;
        lock (_monitorGate)
        {
            if (_monitors.Count < 2)
            {
                return null;
            }

            var at = _shownMonitor == ScreenFrames.AllMonitors ? (step > 0 ? -1 : 0) : Math.Max(0, _monitors.ToList().FindIndex(monitor => monitor.Index == _shownMonitor));
            next = _monitors[(((at + step) % _monitors.Count) + _monitors.Count) % _monitors.Count].Index;
        }

        return ChooseMonitor(next) ? next : null;
    }

    // screen.ready: the monitors and the one shown. The mark goes once more (not every server passes it on in the open), and the monitor wanted is asked for where the open did not get it.
    private void Ready(JsonObject data)
    {
        int shown;
        int? wanted;
        lock (_monitorGate)
        {
            TakeMonitors(data);
            shown = _shownMonitor = data["monitor"] is JsonValue ? Number(data, "monitor") : -1;
            wanted = null;
            if (_chosenMonitor is { } chosen && HasMonitor(chosen))
            {
                wanted = chosen;
            }
            else if (_chosenMonitor is null && _selfTarget is { } away && _monitors.Any(monitor => monitor.Index == away))
            {
                wanted = away;
            }
            else if (_chosenMonitor is null)
            {
                // An older host or server may have opened the first monitor a graphics card lists, not the primary one.
                wanted = _monitors.FirstOrDefault(monitor => monitor.Primary)?.Index;
            }
        }

        if (_selfMark is not null)
        {
            Post("screen.config", new JsonObject { [ScreenFrames.SelfMark] = _selfMark });
        }

        if (_resolution != Resolution && !_resolutionSaid)
        {
            // step 14 A: a resolution of the computer's settings is the person's choice (step 12: only on request) - said with fitUser, as the browser viewer does
            _resolutionSaid = true;
            Post("screen.config", new JsonObject { ["resolution"] = _resolution, ["fitWidth"] = _fitWidth, ["fitHeight"] = _fitHeight, [ScreenFrames.FitUser] = true });
        }

        if (!SelfAway(shown) && wanted is { } index && shown >= 0 && index != shown)
        {
            RequestMonitor(index);
        }

        RaiseMonitors();
    }

    // screen.monitor: the monitor shown now (another one, another size, the whole list where the host sends it); moves count again.
    private void MonitorShown(JsonObject data)
    {
        var shown = data["monitor"] is JsonValue ? Number(data, "monitor") : -1;
        lock (_monitorGate)
        {
            if (!TakeMonitors(data) && shown >= 0)
            {
                var width = Number(data, "monitorWidth") is > 0 and var w ? w : Number(data, "width");
                var height = Number(data, "monitorHeight") is > 0 and var h ? h : Number(data, "height");
                _monitors = [.. _monitors.Select(monitor => monitor.Index == shown ? monitor with { Width = width, Height = height } : monitor)];
            }

            if (shown is >= 0 or ScreenFrames.AllMonitors)
            {
                _shownMonitor = shown;
            }

            _moveHoldUntil = 0;
            if (Text(data, ScreenFrames.SessionKind) is { } kind)
            {
                _sessionKind = kind;
            }
        }

        if (data[ScreenFrames.SelfView] is JsonValue self && self.TryGetValue<bool>(out var seen) && seen)
        {
            Self(true, null, shown >= 0 ? shown : null);
        }
        else
        {
            SelfAway(shown);
        }

        RaiseMonitors();
    }

    // screen.monitors: a monitor came, went or changed its size or place.
    private void MonitorsListed(JsonObject data)
    {
        int shown;
        lock (_monitorGate)
        {
            TakeMonitors(data);
            if (data["monitor"] is JsonValue)
            {
                _shownMonitor = Number(data, "monitor");
            }

            shown = _shownMonitor;
        }

        SelfAway(shown);
        RaiseMonitors();
    }

    // screen.self: this session's window is (or is no longer) on the desktop the picture shows. Once seen it stays so for the session: no input until "Trotzdem steuern", and -
    // when the person chose no monitor - another monitor than the one with the window.
    private void Self(bool selfView, int? viewerMonitor, int? monitor)
    {
        var release = false;
        lock (_monitorGate)
        {
            if (viewerMonitor is { } where)
            {
                _viewerMonitor = where;
            }

            if (selfView)
            {
                release = !_selfSeen && !_selfOverride;
                _selfSeen = true;
            }

            _selfNow = selfView;
        }

        if (release && !IsViewOnly)
        {
            // What this side holds down is let go while it still can be said; then nothing more goes out.
            Post("screen.input", new JsonObject { ["t"] = "r" });
        }

        if (selfView && monitor is { } current)
        {
            SelfAway(current);
        }

        RaiseSelf();
    }

    // Not chosen by the person: another monitor than the one this session's window is on, where there is one. True when another one was asked for.
    private bool SelfAway(int current)
    {
        int target;
        lock (_monitorGate)
        {
            if (!_selfSeen || _chosenMonitor is not null || _viewerMonitor < 0 || _viewerMonitor != current || _monitors.Count < 2)
            {
                return false;
            }

            var others = _monitors.Where(monitor => monitor.Index != _viewerMonitor).ToList();
            if (others.Count == 0)
            {
                return false;
            }

            target = (others.FirstOrDefault(monitor => monitor.Primary) ?? others[0]).Index;
            _selfTarget = target;
        }

        RequestMonitor(target);
        return true;
    }

    private void RequestMonitor(int index)
    {
        lock (_monitorGate)
        {
            _moveHoldUntil = Environment.TickCount64 + (long)MonitorSwitchHold.TotalMilliseconds;
        }

        Post("screen.config", new JsonObject { ["monitor"] = index });
    }

    // A move says for which picture size it was computed (w/h; the view puts the size of the picture it showed): the other computer scales it to its monitor as it is when the move arrives. Between asking
    // for another monitor and the host's screen.monitor the move would land on the wrong one: it is dropped (as the host drops it).
    private bool MoveMayGo(JsonObject data)
    {
        if (Text(data, "t") != "m")
        {
            return true;
        }

        lock (_monitorGate)
        {
            if (_moveHoldUntil != 0 && Environment.TickCount64 < _moveHoldUntil)
            {
                return false;
            }
        }

        if (data[ScreenFrames.MoveWidth] is null || data[ScreenFrames.MoveHeight] is null)
        {
            int width;
            int height;
            lock (_frameGate)
            {
                (width, height) = (_width, _height);
            }

            if (width > 0 && height > 0)
            {
                data[ScreenFrames.MoveWidth] = (double)width;
                data[ScreenFrames.MoveHeight] = (double)height;
            }
        }

        return true;
    }

    private void Pointer(JsonObject data)
    {
        if (data["x"] is JsonValue && data["y"] is JsonValue)
        {
            var (x, y) = InPicture(Number(data, "x"), Number(data, "y"));
            _callbacks.PointerMoved?.Invoke(new DeskPointer(x, y, data["visible"] is not JsonValue visible || !visible.TryGetValue<bool>(out var shows) || shows));
        }
    }

    private void RaiseMonitors() => _callbacks.MonitorsChanged?.Invoke(Monitors);

    private void RaiseSelf() => _callbacks.SelfViewChanged?.Invoke(SelfView);

    // The list of a message and whether all of them can be shown at once ("allMonitors" beside the list); false: the message has no list. Under _monitorGate.
    private bool TakeMonitors(JsonObject data)
    {
        if (ParseMonitors(data["monitors"]) is not { } monitors)
        {
            return false;
        }

        _monitors = monitors;
        _allOffered = monitors.Count > 1 && data[ScreenFrames.AllMonitorsOffered] is JsonValue offered && offered.TryGetValue<bool>(out var can) && can;
        return true;
    }

    // The list as the host sends it (index, name, width, height, primary, left, top), by index - the primary first; null when the message has none.
    private static List<DeskMonitor>? ParseMonitors(JsonNode? node)
    {
        if (node is not JsonArray list)
        {
            return null;
        }

        var monitors = new List<DeskMonitor>();
        foreach (var item in list.OfType<JsonObject>())
        {
            if (item["index"] is not JsonValue)
            {
                continue;
            }

            var primary = item["primary"] is JsonValue flag && flag.TryGetValue<bool>(out var isPrimary) && isPrimary;
            monitors.Add(new DeskMonitor(Number(item, "index"), Text(item, "name") ?? "", Number(item, "width"), Number(item, "height"), primary, Number(item, "left"), Number(item, "top")));
        }

        return [.. monitors.GroupBy(monitor => monitor.Index).Select(group => group.First()).OrderBy(monitor => monitor.Index)];
    }
}

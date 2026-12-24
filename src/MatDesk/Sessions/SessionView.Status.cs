using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Matgate.Display;
using MatDesktop;
using MatDesk.Controls;
using MatDesk.Core.Business;
using MatDesk.Core.Models;

namespace MatDesk.Sessions;

/// <summary>
/// The status of a session as Matgate's web app shows it: a pill in the bar with a dot, the frames a second and the latency coloured green / amber / red at 60 and 150 ms. A click opens the
/// details: where the session goes, the last minute as a graph (frames, latency, data rate) and
/// every number. On request the numbers also stand in the picture (small, medium, large with the graph; in a corner - switched in "Anzeige"). The latency is the
/// TCP round trip the computer measures to the server.
/// </summary>
public sealed partial class SessionView
{
    private const int StatusSeconds = 60;

    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly List<StatusGraph.StatusPoint> _samples = [];
    private readonly Button _status = new() { Padding = new Thickness(8, 2, 4, 2), VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(999), MinHeight = 24 };
    private readonly Avalonia.Controls.Shapes.Ellipse _statusDot = new() { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly Chip _framesChip = new();
    private readonly Chip _latencyChip = new();
    private readonly Chip _rateChip = new();
    private readonly Chip _formatChip = new();
    private readonly StatusGraph _graph = new() { Height = 72 };
    private readonly Grid _details = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowSpacing = 4, ColumnSpacing = 14 };
    private readonly ToggleSwitch _overlaySwitch = new() { OnContent = "", OffContent = "" };
    private readonly StackPanel _overlayOptions = new() { Spacing = 8 };
    private readonly Border _perf = new() { IsHitTestVisible = false, CornerRadius = new CornerRadius(6), Margin = new Thickness(8), IsVisible = false };
    private readonly TextBlock _perfText = new() { FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace"), FontSize = 11, LineHeight = 15 };
    private readonly StatusGraph _perfGraph = new() { Width = 240, Height = 64, Margin = new Thickness(0, 4, 0, 0) };
    private int _frames;
    private long _lastBytes;
    private long _lastFrames;
    private bool _statusBuilt;

    /// <summary>A second was measured (the bar in full screen shows the same numbers).</summary>
    private event EventHandler? StatusMeasured;

    /// <summary>The latest second (tests).</summary>
    internal (double? Latency, double Frames, double Kilobits)? LatestStatus => _samples.Count == 0 ? null : (_samples[^1].Latency, _samples[^1].Frames, _samples[^1].Kilobits);

    /// <summary>The numbers of the last second as text (the bar in full screen, tests).</summary>
    internal string StatusLine => string.Join(" · ", new[] { _framesChip.Text, _latencyChip.Text }.Where(text => text.Length > 0));

    /// <summary>The picture format: "H.264" or "Kacheln" (tests).</summary>
    internal string FormatLabel => _formatChip.Text;

    /// <summary>The numbers in the bar (tests).</summary>
    internal Button StatusButton => _status;

    /// <summary>A number of the bar, coloured by how good it is.</summary>
    private sealed class Chip : Border
    {
        private readonly TextBlock _text = new() { FontSize = 12.5, FontWeight = FontWeight.SemiBold, FontFeatures = [new FontFeature { Tag = "tnum", Value = 1 }], VerticalAlignment = VerticalAlignment.Center };

        public Chip()
        {
            VerticalAlignment = VerticalAlignment.Center;
            Child = _text;
            Tone(null);
            IsVisible = false;
        }

        public string Text
        {
            get => _text.Text ?? "";
            set
            {
                _text.Text = value;
                IsVisible = value.Length > 0;
            }
        }

        /// <summary>"Mat.SuccessText", "Mat.WarningText", "Mat.DangerText" or null (the normal text).</summary>
        public void Tone(string? key) => _text.Use(TextBlock.ForegroundProperty, key ?? "Mat.Text");
    }

    private Button BuildStatus()
    {
        _status.Themed("MatButton.Ghost");
        _status.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _statusDot, _framesChip, _latencyChip } };
        AutomationProperties.SetName(_status, T("Verbindungsstatus", "Connection status"));
        ToolTip.SetTip(_status, T("Bilder pro Sekunde und Latenz – klicken für alle Werte", "Frames per second and latency – click for every number"));
        _statusDot.Use(Avalonia.Controls.Shapes.Shape.FillProperty, "Mat.TextFaint");
        foreach (var graph in new[] { _graph, _perfGraph })
        {
            graph.Use(StatusGraph.FramesBrushProperty, "Mat.Success");
            graph.Use(StatusGraph.LatencyBrushProperty, "Mat.Warning");
            graph.Use(StatusGraph.RateBrushProperty, "Mat.Accent");
            graph.Use(StatusGraph.GridBrushProperty, "Mat.Border");
        }

        _status.Flyout = new Flyout { Content = BuildStatusPanel(), Placement = PlacementMode.BottomEdgeAlignedRight };
        _status.Flyout.Opened += (_, _) => ShowDetails();
        _statusTimer.Tick += (_, _) => Measure();

        _status.IsVisible = false;

        _perf.Child = new StackPanel { Children = { _perfText, _perfGraph } };
        _perf.Padding = new Thickness(7, 4);
        _perf.Use(Border.BackgroundProperty, "Mat.Surface");
        _perfText.Use(TextBlock.ForegroundProperty, "Mat.Text");
        _perf.Opacity = 0.88;
        _statusBuilt = true;
        ApplyOverlaySettings();
        return _status;
    }

    private Control BuildStatusPanel()
    {
        var legend = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 14,
            Children = { Legend("Mat.Success", T("Bilder/s", "Frames/s")), Legend("Mat.Warning", T("Latenz", "Latency")), Legend("Mat.Accent", T("Datenrate", "Data rate")) },
        };
        var graphBox = new Border { Padding = new Thickness(8, 6), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Child = new StackPanel { Spacing = 6, Children = { _graph, legend } } }
            .Use(Border.BackgroundProperty, "Mat.Bg").Use(Border.BorderBrushProperty, "Mat.Border");

        return new StackPanel
        {
            Spacing = 10,
            Width = 360,
            Children =
            {
                Ui.Text(T("Verbindung", "Connection"), null, 14, FontWeight.SemiBold),
                _state,
                graphBox,
                _details,
            },
        };
    }

    /// <summary>"Zahlen im Bild" of the card "Anzeige": the switch, and while it is on how big and in which corner.</summary>
    private Control BuildOverlayChoice()
    {
        AutomationProperties.SetName(_overlaySwitch, T("Zahlen im Bild", "Numbers in the picture"));
        _overlaySwitch.IsCheckedChanged += (_, _) =>
        {
            if (SettingsService.Get().PerformanceOverlay != (_overlaySwitch.IsChecked == true))
            {
                SaveOverlay(settings => settings with { PerformanceOverlay = _overlaySwitch.IsChecked == true });
            }
        };
        var sizes = Segments(["small", "medium", "large"], [T("Klein", "Small"), T("Mittel", "Medium"), T("Groß", "Large")], () => SettingsService.Get().PerformanceSize,
            value => SaveOverlay(settings => settings with { PerformanceSize = value }));
        var corners = Segments(["top-left", "top-right", "bottom-left", "bottom-right"], ["↖", "↗", "↙", "↘"],
            () => SettingsService.Get().PerformanceCorner, value => SaveOverlay(settings => settings with { PerformanceCorner = value }),
            [T("Oben links", "Top left"), T("Oben rechts", "Top right"), T("Unten links", "Bottom left"), T("Unten rechts", "Bottom right")]);
        _overlayOptions.Children.AddRange([sizes, new StackPanel { Spacing = 6, Children = { new TextBlock { Text = T("Ecke", "Corner"), FontSize = 12 }.Themed("MatText.Muted"), corners } }]);
        return new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new DockPanel { Children = { Ui.Docked(_overlaySwitch, Dock.Right), Ui.Text(T("Zahlen im Bild", "Numbers in the picture"), null, null, FontWeight.SemiBold) } },
                _overlayOptions,
            },
        };
    }

    /// <summary>A row of buttons of which one is chosen (sizes, corners).</summary>
    private static WrapPanel Segments(string[] values, string[] labels, Func<string> current, Action<string> choose, string[]? names = null)
    {
        var panel = new WrapPanel { ItemSpacing = 6, LineSpacing = 6 };
        var buttons = new List<ToggleButton>();
        for (var index = 0; index < values.Length; index++)
        {
            var value = values[index];
            var button = new ToggleButton { Content = labels[index], Padding = new Thickness(10, 3), FontSize = 12, CornerRadius = new CornerRadius(999) };
            if (names is not null)
            {
                AutomationProperties.SetName(button, names[index]);
                ToolTip.SetTip(button, names[index]);
            }

            button.Click += (_, _) =>
            {
                choose(value);
                foreach (var other in buttons)
                {
                    other.IsChecked = ReferenceEquals(other, button);
                }
            };
            buttons.Add(button);
            panel.Children.Add(button);
        }

        panel.AttachedToVisualTree += (_, _) =>
        {
            var chosen = current();
            for (var index = 0; index < values.Length; index++)
            {
                buttons[index].IsChecked = values[index] == chosen;
            }
        };
        return panel;
    }

    private static StackPanel Legend(string colour, string text)
    {
        var mark = new Border { Width = 12, Height = 3, CornerRadius = new CornerRadius(2), VerticalAlignment = VerticalAlignment.Center }.Use(Border.BackgroundProperty, colour);
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { mark, Ui.Colored(text, "Mat.TextMuted", 11.5) } };
    }

    private void SaveOverlay(Func<AppSettings, AppSettings> change)
    {
        SettingsService.Update(change);
        ApplyOverlaySettings();
    }

    /// <summary>Where and how big the numbers in the picture are (the settings of this computer).</summary>
    private void ApplyOverlaySettings()
    {
        if (!_statusBuilt)
        {
            return;
        }

        var settings = SettingsService.Get();
        _overlaySwitch.IsChecked = settings.PerformanceOverlay;
        _overlayOptions.IsVisible = settings.PerformanceOverlay;
        _perf.IsVisible = settings.PerformanceOverlay && _isConnected;
        _perf.HorizontalAlignment = settings.PerformanceCorner.EndsWith("right", StringComparison.Ordinal) ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        _perf.VerticalAlignment = settings.PerformanceCorner.StartsWith("bottom", StringComparison.Ordinal) ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        // In full screen the bar floats at the top: numbers in a top corner stand below it.
        _perf.Margin = new Thickness(8, _isFullScreen && _perf.VerticalAlignment == VerticalAlignment.Top ? 68 : 8, 8, 8);
        _perfText.FontSize = settings.PerformanceSize switch { "small" => 10, "large" => 12, _ => 11 };
        _perfGraph.IsVisible = settings.PerformanceSize == "large";
        _perfText.TextAlignment = _perf.HorizontalAlignment == HorizontalAlignment.Right ? TextAlignment.Right : TextAlignment.Left;
        _status.IsVisible = settings.ShowSessionStatus && _statusTimer.IsEnabled;
    }

    /// <summary>The settings changed (here or on the settings page): the bars and the numbers in the picture follow.</summary>
    private void SettingsChanged(object? sender, AppSettings settings) => Ui.Post(ApplyOverlaySettings);

    /// <summary>The session is connected: measure every second (remote desktops only).</summary>
    private void StartStatus()
    {
        _samples.Clear();
        _frames = 0;
        _lastFrames = 0;
        _lastBytes = (_backend as IScreenMeter)?.BytesReceived ?? 0;
        _framesChip.Text = "";
        _latencyChip.Text = T("Messe …", "Measuring…");
        _latencyChip.Tone(null);
        _rateChip.Text = "";
        _formatChip.Text = (_backend as DeskScreen)?.PictureName ?? "";
        _statusTimer.Start();
        ApplyOverlaySettings();
    }

    private void StopStatus()
    {
        _statusTimer.Stop();
        _status.IsVisible = false;
        _perf.IsVisible = false;
    }

    /// <summary>One measurement now, as the timer takes one every second (tests: headless has no timers running).</summary>
    internal void MeasureStatus() => Measure();

    private void Measure()
    {
        if (!_isConnected || _backend is not { } backend)
        {
            return;
        }

        var meter = backend as IScreenMeter;
        var bytes = meter?.BytesReceived ?? 0;
        var frames = Volatile.Read(ref _frames);
        var kilobits = Math.Max(0, bytes - _lastBytes) * 8 / 1000.0;
        var shown = Math.Max(0, frames - _lastFrames);
        _lastBytes = bytes;
        _lastFrames = frames;

        var roundTrip = meter?.RoundTrip;
        var latency = roundTrip is { } value ? Math.Max(0.1, value.TotalMilliseconds) : (double?)null;

        _samples.Add(new StatusGraph.StatusPoint(shown, latency, kilobits));
        if (_samples.Count > StatusSeconds)
        {
            _samples.RemoveAt(0);
        }

        _framesChip.Text = $"{shown} fps";
        _latencyChip.Text = latency is { } ms ? Milliseconds(ms) : "";
        _latencyChip.Tone(LatencyTone(latency));
        _rateChip.Text = Rate(kilobits);
        _formatChip.Text = (backend as DeskScreen)?.PictureName ?? "";
        _statusDot.Use(Avalonia.Controls.Shapes.Shape.FillProperty, latency switch
        {
            null or < 60 => "Mat.Success",
            < 150 => "Mat.Warning",
            _ => "Mat.Danger",
        });
        PaintOverlay(shown, latency, kilobits);
        StatusMeasured?.Invoke(this, EventArgs.Empty);

        if (_status.Flyout is Flyout { IsOpen: true })
        {
            ShowDetails();
        }
    }

    private static string? LatencyTone(double? latency) => latency switch
    {
        null => null,
        < 60 => "Mat.SuccessText",
        < 150 => "Mat.WarningText",
        _ => "Mat.DangerText",
    };

    private void PaintOverlay(double shown, double? latency, double kilobits)
    {
        if (!_perf.IsVisible)
        {
            return;
        }

        var size = SettingsService.Get().PerformanceSize;
        var first = $"{shown} fps  {(latency is { } ms ? Milliseconds(ms) : "–")}";
        if (size == "small")
        {
            _perfText.Text = first;
            return;
        }

        var depth = _backend?.ColorDepth is > 0 and < 24 and var bits ? F("  {0} Bit", "  {0} bit", bits) : "";
        _perfText.Text = $"{first}  {Rate(kilobits)}\n{PictureSize.Width}×{PictureSize.Height}{depth}  {RouteText()}";
        if (size == "large")
        {
            _perfGraph.Show([.. _samples]);
        }
    }

    private void ShowDetails()
    {
        var latencies = _samples.Where(sample => sample.Latency is not null).Select(sample => sample.Latency!.Value).ToList();
        StatusGraph.StatusPoint? latest = _samples.Count > 0 ? _samples[^1] : null;
        var fps = latest?.Frames ?? 0;
        var rows = new List<(string Label, string Value, string? Tone)>
        {
            (T("Zustand", "State"), _pill.Text, null),
            (T("Weg", "Route"), RouteText(), null),
            (T("Bilder/s", "Frames/s"), F("{0} gezeigt", "{0} shown", fps) + (_samples.Count > 1 ? F(" · Mittel {0:0.#}", " · average {0:0.#}", _samples.Average(sample => sample.Frames)) : ""), null),
            (T("Bildzeit", "Frame time"), fps > 0 ? $"{1000 / fps:0} ms" : "–", null),
            (T("Latenz (hin und zurück)", "Latency (round trip)"), latencies.Count == 0
                ? T("nicht messbar", "not measurable")
                : F("{0} · Mittel {1} · {2} – {3}", "{0} · average {1} · {2} – {3}", Milliseconds(latencies[^1]), Milliseconds(latencies.Average()), Milliseconds(latencies.Min()), Milliseconds(latencies.Max())),
                LatencyTone(latencies.Count == 0 ? null : latencies[^1])),
            (T("Datenrate", "Data rate"), F("{0} · Mittel {1}", "{0} · average {1}", Rate(latest?.Kilobits ?? 0), Rate(_samples.Count == 0 ? 0 : _samples.Average(sample => sample.Kilobits))), null),
            (T("Empfangen", "Received"), Bytes((_backend as IScreenMeter)?.BytesReceived ?? 0), null),
            (T("Bild", "Picture"), $"{PictureSize.Width} × {PictureSize.Height}", null),
            (T("Bildformat", "Picture format"), (_backend as DeskScreen)?.PictureText ?? T("Kacheln (verlustfrei)", "Tiles (lossless)"), null),
        };

        _details.Children.Clear();
        _details.RowDefinitions.Clear();
        for (var row = 0; row < rows.Count; row++)
        {
            _details.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            _details.Children.Add(Ui.Cell(Ui.Colored(rows[row].Label, "Mat.TextMuted", 12), row, 0));
            var value = Ui.Colored(rows[row].Value, rows[row].Tone ?? "Mat.Text", 12);
            value.TextWrapping = TextWrapping.Wrap;
            _details.Children.Add(Ui.Cell(value, row, 1));
        }

        _graph.Show([.. _samples]);
    }

    private static string Milliseconds(double ms) =>
        ms < 10 ? ms.ToString("0.0", CultureInfo.CurrentCulture) + " ms" : Math.Round(ms).ToString(CultureInfo.InvariantCulture) + " ms";

    private static string Rate(double kilobits) => kilobits >= 1000
        ? (kilobits / 1000).ToString("0.0", CultureInfo.CurrentCulture) + " Mbit/s"
        : Math.Round(kilobits).ToString(CultureInfo.InvariantCulture) + " kbit/s";

    private static string Bytes(long bytes) => bytes switch
    {
        >= 1L << 30 => (bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.CurrentCulture) + " GB",
        >= 1L << 20 => (bytes / (double)(1L << 20)).ToString("0.0", CultureInfo.CurrentCulture) + " MB",
        _ => Math.Round(bytes / 1024.0).ToString(CultureInfo.InvariantCulture) + " KB",
    };
}

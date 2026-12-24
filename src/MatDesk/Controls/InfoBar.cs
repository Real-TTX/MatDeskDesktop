using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;

namespace MatDesk.Controls;

public enum InfoSeverity
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>
/// A message in a tinted box with an icon (results, hints, errors without a field), like MatUi's alert (mat-alert): the
/// tint of the state behind it, the icon in the text colour of the state, the message in the text colour. Hidden until shown.
/// Over the picture of a session (<see cref="FadesAfter"/>) it is a card with a shadow that goes again by itself or with its X.
/// </summary>
public sealed class InfoBar : Border
{
    private readonly MatIcon _icon = new() { Size = 18, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 10, 0) };
    private readonly SelectableTextBlock _text = new() { TextWrapping = TextWrapping.Wrap };
    private DispatcherTimer? _fade;

    public InfoBar()
    {
        IsVisible = false;
        this.Use(CornerRadiusProperty, "Mat.Radius");
        Padding = new Thickness(MatTokens.Size.Space4, MatTokens.Size.Space3);
        Margin = new Thickness(0, 0, 0, 12);
        _text.Use(SelectableTextBlock.ForegroundProperty, "Mat.Text");
        var dock = new DockPanel();
        DockPanel.SetDock(_icon, Dock.Left);
        dock.Children.Add(_icon);
        dock.Children.Add(_text);
        Child = dock;
    }

    /// <summary>
    /// Set: the message lies over something (the picture of a session) - a card with a shadow and an X that goes after this time, a warning after twice of it; an error, and what is shown with
    /// <c>stays</c>, waits for the X or the next message.
    /// </summary>
    public TimeSpan? FadesAfter
    {
        get;
        init
        {
            field = value;
            Look.DeskLook.Elevate(this, Look.Lift.Floating);
            var close = new Button { Padding = new Thickness(4), Margin = new Thickness(8, -3, -6, -3), Focusable = false, VerticalAlignment = VerticalAlignment.Top, Content = new MatIcon { Icon = "x", Size = 14 } }.Themed("MatButton.Icon");
            Avalonia.Automation.AutomationProperties.SetName(close, T("Schließen", "Close"));
            close.Click += (_, _) => Hide();
            DockPanel.SetDock(close, Dock.Right);
            ((DockPanel)Child!).Children.Insert(1, close);
            _fade = new DispatcherTimer();
            _fade.Tick += (_, _) => Hide();
        }
    }

    /// <summary>What the message is (tests): over a picture only the icon says it.</summary>
    public InfoSeverity Severity { get; private set; }

    /// <summary>The message shown (tests).</summary>
    public string? Text => _text.Text;

    public void Show(string message, InfoSeverity severity) => Show(message, severity, stays: false);

    /// <summary>Shows a message; <paramref name="stays"/>: it waits for the next one also where messages fade (something is still going on).</summary>
    public void Show(string message, InfoSeverity severity, bool stays)
    {
        Severity = severity;
        var (state, icon) = severity switch
        {
            InfoSeverity.Success => ("Success", "check-circle"),
            InfoSeverity.Warning => ("Warning", "alert"),
            InfoSeverity.Error => ("Danger", "x-circle"),
            _ => ("Info", "info"),
        };
        // the tints are translucent: over a picture the message stands on the surface and its icon says the state
        this.Use(BackgroundProperty, FadesAfter is null ? $"Mat.{state}Bg" : "Mat.Surface");
        _icon.Use(MatIcon.ForegroundProperty, $"Mat.{state}Text");
        _icon.Icon = icon;
        _text.Text = message;
        IsVisible = true;
        _fade?.Stop();
        if (_fade is not null && FadesAfter is { } time && !stays && severity != InfoSeverity.Error)
        {
            _fade.Interval = severity == InfoSeverity.Warning ? time * 2 : time;
            _fade.Start();
        }
    }

    public void Hide()
    {
        _fade?.Stop();
        IsVisible = false;
    }
}

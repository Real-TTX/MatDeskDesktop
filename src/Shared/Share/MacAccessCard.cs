using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesk.Core.Platform;
using MatDesk.Look;
using MatDesktop;

namespace MatDesk.Share;

/// <summary>
/// A Mac that is shared but may not show its screen yet, or not be steered: both permissions, each with a button to its place in System Settings and ticked once it is given (<see cref="MacAccess"/>). Hidden while
/// nothing is missing. MatDesk shows it on the start page, QuickDesk above the ID.
/// </summary>
internal sealed class MacAccessCard : Border
{
    private readonly string _app;
    private readonly string? _bundle;
    private readonly StackPanel _rows = new() { Spacing = 12 };
    private MacAccessState? _shown;

    /// <param name="app">the name in the lists of System Settings</param>
    /// <param name="bundle">the app for "Im Finder zeigen"; null leaves that row out</param>
    public MacAccessCard(string app, string? bundle)
    {
        _app = app;
        _bundle = bundle;
        CornerRadius = new CornerRadius(DeskLook.CardRadius);
        Padding = new Thickness(16);
        this.Use(BackgroundProperty, "Mat.Surface").Elevate();
        Child = _rows;
        IsVisible = false;
        AutomationProperties.SetName(this, Heading);
        AttachedToVisualTree += (_, _) =>
        {
            MacAccess.Changed += OnChanged;
            Refresh();
        };
        DetachedFromVisualTree += (_, _) => MacAccess.Changed -= OnChanged;
    }

    /// <summary>The words of the menu and the heading for what is missing.</summary>
    public static string Heading => T("Diesen Mac freigeben", "Allow access to this Mac");

    /// <summary>The buttons there are (tests).</summary>
    public IReadOnlyList<Button> Buttons => [.. _rows.Children.OfType<DockPanel>().SelectMany(row => row.Children.OfType<Button>())];

    private void OnChanged() => Dispatcher.UIThread.Post(Refresh);

    private void Refresh()
    {
        var state = MacAccess.State;
        IsVisible = state is { IsComplete: false };
        if (state is null || state == _shown)
        {
            return;
        }

        _shown = state;
        _rows.Children.Clear();
        _rows.Children.Add(ShareUi.Colored(Heading, "Mat.Text", weight: FontWeight.SemiBold));
        _rows.Children.Add(Row(T("Bildschirm zeigen", "Show the screen"), F("„{0}“ unter Bildschirm- & Systemaudioaufnahme einschalten", "Switch on “{0}” under Screen & System Audio Recording", _app), state.Screen, () => MacAccess.Request(screen: true)));
        _rows.Children.Add(Row(T("Maus und Tastatur", "Mouse and keyboard"), F("„{0}“ unter Bedienungshilfen einschalten", "Switch on “{0}” under Accessibility", _app), state.Input, () => MacAccess.Request(screen: false)));
        if (state is { Screen: true, Input: true })
        {
            _rows.Children.Add(ShareUi.Colored(F("Zum Schluss {0} beenden und neu öffnen.", "Finally quit {0} and open it again.", _app), "Mat.WarningText"));
        }
        else if (_bundle is { } bundle)
        {
            // The app is signed for this one version: after an update the old entry is still switched on there and does nothing.
            var show = new Button { Content = T("Im Finder zeigen", "Show in Finder") };
            show.Click += (_, _) => MacAccess.Reveal(bundle);
            _rows.Children.Add(Line(T("Fehlt in der Liste oder schon an?", "Not in the list, or already on?"), F("Alten Eintrag entfernen, „{0}“ aus dem Finder in die Liste ziehen", "Remove the old entry, drag “{0}” from Finder into the list", _app), show));
        }
    }

    private static DockPanel Row(string title, string how, bool allowed, Action ask)
    {
        if (allowed)
        {
            var tick = new MatIcon { Icon = "check-circle", Size = 20 }.Use(MatIcon.ForegroundProperty, "Mat.SuccessText");
            AutomationProperties.SetName(tick, F("{0}: erlaubt", "{0}: allowed", title));
            return Line(title, T("Erlaubt", "Allowed"), tick);
        }

        var allow = new Button { Content = T("Erlauben …", "Allow …") };
        AutomationProperties.SetName(allow, F("{0} erlauben", "Allow: {0}", title));
        allow.Click += (_, _) => ask();
        return Line(title, how, allow);
    }

    private static DockPanel Line(string title, string text, Control right)
    {
        right.VerticalAlignment = VerticalAlignment.Center;
        right.Margin = new Thickness(12, 0, 0, 0);
        DockPanel.SetDock(right, Dock.Right);
        return new DockPanel
        {
            Children =
            {
                right,
                new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { ShareUi.Colored(title, "Mat.Text"), ShareUi.Colored(text, "Mat.TextMuted", MatTokens.Type.FsXs) } },
            },
        };
    }
}

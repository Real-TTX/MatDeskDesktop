using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Mat.Remote.Contracts.Desk;
using MatDesktop;

namespace MatDesk.Controls;

/// <summary>
/// "Steuern | Nur ansehen": the choice made when connecting (docs/matdesk-plan.md, step 10 B). Two small segments side by side, the chosen one in the tint of the accent; what the mode means -
/// "Steuern: Maus und Tastatur gehen zum anderen PC" / "Nur ansehen: Sie sehen Bild und Ton, nichts davon erreicht den anderen PC" - is the tip of the choice (the start page is compact). The choice counts
/// for every "Verbinden" of the page (the typed ID, the computers of the list, the waiting sessions). A server that does not know the modes (<see cref="DeskApi.FeatureViewMode"/> not listed) leaves only
/// "Steuern": "Nur ansehen" is greyed out and its tip says why.
/// </summary>
public sealed class ModeChoice : UserControl
{
    private readonly Button _control = Segment("keyboard", T("Steuern", "Control"));
    private readonly Button _view = Segment("eye", T("Nur ansehen", "View only"));
    private readonly Border _frame;
    private string _meaning = "";
    private string _mode = DeskModes.Control;
    private bool _viewAvailable = true;
    private string? _unavailableReason;

    public ModeChoice()
    {
        _control.Click += (_, _) => Choose(DeskModes.Control);
        _view.Click += (_, _) => Choose(DeskModes.View);
        AutomationProperties.SetName(_control, T("Steuern", "Control"));
        AutomationProperties.SetName(_view, T("Nur ansehen", "View only"));
        ToolTip.SetShowOnDisabled(_view, true);
        var segments = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { _control, _view } };
        _frame = new Border
        {
            Child = segments,
            Padding = new Thickness(2),
            CornerRadius = new CornerRadius(999),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _frame.Use(Border.BackgroundProperty, "Mat.Bg");
        _frame.Use(Border.BorderBrushProperty, "Mat.Border");
        AutomationProperties.SetName(_frame, T("Modus der Verbindung", "Connection mode"));
        Content = _frame;
        Show();
    }

    /// <summary>The chosen mode: <see cref="DeskModes.Control"/> (the start) or <see cref="DeskModes.View"/>.</summary>
    public string Mode => _mode;

    /// <summary>The user chose another mode.</summary>
    public event EventHandler? ModeChanged;

    public Button ControlButton => _control;

    public Button ViewButton => _view;

    /// <summary>What the chosen mode means (the tip of the choice; tests).</summary>
    public string MeaningText => _meaning;

    /// <summary>Whether "Nur ansehen" can be chosen; when not, <paramref name="reason"/> is said on the button and the mode goes back to "Steuern".</summary>
    public void SetViewAvailable(bool available, string? reason = null)
    {
        _viewAvailable = available;
        _unavailableReason = available ? null : reason;
        if (!available && _mode == DeskModes.View)
        {
            _mode = DeskModes.Control;
            ModeChanged?.Invoke(this, EventArgs.Empty);
        }

        Show();
    }

    /// <summary>Chooses a mode in code (tests; the page keeps its choice).</summary>
    public void Choose(string mode)
    {
        var next = mode == DeskModes.View && _viewAvailable ? DeskModes.View : DeskModes.Control;
        if (next == _mode)
        {
            Show();
            return;
        }

        _mode = next;
        Show();
        ModeChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Show()
    {
        Mark(_control, _mode == DeskModes.Control);
        Mark(_view, _mode == DeskModes.View);
        _view.IsEnabled = _viewAvailable;
        ToolTip.SetTip(_control, T("Steuern: Maus und Tastatur gehen zum anderen PC", "Control: mouse and keyboard go to the other PC"));
        ToolTip.SetTip(_view, _viewAvailable ? T("Nur zusehen: Bild und Ton, nichts erreicht den anderen PC", "Just watch: picture and sound, nothing reaches the other PC") : _unavailableReason);
        _meaning = _mode == DeskModes.View
            ? T("Nur ansehen: Sie sehen Bild und Ton. Maus, Tastatur, Zwischenablage und Dateien erreichen den anderen PC nicht – später können Sie anfragen, ob Sie steuern dürfen.", "View only: you see picture and sound. Mouse, keyboard, clipboard and files do not reach the other PC – later you can ask whether you may control it.")
            : T("Steuern: Maus und Tastatur gehen zum anderen PC (und, wenn erlaubt, Zwischenablage und Dateien).", "Control: mouse and keyboard go to the other PC (and, if allowed, clipboard and files).");
        if (!_viewAvailable && _unavailableReason is { Length: > 0 })
        {
            _meaning += " " + _unavailableReason;
        }

        ToolTip.SetTip(_frame, _meaning);
        AutomationProperties.SetHelpText(_frame, _meaning);
    }

    private static void Mark(Button button, bool chosen)
    {
        if (chosen)
        {
            button.Use(TemplatedControl.BackgroundProperty, "Mat.AccentSoft");
            button.Use(TemplatedControl.ForegroundProperty, "Mat.AccentText");
        }
        else
        {
            button.ClearValue(TemplatedControl.BackgroundProperty);
            button.Use(TemplatedControl.ForegroundProperty, "Mat.Text");
        }

        button.FontWeight = chosen ? FontWeight.SemiBold : FontWeight.Normal;
    }

    private static Button Segment(string icon, string text)
    {
        var button = new Button
        {
            Content = new IconLabel { Icon = icon, Text = text, IconSize = 14, Spacing = 6 },
            Padding = new Thickness(10, 0),
            MinHeight = 28,
            Height = 28,
            CornerRadius = new CornerRadius(999),
            FontSize = MatTokens.Type.FsSm,
        };
        button.Themed("MatButton.Ghost");
        return button;
    }
}

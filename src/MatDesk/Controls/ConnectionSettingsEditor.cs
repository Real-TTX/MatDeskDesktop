using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Mat.Remote.Contracts.Desk;
using MatDesktop;
using MatDesk.Core.Business;
using MatDesk.Core.Business.Usb;

namespace MatDesk.Controls;

/// <summary>
/// Step 14 A: the rows of one set of connection settings (<see cref="DeskConnectionSettings"/>) - Modus, Bildschirm, Auflösung, Qualität, Bildformat, Zwischenablage, Ton, Dateien, Vollbild -
/// and the remembered USB devices (they are remembered in the session; here each can be removed or set to "automatisch"). Each row is a choice whose first entry is the level below ("wie Profil (Steuern)"): that is what an
/// unchanged row says, and the reset button beside a changed row takes it back. The same control for a computer (the dialog "Einstellungen für &lt;Computer&gt;") and a profile
/// (Einstellungen › Profile). <see cref="Value"/> is what the rows say (null fields = the level below); fields of a later version and the USB list come back unchanged.
/// </summary>
public sealed class ConnectionSettingsEditor : UserControl
{
    /// <summary>The fields in the order of the rows (the names of the contract's JSON).</summary>
    public static readonly IReadOnlyList<string> Fields = ["mode", "monitor", "resolution", "quality", "picture", "clipboard", "sound", "files", "fullScreen"];

    private readonly Dictionary<string, (ComboBox Choice, Button Reset, List<object> Values)> _rows = [];
    private readonly StackPanel _usb = new() { Spacing = 2 };
    private readonly TextBlock _usbHint = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private DeskConnectionSettings _own = DeskConnectionSettings.Empty;
    private IReadOnlyList<DeskUsbRule>? _ownUsb;
    private DeskConnectionSettings _below = DeskConnectionSettings.Empty;
    private string _inheritKey = "likeProfile";
    private bool _filling;

    public ConnectionSettingsEditor()
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12, RowSpacing = 6 };
        var row = 0;
        foreach (var field in Fields)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = new TextBlock { Text = DeskSettingsWords.Say(field), VerticalAlignment = VerticalAlignment.Center, MinWidth = 130 };
            var choice = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 240, Tag = field };
            AutomationProperties.SetName(choice, DeskSettingsWords.Say(field));
            var reset = Menus.IconButton("undo", $"{DeskSettingsWords.Say(field)}: {DeskSettingsWords.Say("reset")}", DeskSettingsWords.Say("resetTip"));
            reset.Tag = field;
            reset.IsVisible = false;
            var values = new List<object>();
            _rows[field] = (choice, reset, values);
            choice.SelectionChanged += (_, _) =>
            {
                if (!_filling)
                {
                    reset.IsVisible = choice.SelectedIndex > 0;
                    Changed?.Invoke();
                }
            };
            reset.Click += (_, _) => choice.SelectedIndex = 0;
            grid.Children.Add(Ui.Cell(label, row, 0));
            grid.Children.Add(Ui.Cell(choice, row, 1));
            grid.Children.Add(Ui.Cell(reset, row, 2));
            row++;
        }

        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        var usbLabel = new TextBlock { Text = DeskSettingsWords.Say("usb"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 0, 0) };
        _usbHint.Themed("MatText.Muted");
        grid.Children.Add(Ui.Cell(usbLabel, row, 0));
        grid.Children.Add(Ui.Cell(new StackPanel { Spacing = 4, Margin = new Thickness(0, 4, 0, 0), Children = { _usb, _usbHint } }, row, 1, 2));
        AutomationProperties.SetName(_usb, DeskSettingsWords.Say("usb"));
        Content = grid;
    }

    /// <summary>"Bildschirm" has "Alle Bildschirme" too (the server the settings go to takes it; set before <see cref="Show"/>).</summary>
    public bool OffersAllMonitors { get; set; }

    /// <summary>A row was changed by the person.</summary>
    public event Action? Changed;

    /// <summary>
    /// Shows a set: <paramref name="own"/> = the values of this level (null fields stand on "wie …"), <paramref name="below"/> = what counts underneath, already complete (the app's values
    /// at the bottom), <paramref name="inheritKey"/> = how the first entry reads (<c>likeProfile</c>, <c>likeDefault</c>, <c>likeApp</c>).
    /// </summary>
    public void Show(DeskConnectionSettings? own, DeskConnectionSettings below, string inheritKey = "likeProfile")
    {
        _own = own ?? DeskConnectionSettings.Empty;
        _ownUsb = _own.Usb;
        _below = below;
        _inheritKey = inheritKey;
        Fill(_own);
    }

    /// <summary>What counts underneath changed (another profile was chosen): the "wie …" entries follow, the changed rows stay.</summary>
    public void SetBelow(DeskConnectionSettings below, string? inheritKey = null)
    {
        var now = Value ?? DeskConnectionSettings.Empty;
        _below = below;
        _inheritKey = inheritKey ?? _inheritKey;
        Fill(now);
    }

    /// <summary>The set as the rows say it (null: nothing set at this level); USB and fields of a later version as they came.</summary>
    public DeskConnectionSettings? Value
    {
        get
        {
            var value = new DeskConnectionSettings
            {
                Mode = Chosen("mode") as string,
                Monitor = Chosen("monitor") as int?,
                Resolution = Chosen("resolution") as string,
                Quality = Chosen("quality") as string,
                Picture = Chosen("picture") as string,
                Clipboard = Chosen("clipboard") as bool?,
                Sound = Chosen("sound") as bool?,
                Files = Chosen("files") as bool?,
                FullScreen = Chosen("fullScreen") as bool?,
                Usb = _ownUsb,
                Extra = _own.Extra,
            };
            return value with { Extra = null } == DeskConnectionSettings.Empty && value.Extra is not { Count: > 0 } ? null : value;
        }
    }

    /// <summary>The choice of a row (tests).</summary>
    public ComboBox ChoiceOf(string field) => _rows[field].Choice;

    /// <summary>The reset button of a row (tests).</summary>
    public Button ResetOf(string field) => _rows[field].Reset;

    /// <summary>The entries of a row as shown (tests).</summary>
    public IReadOnlyList<string> EntriesOf(string field) => (_rows[field].Choice.ItemsSource as IReadOnlyList<string>) ?? [];

    /// <summary>Chooses a value in a row as a click would (tests): null = the first entry ("wie …").</summary>
    public void Choose(string field, object? value)
    {
        var (choice, _, values) = _rows[field];
        choice.SelectedIndex = value is null ? 0 : values.FindIndex(item => Equals(item, value)) + 1;
    }

    /// <summary>The lines of the remembered USB devices (tests).</summary>
    public IReadOnlyList<string> UsbLines => [.. _usb.Children.Select(child => child is TextBlock text ? text.Text ?? "" : child.Tag as string ?? "")];

    /// <summary>The "automatisch" box of a remembered USB device (tests).</summary>
    public CheckBox UsbAutoOf(int index) => _usb.Children.OfType<DockPanel>().ElementAt(index).Children.OfType<CheckBox>().Single();

    /// <summary>The "Entfernen" button of a remembered USB device (tests).</summary>
    public Button UsbRemoveOf(int index) => _usb.Children.OfType<DockPanel>().ElementAt(index).Children.OfType<Button>().First(button => button is not CheckBox);

    private object? Chosen(string field)
    {
        var (choice, _, values) = _rows[field];
        return choice.SelectedIndex > 0 && choice.SelectedIndex <= values.Count ? values[choice.SelectedIndex - 1] : null;
    }

    private void Fill(DeskConnectionSettings own)
    {
        _filling = true;
        try
        {
            Row("mode", own.Mode, _below.Mode, DeskConnectionChoices.Modes);
            Row("monitor", own.Monitor, _below.Monitor, (OffersAllMonitors ? DeskConnectionChoices.MonitorsAndAll : DeskConnectionChoices.Monitors).Cast<object>());
            Row("resolution", own.Resolution, _below.Resolution, DeskConnectionChoices.Resolutions);
            Row("quality", own.Quality, _below.Quality, DeskConnectionChoices.Qualities);
            Row("picture", own.Picture, _below.Picture, DeskConnectionChoices.Pictures);
            Row("clipboard", own.Clipboard, _below.Clipboard, [true, false]);
            Row("sound", own.Sound, _below.Sound, [true, false]);
            Row("files", own.Files, _below.Files, [true, false]);
            Row("fullScreen", own.FullScreen, _below.FullScreen, [true, false]);
        }
        finally
        {
            _filling = false;
        }

        RenderUsb();
    }

    // The remembered USB devices: one row each - the name with VID:PID and how it is offered, "automatisch" and "Entfernen". Rules of the level below ("wie Profil") show the same;
    // changing one makes the whole list this level's own (a copy of the one below, so nothing that counted is lost).
    private void RenderUsb()
    {
        _usb.Children.Clear();
        var inherited = _ownUsb is null;
        var rules = _ownUsb ?? _below.Usb ?? [];
        for (var index = 0; index < rules.Count; index++)
        {
            var rule = rules[index];
            var at = index;
            var name = string.IsNullOrWhiteSpace(rule.Name) ? $"{rule.Vid:x4}:{rule.Pid:x4}" : $"{rule.Name} ({rule.Vid:x4}:{rule.Pid:x4})";
            var text = $"{name} · {DeskSettingsWords.Say(rule.Auto ? "usbAuto" : "usbAsk")}" + (inherited ? $" · {DeskSettingsWords.Say(_inheritKey, "").Replace(" ()", "", StringComparison.Ordinal)}" : "");
            var auto = new CheckBox { Content = DeskSettingsWords.Say("usbAutoShort"), IsChecked = rule.Auto, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            AutomationProperties.SetName(auto, $"{DeskSettingsWords.Say("usbAutoShort")}: {name}");
            ToolTip.SetTip(auto, DeskSettingsWords.Say("usbAutoTip"));
            auto.IsCheckedChanged += (_, _) => ChangeUsb(list => UsbRuleEdits.SetAuto(list, at, auto.IsChecked == true));
            var remove = Menus.IconButton("trash", $"{DeskSettingsWords.Say("usbRemove")}: {name}", DeskSettingsWords.Say("usbRemove"));
            remove.Margin = new Thickness(6, 0, 0, 0);
            remove.Click += (_, _) => ChangeUsb(list => UsbRuleEdits.RemoveAt(list, at));
            var row = new DockPanel { Tag = text };
            row.Children.Add(Ui.Docked(remove, Dock.Right));
            row.Children.Add(Ui.Docked(auto, Dock.Right));
            row.Children.Add(new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            ToolTip.SetTip(row, text);
            _usb.Children.Add(row);
        }

        if (rules.Count == 0)
        {
            _usb.Children.Add(new TextBlock { Text = DeskSettingsWords.Say("usbNone") }.Themed("MatText.Muted"));
        }

        _usbHint.Text = DeskSettingsWords.Say("usbHint");
    }

    private void ChangeUsb(Func<IReadOnlyList<DeskUsbRule>, IReadOnlyList<DeskUsbRule>> change)
    {
        if (_filling)
        {
            return;
        }

        _ownUsb = change(_ownUsb ?? _below.Usb ?? []);
        RenderUsb();
        Changed?.Invoke();
    }

    private void Row(string field, object? own, object? below, IEnumerable<object> offered)
    {
        var (choice, reset, values) = _rows[field];
        values.Clear();
        values.AddRange(offered);
        if (own is not null && !values.Contains(own))
        {
            // a value that came from elsewhere (the browser, a later version): shown as it is and kept
            values.Add(own);
        }

        var entries = new List<string> { DeskSettingsWords.Say(_inheritKey, DeskSettingsWords.Value(field, below)) };
        entries.AddRange(values.Select(value => DeskSettingsWords.Value(field, value)));
        choice.ItemsSource = entries;
        choice.SelectedIndex = own is null ? 0 : values.IndexOf(own) + 1;
        reset.IsVisible = own is not null;
    }
}

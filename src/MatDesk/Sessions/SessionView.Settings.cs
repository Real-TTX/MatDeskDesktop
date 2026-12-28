using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Mat.Remote.Contracts.Desk;
using MatDesktop;
using MatDesk.Controls;
using MatDesk.Core.Business;
using MatDesk.Core.Models;
using MatDesk.Dialogs;

namespace MatDesk.Sessions;

/// <summary>
/// Step 14 A in the session: the settings of the computer (<see cref="DeskComputerBooks.EffectiveFor"/>: its own over its profile, its group's, the default profile) are the session's
/// starting values - monitor, resolution, quality, picture (<see cref="DeskScreenOptions"/>), the exchange switches (the host still decides) and full screen (<see cref="SessionHub"/>);
/// the mode is the page's (<c>StartPage</c>). The bar's "Anzeige" has the sound, the numbers in the picture, the picture quality (Automatisch | Hoch | Ausgewogen | Niedrig - <c>screen.config { quality }</c>, as
/// Matgate's browser viewer maps it), and where the server keeps the list "Für diesen Computer merken" (monitor, quality and the exchange of this session into the computer's own
/// settings) and "Einstellungen …" (the dialog).
/// </summary>
public sealed partial class SessionView
{
    private readonly Button _connection = Ui.Button("monitor", T("Anzeige", "Display"));
    private readonly ComboBox _qualityChoice = new() { MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _rememberSettings = Ui.Button("save", DeskSettingsWords.Say("rememberForComputer"));
    private readonly Button _openSettings = Ui.Button("sliders", DeskSettingsWords.Say("settingsForMenu"));
    private readonly TextBlock _connectionNote = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, IsVisible = false };
    private DeskConnectionSettings _wish = DeskConnectionSettings.Empty;
    private string _quality = "auto";
    private bool _settingQuality;

    /// <summary>The settings this session started with (tests): the computer's effective settings, empty where the server keeps none.</summary>
    internal DeskConnectionSettings Wish => _wish;

    /// <summary>The bar's "Anzeige", its quality choice, "Für diesen Computer merken", "Einstellungen …" and the line under them (tests).</summary>
    internal (Button Connection, ComboBox Quality, Button Remember, Button Settings, TextBlock Note) ConnectionControls => (_connection, _qualityChoice, _rememberSettings, _openSettings, _connectionNote);

    /// <summary>The quality wished now: auto, high, balanced, low.</summary>
    internal string Quality => _quality;

    /// <summary>The computer's settings decide the start (read once per view; "Neu verbinden" keeps what the session changed).</summary>
    private void TakeWish()
    {
        _wish = DeskComputerBooks.EffectiveFor(_target.ServerId, _target.DeskId) ?? DeskConnectionSettings.Empty;
        _quality = _wish.Quality is { } quality && DeskConnectionChoices.Qualities.Contains(quality) ? quality : "auto";
    }

    private Button BuildConnection()
    {
        _qualityChoice.ItemsSource = DeskConnectionChoices.Qualities.Select(quality => DeskSettingsWords.Value("quality", quality)).ToList();
        _qualityChoice.SelectedIndex = Math.Max(0, DeskConnectionChoices.Qualities.ToList().IndexOf(_quality));
        AutomationProperties.SetName(_qualityChoice, DeskSettingsWords.Say("quality"));
        _qualityChoice.SelectionChanged += (_, _) =>
        {
            if (!_settingQuality && _qualityChoice.SelectedIndex >= 0)
            {
                SetQuality(DeskConnectionChoices.Qualities[_qualityChoice.SelectedIndex]);
            }
        };
        ToolTip.SetTip(_rememberSettings, DeskSettingsWords.Say("rememberForComputerTip"));
        _rememberSettings.HorizontalAlignment = _openSettings.HorizontalAlignment = HorizontalAlignment.Stretch;
        _rememberSettings.HorizontalContentAlignment = _openSettings.HorizontalContentAlignment = HorizontalAlignment.Left;
        _rememberSettings.Click += async (_, _) => await RememberSettingsAsync();
        _openSettings.Click += async (_, _) =>
        {
            _connection.Flyout?.Hide();
            await OpenSettingsAsync();
        };

        var panel = new StackPanel
        {
            Spacing = 14,
            Width = 320,
            Children =
            {
                Look.DeskLook.SectionTitle(T("Anzeige", "Display")),
                new StackPanel { Spacing = 6, Children = { new TextBlock { Text = DeskSettingsWords.Say("quality"), FontSize = 12 }.Themed("MatText.Muted"), _qualityChoice } },
                BuildOverlayChoice(),
                _soundRow,
                _rememberSettings,
                _openSettings,
                _connectionNote,
            },
        };
        var flyout = new Flyout { Content = panel, Placement = PlacementMode.BottomEdgeAlignedRight };
        flyout.Opening += (_, _) => ShowConnectionChoices();
        _connection.Flyout = flyout;
        ShowConnectionChoices();
        return _connection;
    }

    // "Für diesen Computer merken" and the dialog only where the server keeps settings per computer (and not without a sign-in).
    private void ShowConnectionChoices()
    {
        var keeps = !_target.Anonymous && DeskComputerBooks.KeepsList(_target.ServerId);
        _rememberSettings.IsVisible = _openSettings.IsVisible = keeps;
        _settingQuality = true;
        _qualityChoice.SelectedIndex = Math.Max(0, DeskConnectionChoices.Qualities.ToList().IndexOf(_quality));
        _settingQuality = false;
    }

    /// <summary>Another picture quality for this session (the choice in the bar); the running picture follows at once.</summary>
    internal void SetQuality(string quality)
    {
        if (!DeskConnectionChoices.Qualities.Contains(quality))
        {
            return;
        }

        _quality = quality;
        _backend?.SetQuality(quality);
        ShowConnectionChoices();
    }

    // All monitors only where the server takes them as a setting; else the monitor saved there stays (the choice is remembered on this computer anyway).
    private int? MonitorSetting()
    {
        var monitor = _backend?.ChosenMonitor ?? _monitorState.Shown;
        return monitor >= 0 || (monitor == ScreenFrames.AllMonitors && DeskComputerBooks.TakesAllMonitors(_target.ServerId)) ? monitor : null;
    }

    /// <summary>What this session shows now, as settings: the monitor (chosen, else shown), the quality, the three exchange switches.</summary>
    internal DeskConnectionSettings SessionSettings() => new()
    {
        Monitor = MonitorSetting(),
        Quality = _quality,
        Clipboard = _clipboardOn,
        Sound = _soundOn,
        Files = _filesOn,
    };

    /// <summary>"Für diesen Computer merken": the session's values into the computer's own settings on the server (the computer is saved by it when it was not).</summary>
    internal async Task RememberSettingsAsync()
    {
        try
        {
            await MyComputers.RememberSessionSettingsAsync(_target.ServerId, _target.DeskId, _target.Title, SessionSettings());
            ShowConnectionNote(DeskSettingsWords.Say("remembered"), "Mat.SuccessText");
        }
        catch (BusinessException exception)
        {
            ShowConnectionNote(DeskSettingsWords.Say("rememberFailed", exception.Message), "Mat.DangerText");
        }
    }

    private async Task OpenSettingsAsync()
    {
        var computer = MyComputers.Listed(_target.ServerId, _target.DeskId);
        computer = computer with { Name = computer.Name.Length > 0 ? computer.Name : _target.Title };
        if (await ComputerSettingsDialog.ShowAsync(Ui.WindowOf(this), computer))
        {
            ShowConnectionNote(DeskSettingsWords.Say("saved", computer.Name), "Mat.SuccessText");
        }
    }

    private void ShowConnectionNote(string text, string colour)
    {
        _connectionNote.Text = text;
        _connectionNote.Use(TextBlock.ForegroundProperty, colour);
        _connectionNote.IsVisible = true;
    }
}

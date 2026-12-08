using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Mat.Remote.Contracts.Desk;
using MatDesktop;
using ThixDesk.Controls;
using ThixDesk.Core.Business;
using ThixDesk.Core.Infrastructure;
using ThixDesk.Core.Models;
using ThixDesk.Dialogs;

namespace ThixDesk.Pages;

/// <summary>
/// The left column of the start page, "Diesen PC freigeben" (docs/thixdesk-plan.md, step 9.3): the server to go through, the switch, this computer's Desk-ID and its password (roll a
/// new one, copy), what is going on (waiting, asked, somebody watches) - and below, "Unbeaufsichtigter Zugriff": the switch that sets this computer up as a device of the signed-in
/// account (the agent as a service; administrator rights, said before they are asked for). The business is <see cref="ShareThisPc"/> and <see cref="UnattendedAccess"/>; this
/// only shows and asks.
/// </summary>
public sealed class SharePanel : UserControl
{
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Menlo, monospace");
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(20);

    private readonly ComboBox _server = new() { MinWidth = 240 };
    private readonly ToggleSwitch _share = new() { OnContent = "", OffContent = "" };
    private readonly StatePill _state = new();
    private readonly TextBlock _id = new() { FontSize = 30, FontWeight = FontWeight.SemiBold, FontFamily = Mono };
    private readonly TextBlock _password = new() { FontSize = 22, FontFamily = Mono };
    private readonly Button _copyId = Ui.Button("copy", "Kopieren");
    private readonly Button _copyPassword = Ui.Button("copy", "Kopieren");
    private readonly Button _newPassword = Ui.Button("refresh", "Neues Kennwort");
    private readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap };
    private readonly InfoBar _message = new();
    private readonly StackPanel _details = new() { Spacing = 12 };

    private readonly ToggleSwitch _unattended = new() { OnContent = "", OffContent = "" };
    private readonly StatePill _unattendedState = new();
    private readonly ComboBox _group = new() { MinWidth = 240 };
    private readonly StackPanel _groupRow = new() { Spacing = 4, IsVisible = false };
    private readonly TextBlock _unattendedHint = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _progress = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly InfoBar _unattendedMessage = new();
    private readonly StackPanel _unattendedId = new() { Spacing = 2, IsVisible = false };
    private readonly TextBlock _unattendedIdText = new() { FontSize = 20, FontWeight = FontWeight.SemiBold, FontFamily = Mono };

    private readonly Avalonia.Threading.DispatcherTimer _timer = new() { Interval = Every };
    private bool _updating;
    private bool _busy;
    private CancellationTokenSource? _statusLoading;

    public SharePanel()
    {
        _server.DisplayMemberBinding = new Avalonia.Data.Binding(nameof(DeskServerAccount.Name));
        AutomationProperties.SetName(_server, "Server für die Freigabe");
        AutomationProperties.SetName(_share, "Diesen PC freigeben");
        AutomationProperties.SetName(_unattended, "Unbeaufsichtigter Zugriff");
        AutomationProperties.SetName(_group, "Das Gerät gehört");
        AutomationProperties.SetName(_id, "Deine Desk-ID");
        AutomationProperties.SetName(_password, "Dein Kennwort");
        _hint.Themed("MatText.Muted");
        _unattendedHint.Themed("MatText.Muted");
        _progress.Themed("MatText.Muted");

        _server.SelectionChanged += (_, _) =>
        {
            if (!_updating)
            {
                ShowUnattended();
                _ = LoadGroupsAsync();
            }
        };
        _share.IsCheckedChanged += async (_, _) =>
        {
            if (!_updating)
            {
                await ToggleShareAsync();
            }
        };
        _newPassword.Click += (_, _) => ShareThisPc.NewPassword();
        _copyId.Click += async (_, _) => await Ui.CopyTextAsync(this, ShareThisPc.State.DeskId ?? "");
        _copyPassword.Click += async (_, _) => await Ui.CopyTextAsync(this, ShareThisPc.State.Password);
        ToolTip.SetTip(_newPassword, "Ein neues Kennwort würfeln: das alte öffnet nichts mehr. Eine laufende Sitzung bleibt.");
        _unattended.IsCheckedChanged += async (_, _) =>
        {
            if (!_updating)
            {
                await ToggleUnattendedAsync();
            }
        };

        Content = Build();
        _timer.Tick += (_, _) => _ = ShowUnattendedStatusAsync();
        Ui.WhileShown(this, () =>
        {
            ShareThisPc.Changed += OnShareChanged;
            SettingsService.Changed += OnSettingsChanged;
            _timer.Start();
        }, () =>
        {
            ShareThisPc.Changed -= OnShareChanged;
            SettingsService.Changed -= OnSettingsChanged;
            _timer.Stop();
        }, Refresh);
    }

    public ComboBox ServerChoice => _server;

    public ToggleSwitch ShareSwitch => _share;

    public ToggleSwitch UnattendedSwitch => _unattended;

    public ComboBox GroupChoice => _group;

    public Button NewPasswordButton => _newPassword;

    public Button CopyPasswordButton => _copyPassword;

    public Button CopyIdButton => _copyId;

    public TextBlock IdText => _id;

    public TextBlock PasswordText => _password;

    public StatePill ShareState => _state;

    public StatePill UnattendedState => _unattendedState;

    public InfoBar Message => _message;

    public InfoBar UnattendedMessage => _unattendedMessage;

    public TextBlock Progress => _progress;

    public DeskServerAccount? Server => _server.SelectedItem as DeskServerAccount;

    /// <summary>The group chosen for "Unbeaufsichtigter Zugriff"; null: the account alone.</summary>
    public Guid? ChosenGroup => (_group.SelectedItem as GroupItem)?.Id;

    private sealed record GroupItem(Guid? Id, string Name)
    {
        public override string ToString() => Name;
    }

    // ---- layout ----

    private Control Build()
    {
        var idBlock = new StackPanel
        {
            Spacing = 4,
            Children = { Ui.Colored("Deine ID", "Mat.TextMuted", 12), new DockPanel { Children = { Ui.Docked(_copyId, Dock.Right), _id } } },
        };
        var passwordBlock = new StackPanel
        {
            Spacing = 4,
            Margin = new Thickness(0, 12, 0, 0),
            Children =
            {
                Ui.Colored("Kennwort", "Mat.TextMuted", 12),
                new DockPanel { Children = { Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _newPassword, _copyPassword } }, Dock.Right), _password } },
            },
        };
        _details.Children.Add(idBlock);
        _details.Children.Add(passwordBlock);

        var serverRow = new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 0, 14), Children = { Ui.Colored("Über welchen Server", "Mat.TextMuted", 12), _server } };
        var shareRow = new DockPanel
        {
            Margin = new Thickness(0, 0, 0, 14),
            Children =
            {
                Ui.Docked(_share, Dock.Right),
                new StackPanel { Spacing = 2, Children = { new TextBlock { Text = "Diesen PC freigeben", FontWeight = FontWeight.SemiBold }, _state } },
            },
        };

        _groupRow.Children.Add(Ui.Colored("Das Gerät gehört", "Mat.TextMuted", 12));
        _groupRow.Children.Add(_group);
        _unattendedId.Children.Add(Ui.Colored("ID dieses PCs für den unbeaufsichtigten Zugriff", "Mat.TextMuted", 12));
        _unattendedId.Children.Add(_unattendedIdText);
        var unattendedRow = new DockPanel
        {
            Children =
            {
                Ui.Docked(_unattended, Dock.Right),
                new StackPanel { Spacing = 2, Children = { new TextBlock { Text = "Unbeaufsichtigter Zugriff", FontWeight = FontWeight.SemiBold, FontSize = MatTokens.Type.FsLg }, _unattendedState } },
            },
        };

        return StartPage.Card(
            "monitor", "Diesen PC freigeben", "Zeig deinen Bildschirm jemandem, dem du die ID und das Kennwort gibst – er sieht ihn erst nach deinem Ja.",
            [
                serverRow,
                shareRow,
                _details,
                new Border { Margin = new Thickness(0, 10, 0, 0), Child = _hint },
                new Border { Margin = new Thickness(0, 10, 0, 0), Child = _message },
                Ui.Line(new Thickness(0, 22, 0, 18)),
                unattendedRow,
                new Border { Margin = new Thickness(0, 8, 0, 0), Child = _unattendedHint },
                new Border { Margin = new Thickness(0, 12, 0, 0), Child = _groupRow },
                new Border { Margin = new Thickness(0, 12, 0, 0), Child = _unattendedId },
                new Border { Margin = new Thickness(0, 8, 0, 0), Child = _progress },
                new Border { Margin = new Thickness(0, 10, 0, 0), Child = _unattendedMessage },
            ]);
    }

    // ---- state ----

    private void OnShareChanged() => Ui.Post(ShowShare);

    private void OnSettingsChanged(object? sender, AppSettings settings) => Ui.Post(() =>
    {
        ShowShare();
        ShowUnattended();
        ShowServers();
    });

    /// <summary>Shows everything again: the servers, the share, "Unbeaufsichtigter Zugriff".</summary>
    public void Refresh()
    {
        ShowServers();
        ShowShare();
        ShowUnattended();
        _ = LoadGroupsAsync();
        _ = ShowUnattendedStatusAsync();
    }

    private void ShowServers()
    {
        var accounts = DeskServers.Accounts().OrderBy(account => account.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var settings = SettingsService.Get();
        var running = ShareThisPc.State.ServerId;
        var chosen = running ?? Server?.Id ?? settings.ShareServerId ?? DeskServers.Default()?.Id;
        _updating = true;
        try
        {
            if (!_server.ItemsSource?.Cast<DeskServerAccount>().Select(account => account.Id).SequenceEqual(accounts.Select(account => account.Id)) ?? true)
            {
                _server.ItemsSource = accounts;
            }

            _server.SelectedItem = accounts.FirstOrDefault(account => account.Id == chosen) ?? accounts.FirstOrDefault();
        }
        finally
        {
            _updating = false;
        }
    }

    /// <summary>The attended share: the switch, the pill, ID and password, the words under them.</summary>
    private void ShowShare()
    {
        var state = ShareThisPc.State;
        var allowed = !AccessPolicy.IsSharingDisabled;
        var any = DeskServers.Accounts().Count > 0;
        _updating = true;
        try
        {
            _share.IsChecked = state.IsOn;
        }
        finally
        {
            _updating = false;
        }

        _share.IsEnabled = allowed && any && !_busy;
        _server.IsEnabled = !state.IsOn && !_busy;
        _server.IsVisible = any;
        var showCode = state.IsOn && state.DeskId is not null;
        _details.IsVisible = true;
        _id.Text = showCode ? state.FormattedId : "––– ––– –––";
        _password.Text = showCode ? string.Join(' ', state.Password.ToCharArray()) : "– – – – – –";
        _id.Use(TextBlock.ForegroundProperty, showCode ? "Mat.Text" : "Mat.TextFaint");
        _password.Use(TextBlock.ForegroundProperty, showCode ? "Mat.Text" : "Mat.TextFaint");
        _copyId.IsEnabled = _copyPassword.IsEnabled = _newPassword.IsEnabled = showCode;
        switch (state.Phase)
        {
            case SharePhase.Off:
                _state.Show("Aus", "lock", Tone.Muted);
                _hint.Text = !allowed
                    ? "Ein Administrator hat das Freigeben dieses PCs ausgeschaltet."
                    : !any
                        ? "ThixDesk braucht einen Server (Matgate, MatDesk oder MatRemote), über den es freigibt – trag ihn unter Einstellungen › Server ein."
                        : "Solange der Schalter an ist und ThixDesk läuft, steht hier die ID dieses PCs mit einem Kennwort. Wer beides kennt, kann fragen – und bekommt erst nach deinem Ja etwas zu sehen.";
                break;
            case SharePhase.Connecting:
                _state.Show("Verbinde …", "refresh", Tone.Info);
                _hint.Text = "";
                break;
            case SharePhase.Online:
                _state.Show("Bereit – wartet auf jemanden", "check", Tone.Success);
                _hint.Text = "Gib die ID und das Kennwort nur weiter, wenn du den anderen kennst. Jeder Zugriff wird bei dir erfragt; mit „Beenden“ in der roten Leiste beendest du eine Sitzung.";
                break;
            case SharePhase.Asking:
                _state.Show($"{state.Viewer} möchte zugreifen", "alert", Tone.Warning);
                _hint.Text = "Die Frage steht auf dem Bildschirm: „Zulassen“ oder „Ablehnen“.";
                break;
            case SharePhase.Watching:
                _state.Show($"{state.Viewer} sieht deinen Bildschirm", "eye", Tone.Danger);
                _hint.Text = "Ein roter Rahmen und eine Leiste zeigen das auf jedem Bildschirm. „Beenden“ in der Leiste beendet die Sitzung.";
                break;
            case SharePhase.Reconnecting:
                _state.Show("Verbindung unterbrochen", "refresh", Tone.Warning);
                _hint.Text = "ThixDesk verbindet sich wieder; die ID bleibt zwei Minuten deine.";
                break;
            default:
                _state.Show("Nicht möglich", "x-circle", Tone.Danger);
                _hint.Text = state.Problem ?? "Der Server hat diesen PC abgewiesen.";
                break;
        }

        _hint.IsVisible = _hint.Text.Length > 0;
    }

    /// <summary>The unattended access: what is set up, and what could be.</summary>
    private void ShowUnattended()
    {
        var state = UnattendedAccess.Current;
        var account = Server;
        var available = UnattendedAccess.IsAvailableHere;
        var allowed = !AccessPolicy.IsUnattendedDisabled && !AccessPolicy.IsSharingDisabled;
        _updating = true;
        try
        {
            _unattended.IsChecked = state is { ServerRemovalPending: false };
        }
        finally
        {
            _updating = false;
        }

        var on = _unattended.IsChecked == true;
        _unattended.IsEnabled = available && allowed && !_busy && (on || (account is { IsSignedIn: true } && state is null));
        _groupRow.IsVisible = !on && _group.ItemCount > 1;
        _unattendedId.IsVisible = on && state is not null;
        _unattendedIdText.Text = state is null ? "" : DeskApi.FormatId(state.DeskId);
        if (!available)
        {
            _unattendedState.Show("Nicht verfügbar", "x-circle", Tone.Muted);
            _unattendedHint.Text = "Den unbeaufsichtigten Zugriff gibt es für Windows (x64) und macOS.";
            return;
        }

        if (!allowed)
        {
            _unattendedState.Show("Gesperrt", "lock", Tone.Muted);
            _unattendedHint.Text = "Ein Administrator hat den unbeaufsichtigten Zugriff ausgeschaltet.";
            return;
        }

        if (state is { ServerRemovalPending: true })
        {
            _unattendedState.Show("Wird abgebaut", "refresh", Tone.Warning);
            _unattendedHint.Text = "Der Agent ist entfernt; der Server wurde nicht erreicht. ThixDesk versucht es beim nächsten Start noch einmal.";
            return;
        }

        if (on && state is not null)
        {
            var server = DeskServers.Find(state.ServerId);
            _unattendedState.Show("Eingerichtet", "check", Tone.Success);
            _unattendedHint.Text = $"Dieser PC ist über „{server?.Name ?? "den Server"}“ jederzeit erreichbar – ohne dass jemand davor sitzt: nur {(state.Assigned == DeviceAssignment.Group ? $"für die Gruppe „{state.GroupName}“" : "mit deinem Konto")}. Der Agent läuft als Dienst; sein Symbol im Infobereich zeigt, wenn jemand zusieht. Ausschalten entfernt ihn wieder.";
            return;
        }

        _unattendedState.Show("Aus", "lock", Tone.Muted);
        _unattendedHint.Text = account is null
            ? "Zuerst einen Server einrichten."
            : !account.IsSignedIn
                ? $"Zuerst bei „{account.Name}“ anmelden: Der PC wird auf dem Server deinem Konto zugeordnet."
                : "Dieser PC lässt sich dann von deinem Konto aus steuern, ohne dass jemand davor sitzt: auch bei gesperrtem Bildschirm und nach einem Neustart. Dazu richtet ThixDesk den Matgate-Agent als Dienst ein – das braucht Administratorrechte (Windows fragt, macOS fragt nach dem Kennwort).";
    }

    /// <summary>Asks the server whether it sees the agent (every twenty seconds while the panel is shown).</summary>
    private async Task ShowUnattendedStatusAsync()
    {
        _statusLoading?.Cancel();
        if (UnattendedAccess.Current is not { ServerRemovalPending: false } || _busy)
        {
            return;
        }

        var loading = _statusLoading = new CancellationTokenSource();
        try
        {
            var status = await UnattendedAccess.StatusAsync(askServer: true, loading.Token);
            if (loading.IsCancellationRequested || _busy)
            {
                return;
            }

            if (status.Problem is not null)
            {
                _unattendedState.Show("Eingerichtet", "alert", Tone.Warning);
                _unattendedMessage.Show(status.Problem, InfoSeverity.Warning);
            }
            else if (status.Online == true)
            {
                _unattendedState.Show("Eingerichtet – der Agent ist verbunden", "check", Tone.Success);
                _unattendedMessage.Hide();
            }
            else if (status.Online == false)
            {
                _unattendedState.Show("Eingerichtet – der Agent ist nicht verbunden", "alert", Tone.Warning);
                _unattendedMessage.Show("Der Server sieht den Agent im Moment nicht. Ist dieser PC aus oder offline? Läuft der Dienst „Matgate Agent“?", InfoSeverity.Warning);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task LoadGroupsAsync()
    {
        var account = Server;
        var choices = new List<GroupItem> { new(null, "Nur meinem Konto") };
        if (account is { IsSignedIn: true } && UnattendedAccess.IsAvailableHere && UnattendedAccess.Current is null)
        {
            try
            {
                choices.AddRange((await UnattendedAccess.GroupsAsync(account.Id)).Select(group => new GroupItem(group.Id, $"Der Gruppe „{group.Name}“")));
            }
            catch (BusinessException)
            {
                // an older server, or not reachable: the account alone
            }
        }

        _updating = true;
        try
        {
            var before = ChosenGroup;
            _group.ItemsSource = choices;
            _group.SelectedItem = choices.FirstOrDefault(choice => choice.Id == before) ?? choices[0];
        }
        finally
        {
            _updating = false;
        }

        _groupRow.IsVisible = UnattendedAccess.Current is null && choices.Count > 1;
    }

    // ---- the switches ----

    private async Task ToggleShareAsync()
    {
        _message.Hide();
        try
        {
            if (_share.IsChecked == true)
            {
                if (Server is not { } account)
                {
                    throw new BusinessException("Zuerst einen Server einrichten (Einstellungen › Server).");
                }

                _busy = true;
                _share.IsEnabled = false;
                await ShareThisPc.StartAsync(account.Id);
            }
            else
            {
                ShareThisPc.Stop();
            }
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            _busy = false;
            ShowShare();
        }
    }

    private async Task ToggleUnattendedAsync()
    {
        _unattendedMessage.Hide();
        var turnOn = _unattended.IsChecked == true;
        try
        {
            if (turnOn)
            {
                if (Server is not { } account)
                {
                    throw new BusinessException("Zuerst einen Server einrichten (Einstellungen › Server).");
                }

                var group = ChosenGroup;
                var who = group is null ? $"„{account.DisplayName.NullIfEmpty() ?? account.UserName.NullIfEmpty() ?? "deinem Konto"}“" : "den Mitgliedern der Gruppe";
                var agreed = await ConfirmDialog.AskAsync(Ui.WindowOf(this), "Unbeaufsichtigten Zugriff einrichten?",
                    $"Dieser PC ist danach über „{account.Name}“ jederzeit erreichbar, auch ohne dass jemand davor sitzt – nur für {who}. ThixDesk richtet dafür den Matgate-Agent als Dienst ein und fragt dazu nach Administratorrechten. Mit dem Schalter lässt es sich wieder ausschalten.",
                    "Einrichten");
                if (!agreed)
                {
                    return;
                }

                await RunBusyAsync(progress => UnattendedAccess.EnableAsync(account.Id, group, progress));
            }
            else
            {
                await RunBusyAsync(progress => UnattendedAccess.DisableAsync(progress));
            }
        }
        catch (BusinessException exception)
        {
            _unattendedMessage.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            ShowUnattended();
            _ = LoadGroupsAsync();
            _ = ShowUnattendedStatusAsync();
        }
    }

    private async Task RunBusyAsync(Func<Action<string>, Task<UnattendedStatus>> work)
    {
        _busy = true;
        _unattended.IsEnabled = false;
        _progress.IsVisible = true;
        try
        {
            var status = await work(text => Ui.Post(() => _progress.Text = text));
            if (status.Problem is not null && status.IsOn)
            {
                _unattendedMessage.Show(status.Problem, InfoSeverity.Warning);
            }
        }
        finally
        {
            _busy = false;
            _progress.IsVisible = false;
            _progress.Text = "";
        }
    }
}

internal static class StringExtensions
{
    public static string? NullIfEmpty(this string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
}

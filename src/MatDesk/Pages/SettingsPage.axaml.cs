using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MatCloud.Contract;
using MatDesktop;
using MatDesk.Controls;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;
using MatDesk.Dialogs;

namespace MatDesk.Pages;

/// <summary>
/// The settings of this computer in tabs. Every change goes through the business layer (SettingsService, AutostartService,
/// DeskServers, UpdateService), which checks values and policies; an error is shown at its field or above the
/// tabs. A configuration locked by the organisation (<see cref="AccessPolicy.IsConfigurationLocked"/>) is shown read-only.
/// </summary>
public partial class SettingsPage : UserControl
{
    public const string GeneralTab = "general";
    public const string SessionsTab = "sessions";
    public const string ServersTab = "servers";
    public const string ProfilesTab = "profiles";
    public const string CloudTab = "cloud";
    public const string UpdatesTab = "updates";
    public const string AdvancedTab = "advanced";
    public const string UsbTab = "usb";

    private bool _isLoading;
    private CancellationTokenSource? _browserSignIn;
    private string? _browserAddress;
    private UpdateManifest? _availableUpdate;

    public SettingsPage()
    {
        InitializeComponent();
        PolicyText.Text = T(@"Administratoren können MatDesk per Richtlinie einschränken (LockConfiguration, DisableCloud, DisableUpdates, DisableServers) – unter Windows in HKLM\SOFTWARE\Policies\MatDesk, unter macOS per Konfigurationsprofil info.schmoldt.matdesk.desktop.",
            @"Administrators can restrict MatDesk by policy (LockConfiguration, DisableCloud, DisableUpdates, DisableServers) – on Windows in HKLM\SOFTWARE\Policies\MatDesk, on macOS with the configuration profile info.schmoldt.matdesk.desktop.");
        UsbTabItem.Content = UsbPanel;
        AutostartSwitch.IsCheckedChanged += (_, _) => Apply(() =>
        {
            if (AutostartSwitch.IsChecked == true)
            {
                AutostartService.Enable(App.ExecutablePath);
            }
            else
            {
                AutostartService.Disable();
            }
        });
        LanguageRow.LanguageChanged += (_, language) => Apply(() => SettingsService.Update(settings => settings with { Language = language }));
        LanguageRow.RestartRequested += (_, _) => App.Instance.Restart();
        ThemeChoice.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { Theme = (ThemeChoice)Math.Max(0, ThemeChoice.SelectedIndex) }));
        OpenInChoice.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { OpenSessionIn = (OpenSessionIn)Math.Max(0, OpenInChoice.SelectedIndex) }));
        ConfirmCloseSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { ConfirmCloseSession = ConfirmCloseSwitch.IsChecked == true }));
        FullBarChoice.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { FullScreenBar = FullBarChoice.SelectedIndex == 1 ? "always" : "edge" }));
        StatusSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { ShowSessionStatus = StatusSwitch.IsChecked == true }));
        ClipboardSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { SessionClipboard = ClipboardSwitch.IsChecked == true }));
        SoundSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { SessionSound = SoundSwitch.IsChecked == true }));
        H264Switch.IsCheckedChanged += (_, _) => Apply(() =>
        {
            SettingsService.Update(settings => settings with { SessionH264 = H264Switch.IsChecked == true });
            H264StateText.Text = H264Codec.StateText;
        });
        PyrowaveSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { SessionPyrowave = PyrowaveSwitch.IsChecked == true }));
        FilesSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { SessionFiles = FilesSwitch.IsChecked == true }));
        AskRememberSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { AskToRemember = AskRememberSwitch.IsChecked == true }));
        SyncServersSwitch.IsCheckedChanged += (_, _) => Apply(() => CloudSyncService.SetParts(SyncServersSwitch.IsChecked == true, SyncFavoritesSwitch.IsChecked == true));
        SyncFavoritesSwitch.IsCheckedChanged += (_, _) => Apply(() => CloudSyncService.SetParts(SyncServersSwitch.IsChecked == true, SyncFavoritesSwitch.IsChecked == true));
        CheckUpdatesSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { CheckForUpdates = CheckUpdatesSwitch.IsChecked == true }));
        AutoInstallSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { InstallUpdatesAutomatically = AutoInstallSwitch.IsChecked == true }));

        UpdateCoordinator.Checked += (_, result) => ShowUpdateResult(result);
        Ui.WhileShown(this, Subscribe, Unsubscribe, Load);
        Load();
    }

    /// <summary>The tab "Profile" is the one shown (a closed profile form tells its message there).</summary>
    public bool IsProfilesTabShown => Tabs.SelectedItem == ProfilesTabItem;

    /// <summary>Einstellungen › USB (step 14 B; tests).</summary>
    public UsbSettingsPanel UsbPanel { get; } = new();

    /// <summary>A sign-in in the browser is waiting for its confirmation (the main window stays open meanwhile).</summary>
    public bool IsSigningInInBrowser => _browserSignIn is not null;

    public void SelectTab(string tab) => Tabs.SelectedItem = tab switch
    {
        SessionsTab => SessionsTabItem,
        UsbTab => UsbTabItem,
        ServersTab => ServersTabItem,
        ProfilesTab => ProfilesTabItem,
        CloudTab => CloudTabItem,
        UpdatesTab => UpdatesTabItem,
        AdvancedTab => AdvancedTabItem,
        _ => GeneralTabItem,
    };

    private void Subscribe()
    {
        SettingsService.Changed += OnSettingsChanged;
        CloudSyncService.StatusChanged += OnCloudStatus;
    }

    private void Unsubscribe()
    {
        SettingsService.Changed -= OnSettingsChanged;
        CloudSyncService.StatusChanged -= OnCloudStatus;
    }

    private void OnSettingsChanged(object? sender, AppSettings settings) => Ui.Post(Load);

    private void OnCloudStatus(object? sender, SyncStatus status) => Ui.Post(LoadCloud);

    /// <summary>Shows the stored settings (again after every change, also from the tray or the sidebar).</summary>
    private void Load()
    {
        _isLoading = true;
        try
        {
            var settings = SettingsService.Get();
            var locked = AccessPolicy.IsConfigurationLocked;
            if (locked)
            {
                PolicyNote.Show(T("Von deiner Organisation festgelegt: die Einstellungen sind gesperrt (Richtlinie LockConfiguration). Du kannst sie ansehen, aber nicht ändern.",
                    "Set by your organization: the settings are locked (policy LockConfiguration). You can view them but not change them."), InfoSeverity.Info);
            }
            else if (AccessPolicy.AreUpdatesDisabled || AccessPolicy.AreServersDisabled || AccessPolicy.IsCloudDisabled)
            {
                PolicyNote.Show(T("Von deiner Organisation festgelegt: was eine Richtlinie bestimmt, ist hier ausgeschaltet.", "Set by your organization: what a policy decides is turned off here."), InfoSeverity.Info);
            }
            else
            {
                PolicyNote.Hide();
            }

            AutostartSwitch.IsChecked = AutostartService.IsEnabled();
            AutostartSwitch.IsEnabled = AutostartService.IsSupported && !locked;
            ThemeChoice.SelectedIndex = (int)settings.Theme;
            LanguageRow.Show(settings.Language);
            OpenInChoice.SelectedIndex = (int)settings.OpenSessionIn;
            ConfirmCloseSwitch.IsChecked = settings.ConfirmCloseSession;
            StatusSwitch.IsChecked = settings.ShowSessionStatus;
            ClipboardSwitch.IsChecked = settings.SessionClipboard;
            SoundSwitch.IsChecked = settings.SessionSound;
            FilesSwitch.IsChecked = settings.SessionFiles;
            AskRememberSwitch.IsChecked = settings.AskToRemember;
            H264Switch.IsChecked = settings.SessionH264;
            H264Switch.IsEnabled = H264Codec.IsSupported && !locked;
            H264StateText.Text = H264Codec.StateText;
            PyrowaveSwitch.IsChecked = settings.SessionPyrowave;
            PyrowaveSwitch.IsEnabled = !locked;
            FullBarChoice.SelectedIndex = settings.FullScreenBar == "always" ? 1 : 0;
            SyncServersSwitch.IsChecked = settings.Cloud.SyncServers;
            SyncFavoritesSwitch.IsChecked = settings.Cloud.SyncFavorites;
            CheckUpdatesSwitch.IsChecked = settings.CheckForUpdates;
            AutoInstallSwitch.IsChecked = settings.InstallUpdatesAutomatically;
            foreach (var control in new Control[]
                     {
                         ThemeChoice, LanguageRow, OpenInChoice, ConfirmCloseSwitch, StatusSwitch, FullBarChoice, ResetButton, AskRememberSwitch,
                     })
            {
                control.IsEnabled = !locked;
            }

            InstalledVersionText.Text = MatVersion.Value(AppInfo.Version, AppInfo.Channel);
            ChannelText.Text = AppInfo.Channel switch
            {
                "release" => T("Release (Branch main)", "Release (branch main)"),
                "nightly" => T("Nightly (Branch dev)", "Nightly (branch dev)"),
                _ => T("Lokaler Build – keine Updates", "Local build – no updates"),
            };
            LastCheckText.Text = UpdateService.LastCheck is { } last ? Formats.When(last) : "–";
            CheckUpdateButton.IsEnabled = UpdateService.CanUpdate;
            CheckUpdatesSwitch.IsEnabled = AutoInstallSwitch.IsEnabled = UpdateService.CanUpdate && !locked;
            LauncherManagedCard.IsVisible = LauncherLink.IsManaged;

            DataFolderRow.Description = AppPaths.DataDirectory;
            LoadCloud();
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void LoadCloud()
    {
        var cloud = SettingsService.Get().Cloud;
        var status = CloudSyncService.Status;
        CloudLogin.IsVisible = !cloud.IsConnected;
        CloudConnected.IsVisible = cloud.IsConnected;
        CloudLogin.IsEnabled = !AccessPolicy.IsCloudDisabled;
        if (AccessPolicy.IsCloudDisabled)
        {
            CloudMessage.Show(T("Von deiner Organisation festgelegt: der Abgleich mit der MatCloud ist ausgeschaltet (Richtlinie DisableCloud).",
                "Set by your organization: syncing with MatCloud is turned off (policy DisableCloud)."), InfoSeverity.Warning);
        }
        else if (status.State == CloudState.SignedOut)
        {
            CloudMessage.Show(status.Message, InfoSeverity.Warning);
        }

        if (!cloud.IsConnected)
        {
            if (string.IsNullOrEmpty(ServerUrlBox.Text))
            {
                ServerUrlBox.Text = cloud.ServerUrl.Length > 0 ? cloud.ServerUrl : CloudSyncService.DefaultServerUrl;
            }

            if (string.IsNullOrEmpty(UserNameBox.Text))
            {
                UserNameBox.Text = cloud.UserName;
            }

            if (string.IsNullOrEmpty(DeviceNameBox.Text))
            {
                DeviceNameBox.Text = cloud.DeviceName.Length > 0 ? cloud.DeviceName : AppInfo.MachineName;
            }

            return;
        }

        ServerUrlBox.Text = cloud.ServerUrl; // not shown now: after signing out the sign-in starts with it
        CloudServerText.Text = cloud.ServerUrl;
        CloudAccountText.Text = cloud.DisplayName.Length > 0 && cloud.DisplayName != cloud.UserName ? $"{cloud.DisplayName} ({cloud.UserName})" : cloud.UserName;
        CloudDeviceText.Text = cloud.DeviceName;
        CloudStateText.Text = status.Message;
        CloudLastSyncText.Text = status.LastSync is { } last ? Formats.When(last) : "–";
    }

    private void Apply(Action change)
    {
        if (_isLoading)
        {
            return;
        }

        try
        {
            FormErrors.ShowError(this, null, "");
            PageMessage.Hide();
            change();
        }
        catch (BusinessException exception)
        {
            ShowError(exception.Message, exception.Field);
            Load();
        }
    }

    private void ShowError(string message, string? field)
    {
        if (!FormErrors.ShowError(this, field, message))
        {
            PageMessage.Show(message, InfoSeverity.Error);
        }
    }

    private async void OnResetClick(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Einstellungen zurücksetzen?", "Reset settings?"),
                T("Erscheinungsbild, Sitzungen und Updates gehen auf den Anfang. Die Server und ihre Anmeldungen bleiben.",
                    "Appearance, sessions and updates go back to the start. The servers and their sign-ins stay."),
                T("Zurücksetzen", "Reset"), isDestructive: true))
        {
            return;
        }

        Apply(() =>
        {
            SettingsService.Update(_ => new AppSettings());
            PageMessage.Show(T("Die Einstellungen sind zurückgesetzt.", "The settings have been reset."), InfoSeverity.Success);
        });
    }

    /// <summary>The licence text of Cisco's decoder stands on the About page (with the notice).</summary>
    private void OnH264LicenseClick(object? sender, RoutedEventArgs e)
    {
        if (Ui.WindowOf(this) is MainWindow window)
        {
            window.ShowAbout();
        }
    }

    private void OnOpenDataFolderClick(object? sender, RoutedEventArgs e) => Ui.OpenExternal(AppPaths.DataDirectory);

    private void OnOpenLogFolderClick(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.LogDirectory);
        Ui.OpenExternal(AppPaths.LogDirectory);
    }

    // ---------------------------------------------------------------------------------------------------------------- Cloud

    /// <summary>The first way: MatCloud shows a code, the browser opens, the person confirms it there; MatDesk waits (Abbrechen ends it).</summary>
    private async void OnBrowserConnectClick(object? sender, RoutedEventArgs e)
    {
        if (_browserSignIn is not null)
        {
            return;
        }

        CloudMessage.Hide();
        FormErrors.ShowError(this, null, "");
        _browserSignIn = new CancellationTokenSource();
        ServerUrlBox.IsEnabled = DeviceNameBox.IsEnabled = BrowserConnectButton.IsEnabled = ShowPasswordSignInButton.IsEnabled = false;
        try
        {
            if (await CloudSyncService.ConnectInBrowserAsync(ServerUrlBox.Text ?? "", DeviceNameBox.Text ?? "", start => Ui.Post(() => ShowBrowserCode(start)),
                    Ui.OpenExternal, _browserSignIn.Token))
            {
                CloudMessage.Show(T("Verbunden. Deine Server und Favoriten werden jetzt mit der MatCloud abgeglichen (ohne Anmeldungen und Kennwörter).", "Connected. Your servers and favorites are now synced with MatCloud (without sign-ins and passwords)."), InfoSeverity.Success);
            }
        }
        catch (BusinessException exception)
        {
            if (!FormErrors.ShowError(this, exception.Field, exception.Message))
            {
                CloudMessage.Show(exception.Message, InfoSeverity.Error);
            }
        }
        finally
        {
            _browserSignIn.Dispose();
            _browserSignIn = null;
            ServerUrlBox.IsEnabled = DeviceNameBox.IsEnabled = BrowserConnectButton.IsEnabled = ShowPasswordSignInButton.IsEnabled = true;
            ShowSignInWay(password: false);
            LoadCloud();
        }
    }

    /// <summary>The code of a started sign-in in the browser, big, with the hint to confirm it there.</summary>
    internal void ShowBrowserCode(DeviceLinkStart start)
    {
        _browserAddress = start.VerificationUrl;
        BrowserCodeText.Text = start.Code;
        BrowserSignIn.IsVisible = PasswordSignIn.IsVisible = false;
        BrowserCode.IsVisible = true;
        FocusAfterLayout(CancelLinkButton);
    }

    /// <summary>The way to sign in: in the browser (first) or with user name and password (second).</summary>
    internal void ShowSignInWay(bool password)
    {
        BrowserCode.IsVisible = false;
        BrowserSignIn.IsVisible = !password;
        PasswordSignIn.IsVisible = password;
    }

    private void OnShowPasswordSignInClick(object? sender, RoutedEventArgs e)
    {
        ShowSignInWay(password: true);
        FocusAfterLayout(string.IsNullOrEmpty(UserNameBox.Text) ? UserNameBox : PasswordBox);
    }

    private void OnShowBrowserSignInClick(object? sender, RoutedEventArgs e)
    {
        ShowSignInWay(password: false);
        FocusAfterLayout(BrowserConnectButton);
    }

    /// <summary>A control that has just become visible takes the focus once it is laid out (before that it cannot).</summary>
    private static void FocusAfterLayout(Control control) =>
        Dispatcher.UIThread.Post(() => control.Focus(NavigationMethod.Tab), DispatcherPriority.Loaded);

    private void OnOpenLinkClick(object? sender, RoutedEventArgs e)
    {
        if (_browserAddress is not null)
        {
            Ui.OpenExternal(_browserAddress);
        }
    }

    private void OnCancelLinkClick(object? sender, RoutedEventArgs e) => _browserSignIn?.Cancel();

    /// <summary>The second way: user name and password of a local account of MatCloud.</summary>
    private async void OnConnectClick(object? sender, RoutedEventArgs e)
    {
        ConnectButton.IsEnabled = false;
        CloudMessage.Hide();
        try
        {
            FormErrors.ShowError(this, null, "");
            await CloudSyncService.ConnectAsync(ServerUrlBox.Text ?? "", UserNameBox.Text ?? "", PasswordBox.Text ?? "", DeviceNameBox.Text ?? "");
            PasswordBox.Text = "";
            CloudMessage.Show(T("Verbunden. Deine Server und Favoriten werden jetzt mit der MatCloud abgeglichen (ohne Anmeldungen und Kennwörter).", "Connected. Your servers and favorites are now synced with MatCloud (without sign-ins and passwords)."), InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            if (!FormErrors.ShowError(this, exception.Field, exception.Message))
            {
                CloudMessage.Show(exception.Message, InfoSeverity.Error);
            }
        }
        finally
        {
            ConnectButton.IsEnabled = true;
            LoadCloud();
        }
    }

    private void OnSyncNowClick(object? sender, RoutedEventArgs e) => CloudSyncService.Kick();

    private void OnOpenCloudClick(object? sender, RoutedEventArgs e) => Ui.OpenExternal(SettingsService.Get().Cloud.ServerUrl);

    private async void OnDisconnectClick(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Von der Cloud abmelden?", "Sign out of the cloud?"),
                T("Dieser Computer wird aus deinem Cloud-Konto entfernt und gleicht nicht mehr ab. Die Server und Favoriten auf diesem Computer bleiben erhalten.",
                    "This computer is removed from your cloud account and no longer syncs. The servers and favorites on this computer are kept."),
                T("Abmelden", "Sign out"), isDestructive: true))
        {
            return;
        }

        await CloudSyncService.DisconnectAsync();
        CloudMessage.Show(T("Abgemeldet.", "Signed out."), InfoSeverity.Info);
        LoadCloud();
    }

    // ---------------------------------------------------------------------------------------------------------------- Updates

    private async void OnCheckUpdateClick(object? sender, RoutedEventArgs e)
    {
        CheckUpdateButton.IsEnabled = false;
        try
        {
            ShowUpdateResult(await UpdateCoordinator.CheckAsync());
        }
        catch (BusinessException exception)
        {
            UpdateMessage.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            CheckUpdateButton.IsEnabled = UpdateService.CanUpdate;
            LastCheckText.Text = UpdateService.LastCheck is { } last ? Formats.When(last) : "–";
        }
    }

    private void ShowUpdateResult(UpdateCheckResult result)
    {
        _availableUpdate = result.Manifest;
        InstallUpdateButton.IsVisible = result is { IsUpdateAvailable: true, CanInstall: true }; // else the message names the way
        UpdateMessage.Show(result.Message, result.HasFailed ? InfoSeverity.Warning : result.IsUpdateAvailable ? InfoSeverity.Success : InfoSeverity.Info);
    }

    private async void OnInstallUpdateClick(object? sender, RoutedEventArgs e)
    {
        if (_availableUpdate is null)
        {
            return;
        }

        InstallUpdateButton.IsEnabled = CheckUpdateButton.IsEnabled = false;
        UpdateProgress.IsVisible = true;
        try
        {
            await UpdateCoordinator.InstallAsync(_availableUpdate, new Progress<double>(value => UpdateProgress.Value = value));
        }
        catch (Exception exception) when (exception is BusinessException or HttpRequestException or IOException)
        {
            UpdateMessage.Show(F("Das Update ist fehlgeschlagen: {0}", "The update failed: {0}", exception.Message), InfoSeverity.Error);
            InstallUpdateButton.IsEnabled = CheckUpdateButton.IsEnabled = true;
            UpdateProgress.IsVisible = false;
        }
    }

    /// <summary>An app MatLauncher keeps up to date: its page in the launcher (MatLauncher docs/MANAGED-APPS.md).</summary>
    private void OnShowInLauncherClick(object? sender, RoutedEventArgs e) => LauncherLink.ShowInLauncher();

    private void OnReleasePageClick(object? sender, RoutedEventArgs e) => Ui.OpenExternal(UpdateService.ReleasePageUrl(AppInfo.IsLocalBuild ? "release" : AppInfo.Channel));
}

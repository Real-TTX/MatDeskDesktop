using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using Mat.Remote.Contracts.Desk;
using MatDesktop;
using MatDesk.Core.Business;
using MatDesk.Core.Models;
using MatDesk.Core.Infrastructure;
using MatDesk.Pages;

namespace MatDesk;

/// <summary>
/// "MatDesk --snapshot &lt;folder&gt;": draws the windows of MatDesk into PNG files without a screen (Avalonia headless with Skia, the
/// real windows, themes and fonts of the machine), in light and dark, at 1x and their natural size – the pictures of docs/images and of
/// MatLauncher's store, in MatDesktop's look. It works in a temporary data folder (Program sets it) filled with <see cref="SampleData"/>
/// (two servers, the built-in master and the computers that wait on one of them), with a pinned clock, version 1.0.0 on the release channel and a fixed
/// computer name. No real session, tray icon, registry value, network or update check is touched.
/// </summary>
internal static class Snapshot
{
    public const string Argument = "--snapshot";

    /// <summary>"--language en" draws the pictures in English (German without it).</summary>
    public const string LanguageArgument = "--language";

    /// <summary>"--only session" draws only the pictures of a session (a look at a change of the viewer in seconds).</summary>
    public const string OnlyArgument = "--only";

    /// <summary>What every picture shows as version, channel and computer.</summary>
    public const string Version = "1.0.0";

    public const string Channel = "release";

    public const string MachineName = "ANNA-PC";

    /// <summary>"Now" in every picture (local time): Thursday, 12 November 2026, 14:32.</summary>
    public static readonly DateTimeOffset Moment = new(new DateTime(2026, 11, 12, 14, 32, 0, DateTimeKind.Local));

    private const string ProgramFolder = @"C:\Users\Anna\AppData\Local\Programs\MatDesk";
    private const string DataFolder = @"C:\Users\Anna\AppData\Local\MatDesk";

    private static readonly string[] Themes = ["light", "dark"];

    private static readonly string[] SettingsTabs = [SettingsPage.GeneralTab, SettingsPage.SessionsTab, SettingsPage.ServersTab, SettingsPage.CloudTab, SettingsPage.UpdatesTab, SettingsPage.AdvancedTab];

    private static readonly string[] SessionPictures = ["session-bar", "session-bar-view", "session-bar-clipboard", "session-bar-display", "session-bar-more", "session-window", "session-bar-fullscreen"];

    private static readonly string[] ThemedPictures =
    [
        "setup-welcome", "setup-options", "setup-progress", "setup-finish", "setup-update", "setup-uninstall",
        "main-start", "main-start-computers", "main-start-options", "main-start-incoming", "main-start-invite", "main-server-form", "main-server-form-master",
        .. SettingsTabs.Select(tab => $"main-settings-{tab}"),
        "main-about", "main-folded", "toast",
        "share-question-anonymous", "share-bar-anonymous", "session-anonymous", "session-time-limit",
        .. SessionPictures,
    ];

    /// <summary>Every file a snapshot writes (the tray icons are the same in both themes).</summary>
    public static IReadOnlyList<string> FileNames { get; } =
    [
        .. ThemedPictures.SelectMany(name => Themes.Select(theme => $"{name}-{theme}.png")),
        "tray-icon-windows.png", "tray-icon-windows-running.png", "tray-icon-macos.png", "tray-icon-macos-running.png",
    ];

    /// <summary>True while the pictures are drawn (a page shows the state of a service that does not run here, e.g. Remote listening).</summary>
    public static bool IsDrawing { get; private set; }

    /// <summary>The command: sets Avalonia up headless, draws every picture into the folder, ends with 0 (all written) or 1.</summary>
    public static int Run(string[] args)
    {
        var index = Array.IndexOf(args, Argument);
        if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"Usage: MatDesk {Argument} <folder>");
            return 2;
        }

        var folder = Path.GetFullPath(args[index + 1]);
        // the pictures are German (docs/images) unless "--language en" asks for the English ones, whatever the language of the machine
        var language = Array.IndexOf(args, LanguageArgument) is var at and >= 0 && at + 1 < args.Length ? MatDesktop.MatLanguage.Normalize(args[at + 1]) ?? MatDesktop.MatLanguage.German : MatDesktop.MatLanguage.German;
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        AvaloniaSynchronizationContext.InstallIfNeeded();
        App.ApplyLanguage(language);

        int exitCode;
        try
        {
            var only = Array.IndexOf(args, OnlyArgument) is var from and >= 0 && from + 1 < args.Length ? args[from + 1] : null;
            var report = Render(folder, only);
            foreach (var file in report.Written)
            {
                Console.WriteLine($"written  {Path.Combine(folder, file)}");
            }

            foreach (var (file, reason) in report.Skipped)
            {
                Console.WriteLine($"skipped  {file}: {reason}");
            }

            exitCode = only is not null || report.Written.Count + report.Skipped.Count == FileNames.Count ? 0 : 1;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Snapshot failed: {exception}");
            exitCode = 1;
        }

        // The temporary data folder goes again.
        SettingsStore.Reset();
        try
        {
            Directory.Delete(AppPaths.DataDirectory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        return exitCode;
    }

    /// <summary>
    /// Draws every picture into <paramref name="folder"/> (Avalonia must run headless, the data folder must be a fresh
    /// one: the command and the UI tests take care of both). Existing files of the same names are replaced.
    /// </summary>
    public static SnapshotReport Render(string folder, string? only = null)
    {
        Directory.CreateDirectory(folder);
        var report = new SnapshotReport();
        var previousTheme = Application.Current!.RequestedThemeVariant;
        using (Isolate())
        {
            SettingsStore.Reset();
            // the setting Language is the one the pictures are drawn in (the row shows it chosen, without "Restart now")
            SettingsService.Update(settings => settings with { Language = MatDesktop.MatLanguage.Setting });
            SampleData.Create();
            foreach (var theme in Themes)
            {
                Application.Current.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
                RenderSessions(folder, theme, report);
                if (only == "session")
                {
                    continue;
                }

                RenderSetup(folder, theme, report);
                RenderMainWindow(folder, theme, report);
                RenderToast(folder, theme, report);
                RenderAnonymous(folder, theme, report);
            }

            if (only is null)
            {
                RenderTrayIcons(folder, report);
            }
        }

        Application.Current.RequestedThemeVariant = previousTheme;
        return report;
    }

    private static void RenderSetup(string folder, string theme, SnapshotReport report)
    {
        foreach (var page in Enum.GetValues<SetupSnapshotPage>())
        {
            var name = $"setup-{page.ToString().ToLowerInvariant()}";
            if (!OperatingSystem.IsWindows())
            {
                report.Skipped.Add(($"{name}-{theme}.png", "the setup assistant exists on Windows only (macOS: the app bundle and the dmg)"));
                continue;
            }

            RenderSetupPage(folder, $"{name}-{theme}.png", page, report);
        }
    }

    /// <summary>
    /// One page of the setup with fixed values (MatSetupWindow, MatDeskSetup.Create): nothing is installed, removed or asked
    /// from the system. Progress shows the steps of an installation two thirds along (the running bar would show wherever its
    /// animation happens to be), Finish the end of one that worked.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RenderSetupPage(string folder, string file, SetupSnapshotPage page, SnapshotReport report)
    {
        // An update brings 1.0.0 over 0.9.0; the uninstall removes the installed 1.0.0.
        var installed = page == SetupSnapshotPage.Update ? "0.9.0" : Version;
        var hold = new TaskCompletionSource();
        var window = Setup.MatDeskSetup.Create(page == SetupSnapshotPage.Uninstall, page == SetupSnapshotPage.Update, installed, ProgramFolder, async run =>
        {
            if (page != SetupSnapshotPage.Progress)
            {
                return;
            }

            run.Progress.Report(new MatSetupReport($"Installiere MatDesk nach {ProgramFolder}", MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport("Programmdatei kopiert", MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport("Startmenü-Eintrag angelegt", MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport("Autostart bei der Windows-Anmeldung eingerichtet", MatSetupStepState.Running, 65));
            await hold.Task;
        });
        window.Show();
        Settle(window);
        if (page == SetupSnapshotPage.Options)
        {
            window.GoTo(MatSetupStepKind.Options);
        }
        else if (page is SetupSnapshotPage.Progress or SetupSnapshotPage.Finish)
        {
            _ = window.RunAsync();
        }

        Settle(window);
        Save(window, folder, file, report);
        hold.TrySetResult();
        Settle(window);
        window.Close();
    }

    private static void RenderMainWindow(string folder, string theme, SnapshotReport report)
    {
        var settings = SettingsService.Get();
        var window = new MainWindow();
        window.ShowFromTray();
        window.Width = settings.WindowWidth;
        window.Height = settings.WindowHeight;

        // The start page is shown wide, as it is on a desktop: both directions side by side (below 720 pixels of page they stand one under the other).
        window.Width = 1560;
        window.Height = 1080;

        // Start: the waiting sessions come from the sample server; this computer is shared (its fixed ID and a password), nobody is in yet.
        ShareThisPc.UseSampleState(new ShareState(SharePhase.Online, SampleData.OfficeServerId, "Support Büro", "desk.example.com", "482195307", "x7k2pq", null, null) { IdIsFixed = true, IdKeptDays = 90 });
        window.ShowStart();
        window.StartPage.LoadSessionsAsync().GetAwaiter().GetResult();
        window.StartPage.Computers.LoadAsync().GetAwaiter().GetResult();
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-start-{theme}.png", report);

        // A narrower window: the two tiles one under the other, "Meine Computer" below over the whole width with its groups, notes and states - the waiting PCs, the devices of the account and the computers it remembered.
        window.Width = 1000;
        window.Height = 1000;
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-start-computers-{theme}.png", report);
        window.Width = 1560;
        window.Height = 1080;

        // "Optionen" of the left tile open under both tiles: the server of the share, what the one who watches may do besides, the unattended access.
        window.StartPage.Share.OptionsOpen = true;
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-start-options-{theme}.png", report);
        window.StartPage.Share.OptionsOpen = false;

        // ... somebody steers this computer and the user only watches another one: both directions at work, each in its own card.
        ShareThisPc.UseSampleState(new ShareState(SharePhase.Watching, SampleData.OfficeServerId, "Support Büro", "desk.example.com", "482195307", "x7k2pq", "Max Mustermann", null) { IdIsFixed = true, IdKeptDays = 90, ViewerMode = DeskModes.Control });
        window.StartPage.Mode.Choose(DeskModes.View);
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-start-incoming-{theme}.png", report);
        window.StartPage.Mode.Choose(DeskModes.Control);
        ShareThisPc.UseSampleState(null);
        window.ShowStart();
        Settle(window, waitLonger: true);

        // ... and with the invitation of "QuickDesk erstellen".
        window.StartPage.MakeInviteAsync("Frau Müller").GetAwaiter().GetResult();
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-start-invite-{theme}.png", report);

        window.Width = settings.WindowWidth;
        window.Height = settings.WindowHeight;

        // Einstellungen, every tab; the Server tab first with the servers, then the form of one.
        var settingsPage = window.SettingsPage;
        foreach (var tab in SettingsTabs)
        {
            window.ShowSettings(tab);

            // the data folder of a typical installation, not the temporary one of the pictures
            settingsPage.DataFolderRow.Description = OperatingSystem.IsMacOS() ? "/Users/anna/Library/Application Support/MatDesk" : DataFolder;

            Settle(window);
            Save(window, folder, $"main-settings-{tab}-{theme}.png", report);
        }

        window.ShowSettings(SettingsPage.ServersTab);
        window.ShowServerForm(SampleData.OfficeServerId);
        Settle(window);
        Save(window, folder, $"main-server-form-{theme}.png", report);
        window.GoBack();

        // the form of the built-in master: the address fixed, no "Entfernen"
        window.ShowServerForm(DeskServers.Master()!.Id);
        Settle(window);
        Save(window, folder, $"main-server-form-master-{theme}.png", report);
        window.GoBack();

        // The about page tells this machine's system and folder: the pictures show a typical installation instead.
        window.ShowAbout();
        var about = (AboutPage)window.CurrentPage!;
        about.SystemText.Text = OperatingSystem.IsMacOS()
            ? $"macOS 15.5 ({UpdateService.PlatformKey}), .NET 10.0.0"
            : $"Microsoft Windows 10.0.26100 ({UpdateService.PlatformKey}), .NET 10.0.0";
        about.DataText.Text = OperatingSystem.IsMacOS() ? "/Users/anna/Library/Application Support/MatDesk" : DataFolder;
        Settle(window);
        Save(window, folder, $"main-about-{theme}.png", report);

        window.ShowStart();
        window.ToggleSidebar();
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-folded-{theme}.png", report);
        window.ToggleSidebar();
        Settle(window);

        window.IsExiting = true;
        window.Close();
    }

    /// <summary>A session in the main window (steering, watching, each card of its bar open), in a window of its own and in full screen.</summary>
    private static void RenderSessions(string folder, string theme, SnapshotReport report)
    {
        var (picture, width, height) = Desktop(1600, 900);
        var before = SettingsService.Get();
        var window = new MainWindow();
        window.ShowFromTray();
        window.Width = 1280;
        window.Height = 800;
        var view = Running(DeskModes.Control);
        view.IsDocked = true;
        window.AddSessionTab(view);
        var second = new Sessions.SessionView(new DeskTarget(SampleData.OfficeServerId, "Support Büro", "731640258", "Kasse Hamburg"));
        second.PrepareSnapshot();
        second.IsDocked = true;
        window.AddSessionTab(second);
        window.ShowSession(view);
        Settle(window);
        Save(window, folder, $"session-bar-{theme}.png", report);
        foreach (var (name, button) in new[] { ("clipboard", view.ShareControls.Share), ("display", view.ConnectionControls.Connection), ("more", view.MoreButton) })
        {
            button.Flyout!.ShowAt(button);
            Settle(window);
            Save(window, folder, $"session-bar-{name}-{theme}.png", report);
            button.Flyout.Hide();
        }

        view.SnapshotRunning(DeskModes.View, picture, width, height);
        Settle(window);
        Save(window, folder, $"session-bar-view-{theme}.png", report);
        window.IsExiting = true;
        window.Close();
        // the window remembers its size when it closes: the other pictures are drawn in the size they had
        SettingsService.Remember(current => current with { WindowWidth = before.WindowWidth, WindowHeight = before.WindowHeight });

        var own = new Sessions.SessionWindow(Running(DeskModes.Control));
        own.Show();
        Settle(own);
        Save(own, folder, $"session-window-{theme}.png", report);
        own.WindowState = WindowState.FullScreen;
        Settle(own);
        Save(own, folder, $"session-bar-fullscreen-{theme}.png", report);
        own.CloseNow();

        Sessions.SessionView Running(string mode)
        {
            var session = new Sessions.SessionView(new DeskTarget(SampleData.OfficeServerId, "Support Büro", SampleData.MuellerDeskId, "MUELLER-PC"));
            session.PrepareSnapshot();
            session.SnapshotRunning(mode, picture, width, height);
            return session;
        }
    }

    /// <summary>A made-up desktop as the picture of the other computer: a wallpaper, a window, a task bar.</summary>
    private static (byte[] Bgrx, int Width, int Height) Desktop(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var at = (y * width + x) * 4;
                var (blue, green, red) = (170 - y * 60 / height, 110 + x * 50 / width, 60 + y * 50 / height);
                if (y > height - 44)
                {
                    (blue, green, red) = (48, 38, 34);
                }
                else if (x > 260 && x < 1080 && y > 130 && y < 640)
                {
                    (blue, green, red) = y < 170 ? (232, 228, 224) : (252, 251, 250);
                    if (y > 200 && y % 36 < 9 && x > 300 && x < 700 + y * 7 % 260)
                    {
                        (blue, green, red) = (205, 200, 196);
                    }
                }

                (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) = ((byte)blue, (byte)green, (byte)red, 255);
            }
        }

        return (pixels, width, height);
    }

    private static void RenderToast(string folder, string theme, SnapshotReport report)
    {
        var toast = MatNotification.Show("Support Büro", "Dieser Computer wurde auf dem Server abgemeldet – bitte neu anmelden.", isWarning: true);
        Settle(toast);
        Save(toast, folder, $"toast-{theme}.png", report);
        toast.Close();
        Settle(toast);
    }

    /// <summary>
    /// Step 13, anonymous connections: at this PC the question of an anonymous viewer ("ANONYME VERBINDUNG" on top, "Anonym", the 15 minutes) and the red bar with the countdown - in German, as
    /// a German system shows them -, and as the viewer the session without a sign-in with its pill "Anonym · noch 12:41" and its end after the 15 minutes. Nothing connects.
    /// </summary>
    private static void RenderAnonymous(string folder, string theme, SnapshotReport report)
    {
        var culture = System.Globalization.CultureInfo.CurrentUICulture;
        var clock = Share.AnonymousWords.Clock;
        System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
        Share.AnonymousWords.Clock = () => AppClock.UtcNow;
        var until = AppClock.UtcNow.AddMinutes(12).AddSeconds(41);
        try
        {
            var request = new Matgate.Agent.Desk.DeskRequest(DeskApi.AnonymousViewer, "MatDesk", false, CancellationToken.None) { Anonymous = true, Limit = DeskApi.AnonymousLimit };
            var dialog = new Share.AccessDialog(request, "desk.matcloud.info", AppInfo.DisplayName);
            dialog.Show();
            Settle(dialog);
            Save(dialog, folder, $"share-question-anonymous-{theme}.png", report);
            dialog.Close();

#pragma warning disable CS0618 // Avalonia marks the constructor of Screen as one for platforms: the picture is one.
            var screen = new Avalonia.Platform.Screen(1.0, new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 0, 1920, 1080), true);
#pragma warning restore CS0618
            var overlay = new Share.SessionOverlay(() => [screen], () => { }, product: AppInfo.DisplayName, endDescription: T("Sitzung beenden", "End session"), revoke: () => { });
            overlay.Show(DeskApi.AnonymousViewer, DeskModes.Control, anonymous: true, until: until);
            Settle(overlay.Bar!);
            Save(overlay.Bar!, folder, $"share-bar-anonymous-{theme}.png", report);
            overlay.Hide();

            var view = new Sessions.SessionView(new DeskTarget(SampleData.LabServerId, "Support Labor", SampleData.MuellerDeskId, "MUELLER-PC") { Anonymous = true });
            view.PrepareSnapshot();
            var window = new Window { Width = 1280, Height = 720, Content = view, Title = "MatDesk" };
            window.Use(Avalonia.Controls.Primitives.TemplatedControl.BackgroundProperty, "Mat.Surface");
            window.Show();
            view.SnapshotAnonymous(until);
            Settle(window);
            Save(window, folder, $"session-anonymous-{theme}.png", report);
            view.SnapshotTimeLimit();
            Settle(window);
            Save(window, folder, $"session-time-limit-{theme}.png", report);
            window.Close();
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = culture;
            Share.AnonymousWords.Clock = clock;
        }
    }

    /// <summary>
    /// The tray / menu bar icons at 64 px, as MatDesktop draws them (TRAY-02): the mark with the dot of the state – ready green,
    /// running in the accent – and on macOS the template image.
    /// </summary>
    private static void RenderTrayIcons(string folder, SnapshotReport report)
    {
        foreach (var (template, platform) in new[] { (false, "windows"), (true, "macos") })
        {
            foreach (var running in new[] { false, true })
            {
                var name = running ? $"tray-icon-{platform}-running.png" : $"tray-icon-{platform}.png";
                var state = running ? MatState.Custom("2 Sitzungen offen", "--mat-accent", MatStateMark.Dot) : MatState.Running;
                using var mark = Tray.TrayIcon.Mark(template);
                File.WriteAllBytes(Path.Combine(folder, name), MatTrayIcons.Png(mark, state, template));
                report.Written.Add(name);
            }
        }
    }

    /// <summary>Lets the dispatcher, the layout and the render timer run; longer for the background image decoding and animations.</summary>
    private static void Settle(TopLevel topLevel, bool waitLonger = false)
    {
        for (var round = 0; round < (waitLonger ? 40 : 8); round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(waitLonger ? 40 : 15);
        }

        Dispatcher.UIThread.RunJobs();
        topLevel.UpdateLayout();
    }

    private static void Save(TopLevel topLevel, string folder, string name, SnapshotReport report)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = topLevel.CaptureRenderedFrame() ?? throw new InvalidOperationException($"{name}: no frame was rendered");
        frame.Save(Path.Combine(folder, name));
        report.Written.Add(name);
    }

    /// <summary>Pins clock, version and computer name and keeps tokens, policies and autostart in memory.</summary>
    private static IDisposable Isolate()
    {
        IsDrawing = true;
        // the pictures show the built-in master as every MatDesk has it (SampleData.Server answers for it: no network)
        var master = DeskServers.MasterAddress;
        DeskServers.MasterAddress = DeskServers.MasterUrl;
        AppClock.Pin(Moment);
        AppInfo.Pin(Version, Channel, buildNumber: 0, MachineName);
        AutostartService.UseInMemoryEntry(true);
        TokenStore.UseMemoryForTests(true);
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        // the pictures show a computer without an agent, whatever is installed on the one that draws them
        Matgate.Agent.Install.ElevatedAgent.InstalledProgramForTests = () => Path.Combine(Path.GetTempPath(), "matdesk-no-agent", "matgate-agent");
        return new Restore(() =>
        {
            Matgate.Agent.Install.ElevatedAgent.InstalledProgramForTests = null;
            AccessPolicy.UsePolicyReaderForTests(null);
            TokenStore.UseMemoryForTests(false);
            AutostartService.UseInMemoryEntry(null);
            AppInfo.Pin(null);
            AppClock.Pin(null);
            DeskServers.MasterAddress = master;
            IsDrawing = false;
        });
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}

/// <summary>What a snapshot wrote (file names) and what it left out, with the reason.</summary>
internal sealed class SnapshotReport
{
    public List<string> Written { get; } = [];

    public List<(string File, string Reason)> Skipped { get; } = [];
}

/// <summary>The pages of the setup that "MatDesk --snapshot" draws (setup-welcome ... setup-uninstall).</summary>
internal enum SetupSnapshotPage
{
    Welcome,
    Options,
    Progress,
    Finish,
    Update,
    Uninstall,
}

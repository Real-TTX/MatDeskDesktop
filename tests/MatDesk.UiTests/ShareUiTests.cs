using Matgate.Agent.Install;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Mat.Remote.Contracts.Desk;
using MatDesk.Controls;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;
using MatDesk.Dialogs;
using MatDesk.Pages;
using MatDesk.Sharing;
using MatDesk.Tests;

namespace MatDesk.UiTests;

/// <summary>
/// "Diesen PC freigeben" on the start page, headless: the switch, ID and password, the question that stands on top of everything, the red bar while somebody
/// watches ("Beenden" ends the session), and "Unbeaufsichtigter Zugriff" with the question for what it does before it does it.
/// </summary>
public sealed partial class UiTests
{
    private static DeskServerAccount SignedInShareAccount(FakeShareServer server)
    {
        var account = Pump(DeskServers.SaveAsync(new DeskServerAccount { Name = "Büro", ServerUrl = server.Address.ToString().TrimEnd('/') }));
        var protectedToken = TokenStore.Save(account.Id.ToString("D"), FakeShareServer.UserToken, SecretKind.Server);
        SettingsService.UpdateServers(settings => settings with
        {
            Servers = [.. settings.Servers.Select(item => item.Id == account.Id ? item with { DeviceId = Guid.NewGuid(), ProtectedToken = protectedToken, UserName = "anna", DisplayName = "Anna Schmidt" } : item)],
        });
        return DeskServers.Require(account.Id);
    }

    /// <summary>A server account on the fake (an HTTP stand-in) that this computer is signed in to: the device token is the one the fake accepts.</summary>
    private static DeskServerAccount SignedInFake(FakeDeskServer fake)
    {
        DeskServers.HandlerForTests = () => fake;
        var account = Pump(DeskServers.SaveAsync(new DeskServerAccount { Name = "Support", ServerUrl = "https://matgate.test" }));
        var protectedToken = TokenStore.Save(account.Id.ToString("D"), FakeDeskServer.Token, SecretKind.Server);
        SettingsService.UpdateServers(settings => settings with
        {
            Servers = [.. settings.Servers.Select(item => item.Id == account.Id ? item with { DeviceId = FakeDeskServer.DeviceId, ProtectedToken = protectedToken, UserName = "anna", DisplayName = "Anna Schmidt" } : item)],
        });
        return DeskServers.Require(account.Id);
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [AvaloniaFact]
    public void Switching_the_share_on_shows_the_id_and_the_password_and_nobody_sees_anything_before_the_yes()
    {
        using var data = new TestData();
        ShareThisPc.RetryDelayForTests = TimeSpan.FromMilliseconds(20);
        ShareThisPc.PasswordForTests = () => "Abc234";
        var server = Pump(FakeShareServer.StartAsync());
        try
        {
            SignedInShareAccount(server);
            ShareCoordinator.Install();
            var window = Open();
            var panel = window.StartPage.Share;

            // Off: no ID, no password, a word and the way to switch it on.
            Assert.Equal("––– ––– –––", panel.IdText.Text);
            Assert.Equal("Aus", panel.ShareState.Text);
            Assert.False(panel.CopyPasswordButton.IsEnabled);
            Assert.False(panel.CopyButton.IsEnabled);
            Assert.False(ShareCoordinator.Overlay.IsShown);
            Save(window, "share-off");

            panel.ShareSwitch.IsChecked = true;
            WaitFor(() => ShareThisPc.State.Phase == SharePhase.Online, window);
            Assert.Equal("123 456 789", panel.IdText.Text);
            Assert.Equal("Abc234", panel.PasswordText.Text);
            Assert.Contains("Bereit", panel.ShareState.Text);
            Assert.False(panel.ServerChoice.IsEnabled, "the server cannot be changed while it is shared through it");
            Assert.True(panel.NewPasswordButton.IsEnabled);
            Assert.Contains("Erlaubt:", panel.FactsText);
            Assert.Contains(OperatingSystem.IsLinux() ? "Unbeaufsichtigt: " : "Unbeaufsichtigt: aus", panel.FactsText); // not to be had on Linux, and the tile says so
            Save(window, "share-on");

            // "Kopieren": ID and password at once (to hand them on), or one of them.
            Assert.True(panel.CopyButton.IsEnabled);
            Click(panel.CopyBothButton);
            WaitFor(() => Pump(window.Clipboard!.TryGetTextAsync(), window) == "ID: 123 456 789\nKennwort: Abc234", window);
            Click(panel.CopyIdButton);
            WaitFor(() => Pump(window.Clipboard!.TryGetTextAsync(), window) == "123456789", window);
            Click(panel.CopyPasswordButton);
            WaitFor(() => Pump(window.Clipboard!.TryGetTextAsync(), window) == "Abc234", window);

            // Somebody asks: the question is there (on top of every window), nothing is seen yet, no frame.
            Pump(server.HelloAsync("s1", viewer: "Max Mustermann", server: "Büro"));
            Pump(server.NextAnswerAsync());
            Pump(server.PasswordAsync("s1", "Abc234"));
            WaitFor(() => ShareCoordinator.Dialog is not null, window);
            var dialog = ShareCoordinator.Dialog!;
            Assert.True(dialog.Topmost);
            Assert.StartsWith("MatDesk", dialog.Title);
            Assert.Equal("Ablehnen", Avalonia.Automation.AutomationProperties.GetName(dialog.DeclineButton));
            Assert.True(dialog.DeclineButton.IsDefault, "the default is no");
            Assert.Equal("Anfrage", panel.ShareState.Text);
            Assert.Contains("möchte Ihren PC steuern", ToolTip.GetTip(panel.ShareState) as string);
            Assert.False(ShareCoordinator.Overlay.IsShown);
            Save(dialog, "share-question");

            // "Zulassen": the red bar says who sees the screen.
            Click(dialog.AllowButton);
            WaitFor(() => ShareCoordinator.Overlay.IsShown, window);
            Assert.Equal("Max Mustermann steuert Ihren PC", ShareCoordinator.Overlay.BarText);
            Assert.Equal("Wird gesteuert", panel.ShareState.Text);
            Assert.Equal("Max Mustermann steuert Ihren PC", ToolTip.GetTip(panel.ShareState));
            Assert.Equal(SharePhase.Watching, ShareThisPc.State.Phase);
            Assert.NotEmpty(ShareCoordinator.Overlay.Windows);
            Assert.All(ShareCoordinator.Overlay.Windows, overlay => Assert.True(overlay.Topmost));
            Assert.Contains("steuert den PC", TrayLines(), StringComparison.Ordinal);
            Assert.Equal("Jemand steuert deinen PC", MatDesk.Tray.TrayIcon.State.Word);

            // "Beenden" in the bar ends the session - not MatDesk, and the share stays on.
            var end = ShareCoordinator.Overlay.Windows.SelectMany(overlay => overlay.GetVisualDescendants().OfType<Button>()).Single(button => Avalonia.Automation.AutomationProperties.GetName(button) == "Sitzung beenden");
            Click(end);
            WaitFor(() => !ShareCoordinator.Overlay.IsShown, window);
            WaitFor(() => ShareThisPc.State.Phase == SharePhase.Online, window);
            Assert.Equal("123 456 789", panel.IdText.Text);

            // Off: ID and password are gone, the host is gone, and nothing is left on the screen.
            panel.ShareSwitch.IsChecked = false;
            WaitFor(() => ShareThisPc.State.Phase == SharePhase.Off, window);
            Assert.Equal("––– ––– –––", panel.IdText.Text);
            Assert.False(SettingsService.Get().ShareThisPc);
            window.Close();
        }
        finally
        {
            ShareCoordinator.Uninstall();
            Pump(server.DisposeAsync().AsTask());
        }
    }

    [AvaloniaFact]
    public void Declining_the_question_lets_nobody_in_and_shows_no_frame()
    {
        using var data = new TestData();
        ShareThisPc.RetryDelayForTests = TimeSpan.FromMilliseconds(20);
        ShareThisPc.PasswordForTests = () => "Abc234";
        var server = Pump(FakeShareServer.StartAsync());
        try
        {
            SignedInShareAccount(server);
            ShareCoordinator.Install();
            var window = Open();
            window.StartPage.Share.ShareSwitch.IsChecked = true;
            WaitFor(() => ShareThisPc.State.Phase == SharePhase.Online, window);

            Pump(server.HelloAsync("s1", viewer: "Max Mustermann"));
            Pump(server.NextAnswerAsync());
            Pump(server.PasswordAsync("s1", "Abc234"));
            WaitFor(() => ShareCoordinator.Dialog is not null, window);
            Click(ShareCoordinator.Dialog!.DeclineButton);

            var denied = Pump(server.NextAnswerAsync());
            Assert.Equal((DeskOps.Denied, DeskDeniedReasons.Declined), (denied!.Op, denied.Text("reason")));
            WaitFor(() => ShareCoordinator.Dialog is null && ShareThisPc.State.Phase == SharePhase.Online, window);
            Assert.False(ShareCoordinator.Overlay.IsShown);
            window.Close();
        }
        finally
        {
            ShareCoordinator.Uninstall();
            Pump(server.DisposeAsync().AsTask());
        }
    }

    [AvaloniaFact]
    public void A_question_that_the_viewer_withdraws_closes_by_itself_and_counts_as_no()
    {
        using var data = new TestData();
        ShareThisPc.RetryDelayForTests = TimeSpan.FromMilliseconds(20);
        ShareThisPc.PasswordForTests = () => "Abc234";
        var server = Pump(FakeShareServer.StartAsync());
        try
        {
            SignedInShareAccount(server);
            ShareCoordinator.Install();
            var window = Open();
            window.StartPage.Share.ShareSwitch.IsChecked = true;
            WaitFor(() => ShareThisPc.State.Phase == SharePhase.Online, window);
            Pump(server.HelloAsync("s1"));
            Pump(server.NextAnswerAsync());
            Pump(server.PasswordAsync("s1", "Abc234"));
            WaitFor(() => ShareCoordinator.Dialog is not null, window);

            Pump(server.ByeAsync("s1"));

            WaitFor(() => ShareCoordinator.Dialog is null && ShareThisPc.State.Phase == SharePhase.Online, window);
            Assert.False(ShareCoordinator.Overlay.IsShown);
            window.Close();
        }
        finally
        {
            ShareCoordinator.Uninstall();
            Pump(server.DisposeAsync().AsTask());
        }
    }

    [AvaloniaFact]
    public void A_server_that_does_not_take_the_computer_shows_why_and_the_switch_goes_back()
    {
        using var data = new TestData();
        var server = Pump(FakeShareServer.StartAsync());
        try
        {
            SignedInShareAccount(server);
            server.Mode = DeskApi.QuickOff;
            var window = Open();
            var panel = window.StartPage.Share;

            panel.ShareSwitch.IsChecked = true;

            // the refusal is one short line in the tile (no big box); the whole sentence is its tip
            WaitFor(() => panel.ProblemLines.Any(line => line.Contains("QuickDesk ist dort ausgeschaltet", StringComparison.Ordinal)), window);
            Assert.Contains(panel.ProblemWords, words => words.StartsWith("Nicht freigegeben:", StringComparison.Ordinal) && !words.Contains("QuickDesk ist dort", StringComparison.Ordinal));
            Assert.False(panel.ShareSwitch.IsChecked);
            Assert.Equal(SharePhase.Off, ShareThisPc.State.Phase);
            Save(window, "share-refused");

            // the server also refused the waiting sessions: the bar over "Meine Computer" names it once, without a second bar under it and without "„Büro“: „Büro“ …"
            var problems = window.StartPage.Computers.Problems;
            WaitFor(() => problems.IsVisible, window);
            Assert.DoesNotContain("“: „", problems.Text ?? "", StringComparison.Ordinal);
            Assert.Single(window.StartPage.Computers.GetVisualDescendants().OfType<InfoBar>(), bar => bar.IsVisible);
            window.Close();
        }
        finally
        {
            Pump(server.DisposeAsync().AsTask());
        }
    }

    [AvaloniaFact]
    public void Without_a_server_or_with_the_policy_the_switches_are_off_and_say_why()
    {
        if (OperatingSystem.IsLinux())
        {
            return; // there is no unattended access on Linux
        }

        using var data = new TestData();
        var window = Open();
        var panel = window.StartPage.Share;
        Assert.False(panel.ShareSwitch.IsEnabled);
        Assert.False(panel.UnattendedSwitch.IsEnabled);

        SampleData.Create();
        window.StartPage.Refresh();
        Settle(window);
        Assert.True(panel.ShareSwitch.IsEnabled);
        // The sample server of the office is signed in to but speaks no devices; the one of the lab is not signed in.
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableSharing");
        panel.Refresh();
        Settle(window);
        Assert.False(panel.ShareSwitch.IsEnabled);
        Assert.False(panel.UnattendedSwitch.IsEnabled);
        Assert.Equal("Gesperrt", panel.UnattendedState.Text);
        window.Close();
    }

    [AvaloniaFact]
    public void Unattended_access_says_what_it_does_asks_and_then_installs_and_switching_off_removes_it()
    {
        if (OperatingSystem.IsLinux())
        {
            return; // there is no unattended access on Linux
        }

        using var data = new TestData();
        var fake = new FakeDeskServer { Info = new DeskInfo(1, DeskApi.KindMatgate, "Matgate Labor", "0.68.0", true, FakeDeskServer.UnattendedFeatures) };
        var account = SignedInFake(fake);
        fake.Groups = [new DeskGroupEntry(Guid.NewGuid(), "Büro")];
        var elevated = new List<string[]>();
        var release = new FakeRelease();
        AgentPackage.HandlerForTests = () => release;
        ElevatedAgent.RunnerForTests = (_, arguments, _) =>
        {
            elevated.Add([.. arguments]);
            var index = arguments.ToList().IndexOf("--token-file");
            if (index >= 0)
            {
                File.Delete(arguments[index + 1]);
            }

            return Task.FromResult(0);
        };
        var installed = Path.Combine(data.Folder, "installed", "matgate-agent.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(installed)!);
        File.WriteAllText(installed, "x");
        ElevatedAgent.InstalledProgramForTests = () => installed;
        UnattendedAccess.OnlineWaitForTests = TimeSpan.FromMilliseconds(200);
        UnattendedAccess.PollForTests = TimeSpan.FromMilliseconds(20);
        var window = Open();
        var panel = window.StartPage.Share;
        panel.OptionsOpen = true; // the unattended access is in the options of the left tile
        WaitFor(() => panel.GroupChoice.ItemCount == 2, window);
        Assert.Equal("Aus", panel.UnattendedState.Text);
        Assert.True(panel.UnattendedSwitch.IsEnabled);
        Save(window, "unattended-off");

        // The switch first asks what it is about to do - and nothing happens before the yes.
        panel.UnattendedSwitch.IsChecked = true;
        WaitFor(() => ConfirmDialog.Current is not null, window);
        Assert.Contains("Administratorrechten", ConfirmDialogText(ConfirmDialog.Current!));
        Assert.Contains("jederzeit erreichbar", ConfirmDialogText(ConfirmDialog.Current!));
        Assert.Contains("Administratoren dieses Servers", ConfirmDialogText(ConfirmDialog.Current!));
        Assert.Empty(fake.DeviceRequests);
        ConfirmDialog.Current!.Answer(false);
        WaitFor(() => panel.UnattendedSwitch.IsChecked == false && ConfirmDialog.Current is null, window);
        Assert.Empty(fake.DeviceRequests);
        Assert.Empty(elevated);

        panel.UnattendedSwitch.IsChecked = true;
        WaitFor(() => ConfirmDialog.Current is not null, window);
        ConfirmDialog.Current!.Answer(true);
        WaitFor(() => UnattendedAccess.Current is not null && panel.UnattendedSwitch.IsEnabled, window);
        Assert.Equal("setup", Assert.Single(elevated)[0]);
        Assert.Equal("246 813 579", panel.UnattendedIdText());
        Assert.StartsWith("Eingerichtet", panel.UnattendedState.Text);
        Assert.True(panel.UnattendedSwitch.IsChecked);
        Save(window, "unattended-on");

        // Off: the agent goes (with the installed program), the device goes, the state is empty.
        panel.UnattendedSwitch.IsChecked = false;
        WaitFor(() => UnattendedAccess.Current is null && panel.UnattendedSwitch.IsEnabled, window);
        Assert.Equal(["uninstall", "--desk"], elevated[1]);
        Assert.Equal("Aus", panel.UnattendedState.Text);
        Assert.Equal(["246813579"], fake.RemovedDevices);
        _ = account;
        window.Close();
    }

    [AvaloniaFact]
    public void An_agent_of_somebody_else_says_exit_nine_and_only_the_yes_to_the_replacement_repeats_the_setup()
    {
        if (OperatingSystem.IsLinux())
        {
            return; // there is no unattended access on Linux
        }

        using var data = new TestData();
        var fake = new FakeDeskServer { Info = new DeskInfo(1, DeskApi.KindMatgate, "Matgate Labor", "0.68.0", true, FakeDeskServer.UnattendedFeatures) };
        SignedInFake(fake);
        AgentPackage.HandlerForTests = () => new FakeRelease();
        var runs = new List<string[]>();
        ElevatedAgent.RunnerForTests = (_, arguments, _) =>
        {
            runs.Add([.. arguments]);
            var index = arguments.ToList().IndexOf("--token-file");
            if (index >= 0)
            {
                File.Delete(arguments[index + 1]);
            }

            // like the agent: a device of somebody else is there and --replace is missing -> 9, nothing changed
            return Task.FromResult(arguments.Contains("--replace") ? 0 : ElevatedAgent.SetupWouldReplace);
        };
        UnattendedAccess.OnlineWaitForTests = TimeSpan.FromMilliseconds(200);
        UnattendedAccess.PollForTests = TimeSpan.FromMilliseconds(20);
        var window = Open();
        var panel = window.StartPage.Share;
        panel.OptionsOpen = true; // the unattended access is in the options of the left tile

        // the first yes is for the setup; the agent says 9 - the panel asks again, in words, and nothing is repeated without the second yes
        panel.UnattendedSwitch.IsChecked = true;
        WaitFor(() => ConfirmDialog.Current is not null, window);
        ConfirmDialog.Current!.Answer(true);
        WaitFor(() => ConfirmDialog.Current is not null && ConfirmDialogText(ConfirmDialog.Current).Contains("ersetzt", StringComparison.Ordinal), window);
        Assert.Contains("Bestehende Fernwartung ersetzen?", ConfirmDialogText(ConfirmDialog.Current!));
        Assert.Equal(["246813579"], fake.RemovedDevices);
        ConfirmDialog.Current!.Answer(false);
        WaitFor(() => panel.UnattendedMessage.IsVisible && ConfirmDialog.Current is null, window);
        Assert.Contains("Nichts geändert", panel.UnattendedMessage.Text);
        Assert.Single(runs);
        Assert.False(panel.UnattendedSwitch.IsChecked);
        Assert.Null(UnattendedAccess.Current);

        // and with the yes: the same setup once more, now with --replace
        panel.UnattendedSwitch.IsChecked = true;
        WaitFor(() => ConfirmDialog.Current is not null, window);
        ConfirmDialog.Current!.Answer(true);
        WaitFor(() => ConfirmDialog.Current is not null && ConfirmDialogText(ConfirmDialog.Current).Contains("ersetzt", StringComparison.Ordinal), window);
        ConfirmDialog.Current!.Answer(true);
        WaitFor(() => UnattendedAccess.Current is not null && panel.UnattendedSwitch.IsEnabled, window);
        Assert.Equal(3, runs.Count);
        Assert.Contains("--replace", runs[2]);
        Assert.DoesNotContain("--replace", runs[1]);
        window.Close();
    }

    [AvaloniaFact]
    public void An_agent_that_fails_to_install_shows_why_and_the_switch_goes_back()
    {
        if (OperatingSystem.IsLinux())
        {
            return; // there is no unattended access on Linux
        }

        using var data = new TestData();
        var fake = new FakeDeskServer { Info = new DeskInfo(1, DeskApi.KindMatgate, "Matgate Labor", "0.68.0", true, FakeDeskServer.UnattendedFeatures) };
        SignedInFake(fake);
        AgentPackage.HandlerForTests = () => new FakeRelease();
        ElevatedAgent.RunnerForTests = (_, _, _) => Task.FromException<int>(new BusinessException("Die Rückfrage nach Administratorrechten wurde abgelehnt – ohne sie lässt sich der Agent nicht als Dienst einrichten."));
        var window = Open();
        var panel = window.StartPage.Share;
        panel.OptionsOpen = true; // the unattended access is in the options of the left tile

        panel.UnattendedSwitch.IsChecked = true;
        WaitFor(() => ConfirmDialog.Current is not null, window);
        ConfirmDialog.Current!.Answer(true);

        WaitFor(() => panel.UnattendedMessage.IsVisible, window);
        Assert.Contains("abgelehnt", panel.UnattendedMessage.Text);
        Assert.False(panel.UnattendedSwitch.IsChecked);
        Assert.Null(UnattendedAccess.Current);
        Assert.Equal(["246813579"], fake.RemovedDevices);
        Save(window, "unattended-failed");
        window.Close();
    }

    [AvaloniaFact]
    public void The_start_page_and_the_tray_say_that_this_computer_is_shared()
    {
        using var data = new TestData();
        ShareThisPc.RetryDelayForTests = TimeSpan.FromMilliseconds(20);
        ShareThisPc.PasswordForTests = () => "Abc234";
        var server = Pump(FakeShareServer.StartAsync());
        try
        {
            SignedInShareAccount(server);
            var before = MatDesk.Tray.TrayIcon.State;
            Assert.DoesNotContain("freigegeben", before.Word);

            Pump(ShareThisPc.StartAsync(DeskServers.Accounts()[0].Id));
            WaitFor(() => ShareThisPc.State.Phase == SharePhase.Online, null);

            Assert.Equal("Dieser PC ist freigegeben", MatDesk.Tray.TrayIcon.State.Word);
            Assert.Contains("Freigabe: an (123 456 789)", TrayLines(), StringComparison.Ordinal);
        }
        finally
        {
            Pump(server.DisposeAsync().AsTask());
        }
    }

    private static string ConfirmDialogText(ConfirmDialog dialog) =>
        string.Join('\n', dialog.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text));

    /// <summary>The lines MatDesk's own part of the tray menu says.</summary>
    private static string TrayLines()
    {
        using var tray = new Tray.TrayIcon(App.Instance);
        return string.Join("; ", tray.Menu.Build().Where(entry => entry.Role == MatDesktop.MatTrayRole.Own).Select(entry => entry.Text));
    }

    private sealed class FakeRelease : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var program = System.Text.Encoding.ASCII.GetBytes("MZ-agent");
            var platform = AgentPackage.Platform!;
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith(AgentPackage.ManifestName(platform), StringComparison.Ordinal))
            {
                var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(program));
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent($"{{\"version\":\"0.18.0.9\",\"sha256\":\"{hash}\",\"size\":{program.Length}}}", System.Text.Encoding.UTF8, "application/json"),
                });
            }

            return Task.FromResult(path.EndsWith(AgentPackage.ProgramName(platform), StringComparison.Ordinal)
                ? new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(program) }
                : new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        }
    }
}

internal static class SharePanelTestExtensions
{
    /// <summary>The ID shown for the unattended access in the options (tests).</summary>
    public static string UnattendedIdText(this SharePanel panel) =>
        panel.UnattendedIdShown;
}

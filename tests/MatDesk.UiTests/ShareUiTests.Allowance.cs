using Matgate.Agent.Install;
using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;
using MatDesk.Sharing;
using MatDesk.Tests;

namespace MatDesk.UiTests;

/// <summary>"Diesen PC freigeben": the switches for clipboard, files and sound (page and red bar), the line of every use, the waiting for a server, and an agent that MatDesk does not know.</summary>
public sealed partial class UiTests
{
    [AvaloniaFact]
    public void The_switches_for_clipboard_files_and_sound_are_on_the_page_and_in_the_bar_and_every_use_is_shown()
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
            panel.OptionsOpen = true; // the three switches are in the options of the left tile
            Assert.False(panel.AllowSwitches.Files.IsEffectivelyVisible, "nothing to switch while it is off");

            panel.ShareSwitch.IsChecked = true;
            WaitFor(() => ShareThisPc.State.Phase == SharePhase.Online, window);
            Assert.Equal((true, true, true), (panel.AllowSwitches.Clipboard.IsChecked == true, panel.AllowSwitches.Files.IsChecked == true, panel.AllowSwitches.Audio.IsChecked == true));
            Save(window, "share-allowance");

            // The page switches the host (and what is chosen is remembered).
            panel.AllowSwitches.Audio.IsChecked = false;
            Assert.Equal(new ShareAllowance(true, true, false), ShareThisPc.State.Allowed);
            Assert.Equal(new ShareAllowance(true, true, false), SettingsService.Get().ShareAllowed);

            Pump(server.HelloAsync("s1", viewer: "Max Mustermann"));
            Pump(server.NextAnswerAsync());
            Pump(server.PasswordAsync("s1", "Abc234"));
            WaitFor(() => ShareCoordinator.Dialog is not null, window);
            Click(ShareCoordinator.Dialog!.AllowButton);
            WaitFor(() => ShareCoordinator.Overlay.IsShown, window);

            // The bar has the same three switches, as the page left them - and they switch the host.
            var bar = ShareCoordinator.Overlay.Switches;
            Assert.Equal((true, true, false), (bar.Clipboard.IsChecked == true, bar.Files.IsChecked == true, bar.Audio.IsChecked == true));
            bar.Files.IsChecked = false;
            WaitFor(() => panel.AllowSwitches.Files.IsChecked == false, window);
            Assert.Equal(new ShareAllowance(true, false, false), ShareThisPc.State.Allowed);

            // The viewer tries to send a file: refused, and the person sees it - in the bar and on the page.
            Pump(server.SendAsync("screen.clip.begin", new JsonObject
            {
                ["session"] = "s1",
                ["id"] = "t1",
                ["to"] = "downloads",
                ["files"] = new JsonArray(new JsonObject { ["name"] = "a.txt", ["size"] = 1 }),
            }));
            WaitFor(() => ShareCoordinator.Overlay.NoticeText?.Contains("abgewiesen", StringComparison.Ordinal) == true, window);
            WaitFor(() => panel.NoticeLines.Count == 1, window);
            Assert.Contains("Sie haben Dateien ausgeschaltet", panel.NoticeLines[0], StringComparison.Ordinal);
            Save(window, "share-notice");

            window.Close();
        }
        finally
        {
            ShareCoordinator.Uninstall();
            Pump(server.DisposeAsync().AsTask());
        }
    }

    [AvaloniaFact]
    public void A_server_that_is_not_there_at_the_start_shows_the_switch_on_and_says_why()
    {
        using var data = new TestData();
        ShareThisPc.RetryDelayForTests = TimeSpan.FromMilliseconds(50);
        var server = Pump(FakeShareServer.StartAsync());
        try
        {
            var account = SignedInShareAccount(server);
            SettingsService.UpdateShare(settings => settings with { ShareThisPc = true, ShareServerId = account.Id });
            server.Reachable = false;
            ShareCoordinator.Install();
            var window = Open();
            Pump(ShareThisPc.ResumeAsync());
            var panel = window.StartPage.Share;

            WaitFor(() => panel.ShareState.Text == "Wartet auf den Server", window);
            Assert.True(panel.ShareSwitch.IsChecked);
            // a problem stays visible in the tile (short; the whole sentence is its tip)
            Assert.Contains(panel.ProblemLines, line => line.Contains("versucht es weiter", StringComparison.Ordinal));
            Save(window, "share-waiting");

            // A try every 50 ms changes the state again and again, but not what the tile shows: its rows are not built again (rebuilding them on every
            // change, one queued redraw per change, outran the macOS runner and hung this test, 12.12.2026).
            var rows = panel.RowControls;
            Assert.NotEmpty(rows);
            for (var round = 0; round < 10; round++)
            {
                Settle(window);
            }

            panel.Refresh();
            Settle(window);
            Assert.Equal(rows, panel.RowControls);
            Assert.Equal("Wartet auf den Server", panel.ShareState.Text);

            ShareThisPc.Stop();
            window.Close();
        }
        finally
        {
            ShareCoordinator.Uninstall();
            Pump(server.DisposeAsync().AsTask());
        }
    }

    [AvaloniaFact]
    public void An_agent_that_matdesk_knows_nothing_of_is_said_and_can_be_removed()
    {
        if (OperatingSystem.IsLinux())
        {
            return; // there is no unattended access on Linux
        }

        using var data = new TestData();
        var elevated = new List<string[]>();
        var installed = Path.Combine(data.Folder, "installed", "matgate-agent.exe");
        ElevatedAgent.RunnerForTests = (_, arguments, _) =>
        {
            elevated.Add([.. arguments]);
            File.Delete(installed); // the uninstall takes the program away
            return Task.FromResult(0);
        };
        Directory.CreateDirectory(Path.GetDirectoryName(installed)!);
        File.WriteAllText(installed, "x");
        ElevatedAgent.InstalledProgramForTests = () => installed;
        var window = Open();
        var panel = window.StartPage.Share;
        panel.OptionsOpen = true; // "Agent entfernen" is in the options of the left tile

        Assert.True(panel.RemoveAgentButton.IsVisible);
        Assert.Contains("von dem diese App nichts mehr weiß", panel.AgentMessage.Text, StringComparison.Ordinal);
        // a problem: the tile says it too, with the options closed
        Assert.Contains(panel.ProblemLines, line => line.Contains("nichts mehr weiß", StringComparison.Ordinal));
        Save(window, "unattended-unknown-agent");

        Click(panel.RemoveAgentButton);
        WaitFor(() => elevated.Count == 1 && !panel.AgentMessage.IsVisible, window);

        Assert.Equal(["uninstall", "--desk"], elevated[0]);
        Assert.Contains("entfernt", panel.UnattendedMessage.Text, StringComparison.Ordinal);
        window.Close();
    }
}

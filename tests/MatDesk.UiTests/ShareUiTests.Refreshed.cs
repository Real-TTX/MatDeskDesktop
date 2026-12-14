using Avalonia.Headless.XUnit;
using MatDesk.Core.Business;
using MatDesk.Sharing;
using MatDesk.Tests;

namespace MatDesk.UiTests;

public sealed partial class UiTests
{
    // 0.6.80 on a fresh computer: the master is added at the start and refreshed in the background a moment later (kind, version, quick mode). The refreshed account is a new
    // record with the same id; the share's server choice kept its list and so lost its selection - the switch said "Zuerst einen Server einrichten" with the master right there.
    [AvaloniaFact]
    public void The_share_switches_on_after_the_account_was_refreshed_while_the_page_was_shown()
    {
        using var data = new TestData();
        ShareThisPc.PasswordForTests = () => "Abc234";
        var server = Pump(FakeShareServer.StartAsync());
        try
        {
            var account = SignedInShareAccount(server);
            ShareCoordinator.Install();
            var window = Open();
            var panel = window.StartPage.Share;
            Settle(window);
            Assert.Equal(account.Id, panel.Server?.Id);

            // what RefreshMasterAsync does after the start: the same account, newer facts
            SettingsService.UpdateServers(settings => settings with
            {
                Servers = [.. settings.Servers.Select(item => item.Id == account.Id ? item with { Version = "9.9.9", LastChecked = DateTimeOffset.UtcNow } : item)],
            });
            Settle(window);
            Assert.Equal(account.Id, panel.Server?.Id);
            Assert.Equal("9.9.9", panel.Server?.Version);

            panel.ShareSwitch.IsChecked = true;
            WaitFor(() => ShareThisPc.State.Phase == SharePhase.Online, window);
            Assert.Equal("123 456 789", panel.IdText.Text);
            Assert.DoesNotContain(panel.ProblemLines, line => line.Contains("Server einrichten", StringComparison.Ordinal));

            panel.ShareSwitch.IsChecked = false;
            WaitFor(() => ShareThisPc.State.Phase == SharePhase.Off, window);
            window.Close();
        }
        finally
        {
            ShareCoordinator.Uninstall();
            Pump(server.DisposeAsync().AsTask());
        }
    }
}

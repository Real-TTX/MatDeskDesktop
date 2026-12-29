using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using MatDesk.Core.Business;
using MatDesk.Core.Platform;
using MatDesk.Share;
using MatDesk.Tests;

namespace MatDesk.UiTests;

/// <summary>A Mac that is shared but may not show its screen yet: the start page and the tray say so.</summary>
public sealed partial class UiTests
{
    [AvaloniaFact]
    public void A_mac_without_its_permissions_says_so_on_the_start_page_and_in_the_tray()
    {
        using var data = new TestData();
        ShareThisPc.RetryDelayForTests = TimeSpan.FromMilliseconds(20);
        ShareThisPc.PasswordForTests = () => "Abc234";
        var server = Pump(FakeShareServer.StartAsync());
        try
        {
            SignedInShareAccount(server);
            var window = Open();
            var card = window.StartPage.GetVisualDescendants().OfType<MacAccessCard>().Single();
            Assert.False(card.IsVisible);

            Pump(ShareThisPc.StartAsync(DeskServers.Accounts()[0].Id));
            WaitFor(() => ShareThisPc.State.Phase == SharePhase.Online, window);
            Assert.DoesNotContain("Diesen Mac freigeben", TrayLines(), StringComparison.Ordinal);

            MacAccess.Set(new MacAccessState(false, false));
            WaitFor(() => card.IsVisible, window);
            Assert.Equal(2, card.Buttons.Count);
            Assert.Equal("Freigabe von macOS fehlt", MatDesk.Tray.TrayIcon.State.Word);
            Assert.Contains("Diesen Mac freigeben …", TrayLines(), StringComparison.Ordinal);
            Settle(window);
            Save(window, "mac-access");

            MacAccess.Set(new MacAccessState(true, true));
            WaitFor(() => !card.IsVisible, window);
            Assert.Equal("Dieser PC ist freigegeben", MatDesk.Tray.TrayIcon.State.Word);
            window.Close();
        }
        finally
        {
            MacAccess.Set(null);
            Pump(server.DisposeAsync().AsTask());
        }
    }
}

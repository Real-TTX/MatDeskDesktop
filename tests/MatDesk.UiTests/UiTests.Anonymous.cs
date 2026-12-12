using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;
using MatDesk.Dialogs;
using MatDesk.Sessions;
using MatDesk.Share;
using MatDesk.Sharing;
using MatDesk.Tests;

namespace MatDesk.UiTests;

/// <summary>
/// Step 13 in MatDesk (docs/thixdesk-plan.md, "Anonym verbinden"): without a sign-in the start page connects anonymously where the server lists <c>anonymous</c> - the session asks the password, shows
/// the pill "Anonym · noch 12:41" in the bar and the full-screen bar (ticking), never offers permanent access, and after 15 minutes says so with "Neu verbinden", which asks for a new session; a server
/// without it keeps the message, now with the reason. At this PC ("Diesen PC freigeben") the box under the tiles, the tray and the bar name an anonymous viewer "Anonym" with the time left.
/// </summary>
public sealed partial class UiTests
{
    /// <summary>A server this computer is NOT signed in to, on the fake: its info lists "anonymous" when wanted (and the offer of permanent access, which an anonymous session never shows).</summary>
    private static (DeskServerAccount Account, FakeDeskServer Fake) NotSignedInFake(bool anonymous)
    {
        var fake = new FakeDeskServer();
        fake.Info = fake.Info! with { Features = [.. DeskApi.Features, DeskApi.FeatureQuickDeskUnattended, .. anonymous ? new[] { DeskApi.FeatureAnonymous } : []] };
        DeskServers.HandlerForTests = () => fake;
        DeskServers.ForgetInfo();
        var account = Pump(DeskServers.SaveAsync(new DeskServerAccount { Name = "Support", ServerUrl = "https://matgate.test" }));
        SettingsService.UpdateServers(settings => settings with { DefaultServerId = account.Id });
        return (account, fake);
    }

    [AvaloniaFact]
    public void Without_a_sign_in_the_start_page_connects_anonymously_and_the_session_counts_down_to_its_end()
    {
        using var data = new TestData();
        var (account, fake) = NotSignedInFake(anonymous: true);
        using var screenServer = FakeDeskScreenServer.Install();
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
        var window = Open(1280, 820);
        window.ShowStart();
        Settle(window);
        var page = window.StartPage;
        Assert.Equal(account.Id, page.Server!.Id);
        Assert.False(account.IsSignedIn);

        // the typed ID: an anonymous session, no message
        page.IdBox.Text = "482 915 307";
        page.ConnectButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => SessionHub.OpenSessions.Count == 1, window);
        var view = SessionHub.OpenSessions[0];
        Assert.True(view.Target.Anonymous);
        Assert.DoesNotContain("nicht angemeldet", page.Message.IsVisible ? page.Message.Text ?? "" : "", StringComparison.Ordinal);

        // the server gave the session; the socket goes to its relay with the ticket, without a token
        var far = Pump(screenServer.Far, window);
        Assert.Null(Assert.Single(fake.AnonymousRequests).Authorization);
        Assert.Null(screenServer.Token);
        Assert.Contains("ticket=ticket-1.sig", screenServer.Asked!.Query, StringComparison.Ordinal);
        var hello = Pump(FakeDeskScreenServer.Receive(far), window);
        var session = hello.Data["session"]!.GetValue<string>();
        Assert.True(hello.Data["anonymous"]!.GetValue<bool>());
        WaitFor(() => view.LimitText == "Anonym", window);

        // always the password
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Auth, new() { ["session"] = session, ["passwordRequired"] = true }), window);
        WaitFor(() => PasswordDialog.Current is not null, window);
        PasswordDialog.Current!.Answer("xk7p2q");
        Assert.Equal(DeskOps.Password, Pump(FakeDeskScreenServer.Receive(far), window).Op);

        // the yes says until when: the pill counts down - in the bar and in the full-screen bar
        var until = DateTimeOffset.UtcNow.AddMinutes(12).AddSeconds(41.5);
        Pump(FakeDeskScreenServer.Send(far, DeskOps.Accepted, new() { ["session"] = session, ["mode"] = DeskModes.Control, ["until"] = until.ToString("O") }), window);
        Pump(FakeDeskScreenServer.Send(far, "screen.ready", new() { ["width"] = 640, ["height"] = 360 }), window);
        WaitFor(() => view.IsConnected && view.LimitText.StartsWith("Anonym · noch 12:4", StringComparison.Ordinal), window);
        view.TickLimit();
        Assert.Matches(@"^Anonym · noch 12:[34]\d$", view.LimitText);
        Assert.Equal(view.LimitText, view.FullLimitText);
        Settle(window);
        Save(window, "session-anonymous");

        // never "Dauerhaften Zugriff anbieten" in an anonymous session (the server lists it)
        Assert.False(view.OfferPermanentButton.IsVisible);

        // 15 minutes later: the end with its reason and "Neu verbinden"
        Pump(FakeDeskScreenServer.Send(far, ScreenEnded.Op, new() { ["session"] = session, ["reason"] = ScreenEnded.TimeLimit }), window);
        WaitFor(() => view.EndedByTimeLimit, window);
        Assert.Contains(DeskAnonymousWords.TimeLimitEnded, view.OverlayText);
        Assert.Equal(DeskAnonymousWords.TimeLimitTitle, view.StateText);
        Assert.True(view.CanReconnect);
        Assert.Equal("", view.LimitText);
        Assert.False(view.OfferPermanentButton.IsVisible);
        Save(window, "session-time-limit");

        // "Neu verbinden" is a new session: the server is asked again, a new ticket, the password again (the host asks it)
        view.ReconnectButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => fake.AnonymousRequests.Count == 2 && screenServer.AskedAll.Count == 2, window);
        Assert.Contains("ticket=ticket-2.sig", screenServer.AskedAll[1].Uri.Query, StringComparison.Ordinal);
        Assert.Null(screenServer.AskedAll[1].Token);
        Assert.False(DeskServers.Find(account.Id)!.IsSignedIn);

        SessionHub.CloseAll();
        Settle(window);
        window.Close();
    }

    [AvaloniaFact]
    public void A_server_without_anonymous_connections_keeps_asking_for_the_sign_in_and_says_why()
    {
        using var data = new TestData();
        NotSignedInFake(anonymous: false);
        var window = Open(1280, 820);
        window.ShowStart();
        Settle(window);
        var page = window.StartPage;

        page.IdBox.Text = "482 915 307";
        page.ConnectButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => (page.Message.Text ?? "").Length > 0, window);
        Assert.Equal(DeskAnonymousWords.NotSignedIn("Support", serverAllowsAnonymous: false, isDevice: false), page.Message.Text);
        Assert.Contains("nicht angemeldet", page.Message.Text);
        Assert.Contains("lässt keine anonymen Verbindungen zu", page.Message.Text);
        Assert.Empty(SessionHub.OpenSessions);
        window.Close();
    }

    [AvaloniaFact]
    public void At_this_pc_an_anonymous_viewer_is_named_anonym_with_the_time_left_in_the_box_and_the_bar()
    {
        using var data = new TestData();
        var culture = CultureInfo.CurrentUICulture;
        var clock = AnonymousWords.Clock;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de-DE");
        var now = DateTimeOffset.UtcNow;
        AnonymousWords.Clock = () => now;
        try
        {
            var window = Open(1400, 900);
            window.ShowStart();
            ShareThisPc.UseSampleState(new ShareState(SharePhase.Asking, Guid.NewGuid(), "Büro", "desk.example.com", "482195307", "x7k2pq", DeskApi.AnonymousViewer, null) { AskedMode = DeskModes.Control, AskedKind = Matgate.Agent.Desk.DeskRequestKind.Access, Anonymous = true });
            Settle(window);
            var panel = window.StartPage.Share;
            Assert.Equal("ANONYME VERBINDUNG – Anonym möchte Ihren PC steuern", panel.IncomingText);

            ShareThisPc.UseSampleState(new ShareState(SharePhase.Watching, Guid.NewGuid(), "Büro", "desk.example.com", "482195307", "x7k2pq", DeskApi.AnonymousViewer, null) { ViewerMode = DeskModes.Control, Anonymous = true, Until = now.AddMinutes(12).AddSeconds(41) });
            Settle(window);
            Assert.Equal("ANONYME VERBINDUNG · noch 12:41 – Anonym steuert Ihren PC", panel.IncomingText);
            now = now.AddSeconds(1);
            panel.Tick();
            Assert.Equal("ANONYME VERBINDUNG · noch 12:40 – Anonym steuert Ihren PC", panel.IncomingText);
            Assert.Equal("ANONYME VERBINDUNG · noch 12:40 – Anonym steuert Ihren PC", panel.StateTip); // the state's tip ticks too
            Assert.True(panel.IsCounting);
            Save(window, "start-incoming-anonymous");

            // the tray: the tooltip and the menu line count down as well, without a host event
            using (var tray = new Tray.TrayIcon(App.Instance))
            {
                Assert.True(tray.IsCounting);
                Assert.Contains("ANONYME VERBINDUNG · noch 12:40 – Jemand steuert deinen PC", tray.Menu.TooltipText, StringComparison.Ordinal);
                now = now.AddSeconds(5);
                tray.Tick();
                Assert.Contains("ANONYME VERBINDUNG · noch 12:35", tray.Menu.TooltipText, StringComparison.Ordinal);
                Assert.Contains("Freigabe: Anonym (noch 12:35) steuert den PC", OwnLines(tray), StringComparison.Ordinal);
                now = now.AddSeconds(-5);
                ShareThisPc.UseSampleState(null);
                tray.Tick();
                Assert.False(tray.IsCounting);
                // in again, with the time left as before (12:40)
                ShareThisPc.UseSampleState(new ShareState(SharePhase.Watching, Guid.NewGuid(), "Büro", "desk.example.com", "482195307", "x7k2pq", DeskApi.AnonymousViewer, null) { ViewerMode = DeskModes.Control, Anonymous = true, Until = now.AddMinutes(12).AddSeconds(40) });
                Settle(window);
            }

            // the red bar of "Diesen PC freigeben"
            ShareCoordinator.Update();
            Settle(window);
            Assert.StartsWith("ANONYME VERBINDUNG · noch 12:40 – Anonym steuert Ihren PC", ShareCoordinator.Overlay.BarText);
            Assert.True(ShareCoordinator.Overlay.IsCounting);

            ShareThisPc.UseSampleState(null);
            ShareCoordinator.Update();
            Settle(window);
            Assert.False(ShareCoordinator.Overlay.IsShown);

            // the session is over: the box is gone and its countdown stopped
            Assert.Equal("", panel.IncomingText);
            Assert.False(panel.IsCounting);
            window.Close();
        }
        finally
        {
            CultureInfo.CurrentUICulture = culture;
            AnonymousWords.Clock = clock;
            ShareThisPc.UseSampleState(null);
        }
    }

    private static string OwnLines(Tray.TrayIcon tray) =>
        string.Join("; ", tray.Menu.Build().Where(entry => entry.Role == MatDesktop.MatTrayRole.Own).Select(entry => entry.Text));
}

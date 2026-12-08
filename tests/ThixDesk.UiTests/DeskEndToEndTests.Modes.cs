using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Mat.Remote.Contracts.Desk;
using ThixDesk.Core.Business;
using ThixDesk.Core.Models;
using ThixDesk.Dialogs;
using ThixDesk.Sessions;

namespace ThixDesk.UiTests;

/// <summary>
/// Step 10 against the real thing (opt-in, the variables of <see cref="DeskEndToEndTests"/> and THIXDESK_E2E_FEED): a real Matgate and a real host (<c>matgate-agent desk</c> in test mode) whose
/// console is fed from a file - this test writes the answers ("y") and "revoke" into it, the way a person at that PC would press the buttons. ThixDesk connects in "Nur ansehen", asks to steer, gets
/// the control, and loses it again when the person at the host takes it back - the session stays all the time. The host's ID is its PC's fixed ID.
/// </summary>
public sealed partial class DeskEndToEndTests
{
    private static readonly string? Feed = Environment.GetEnvironmentVariable("THIXDESK_E2E_FEED");

    [AvaloniaFact]
    public void ThixDesk_watches_asks_to_steer_gets_the_control_and_loses_it_again_against_a_real_server_and_host()
    {
        if (Server is null || Feed is null)
        {
            return; // opt-in
        }

        using var data = new TestData();
        SettingsService.Update(settings => settings with { ConfirmCloseSession = false, OpenSessionIn = OpenSessionIn.Window });
        var save = DeskServers.SaveAsync(new DeskServerAccount { Name = "Matgate Test", ServerUrl = Server });
        Wait(save, TimeSpan.FromSeconds(30));
        var account = save.Result;
        var info = DeskServers.InfoAsync(account);
        Wait(info, TimeSpan.FromSeconds(15));
        Assert.True(DeskServers.Carries(info.Result, DeskApi.FeatureViewMode), "the server says viewmode");
        Assert.True(DeskServers.Carries(info.Result, DeskApi.FeaturePcId), "the server says pcid");
        var signIn = DeskServers.SignInAsync(account.Id, url => _ = Task.Run(() => AllowInBrowserAsync(url)));
        Wait(signIn, TimeSpan.FromSeconds(60));
        account = signIn.Result;

        // The list says that this host can be watched, and nobody is connected to it.
        var list = DeskClient.SessionsAsync(account.Id);
        Wait(list, TimeSpan.FromSeconds(30));
        var host = Assert.Single(list.Result, entry => entry.DeskId == HostId);
        Assert.True(host.ViewMode, "the host says it can be watched");
        Assert.Null(host.ActiveMode);

        // The person at the host's console answers every question with y (the console ignores a "y" when nothing is asked).
        using var answering = new CancellationTokenSource();
        var answers = Task.Run(async () =>
        {
            while (!answering.IsCancellationRequested)
            {
                File.AppendAllText(Feed, "y\n");
                await Task.Delay(700);
            }
        });
        var window = SessionWindow.Show(new DeskTarget(account.Id, account.Name, HostId, host.Name) { Mode = DeskModes.View });
        try
        {
            WaitUntil(() => PasswordDialog.Current is not null, TimeSpan.FromSeconds(30), "the password dialog");
            PasswordDialog.Current!.Answer(HostPassword);
            WaitUntil(() => window.IsConnected && window.HasPicture, TimeSpan.FromSeconds(60), $"the picture (state: {window.StateText})");
            var view = window.View;
            WaitUntil(() => view.Mode == DeskModes.View && view.BadgeText == "Nur ansehen", TimeSpan.FromSeconds(10), "the mode 'view' from the server");
            Assert.Equal("Sie sehen E2E-PC", view.DirectionText);
            Assert.True(view.RequestControlButton.IsEffectivelyVisible);
            Screenshot(window, "e2e-view");

            // Input from here goes nowhere: the session stays and the host's console never reports a mouse (test mode reports input).
            view.SendInput(new System.Text.Json.Nodes.JsonObject { ["t"] = "m", ["x"] = 10, ["y"] = 10 });

            // The list now says somebody watches.
            var busy = DeskClient.SessionsAsync(account.Id);
            Wait(busy, TimeSpan.FromSeconds(15));
            Assert.Equal(DeskModes.View, Assert.Single(busy.Result, entry => entry.DeskId == HostId).ActiveMode);

            // "Steuerung anfordern": the person at the host says yes (the console), the mode changes.
            view.RequestControlButton.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            WaitUntil(() => view.Mode == DeskModes.Control, TimeSpan.FromSeconds(30), $"the control (message: {view.ModeMessage.Text})");
            Assert.Equal(("Steuern", "Sie steuern E2E-PC"), (view.BadgeText, view.DirectionText));
            Assert.Contains("hat die Steuerung erlaubt", view.ModeMessage.Text);
            Screenshot(window, "e2e-control");
            var steering = DeskClient.SessionsAsync(account.Id);
            Wait(steering, TimeSpan.FromSeconds(15));
            Assert.Equal(DeskModes.Control, Assert.Single(steering.Result, entry => entry.DeskId == HostId).ActiveMode);

            // The person takes the control back ("revoke" at the console): watching again, the session stays.
            File.AppendAllText(Feed, "revoke\n");
            WaitUntil(() => view.Mode == DeskModes.View, TimeSpan.FromSeconds(30), "the control taken back");
            Assert.Contains("hat die Steuerung zurückgenommen", view.ModeMessage.Text);
            Assert.True(window.IsConnected, $"the session ended: {window.StateText}");
            Assert.True(view.RequestControlButton.IsEffectivelyVisible);
            Screenshot(window, "e2e-revoked");
        }
        finally
        {
            window.Close();
            answering.Cancel();
            answers.GetAwaiter().GetResult();
        }

        // Steering from the start: the same host, the mode "control" - the console's question says so, and the session runs as it always did.
        using var again = new CancellationTokenSource();
        var answersAgain = Task.Run(async () =>
        {
            while (!again.IsCancellationRequested)
            {
                File.AppendAllText(Feed, "y\n");
                await Task.Delay(700);
            }
        });
        var steer = SessionWindow.Show(new DeskTarget(account.Id, account.Name, HostId, "E2E-PC"));
        try
        {
            WaitUntil(() => PasswordDialog.Current is not null, TimeSpan.FromSeconds(30), "the password dialog (control)");
            PasswordDialog.Current!.Answer(HostPassword);
            WaitUntil(() => steer.IsConnected && steer.HasPicture, TimeSpan.FromSeconds(60), $"the picture (state: {steer.StateText})");
            Assert.Equal(DeskModes.Control, steer.View.Mode);
            Assert.False(steer.View.RequestControlButton.IsEffectivelyVisible);
        }
        finally
        {
            steer.Close();
            again.Cancel();
            answersAgain.GetAwaiter().GetResult();
        }

        var signOut = DeskServers.SignOutAsync(account.Id);
        Wait(signOut, TimeSpan.FromSeconds(15));
    }
}

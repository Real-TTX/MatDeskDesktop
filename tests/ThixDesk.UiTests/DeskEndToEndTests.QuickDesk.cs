using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Mat.Remote.Contracts.Desk;
using ThixDesk.Core.Business;
using ThixDesk.Core.Models;
using ThixDesk.Dialogs;
using ThixDesk.Sessions;

namespace ThixDesk.UiTests;

/// <summary>
/// The end of step 6 of the plan, with a real server and the real QuickDesk program: ThixDesk makes an invitation, loads the program from the server (named for the
/// server and the invitation), the program is started - it reads the address from its own name, registers and appears in "Wartende Sitzungen" - ThixDesk connects
/// without anybody typing an ID, the question stands at QuickDesk's window ("Ablehnen" the first time: "Abgelehnt"; "Zulassen" the second: the picture).
/// Nobody sits at the other computer, so the test presses the buttons through UI Automation (Press-Button.ps1, Windows only).
/// Opt-in, in addition to the settings of the other end-to-end test (THIXDESK_E2E_DESK, _DESK_USER, _DESK_PASSWORD): THIXDESK_E2E_QUICKDESK=1. The server must be able to hand
/// out the program: <c>MATGATE_QUICKDESK_URL=&lt;folder with QuickDesk.exe and quickdesk.json&gt;</c> (the files of the release). QuickDesk is started with
/// <c>MATGATE_AGENT_SCREEN_TEST=1</c>: a generated picture, input is only reported - never the real screen of this computer.
/// </summary>
public sealed partial class DeskEndToEndTests
{
    private static readonly bool QuickDeskEnabled = Environment.GetEnvironmentVariable("THIXDESK_E2E_QUICKDESK") == "1";

    [AvaloniaFact]
    public void An_invitation_loads_QuickDesk_which_waits_for_the_supporter_who_connects_without_an_id_and_is_asked_at_the_screen()
    {
        if (Server is null || !QuickDeskEnabled || !OperatingSystem.IsWindows())
        {
            return; // opt-in
        }

        using var data = new TestData();
        SettingsService.Update(settings => settings with { ConfirmCloseSession = false, OpenSessionIn = OpenSessionIn.Window });
        var save = DeskServers.SaveAsync(new DeskServerAccount { Name = "Matgate Test", ServerUrl = Server });
        Wait(save, TimeSpan.FromSeconds(30));
        var account = save.Result;
        var signIn = DeskServers.SignInAsync(account.Id, url => _ = Task.Run(() => AllowInBrowserAsync(url)));
        Wait(signIn, TimeSpan.FromSeconds(60));
        account = signIn.Result;

        // The invitation, and the program for Windows from the server, with the address and the invitation in its name.
        var inviteTask = DeskClient.CreateInviteAsync(account.Id, "E2E QuickDesk");
        Wait(inviteTask, TimeSpan.FromSeconds(30));
        var invite = inviteTask.Result;
        Assert.Equal(["windows", "macos", "macos-x64"], invite.Downloads.Keys.ToArray());
        var folder = Path.Combine(data.Folder, "loaded");
        var download = DeskClient.DownloadQuickDeskAsync(account.Id, invite, "windows", folder);
        Wait(download, TimeSpan.FromMinutes(2));
        var file = download.Result;
        Assert.True(QuickDeskName.TryParse(Path.GetFileName(file), out var name), $"QuickDesk cannot read its own name: {Path.GetFileName(file)}");
        Assert.Equal((new Uri(Server).Host, new Uri(Server).Port, invite.Code), (name!.Server.Host, name.Server.Port, name.Invite));

        using var program = StartQuickDesk(file);
        try
        {
            // It registers with the invitation and shows up in the waiting sessions - no ID typed anywhere.
            DeskSessionEntry? waiting = null;
            WaitUntil(() =>
            {
                var list = DeskClient.SessionsAsync(account.Id);
                Wait(list, TimeSpan.FromSeconds(15));
                waiting = list.Result.FirstOrDefault(entry => entry.Invite == invite.Code);
                return waiting is not null;
            }, TimeSpan.FromSeconds(60), "QuickDesk in the waiting sessions");
            Assert.Equal(("quick", "windows", false), (waiting!.Kind, waiting.Os, waiting.Busy));
            var target = new DeskTarget(account.Id, account.Name, waiting.DeskId, waiting.Name);

            // The first time the person says no ("Ablehnen"): no password was asked (the invitation is the supporter's), but the question was.
            var declined = SessionWindow.Show(target);
            try
            {
                Press(program, "Ablehnen");
                WaitUntil(() => declined.View.StateText == "Abgelehnt", TimeSpan.FromSeconds(60), $"Abgelehnt (state: {declined.View.StateText})");
                Assert.Null(PasswordDialog.Current);
                Screenshot(declined, "e2e-quickdesk-declined");
            }
            finally
            {
                declined.Close();
            }

            for (var round = 0; round < 20; round++)
            {
                Pump();
            }

            // The second time "Zulassen": the picture.
            var window = SessionWindow.Show(target);
            try
            {
                Press(program, "Zulassen");
                WaitUntil(() => window.IsConnected && window.HasPicture, TimeSpan.FromSeconds(90), $"the picture (state: {window.StateText})");
                for (var settle = DateTime.UtcNow.AddSeconds(2); DateTime.UtcNow < settle;)
                {
                    Pump();
                }

                Assert.Null(PasswordDialog.Current);
                Assert.True(window.IsConnected, $"not connected: {window.StateText}");
                Assert.True(window.PictureSize.Width >= 640, $"picture {window.PictureSize}");
                Screenshot(window, "e2e-quickdesk-picture");

                // Somebody watches: QuickDesk has put up its frame and bar - its own window plus four edges plus the bar.
                Assert.True(Windows(program) >= 6, $"windows of QuickDesk while watching: {Windows(program)}");
            }
            finally
            {
                window.Close();
            }

            // The session is over: the frame and the bar are gone, QuickDesk waits for the next one.
            WaitUntil(() => Windows(program) == 1, TimeSpan.FromSeconds(30), $"the frame to go (windows: {Windows(program)})");
            Assert.False(program.HasExited);

            // A third session, ended the way the person ends it: "Beenden" in the red bar. The program must end by itself (no Kill) and the ID must leave the list.
            var last = SessionWindow.Show(target);
            try
            {
                Press(program, "Zulassen");
                WaitUntil(() => last.IsConnected && last.HasPicture, TimeSpan.FromSeconds(90), $"the picture of the third session (state: {last.StateText})");
                WaitUntil(() => Windows(program) >= 6, TimeSpan.FromSeconds(30), $"the frame of the third session (windows: {Windows(program)})");
                Press(program, "Beenden");
                WaitUntil(() => program.HasExited, TimeSpan.FromSeconds(60), "QuickDesk to end after \"Beenden\"");
            }
            finally
            {
                last.Close();
            }

            WaitUntil(() =>
            {
                var list = DeskClient.SessionsAsync(account.Id);
                Wait(list, TimeSpan.FromSeconds(15));
                return list.Result.All(entry => entry.Invite != invite.Code);
            }, TimeSpan.FromSeconds(60), "the host to be gone from the waiting sessions");
        }
        finally
        {
            // Only if something above failed: the test must not leave a QuickDesk running.
            if (!program.HasExited)
            {
                program.Kill(entireProcessTree: true);
            }
        }

        // Closed: nothing was installed, nothing starts again.
        Assert.True(program.HasExited);
        Assert.False(File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), Path.GetFileName(file))));
        var signOut = DeskServers.SignOutAsync(account.Id);
        Wait(signOut, TimeSpan.FromSeconds(15));
    }

    private static Process StartQuickDesk(string file)
    {
        var start = new ProcessStartInfo(file) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(file)! };
        start.Environment["MATGATE_AGENT_SCREEN_TEST"] = "1";
        return Process.Start(start) ?? throw new InvalidOperationException("QuickDesk did not start.");
    }

    // Presses a button of QuickDesk's windows: a script in the background (it waits for the button), so that the test goes on pumping the UI.
    private static void Press(Process program, string button)
    {
        var script = Path.Combine(AppContext.BaseDirectory, "Press-Button.ps1");
        var start = new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\" -ProcessId {program.Id} -Name {button} -Seconds 90")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        _ = Process.Start(start);
    }

    // How many top-level windows QuickDesk has (UI Automation): 1 while it waits, 6 while somebody watches.
    private static int Windows(Process program)
    {
        var script = "Add-Type -AssemblyName UIAutomationClient; $c = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, " + program.Id
            + "); [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $c).Count";
        var start = new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"" + script.Replace("\"", "\\\"") + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        using var count = Process.Start(start)!;
        var text = count.StandardOutput.ReadToEnd().Trim();
        count.WaitForExit();
        return int.TryParse(text, out var number) ? number : -1;
    }
}

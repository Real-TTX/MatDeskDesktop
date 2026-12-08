using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Avalonia.Headless.XUnit;
using Mat.Remote.Contracts.Desk;
using ThixDesk.Core.Business;
using ThixDesk.Core.Models;
using ThixDesk.Dialogs;
using ThixDesk.Sessions;

namespace ThixDesk.UiTests;

/// <summary>
/// "Unbeaufsichtigter Zugriff" against a real Matgate and a real agent (docs/thixdesk-plan.md, step 9.3). Opt-in (THIXDESK_E2E_UNATTENDED=1 besides THIXDESK_E2E_DESK, _USER and _PASSWORD, and
/// THIXDESK_E2E_AGENT_EXE = <c>matgate-agent.exe</c> of Matgate 0.18): ThixDesk signs in and has the server make the device; the agent is NOT installed as a service (that needs administrator
/// rights - nothing here installs anything) but started as <c>matgate-agent run --config</c> with the settings the setup would write (the token of the device, the server's address, screen only,
/// <c>MATGATE_AGENT_SCREEN_TEST=1</c>: a generated picture). Then the device shows as online in ThixDesk's list, in the waiting sessions, and a session opens WITHOUT a password and WITHOUT a question -
/// Matgate's rights are what counts for a device - and shows the picture; another user would not see it (the server's tests prove that). At the end the device is taken away and the agent is refused.
/// </summary>
public sealed partial class DeskEndToEndTests
{
    [AvaloniaFact]
    public void A_device_that_the_server_made_is_reached_by_its_owner_without_a_password_or_a_question()
    {
        var agentExe = Environment.GetEnvironmentVariable("THIXDESK_E2E_AGENT_EXE");
        if (Server is null || Environment.GetEnvironmentVariable("THIXDESK_E2E_UNATTENDED") != "1" || agentExe is null)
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

        var supported = UnattendedAccess.ServerSupportsAsync(account.Id);
        Wait(supported, TimeSpan.FromSeconds(30));
        Assert.True(supported.Result.Supported, supported.Result.Message);

        var register = DeskClient.RegisterDeviceAsync(account.Id, "E2E-DEVICE", "windows", null, null);
        Wait(register, TimeSpan.FromSeconds(30));
        var device = register.Result;
        Assert.Equal((9, DeviceAssignment.User), (device.DeskId.Length, device.Assigned));

        var folder = Path.Combine(data.Folder, "agent");
        Directory.CreateDirectory(folder);
        var port = FreePort();
        var config = Path.Combine(folder, "matgate-agent.json");
        File.WriteAllText(config, JsonSerializer.Serialize(new
        {
            Token = device.AgentToken,
            Name = "E2E-DEVICE",
            MatgateUrl = Server,
            Port = port,
            ListenAddress = "127.0.0.1",
            Screen = true,
            DeskManaged = true,
            Roots = Array.Empty<object>(),
            Terminals = Array.Empty<object>(),
            Tunnel = false,
            AutoUpdate = false,
        }));
        var start = new ProcessStartInfo(agentExe, ["run", "--config", config]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["MATGATE_AGENT_SCREEN_TEST"] = "1";
        using var agent = Process.Start(start)!;
        try
        {
            WaitUntil(() =>
            {
                var devices = DeskClient.DevicesAsync(account.Id);
                Wait(devices, TimeSpan.FromSeconds(15));
                return devices.Result.Any(entry => entry.DeskId == device.DeskId && entry.Online);
            }, TimeSpan.FromSeconds(60), "the agent to show as online");

            var sessions = DeskClient.SessionsAsync(account.Id);
            Wait(sessions, TimeSpan.FromSeconds(15));
            var entry = Assert.Single(sessions.Result, item => item.DeskId == device.DeskId);
            Assert.Equal(("device", "E2E-DEVICE"), (entry.Kind, entry.Name));

            // Without a password and without a question: the owner is let in by Matgate's rights.
            var window = SessionWindow.Show(new DeskTarget(account.Id, account.Name, device.DeskId, "E2E-DEVICE"));
            try
            {
                WaitUntil(() => window.IsConnected && window.HasPicture, TimeSpan.FromSeconds(60), $"the picture (state: {window.StateText})");
                Assert.Null(PasswordDialog.Current);
                Screenshot(window, "e2e-unattended-picture");
                Assert.True(window.PictureSize.Width >= 640, $"picture {window.PictureSize}");
            }
            finally
            {
                window.Close();
            }

            // Taking the device away: the server forgets it, and the agent with its old token is refused.
            var remove = DeskClient.RemoveDeviceAsync(account.Id, device.DeskId);
            Wait(remove, TimeSpan.FromSeconds(15));
            Assert.True(remove.Result);
            var after = DeskClient.DevicesAsync(account.Id);
            Wait(after, TimeSpan.FromSeconds(15));
            Assert.DoesNotContain(after.Result, item => item.DeskId == device.DeskId);
        }
        finally
        {
            if (!agent.HasExited)
            {
                agent.Kill(entireProcessTree: true);
            }
        }

        var signOut = DeskServers.SignOutAsync(account.Id);
        Wait(signOut, TimeSpan.FromSeconds(15));
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }
}

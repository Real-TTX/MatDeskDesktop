using System.Net;
using System.Text.RegularExpressions;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using ThixDesk.Core.Business;
using ThixDesk.Core.Models;
using ThixDesk.Dialogs;
using ThixDesk.Sessions;

namespace ThixDesk.UiTests;

/// <summary>
/// ThixDesk against a real desk server and a real desk host (docs/thixdesk-plan.md, step 5): the app sign-in through Matgate's pages (a
/// browser of HttpClient: sign-in form, "ThixDesk zulassen", back to 127.0.0.1), the waiting hosts, and a session with a host started
/// with <c>matgate-agent desk --server &lt;address&gt;</c>: the password (a wrong one first), the question at the host, the picture.
/// Opt-in - Matgate native (<c>dotnet run --project external/Matgate/Matgate</c> with <c>MATGATE_DATA_DIR</c>, <c>MATGATE_ADMIN_USER</c>,
/// <c>MATGATE_ADMIN_PASSWORD</c>, <c>ASPNETCORE_URLS=http://127.0.0.1:18300</c>) and the agent, whose console answers y to every question:
/// THIXDESK_E2E_DESK (address), THIXDESK_E2E_DESK_USER, THIXDESK_E2E_DESK_PASSWORD (the user of the server) and
/// THIXDESK_E2E_HOST_ID, THIXDESK_E2E_HOST_PASSWORD (what the agent shows). THIXDESK_E2E_DECLINE_ID is a second host whose console says no.
/// Start the agents with <c>MATGATE_AGENT_SCREEN_TEST=1</c>: they then show a generated picture and only report input - without it the host shows the
/// REAL screen of the computer and takes the mouse and keys, so the test sends none unless THIXDESK_E2E_SEND_INPUT=1 (which says: the host is in test mode).
/// </summary>
public sealed partial class DeskEndToEndTests
{
    private static readonly string? Server = Environment.GetEnvironmentVariable("THIXDESK_E2E_DESK");
    private static readonly string User = Environment.GetEnvironmentVariable("THIXDESK_E2E_DESK_USER") ?? "";
    private static readonly string Password = Environment.GetEnvironmentVariable("THIXDESK_E2E_DESK_PASSWORD") ?? "";
    private static readonly string HostId = Environment.GetEnvironmentVariable("THIXDESK_E2E_HOST_ID") ?? "";
    private static readonly string HostPassword = Environment.GetEnvironmentVariable("THIXDESK_E2E_HOST_PASSWORD") ?? "";
    private static readonly string DeclineId = Environment.GetEnvironmentVariable("THIXDESK_E2E_DECLINE_ID") ?? "";
    private static readonly bool SendInput = Environment.GetEnvironmentVariable("THIXDESK_E2E_SEND_INPUT") == "1";

    [AvaloniaFact]
    public void Signed_in_ThixDesk_sees_the_waiting_host_and_shows_its_screen_after_the_password_and_the_question()
    {
        if (Server is null)
        {
            return; // opt-in
        }

        using var data = new TestData();
        SettingsService.Update(settings => settings with { ConfirmCloseSession = false, OpenSessionIn = OpenSessionIn.Window });
        // H.264 for real (step 9.1): Cisco's decoder is fetched into the test's data folder; the host (Windows: Media Foundation) encodes, the picture is decoded here.
        H264Codec.FetchForTests = (folder, token) => Matgate.Display.Video.OpenH264Binary.EnsureAsync(folder, null, token);
        var save = DeskServers.SaveAsync(new DeskServerAccount { Name = "Matgate Test", ServerUrl = Server });
        Wait(save, TimeSpan.FromSeconds(30));
        var account = save.Result;
        Assert.Equal(("matgate", true), (account.Kind, account.Version.Length > 0));

        var signIn = DeskServers.SignInAsync(account.Id, url => _ = Task.Run(() => AllowInBrowserAsync(url)));
        Wait(signIn, TimeSpan.FromSeconds(60));
        account = signIn.Result;
        Assert.True(account.IsSignedIn);
        Assert.Equal(User, account.UserName);

        // The hosts that wait (an administrator sees every QuickDesk host).
        var list = DeskClient.SessionsAsync(account.Id);
        Wait(list, TimeSpan.FromSeconds(30));
        var host = Assert.Single(list.Result, entry => entry.DeskId == HostId);
        Assert.Equal(("quick", "E2E-PC", false), (host.Kind, host.Name, host.Busy));

        // A wrong password first: the host says so and asks again; then the right one, then the question at the host (its console says y).
        var target = new DeskTarget(account.Id, account.Name, HostId, host.Name);
        var window = SessionWindow.Show(target);
        try
        {
            WaitUntil(() => PasswordDialog.Current is not null, TimeSpan.FromSeconds(30), "the password dialog");
            Screenshot(window, "e2e-password");
            PasswordDialog.Current!.Answer("falsch1");
            WaitUntil(() => PasswordDialog.Current is not null, TimeSpan.FromSeconds(30), "the second password dialog (after a wrong password)");
            Screenshot(window, "e2e-password-again");
            PasswordDialog.Current!.Answer(HostPassword);
            WaitUntil(() => window.IsConnected && window.HasPicture, TimeSpan.FromSeconds(60), $"the picture (state: {window.StateText})");

            for (var settle = DateTime.UtcNow.AddSeconds(2); DateTime.UtcNow < settle;)
            {
                Pump();
            }

            Screenshot(window, "e2e-picture");
            Assert.True(window.IsConnected, $"not connected: {window.StateText}");
            Assert.True(window.HasPicture, $"no picture ({window.LastDrawError})");
            Assert.True(window.PictureSize.Width >= 640, $"picture {window.PictureSize}");

            // Mouse and keys: the host takes them (the session stays up) - only against a host in test mode, never at a real screen.
            if (SendInput)
            {
                window.View.SendInput(new System.Text.Json.Nodes.JsonObject { ["t"] = "m", ["x"] = 100, ["y"] = 100 });
                window.View.SendInput(new System.Text.Json.Nodes.JsonObject { ["t"] = "b", ["b"] = 0, ["d"] = true });
                window.View.SendInput(new System.Text.Json.Nodes.JsonObject { ["t"] = "b", ["b"] = 0, ["d"] = false });
                for (var settle = DateTime.UtcNow.AddSeconds(1); DateTime.UtcNow < settle;)
                {
                    Pump();
                }

                Assert.True(window.IsConnected, $"the session ended after the input: {window.StateText}");

                // Clipboard, sound and files (step 9.2 and 9.5): the host says what it allows; the sound is asked for (a generated tone in test mode); a file
                // goes to the host's Downloads folder - in test mode a folder in the temp directory, never the real one - and comes back named.
                WaitUntil(() => window.View.Capabilities is { Clipboard: true, Files: true, Audio: true }, TimeSpan.FromSeconds(20), "what the host allows");
                window.View.ShareControls.Sound.IsChecked = true;
                var file = Path.Combine(data.Folder, "e2e-datei.txt");
                File.WriteAllText(file, "Von ThixDesk");
                Wait(window.View.SendFilesAsync([file]), TimeSpan.FromSeconds(30));
                Assert.Contains("liegt im Ordner Downloads", window.View.TransferText, StringComparison.Ordinal);
                var downloads = Path.Combine(Path.GetTempPath(), "Matgate Agent", "Downloads (Test)");
                Assert.Contains(Directory.GetFiles(downloads), saved => Path.GetFileName(saved).StartsWith("e2e-datei", StringComparison.Ordinal));
                for (var settle = DateTime.UtcNow.AddSeconds(1); DateTime.UtcNow < settle;)
                {
                    Pump();
                }

                Assert.True(window.View.IsSoundOn, "the sound was asked for");
                Assert.True(window.IsConnected, $"the session ended after the file: {window.StateText}");
            }

            window.View.MeasureStatus();
            Assert.NotNull(window.View.LatestStatus);
            Assert.Equal("H.264", window.View.FormatLabel);
            Assert.True(window.View.LatestStatus!.Value.Frames >= 0);
        }
        finally
        {
            window.Close();
        }

        for (var round = 0; round < 20; round++)
        {
            Pump();
        }

        // A host whose console says no: "Abgelehnt".
        if (DeclineId.Length > 0)
        {
            var declined = SessionWindow.Show(new DeskTarget(account.Id, account.Name, DeclineId, "E2E-NEIN"));
            try
            {
                // The password first (the person is asked only after it), then the host's console says no.
                WaitUntil(() => PasswordDialog.Current is not null, TimeSpan.FromSeconds(30), "the password dialog of the declining host");
                PasswordDialog.Current!.Answer(Environment.GetEnvironmentVariable("THIXDESK_E2E_DECLINE_PASSWORD") ?? "");
                WaitUntil(() => declined.View.StateText == "Abgelehnt", TimeSpan.FromSeconds(30), $"Abgelehnt (state: {declined.View.StateText})");
                Screenshot(declined, "e2e-declined");
                Assert.Contains("abgelehnt", declined.View.OverlayText, StringComparison.Ordinal);
            }
            finally
            {
                declined.Close();
            }
        }

        var signOut = DeskServers.SignOutAsync(account.Id);
        Wait(signOut, TimeSpan.FromSeconds(15));
        Assert.False(DeskServers.Find(account.Id)!.IsSignedIn);
    }

    // What a person does in the browser: signs in to Matgate, presses "Zulassen"; the browser follows back to ThixDesk.
    private static async Task AllowInBrowserAsync(string authorizeUrl)
    {
        using var handler = new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false };
        using var browser = new HttpClient(handler);
        var authorize = new Uri(authorizeUrl);
        var login = await browser.PostAsync(new Uri(authorize, "/login"), new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["username"] = User,
            ["password"] = Password,
            ["returnUrl"] = authorize.PathAndQuery,
        }));
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);

        var page = await browser.GetStringAsync(authorize);
        Assert.Contains("data-app-allow", page, StringComparison.Ordinal);
        var fields = HiddenField().Matches(page)
            .GroupBy(match => match.Groups[1].Value)
            .ToDictionary(group => group.Key, group => WebUtility.HtmlDecode(group.First().Groups[2].Value));
        fields["decision"] = "allow";
        var answer = await browser.PostAsync(new Uri(authorize, "/app/authorize"), new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
        var back = answer.Headers.Location!;
        Assert.Equal("127.0.0.1", back.Host);
        await browser.GetStringAsync(back);
    }

    private static void Screenshot(SessionWindow window, string name)
    {
        if (Environment.GetEnvironmentVariable("THIXDESK_SCREENSHOTS") is { } shots)
        {
            Directory.CreateDirectory(shots);
            Pump();
            window.CaptureRenderedFrame()?.Save(Path.Combine(shots, $"{name}.png"));
        }
    }

    private static void WaitUntil(Func<bool> condition, TimeSpan timeout, string what)
    {
        for (var until = DateTime.UtcNow + timeout; DateTime.UtcNow < until && !condition();)
        {
            Pump();
        }

        Assert.True(condition(), $"timed out waiting for {what}");
    }

    private static void Wait(Task task, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (!task.IsCompleted && DateTime.UtcNow < until)
        {
            Pump();
        }

        Assert.True(task.IsCompleted, "timed out");
        task.GetAwaiter().GetResult();
    }

    private static void Pump()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Thread.Sleep(50);
    }

    [GeneratedRegex("""<input type="hidden" name="([^"]+)" value="([^"]*)">""")]
    private static partial Regex HiddenField();
}

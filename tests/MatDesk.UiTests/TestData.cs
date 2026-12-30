using Matgate.Agent.Install;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace MatDesk.UiTests;

/// <summary>
/// Every test gets its own data folder, no servers, a token store in memory, no machine policies and nothing running. Nothing a test does
/// touches the real data, settings, Keychain or registry, and no browser or folder is opened by the system.
/// </summary>
internal sealed class TestData : IDisposable
{
    public TestData()
    {
        UiTestApp.BeginTest();
        Folder = Path.Combine(Path.GetTempPath(), "matdesk-uitests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
        AppPaths.UseDirectoryForTests(Folder);
        SettingsStore.Reset();
        TokenStore.UseMemoryForTests(true);
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        AutostartService.UseInMemoryEntry(false);
        DeskServers.HandlerForTests = null;
        // no built-in master (it would be the real desk.matcloud.info): a test that wants it points it at a fake address (DeskServers.MasterAddress); the address the master had
        // before (desk.thixapps.de) is a stand-in too (MasterServerTests.FormerStandIn)
        DeskServers.MasterAddress = null;
        DeskServers.FormerMasterAddresses = ["https://old-desk.example.net"];
        DeskClient.DownloadsFolderForTests = Path.Combine(Folder, "Downloads");
        ServerSocket.ConnectForTests = null;
        Ui.OpenExternalForTests = Opened.Add;
        ResetSharing();
        // No test fetches Cisco's decoder from the network: a session that wants H.264 finds the fetch failing and uses tiles (a test that wants more sets its own).
        H264Codec.ResetForTests();
        H264Codec.FetchForTests = (_, _) => throw new HttpRequestException("offline in tests");
        // Step 15: a session never listens on the network in tests (the firewall would ask) and never needs a graphics card; DeskTests.Lan sets its own.
        DeskScreen.OpenLanListener = () => null;
        DeskScreen.PyrowaveProblem = () => "no PyroWave in tests";
    }

    // Sharing is static (one host per program): every test starts and ends with it off, with nobody asking and no agent, elevation or installed program of a test left behind.
    private static void ResetSharing()
    {
        ShareThisPc.StopForExit();
        RememberPrompt.Reset();
        ShareThisPc.Ask = null;
        ShareThisPc.AskUsb = null;
        ShareThisPc.UsbAttacherForTests = null;
        // step 14 B: no real usbipd, msiexec, UAC or registry
        MatDesk.Core.Business.Usb.UsbipdWin.ResetForTests();
        MatDesk.Core.Business.Usb.DeskUsbRules.ResetForTests();
        DeskScreen.UsbConnectForTests = null;
        DeskScreen.UsbOnAnySystemForTests = false;
        ShareThisPc.RetryDelayForTests = null;
        ShareThisPc.PasswordForTests = null;
        AgentPackage.HandlerForTests = null;
        ElevatedAgent.RunnerForTests = null;
        // no agent installed, whatever this computer has (a real one would show "Agent entfernen" in every test)
        ElevatedAgent.InstalledProgramForTests = () => Path.Combine(Path.GetTempPath(), "matdesk-uitests", "no-agent", "matgate-agent");
        UnattendedAccess.AgentIsDeskForTests = () => null;
        UnattendedAccess.OnlineWaitForTests = null;
        UnattendedAccess.PollForTests = TimeSpan.FromSeconds(1);
        MachineIdentity.ForTests = "test-machine-1";
        Environment.SetEnvironmentVariable("MATGATE_AGENT_SCREEN_TEST", "1");
    }

    public string Folder { get; }

    /// <summary>What would have been opened in the browser or file manager.</summary>
    public List<string> Opened { get; } = [];

    public void Dispose()
    {
        try
        {
            UiTestApp.CloseWindows();
        }
        finally
        {
            Restore();
        }
    }

    private void Restore()
    {
        ResetSharing();
        Ui.OpenExternalForTests = null;
        H264Codec.ResetForTests();
        DeskServers.HandlerForTests = null;
        DeskServers.MasterAddress = null; // never the real one in a test process
        DeskServers.FormerMasterAddresses = ["https://old-desk.example.net"];
        DeskClient.DownloadsFolderForTests = null;
        ServerSocket.ConnectForTests = null;
        AccessPolicy.UsePolicyReaderForTests(null);
        AutostartService.UseInMemoryEntry(null);
        TokenStore.UseMemoryForTests(false);
        SettingsStore.Reset();
        AppPaths.UseDirectoryForTests(null);
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Where the sources are, for the tests that read them: the folder of MatDesk.slnx above the test run.</summary>
internal static class Repository
{
    public static string Root { get; } = Find();

    private static string Find()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "MatDesk.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new DirectoryNotFoundException("MatDesk.slnx was not found above " + AppContext.BaseDirectory);
    }
}

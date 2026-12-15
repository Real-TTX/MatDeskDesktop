using Matgate.Agent.Install;
using MatCloud.Contract;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace MatDesk.Tests;

/// <summary>
/// Every test gets its own data folder, a token store in memory and no machine policies, and no server answers until a test says so.
/// Nothing a test does touches the real data, settings, Keychain or registry.
/// </summary>
internal sealed class TestData : IDisposable
{
    public static TestData Current { get; private set; } = null!;

    public TestData()
    {
        Current = this;
        Folder = Path.Combine(Path.GetTempPath(), "matdesk-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
        AppPaths.UseDirectoryForTests(Folder);
        SettingsStore.Reset();
        TokenStore.UseMemoryForTests(true);
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        DeskServers.HandlerForTests = null;
        // no built-in master (it would be the real desk.matcloud.info): a test that wants it points it at a fake address (DeskServers.MasterAddress); the address the master had
        // before (desk.thixapps.de) is a stand-in too (MasterServerTests.FormerStandIn)
        DeskServers.MasterAddress = null;
        DeskServers.FormerMasterAddresses = ["https://old-desk.example.net"];
        DeskClient.DownloadsFolderForTests = Path.Combine(Folder, "Downloads");
        ServerSocket.ConnectForTests = null;
        CloudHandoff.Folder = Path.Combine(Folder, "handoff"); // never the sign-in a real MatLauncher left
        CloudClient.HandlerForTests = null;
        CloudSyncService.ResetForTests();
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
        ShareThisPc.RetryDelayForTests = null;
        ShareThisPc.PasswordForTests = null;
        AgentPackage.HandlerForTests = null;
        ElevatedAgent.RunnerForTests = null;
        ElevatedAgent.InstalledProgramForTests = null;
        // The real status pipe of this PC (an ordinary Matgate agent may run here) is never asked: an installed test agent does not answer.
        UnattendedAccess.AgentIsDeskForTests = () => null;
        UnattendedAccess.OnlineWaitForTests = null;
        UnattendedAccess.ExistingDescriptionForTests = null;
        UnattendedAccess.PollForTests = TimeSpan.FromSeconds(1);
        MachineIdentity.ForTests = "test-machine-1";
        // step 14 B: no real usbipd, msiexec, UAC or registry - a test that wants USB sets its fakes
        MatDesk.Core.Business.Usb.UsbipdWin.ResetForTests();
        MatDesk.Core.Business.Usb.DeskUsbRules.ResetForTests();
        MatDesk.Core.Business.Usb.UsbWords.Language = null;
        DeskScreen.UsbConnectForTests = null;
        DeskScreen.UsbOnAnySystemForTests = false;
        Environment.SetEnvironmentVariable("MATGATE_AGENT_SCREEN_TEST", "1");
    }

    public string Folder { get; }

    public void Dispose()
    {
        ResetSharing();
        CloudSyncService.Stop();
        H264Codec.ResetForTests();
        CloudClient.HandlerForTests = null;
        CloudHandoff.Folder = CloudHandoff.DefaultFolder();
        DeskServers.HandlerForTests = null;
        DeskServers.MasterAddress = null; // never the real one in a test process
        DeskServers.FormerMasterAddresses = ["https://old-desk.example.net"];
        DeskClient.DownloadsFolderForTests = null;
        ServerSocket.ConnectForTests = null;
        AccessPolicy.UsePolicyReaderForTests(null);
        TokenStore.UseMemoryForTests(false);
        SettingsStore.Reset();
        AppPaths.UseDirectoryForTests(null);
        AppClock.Pin(null);
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}

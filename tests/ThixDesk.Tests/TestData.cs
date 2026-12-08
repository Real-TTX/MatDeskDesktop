using MatCloud.Contract;
using ThixDesk.Core.Business;
using ThixDesk.Core.Infrastructure;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace ThixDesk.Tests;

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
        Folder = Path.Combine(Path.GetTempPath(), "thixdesk-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
        AppPaths.UseDirectoryForTests(Folder);
        SettingsStore.Reset();
        TokenStore.UseMemoryForTests(true);
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        DeskServers.HandlerForTests = null;
        DeskClient.DownloadsFolderForTests = Path.Combine(Folder, "Downloads");
        ServerSocket.ConnectForTests = null;
        CloudHandoff.Folder = Path.Combine(Folder, "handoff"); // never the sign-in a real ThixLauncher left
        CloudClient.HandlerForTests = null;
        CloudSyncService.ResetForTests();
        // No test fetches Cisco's decoder from the network: a session that wants H.264 finds the fetch failing and uses tiles (a test that wants more sets its own).
        H264Codec.ResetForTests();
        H264Codec.FetchForTests = (_, _) => throw new HttpRequestException("offline in tests");
    }

    public string Folder { get; }

    public void Dispose()
    {
        CloudSyncService.Stop();
        H264Codec.ResetForTests();
        CloudClient.HandlerForTests = null;
        CloudHandoff.Folder = CloudHandoff.DefaultFolder();
        DeskServers.HandlerForTests = null;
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

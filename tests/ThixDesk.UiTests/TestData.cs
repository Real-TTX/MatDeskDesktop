using ThixDesk.Core.Business;
using ThixDesk.Core.Infrastructure;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace ThixDesk.UiTests;

/// <summary>
/// Every test gets its own data folder, no servers, a token store in memory, no machine policies and nothing running. Nothing a test does
/// touches the real data, settings, Keychain or registry, and no browser or folder is opened by the system.
/// </summary>
internal sealed class TestData : IDisposable
{
    public TestData()
    {
        Folder = Path.Combine(Path.GetTempPath(), "thixdesk-uitests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
        AppPaths.UseDirectoryForTests(Folder);
        SettingsStore.Reset();
        TokenStore.UseMemoryForTests(true);
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        AutostartService.UseInMemoryEntry(false);
        DeskServers.HandlerForTests = null;
        DeskClient.DownloadsFolderForTests = Path.Combine(Folder, "Downloads");
        ServerSocket.ConnectForTests = null;
        Ui.OpenExternalForTests = Opened.Add;
        // No test fetches Cisco's decoder from the network: a session that wants H.264 finds the fetch failing and uses tiles (a test that wants more sets its own).
        H264Codec.ResetForTests();
        H264Codec.FetchForTests = (_, _) => throw new HttpRequestException("offline in tests");
    }

    public string Folder { get; }

    /// <summary>What would have been opened in the browser or file manager.</summary>
    public List<string> Opened { get; } = [];

    public void Dispose()
    {
        Ui.OpenExternalForTests = null;
        H264Codec.ResetForTests();
        DeskServers.HandlerForTests = null;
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

/// <summary>Where the sources are, for the tests that read them: the folder of ThixDesk.slnx above the test run.</summary>
internal static class Repository
{
    public static string Root { get; } = Find();

    private static string Find()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "ThixDesk.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new DirectoryNotFoundException("ThixDesk.slnx was not found above " + AppContext.BaseDirectory);
    }
}

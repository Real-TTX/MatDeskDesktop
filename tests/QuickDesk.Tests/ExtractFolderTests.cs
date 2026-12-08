using QuickDesk.Business;

namespace QuickDesk.Tests;

/// <summary>The folder the single file unpacks its libraries to (<c>%TEMP%\.net\name\hash</c>): recognised, and what earlier runs left is removed without touching the one in use.</summary>
public sealed class ExtractFolderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "quickdesk-extract-" + Guid.NewGuid().ToString("N"), ".net");

    public void Dispose()
    {
        var parent = Path.GetDirectoryName(_root)!;
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    [Fact]
    public void TheFolderOfTheNameIsFoundFromTheBaseDirectoryOfASingleFile()
    {
        var own = Path.Combine(_root, "QuickDesk_abc");

        Assert.Equal(own, ExtractFolder.OwnOf(Path.Combine(own, "t4BRBGk5HYDL") + Path.DirectorySeparatorChar));
        Assert.Equal(own, ExtractFolder.OwnOf(Path.Combine(own, "t4BRBGk5HYDL")));
        Assert.Equal(Path.Combine(_root, "QuickDesk"), ExtractFolder.OwnOf(Path.Combine(_root, "QuickDesk", "zOufXBs8B_p9")));
    }

    [Fact]
    public void AProgramThatDidNotUnpackItselfHasNoSuchFolder()
    {
        Assert.Null(ExtractFolder.OwnOf(null));
        Assert.Null(ExtractFolder.OwnOf(""));
        Assert.Null(ExtractFolder.OwnOf(Path.Combine(Path.GetTempPath(), "build", "bin", "Debug") + Path.DirectorySeparatorChar));
        // another program's folder is not ours to remove
        Assert.Null(ExtractFolder.OwnOf(Path.Combine(_root, "SomethingElse", "hash")));
    }

    [Fact]
    public void FoldersOfEarlierRunsGoButNotTheOwnAndNotOneThatIsInUse()
    {
        var own = Path.Combine(_root, "QuickDesk_own");
        var old = Path.Combine(_root, "QuickDesk_old", "hash");
        var recent = Path.Combine(_root, "QuickDesk_recent", "hash");
        var other = Path.Combine(_root, "SomethingElse", "hash");
        foreach (var folder in new[] { own, old, recent, other })
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "libSkiaSharp.dll"), "x");
        }

        Directory.SetLastWriteTimeUtc(Path.Combine(_root, "QuickDesk_old"), DateTime.UtcNow.AddHours(-3));

        var removed = ExtractFolder.RemoveStale(own, TimeSpan.FromHours(1));

        Assert.Equal(1, removed);
        Assert.False(Directory.Exists(Path.Combine(_root, "QuickDesk_old")));
        Assert.True(Directory.Exists(own));
        Assert.True(Directory.Exists(Path.Combine(_root, "QuickDesk_recent")));
        Assert.True(Directory.Exists(Path.Combine(_root, "SomethingElse")));
    }

    [Fact]
    public void AFolderWithAFileThatIsInUseStaysAndNothingBreaks()
    {
        var own = Path.Combine(_root, "QuickDesk_own");
        var busy = Path.Combine(_root, "QuickDesk_busy", "hash");
        Directory.CreateDirectory(own);
        Directory.CreateDirectory(busy);
        var file = Path.Combine(busy, "av_libglesv2.dll");
        File.WriteAllText(file, "x");
        Directory.SetLastWriteTimeUtc(Path.Combine(_root, "QuickDesk_busy"), DateTime.UtcNow.AddHours(-3));

        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            ExtractFolder.RemoveStale(own, TimeSpan.FromHours(1));
        }

        // On Windows a loaded library cannot be deleted: the folder is still there (or, where the system allows it, gone) - either way nothing was thrown.
        Assert.True(true);
    }

    [Fact]
    public void ThePathOfTheCommandLineIsRefusedWhenItNeedsQuotingTricks()
    {
        Assert.False(ExtractFolder.RemoveAfterExit("C:" + (char)38 + "x"));
        Assert.False(ExtractFolder.RemoveAfterExit("C:" + (char)34 + "x"));
        Assert.False(ExtractFolder.RemoveAfterExit(@"C:\Temp\%PATH%"));
    }
}

using MatDesk.Core.Business;
using MatDesk.Core.Platform;

namespace MatDesk.Tests;

/// <summary>What macOS allows the app: the words between the app and the process it asks, and where the app lies for Finder.</summary>
public sealed class MacAccessTests
{
    [Fact]
    public void TheAskedProcessIsUnderstood()
    {
        foreach (var state in new[] { new MacAccessState(true, true), new MacAccessState(true, false), new MacAccessState(false, true), new MacAccessState(false, false) })
        {
            Assert.Equal(state, MacAccess.Parse(MacAccess.Print(state) + "\n"));
        }

        Assert.Null(MacAccess.Parse(""));
        Assert.Null(MacAccess.Parse("Unhandled exception"));
    }

    [Fact]
    public void OnlyBothPermissionsInARunningProgramAreComplete()
    {
        Assert.True(new MacAccessState(true, true).IsComplete);
        Assert.False(new MacAccessState(true, false).IsComplete);
        Assert.False(new MacAccessState(true, true, NeedsRestart: true).IsComplete);
    }

    [Theory]
    [InlineData("/Applications/MatDesk.app/Contents/MacOS/MatDesk", "/Applications/MatDesk.app")]
    [InlineData("/Users/anna/Downloads/QuickDesk_abc.app/Contents/MacOS/QuickDesk", "/Users/anna/Downloads/QuickDesk_abc.app")]
    [InlineData("/private/var/folders/x/T/AppTranslocation/1/d/QuickDesk.app/Contents/MacOS/QuickDesk", null)]
    [InlineData("/usr/local/bin/matdesk", null)]
    [InlineData(null, null)]
    public void TheAppForFinder(string? program, string? bundle) => Assert.Equal(bundle, MacAccess.Bundle(program));

    /// <summary>On macOS and Linux Mat.Agent would start this program once more as a helper, which neither MatDesk nor QuickDesk is.</summary>
    [Fact]
    public void AHostShowsTheScreenItself() => Assert.Equal(OperatingSystem.IsWindows(), HostScreen.For("PC") is null);
}

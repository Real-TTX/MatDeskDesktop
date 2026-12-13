using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;

namespace MatDesk.Tests;

/// <summary>
/// Step 14 A in the session (docs/thixdesk-plan.md, "Gespeicherte Computer mit Einstellungen"): the computer's resolution and quality go into the socket's address, the resolution is
/// said again as the person's choice (fitUser) after screen.ready, the bar's quality reaches the host as Matgate's browser viewer maps it, and "tiles" keeps H.264 away.
/// </summary>
public sealed partial class DeskTests
{
    [Fact]
    public async Task TheComputersResolutionAndQualityGoIntoTheAddressAndTheResolutionIsSaidAsTheChoiceOfThePerson()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenScreensAsync(screenServer, new DeskScreenOptions(Mark, ChosenMonitor: 1, Resolution: "1920x1080", Quality: "balanced"), TwoMonitors(), shown: 1);

        var query = LoopbackCallback.ParseQuery(screenServer.Asked!.Query.TrimStart('?'));
        Assert.Equal("1920x1080", query["resolution"]);
        Assert.Equal("medium", query["quality"]);
        Assert.Equal("1", query["monitor"]);
        Assert.Equal(("1920x1080", "balanced"), (session.Screen.AskedResolution, session.Screen.Quality));

        var (_, said) = await session.NextOfAsync("screen.config", config => config["resolution"] is not null);
        Assert.Equal("1920x1080", said["resolution"]!.GetValue<string>());
        Assert.True(said[ScreenFrames.FitUser]!.GetValue<bool>());
        Assert.Equal(1280, said["fitWidth"]!.GetValue<int>());
    }

    [Fact]
    public async Task WithoutSettingsTheAddressStaysAsItWasAndNoResolutionIsSaid()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenScreensAsync(screenServer, new DeskScreenOptions(Mark), null);
        var query = LoopbackCallback.ParseQuery(screenServer.Asked!.Query.TrimStart('?'));
        Assert.Equal("native", query["resolution"]);
        Assert.False(query.ContainsKey("quality"));

        // the first thing after the ready is the mark; a quality chosen now is the next - no resolution in between
        var mark = await session.NextAsync();
        Assert.Equal(Mark, mark.Data[ScreenFrames.SelfMark]!.GetValue<string>());
        session.Screen.SetQuality("low");
        var next = await session.NextAsync();
        Assert.Equal("screen.config", next.Op);
        Assert.Null(next.Data["resolution"]);
        Assert.Equal("low", next.Data["quality"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("high", "auto")]
    [InlineData("balanced", "medium")]
    [InlineData("low", "low")]
    public async Task TheQualityOfTheBarReachesTheHostAsTheBrowserViewerMapsIt(string chosen, string sent)
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        // start from another value, so that every choice is a change
        await using var session = await OpenScreensAsync(screenServer, new DeskScreenOptions(Quality: chosen == "low" ? "high" : "low"), null);
        session.Screen.SetQuality(chosen);
        var (_, config) = await session.NextOfAsync("screen.config", item => item["quality"] is not null);
        Assert.Equal(sent, config["quality"]!.GetValue<string>());
        Assert.Equal(chosen, session.Screen.Quality);

        // a value the contract does not know changes nothing
        session.Screen.SetQuality("ultra");
        Assert.Equal(chosen, session.Screen.Quality);
    }

    [Fact]
    public async Task TilesInTheComputersSettingsKeepHtwoSixFourAwayAndSaySo()
    {
        using var data = new TestData();
        using var screenServer = FakeDeskScreenServer.Install();
        await using var session = await OpenScreensAsync(screenServer, new DeskScreenOptions(Picture: DeskApi.PictureTiles), null, h264Library: Path.Combine(data.Folder, "no-decoder.dll"));
        var query = LoopbackCallback.ParseQuery(screenServer.Asked!.Query.TrimStart('?'));
        Assert.Equal(DeskApi.PictureTiles, query["picture"]);
        Assert.Contains("für diesen Computer eingestellt", session.Screen.PictureText, StringComparison.Ordinal);
    }

    [Fact]
    public void TheAppsOwnValuesAndTheMappingsOfTheContract()
    {
        Assert.Equal("auto", DeskConnectionChoices.HostQuality(null));
        Assert.Equal("auto", DeskConnectionChoices.HostQuality("auto"));
        Assert.Equal("native", DeskConnectionChoices.SocketResolution("10x10"));
        Assert.Equal("auto", DeskConnectionChoices.SocketResolution("auto"));
        Assert.Equal("2560x1440", DeskConnectionChoices.SocketResolution("2560x1440"));
        foreach (var resolution in DeskConnectionChoices.Resolutions)
        {
            Assert.True(DeskConnectionSettings.IsResolution(resolution), resolution);
        }

        Assert.All(DeskConnectionChoices.Qualities, quality => Assert.Contains(quality, DeskConnectionSettings.Qualities));
        Assert.Null(new DeskConnectionSettings { Monitor = DeskConnectionChoices.Monitors.Max(), Quality = "low", Picture = "tiles", Resolution = "auto" }.Problem());
    }
}

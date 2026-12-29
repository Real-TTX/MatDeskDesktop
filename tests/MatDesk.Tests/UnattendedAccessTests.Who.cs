using Matgate.Agent.Install;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Tests;

/// <summary>
/// "Unbeaufsichtigter Zugriff" names itself (core step 11, agent 0.20): <c>--supporter</c>, <c>--server-name</c> and <c>--origin matdesk</c> for an agent that knows them, nothing for an older one;
/// and setting up its own earlier access once more (which named nobody) is no "replacement of somebody else's" - no exit 9, no question.
/// </summary>
public sealed partial class UnattendedAccessTests
{
    private static string[] SetupArguments(Rig rig) => rig.Elevation.Runs.Last().Arguments;

    private static string After(string[] arguments, string name) => arguments[Array.IndexOf(arguments, name) + 1];

    /// <summary>A device of this computer that MatDesk made before (found by the machine id), so that the installed agent can be taken for the user's own.</summary>
    private static void OwnEarlierDevice(Rig rig, bool online = true) =>
        rig.Server.Devices.Add(new DeviceEntry("111222333", AppInfo.MachineName, Os, online, DeviceAssignment.User, null, MachineIdentity.InstallId));

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task AnAgentFrom020OnIsToldWhoTheDeviceIsForAndWhichServerAndThatMatDeskMadeIt()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data);
        rig.Release.Version = "0.20.0.12";

        await UnattendedAccess.EnableAsync(rig.Account.Id, groupId: null);

        var arguments = SetupArguments(rig);
        Assert.Equal("Anna Schmidt", After(arguments, "--supporter")); // the shown name of the signed-in user
        Assert.Equal(rig.Account.Name, After(arguments, "--server-name"));
        Assert.Equal(DeviceOrigins.ThixDesk, After(arguments, "--origin"));
        Assert.DoesNotContain("--replace", arguments); // nothing was installed before: nothing to replace
        // still the file for the token, never the command line
        Assert.Equal(rig.Server.LastAgentToken, rig.Elevation.Runs.Last().Token);
        Assert.DoesNotContain(rig.Server.LastAgentToken, string.Join(' ', arguments), StringComparison.Ordinal);
    }

    [TheoryNotOnLinux("there is no unattended access on Linux")]
    [InlineData("0.18.0.57")]
    [InlineData("0.19.9.1")]
    public async Task AnOlderAgentGetsNoneOfTheNewArgumentsBecauseItDoesNotKnowThemAndMustStayUsable(string version)
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data);
        rig.Release.Version = version;

        await UnattendedAccess.EnableAsync(rig.Account.Id, groupId: null);

        var arguments = SetupArguments(rig);
        Assert.DoesNotContain("--supporter", arguments);
        Assert.DoesNotContain("--server-name", arguments);
        Assert.DoesNotContain("--origin", arguments);
    }

    [Fact]
    public void TheNamesAreTheDisplayNameOrTheUserNameCleanedLikeTheAgentDoesAndNothingWithoutAny()
    {
        Assert.Equal(("anna", "Support Büro"), UnattendedAccess.WhoOf(new DeskServerAccount { DisplayName = " ", UserName = "anna", Name = "Support Büro" }));
        Assert.Null(UnattendedAccess.WhoOf(new DeskServerAccount { Name = "Support Büro" }));
        // no control or format characters (U+202E reverses text), 60 characters
        var cleaned = UnattendedAccess.WhoOf(new DeskServerAccount { DisplayName = "A‮B" + new string('x', 80), Name = "" });
        Assert.Equal(60, cleaned!.Value.Supporter.Length);
        Assert.DoesNotContain('‮', cleaned.Value.Supporter);
        Assert.Equal("", cleaned.Value.Server);
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task AnAccountWithoutAServerNameSendsOnlyTheSupporterAndTheOrigin()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data);
        rig.Release.Version = "0.20.0.12";
        SettingsService.UpdateServers(settings => settings with { Servers = [.. settings.Servers.Select(server => server with { Name = "" })] });

        await UnattendedAccess.EnableAsync(rig.Account.Id, groupId: null);

        var arguments = SetupArguments(rig);
        Assert.Contains("--supporter", arguments);
        Assert.DoesNotContain("--server-name", arguments);
        Assert.Contains("--origin", arguments);
    }

    [TheoryNotOnLinux("there is no unattended access on Linux")]
    [InlineData(null)] // an agent before 0.20 does not answer as a desk device on the status pipe
    [InlineData("eine bestehende Fernwartung")] // an agent that answers, but names nobody
    public async Task TheOwnEarlierAccessThatNamedNobodyIsSetUpAgainWithTheNameAndWithoutTheQuestion(string? pipe)
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data, installed: true);
        rig.Release.Version = "0.20.0.12";
        OwnEarlierDevice(rig);
        UnattendedAccess.ExistingDescriptionForTests = () => pipe;

        var status = await UnattendedAccess.EnableAsync(rig.Account.Id, groupId: null);

        Assert.True(status.IsOn);
        var arguments = SetupArguments(rig);
        Assert.Contains("--replace", arguments);
        Assert.Equal("Anna Schmidt", After(arguments, "--supporter"));
        Assert.Equal("111222333", UnattendedAccess.Current!.DeskId); // the same device, renewed
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task AnAccessThatNamesSomebodyElseOrIsNotKnownToBeThisComputersOwnStaysAQuestion()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data, installed: true);
        rig.Release.Version = "0.20.0.12";
        rig.Elevation.ExitCode = ElevatedAgent.SetupWouldReplace;

        // 1: a supporter's permanent access (it names the supporter) - even with an earlier device of this computer
        OwnEarlierDevice(rig);
        UnattendedAccess.ExistingDescriptionForTests = () => "Anna Meier (Matgate)";
        var needed = await Assert.ThrowsAsync<ReplacementNeededException>(() => UnattendedAccess.EnableAsync(rig.Account.Id, groupId: null));
        Assert.Equal("Anna Meier (Matgate)", needed.Existing);
        Assert.DoesNotContain("--replace", SetupArguments(rig));

        // 2: an agent that is installed but does not answer (stopped): not known to be the user's own
        rig.Server.Devices.Clear();
        OwnEarlierDevice(rig);
        UnattendedAccess.ExistingDescriptionForTests = () => "die bestehende Einrichtung des Matgate-Agents auf diesem PC";
        await Assert.ThrowsAsync<ReplacementNeededException>(() => UnattendedAccess.EnableAsync(rig.Account.Id, groupId: null));
        Assert.DoesNotContain("--replace", SetupArguments(rig));

        // 3: nameless, with an earlier device of this computer on the server that is NOT connected: the installed agent is not shown to be that device's (it may point to another server or be another
        // Windows user's access; the old device of an access that moved stays in the list of its server)
        rig.Server.Devices.Clear();
        OwnEarlierDevice(rig, online: false);
        UnattendedAccess.ExistingDescriptionForTests = () => null;
        await Assert.ThrowsAsync<ReplacementNeededException>(() => UnattendedAccess.EnableAsync(rig.Account.Id, groupId: null));
        Assert.DoesNotContain("--replace", SetupArguments(rig));

        // 4: nameless, but this computer has no device of this account on the server (the access may be another user's on this PC)
        rig.Server.Devices.Clear();
        UnattendedAccess.ExistingDescriptionForTests = () => null;
        await Assert.ThrowsAsync<ReplacementNeededException>(() => UnattendedAccess.EnableAsync(rig.Account.Id, groupId: null));
        Assert.DoesNotContain("--replace", SetupArguments(rig));
        Assert.Null(UnattendedAccess.Current);
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task WithAnOlderAgentThatCannotNameTheDeviceNothingIsReplacedEither()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data, installed: true);
        OwnEarlierDevice(rig); // release 0.18: no names are passed, the old setup had none: the same device for the agent, no replacement
        UnattendedAccess.ExistingDescriptionForTests = () => null;

        await UnattendedAccess.EnableAsync(rig.Account.Id, groupId: null);

        Assert.DoesNotContain("--replace", SetupArguments(rig));
    }
}

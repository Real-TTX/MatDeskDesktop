using Matgate.Agent.Install;
using System.Net;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Tests;

/// <summary>"Unbeaufsichtigter Zugriff": the checked program cannot be swapped before it is started, the status codes of macOS, an agent MatDesk does not know, the uninstall of MatDesk, and the account it hangs on.</summary>
public sealed partial class UnattendedAccessTests
{
    [Fact]
    public async Task TheCheckedProgramIsHeldWhileItIsStartedWithAdministratorRightsAndReleasedAfterwards()
    {
        if (!OperatingSystem.IsWindows())
        {
            // Elsewhere the lock is only advisory; the elevated shell command checks the checksum again on a copy of root's (see the macOS tests).
            return;
        }

        using var data = new TestData();
        var rig = await SetUpAsync(data);
        var blocked = new List<string>();
        rig.Elevation.WhileRunning = program =>
        {
            Assert.Throws<IOException>(() => new FileStream(program, FileMode.Open, FileAccess.Write, FileShare.None).Dispose());
            Assert.Throws<IOException>(() => File.Delete(program));
            Assert.Throws<IOException>(() => File.Move(program, program + ".swapped"));
            blocked.Add(program);
        };

        await UnattendedAccess.EnableAsync(rig.Account.Id, null);

        Assert.Single(blocked);
        // Afterwards it is free again (an update of the agent replaces it).
        new FileStream(blocked[0], FileMode.Open, FileAccess.Write, FileShare.None).Dispose();
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task AProgramFileThatWasChangedAfterTheCheckIsNotTrustedButLoadedAgain()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data);
        var path = Path.Combine(data.Folder, "agent", "0.18.0.57", AgentPackage.ProgramName(AgentPackage.Platform!));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "somebody's own program");

        await UnattendedAccess.EnableAsync(rig.Account.Id, null);

        Assert.Equal(rig.Release.Program, File.ReadAllBytes(path));
        Assert.Contains(rig.Release.Asked, asked => asked.EndsWith(AgentPackage.ProgramName(AgentPackage.Platform!), StringComparison.Ordinal));
    }

    [Fact]
    public void TheExitCodeOfTheAgentComesBackFromMacOsInTheOutputAndACancelledPasswordWindowIsDeclined()
    {
        // osascript ends with 1 for every status but 0; the agent's own status is on the last line.
        Assert.Equal((3, false), ElevatedAgent.ParseMacResult("Installed, but the agent does not answer yet.\n\n__exit=3\n", "execution error: Command failed (1)", 1));
        Assert.Equal((4, false), ElevatedAgent.ParseMacResult("__exit=4", "", 1));
        Assert.Equal((0, false), ElevatedAgent.ParseMacResult("ok\n\n__exit=0\n", "", 0));
        Assert.Equal((ElevatedAgent.PackageCheckFailed, false), ElevatedAgent.ParseMacResult($"\n__exit={ElevatedAgent.PackageCheckFailed}\n", "", 0));
        // What the agent printed does not fool it: the last marker counts.
        Assert.Equal((2, false), ElevatedAgent.ParseMacResult("__exit=0\nmore\n__exit=2\n", "", 0));
        // "Abbrechen" in the password window: AppleScript error -128, no marker.
        Assert.Equal((1, true), ElevatedAgent.ParseMacResult("", "0:60: execution error: User canceled. (-128)", 1));
        // Anything else without a marker: osascript's own code.
        Assert.Equal((1, false), ElevatedAgent.ParseMacResult("", "syntax error", 1));
    }

    [Fact]
    public void TheShellCommandOfMacOsChecksACopyOfRootsAndReportsTheStatus()
    {
        var plain = ElevatedAgent.MacShellCommand("/usr/local/lib/matgate-agent/matgate-agent", ["uninstall", "--desk"], null);
        Assert.StartsWith("'/usr/local/lib/matgate-agent/matgate-agent' 'uninstall' '--desk'; rc=$?;", plain, StringComparison.Ordinal);
        Assert.EndsWith("echo __exit=$rc", plain, StringComparison.Ordinal);

        var setup = ElevatedAgent.MacShellCommand("/Users/anna/it's/agent", ["setup", "--token-file", "/Users/anna/t k"], "ABCDEF0123");
        Assert.Contains("/usr/bin/mktemp -d", setup, StringComparison.Ordinal);
        Assert.Contains("/bin/cp '/Users/anna/it'\\''s/agent' \"$d\"/'agent'", setup, StringComparison.Ordinal);
        Assert.Contains("'abcdef0123'", setup, StringComparison.Ordinal);
        Assert.Contains("rc=97", setup, StringComparison.Ordinal);
        Assert.Contains("\"$d\"/'agent' 'setup' '--token-file' '/Users/anna/t k'; rc=$?;", setup, StringComparison.Ordinal);
        Assert.Contains("/bin/rm -rf \"$d\"", setup, StringComparison.Ordinal);
        Assert.EndsWith("echo __exit=$rc", setup, StringComparison.Ordinal);
        // The checksum is checked BEFORE the copy is run.
        Assert.True(setup.IndexOf("shasum", StringComparison.Ordinal) < setup.IndexOf("\"$d\"/'agent' 'setup'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OnAMacTheRealOsascriptCarriesTheStatusOfTheProgramAndRefusesAChangedCopy()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        using var data = new TestData();
        var script = Path.Combine(data.Folder, "fake-agent");
        File.WriteAllText(script, "#!/bin/sh\necho \"args: $#\"\nexit 3\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(script)));

        // No password window (administrator: false): the status 3 of the program is what comes back, not osascript's 1.
        Assert.Equal(3, await ElevatedAgent.RunMacAsync(script, ["a b", "c"], null, administrator: false, CancellationToken.None));
        // Through the copy that is checked first.
        Assert.Equal(3, await ElevatedAgent.RunMacAsync(script, ["a b", "c"], sha, administrator: false, CancellationToken.None));
        // A program that is not the checked one is never run.
        Assert.Equal(ElevatedAgent.PackageCheckFailed, await ElevatedAgent.RunMacAsync(script, [], new string('A', 64), administrator: false, CancellationToken.None));
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task AnAgentThatMatDeskKnowsNothingOfCanBeRemovedAndAHandMadeOneStays()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data, installed: true);
        Assert.True(UnattendedAccess.HasUnknownAgent);

        rig.Elevation.ExitCode = 4;
        Assert.Contains("von Hand", await UnattendedAccess.RemoveUnknownAgentAsync(), StringComparison.Ordinal);
        rig.Elevation.ExitCode = 1;
        await Assert.ThrowsAsync<BusinessException>(() => UnattendedAccess.RemoveUnknownAgentAsync());
        rig.Elevation.ExitCode = 0;
        Assert.Equal("Der Agent ist entfernt.", await UnattendedAccess.RemoveUnknownAgentAsync());

        Assert.All(rig.Elevation.Runs, run =>
        {
            Assert.Equal(rig.InstalledProgram, run.Program);
            Assert.Equal(["uninstall", "--desk"], run.Arguments);
        });
        // With a state of its own it is not "unknown".
        await UnattendedAccess.EnableAsync(rig.Account.Id, null);
        Assert.False(UnattendedAccess.HasUnknownAgent);
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task AnOrdinaryMatgateAgentIsNotUnknownButADeskOneOrOneThatDoesNotAnswerIs()
    {
        using var data = new TestData();
        await SetUpAsync(data, installed: true);

        // Set up by hand for a Matgate (its status says "Desk": false): none of MatDesk's business, no warning.
        UnattendedAccess.AgentIsDeskForTests = () => false;
        Assert.False(UnattendedAccess.HasUnknownAgent);

        // A desk device MatDesk knows nothing of, or an agent that does not answer (stopped, older): still offered for removal.
        UnattendedAccess.AgentIsDeskForTests = () => true;
        Assert.True(UnattendedAccess.HasUnknownAgent);
        UnattendedAccess.AgentIsDeskForTests = () => null;
        Assert.True(UnattendedAccess.HasUnknownAgent);
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task UninstallingMatDeskRemovesTheAgentAndTheDeviceAndSaysWhatIsLeftWhenItCannot()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data, installed: true);
        Assert.Null(await UnattendedAccess.TearDownForUninstallAsync());

        await UnattendedAccess.EnableAsync(rig.Account.Id, null);
        rig.Elevation.Runs.Clear();
        Assert.Null(await UnattendedAccess.TearDownForUninstallAsync());
        Assert.Equal(["uninstall", "--desk"], Assert.Single(rig.Elevation.Runs).Arguments);
        Assert.Equal(["246813579"], rig.Server.RemovedDevices);
        Assert.Null(UnattendedAccess.Current);

        // The question for administrator rights is declined: the agent stays, but its device on the server is taken away - its token is dead - and the text says so.
        await UnattendedAccess.EnableAsync(rig.Account.Id, null);
        rig.Server.RemovedDevices.Clear();
        rig.Elevation.Throws = new BusinessException("Die Rückfrage nach Administratorrechten wurde abgelehnt.");
        var left = await UnattendedAccess.TearDownForUninstallAsync();
        Assert.Contains("bleibt als Dienst", left, StringComparison.Ordinal);
        Assert.Contains("uninstall --desk", left, StringComparison.Ordinal);
        Assert.Single(rig.Server.RemovedDevices);
        Assert.Null(UnattendedAccess.Current);
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task TheAccountTheUnattendedAccessHangsOnCannotBeSignedOutOrRemovedUntilItIsSwitchedOff()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data, installed: true);
        await UnattendedAccess.EnableAsync(rig.Account.Id, null);

        Assert.True(DeskServers.IsUnattendedThrough(rig.Account.Id));
        var signOut = await Assert.ThrowsAsync<BusinessException>(() => DeskServers.SignOutAsync(rig.Account.Id));
        Assert.Contains("unbeaufsichtigte Zugriff", signOut.Message, StringComparison.Ordinal);
        Assert.Contains("abmelden", signOut.Message, StringComparison.Ordinal);
        var delete = Assert.Throws<BusinessException>(() => DeskServers.Delete(rig.Account.Id));
        Assert.Contains("entfernen", delete.Message, StringComparison.Ordinal);
        Assert.NotNull(DeskServers.Find(rig.Account.Id));

        await UnattendedAccess.DisableAsync();
        Assert.False(DeskServers.IsUnattendedThrough(rig.Account.Id));
        DeskServers.Delete(rig.Account.Id);
        Assert.Null(DeskServers.Find(rig.Account.Id));
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task ADeviceThatIsOnlyWaitingToBeTakenAwayDoesNotHoldTheAccount()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data, installed: true);
        await UnattendedAccess.EnableAsync(rig.Account.Id, null);
        rig.Server.RemoveUnreachable = true;
        await Assert.ThrowsAsync<BusinessException>(() => UnattendedAccess.DisableAsync());

        Assert.False(DeskServers.IsUnattendedThrough(rig.Account.Id));
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task AServerThatDoesNotLetThePersonMakeSuchAConnectionSaysSo()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data);
        rig.Server.DeviceRefusal = (HttpStatusCode.Forbidden, "not_allowed");

        var error = await Assert.ThrowsAsync<BusinessException>(() => UnattendedAccess.EnableAsync(rig.Account.Id, null));

        Assert.Contains("Verbindungen anlegen", error.Message, StringComparison.Ordinal);
        Assert.Contains("Administrator", error.Message, StringComparison.Ordinal);
        Assert.Empty(rig.Elevation.Runs);
    }
}

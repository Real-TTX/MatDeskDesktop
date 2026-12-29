using Matgate.Agent.Install;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Mat.Remote.Contracts.Desk;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Tests;

/// <summary>
/// "Unbeaufsichtigter Zugriff": the device on the server, the agent from the release (checked), the setup as an administrator (a fake plays that process: the test sees
/// its arguments and the file with the token), the state of this computer, and switching off again. Nothing here installs anything.
/// </summary>
public sealed partial class UnattendedAccessTests
{
    private static readonly string Os = OperatingSystem.IsWindows() ? "windows" : "macos";

    /// <summary>The release agent-latest as a fake: a manifest and a program, with the sha256 the manifest says (or a wrong one).</summary>
    private sealed class FakeRelease : HttpMessageHandler
    {
        public string Version { get; set; } = "0.18.0.57";

        public byte[] Program { get; set; } = Encoding.ASCII.GetBytes("MZ-the-agent-program");

        public bool WrongHash { get; set; }

        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Asked.Add(path);
            var platform = AgentPackage.Platform!;
            if (path.EndsWith("/" + AgentPackage.ManifestName(platform), StringComparison.Ordinal))
            {
                var hash = WrongHash ? new string('A', 64) : Convert.ToHexString(SHA256.HashData(Program));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { version = Version, sha256 = hash, size = Program.Length }), Encoding.UTF8, "application/json"),
                });
            }

            return path.EndsWith("/" + AgentPackage.ProgramName(platform), StringComparison.Ordinal)
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Program) })
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    /// <summary>The elevated process of a test: what it was run with, what the token file held while it ran, and what it answers.</summary>
    private sealed class FakeElevation
    {
        public List<(string Program, string[] Arguments, string? Token)> Runs { get; } = [];

        public int ExitCode { get; set; }

        public Exception? Throws { get; set; }

        /// <summary>Looks at the program while the elevated process "runs" (what a swap would try).</summary>
        public Action<string>? WhileRunning { get; set; }

        public Func<string, IReadOnlyList<string>, CancellationToken, Task<int>> Runner => (program, arguments, _) =>
        {
            var tokenIndex = arguments.ToList().IndexOf("--token-file");
            // Like the agent: reads the file and deletes it.
            string? token = null;
            if (tokenIndex >= 0)
            {
                var file = arguments[tokenIndex + 1];
                token = File.ReadAllText(file);
                File.Delete(file);
                // MatDesk deletes it as well, whatever happened: put it back to see that.
                File.WriteAllText(file, "left behind");
            }

            WhileRunning?.Invoke(program);
            Runs.Add((program, [.. arguments], token));
            return Throws is null ? Task.FromResult(ExitCode) : Task.FromException<int>(Throws);
        };
    }

    /// <summary>A server keeps 60 characters of a device's name (a Mac's host name is often longer).</summary>
    private static string KeptByServer(string name) => name.Length > 60 ? name[..60].Trim() : name;

    private sealed record Rig(FakeDeskServer Server, FakeRelease Release, FakeElevation Elevation, DeskServerAccount Account, string InstalledProgram);

    private static async Task<Rig> SetUpAsync(TestData data, bool unattended = true, bool installed = false)
    {
        var server = new FakeDeskServer();
        if (unattended)
        {
            server.Info = new DeskInfo(1, DeskApi.KindMatgate, "Matgate Labor", "0.68.0", true, FakeDeskServer.UnattendedFeatures);
        }

        var account = await DeskTests.SignedInAsync(server);
        var release = new FakeRelease();
        AgentPackage.HandlerForTests = () => release;
        var elevation = new FakeElevation();
        ElevatedAgent.RunnerForTests = elevation.Runner;
        var program = Path.Combine(data.Folder, "installed", "matgate-agent.exe");
        if (installed)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(program)!);
            File.WriteAllText(program, "installed");
        }

        ElevatedAgent.InstalledProgramForTests = () => program;
        UnattendedAccess.OnlineWaitForTests = TimeSpan.FromMilliseconds(200);
        UnattendedAccess.PollForTests = TimeSpan.FromMilliseconds(20);
        return new Rig(server, release, elevation, account, program);
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task SwitchingItOnRegistersTheDeviceLoadsTheCheckedAgentAndSetsItUpWithTheTokenFromAFile()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data);
        var steps = new List<string>();

        var status = await UnattendedAccess.EnableAsync(rig.Account.Id, groupId: null, steps.Add);

        // The server made the device for this user, with the name and system of this computer.
        var request = Assert.Single(rig.Server.DeviceRequests);
        Assert.Equal((AppInfo.MachineName, Os, null), (request.Name, request.Os, request.GroupId));
        // The agent came from the release (manifest, then program), was checked, and runs elevated from where it was kept.
        var run = Assert.Single(rig.Elevation.Runs);
        Assert.StartsWith(Path.Combine(data.Folder, "agent", "0.18.0.57"), run.Program, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["setup", "--desk", "--matgate-url", rig.Account.ServerUrl, "--name", AppInfo.MachineName, "--token-file"], run.Arguments.Take(7));
        // The token is in the file (which the agent read), and NOT on the command line, in the log or in the settings.
        Assert.Equal(rig.Server.LastAgentToken, run.Token);
        Assert.DoesNotContain(rig.Server.LastAgentToken, string.Join(' ', run.Arguments), StringComparison.Ordinal);
        Assert.False(File.Exists(run.Arguments[7]), "the file with the token is deleted whatever happens");
        Assert.DoesNotContain(rig.Server.LastAgentToken, File.ReadAllText(AppPaths.SettingsFile), StringComparison.Ordinal);
        Assert.DoesNotContain(rig.Server.LastAgentToken, string.Join('\n', Directory.GetFiles(AppPaths.LogDirectory).Select(File.ReadAllText)), StringComparison.Ordinal);
        // The state of this computer and the answer.
        var state = UnattendedAccess.Current!;
        Assert.Equal((rig.Account.Id, "246813579", DeviceAssignment.User, "0.18.0.57"), (state.ServerId, state.DeskId, state.Assigned, state.AgentVersion));
        Assert.Equal((true, true), (status.IsOn, status.Online));
        Assert.Equal("246 813 579", status.FormattedId);
        Assert.Equal(4, steps.Count);
        Assert.Contains("Administratorrechte", steps[2], StringComparison.Ordinal);
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task AGroupMayBeChosenAndTheServerSaysWhichOne()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data);
        var group = new DeskGroupEntry(Guid.NewGuid(), "Büro");
        rig.Server.Groups = [group];

        await UnattendedAccess.EnableAsync(rig.Account.Id, group.Id);

        Assert.Equal(group.Id, Assert.Single(rig.Server.DeviceRequests).GroupId);
        Assert.Equal((DeviceAssignment.Group, "Büro"), (UnattendedAccess.Current!.Assigned, UnattendedAccess.Current.GroupName));
        Assert.Equal("Büro", Assert.Single(await UnattendedAccess.GroupsAsync(rig.Account.Id)).Name);

        // A group the user is not in: the server says no and nothing is installed.
        await UnattendedAccess.DisableAsync();
        rig.Elevation.Runs.Clear();
        var error = await Assert.ThrowsAsync<BusinessException>(() => UnattendedAccess.EnableAsync(rig.Account.Id, Guid.NewGuid()));
        Assert.Contains("Gruppe", error.Message, StringComparison.Ordinal);
        Assert.Empty(rig.Elevation.Runs);
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task ADeviceOfThisComputerKeepsItsIdAlsoWhenTheNameChangedOrTheAgentIsStillOnline()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data);
        var mine = MachineIdentity.InstallId;
        rig.Server.Devices.Add(new DeviceEntry("111222333", "alter-name", Os, true, DeviceAssignment.User, null, mine));
        rig.Server.Devices.Add(new DeviceEntry("444555666", "ANDERER-PC", Os, false, DeviceAssignment.User, null, "another-computer"));

        await UnattendedAccess.EnableAsync(rig.Account.Id, null);

        var request = Assert.Single(rig.Server.DeviceRequests);
        Assert.Equal(("111222333", mine), (request.ReplaceDeskId, request.InstallId));
        Assert.Equal("111222333", UnattendedAccess.Current!.DeskId);
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task ADeviceASupporterMadeThroughQuickDeskIsNotThisSwitchesAndIsNotRenewedByIt()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data);
        var mine = MachineIdentity.InstallId;
        // same machine id (a supporter tried it on their own PC), but it came from QuickDesk: it belongs to that offer, not to this switch
        rig.Server.Devices.Add(new DeviceEntry("111222333", "alter-name", Os, false, DeviceAssignment.User, null, mine) { Origin = DeviceOrigins.QuickDesk, Supporter = "Anna Schmidt" });

        await UnattendedAccess.EnableAsync(rig.Account.Id, null);

        Assert.Null(Assert.Single(rig.Server.DeviceRequests).ReplaceDeskId);
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task AnotherComputerOfTheSameNameIsNotTakenOver()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data);
        // Same name, same system, offline - but another computer (another machine id), and one that came before the ids (none).
        rig.Server.Devices.Add(new DeviceEntry("111222333", KeptByServer(AppInfo.MachineName), Os, false, DeviceAssignment.User, null, "another-computer"));
        rig.Server.Devices.Add(new DeviceEntry("555666777", KeptByServer(AppInfo.MachineName), Os, false, DeviceAssignment.User, null));

        await UnattendedAccess.EnableAsync(rig.Account.Id, null);

        Assert.Null(Assert.Single(rig.Server.DeviceRequests).ReplaceDeskId);
        Assert.Equal("246813579", UnattendedAccess.Current!.DeskId);
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task WithoutAMachineIdNothingIsReusedAndNoneIsSent()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data);
        MachineIdentity.ForTests = "";
        rig.Server.Devices.Add(new DeviceEntry("111222333", KeptByServer(AppInfo.MachineName), Os, false, DeviceAssignment.User, null, "x"));

        await UnattendedAccess.EnableAsync(rig.Account.Id, null);

        var request = Assert.Single(rig.Server.DeviceRequests);
        Assert.Null(request.ReplaceDeskId);
        Assert.Null(request.InstallId);
    }

    [Fact]
    public void TheMachineIdIsHashedAndTheMacOneIsReadFromIoreg()
    {
        var hash = MachineIdentity.Hash("0A1B2C3D-AAAA-BBBB-CCCC-123456789ABC");
        Assert.Equal(32, hash!.Length);
        Assert.DoesNotContain("0a1b2c3d", hash, StringComparison.Ordinal);
        Assert.Equal(hash, MachineIdentity.Hash(" 0a1b2c3d-aaaa-bbbb-cccc-123456789abc "));
        Assert.NotEqual(hash, MachineIdentity.Hash("other"));
        Assert.Null(MachineIdentity.Hash(""));
        Assert.Equal("0A1B2C3D-AAAA", MachineIdentity.ParseIoreg("+-o Root  <class IORegistryEntry>\n    {\n      \"IOPlatformUUID\" = \"0A1B2C3D-AAAA\"\n      \"model\" = <\"Mac\">\n    }"));
        Assert.Null(MachineIdentity.ParseIoreg("nothing"));
    }

    [TheoryNotOnLinux("there is no unattended access on Linux")]
    [InlineData(1, "fehlgeschlagen")]
    [InlineData(4, "von Hand installiert")]
    public async Task AnAgentThatDoesNotInstallTakesTheDeviceAwayAgainAndLeavesNoState(int exit, string said)
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data);
        rig.Elevation.ExitCode = exit;

        var error = await Assert.ThrowsAsync<BusinessException>(() => UnattendedAccess.EnableAsync(rig.Account.Id, null));

        Assert.Contains(said, error.Message, StringComparison.Ordinal);
        Assert.Null(UnattendedAccess.Current);
        Assert.Equal(["246813579"], rig.Server.RemovedDevices);
        Assert.Empty(rig.Server.Devices);
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task AnAgentOfSomebodyElseSaysExitNineAndNothingIsChangedUntilTheUserSaysYes()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data);
        rig.Elevation.ExitCode = ElevatedAgent.SetupWouldReplace;

        // Without --replace: the agent refuses (exit 9), MatDesk says so in words, takes its device away again and keeps no state.
        var needed = await Assert.ThrowsAsync<ReplacementNeededException>(() => UnattendedAccess.EnableAsync(rig.Account.Id, null));
        Assert.Contains("nicht ersetzt", needed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("--replace", rig.Elevation.Runs.Single().Arguments);
        Assert.Null(UnattendedAccess.Current);
        Assert.Empty(rig.Server.Devices);

        // After the yes the setup is repeated with --replace (and only then).
        rig.Elevation.ExitCode = 0;
        var status = await UnattendedAccess.EnableAsync(rig.Account.Id, null, replace: true);
        Assert.True(status.IsOn);
        Assert.Contains("--replace", rig.Elevation.Runs.Last().Arguments);
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task AnAgentThatIsInstalledButDoesNotAnswerStaysAndSaysSo()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data);
        rig.Elevation.ExitCode = 3;
        rig.Server.DevicesComeOnline = false;

        var status = await UnattendedAccess.EnableAsync(rig.Account.Id, null);

        Assert.True(status.IsOn);
        Assert.False(status.Online);
        Assert.Contains("noch nicht gemeldet", status.Problem, StringComparison.Ordinal);
        Assert.Empty(rig.Server.RemovedDevices);
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task TheQuestionForAdministratorRightsAnsweredWithNoLeavesNothingBehind()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data);
        rig.Elevation.Throws = new BusinessException("Die Rückfrage nach Administratorrechten wurde abgelehnt.");

        var error = await Assert.ThrowsAsync<BusinessException>(() => UnattendedAccess.EnableAsync(rig.Account.Id, null));

        Assert.Contains("abgelehnt", error.Message, StringComparison.Ordinal);
        Assert.Null(UnattendedAccess.Current);
        Assert.Equal(["246813579"], rig.Server.RemovedDevices);
        Assert.False(Directory.Exists(Path.Combine(AppPaths.DataDirectory, "tmp")) && Directory.GetFiles(Path.Combine(AppPaths.DataDirectory, "tmp")).Length > 0, "no token file stays");
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task AnAgentThatDoesNotMatchItsChecksumOrIsTooOldIsNeverRun()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data);

        rig.Release.WrongHash = true;
        var wrong = await Assert.ThrowsAsync<BusinessException>(() => UnattendedAccess.EnableAsync(rig.Account.Id, null));
        Assert.Contains("Prüfsumme", wrong.Message, StringComparison.Ordinal);

        rig.Release.WrongHash = false;
        rig.Release.Version = "0.17.0.5";
        var old = await Assert.ThrowsAsync<BusinessException>(() => UnattendedAccess.EnableAsync(rig.Account.Id, null));
        Assert.Contains("mindestens 0.18.0", old.Message, StringComparison.Ordinal);

        Assert.Empty(rig.Elevation.Runs);
        Assert.Null(UnattendedAccess.Current);
        Assert.Equal(["246813579", "246813579"], rig.Server.RemovedDevices);
        Assert.False(Directory.Exists(Path.Combine(AppPaths.DataDirectory, "agent")) && Directory.GetFiles(Path.Combine(AppPaths.DataDirectory, "agent"), "*", SearchOption.AllDirectories).Any(file => !file.EndsWith(".part", StringComparison.Ordinal)),
            "a program that did not pass is not kept");
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task ALoadedAgentIsKeptAndNotLoadedAgain()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data);
        await UnattendedAccess.EnableAsync(rig.Account.Id, null);
        await UnattendedAccess.DisableAsync();
        rig.Release.Asked.Clear();

        await UnattendedAccess.EnableAsync(rig.Account.Id, null);

        // Only the manifest is asked (it says which version is current); the checked file is there.
        Assert.Single(rig.Release.Asked);
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task ServerThatCannotDoItOrAnAccountThatIsNotSignedInStopsBeforeAnythingHappens()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data, unattended: false);

        var old = await Assert.ThrowsAsync<BusinessException>(() => UnattendedAccess.EnableAsync(rig.Account.Id, null));
        Assert.Contains("MatGate ab 0.70", old.Message, StringComparison.Ordinal);
        Assert.False((await UnattendedAccess.ServerSupportsAsync(rig.Account.Id)).Supported);

        await DeskServers.SignOutAsync(rig.Account.Id);
        var signedOut = await Assert.ThrowsAsync<BusinessException>(() => UnattendedAccess.EnableAsync(rig.Account.Id, null));
        Assert.Contains("nicht angemeldet", signedOut.Message, StringComparison.Ordinal);

        Assert.Empty(rig.Server.DeviceRequests);
        Assert.Empty(rig.Elevation.Runs);
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task ServerThatRefusesTheDeviceSaysWhy()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data);
        rig.Server.DeviceRefusal = (HttpStatusCode.Conflict, "too_many_devices");

        var error = await Assert.ThrowsAsync<BusinessException>(() => UnattendedAccess.EnableAsync(rig.Account.Id, null));

        Assert.Contains("so viele PCs für den unbeaufsichtigten Zugriff, wie der Server erlaubt", error.Message, StringComparison.Ordinal);
        Assert.Empty(rig.Elevation.Runs);
        Assert.Null(UnattendedAccess.Current);
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task PoliciesAndTheConfigurationLockHoldItBackAndItCannotBeSwitchedOnTwice()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data);

        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableUnattended");
        Assert.Contains("DisableUnattended", (await Assert.ThrowsAsync<BusinessException>(() => UnattendedAccess.EnableAsync(rig.Account.Id, null))).Message, StringComparison.Ordinal);
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableSharing");
        Assert.Contains("DisableSharing", (await Assert.ThrowsAsync<BusinessException>(() => UnattendedAccess.EnableAsync(rig.Account.Id, null))).Message, StringComparison.Ordinal);
        AccessPolicy.UsePolicyReaderForTests(name => name == "LockConfiguration");
        Assert.Contains("LockConfiguration", (await Assert.ThrowsAsync<BusinessException>(() => UnattendedAccess.EnableAsync(rig.Account.Id, null))).Message, StringComparison.Ordinal);
        Assert.Empty(rig.Server.DeviceRequests);

        AccessPolicy.UsePolicyReaderForTests(_ => false);
        await UnattendedAccess.EnableAsync(rig.Account.Id, null);
        var twice = await Assert.ThrowsAsync<BusinessException>(() => UnattendedAccess.EnableAsync(rig.Account.Id, null));
        Assert.Contains("schon eingerichtet", twice.Message, StringComparison.Ordinal);
        Assert.Single(rig.Server.DeviceRequests);
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task SwitchingItOffRemovesTheAgentWithTheInstalledProgramAndTheDeviceOnTheServer()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data, installed: true);
        await UnattendedAccess.EnableAsync(rig.Account.Id, null);
        rig.Elevation.Runs.Clear();

        var status = await UnattendedAccess.DisableAsync();

        // The program that is run with administrator rights is the installed one (only administrators may write there), never a copy in the user's folder.
        var run = Assert.Single(rig.Elevation.Runs);
        Assert.Equal(rig.InstalledProgram, run.Program);
        Assert.Equal(["uninstall", "--desk"], run.Arguments);
        Assert.Equal(["246813579"], rig.Server.RemovedDevices);
        Assert.Null(UnattendedAccess.Current);
        Assert.False(status.IsOn);
        await Assert.ThrowsAsync<BusinessException>(() => UnattendedAccess.DisableAsync());
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task AnAgentThatSomebodySetUpByHandStaysWhenSwitchingOff()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data, installed: true);
        await UnattendedAccess.EnableAsync(rig.Account.Id, null);
        rig.Elevation.ExitCode = 4;

        await UnattendedAccess.DisableAsync();

        Assert.Null(UnattendedAccess.Current);
        Assert.Equal(["246813579"], rig.Server.RemovedDevices);
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task AnAgentThatCannotBeRemovedKeepsTheStateSoThatNothingIsForgotten()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data, installed: true);
        await UnattendedAccess.EnableAsync(rig.Account.Id, null);
        rig.Elevation.ExitCode = 1;

        await Assert.ThrowsAsync<BusinessException>(() => UnattendedAccess.DisableAsync());

        Assert.NotNull(UnattendedAccess.Current);
        Assert.False(UnattendedAccess.Current!.ServerRemovalPending);
        Assert.Empty(rig.Server.RemovedDevices);
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task WhenTheServerCannotBeReachedTheAgentIsGoneAndTheDeviceIsTakenAwayAtTheNextStart()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data, installed: true);
        await UnattendedAccess.EnableAsync(rig.Account.Id, null);
        rig.Server.RemoveUnreachable = true;

        await Assert.ThrowsAsync<BusinessException>(() => UnattendedAccess.DisableAsync());

        Assert.True(UnattendedAccess.Current!.ServerRemovalPending);
        var pending = await UnattendedAccess.StatusAsync(askServer: true);
        Assert.False(pending.IsOn);
        Assert.Contains("beim nächsten Start", pending.Problem, StringComparison.Ordinal);
        // It cannot be switched on again before that is done.
        Assert.Contains("noch nicht ganz abgebaut", (await Assert.ThrowsAsync<BusinessException>(() => UnattendedAccess.EnableAsync(rig.Account.Id, null))).Message, StringComparison.Ordinal);

        rig.Server.RemoveUnreachable = false;
        rig.Elevation.Runs.Clear();
        await UnattendedAccess.ResumeAsync();

        Assert.Null(UnattendedAccess.Current);
        Assert.Equal(["246813579"], rig.Server.RemovedDevices);
        Assert.Empty(rig.Elevation.Runs);
    }

    [FactNotOnLinux("there is no unattended access on Linux")]
    public async Task TheStatusShowsWhetherTheServerSeesTheAgentAndWhenTheDeviceWasRemovedThere()
    {
        using var data = new TestData();
        var rig = await SetUpAsync(data);
        var before = await UnattendedAccess.StatusAsync(askServer: true);
        Assert.Equal((false, null), (before.IsOn, before.Online));
        await UnattendedAccess.EnableAsync(rig.Account.Id, null);

        Assert.True((await UnattendedAccess.StatusAsync(askServer: true)).Online);
        rig.Server.Devices[0] = rig.Server.Devices[0] with { Online = false };
        Assert.False((await UnattendedAccess.StatusAsync(askServer: true)).Online);
        Assert.Null((await UnattendedAccess.StatusAsync(askServer: false)).Online);
        rig.Server.Devices.Clear();
        Assert.Contains("kennt dieses Gerät nicht mehr", (await UnattendedAccess.StatusAsync(askServer: true)).Problem, StringComparison.Ordinal);
        rig.Server.Unreachable = true;
        Assert.Contains("nicht erreichbar", (await UnattendedAccess.StatusAsync(askServer: true)).Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATokenFileThatACrashLeftBehindIsDeletedAtTheNextStart()
    {
        using var data = new TestData();
        var path = ElevatedAgent.WriteSecretFile(Path.Combine(data.Folder, "tmp"), "left-behind-token");
        Assert.True(File.Exists(path));

        await UnattendedAccess.ResumeAsync();

        Assert.False(File.Exists(path));
    }

    [Fact]
    public void TheMinimumVersionOfTheAgentIsTheOneThatKnowsDesk()
    {
        Assert.True(AgentPackage.IsNewEnough("0.18.0.0"));
        Assert.True(AgentPackage.IsNewEnough("0.18.3.99"));
        Assert.True(AgentPackage.IsNewEnough("1.0.0.1"));
        Assert.False(AgentPackage.IsNewEnough("0.17.9.99"));
        Assert.False(AgentPackage.IsNewEnough("kaputt"));
        Assert.False(AgentPackage.IsNewEnough(null));
    }
}

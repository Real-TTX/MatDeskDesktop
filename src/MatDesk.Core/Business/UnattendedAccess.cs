using Mat.Remote.Contracts.Desk;
using Matgate.Agent.Desk;
using Matgate.Agent.Install;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk.Core.Business;

/// <summary>What the page shows of "Unbeaufsichtigter Zugriff": the state of this computer and, when the server could be asked, whether its agent is connected.</summary>
public sealed record UnattendedStatus(UnattendedAccessState? State, bool AgentInstalled, bool? Online, string? Problem)
{
    public bool IsOn => State is { ServerRemovalPending: false };

    /// <summary>"123 456 789".</summary>
    public string FormattedId => State is null ? "" : DeskApi.FormatId(State.DeskId);
}

/// <summary>
/// "Unbeaufsichtigter Zugriff" (docs/matdesk-plan.md, step 9.3b): this computer can be reached without anybody sitting at it - by the account that set it up (or the
/// members of one of its groups) and nobody else. The switch installs the Matgate agent as a service of the system (Windows service, macOS LaunchDaemon; screen only, no
/// folders, no terminals, no tunnel, nothing listening for anybody but this computer) connected to the server of the account, and has the server make this computer a
/// device of the signed-in user (or of a group of theirs) with a fixed Desk-ID. Installing a service takes administrator rights - Windows' user account control or macOS'
/// password dialog ask - and a signed-in account on a server that can do it (<c>features</c> has <c>unattended</c>). Switching off removes the agent and the device again.
/// What happened is in the log (who set it up, which server, which Desk-ID); the agent's own tray icon says when somebody looks.
/// </summary>
public static class UnattendedAccess
{
    private static readonly TimeSpan OnlineWait = TimeSpan.FromSeconds(30);

    /// <summary>Tests: how long to wait for the agent to show up on the server.</summary>
    internal static TimeSpan? OnlineWaitForTests { get; set; }

    internal static TimeSpan PollForTests { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Tests: what the status pipe of the installed agent says (<see cref="DeskReplacement.ExistingDescription"/>); null = it does not say it is a desk device.</summary>
    internal static Func<string?>? ExistingDescriptionForTests { get; set; }

    private static string? ExistingDescription() => ExistingDescriptionForTests is { } fake ? fake() : DeskReplacement.ExistingDescription();

    /// <summary>What a device that MatDesk set up before the agent knew <c>--supporter</c> says about itself: neither a supporter nor a server (<see cref="DeskReplacement.Describe"/> of nothing).</summary>
    internal static readonly string LegacyOwnDescription = DeskReplacement.Describe(null, null);

    /// <summary>
    /// The words that name this account's own access in the agent's Programs list and in QuickDesk's dialog (core step 11, agent 0.20): the shown name of the signed-in user as the supporter, and the
    /// server's name (empty: none). Both cleaned like the agent cleans them. Null when the account has no name to give (then nothing is passed and the agent keeps its general sentence).
    /// </summary>
    internal static (string Supporter, string Server)? WhoOf(DeskServerAccount account)
    {
        var supporter = DeskPermanentHost.Clean(account.DisplayName.Trim().Length > 0 ? account.DisplayName : account.UserName, "");
        return supporter.Length == 0 ? null : (supporter, DeskPermanentHost.Clean(account.Name, ""));
    }

    /// <summary>Windows and macOS only.</summary>
    public static bool IsAvailableHere => AgentPackage.Platform is not null;

    public static UnattendedAccessState? Current => SettingsService.Get().Unattended;

    /// <summary>Whether a server speaks of devices (its <c>/app/api/desk/info</c> lists <c>unattended</c>), asked now; the message says why not.</summary>
    public static async Task<(bool Supported, string Message)> ServerSupportsAsync(Guid serverId, CancellationToken cancellationToken = default)
    {
        var account = DeskServers.Require(serverId);
        var check = await DeskServers.CheckAsync(account.ServerUrl, cancellationToken);
        if (check.Info is not { } info)
        {
            return (false, check.Message);
        }

        return info.Features.Contains(DeskApi.FeatureUnattended)
            ? (true, "")
            : (false, F("„{0}“ ({1} {2}) richtet keine PCs für den unbeaufsichtigten Zugriff ein – dafür braucht es einen Server, der Geräte annimmt (MatGate ab 0.70, MatDesk mit „Unbeaufsichtigter Zugriff“).", "“{0}” ({1} {2}) doesn’t set up PCs for unattended access – that needs a server that accepts devices (MatGate 0.70 or later, MatDesk with “Unattended access”).", account.Name, DeskServers.DisplayKind(info.Kind), info.Version));
    }

    /// <summary>
    /// An agent of the installed kind is on this computer but MatDesk has no state for it (the settings were lost, a crash or a timeout during the setup, MatDesk reinstalled): the page offers to remove it.
    /// It may also be one somebody set up by hand - then <see cref="RemoveUnknownAgentAsync"/> leaves it alone and says so.
    /// An ordinary Matgate agent (set up for a Matgate by hand: it listens and Matgate connects to it, <c>"Desk": false</c> in its status) is NOT unknown - it is none of MatDesk's
    /// business and the page must not warn about it. Only an agent that says it is a desk device, or one that does not answer (stopped, older than the status pipe), counts.
    /// </summary>
    public static bool HasUnknownAgent => Current is null && IsAvailableHere && ElevatedAgent.IsInstalled && InstalledAgentIsDesk() != false;

    /// <summary>Seam of the tests: what the installed agent's status says (true = desk device, false = ordinary agent, null = no answer). Null here = ask the real status pipe.</summary>
    internal static Func<bool?>? AgentIsDeskForTests { get; set; }

    private static readonly TimeSpan AgentKindKept = TimeSpan.FromMinutes(1);
    private static readonly object AgentKindLock = new();
    private static (bool? IsDesk, DateTime Until) _agentKind;

    /// <summary>
    /// Whether the installed agent is a desk device: its status pipe (every user may read it, no secret in it) answers <c>"Desk": true/false</c>. Null when it does not answer
    /// or does not say. Asked at most once a minute (the page asks on every refresh; the pipe may take up to 300 ms when nobody listens).
    /// </summary>
    internal static bool? InstalledAgentIsDesk()
    {
        if (AgentIsDeskForTests is { } seam)
        {
            return seam();
        }

        lock (AgentKindLock)
        {
            if (DateTime.UtcNow < _agentKind.Until)
            {
                return _agentKind.IsDesk;
            }

            var isDesk = ReadAgentIsDesk();
            _agentKind = (isDesk, DateTime.UtcNow + AgentKindKept);
            return isDesk;
        }
    }

    /// <summary>Forgets the remembered answer of the status pipe (after MatDesk installed or removed an agent).</summary>
    internal static void ForgetAgentKind()
    {
        lock (AgentKindLock)
        {
            _agentKind = default;
        }
    }

    private static bool? ReadAgentIsDesk()
    {
        try
        {
            var pipe = OperatingSystem.IsWindows() ? "matgate-agent-status" : "/tmp/matgate-agent-status";
            using var client = new System.IO.Pipes.NamedPipeClientStream(".", pipe, System.IO.Pipes.PipeDirection.In);
            client.Connect(300);
            using var reader = new StreamReader(client, System.Text.Encoding.UTF8);
            using var status = System.Text.Json.JsonDocument.Parse(reader.ReadToEnd());
            return status.RootElement.TryGetProperty("Desk", out var desk) && desk.ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False
                ? desk.GetBoolean()
                : null;
        }
        catch (Exception exception) when (exception is TimeoutException or IOException or System.Text.Json.JsonException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Removes an agent that MatDesk has no state for (administrator question). The answer says what happened in words.</summary>
    public static async Task<string> RemoveUnknownAgentAsync(CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureConfigurationEditable();
        if (Current is not null || !ElevatedAgent.IsInstalled)
        {
            return T("Auf diesem PC ist kein Agent zu entfernen.", "There is no agent to remove on this PC.");
        }

        var exit = await AgentInstall.RunAsync(ElevatedAgent.InstalledProgramPath, ["uninstall", "--desk"], cancellationToken);
        ForgetAgentKind();
        return exit switch
        {
            0 => T("Der Agent ist entfernt.", "The agent has been removed."),
            4 => T("Der Agent auf diesem PC wurde von Hand eingerichtet, nicht von dieser App – er bleibt. Seine eigene Einrichtung entfernt ihn.", "The agent on this PC was set up by hand, not by this app – it stays. Its own setup removes it."),
            _ => throw new BusinessException(F("Das Entfernen des Agents ist fehlgeschlagen (Code {0}).", "Removing the agent failed (code {0}).", exit)),
        };
    }

    /// <summary>
    /// MatDesk is uninstalled: the agent as a service and the device on the server must not stay behind (a computer that can be reached without anybody sitting at it, with a program nobody
    /// manages any more). Tries to remove both; when the question for administrator rights is declined or fails, at least the device on the server is taken away (the agent's token is then dead) and the
    /// text says what is left. Null when there was nothing.
    /// </summary>
    public static async Task<string?> TearDownForUninstallAsync(Action<string>? progress = null, CancellationToken cancellationToken = default)
    {
        var state = Current;
        if (state is null)
        {
            return null;
        }

        string? left = null;
        if (!state.ServerRemovalPending)
        {
            try
            {
                progress?.Invoke(T("Den Agent des unbeaufsichtigten Zugriffs entfernen …", "Removing the agent of the unattended access…"));
                await RemoveAgentAsync(cancellationToken);
                SettingsService.UpdateShare(settings => settings with { Unattended = state with { ServerRemovalPending = true } });
            }
            catch (BusinessException exception)
            {
                left = F("Der Agent des unbeaufsichtigten Zugriffs konnte nicht entfernt werden ({0}) und bleibt als Dienst auf diesem PC. Sein Zugang beim Server wird gesperrt; entfernen lässt er sich mit \"{1}\" uninstall --desk als Administrator.", "The agent of the unattended access couldn’t be removed ({0}) and stays as a service on this PC. Its access to the server is blocked; it can be removed with \"{1}\" uninstall --desk as an administrator.", exception.Message, ElevatedAgent.InstalledProgramPath);
            }
        }

        try
        {
            progress?.Invoke(T("Das Gerät beim Server entfernen …", "Removing the device from the server…"));
            await CompleteRemovalAsync(cancellationToken);
        }
        catch (BusinessException exception)
        {
            left = (left is null ? "" : left + " ") + exception.Message;
        }

        return left;
    }

    /// <summary>The groups of the signed-in user on a server, for the choice "Gerät gehört: mir / der Gruppe ...".</summary>
    public static Task<IReadOnlyList<DeskGroupEntry>> GroupsAsync(Guid serverId, CancellationToken cancellationToken = default) => DeskClient.GroupsAsync(serverId, cancellationToken);

    /// <summary>The state of this computer; with <paramref name="askServer"/> also whether the server sees the agent connected (null: not asked or not reachable).</summary>
    public static async Task<UnattendedStatus> StatusAsync(bool askServer, CancellationToken cancellationToken = default)
    {
        var state = Current;
        var installed = ElevatedAgent.IsInstalled;
        if (state is null || !askServer || state.ServerRemovalPending)
        {
            return new UnattendedStatus(state, installed, null, state?.ServerRemovalPending == true ? T("Der Agent ist entfernt, aber der Server weiß es noch nicht: Die App versucht es beim nächsten Start noch einmal.", "The agent has been removed, but the server doesn’t know yet: the app will try again at the next start.") : null);
        }

        try
        {
            var devices = await DeskClient.DevicesAsync(state.ServerId, cancellationToken);
            var device = devices.FirstOrDefault(entry => entry.DeskId == state.DeskId);
            return new UnattendedStatus(state, installed, device?.Online, device is null ? T("Der Server kennt dieses Gerät nicht mehr (es wurde dort entfernt).", "The server no longer knows this device (it was removed there).") : null);
        }
        catch (BusinessException exception)
        {
            return new UnattendedStatus(state, installed, null, exception.Message);
        }
    }

    /// <summary>
    /// Switches it on: the server makes the device (for the user, or for <paramref name="groupId"/>), the agent is loaded and checked, and set up as a service with the token of the device
    /// - after the administrator question. Nothing stays behind when something fails: the device on the server is taken away again. <paramref name="progress"/> gets the step in words.
    /// When a device of somebody else is set up on this PC the agent says so (exit code 9) and changes nothing: that is a <see cref="ReplacementNeededException"/>; after the user's yes the setup is repeated with
    /// <paramref name="replace"/> (<c>--replace</c>).
    /// </summary>
    public static async Task<UnattendedStatus> EnableAsync(Guid serverId, Guid? groupId, Action<string>? progress = null, CancellationToken cancellationToken = default, bool replace = false)
    {
        AccessPolicy.EnsureUnattendedAllowed();
        AccessPolicy.EnsureConfigurationEditable();
        if (!IsAvailableHere)
        {
            throw new BusinessException(T("Den unbeaufsichtigten Zugriff gibt es für Windows (x64) und macOS.", "Unattended access is available for Windows (x64) and macOS."));
        }

        if (Current is not null)
        {
            throw new BusinessException(Current.ServerRemovalPending
                ? T("Der frühere unbeaufsichtigte Zugriff ist noch nicht ganz abgebaut (der Server wurde nicht erreicht) – bitte zuerst warten, bis das erledigt ist.", "The earlier unattended access hasn’t been fully removed yet (the server couldn’t be reached) – please wait until that is done first.")
                : T("Der unbeaufsichtigte Zugriff ist schon eingerichtet.", "Unattended access is already set up."));
        }

        var account = DeskServers.RequireSignedIn(serverId).Account;
        var (supported, message) = await ServerSupportsAsync(serverId, cancellationToken);
        if (!supported)
        {
            throw new BusinessException(message);
        }

        // An agent that somebody set up by hand is not ours to touch (the agent refuses as well; this says it before the question for administrator rights).
        var name = AppInfo.MachineName;
        var os = OperatingSystem.IsWindows() ? "windows" : "macos";

        progress?.Invoke(T("Das Gerät beim Server anmelden …", "Registering the device with the server…"));
        // The same computer set up before (the settings were lost, the device is still on the server): it keeps its ID - found by what tells THIS computer apart (a hash of its machine id),
        // never by its name: another computer of the same account may well be called the same (a Mac's host name often is "MacBook-Pro"), and its device is not ours to take over.
        var installId = MachineIdentity.InstallId;
        var before = installId is null
            ? null
            : (await DeskClient.DevicesAsync(serverId, cancellationToken)).FirstOrDefault(entry => string.Equals(entry.InstallId, installId, StringComparison.Ordinal) && entry.Os == os && entry.Origin != DeviceOrigins.QuickDesk); // a device a supporter made through QuickDesk is not this switch's
        var device = await DeskClient.RegisterDeviceAsync(serverId, name, os, groupId, before?.DeskId, installId, cancellationToken);
        var registered = true;
        try
        {
            progress?.Invoke(T("Den MatGate-Agent laden und prüfen …", "Downloading and checking the MatGate agent…"));
            using var program = await AgentInstall.EnsureAsync(cancellationToken);

            // Agent 0.20 and later can say who the device is for: the dialog of a supporter who later offers permanent access then names this access instead of a general sentence. An older agent does not
            // know the arguments (and must stay usable: the manifest minimum is 0.18), so they are left out there.
            var who = AgentPackage.IsNewEnough(program.Version, AgentPackage.PermitMinimumVersion) ? WhoOf(account) : null;
            string[] whoArguments = who is { } named
                ? ["--supporter", named.Supporter, .. named.Server.Length > 0 ? new[] { "--server-name", named.Server } : [], "--origin", DeviceOrigins.ThixDesk]
                : [];
            // The agent calls a device with another supporter "somebody else's" (exit 9) - and an access MatDesk set up before it named anybody has none. That is this switch's own earlier access, not a
            // replacement: this computer already has a device of this account on this server (found by InstallId, see above), the installed agent is a desk device that says neither supporter nor
            // server (agents before 0.20 do not even answer as a desk device on the status pipe: null; a hand-installed agent is refused by the agent itself, exit 4, with or without --replace) - and the
            // server sees that device connected right now (read before it was registered again). The status pipe does not tell which server the agent belongs to, so this is the proof that the installed
            // agent is the one of that device: an agent that points to another server (or is another Windows user's access on this PC) leaves the device here offline, and the old device of an access that
            // moved stays in the list of its server. Then the setup is run again with the name of the account and --replace, without the question. What the agent names (another supporter, a stopped
            // agent) stays a question.
            var ownAgain = false;
            if (who is not null && before is { Online: true } && ElevatedAgent.IsInstalled)
            {
                var existing = ExistingDescription();
                ownAgain = existing is null || existing == LegacyOwnDescription;
            }

            if (ownAgain)
            {
                Log.Info("Unattended access: the installed agent is this computer's own earlier access (it names nobody); it is set up again with the name of the account.");
            }

            progress?.Invoke(T("Als Dienst einrichten (die Rückfrage nach Administratorrechten beantworten) …", "Setting up as a service (answer the question for administrator rights)…"));
            var tokenFile = ElevatedAgent.WriteSecretFile(AgentInstall.SecretFolder, device.AgentToken);
            int exit;
            try
            {
                exit = await AgentInstall.RunAsync(
                    program.Path,
                    ["setup", "--desk", "--matgate-url", account.ServerUrl, "--name", name, "--token-file", tokenFile, .. whoArguments, .. replace || ownAgain ? new[] { "--replace" } : []],
                    cancellationToken,
                    program.Sha256);
            }
            finally
            {
                ElevatedAgent.DeleteSecretFile(tokenFile, Log.Warning);
            }

            // 3: installed, but the agent does not answer yet - it is installed, so it stays and the status says what is wrong (nothing is half done).
            if (exit is not (0 or 3))
            {
                if (exit == ElevatedAgent.SetupWouldReplace)
                {
                    var existing = ExistingDescription();
                    throw new ReplacementNeededException(
                        F("Auf diesem PC ist schon {0} eingerichtet (Code {1}). Sie wird nicht ersetzt, ohne dass Sie es wissen – es wurde nichts geändert.", "This PC already has {0} set up (code {1}). It won’t be replaced without you knowing – nothing was changed.", existing ?? T("eine andere Fernwartung", "another remote support"), exit), existing);
                }

                throw new BusinessException(exit switch
                {
                    4 => T("Auf diesem PC ist schon ein MatGate-Agent eingerichtet, den jemand von Hand installiert hat. Diese App überschreibt ihn nicht – bitte erst dessen Einrichtung entfernen.", "A MatGate agent that someone installed by hand is already set up on this PC. This app doesn’t overwrite it – please remove its setup first."),
                    ElevatedAgent.PackageCheckFailed => T("Der MatGate-Agent wurde nach der Prüfung verändert – es wurde nichts eingerichtet. Bitte noch einmal versuchen.", "The MatGate agent was changed after the check – nothing was set up. Please try again."),
                    _ => F("Das Einrichten des Agents ist fehlgeschlagen (Code {0}).", "Setting up the agent failed (code {0}).", exit),
                });
            }

            var state = new UnattendedAccessState
            {
                ServerId = serverId,
                DeskId = device.DeskId,
                Name = device.Name,
                Assigned = device.Assigned,
                GroupName = device.GroupName,
                AgentVersion = program.Version,
                InstalledAt = AppClock.UtcNow,
            };
            SettingsService.UpdateShare(settings => settings with { Unattended = state });
            registered = false;
            Log.Info($"Unattended access set up: Desk-ID {device.DeskId} on {account.ServerUrl} for {(device.GroupName is null ? "user " + account.UserName : "group " + device.GroupName)}, agent {program.Version}.");

            progress?.Invoke(T("Warten, bis sich der Agent beim Server meldet …", "Waiting for the agent to report to the server…"));
            var online = await WaitForOnlineAsync(serverId, device.DeskId, cancellationToken);
            ShareThisPc.AgentChanged();
            return new UnattendedStatus(state, ElevatedAgent.IsInstalled, online,
                online ? null : T("Der Agent ist eingerichtet, hat sich beim Server aber noch nicht gemeldet. Das kann einen Moment dauern; sonst steht mehr in seinem Protokoll (Windows: C:\\ProgramData\\Matgate Agent\\agent.log).", "The agent is set up but hasn’t reported to the server yet. This can take a moment; otherwise its log says more (Windows: C:\\ProgramData\\Matgate Agent\\agent.log)."));
        }
        catch
        {
            if (registered)
            {
                await TryRemoveDeviceAsync(serverId, device.DeskId);
            }

            throw;
        }
    }

    /// <summary>
    /// Switches it off: the agent is removed (the administrator question again) and the device on the server taken away. An agent that somebody else set up by hand is not removed. When the server
    /// cannot be reached the agent is gone anyway and MatDesk takes the device away at its next start (<see cref="ResumeAsync"/>).
    /// </summary>
    public static async Task<UnattendedStatus> DisableAsync(Action<string>? progress = null, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var state = Current ?? throw new BusinessException(T("Der unbeaufsichtigte Zugriff ist nicht eingerichtet.", "Unattended access isn’t set up."));
        if (!state.ServerRemovalPending)
        {
            progress?.Invoke(T("Den Agent entfernen (die Rückfrage nach Administratorrechten beantworten) …", "Removing the agent (answer the question for administrator rights)…"));
            await RemoveAgentAsync(cancellationToken);
            SettingsService.UpdateShare(settings => settings with { Unattended = state with { ServerRemovalPending = true } });
            Log.Info($"Unattended access: the agent was removed from this computer (Desk-ID {state.DeskId}).");
        }

        progress?.Invoke(T("Das Gerät beim Server entfernen …", "Removing the device from the server…"));
        await CompleteRemovalAsync(cancellationToken);
        ShareThisPc.AgentChanged();
        return await StatusAsync(askServer: false, cancellationToken);
    }

    /// <summary>MatDesk starts: a device that is still to be taken away on the server (the agent was removed while the server was away) is taken away now. Quiet; the status says what is left.</summary>
    public static async Task ResumeAsync(CancellationToken cancellationToken = default)
    {
        ElevatedAgent.DeleteLeftoverSecretFiles(AgentInstall.SecretFolder, Log.Warning);
        if (Current is { ServerRemovalPending: true })
        {
            try
            {
                await CompleteRemovalAsync(cancellationToken);
            }
            catch (BusinessException exception)
            {
                Log.Warning($"Unattended access: the device is still on the server: {exception.Message}");
            }
        }
    }

    private static async Task RemoveAgentAsync(CancellationToken cancellationToken)
    {
        // The installed program, not a copy: only the one in the program folder (writable for administrators alone) is run with their rights.
        if (!ElevatedAgent.IsInstalled)
        {
            return;
        }

        var exit = await AgentInstall.RunAsync(ElevatedAgent.InstalledProgramPath, ["uninstall", "--desk"], cancellationToken);
        if (exit == 4)
        {
            // Somebody set up an agent by hand after MatDesk's (or instead of it): not ours - the agent says so and stays.
            Log.Warning("Unattended access: the agent on this computer was not set up by MatDesk and stays.");
            return;
        }

        if (exit != 0)
        {
            throw new BusinessException(F("Das Entfernen des Agents ist fehlgeschlagen (Code {0}).", "Removing the agent failed (code {0}).", exit));
        }
    }

    private static async Task CompleteRemovalAsync(CancellationToken cancellationToken)
    {
        var state = Current;
        if (state is null)
        {
            return;
        }

        var account = DeskServers.Find(state.ServerId);
        if (account is null || !account.IsSignedIn)
        {
            // The account is gone or signed out: there is no way to tell the server from here; the device has to be removed there by hand.
            SettingsService.UpdateShare(settings => settings with { Unattended = null });
            Log.Warning($"Unattended access: the device {state.DeskId} could not be taken away on the server (not signed in) - remove it there by hand.");
            throw new BusinessException(T("Der Agent ist entfernt. Das Gerät beim Server konnte nicht entfernt werden, weil dieser Computer dort nicht mehr angemeldet ist – bitte dort (MatGate: Verbindungen) von Hand löschen.", "The agent has been removed. The device couldn’t be removed from the server because this computer is no longer signed in there – please delete it there by hand (MatGate: Connections)."));
        }

        await DeskClient.RemoveDeviceAsync(state.ServerId, state.DeskId, cancellationToken);
        SettingsService.UpdateShare(settings => settings with { Unattended = null });
        Log.Info($"Unattended access switched off: the device {state.DeskId} is gone from the server.");
    }

    private static async Task TryRemoveDeviceAsync(Guid serverId, string deskId)
    {
        try
        {
            await DeskClient.RemoveDeviceAsync(serverId, deskId, CancellationToken.None);
        }
        catch (BusinessException exception)
        {
            Log.Warning($"Unattended access: the device {deskId} could not be taken away on the server again: {exception.Message}");
        }
    }

    private static async Task<bool> WaitForOnlineAsync(Guid serverId, string deskId, CancellationToken cancellationToken)
    {
        var until = DateTime.UtcNow + (OnlineWaitForTests ?? OnlineWait);
        while (true)
        {
            try
            {
                if ((await DeskClient.DevicesAsync(serverId, cancellationToken)).Any(entry => entry.DeskId == deskId && entry.Online))
                {
                    return true;
                }
            }
            catch (BusinessException)
            {
                // the server is busy: asked again
            }

            if (DateTime.UtcNow >= until)
            {
                return false;
            }

            await Task.Delay(PollForTests, cancellationToken);
        }
    }
}

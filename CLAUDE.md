# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code: update it whenever architecture, interfaces or conventions change.

## What ThixDesk is

**Remote support like TeamViewer** for **Windows and macOS**, in the line of the Thix apps: see and steer another computer by its **Desk-ID** and
its **session password**; later share this computer (`Diesen PC freigeben`), and **QuickDesk** - a program without installation for the one you
support. A session always goes through a **server** that speaks the **Desk-API v1**: Matgate or MatDesk (there are only these two; the plan, with the API, the
handshake and the nine steps, is `docs/thixdesk-plan.md` in Real-TTX/Matgate). The server is an **account** in the settings (several, one is the
default); ThixDesk finds out what it is by `GET /app/api/desk/info` and refuses one without `api >= 1`. UI language German; code, comments and
identifiers English. Accent `#9333EA`, ThixCloud app id `desk`, picture format `h264` when the decoder and the server allow it, else `tiles`.

**State (steps 6, 9.1, 9.2, 9.3 and 9.5 of the plan):** the scaffold and the **viewer** are built - servers, sign-in, the waiting sessions, invitations (QuickDesk
links, "Herunterladen" into the Downloads folder), the session (password, question at the other computer, picture, mouse, keys) - **QuickDesk**
(`src/QuickDesk`, see below) and **"Diesen PC freigeben"** (the left column of the start page: attended share with ID, password and the question before every access, and
"Unbeaufsichtigter Zugriff" = the Matgate agent installed as a service for the signed-in account, see below) - and **clipboard, sound and files in a session** (step 9.2 / 9.5, see "Austausch") and **H.264** (step 9.1). **Not yet:** the history list.

**Step 10 of the plan (modes, fixed ID, start page with two directions)** - the binding spec is "Schritt 10" of `docs/thixdesk-plan.md` in Matgate; the code is `external/Matgate` (Mat.Remote.Contracts/Desk: `DeskModes`, `ViewOnly`, `PcKey`; agent/Mat.Agent/Desk).
- **A: two servers only.** Servers are Matgate or MatDesk (`DeskInfo.Kind`); no third kind is named anywhere (`DeskServers.DisplayKind` shows an unknown kind as it is).
- **B: watching and steering.** The viewer chooses "Steuern" (default) or "Nur ansehen" before connecting (`ModeChoice` on the right side of the start page: it counts for the typed ID, the favourites and the waiting sessions; offered only where the server lists `viewmode`, `DeskServers.InfoAsync`/`Carries`; a waiting host with `viewMode: false` says "kann „Nur ansehen“ nicht" instead of connecting). `DeskTarget.Mode` -> `DeskScreen`: `desk.hello { mode }` (when the server carries `viewmode`), the mode that counts is the one of `desk.accepted` (a session wanted for "view" and not accepted in "view" is refused with `view_unsupported` - never turned into a steerer; the check of the server's features comes before the socket opens), `desk.mode` changes it (granted / revoked / declined / timeout / unsupported / notallowed, `DeskModeChange`, `DeskModeWords` = the texts). In "view" `DeskScreen` sends nothing that reaches the host (`Input`, `SecureAttention`, `Clip`, `SendFilesAsync` are no-ops/refuse; the host and the server enforce it on their own as well); `RequestControl()` sends `desk.requestControl`. `SessionView.Mode.cs`: the badge ("Nur ansehen" amber / "Steuern" green), "Sie sehen/steuern <Name>" (the tab with its tip, the window title and the title bar, the tip of the name in the bar; the full-screen bar) , "Steuerung anfordern" with the answer in words (`ModeMessage`), "Stattdessen steuern" after `view_unsupported`; Strg+Alt+Entf, files and the clipboard to the host are off in "view". Host side (`ShareThisPc`, `QuickDeskHost`): `DeskRequest.Mode/Kind` -> `AccessDialog` (heading and sentence name the mode: "ansehen" / "steuern" / "jetzt steuern" - the latter a question of its own, default "Ablehnen"), `ShareState.ViewerMode/AskedMode/ControlRequested`, `RevokeControlAsync` ("Nur noch ansehen lassen": the session stays), `SessionOverlay` says "<Name> sieht Ihren Bildschirm" / "<Name> steuert Ihren PC" (+ "Steuerung angefragt") and has the revoke button; the left side of the start page has a box of the session that comes in (who, mode, revoke, Beenden).
- **C: fixed Desk-ID.** `DeskHost` sends the PC key (`PcKey.Compute(server)`, machine id: Windows MachineGuid, macOS IOPlatformUUID; nothing written to the disk; `MATDESK_MACHINE_ID` / `MATDESK_NO_PCKEY=1` for scripts and tests) - QuickDesk and "Diesen PC freigeben" through it, the unattended access through `DeviceRequest.PcKey` (`DeskClient.PcKeyOf`, `PcKeyForTests`). `ShareState.IdIsFixed/IdKeptDays` -> "Das ist die ID dieses PCs: bei jedem Start dieselbe ..." under the ID. **One holder of the ID:** when the installed agent of this PC is connected on the same server (`GET /app/api/desk/devices`: the device of `UnattendedAccess.Current`, `online`) "Diesen PC freigeben" registers NO second host but shows the agent's ID and state (`SharePhase.Agent`, no password), watches every 20 s and takes the ID over when the agent is gone (`WatchAgent`); `ShareThisPc.AgentChanged()` (called after the unattended access is switched on or off) makes the share again, unless somebody is in. A second program holding the ID (`409 id_in_use`): `DeskHost` stays `Starting` with `Problem == "id_in_use"`, the page and QuickDesk say it in words and it keeps trying. Known limit (plan): whoever knows the machine id can take the ID of this PC while it is off. Known limit 2: an unattended access set up BEFORE step 10 keeps its random device ID - `RegisterDeviceAsync` (with `PcKey`) runs only in `EnableAsync`, because a renewal changes the agent token and so needs the administrator question again; the way out is to switch it off and on once (said in the README). Until then that PC shows two IDs (the agent's while it is connected, else the fixed one of the share).
- **D: start page.** Two cards that stand for the two directions (`DirectionCard`: tinted head, heading, the way "Anderer PC -> Dieser PC" / "Dieser PC -> Anderer PC", `Directions.ToneOf`: incoming = Info tone/blue, outgoing = accent): left "Zugriff auf diesen PC erlauben" (`SharePanel`: "Ihre ID", password, the incoming session), right "Anderen PC fernsteuern" (server, ID, `ModeChoice`, Verbinden, favourites, waiting sessions, QuickDesk erstellen). Both are always there, side by side from 1000 px of page width, else the outgoing one first and the incoming one under it.

**Diesen PC freigeben (step 9.3a)** - `ShareThisPc` (Core, static): the host of QuickDesk (`DeskHost` of Mat.Agent, the handshake, three tries, 30 s lock and one viewer at a time are its) behind the server of the user's choice,
only while ThixDesk runs and the switch is on (`AppSettings.ShareThisPc`/`ShareServerId`: remembered, `ResumeAsync` at the start, `StopForExit` at the end, `Stop` = switched off; a server that cannot be reached at the start leaves the state `Reconnecting` without an ID and ThixDesk tries again - 30 s, doubling to 5 min - until it works or the switch goes off). A server set to "invite" needs the sign-in: ThixDesk
makes an invitation of its own for this computer, kept in `AppSettings.ShareInvite` and used again for six days (the server keeps one for seven); one that the server no longer knows (`invite_unknown`) is replaced by itself (`RenewInviteAsync`); "off" cannot be shared through. **What the viewer may do besides looking and steering** (`ShareAllowance`: clipboard, files into Downloads, sound; all on to begin with, remembered in `AppSettings.ShareAllowed`, `ShareThisPc.SetAllowed` -> `DeskHost.Policy`) is switched on the page (`SharePanel`) and in the red bar; every use is told (`ShareThisPc.Notice`, `RecentNotices`: a line in the bar via `ShareCoordinator`, the last five on the page; the words are `ShareNotices` in `src/Shared/Share`, QuickDesk's too). The question is `ShareThisPc.Ask` = `ShareCoordinator` (UI, `src/ThixDesk/Sharing`): `AccessDialog` (always on top, default "Ablehnen"), the red frame and
bar `SessionOverlay` while `SharePhase.Watching` ("Beenden" = `DeskHost.EndSessionAsync`: the session, not ThixDesk). **Both windows are shared with QuickDesk**: `src/Shared/Share/` (namespace `ThixDesk.Share`, linked into both projects,
parametrised by the product name). Log: who asked, through which server, let in or not - never the password. Tray: "Dieser PC ist freigegeben", red "Jemand sieht deinen Bildschirm", menu lines "Freigabe: ...".

**Unbeaufsichtigter Zugriff (step 9.3b)** - `UnattendedAccess` (Core, static): `EnableAsync` = (1) `DeskClient.RegisterDeviceAsync` (`POST /app/api/desk/devices`: the server assigns the device to the user or one of their groups,
fixed Desk-ID, the agent's token - a device of this computer is found again by `InstallId` (`MachineIdentity`: a salted hash of the machine id - Windows MachineGuid, macOS IOPlatformUUID -, never by its name: another computer of the account may be called the same) and then renewed with `ReplaceDeskId`; the server needs the rights of the connection form: "Verbindungen anlegen" for one's own, "Verbindungen verwalten" for a group - else 403 `not_allowed`), (2) `AgentPackage.EnsureAsync` (the agent from the public rolling release `agent-latest` of Real-TTX/Matgate, manifest version >= 0.18.0,
sha256 and size checked, kept in `<data>/agent/<version>/`; `THIXDESK_AGENT_FEED` = another address), (3) `ElevatedAgent.RunAsync` = `matgate-agent setup --desk --matgate-url <server> --name <PC> --token-file <file>` with administrator rights (Windows `runas`/UAC,
macOS `osascript ... with administrator privileges`, whose exit status is always 1 - so the shell command prints `__exit=N` and `ElevatedAgent.ParseMacResult` reads it, error -128 = the person cancelled; the program file is HELD (`AgentProgram`: opened without write/delete sharing, then checked through that very handle, kept until the start) so it cannot be swapped - on macOS, where that lock is only advisory, the shell command copies it to a folder of root's, checks the sha256 there and runs that copy, `PackageCheckFailed` = 97; the token is in a file only this user reads - `ElevatedAgent.WriteTokenFile` - which the agent and ThixDesk delete, NEVER on the command line),
(4) state `AppSettings.Unattended` (`UnattendedAccessState`) and a wait until the server sees the agent online. Everything that fails takes the device on the server away again. `DisableAsync` runs `uninstall --desk` with the INSTALLED program (`ElevatedAgent.InstalledProgram`:
Program Files / `/usr/local/lib/matgate-agent`, writable only by administrators), then DELETEs the device; an agent that somebody set up by hand answers exit code 4 and stays; a server that cannot be reached leaves `ServerRemovalPending` and `ResumeAsync` finishes it at the next start.
Policies `DisableSharing` and `DisableUnattended` (+ `LockConfiguration`) hold both back. The UI is `SharePanel` (left column of `StartPage`): says what it does - also that the administrators of the server reach the device, and that the agent shows the screen only and takes no programs from the server - and asks (`ConfirmDialog`) before it installs; an agent without a state (`UnattendedAccess.HasUnknownAgent`: settings lost, a setup that broke off) is said and "Agent entfernen" offered. `DeskServers.Delete`/`SignOutAsync` and a ThixCloud tombstone leave the account alone while the unattended access hangs on it (`IsUnattendedThrough`). Uninstalling ThixDesk (Windows, interactive and `--quiet`) first runs `UnattendedAccess.TearDownForUninstallAsync` (agent and device away; when the administrator question is declined at least the device, so the agent's token is dead, and the text says what is left); on macOS there is no uninstall step. A timeout of the macOS password window kills `osascript`; on Windows the UAC prompt of a timed-out setup cannot be closed. The server side is Matgate 0.70 (`Mat.Desk.Server`, `IDeskDirectory`: a desk device is reached only by its owner, the administrators and entries made for that very connection); the agent side Matgate agent 0.18 (`setup --desk`; its `DeskManaged` mode offers the screen plugin only).

**QuickDesk** is the program without installation for the supported person: one window (the server's ADDRESS large - host and port, punycode for letters of other scripts, no path -, under it small "nennt sich ..." with what the
server or the file name calls itself, cleaned by `QuickDeskName.CleanDisplayName`: 60 characters, no control or formatting characters; ID, password, status; a typed address is
checked against `/app/api/desk/info` first and "Andere Adresse" goes back), the question before EVERY access (`AccessDialog`: always on top, default "Ablehnen"), a red frame + bar while
somebody watches (`SessionOverlay`: four thin windows per screen and the bar, so nothing has to be click-through; they refuse to be closed by the one who watches), "Beenden"/closing ends the whole program (the
single file's unpacked libraries in `%TEMP%\.net\<name>` are removed by `ExtractFolder`: a hidden `cmd` after the exit, the folders of earlier runs at the next start). No installation, registry, autostart,
service or administrator rights. One signed file serves every server: the server hands it out RENAMED (`QuickDesk_<code>.exe`; macOS a zip with
`QuickDesk_<code>.app`), the code is base64url of `{"v":1,"u":"<server>","i":"<invitation>"}` and QuickDesk reads it from its own file name (`QuickDeskName`
in ThixDesk.Core, **compiled into QuickDesk as a link** - it has no dependencies, the rest of ThixDesk.Core would bring Mat.Remote's 20 MB along). The host is
`DeskHost` of `Mat.Agent` (Matgate submodule); `QuickDeskHost` turns it into the state the window shows.

**Austausch (clipboard, sound, files; step 9.2 / 9.5):** in the session bar the button "Austausch" opens three switches per session (start values: Einstellungen › Sitzungen - `SessionClipboard`
on, `SessionSound` off, `SessionFiles` on) and "Datei senden ..." (a file can also be dropped on the picture). What the session may do is what the HOST allows (`screen.desk.features` = `DeskSessionFeatures`, sent when the picture opens
and whenever the person at the host switches something) AND the server carries (`/app/api/desk/info` `features`, asked while the socket opens): `DeskScreen.Capabilities`; a switch that is not allowed is off and says why, an older host that never says
shows none. **Clipboard:** text (`screen.clip.set` / `screen.clip`) and pictures (PNG; `screen.clip.begin/chunk/end` with `kind: image`) both ways, synced when the picture gets the focus, the window comes to the front or the switch goes on
(`SessionView.Share`; the fingerprint keeps both sides from echoing); files of the host's clipboard are not offered. **Sound:** `screen.audio {on, codec: "pcm"}` as a JSON boolean, 48 kHz stereo 16-bit PCM into `AudioPlayer` (waveOut / AudioQueue). **Files:**
`DeskScreen.SendFilesAsync` = `screen.clip.begin { id, to: "downloads", files }`, 128 KB pieces, `screen.clip.end`; the host saves into ITS Downloads folder only (plain names, never over a file, all or nothing, internet zone mark on Windows) and answers
`screen.file.done` (the names as saved) or `screen.file.failed` (`DeskFileRefusals`); no folders, one transfer at a time, a bar over the picture shows progress and "Abbrechen". The host side is `DeskGate` / `DeskPolicy` / `DeskFiles` in Mat.Agent
(Matgate): QuickDesk shows every use (`QuickDeskNotices` = `ShareNotices` of `src/Shared/Share`: a line in the bar and in the window's list) and has the same three switches in its window and in the red bar (`QuickDeskShare`, `IQuickDeskHost.SetShare`; the bar's own type is `ShareSwitches`); "Diesen PC freigeben" has them too (see there).

**H.264 (step 9.1):** `DeskScreen` asks for `picture=h264` when (a) `SessionH264` is on (Einstellungen › Sitzungen, default on), (b) the decoder library is there, (c) the server's `/app/api/desk/info` lists `h264` (`DeskApi.FeatureH264`; an older one does not: tiles) and (d) the library opens. Otherwise tiles, with the reason in `PictureText` (details of the status bar). The decoder is Cisco's **OpenH264** (`Matgate.Display.Video.OpenH264Decoder` in Mat.Remote: function pointers through the vtable, a self-check with a hand-made stream `H264PcmStream` before it is accepted, I420 to BGRX with BT.709 limited = what the agent encodes). **Cisco's patent licence conditions are binding** (`H264Codec`, `OpenH264Binary`): the binary is fetched on its own from Cisco's server on first use (`H264Codec.PrepareAsync` into `AppPaths.CodecDirectory`, `<data>/codecs`; pinned by version, size and SHA-256 of the download and the library; never in the installer or the repo), the user can switch it off (the switch carries the text "OpenH264 Video Codec provided by Cisco Systems, Inc."), and the licence text is on the About page. A failed fetch is not tried again for ten minutes. The host (Mat.Agent) may answer tiles for `h264` when it has no encoder: `screen.monitor` carries the `picture` it really makes, `DeskScreen.PictureFormat` goes by it; `screen.video` (Annex B, `seq`, `key`, `width`, `height`) is decoded and drawn whole, acknowledged like a tile; a video smaller than the screen (the host halves one wider than 2560) is stretched to the screen's size, so the mouse keeps its coordinates. A picture that cannot be decoded asks for a key frame (`screen.key`); eight in a row make the session tell the host `screen.config { picture: "tiles" }` and stay on tiles. Tests never touch the network: `TestData` makes the fetch fail (`H264Codec.FetchForTests`); `DeskTests.H264` fetches Cisco's file once into the temp folder (`MATGATE_OPENH264_DECODER` names a file instead) and feeds the screen hand-made streams.

**ThixCloud (step 9.6):** the servers (without any sign-in) and the favourites go through the general sync (app `desk`, contract 1.24.0).

Stack: **.NET 10**, C#, **Avalonia 11.3** with **MatDesktop** (the desktop toolkit of MatDesign, a COPY in `src/ThixDesk/MatDesktop/`), xUnit
(+ Avalonia.Headless). The scaffold (setup, updates, autostart, tray, self test, snapshots, CI) is derived from **ThixGate**; the viewer is its
session view cut down to what the "tiles" picture needs.

## Build / run / test

- Clone with the submodule: `git clone --recurse-submodules ...` (or `git submodule update --init`).
- `dotnet build ThixDesk.slnx` - expected: 0 warnings, 0 errors. On Windows the projects target `net10.0-windows10.0.19041.0`, elsewhere `net10.0`
  (`DesktopTargetFramework`); `Mat.Remote(.Contracts)` stay `net10.0`.
- `dotnet test ThixDesk.slnx`:
  - `tests/ThixDesk.Tests` (no UI): `DeskTests` - the servers against a fake (`FakeDeskServer`: info, a server without `api >= 1`, PKCE sign-in, sessions,
    invitations, a signed-out device) and the screen socket with its handshake (`FakeDeskScreenServer` plays Matgate's `DeskRelay`: password wrong then right,
    no password, every refusal, giving up, the refusals of the socket, tiles, input, `screen.ended`); `PlatformTests` - setup, autostart, updates.
  - `DeskTests.H264.cs`: H.264 against the fake host (key and later pictures decoded to known pixels, a smaller video stretched, an older server / a broken library / a host without encoder / undecodable pictures fall back to tiles) and `H264Codec` (fetched once, not while off, a failed fetch not retried at once).
  - `DeskTests.Share.cs`: the session's capabilities against the fake host (what the host allows, the server takes away, clipboard both ways, sound as PCM and as a JSON boolean, files in pieces / refused / cancelled / session ended);
    `UiTests.Share.cs`: the switches of a session, the settings as start values, the transfer bar, the clipboard in the headless window.
  - `tests/ThixDesk.UiTests`: the UI headless (every page light/dark, the start page without a server / not signed in / with sessions and an invitation,
    the server form, **a whole session through the fake**: connecting, password dialog, "Warte auf Bestätigung am anderen PC …", picture, mouse, keys,
    Strg+Alt+Entf, status, "Getrennt"; "Abgelehnt"; tabs, undock/dock; the snapshot, the tray menu, key map, the copy of MatDesktop unchanged, no window
    writes a colour of its own; `THIXDESK_SCREENSHOTS=<folder>` keeps screenshots).
  - **Step 10:** `DeskTests.Modes` (the hello carries the mode, a watching session sends nothing to the host, control given / taken back, a watcher is never turned into a steerer, `view_unsupported`, a server without `viewmode`, the PC key in the device request), `ShareThisPcTests.Step10` (the question names the mode, request / grant / revoke, the PC key and the fixed ID, `id_in_use`, the agent holds the ID, `AgentChanged`), `QuickDeskModeTests` / `QuickDeskHostModeTests` (the question, the bar, revoke, the fixed ID, 409), `UiTests.Modes` (both directions side by side / stacked, the mode choice for ID / favourites / waiting sessions, a session in "view" with the request and its answers, `view_unsupported` with "Stattdessen steuern", the session that comes in on the left, the fixed ID and the agent on the panel).
  - **Share this PC** (`ShareThisPcTests` in ThixDesk.Tests against `FakeShareServer`, a Kestrel desk server: ID/password, the question, wrong password never asks, invitation mode, off/exit/resume, end session, policies, the log has no password;
    `UnattendedAccessTests` with `FakeRelease` (agent-latest) and a fake elevated process that sees the arguments and the token file: token in the file and not on the command line, checksum/version, group, reuse of an offline device, failures take the device away,
    `uninstall --desk` with the installed program, a server that is away, the status; `ShareUiTests` in UiTests: the panel, the question on top, the frame and the bar, "Beenden", the confirmation before installing). Nothing installs anything: the elevated process is `ElevatedAgent.RunnerForTests`.
  - `tests/QuickDesk.Tests`: `QuickDeskHostTests` (the host against a Kestrel fake server with the handshake: registration with the invitation, the question,
    yes, no, invitation without password but with the question, a wrong password never reaches the person, the server's refusals in words, unreachable), `QuickDeskWindowTests`
    (the window in light/dark, the address that is typed, the question, the frame and the bar, "Beenden", no colour of its own). Own project: QuickDesk carries its own copy of
    MatDesktop's types (linked files), which must not meet ThixDesk's in one assembly.
  - `DeskEndToEndTests` (opt-in): a real Matgate and a real host. Matgate native, no Docker: `dotnet build external/Matgate/Matgate`, then
    `MATGATE_DATA_DIR=<folder> MATGATE_ADMIN_USER=admin@example.com MATGATE_ADMIN_PASSWORD=Start12345 ASPNETCORE_URLS=http://127.0.0.1:18300 dotnet external/Matgate/Matgate/bin/Debug/net10.0/Matgate.dll`;
    the host - **with `MATGATE_AGENT_SCREEN_TEST=1`, otherwise it shows the REAL screen of this computer and takes the mouse and keys**:
    `external/Matgate/agent/Matgate.Agent/bin/Debug/net10.0-windows/matgate-agent.exe desk --server http://127.0.0.1:18300 --name E2E-PC` (its console
    shows ID and password and asks `Allow? [y/N]`: feed it `y` lines, e.g. `(while true; do sleep 2; echo y; done) | matgate-agent ...`; a second host fed `n`
    is the declining one). Then `THIXDESK_E2E_DESK=http://127.0.0.1:18300 THIXDESK_E2E_DESK_USER=… THIXDESK_E2E_DESK_PASSWORD=… THIXDESK_E2E_HOST_ID=…
    THIXDESK_E2E_HOST_PASSWORD=…` (+ `THIXDESK_E2E_DECLINE_ID/_PASSWORD`; `THIXDESK_E2E_SEND_INPUT=1` sends mouse and keys, only with the host in test mode: its picture is then a generated one and input
    is only reported). Without test mode the screen is the real one - **never publish such a screenshot**.
  - `DeskEndToEndTests.Modes.cs` (opt-in, **THIXDESK_E2E_FEED=<file>** besides the variables above): step 10 against a real Matgate and a real host - ThixDesk watches ("Nur ansehen"), asks to steer, gets the control, loses it again when the host's person takes it back, then steers from the start. Feed the host's console from that file (`tail -f <file> | matgate-agent desk --server ... --name E2E-PC`); the test writes `y` (every answer) and `revoke` into it. The host's ID is its PC's fixed ID (a second `matgate-agent desk` on the same PC gets `409 id_in_use`).
  - `DeskEndToEndTests.QuickDesk.cs` (opt-in, Windows, **THIXDESK_E2E_QUICKDESK=1** besides the variables above): a real Matgate whose `MATGATE_QUICKDESK_URL` is a folder with the published
    `QuickDesk.exe` and a `quickdesk.json` (version, `windows: { file, sha256, size }`) -> ThixDesk makes an invitation, loads the file (the name is read), starts it (`MATGATE_AGENT_SCREEN_TEST=1`:
    a generated picture), it appears in the waiting sessions, connect without an ID, "Ablehnen" -> "Abgelehnt", "Zulassen" -> picture; frame and bar (6 windows) during, 1 after. Nobody sits at the
    other computer, so `Press-Button.ps1` presses QuickDesk's buttons through UI Automation.
  - In `DeskEndToEndTests` (test mode host, `THIXDESK_E2E_SEND_INPUT=1`) the host's capabilities, the sound wish and a file into the host's TEST Downloads folder (`%TEMP%Matgate AgentDownloads (Test)`) are checked too.
  Tests never touch real data, the Keychain, the registry or LaunchAgents (`TestData`; the Downloads folder is a test folder, `DeskClient.DownloadsFolderForTests`).
- **Snapshots:** `dotnet run --project src/ThixDesk -- --snapshot docs/images` draws every window headless (light, dark, 1x) from `SampleData`
  (Core: two servers - a Matgate this computer is signed in to, a MatDesk it is not - and three waiting hosts, served by `SampleData.Server`, an HTTP
  stand-in) with pinned clock 12.11.2026 14:32, version 1.0.0, computer ANNA-PC. A new page: add it to `Snapshot.cs` (and `FileNames`).
- `ThixDesk.exe --self-test <report>` checks the published (trimmed) program; CI runs it after every Windows publish. `QuickDesk.exe --self-test <report>` does the same for QuickDesk (the
  name of the file, the JSON of the Desk-API, Mat.Agent's host against a stand-in server on this computer, the windows) and prints `own name: <server> <invitation>` - CI runs it on the program as it
  is (`own name: none`) and renamed with " (1)" behind the name.
- `dotnet publish src/QuickDesk/QuickDesk.csproj -c Release -r win-x64 -o <folder>`: one trimmed file of about 50 MB (WinForms for Mat.Agent's clipboard is most of it). For a try against a local Matgate:
  `QuickDesk.exe --server http://127.0.0.1:18300 --invite <code> --name Support` (with `MATGATE_AGENT_SCREEN_TEST=1` it shows a generated picture, not this computer's screen).
- **MatCloud contract:** `src/ThixDesk.Core/MatCloud/` is a COPY (never edit): `node <MatCloud>/tools/contract-copy.js src/ThixDesk.Core` (version in `matcloud.version`, held by a UI test).
  `SyncTests` run two computers (two data folders) against `FakeCloud` (MatCloud in memory): servers and favourites shared, never a sign-in; the newer change wins; deleted
  server takes its favourites; the same address on two computers (two ids) - favourites travel with their server address and show on both; parts switched off;
  ThixLauncher's hand-over; `DisableCloud`, `DisableServers` and `LockConfiguration` (the sync pauses).
- **MatDesktop** (`src/ThixDesk/MatDesktop/`) is a COPY from MatDesign: never edit it here.
- **Mat.Remote(.Contracts)** is Matgate's: change it in Matgate, push there, then move the submodule (`cd external/Matgate && git fetch && git checkout <commit>`;
  commit the new pointer here). ThixDesk uses `Mat.Remote.Contracts/Desk/` (the Desk-API types, `ScreenTiles`) and the screen interfaces of `Mat.Remote`
  (`IScreenBackend`, `IScreenHost`, `IScreenMeter`, `FrameReader`) so that the session view stays the one of ThixGate. Submodule now: Matgate branch feature/desk-viewmode-pcid (58f8f78: step 10 - modes, fixed ID, `PcKey`, the third server kind removed; Matgate 0.71, Mat.Agent 0.5, agent 0.19; after the merge point it at main) (QuickDesk and the share use `agent/Mat.Agent` of it, `DeskHost`; Directory.Build.props silences two warnings of that project that Matgate's own build shows).
- Icons: `cd tools && npm install && node render-icons.js` renders `branding/*.svg` into `branding/png` and `src/ThixDesk/Assets` (Playwright's headless
  shell, not Edge: every Edge start with a fresh profile counts as a failed Windows logon).
- `THIXDESK_DATA_DIR=<folder>` runs an own instance with its own data.
- `scripts/package-macos.sh` builds `ThixDesk.app`, the update zip and the dmg.

## Map

```
external/Matgate        submodule: Matgate; ThixDesk uses Mat.Remote.Contracts/ (Desk-API v1 types, ScreenTiles) and the screen interfaces of Mat.Remote/
src/ThixDesk.Core       (no UI) models, business layer (static classes), infrastructure
  Models/               AppSettings (+ OpenSessionIn, SessionClipboard/SessionSound/SessionFiles, Servers, DefaultServerId, Favorites, Cloud, Sync), DeskServerAccount (name, address, kind, version, quick mode,
                        user, device, protected token, UpdateDate), DeskFavorite (server, Desk-ID, name), CloudModels (CloudSettings, SyncBook with marks and
                        tombstones, SyncCollections servers/favorites), DeskTarget (server, Desk-ID, names), InstallerConfig, BusinessException
  Business/             H264Codec (Cisco's OpenH264 decoder: fetch on first use, state, notice and licence text), CloudSyncService (sign-in to ThixCloud in the browser / with a password / from ThixLauncher's hand-over, one background loop: push -> pull ->
                        long poll; parts switched off stay local), CloudSyncItems (servers WITHOUT user/device/token, favourites; newer UpdatedAt wins; an address
                        must pass the typed-in rule), SyncLedger (pending rows by UpdateDate vs. marks, tombstones; all in settings.json), DeskFavorites
                        (save/delete/list per server), DeskServers (the accounts: SaveAsync checks /app/api/desk/info and refuses api < 1, address rules - https, http only for this
                        computer -, default, delete; SignInAsync = browser sign-in with PKCE, client_id=thixdesk, back to 127.0.0.1; SignOutAsync;
                        MarkSignedOut on a 401), DeskClient (sessions, invites, the download address, groups and devices of the unattended access), ShareThisPc (attended share: DeskHost, state, question hook), UnattendedAccess (device + agent service, see above), DeskScreen (IScreenBackend + IScreenMeter of
                        /app/api/desk/<id>/screen?picture=tiles: the handshake desk.hello/auth/password/accepted/denied - DeskPhase, DeskPasswordPrompt,
                        DeskDeniedException -, then screen.ready/tiles/cursor; input as screen.input, Strg+Alt+Entf as screen.sas; DeskWire =
                        the 4-byte-header frame of the server), SampleData, SettingsService, AccessPolicy (LockConfiguration, DisableUpdates,
                        DisableServers, DisableCloud, DisableSharing, DisableUnattended), AutostartService, InstallService, InstallerOptions, UpdateService, MacAppBundle
  Infrastructure/       AgentPackage (the Matgate agent from agent-latest, checked), ElevatedAgent (setup/uninstall with administrator rights, the token file), ServerSocket (WebSocket with the device token on a TCP connection of its own: round trip), LoopbackCallback (the browser comes
                        back to 127.0.0.1), SettingsStore, TokenStore (DPAPI / Keychain, SecretKind.Server and .Cloud), CloudClient (the HTTP calls to ThixCloud on the copied contract), AtomicFile, Http (user agent), AppPaths,
                        AppInfo, AppClock, Log, ProblemReports
  Platform/             WindowActivation, Windows/ShellLink, Windows/EnvironmentChange
src/QuickDesk            the program without installation (Avalonia; Business/ QuickDeskHost = DeskHost of Mat.Agent as a state (+ Share, SetShare, Notice), QuickDeskNotices = what the support did in words, QuickDeskInfo = own name, typed address, the server's words;
                        Windows/ QuickDeskWindow (AccessDialog and SessionOverlay are src/Shared/Share, linked); SelfTest; Program --server/--invite/--name for tries). Links QuickDeskName.cs and MatDesktop/ from the other projects.
src/Shared/Share         AccessDialog, SessionOverlay (frame, bar, the three switches and the line of what the support did), ShareUi: the question and the red frame, linked into ThixDesk and QuickDesk (namespace ThixDesk.Share)
src/ThixDesk            (Avalonia app)
  App / Program         start-up, setup mode, single instance, tray; the end closes the sessions
  MainWindow            MatTitleBar (open sessions in the middle), MatNav (Start | Einstellungen; foot: the default server and the ThixCloud state, version = About;
                        folded a rail), tabs of the docked sessions above the page; forms on top with a back stack (Zurück/Esc). Ctrl/Cmd+1, +, +B
  Pages/                StartPage (two direction cards, side by side from 1000 px, else stacked: "Anderen PC fernsteuern" = server choice, Desk-ID, Steuern/Nur ansehen, Verbinden, waiting sessions with viewMode/activeMode,
                        QuickDesk erstellen -> invitation card with the links; "Merken" + the favourites of the chosen server; "Zugriff auf diesen PC erlauben" = SharePanel), ServerPages (ServersPanel in
                        Einstellungen › Server, ServerForm), SettingsPage (Allgemein | Sitzungen | Server | ThixCloud | Updates | Erweitert), AboutPage
  Sessions/             SessionView (IScreenHost: draws the tiles into a WriteableBitmap on demand, pointer, keys as scancodes - flags are JSON booleans
                        as Matgate's page sends them, the agent fails on numbers -, states as an overlay: Verbinde / Kennwort nötig / Warte auf Bestätigung
                        am anderen PC / Abgelehnt / Getrennt); partial .Status (status bar: chips, graph, details, numbers in the picture), .Mode (badge, direction text, "Steuerung anfordern", messages),
                        .FullScreen (floating bar), .Share (Austausch: clipboard, sound, files - switches, "Datei senden", drop, the transfer bar); AudioPlayer (PCM out: waveOut / AudioQueue);
                        SessionHub (tab or window, Abdocken/Andocken, one session per computer), SessionWindow, KeyMap,
                        StatusGraph, NullScreenHost
  Sharing/              ShareCoordinator: the question (AccessDialog) and the red frame + bar (SessionOverlay) of "Diesen PC freigeben"; Pages/SharePanel = its switches (share, unattended access)
  Controls/             DirectionCard (the card of one direction: tint, heading, the way), ModeChoice (Steuern | Nur ansehen)
  Controls/ Dialogs/ Setup/ Tray/  ActionBar, EditLayout (THE create/update page), FormFields, InfoBar, StatePill, IconLabel; ConfirmDialog, PromptDialog,
                        PasswordDialog, ProblemReportDialog; ThixDeskSetup (Windows); TrayIcon (the default server, "Anderen PC steuern …")
tests/ThixDesk.Tests    core against the fakes (FakeDesk.cs is compiled into the UI tests too), platform
tests/ThixDesk.UiTests  the UI headless, a session through the fake, the end-to-end tests (opt-in; Press-Button.ps1 for QuickDesk's)
tests/QuickDesk.Tests   QuickDesk: the host against a fake server, the windows headless
```

## Conventions

- **Microsoft C# coding conventions**, file-scoped namespaces, `_camelCase` fields, human-readable names, early returns, no needless nesting.
- **Business layer = static classes.** The UI never touches the settings file, HTTP or sockets; validation **and permission checks** (AccessPolicy) live in
  the business layer. Errors are `BusinessException(message, field)`; forms show them at the field (`EditLayout.Run`).
- **Secrets:** the device token of an account lives only in the vault (TokenStore: Windows DPAPI value in settings.json, macOS Keychain). Never in a
  log, a command line or an export. The session password is typed per session into `PasswordDialog` and goes to the other computer, which checks it -
  ThixDesk keeps nothing.
- **Servers:** the Desk-API v1 is fixed in `Mat.Remote.Contracts/Desk` (Matgate). A change of the API goes to Matgate first.
- **UI rules (the owner's):** CRUD = list + create/update page with delete (`EditLayout`); actions below, left-aligned, positive to negative, delete with a gap;
  buttons in one row; icons where they help; hide what does not apply; the menu is MatNav. Colours only from MatDesktop's theme; ThixDesk's accent is `#9333EA`.
- **Platforms:** one code base; differences behind `OperatingSystem.IsWindows()/IsMacOS()`. macOS cannot be checked from Windows: CI builds and tests it.
- Edit text files with the editor tools (UTF-8): Windows PowerShell 5.1 `Get-Content`/`Set-Content` double-encode umlauts.
- Tests that pump the UI must not block it (`Pump`/`WaitFor` in `UiTests`): the code under test answers on the UI thread, a blocking `GetResult()` there deadlocks.

## Versioning, branches, CI

- `Directory.Build.props` holds major/minor. CI sets `Channel`, `BuildNumber` (GitHub run number), `BuildDate`: release `0.1.42-20261126` (main or a tag `v*`),
  nightly `nightly-43-20261126` (dev), local `local-20261126` (everything else).
- Branches: `main` = release, `dev` = nightly, features `feature/<name>` with a pull request against `dev`. **Commits are authored by Matthias Schmoldt only -
  no co-author trailers, no other names (also not in branch names), no "generated with" lines.**
- `.github/workflows/desktop.yml` runs **only by hand (`workflow_dispatch`) or by a tag `v*`** (the repository is private): checkout with submodules;
  Windows (`dotnet test`, publish win-x64 single file, self test, `ThixDeskSetup.exe`; **QuickDesk**: publish win-x64, self test as it is and renamed, `QuickDesk.exe`), macOS (test, publish osx-arm64/osx-x64,
  `scripts/package-macos.sh`; **QuickDesk**: `scripts/package-quickdesk-macos.sh` = `QuickDesk.app` in a zip, then the check of the plan: rename the .app, `codesign --verify --deep --strict`, `spctl -a -vv`,
  start the renamed program), publish (manifest `thixdesk-update.json`, rolling releases `release-channel` / `nightly-channel`; release also `v<version>`; **`quickdesk-latest`** from the release channel only:
  `QuickDesk.exe`, `QuickDesk-macOS-<arm64|x64>.zip`, `quickdesk.json` with version, sha256 and size per system - what Matgate and MatDesk hand out). `publish` needs only a green Windows job.
  **Signing (OPEN):** ad hoc on the Mac (like Matgate's agent), nothing on Windows - there is no Authenticode or Developer ID certificate yet (`QUICKDESK_SIGN_IDENTITY` takes one on the Mac; then `spctl` must accept
  the renamed app). Without them anybody can patch the published file and hand it on, and Gatekeeper/SmartScreen warn the customer: QuickDesk is not to go to real customers before this is done.
  **Where servers load it from:** the repository is private, so the release step ALSO puts `quickdesk-latest` into the public `Real-TTX/Matgate` (the default feed of Matgate) - that needs the secret
  `MATGATE_RELEASES_TOKEN` (fine-grained token, Contents read/write on Real-TTX/Matgate only); without it the step only warns. `MATGATE_QUICKDESK_URL` of a server points elsewhere.
  Run it on the feature branch to get the macOS build checked (nothing is published from a branch other than main, dev or a tag).

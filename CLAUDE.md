# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code: update it whenever architecture, interfaces or conventions change.

## What ThixDesk is

**Remote support like TeamViewer** for **Windows and macOS**, in the line of the Thix apps: see and steer another computer by its **Desk-ID** and
its **session password**; later share this computer (`Diesen PC freigeben`), and **QuickDesk** - a program without installation for the one you
support. A session always goes through a **server** that speaks the **Desk-API v1**: Matgate, MatDesk or MatRemote (the plan, with the API, the
handshake and the nine steps, is `docs/thixdesk-plan.md` in Real-TTX/Matgate). The server is an **account** in the settings (several, one is the
default); ThixDesk finds out what it is by `GET /app/api/desk/info` and refuses one without `api >= 1`. UI language German; code, comments and
identifiers English. Accent `#9333EA`, ThixCloud app id `desk`, picture format `h264` when the decoder and the server allow it, else `tiles`.

**State (step 6 and 9.1 / 9.2 / 9.5 of the plan):** the scaffold and the **viewer** are built - servers, sign-in, the waiting sessions, invitations (QuickDesk
links, "Herunterladen" into the Downloads folder), the session (password, question at the other computer, picture, mouse, keys) - and **QuickDesk**
(`src/QuickDesk`, see below) - and **clipboard, sound and files in a session** (step 9.2 / 9.5, see "Austausch" below) and **H.264** (step 9.1, see below). **Not yet:** "Diesen PC freigeben" (the left column of the start page is a note; step 9), the history list.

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
(Matgate): QuickDesk shows every use (`QuickDeskNotices`: a line in the bar and in the window's list) and has the same three switches in its window and in the red bar (`QuickDeskShare`, `IQuickDeskHost.SetShare`).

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
  (`IScreenBackend`, `IScreenHost`, `IScreenMeter`, `FrameReader`) so that the session view stays the one of ThixGate. Submodule now: Matgate branch `feature/desk-h264` (480fa2f, built on `feature/desk-clipboard-files`; **after their merge move it to the main commit**) - before that main from 49a96e0 (QuickDesk uses `agent/Mat.Agent` of it, `DeskHost`; Directory.Build.props silences two warnings of that project that Matgate's own build shows).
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
                        MarkSignedOut on a 401), DeskClient (sessions, invites, the download address), DeskScreen (IScreenBackend + IScreenMeter of
                        /app/api/desk/<id>/screen?picture=tiles: the handshake desk.hello/auth/password/accepted/denied - DeskPhase, DeskPasswordPrompt,
                        DeskDeniedException -, then screen.ready/tiles/cursor; input as screen.input, Strg+Alt+Entf as screen.sas; DeskWire =
                        the 4-byte-header frame of the server), SampleData, SettingsService, AccessPolicy (LockConfiguration, DisableUpdates,
                        DisableServers, DisableCloud), AutostartService, InstallService, InstallerOptions, UpdateService, MacAppBundle
  Infrastructure/       ServerSocket (WebSocket with the device token on a TCP connection of its own: round trip), LoopbackCallback (the browser comes
                        back to 127.0.0.1), SettingsStore, TokenStore (DPAPI / Keychain, SecretKind.Server and .Cloud), CloudClient (the HTTP calls to ThixCloud on the copied contract), AtomicFile, Http (user agent), AppPaths,
                        AppInfo, AppClock, Log, ProblemReports
  Platform/             WindowActivation, Windows/ShellLink, Windows/EnvironmentChange
src/QuickDesk            the program without installation (Avalonia; Business/ QuickDeskHost = DeskHost of Mat.Agent as a state (+ Share, SetShare, Notice), QuickDeskNotices = what the support did in words, QuickDeskInfo = own name, typed address, the server's words;
                        Windows/ QuickDeskWindow, AccessDialog, SessionOverlay; SelfTest; Program --server/--invite/--name for tries). Links QuickDeskName.cs and MatDesktop/ from the other projects.
src/ThixDesk            (Avalonia app)
  App / Program         start-up, setup mode, single instance, tray; the end closes the sessions
  MainWindow            MatTitleBar (open sessions in the middle), MatNav (Start | Einstellungen; foot: the default server and the ThixCloud state, version = About;
                        folded a rail), tabs of the docked sessions above the page; forms on top with a back stack (Zurück/Esc). Ctrl/Cmd+1, +, +B
  Pages/                StartPage (two columns, stacked below 1000 px: "Anderen PC steuern" = server choice, Desk-ID, Verbinden, waiting sessions,
                        QuickDesk erstellen -> invitation card with the links; "Merken" + the favourites of the chosen server; "Diesen PC freigeben" = placeholder), ServerPages (ServersPanel in
                        Einstellungen › Server, ServerForm), SettingsPage (Allgemein | Sitzungen | Server | ThixCloud | Updates | Erweitert), AboutPage
  Sessions/             SessionView (IScreenHost: draws the tiles into a WriteableBitmap on demand, pointer, keys as scancodes - flags are JSON booleans
                        as Matgate's page sends them, the agent fails on numbers -, states as an overlay: Verbinde / Kennwort nötig / Warte auf Bestätigung
                        am anderen PC / Abgelehnt / Getrennt); partial .Status (status bar: chips, graph, details, numbers in the picture),
                        .FullScreen (floating bar), .Share (Austausch: clipboard, sound, files - switches, "Datei senden", drop, the transfer bar); AudioPlayer (PCM out: waveOut / AudioQueue);
                        SessionHub (tab or window, Abdocken/Andocken, one session per computer), SessionWindow, KeyMap,
                        StatusGraph, NullScreenHost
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

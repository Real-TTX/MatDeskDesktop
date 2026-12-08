# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code: update it whenever architecture, interfaces or conventions change.

## What ThixDesk is

**Remote support like TeamViewer** for **Windows and macOS**, in the line of the Thix apps: see and steer another computer by its **Desk-ID** and
its **session password**; later share this computer (`Diesen PC freigeben`), and **QuickDesk** - a program without installation for the one you
support. A session always goes through a **server** that speaks the **Desk-API v1**: Matgate, MatDesk or MatRemote (the plan, with the API, the
handshake and the nine steps, is `docs/thixdesk-plan.md` in Real-TTX/Matgate). The server is an **account** in the settings (several, one is the
default); ThixDesk finds out what it is by `GET /app/api/desk/info` and refuses one without `api >= 1`. UI language German; code, comments and
identifiers English. Accent `#9333EA`, ThixCloud app id `desk`, picture format of v1 `tiles`.

**State (step 5 of the plan):** the scaffold and the **viewer** are built - servers, sign-in, the waiting sessions, invitations (QuickDesk
links), the session (password, question at the other computer, picture, mouse, keys). **Not yet:** "Diesen PC freigeben" (the left column of the
start page is a note; steps 6 and 9), QuickDesk itself (step 6; the server hands out the file from then on), the history list, H.264, clipboard and
sound.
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
  - `tests/ThixDesk.UiTests`: the UI headless (every page light/dark, the start page without a server / not signed in / with sessions and an invitation,
    the server form, **a whole session through the fake**: connecting, password dialog, "Warte auf Bestätigung am anderen PC …", picture, mouse, keys,
    Strg+Alt+Entf, status, "Getrennt"; "Abgelehnt"; tabs, undock/dock; the snapshot, the tray menu, key map, the copy of MatDesktop unchanged, no window
    writes a colour of its own; `THIXDESK_SCREENSHOTS=<folder>` keeps screenshots).
  - `DeskEndToEndTests` (opt-in): a real Matgate and a real host. Matgate native, no Docker: `dotnet build external/Matgate/Matgate`, then
    `MATGATE_DATA_DIR=<folder> MATGATE_ADMIN_USER=admin@example.com MATGATE_ADMIN_PASSWORD=Start12345 ASPNETCORE_URLS=http://127.0.0.1:18300 dotnet external/Matgate/Matgate/bin/Debug/net10.0/Matgate.dll`;
    the host - **with `MATGATE_AGENT_SCREEN_TEST=1`, otherwise it shows the REAL screen of this computer and takes the mouse and keys**:
    `external/Matgate/agent/Matgate.Agent/bin/Debug/net10.0-windows/matgate-agent.exe desk --server http://127.0.0.1:18300 --name E2E-PC` (its console
    shows ID and password and asks `Allow? [y/N]`: feed it `y` lines, e.g. `(while true; do sleep 2; echo y; done) | matgate-agent ...`; a second host fed `n`
    is the declining one). Then `THIXDESK_E2E_DESK=http://127.0.0.1:18300 THIXDESK_E2E_DESK_USER=… THIXDESK_E2E_DESK_PASSWORD=… THIXDESK_E2E_HOST_ID=…
    THIXDESK_E2E_HOST_PASSWORD=…` (+ `THIXDESK_E2E_DECLINE_ID/_PASSWORD`; `THIXDESK_E2E_SEND_INPUT=1` sends mouse and keys, only with the host in test mode: its picture is then a generated one and input
    is only reported). Without test mode the screen is the real one - **never publish such a screenshot**.
  Tests never touch real data, the Keychain, the registry or LaunchAgents (`TestData`).
- **Snapshots:** `dotnet run --project src/ThixDesk -- --snapshot docs/images` draws every window headless (light, dark, 1x) from `SampleData`
  (Core: two servers - a Matgate this computer is signed in to, a MatDesk it is not - and three waiting hosts, served by `SampleData.Server`, an HTTP
  stand-in) with pinned clock 12.11.2026 14:32, version 1.0.0, computer ANNA-PC. A new page: add it to `Snapshot.cs` (and `FileNames`).
- **MatCloud contract:** `src/ThixDesk.Core/MatCloud/` is a COPY (never edit): `node <MatCloud>/tools/contract-copy.js src/ThixDesk.Core` (version in `matcloud.version`, held by a UI test).
  `SyncTests` run two computers (two data folders) against `FakeCloud` (MatCloud in memory): servers and favourites shared, never a sign-in; the newer change wins; deleted
  server takes its favourites; the same address on two computers (two ids) - favourites travel with their server address and show on both; parts switched off;
  ThixLauncher's hand-over; `DisableCloud`, `DisableServers` and `LockConfiguration` (the sync pauses).
- `ThixDesk.exe --self-test <report>` checks the published (trimmed) program; CI runs it after every Windows publish.
- **MatDesktop** (`src/ThixDesk/MatDesktop/`) is a COPY from MatDesign: never edit it here.
- **Mat.Remote(.Contracts)** is Matgate's: change it in Matgate, push there, then move the submodule (`cd external/Matgate && git fetch && git checkout <commit>`;
  commit the new pointer here). ThixDesk uses `Mat.Remote.Contracts/Desk/` (the Desk-API types, `ScreenTiles`) and the screen interfaces of `Mat.Remote`
  (`IScreenBackend`, `IScreenHost`, `IScreenMeter`, `FrameReader`) so that the session view stays the one of ThixGate. Submodule now: Matgate main from 49a96e0.
- Icons: `cd tools && npm install && node render-icons.js` renders `branding/*.svg` into `branding/png` and `src/ThixDesk/Assets` (Playwright's headless
  shell, not Edge: every Edge start with a fresh profile counts as a failed Windows logon).
- `THIXDESK_DATA_DIR=<folder>` runs an own instance with its own data.
- `scripts/package-macos.sh` builds `ThixDesk.app`, the update zip and the dmg.

## Map

```
external/Matgate        submodule: Matgate; ThixDesk uses Mat.Remote.Contracts/ (Desk-API v1 types, ScreenTiles) and the screen interfaces of Mat.Remote/
src/ThixDesk.Core       (no UI) models, business layer (static classes), infrastructure
  Models/               AppSettings (+ OpenSessionIn, Servers, DefaultServerId, Favorites, Cloud, Sync), DeskServerAccount (name, address, kind, version, quick mode,
                        user, device, protected token, UpdateDate), DeskFavorite (server, Desk-ID, name), CloudModels (CloudSettings, SyncBook with marks and
                        tombstones, SyncCollections servers/favorites), DeskTarget (server, Desk-ID, names), InstallerConfig, BusinessException
  Business/             CloudSyncService (sign-in to ThixCloud in the browser / with a password / from ThixLauncher's hand-over, one background loop: push -> pull ->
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
                        .FullScreen (floating bar); SessionHub (tab or window, Abdocken/Andocken, one session per computer), SessionWindow, KeyMap,
                        StatusGraph, NullScreenHost
  Controls/ Dialogs/ Setup/ Tray/  ActionBar, EditLayout (THE create/update page), FormFields, InfoBar, StatePill, IconLabel; ConfirmDialog, PromptDialog,
                        PasswordDialog, ProblemReportDialog; ThixDeskSetup (Windows); TrayIcon (the default server, "Anderen PC steuern …")
tests/ThixDesk.Tests    core against the fakes (FakeDesk.cs is compiled into the UI tests too), platform
tests/ThixDesk.UiTests  the UI headless, a session through the fake, the end-to-end test (opt-in)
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
  Windows (`dotnet test`, publish win-x64 single file, self test, `ThixDeskSetup.exe`), macOS (test, publish osx-arm64/osx-x64, `scripts/package-macos.sh`), publish
  (manifest `thixdesk-update.json`, rolling releases `release-channel` / `nightly-channel`; release also `v<version>`). `publish` needs only a green Windows job.
  Run it on the feature branch to get the macOS build checked (nothing is published from a branch other than main, dev or a tag).

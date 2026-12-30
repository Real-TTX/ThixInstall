# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code: update it whenever architecture, interfaces or conventions change.

## What ThixInstall is

An alternative to Ninite for **Windows and macOS**: on the start page of **ThixInstall.Cloud** (server, Docker, port **4955**)
anybody - also without an account - picks apps and scripts ("Makros") and downloads them as **one program** that installs
everything silently. With an account the bundle can also install **ThixInstall itself**: the device then belongs to the
account, shows updates, installs from the catalog and - with **Sync** on - runs the actions sent from the cloud (a simple
Intune/Entra). **Profiles** bundle apps and scripts for devices and allow auto-enrollment with a key. Underneath it uses
**winget / Chocolatey / Homebrew**; the cloud resolves the installers (winget manifests, Homebrew cask API) and **caches the
downloads** - devices take the cache or the package manager first (a setting, per app overridable), the other one is the fallback; further sources are the **Microsoft Store**, direct downloads, **installers uploaded** to the cloud and **our own apps** (Mat and Thix, below), and "App hinzufügen"
searches all sources at once (`src/ThixInstall.Cloud/Business/Sources`). The design (data model, modes, installing) is [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md); the server is
[docs/CLOUD.md](docs/CLOUD.md). Desktop UI in **German and English** (MatDesign docs/LANGUAGES.md): the system decides, the setting Sprache/Language
(Einstellungen › Allgemein) overrides it at the next start; the cloud's web pages are German; code, comments and identifiers English.

Stack: **.NET 10**, C#. Desktop: **Avalonia 11.3** (Fluent underneath our own look, "Apple-like") with **MatDesktop 0.6.4** (copied from MatDesign into
`src/ThixInstall/MatDesktop`: only its language and restart parts are used, its theme is not loaded; never edit the copy, copy again with
`node <MatDesign>/tools/matdesktop-copy.js src/ThixInstall`). Cloud: ASP.NET Core
**Razor Pages**, EF Core + **PostgreSQL**, **MatUi** of the sister project MatDesign (copied into `wwwroot/matui`).

**Our own apps ("Mat-Apps"):** source `InstallMethod.ThixApp` (the update manifest of the app on GitHub; the start page asks the install options
of SETUP-08, the device passes them to the quiet setup). That method says what a Mat app is, never the name or key. They are not seeded:
`Business/MatAppCatalog` of the cloud reads the live catalog of MatLauncher (`docs/catalog.json` on its main branch; at the start of the server and every
6 hours) for names, logos, order and collections, so a new app needs no release of ThixInstall. It takes only repositories of `Real-TTX/`, downloads no
installer, and leaves packages an administrator changed or deleted alone (a resolve is no change: `AppDbContext.SaveUnattendedAsync`). Their channel is rolling, the
file of a new release replaces the old one under the same address: they are resolved every 30 minutes, and `DownloadCache` reads the manifest before it fetches. The category "Mat-Apps" stands first on the start page and in the desktop catalog,
in the order of that catalog (MatLauncher at the top).
**MatLauncher is the companion:** on the start page the first Mat app picked brings it along, visibly; taken out it stays out (an empty package is a new one), and it leaves with the last
Mat app unless it was picked by hand. The browser's history entry keeps that state, so Back shows the same package. Only the page does that: the server adds nothing to a POST, a template shows the old package as it was, and the desktop catalog
never adds an app.

## Build / run / test

- `dotnet build ThixInstall.slnx` – expected: 0 warnings, 0 errors. Desktop projects target `net10.0` (`DesktopTargetFramework`).
- `dotnet test tests/ThixInstall.Tests` – business layer (versions, tickets, recognising apps, catalog view), the agent against
  `FakeCloud` (in memory: enroll, catalog, actions pushed and finished, permissions), real scripts through the job runner, and
  the **UI rendered headless** (`UiTests`; with `THIXINSTALL_SCREENSHOTS=<folder>` screenshots of every page in light and
  dark – look at them; with `THIXINSTALL_ICONS=<folder>` of `<key>.png` files with real icons instead of letters; the logos of the Mat apps are in
  MatLauncher, `src/MatLauncher/Assets/apps`). `BundleTests` drives the
  runner's window through every state with `StepPlayer` (BundleService.UseStepRunnerForTests), no installer runs. Tests never touch the real data, registry values, Keychain or LaunchAgents (`TestData`: own folder,
  own inventory reader, token store in memory, no policies).
- **UI tests** (`[AvaloniaFact]`) run on the UI thread, so the app goes on only when the test lets it: through `Settle`, `WaitUntil` and `RunFor` of `UiLoop`
  (`using static ThixInstall.Tests.UiLoop;`), never through a pump of their own. `Dispatcher.RunJobs` looks at the timers only after a job it ran: in a window
  at rest no `DispatcherTimer` fired. `TestData` begins and ends every test: it waits until the app of the UI test before is gone, and closes the windows a
  test left (`UiTestApp`; `UiTestAppTests` holds both). Every step that runs tests has `timeout-minutes` and `--blame-hang-timeout` (`WorkflowTests`): a test
  that hangs is named and ends the job.
- `dotnet test tests/ThixInstall.Cloud.Tests` – see docs/CLOUD.md (with `THIXINSTALL_TEST_DB` also against PostgreSQL);
  browser checks: `cd tests/e2e && npm install && node run.js http://localhost:4955`.
- **Run the cloud: always rebuild and redeploy the stack:** `./scripts/redeploy.ps1` (`-Clean` drops the volumes).
- Run the desktop app on its own data: `THIXINSTALL_DATA_DIR=<folder>` (own instance, the agent runs inside the app, never
  meets the installed service). `ThixInstall.exe --agent-console` runs the agent with its pipe in a console (the service
  path without installing it). Installing apps for real changes the computer: test with scripts, not with installers.
- Icons: `cd tools && npm install && node render-icons.js` renders `branding/*.svg` (Playwright's headless shell) into
  `branding/png`, `src/ThixInstall/Assets`, `src/ThixInstall.Cloud/wwwroot/img`. `node tools/avalonia-icons.js` turns
  MatDesign's icon sprite into `src/ThixInstall/Themes/Icons.axaml` (never edit that file by hand; add icons in the script).
- The Windows publish (win-x64) is a **trimmed** single file (`TrimMode=partial`, about 35 MB; the trim warnings of our own
  assemblies are expected: they stay whole). `ThixInstall.exe --self-test <report>` checks the published program (JSON,
  bundle ticket, token store, installed apps, COM, every window) in a temporary data folder; CI runs it after every
  Windows publish. **A ticket appended to the program does not disturb the single-file host** (verified: the self test of
  a copy with a ticket passes).
- `scripts/package-macos.sh` builds `ThixInstall.app` (Info.plist with `LSUIElement`, icns, ad-hoc signature), the update zip and the dmg.
- **Texts: German and English.** Every text a person reads in the desktop program is a pair, German first: `T("Installieren", "Install")` /
  `F("{0} Apps", "{0} apps", n)` in `src/ThixInstall` (global static using of `MatDesktop.MatLanguage`), the same in `src/ThixInstall.Core`
  (`CoreLanguage`), `{mat:T Einstellungen, Settings}` in AXAML. `App.ApplyLanguage` (in `App.Initialize`, from `AppSettings.Language`;
  `App.LanguageForTests` first) sets the cultures of the process; `Program.Main` starts with `MatRestart.WaitForPrevious`; the row
  `Controls/LanguageRow` (MatDesktop's MatLanguageRow in ThixInstall's look) in Einstellungen › Allgemein saves the choice and offers "Jetzt neu starten".
  **The service speaks the app's language:** every pipe request carries it (`AgentRequest.Language`, an older app sends none), `AgentPipeServer`
  calls `CoreLanguage.UseForRequest`, so the messages of that request go back in it, and what the service says later on its own (a job, the cloud
  loop) follows the language the app sent last. Data stays as it is: the catalog of the cloud (names, descriptions, categories of apps and scripts),
  job output, log lines and problem reports, the self test's report, texts sent to the cloud, the server's own messages (`ApiError`), the output
  of winget/choco/brew. Never change the German text of a pair without the tests (they read German: `GermanTexts` pins the words and de-DE formats;
  `THIXINSTALL_TEST_SYSTEM_CULTURE=en-US` plays an English CI runner – run the tests once with it before a push); `LanguageTests` opens every page,
  tab and dialog in English, not connected and connected, and fails for a German word. The self test runs in German.

## Map

```
src/ThixInstall.Shared   the contract: ApiContract (routes, limits, JSON; the header X-ThixInstall-Features: "thix-apps" – without it
                         the cloud leaves our own apps out, an older ThixInstall cannot read InstallMethod.ThixApp; "thix-msi" –
                         without it only those that come as an .msi: `CatalogService.ForDevice`), DTOs (catalog, plans, bundles, devices, actions),
                         BundleTicket (the trailer of a bundle program / .thixinstall file), AppVersion (version compare),
                         IconStyle (FitOf(key, publisher): how an icon stands on its tile – THE one list, for the start page and the desktop app;
                         everything of the publisher "Matthias Schmoldt" is a tile of its own and fills it, also an app this build does not know),
                         InstallerOptions.cs (SETUP-08 of MatDesign, one contract for every Thix app: InstallerConfig = installer.json
                         / the "installer" block of an update manifest, InstallChoices, ThixAppSetup = THE command line ThixInstall
                         passes to a Thix app: Windows "--quiet <options> [--start]" or "--update"; macOS, and Windows after an .msi, "--configure <options>")
src/ThixInstall.Core     (no UI)
  Models/                AppSettings (per user: look, window), AgentSettings (+ CloudConnection), JobRecord, AgentStatus,
                         CatalogApp/CatalogSnapshot (Categories, ByCategory: our own apps first, in the cloud's order), JobRequest, ConnectRequest, AgentSettingsChange, AgentCaller, BusinessException,
                         SetupAction/SetupRequest (the setup part of a command line), BundleRun (the steps of a bundle and the open ones)
  Business/              static classes: AgentHost (the agent: start/stop, timers, every request of the app with its permission
                         checks), JobService (queue, one job at a time, history jobs.json, user-context scripts and Store apps for the app: RunClaimedAsync),
                         CloudService (enroll/leave, the loop: facts, catalog, inventory, actions long poll), CatalogService
                         (catalog.json, snapshot with installed state), InventoryService (installed apps, matching to the
                         catalog), BundleService (ticket, plan, run, retry, install + enroll ThixInstall; the state of a run is
                         Models/BundleRun: RunAsync works off its open steps, Retry puts a failed one behind them, ThixInstall itself stays last), InstallService (Windows:
                         Program Files, service "ThixInstall Agent", HKLM uninstall entry), UpdateService (OTA from GitHub),
                         AutostartService (HKLM/HKCU Run, LaunchAgent), AccessPolicy (policies), MacAppBundle, SettingsService,
                         RunningApps (an app with `LeaveAloneWhileRunning` – ThixShred, ThixRescue, MatTalk work for hours – is never updated while it runs: its setup
                         would kill it. Every install and update job asks before the download and again before the setup; update all and automatic updates leave it
                         out; the flag comes from the cloud, null = unknown = careful with every ThixApp),
                         InstallerOptions (ThixInstall's own setup, SETUP-08: installer.json – embedded, and as "installer" in the
                         update manifest – offers desktop shortcut, autostart, automatic updates, no file types; Parse of
                         --quiet|--install / --update / --configure / --uninstall with --desktop-shortcut=yes|no --autostart=yes|no
                         --automatic-updates=yes|no --file-types=none|default [--start] and the older --no-autostart/--desktop/
                         --no-auto-update; a wrong value = exit code 2, nothing done; Current/Apply)
  Installers/            InstallRoutes (cache and package managers in the order of the plan, each the fallback of the other; a download the cloud
                         refuses or that has a wrong checksum is a failed way like any other, the next one follows),
                         WindowsInstaller (cached download → MSI/EXE/MSIX, winget/choco (installs Chocolatey when missing)/msstore; silent uninstall), MacInstaller
                         (DMG/ZIP → /Applications, PKG via installer, else brew), ScriptRunner, Downloads, JobContext/JobOutcome,
                         ThixAppInstall (a Thix app: Windows runs its setup with ThixAppSetup's arguments, or for an .msi – ThixShot, MatTalk – msiexec and then the
                         installed %LocalAppData%/Programs/<App>/<App>.exe --configure; macOS copies the bundle and
                         runs <App>.app/Contents/MacOS/<App> --configure; exit code 2 = options refused; on Windows these jobs run as
                         the user like Store apps – Thix apps install per user)
  Agent/                 AgentClient (the app's way to the agent: in-process or named pipe "ThixInstall.Agent"), AgentProtocol,
                         AgentPipeServer (the service side; the caller's name and elevation; the language of the request), AgentWindowsService (--service)
  Infrastructure/        CloudClient (HTTP of the contract, downloads with SHA-256), JsonFile, SettingsStore, TokenStore
                         (DPAPI user/machine, Keychain), AppPaths (user data vs agent data), AppInfo, Log, ProblemReports,
                         CoreLanguage (T/F of the core; UseForRequest: the language of a request of the app to the service)
  Platform/              ProcessRunner (output tail, timeout, kill tree; finished when the program itself ends: a setup that starts its app hands it the output,
                         so waiting for the end of the output would wait for the app), Elevation (runas, root), InstalledApps (registry,
                         Store packages by family (the user's packages, asked from Windows; of AppxAllUserStore only the provisioned ones: its lists per user miss most), /Applications, brew), PackageManagers (winget also for LocalSystem, choco, brew), MachineInfo
                         (hardware id, OS version), WindowActivation, Windows/ShellLink (generated COM), Windows/MachineFolder (ACL)
src/ThixInstall          (Avalonia app)
  Program / App          start modes: --service, --agent-console, --self-test, the setup commands of SETUP-05/08 (Windows
                         --quiet|--install / --update / --configure / --uninstall, elevated; a refused option ends with exit code 2;
                         macOS --configure), bundle (ticket → BundleWindow; Windows elevated once), setup assistant, the app
  AgentMonitor           polls the agent status (1.5 s visible / 10 s hidden), raises Status/Jobs/Catalog changes, runs user
                         scripts for the service, restarts the app when the service was updated ("--tray"; with the window open,
                         or the update asked for in Einstellungen › Updates, the marker "show-window-after-update" of UpdateService
                         in the app's update folder brings the window back once - also after the macOS bundle replacement)
  MainWindow             header (search of the page, refresh, caption buttons), sidebar (Katalog, Updates, Skripte, Aufträge
                         with counts, Einstellungen; running job card, cloud state, version = about), Ctrl/Cmd+1..4 , B F R
  Pages/                 CatalogPage (a wall of apps: icon, name, one word of state – Theme "WallTile": a toggle button, chosen = ring, tint, tick –
                         with the categories side by side, or a list; toolbar: category, filter, sort, view; actions below; arrows move on the wall),
                         UpdatesPage, ScriptsPage, JobsPage (list + detail with output, cancel, retry), SettingsPage (tabs
                         Allgemein | Cloud | Updates | Erweitert), AboutPage
  Bundle/                BundleWindow (the runner: a flat window with its own title bar and a plain list, look "Liste"; Refresh() draws everything from the steps and keeps
                         the running row in sight; a small bundle gets a small window), BundleStepViewModel (a row: failed first, running, waiting, finished; the
                         running one is a teal bar that fills only with a download, whose size is known – never invent a number – and is full and breathes
                         while an installer works); "Protokoll öffnen" opens today's log, where BundleService
                         writes the end of every step (a failed one with exit code and the installer's output, never a script's)
  Setup/                 SetupWindow (Windows install / update / uninstall assistant; the questions and defaults from installer.json;
                         runs the work elevated with the options of SETUP-08, tails its log)
  Controls/              ONE code base per control: AppIcon (picture on a white stage, coloured letter, or the sign of a script; IconStyle says whether it
                         fills the stage, so always bind Key and Publisher; IsPlain: without the line around it, for lists; PackageIcons.TileOf cuts the empty margin of a tile off), StatusChip, Toolbar, ActionBar,
                         FormField, SettingRow, InfoBar, IconView, IconLabel
  ViewModels/            AppTileViewModel, ScriptRowViewModel, JobRowViewModel (ObservableObject)
  Tray/                  TrayIcon (open, running job, updates, update all, catalog, refresh, settings, update, quit), NotificationToast
src/ThixInstall.Cloud    the server – map, pages, API, data model: docs/CLOUD.md
tests/ThixInstall.Tests  desktop tests (see above); tests/ThixInstall.Cloud.Tests, tests/e2e: the cloud
```

## Conventions

- **Microsoft C# coding conventions**, file-scoped namespaces, `_camelCase` fields, human-readable names, early returns.
- **Business layer = static classes.** The UI never touches stores, files, registry, processes or HTTP: it talks to the
  agent through `AgentClient` only (also when the agent runs in the same process). Validation **and permission checks**
  (AccessPolicy, the caller of the pipe: user name, elevated administrator) live in the business layer. Errors are
  `BusinessException(message, field)`; the UI shows them at the `FormField` with that `Field`.
- **Where data lives:** the app's settings per user (`%LocalAppData%\ThixInstall`, `~/Library/Application Support/ThixInstall`);
  the agent's data (cloud connection, catalog, jobs, downloads) in `%ProgramData%\ThixInstall` for the service (SYSTEM and
  administrators only: the token is DPAPI machine scope) or in `<user data>/agent` everywhere else.
- **The installed program must never carry a bundle ticket** (`InstallService.CopyProgram` strips it).
- **Relational rules** (Postgres): PascalCase tables/columns, key `Id` (64 bit), `CreateDate`, `CreateUserId`, `UpdateDate`,
  `UpdateUserId`, `UpdateState` (0 deleted, 1 created, 2 updated) for soft deletes, a `Token` uuid where a key is a secret.
- **UI rules:** toolbar above lists (search in the header, filter, sort, view), actions below, left-aligned, positive to
  negative, delete/uninstall with a gap; buttons in one row; icons where they help; tabs for areas of one item; hide what
  does not apply; cards keep their distance; the about page opens from the version bottom left. Colours only from
  `Themes/Theme.axaml` via `DynamicResource` (light and dark; accent teal #0F7B6C). Icon-only buttons get
  `AutomationProperties.Name`. Several instances of a control on one page must work (no static state in controls).
- **Cloud look:** the web pages use MatUi 0.13.0 (`wwwroot/matui`, copied). The look is `airy` (`data-look` on `<html>` in every layout, MatDesign rule COLOR-12), made flat in `css/app.css` (the owner's
  choice, December 2026: no 3D): white page, lines instead of shadows, no glow. The start page is "Die Liste" (`css/start.css`): names in columns, a bar at the bottom.
- **Avalonia:** ControlThemes cannot contain descendant selectors – put those styles on the page (`UserControl.Styles`).
- **Platforms:** one code base; differences behind `OperatingSystem.IsWindows()/IsMacOS()` or Windows/macOS-only types.
  macOS cannot be checked from the Windows machine: CI builds and tests it, the owner tries it on a Mac (casks from the
  cache, .pkg prompt, brew, Keychain, LaunchAgent, the .thixinstall file beside the app).
- Never log passwords, tokens or script contents. Edit text files with the editor tools or `[IO.File]` with UTF-8: Windows
  PowerShell 5.1 `Get-Content`/`Set-Content` double-encode umlauts.

## Versioning, branches, CI

- `Directory.Build.props` holds major/minor. CI sets `Channel`, `BuildNumber` (GitHub run number of the workflow),
  `BuildDate`: release `0.1.42-20261115` (main), nightly `nightly-43-20261115` (dev), local `local-20261115` (everything else).
- Branches: `main` = release, `dev` = nightly. **Commits are authored by Matthias Schmoldt only – no co-author trailers, no
  other names, no "generated with" lines.**
- `.github/workflows/desktop.yml`: Windows (test, publish win-x64 single file, self test = `ThixInstallSetup.exe`), macOS
  (test, publish osx-arm64 + osx-x64, `package-macos.sh` → dmg/zip), publish (manifest `thixinstall-update.json`, rolling
  releases `release-channel` / `nightly-channel`, versioned release `v<version>` on main). The cloud hands these packages
  out in bundles (it reads the manifest of its own channel).
- `.github/workflows/real-msi.yml` (by hand, "Real installations"): really installs every app of the live start page in whole packages on throwaway Windows
  machines (`tests/e2e/real-package.ps1`; `program=source` with the program of the branch), each package a second time (everything must be found
  installed); with `msi=true` also ThixShot (with an update from an older release), MatTalk and the MSIX app Notion one by one. Run it after a change to installing
- `.github/workflows/cloud.yml`: tests (with a Postgres service) and the multi-arch image `ghcr.io/real-ttx/thixinstall`
  (`:latest`/`:release`/`:<version>` from main, `:nightly`/`:<version>` from dev). Compose files: `docker-compose.yml`
  (release), `docker-compose.dev.yml` (nightly + pgAdmin), `docker-compose.local.yml` (build + pgAdmin + Postgres on 4957),
  no variables, one stack each, names without repetition (services `web`, `db`, volumes `web-data`, `db-data`).

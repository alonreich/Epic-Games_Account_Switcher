# Epic Games Account Switcher: architectural guide and project structure

> Mandatory onboarding file for humans and AI agents and the single entry to the documentation. Read fully before changing anything.
> Paths are written from the repository root.
>
> **PRIVATE DATA RULE (above everything else):** private/sensitive/personal data is NEVER in this project folder. It lives ONLY in the vault
> OUTSIDE it: `..\Projects_Sensitive_Data\Epic-Games_Account_Switcher\` (next to this repository) (`EGAS_SENSITIVE_DIR` overrides). Before EVERY commit
> and push: run `..\Sanitization\Compiled\ai-sanitize.exe scan` on THIS project folder (never the vault) and
> `developer_tools\Guard-PrivateData.ps1` (the git hooks run it too), read every finding: real leak = fix, clear false positive = explain,
> not sure = ask the user. Never bypass (--no-verify). Full rule: top of CLAUDE.md / AGENTS.md / GEMINI.md and docs\SENSITIVE_DATA.md.
>
> **STEP 0 (AI agents, before ANY work):** read the private agent notes `..\Projects_Sensitive_Data\Epic-Games_Account_Switcher\AGENT_NOTES.md`
> (vault outside the repo; `EGAS_SENSITIVE_DIR` overrides; docs\SENSITIVE_DATA.md). Never copy their content into the repo. Can't read it? Stop and ask the user.

## 1) PROJECT OVERVIEW
Epic Games Account Switcher is a Windows (.NET 10, C# 14, WPF, x64) session manager for the Epic Games Launcher.
The app ships self-contained + ReadyToRun (no .NET install needed). NativeAOT/trimming are NOT possible (WPF does not support them).
The installer bootstrapper (SingleFilePacker) deliberately stays on .NET Framework 4.8, which every Windows 10/11 has.
Runtime prerequisites: Microsoft Edge WebView2 Runtime (only for the old launcher's sign-in window opened from ADD ACCOUNT). Build: .NET 10 SDK.
It switches accounts without login prompts by atomically swapping session tokens, embedded-browser sign-in data (cookies/storage; disposable cache excluded) and registry identifiers.
Distribution: one signed single-file installer EXE published on GitHub Releases; the app updates itself from there.

### 1.1) Two Epic Games Launcher generations (read before touching switching or detection)
Epic replaced its launcher in December 2026 (studied 2026-12-09 on version 0.131.0). The app supports both; `EpicLauncherV2.IsInstalled` decides.
| | Old launcher (Unreal-based) | New launcher (0.131+, internally "eglv2", a Tauri/WebView2 app) |
| :--- | :--- | :--- |
| Program | `Program Files (x86)\Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe`, uninstall key `EpicGamesLauncher` | `%LOCALAPPDATA%\Epic Games\Launcher\EpicGamesLauncher.exe` (per user), HKCU uninstall key = GUID named "Epic Games Launcher". Same process name. Old command-line switches are not passed to it. |
| Sign-in | `%LOCALAPPDATA%\EpicGamesLauncher\Saved` (`[RememberMe] Data` in GameUserSettings.ini, `Data\OC_<id>.dat`, PersistentAuth files) + registry identifiers | `%LOCALAPPDATA%\com.epicgames.eglv2\auth\` (`auth.json`: the account's e-mail/display name, NO account id; `access-token-prod.dpapi`), the refresh token in ONE Windows Credential Manager entry (usual case; only when Credential Manager refuses it, it is sealed in `auth.json` instead) and the WebView2 profile `EBWebView\`. A saved copy notes in `owner.json` where the token was; a Credential Manager token travels with `Account.Credentials`. Everything else in that folder (installed games, settings, caches keyed by account id) is shared and never swapped. |
| Token binding | — | DPoP key in a per-user Windows key container shared by all accounts, so a saved `auth\` works again when it is put back. |
| Who is signed in | registry `Identifiers\AccountId` (written by the switcher too) + log `Saved\Logs\EpicGamesLauncher.log` (short id `abc...xyz`, `[EOS SDK: LoggedIn]`) | log per run `com.epicgames.eglv2\logs\EpicGamesLauncher_<UTC start>.log`: FULL id in `account_id=` of `category=Auth.Restore.Succeeded / Auth.SignInTokensReceived / Auth.Authenticated / EosClient.AuthListener.LoggedInReceived`; nobody: `Auth.Restore.NoToken`, `Auth.SignedOut`, ... |
| Sign-in from outside | `-exchangecode=` (sign-in window) | none: accounts sign in inside the launcher (system browser) |
| Old saved sign-ins | — | imported only by its one-time first-run migration ("v1 carry-over", `v1Migrated` in `settings\app-settings.json`). Accounts saved before it need ONE sign-in in the new launcher (`AccountService.NeedsNewLauncherSignIn`). |
When Epic changes the launcher again: check the folders above, the log categories in `LauncherLog`, and `auth.json`'s layout in `EpicLauncherV2.ParseAuth`; `NewLauncherTests` pins today's formats.

### 1.2 Sign-in recovery (new launcher)

1. A healthy switch never touches the browser. A sign-in is needed only when this run's log has `Auth.Restore.NoToken`, `CredentialRejected` or `AccountRejected`, then `Auth.SignInSurfaceShown`, and no signed-in event. Slow, offline or locked is not enough.
2. The launcher opens its sign-in in the user's default browser and logs a one-time callback port (`Auth.Sisu.AwaitingCallback`). Only a page at `https://www.epicgames.com/id/login` that carries this port belongs to the attempt. Two matches, another host, a frame or another port: nothing is filled.
3. The address is checked again right before every fill and press. Each step is sent once per attempt. The 2FA code is always the user's own: never ask for it, read it or store it.
4. Success is `Auth.SignInTokensReceived` with the same full account id, a live session and its Credential Manager entry. A closed page proves nothing. Then the session is saved, the launcher restarted and checked.
5. Other browsers, or a page that cannot be recognised: the user fills it in, the rest works the same. Chrome shows its page to the app only after its window was visible once.
6. Tests: `SignInRecoveryTests` (rules, time is simulated), `ProfileSaveTests` (interrupted saves), `BrowserSignInFixtureTests` (real Chrome or Edge in a throwaway profile against local pages; category Smoke).

## 2) PROJECT STATUS (version: see Directory.Build.props)
- Versioning: SemVer, single source of truth = Directory.Build.props (VersionPrefix). Legacy calendar versions (2026.x) compare as older.
- Release pipeline: build.cmd (preflight, tests, signing, payload hash, SHA-256, notes promotion, GitHub release). Details: docs\RELEASING.md section 3.
- Installer: two-phase, staged swap + rollback (details: docs\RELEASING.md section 5; rules: section 4 items 5-7).
- Updates: in-app GitHub Releases updater (daily quiet check, Update/Later/Skip banner, SHA-256 + pinned signature verification).
- Experimental: "launcher frame" mode (opt-in) wraps the window around the Epic Games Launcher.
- Known limits: self-signed certificate does not remove SmartScreen/"Unknown publisher" for other users (see ssl-certificate\README.md).
  No delta updates (the installer is large because the .NET runtime and the game add-on's OCR engine are included; a verified download is reused instead of downloaded again).

## 3) AI AGENT MINIMAP (NAVIGATION & PURPOSE)
| Path | Purpose / Role |
| :--- | :--- |
| `.\AGENTS.md`, `.\CLAUDE.md`, `.\GEMINI.md` | Auto-loaded agent instructions (identical): the private-data rule and the checks before every commit/push first, then the vault's `AGENT_NOTES.md`, then this guide. |
| `.\docs\index.md` | This guide: the single entry. Goals, rules and navigation (this section lists every doc). Keep it current (rule 6.4). |
| `.\project_structure.txt` | Pointer to this guide, for tools and habits that open the old file name. |
| `.\Epic-Games_Account_Switcher.sln` | Solution: Client, Globals, Tests, GameSync (add-on). SingleFilePacker is built on its own by build.cmd. |
| `.\README.md` | User docs: download, install, verify, update. |
| `.\docs\changes.md` | INTERNAL technical change log. Every change adds an [Unreleased] entry + plain-English "Public:" line. |
| `.\docs\CHANGELOG.md` | PUBLIC "What's new" history (generated at release, never truncated). |
| `.\docs\RELEASING.md` | Versioning, build, signing, release and update pipeline in detail. |
| `.\docs\SENSITIVE_DATA.md` | **Private vault** (`..\Projects_Sensitive_Data\Epic-Games_Account_Switcher` or `EGAS_SENSITIVE_DIR`): certificates, private-key backup, repository owner. Who reads it, what happens without it. Read before touching signing, release or accounts. |
| `.\docs\GAME_SYNC.md`, `.\docs\GAME_SYNC_FLOW.md` | Game settings add-on: rules, models, screen map, limits (GAME_SYNC); end-to-end call flow, data files and dependency map for agents (GAME_SYNC_FLOW). |
| `.\Directory.Build.props` | SINGLE version source (VersionPrefix) + signing thumbprint pin + repository owner from the private vault (`AssemblyMetadata("RepositoryOwner")`, see docs\SENSITIVE_DATA.md) for all projects. |
| `.\dev.cmd`, `.\dev_build.cmd`, `.\build.cmd` | Run, local build, release. What each does: docs\RELEASING.md section 2. |
| `.\build\` | `Bootstrap.ps1` + the `RepoBuild` build tool (before changing it, read the private agent notes in the vault); `app.json` = this repo's build/test/sign/release config. |
| `.\developer_tools\Release-Notes.ps1` | Validates/promotes docs\changes.md -> docs\CHANGELOG.md + GitHub release body. Enforces jargon-free Public lines and history growth. |
| `.\developer_tools\Copy-PublicCertificate.ps1` | Build step (build\app.json): copies the public .cer from the private vault into compiled\ for the release assets (error in release mode when missing). |
| `.\developer_tools\Extract-Strings.ps1` | Regenerates `Globals\Strings.resx` from all `L.T("...")` / `{local:T '...'}` texts. `-Check` only verifies it is current. Run after adding or changing UI text. |
| `.\developer_tools\Run-Checks.ps1` | The safety net: Strings.resx check + build + all tests. `-Fast` skips the app smoke test. Run by the git hooks. |
| `.\developer_tools\Run-Tests.ps1` | Runs the tests one test file at a time: `logs\<TestFile>.log` (latest run only, overwritten) + `logs\<TestFile>\` (TRX, emptied first). `-Fast` skips Smoke, `-File A,B` picks files. `logs\` is git-ignored. |
| `.\developer_tools\Install-GitHooks.ps1` | Run once per clone: `git config core.hooksPath .githooks`. |
| `.\developer_tools\Guard-PrivateData.ps1` | **Private-data guard** (mandatory before every commit/push, run by the hooks): finds the real account names, nicknames, e-mails and ids of THIS PC (read at run time from the saved accounts, Fortnite's account folders, the vault's `repository-owner.txt` / `private-terms.txt`, the Windows user and PC name; never stored, masked in the output) plus unknown e-mails and `C:\Users\<name>` paths, in files, file names, commit messages, identities and history; then runs the sanitizer on the project folder (never the vault). `-Mode Staged / CommitMsg / Push / All`. Exit 0 clean, 1 blocked, 2 error. docs\SENSITIVE_DATA.md "Checking". |
| `.\developer_tools\private-data-allow.txt` | Public placeholders the guard never reports (`email:`, `domain:`, `userpath:`). Never real values: those go into the vault's `private-data-allow.txt`. |
| `.\.githooks\pre-commit`, `commit-msg`, `pre-push` | All run `Guard-PrivateData.ps1` first (staged files / commit message / pushed commits and trees) and stop on any finding. Then pre-commit: `Run-Checks.ps1 -Fast` (only when code/markup/project/resource files are staged); pre-push: full `Run-Checks.ps1`. |
| `.\developer_tools\*.py` | Maintenance helpers (code extraction / comment removal). |
| `.\ssl-certificate\` | Free self-signed code signing: Create-CodeSigningCert.ps1 (one-time), Sign-File.ps1 (legacy, manual use only: builds sign through `build\RepoBuild` from the Windows certificate store), README.md (setup and limits), thumbprint.txt (COMMITTED on purpose, a hash: every build embeds the update pin). Optional `trusted-thumbprints.txt` = extra trusted signers (one per line, e.g. SignPath). The .cer and the private-key backup live in the private vault, never here (docs\SENSITIVE_DATA.md). |
| `.\.github\workflows\build.yml` | CI (GitHub Actions, free): private-data guard (generic part: unknown e-mails and user folders) + Strings.resx check + tests (the desktop smoke test skips itself) + unsigned installer artifact on push/PR to main; SignPath signing step runs once its secret/variables exist. Releases still come from build.cmd on the release PC. |
| `.\LICENSE` | MIT (needed for free open-source signing). Epic's outfit artwork in `Skin_Icons\` is excluded. |
| `Epic-Games_Account_Switcher-Client\` | **WPF UI Layer** (assembly `Epic-Games_Account_Switcher.exe`). |
| `  - App.xaml.cs` | App lifecycle, single-instance mutex, named events `Local\EpicGamesAccountSwitcher.ShutdownRequest` (graceful exit) and `.ShowRequest` (second launch shows the window), INSTALLER (user phase + elevated machine phase) and UNINSTALLER. |
| `  - MainViewModel.cs` | UI brain: accounts, commands, monitoring, zoom. `partial`: |
| `  - MainViewModel.Updates.cs` | Update banner/commands (check, Update now, Later, Skip, What's new). |
| `  - MainViewModel.SignInRecovery.cs` | Sign-in recovery on the card: status, Cancel, Edit password, saving the result. |
| `  - BrowserSignInSurface.cs` | Windows UI Automation for the recovery: presses the launcher's Sign in button, finds and fills Epic's page in Chrome or Edge. |
| `  - MainViewModel.LauncherFrame.cs` | Experimental launcher-frame setting + left/right card lists. |
| `  - LauncherFrameController.cs` | Wraps the main window around the Epic launcher: WinEvent hooks (timer fallback), one-call SetWindowPos placement, frame drag/resize moves the launcher, fade/slide transitions (off when Windows animations are off). |
| `  - MainWindow.xaml(.cs)` | Dashboard: card grid (+ ⋯ card menu, arrow-key navigation), frame layout, update/unsaved banners, Settings popup from the title-bar gear (general, launcher, avatars, updates, data incl. VIEW LOGS, exit; scrolls at high zoom), F2 edit / Delete on the focused card, legacy sign-in hints, undoable save-suggestion dismissal, an after-switch action for the standalone dashboard, verified backup before restore, frame update menu, tray, zoom (capped to what fits the window), maximize inside the work area, off-screen recovery. |
| `  - CaptureAccountWindow.xaml(.cs)` | Wizard for adding/editing profiles. |
| `  - ImageCropWindow.xaml(.cs)` | Upload + crop an own photo (round mask, live previews, EXIF rotation) -> 512x512 JPEG in `Skin_Icons\Custom`. `PickCropAndSave` is used by the avatar picker and Settings. |
| `  - EmbeddedLoginWindow.xaml(.cs)` | Old launcher only: WebView2 direct Epic login (exchange code capture). With the new launcher ADD ACCOUNT uses `MainViewModel.StartLauncherSignInAsync` (sign-in inside the launcher). |
| `  - PasswordPromptWindow.xaml(.cs)` | Backup password prompt. |
| `  - ProgressWindow.xaml(.cs)` | Setup/uninstall progress UI. |
| `  - SkinPickerWindow.xaml(.cs)` | Avatar picker: shipped avatars + uploaded photos, ADD PHOTO, remove an unused uploaded photo (right-click/Delete). |
| `  - CustomMessageBox.xaml(.cs)` | Mandated UI for all user notifications (Primary/Secondary/Cancel); text is selectable, Ctrl+C copies it; Error boxes add VIEW LOGS (`Globals.ShowLogFileInExplorer`: Explorer with the log file selected). Raw exception text stays in the log, never in a box. Also `DialogWindowHelper` (FitToScreen, DragMove, dialog/popup zoom). |
| `  - UiHelpers.cs` | `TExtension` (`{local:T '...'}` localized XAML text), `ThemeManager` (Windows contrast themes), `ClipboardHelper` (password copy that skips clipboard history and clears itself). |
| `Epic-Games_Account_Switcher-Globals\` | **Core Logic Layer**. |
| `  - AccountService.cs` | Critical engine (partial class). This file: account list, avatar paths, shared paths/helpers, `PruneSavedProfileCaches`. `SessionOperationLock` serializes session work. |
| `  - AccountService.Session.cs` | Session/token validation (old launcher files, new launcher `EGLv2_Data` copies, `ValidateLiveSession`), launcher INI values, current-account detection (`GetCurrentAccountId`: new launcher first). |
| `  - AccountService.Switch.cs` | Epic process control, safe moves/copies, session capture, `SwitchToAccount` with rollback (also swaps the new launcher's `auth` + `EBWebView`), new-launcher sign-in flows (`SignInAnotherAccountInLauncherAsync`, `WaitForLauncherSignInAsync`). |
| `  - AccountService.SignInRecovery.cs` | Saves a renewed sign-in (`SaveRenewedSignInAsync`) and the all-or-nothing profile save (`CommitProfileAsync`, undone at the next start by `UndoUnfinishedProfileSave`). |
| `  - SignInRecovery.cs`, `SignInAttempt.cs` | Follows one sign-in from the click to its proof; one current attempt, each credential step and the save at most once (section 1.2). |
| `  - LauncherSignInEvidence.cs`, `EpicSignInPage.cs` | Pure rules: what this launcher run's log proves, and which browser address may receive the saved sign-in. |
| `  - EpicLauncherV2.cs` | The new Epic Games Launcher (section 1.1): paths, program lookup, `auth.json` reading (never the sealed tokens), saved-copy owner file, the switcher's session record and the pure rule `ResolveSessionOwner` (whose sign-in the auth folder holds). |
| `  - AccountService.Registry.cs` | Registry identity capture, switch and rollback. |
| `  - AccountService.Backup.cs` | One-pass streaming encrypted backups (EGASBKP2), restore via staging-folder rename, `VerifyBackupFile`. |
| `  - CacheFilter.cs` | Recognises disposable Chromium cache in Epic's embedded browsers (incl. the new launcher's `EBWebView`); profiles and backups never carry it. |
| `  - SkinLibrary.cs` | Avatar collection: shipped (`<install>\Skin_Icons`) + uploaded (`<user data>\Skin_Icons\Custom`), legacy per-account copy mapping. |
| `  - AppVersion.cs` | Version read-back + SemVer/legacy comparison. |
| `  - UpdateService.cs` | GitHub Releases check, download, SHA-256 + Authenticode/thumbprint verification, installer launch (`--installing --update`). |
| `  - AppSettings.cs` | `appsettings.json` singleton (incl. update + experimental settings, `KeepLauncherWindowPlacement`, `WindowMaximized`). |
| `  - LauncherLog.cs` | Reads who the RUNNING launcher signed in from its own log: new launcher (full `account_id=` in `Auth.*` events of the newest per-run log, read incrementally) and old launcher (`EpicAccountId=abc...xyz`, `[EOS SDK: LoggedIn]`). Identity proof the switcher did not write itself. |
| `  - IdentityRules.cs` | Detected name/email are trusted only when no other saved account owns them, and never replace what the user typed. |
| `  - ExternalAutomation.cs` | Cross-process "automation running" signal (named mutex). While the game add-on refreshes accounts, the switcher treats launcher restarts as planned and starts no switch of its own. |
| `  - LauncherFrameLifecycle.cs` | Frame mode's single rule table (wrap, minimize, hide, hold for a planned restart, exit when the user closed Epic). Applied by `Client\LauncherFrameController.cs`. |
| `  - StartupRegistration.cs` | "Start with Windows": HKCU Run value `"<exe>" --tray`. |
| `  - LauncherWindowPlacement.cs` | Keeps attached windows adjacent when either receives focus. Reads the launcher's real window rectangle before a switch stops it and rewrites the `MainLauncherWindow` setting with it. |
| `  - L.cs`, `Strings.resx` | Localization: `L.T("English text", args)`; the English text is the resource key. `Strings.resx` is GENERATED (Extract-Strings.ps1); a translation is `Strings.<culture>.resx`. |
| `  - Globals.cs` | I/O helpers, logging (`ShowLogFileInExplorer`), install paths (`InstallDirectory`), shortcut creation, shell-folder probing. |
| `  - AccountModel.cs`, `CredentialService.cs`, `Registry.cs`, `Windows.cs` | Account model + DPAPI, Credential Manager, registry helpers, Win32 interop. |
| `Epic-Games_Account_Switcher-GameSync\` | **Game settings compare add-on (#10)**: separate WPF exe. Compares every saved account's Fortnite settings and, after the user approves, changes them in the game's menus (local OCR + clicks only through GameInput.cs, rule 17). Every build and the installer put it in `AddOns\GameSync` next to the app (self-contained). Start at docs\GAME_SYNC.md. **Recurring maintenance:** when the user reports that Fortnite's menus changed (new season / chapter / version), follow its runbook "When Fortnite's menus change". |
| `SingleFilePacker\` | Installer bootstrapper (asInvoker): payload SHA-256 check, extraction (user %TEMP% or admin-only Program Files folder when elevated), waits for setup, cleans up. |
| `Epic-Games_Account_Switcher-Tests\` | MSTest, run by build.cmd and the git hooks. Core logic tests (backup and restore safety, paths, cache filter, versions, localization, launcher log and identity, frame lifecycle). `UiContractTests`: XAML handlers/commands exist, removed buttons stay removed. `StringCoverageTests`: every UI text is in Strings.resx. `AppSmokeTests` (category Smoke): starts the built app with temp data and checks it via UI Automation. `PrivateDataGuardTests`: the guard finds private values, and the hooks, CI and agent files keep calling it. `QaRegressionTests` / `QaAuditTests`: guards for past QA findings; `[KnownDefect("QA #n")]` marks a confirmed defect not fixed yet (reports Skipped with the real failure, FAILS once it unexpectedly passes). Game add-on tests: docs\GAME_SYNC.md "Tests". |
| `Skin_Icons\`, `Application_Icons\` | Shipped avatars (copied to `<install>\Skin_Icons`; 29 incl. 20 popular Fortnite outfits, 512x512 JPEG) and app icons. |
| `Payload\`, `compiled\` | Build outputs (git-ignored). |

## 4) CORE ARCHITECTURAL PRINCIPLES
1. **Atomicity & Rollback**: Session restoration uses `Directory.Move` on prepared temp structures. Program-file updates use staged folder + rename swap + rollback. Registry switching rolls back from snapshots.
2. **Zero-UI Mandate**: Any launcher login prompt is a logic failure. Validate tokens (JSON + binary auth) and OAuth expiry before restoring.
3. **Deterministic Lifecycle**: Epic processes are identified by install path and terminated with active polling before file I/O.
4. **Path Management**: Use consolidated properties (`LocalAppData`, `EpicSavedPath`, `Globals.InstallDirectory`). Shortcuts are created for all users by the elevated phase; old per-user shortcuts are removed in the user phase.
5. **Privilege Separation (installer)**: Elevated code runs ONLY from admin-only locations (Program Files). Never write scripts/executables to %TEMP% for elevated use. User data (backups, accounts, HKCU) is handled only in the non-elevated user phase and only after the machine phase succeeded.
6. **Never lose user data**: Never say a backup exists without `AccountService.VerifyBackupFile`. Never delete accounts without explicit user choice; uninstall keeps accounts by default.
7. **No surprise restarts**: The app never installs/restarts without explicit user confirmation. Setup asks the running app to exit gracefully (finishing any switch) before force-stopping it.
8. **Low-RAM & Safe Diagnostics**: Backups are written streaming (no temp copies); verify/restore decrypt in memory only up to 64 MB, larger files go to a delete-on-close temp file. Copy-on-read for locked Epic logs/INIs.
9. **Localizable text**: Every text a user can see goes through `L.T("English text", args)` (C#) or `{local:T 'English text'}` (XAML). The first argument is ONE string literal with `{0}` placeholders (never `"a" + x + "b"`). Log lines and setup detail lines stay English.
10. **Theme tokens only**: Colours come from the brush keys in `App.xaml` via `DynamicResource` (never literals), so `ThemeManager` can swap them for Windows contrast themes. Outlines of inputs use `InputBorder`.
11. **Launcher window placement**: With `KeepLauncherWindowPlacement` (default) a switch keeps the launcher's live `[WindowSettings] MainLauncherWindow` value, corrected with the real window rectangle read just before the launcher is stopped, instead of restoring the account's saved one.
12. **No browser cache in profiles or backups**: copies of Epic state go through `CacheFilter.IsDisposable`. Never drop sign-in data (Cookies, Local Storage, IndexedDB, Session Storage).
13. **Avatars are portable**: shipped avatars are referenced by file name; uploaded photos live in `<user data>\Skin_Icons\Custom` and are always included in backups. Never write avatars into the `EG` account folder.
14. **Identity needs independent proof**: the registry and auth files are written by the switcher itself; "who is signed in" comes from the running launcher's log (`AccountService.GetLiveIdentity`). New launcher: its `auth.json` names no account, so while it is closed the owner is the newer of its last log and the switcher's own record of what it put there (`EpicLauncherV2.ResolveSessionOwner`); a switch is confirmed as soon as the launcher's log reports the matching full id and the live session validates. The new launcher uses its own logging settings. Without confirmation, the dashboard becomes available after a ten-second verification window. A detected name/email owned by another saved account is never used (`IdentityRules`).
15. **Frame mode is one rule table**: the attached windows come forward and minimize together. A user close asks the attached launcher window to close normally. When Epic closes its window (including to its tray), the switcher moves to the notification area. Open it there or use Exit to quit. Installer shutdown and planned launcher restarts keep their separate lifecycles.
16. **Tests guard every change**: git hooks run `developer_tools\Run-Checks.ps1` before each commit (fast) and push (full). New logic goes into Globals as pure, unit-tested code; XAML handlers/commands are checked by `UiContractTests`.
17. **Game add-on input only through GameInput.cs**: reading and refreshing send no input. FIX IN GAME (user decision 2026-12-04) clicks and presses keys in Fortnite's settings menus only through `GameSync\GameInput.cs`, after reading the screen; never clicks store / refund / sign-out text, never answers the game's questions, never saves changes it did not mean to make. No memory access and no randomization, ever. Enforced by `GameSyncAddOnTests`. Details: docs\GAME_SYNC.md.
18. **Private data never reaches git**: see the PRIVATE DATA RULE at the top of this file and docs\SENSITIVE_DATA.md "Checking". Enforced by `PrivateDataGuardTests`.

## 5) DATA MODEL
- `%LOCALAPPDATA%\EpicAccountSwitcher\EG\accounts.json` and `EG\<Id>\`: launcher Saved items at the root (`Config`, `Data`, `WebCaches`, …, auth files) + `EOS_Data\`, `Roaming_Data\`, `ProgramData_Data\Manifests\`: profiles.
- `%LOCALAPPDATA%\EpicAccountSwitcher\Skin_Icons\Custom\`: photos the user uploaded (cropped 512x512 JPEG). Shipped avatars live in `<install>\Skin_Icons`.
- `%LOCALAPPDATA%\EpicAccountSwitcher\appsettings.json`: settings (incl. AutoCheckForUpdates, SkippedUpdateVersion, ExperimentalLauncherFrame, KeepLauncherWindowPlacement, WindowMaximized, ZoomFactor).
- `%LOCALAPPDATA%\EpicAccountSwitcher\Updates\<version>\`: verified update downloads (old ones cleaned at startup).
- `EG\<Id>\EGLv2_Data\`: the new launcher's `auth\` + `EBWebView\` (cache excluded) and `owner.json` (which account it belongs to). A profile without it was saved with the old launcher and needs one sign-in (section 1.1).
- `EG\<Id>\save.id`: number of the last finished save, the same as the account's `SavedSessionId` in accounts.json. Different while a `_rollback_` copy exists = the save was interrupted, and the copy is put back at the next start.
- `EG\_signin_hold\`: the previous new-launcher sign-in (and its Credential Manager entry, `credentials.sealed`, sealed for the Windows user) set aside while ADD ACCOUNT waits for a sign-in in the launcher; put back on cancel or at the next start (`RecoverInterruptedSignIn`).
- `%LOCALAPPDATA%\EpicAccountSwitcher\launcher-session.json`: which account the switcher last put into the new launcher's `auth\` folder (and whether it still waits for its one sign-in).
- `EG\accounts.json.unreadable_<time>`: safety copy made when accounts.json can't be parsed (never auto-deleted).
- `EG_rb\` (restore rollback), `EG_restore_<id>\` (staging): exist only during a restore; after an interruption `AccountService.RecoverInterruptedRestore` puts `EG_rb` back at the next start. `EG_interrupted_<time>\`: a half-restored folder kept aside then (never auto-deleted).
- Account ids are folder names under `EG` and must pass `AccountService.IsSafeAccountId` before any path use.
- `GameSync\`: the add-on's files (learned map `ingame-map.json`: never delete it; settings sets `settings-sets.json` (in every backup); kept copies `snapshots\`; ignored settings, last fix, run in progress, stop screenshots, unreadable copies): docs\GAME_SYNC_FLOW.md section 2.
- `%TEMP%\EpicSwitcherWebView2_<guid>\`: temporary sign-in browser profile (old launcher only); erased on close + startup sweep (older than 10 min).
- `%PROGRAMDATA%\Epic-Games_Account_Switcher\Epic-Games_Account_Switcher.log`: app log (folder overridable with `--log-dir`).
- `%ProgramFiles%\Epic-Games_Account_Switcher\`: install folder. HKLM `...\Uninstall\Epic-Games_Account_Switcher`: Windows uninstall entry.
- `Downloads\Epic_Setup_Backup_*.egbackup` / `Epic_Uninstall_Backup_*.egbackup`: automatic verified safety backups (newest 3 kept).
- `.egbackup`: password- or CurrentUser-protected streaming-encrypted archives with HMAC-SHA256; legacy ZIPs are restore-only.

## 6) AGENT WORKFLOW (MANDATORY FOR EVERY TASK)
1. Read this file, then the files you will touch. For release/installer work also read docs\RELEASING.md.
2. Test with `dev.cmd` (isolated data); verify with `developer_tools\Run-Checks.ps1` (`-Fast` for quick). Build an installer with `dev_build.cmd`.
3. In the SAME change, add an entry to docs\changes.md under `## [Unreleased]` (category + technical line + plain-English `Public:` line;
   rules at the top of that file). Never edit released sections or docs\CHANGELOG.md by hand.
4. Keep this file current: new/removed/renamed files go into section 3, new rules into section 4.
5. Never change the version by hand (build.cmd bumps the patch on release; see docs\RELEASING.md section 1). Never rename release assets (updater contract, see docs\RELEASING.md).
6. Never put secrets or personal data in this folder, not even git-ignored: keys, certificates (.pfx/.cer), passwords, real account ids, player names, e-mails, the GitHub owner. They live in the private vault (docs\SENSITIVE_DATA.md). Never commit Payload\ or compiled\. Do commit thumbprint.txt (a public hash). Checks before every commit and push: PRIVATE DATA RULE at the top.
7. All user-facing messages go through CustomMessageBox; never block the UI thread with network or disk work.
8. Borderless dialogs call DialogWindowHelper.FitToScreen + DragMove (CustomMessageBox.xaml.cs) so they can be moved, never exceed the screen and follow the zoom.
9. After adding or changing UI text run `developer_tools\Extract-Strings.ps1` and commit the regenerated `Strings.resx`.
10. Turn the hooks on once per clone (`developer_tools\Install-GitHooks.ps1`); never commit with failing checks (step 2; PRIVATE DATA RULE at the top).

## 7) COMMAND LINE (App.OnStartup)
- Windows startup: `--tray` (starts hidden in the notification area; written by "Start with Windows").
- Dev/test: `--dev`, `--user-data <dir>`, `--log-dir <dir>`, `--force-high-contrast` (shows the contrast-theme palette without changing Windows settings).
- Install: `--installing`, `--update`, `--preserve`, `--clean`, `--allow-downgrade`, `--upgrade-backup <file>`.
- Elevated: `--stage2`, `--bootstrapper <path>`, `--extract-dir <dir>`, `--keep-pid <pid>`.
- Uninstall: `--uninstall`, `--machine-only`.

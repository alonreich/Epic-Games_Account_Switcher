# Internal Change Log

<!--
AGENT / DEVELOPER RULES (mandatory, see docs\index.md section 6)
1. EVERY change to code, build scripts or behaviour gets an entry under "## [Unreleased]" IN THE SAME COMMIT.
2. Put it under one of: ### Security, ### Added, ### Changed, ### Fixed, ### Removed, ### Internal
3. Line 1 ("- ...") is technical: what changed and where (files, classes). Be precise.
4. Line 2 ("  - Public: ...") is ONE short plain-English sentence a non-technical user understands:
   no file names, no class/method names, no jargon (registry, mutex, exception, DPAPI, ...), max 160 chars.
   Use "  - Public: -" for changes users never notice. ### Internal entries need no Public line.
5. Never edit released sections ("## [x.y.z] - date"). build.cmd moves [Unreleased] into a version section,
   and developer_tools\Release-Notes.ps1 publishes the Public lines to docs\CHANGELOG.md and the GitHub release.
-->

## [Unreleased]
### Fixed
- GameSync scopes differences to selected readings and a reference, normalizes keyboard slots, and virtualizes the table and category editor.
  - Public: Fixed: Compare two profiles side by side without differences from other profiles getting in the way.
### Added
- GameSync reads per-mode rank records from local logs and checks network and launcher readiness before runs. Added pause between accounts and stop on failed loads.
  - Public: Hover over a profile to see saved ranks, browse settings by category, and pause between profiles or stop a run.
### Internal
- `leak-check.yml` (shared) builds the leak checker from the newest Sanitization source on GitHub and turns red when it cannot check. Before, it looked for a release in a repository that did not exist, skipped the check and stayed green.
- GitHub: a push that changes only `*.md`, `docs/**/*.md` or `developer_tools/test-window.json` no longer starts the build (`paths-ignore`). `release.requiredChecks` in `build\app.json` names the checks a release needs; after such a push the shared `build\RepoBuild` uses the checks of the last code change. `Run_Tests.cmd github` waits for the checks after a push (`AGENTS.md` step 9).
- Tests that open real windows (`AppSmokeTests`, `BrowserSignInFixtureTests`, `GameSyncAddOnTests.Window_OpensAndReadsTheSettingsFiles`) have the category `OpensWindow`; `build\app.json` lists them under `"windows"`, so `Run_Tests.cmd` runs them last and leaves them for later while a game is open.

## [26.12.28.1] - 2026-12-28
### Security
- GameSync references YamlDotNet 18.1.2 directly to replace the vulnerable 16.3.0 dependency from Sdcb.PaddleOCR and address CVE-2026-142212.
  - Public: Updated a component in Sync Fortnite Settings to prevent a specially crafted settings file from crashing the add-on.

## [26.12.28] - 2026-12-28
### Internal
- BrowserSignInFixtureTests enables Chromium's native UI Automation provider in the temporary profile so Windows can read the local sign-in pages.
- `BrowserSignInFixtureTests`: every new Chrome or Edge profile tried a blank password (`LogonUser`) and added a failed Windows sign-in, which could lock the user's account. `Init` now seeds `Local State` (`os_password_blank`, `os_password_last_changed`), stops at 5 failed sign-ins, and `Cleanup` fails if a test added one.
- 2026-12-20: merged the unfinished `codex/launcher-repair` work (sign-in recovery, all-or-nothing profile save, EGLv2 log filter, launcher size kept across restarts, frame parks in the tray) into main by hand: main kept its newer game add-on, UX audit and backup-name changes; MainViewModel, MainWindow and the docs got the sign-in hooks; Strings.resx regenerated. Merged WITHOUT running the tests (user decision): run `developer_tools\Run_Tests.cmd` first.
- Release versions are dates (YY.M.D; a second release on the same date gets YY.M.D.N). They rank above every installed 3.x, so updates keep working.
  - Public: Version numbers are now dates.
- Unified workflow: shared `build/RepoBuild` (`--checks` CI mode, `when: "ci"`/`"local"` steps, releases keep the newest 10 and delete older releases and tags), tests through `developer_tools\Run_Tests.cmd` (shared test overlay), shared `.github/workflows/leak-check.yml`. The project's own guard is retired: `developer_tools\Guard-PrivateData.ps1`, `private-data-allow.txt`, `Install-GitHooks.ps1`, `Run-Checks.ps1`, `.githooks\` and `PrivateDataGuardTests` removed; the shared leak check reads the saved account names, e-mails and ids through the vault's `private-sources.txt`; `build/app.json` checks Strings.resx; `CLAUDE.md` / `GEMINI.md` point to `AGENTS.md` (`AgentRulesTests`); `Pull_Code_Files.py` removed.
### Added
- Game add-on window simplified (UX audit 14–22): two tabs COMPARE / MY SETTINGS replace the step bar (opens on COMPARE); one FIX button (`FixCommand`, `CanFixNow`, `FixToolTip`) replaces FIX IN GAME + FIX TO MY SETTINGS; "Make all accounts" also lists sets (`TargetChoiceVm.SetId`, `DiffRowVm.RefreshToSet`, `ForcedSet` + `SetWork(only, forced)`); Speed moved into the plan; the row text opens its details (▸ / ▾) and HIDE / SHOW moved inside; LIST / TABLE buttons, "Select all" above the list; REFRESH skips ticked accounts read in the last 24 hours (`Freshness.RefreshTargets`, all when every one is recent); renamed to "Sync Fortnite Settings"; shorter words (raw name, Value, Apply to, Lock, HIDE / SHOW, Hidden).
  - Public: Sync Fortnite settings across accounts with one FIX button, click a setting for details, and skip recently checked accounts on refresh.
- Support for the new Epic Games Launcher (0.131+, "eglv2", studied 2026-12-09; docs\index.md section 1.1): new `EpicLauncherV2` (paths under `%LOCALAPPDATA%\com.epicgames.eglv2`, program lookup in `%LOCALAPPDATA%\Epic Games\Launcher` + `com.epicgames.launcher` protocol handler, `auth.json` reading without touching the sealed tokens, `EGLv2_Data\owner.json`, session record `launcher-session.json`, pure rule `ResolveSessionOwner`). Profiles now also keep the launcher's `auth\` + `EBWebView\` (`CaptureSessionToFolder`, cache-filtered); `SwitchToAccount` swaps them with rollback (`RollbackSwitchAsync`) and checks the result (`ValidateRestoredState`); `GetCurrentAccountId` asks the new launcher first; `ValidateLiveSession` / `ValidateSavedV2Session` judge its sign-in by owner and age (`ModernAuthBlobMaxAgeDays`).
  - Public: The app works with the new Epic Games Launcher again: it shows who is signed in and switches accounts.
- One-time sign-in for accounts saved with the previous launcher (`AccountService.NeedsNewLauncherSignIn`, `LastSwitchNeedsSignIn`, `SaveFirstNewLauncherSignInAsync`, `MainViewModel.CompleteFirstNewLauncherSignIn`): the switch places the account, the launcher shows its sign-in page, and the app saves the sign-in once the launcher's log names the same account. Replaced in this release by the sign-in recovery under Fixed (no "One Sign-In Needed" dialog any more).
  - Public: Accounts saved before the launcher update need one sign-in in Epic Games Launcher; the app guides you and saves it for later switches.
- ADD ACCOUNT → Sign In to Another with the new launcher (`SignInAnotherAccountInLauncherAsync`, `MainViewModel.StartLauncherSignInAsync`): the current sign-in is saved and set aside in `EG\_signin_hold`, the launcher restarts on its sign-in page, the account signed in there is saved; Cancel or a timeout puts the previous one back (`PutBackHeldSignInAsync`, at start-up `RecoverInterruptedSignIn`). The exchange-code sign-in window stays for the old launcher only (the new one has no outside sign-in).
  - Public: Add an account by signing in inside Epic Games Launcher; cancelling puts the previous account back.
- Game add-on "My settings" (user decisions 2026-12-07): new step 2 MY SETTINGS in `GameSyncWindow` (`GameSyncViewModel.Sets.cs`) with named settings sets kept in `<user data>\GameSync\settings-sets.json` (`Core\SettingsSets.cs`: `SettingsSet`, `SettingsSetStore`, `SetLogic`, `SettingCatalog`, `KeySlots`). A set starts as a copy of one account, is edited in the app without the game (all settings grouped by the game's tabs, search, toggles / numbers as the game shows them / choices / two key boxes per action with clear buttons, per-setting "leave alone"; layouts, controller buttons, keys bound to a mouse button, other modes and the PC's Video values shown greyed, view only). Each account row has a Set picker and an "out of step" count; a new scan never changes a set (new settings are added as "leave alone"). A key picked for one action is taken off the others of the same mode, with KEEP BOTH to share it. FIX TO MY SETTINGS lists per account what differs from its set, then START fixes account after account (`SetWork`).
  - Public: New "My settings" step: set up the Fortnite settings you want once in the app, then fix every account to them.
- Game add-on speed Safer / Normal / Faster (`FixSpeed`, `SettingsNavigator.Speed`, saved in the sets file): only the waits change (×1.6 / ×1 / ×0.6, at least 100 ms); every step still reads the screen first, a reading that may come from a screen not ready yet is read again after a full wait (`PauseFull`: value that did not change, key box, row focus, APPLY, end of a scrolled list), and every change is still checked in the settings file.
  - Public: Choose how fast fixing in the game goes: safer, normal or faster.
- The add-on keeps its own copy of each account's settings file (`Core\SettingsSetsSupport.cs` `SettingsSnapshots`, `<user data>\GameSync\snapshots`) and shows it when Fortnite's own file is gone (a new season empties that folder); FIX IN GAME still checks only the game's file. The Video tab's main values are read from GameUserSettings.ini for information (`VideoSettings`).
  - Public: The add-on remembers each account's last scanned settings even when Fortnite clears its own copy.
- Keys can be removed and moved: `InGameFix.PlanKey` plans a removal as "clear the row (its X button, `SettingsNavigator.ClearKeys`), then set what stays" (`FixStep.ClearFirst`); an action giving a key up to another in the same run is cleared first (`ResolveKeyClashes`), and all clears of a tab are done before any key is set (`FortniteFixer.DoBatch`; such a tab goes as one batch). UNDO of an added key clears and restores the old keys. Keyboard values keep both boxes apart (`ClientSettingsFile.AddBindings`: "- / X" = only the second box).
  - Public: Fixing can now remove a key from an action and move keys between actions.
- Settings sets are part of every backup (`AccountService.BackupAccounts` entry `gamesync-settings-sets.json`; `RestoreAccounts` moves it out of the staging folder and puts it back in `GameSync\` after the swap; leftovers cleaned by `RecoverInterruptedRestore`).
  - Public: Backups now include your game settings sets.
### Fixed
- Sign-in recovery for the new launcher: `SwitchToAccountCore` starts one `SignInAttempt` per click and follows it without the switch lock (`SignInRecovery`, `MainViewModel.SignInRecovery.cs`). A sign-in is needed only when the launcher's log of this run refuses the stored one AND shows its sign-in page (`LauncherSignInEvidence.RequiresSignIn`). `BrowserSignInSurface` (Windows UI Automation, Chrome and Edge, no extension, no package) fills the one page whose address is Epic's own origin and carries this attempt's callback port (`EpicSignInPage`), each step once. `AccountService.SaveRenewedSignInAsync` saves after `Auth.SignInTokensReceived` names the same full account id, then restarts and checks the launcher. Removed: the "One Sign-In Needed" question and `SaveFirstNewLauncherSignInAsync`.
  - Public: When Epic asks you to sign in again, the app enters your saved sign-in, waits for your 2FA and saves the new sign-in by itself.
- Saving a session is one step with the account list (`AccountService.CommitProfileAsync`: `save.id` in the profile, `Account.SavedSessionId`); the previous copy stays until accounts.json is written, and `UndoUnfinishedProfileSave` puts it back at the next start. A capture now also needs its Credential Manager entry (`HasRequiredCredentials`).
  - Public: If saving a sign-in fails or is interrupted, your previous saved sign-in is kept.
- Launch EGLv2 with its own log filter and accept its matching sign-in event immediately. Bound dashboard verification to ten seconds for EGLv2 and show an unconfirmed result inline.
  - Public: Account switching finishes sooner, and a delayed sign-in confirmation no longer interrupts you with a popup.
- Preserve the attached launcher rectangle across account restarts and detach to the notification area when the launcher closes.
  - Public: Switching keeps your launcher size, and closing Epic leaves the switcher available in the tray.
- After switching > Close now calls `Close()` instead of `ExitApplication()` (`MainWindow.ApplyAfterSwitch`), so it follows "Keep running in tray" like the title-bar Close.
  - Public: "Close after switching" now hides the app to the tray when it is set to keep running there, so you can still switch from the tray.
- Game add-on: the DELETE that confirms deleting a settings set uses a new red `DangerButton` style (`GameSync\App.xaml`) instead of the green accent; the two key-clear buttons are at least 24×24 px.
  - Public: In the Fortnite settings window, deleting a set is now shown in red, and the small clear-key buttons are easier to hit.
- Settings "After switching" drop-down: new implicit dark `ComboBox` / `ComboBoxItem` styles in `Client\App.xaml` (theme tokens only, focus ring).
  - Public: The "After switching" list in Settings now matches the dark look.
- ADD ACCOUNT → Sign In to Another goes straight to the launcher sign-in (`StartFastLogin(bool)`, `StartLauncherSignInAsync(alreadyConfirmed)`); the first dialog carries the Cancel note.
  - Public: Adding another account takes one dialog less.
- Settings BACKUP… is disabled when no account is saved (`IsEnabled` bound to `HasAccounts`); it used to close Settings and do nothing.
  - Public: The Backup button in Settings is now greyed out, with a hint, when there is nothing to back up.
- `CustomMessageBox.xaml` no longer sets `Topmost`; only owner-less boxes are made topmost in code.
  - Public: Messages no longer stay on top of other programs, so you can look at Epic Games Launcher while one is open.
- One app name: tray tooltip and menu, backup file filters say "Epic Games Account Switcher"; avatar photos are "deleted" like accounts and sets (`SkinPickerWindow`).
  - Public: The app uses one name everywhere, and photos are deleted with the same wording as accounts.
- Shorter helper text: password note in `CaptureAccountWindow` (details moved to the label tooltip), avatar picker hint, banner button "DON'T ASK AGAIN".
  - Public: Shorter hints in the account form, the avatar picker and the save banner.
- Card avatars decode at 256 px (`ProfileImageConverter`, `DecodePixelWidth`) instead of full size. New `UxAuditFixTests`.
  - Public: Account cards load their pictures faster.
- Game add-on settings sync (audit 10–21): `SetLogic.SameValue` compares numbers within `FileNumberTolerance` (sets typed finer than the file no longer stay "out of step"); one value formatter `InGameFix.FormatFor` / `Shown` / `ShownFormat` with unit and decimals learned while fixing (`LearnedRow.Unit` / `Decimals`, `UnitOf`, `DecimalsOf`; old rows with scale 1 show no "%"), used by Review, My settings, guide and plan; unknown numbers marked "file value"; range check in `SetLogic.FromShown(typed, format, out error)`; choice options learned in the game's order (`SettingsNavigator.LastSeenOptions`, `LearnedRow.Options`, `InGameFix.MergeOptions`, `SettingInfo.GameOptions`); `SettingsCompare.Compare(readings, includedIds)` + `AccountValue.IsIncluded` (unticked accounts do not decide the target and show "(not included)"); per-row account ticks (`RowAccountVm`, `DiffRowVm.ExcludedIds`); Table view (`ShowTable`, `TableRows`, `ValueCellVm`); unfixable rows without checkbox and with "Change by hand" (`DiffRowVm.CanFix`); "stored data A/B" instead of hashes; "file name" tag; plan lists every change with old → new. Tests `GameSyncAuditFixTests`.
  - Public: Fortnite settings compare: a side-by-side table, a per-account choice for each setting, game-style values and units, and a full list of changes before fixing.
- UI audit fixes: the game settings add-on follows Windows contrast themes (`ThemeManager` moved from `UiHelpers.cs` to `Client\ThemeManager.cs`, linked into the GameSync csproj and started in `GameSync\App.xaml.cs`; roles for `AttentionForeground`, `ArrowBrush`, `ArrowLabelBackground`; keys an app does not define are skipped). GameSync step bar is 1 REFRESH → 2 MY SETTINGS or 2 REVIEW → 3 FIX, with a ✓ only on the path used (`CurrentStep`, `IsStep*`, `Step*Done`). Clearer skip wording ("Never change", KEEP AS IS, row checkbox tooltip, review tooltip), CHOOSE VALUE / HIDE VALUES instead of ⓘ (`DiffRowVm.DetailsButtonText`), full-size IGNORE and value buttons, smaller muted card notes (`ProfileDesc` 12/13 px), scroll thumb `#737AA2` (3:1 contrast), "Display name" without the star. `Extract-Strings.ps1` accepts the `TExtension.ProvideValue` pass-through without a comment marker. Tests `UiAuditFixTests`.
  - Public: The Fortnite settings window now follows Windows high contrast, its steps and buttons are easier to understand, and account notes are calmer.
- LauncherFrameController brings both attached windows forward from either side, leaves unrelated foreground windows alone, and forwards user close to the paired window. LauncherFrameLifecycle handles tray closes and planned restarts separately.
  - Public: Clicking either attached window brings both forward, and closing either one closes both windows.
- MainViewModel distinguishes skipped sign-in verification from success in the dashboard and tray. Both card layouts flag older sign-ins and provide separate menu click targets.
  - Public: Older accounts show when sign-in may be needed, the menu is easier to click, and skipping a sign-in check shows an unconfirmed result.
- Restore offers a verified backup before replacement. The save banner names its persistent dismissal and offers Undo. AfterSwitch settings migrate the prior close preference.
  - Public: Back up directly before restoring, undo a dismissed account suggestion, and choose what the dashboard does after a switch.
- GameSync shows the ignored count when every difference is ignored.
  - Public: Ignoring every difference now shows how many were ignored, so you can tell when the compared settings really match.
- Setup's "installation is locked by another program" failure (seen 2026-12-09, three attempts) never said which program held the install folder: `RunMachinePhase` only stops processes whose program file is in that folder, so a program with a file open there stayed invisible. New `FolderLockInfo.FindHolders` (Client; Windows Restart Manager, read-only) names them: `TryMoveDirectory` logs `LOCK: Held by ...` on the first and last retry, and the final error lists them (or points to an Explorer window or terminal open in the folder, which Restart Manager cannot see).
  - Public: When setup cannot replace the app because another program is using it, it now says which program to close.
- New launcher sign-ins were never saved (seen live 2026-12-09): after a browser sign-in the launcher keeps the refresh token in Windows Credential Manager ("Wrote refresh_token to keychain") and `auth.json` only names the account, but the switcher counted only tokens sealed in `auth.json`, refused the capture ("holds no tokens") and the next switch removed the credential. Now `EpicLauncherV2.ReadLiveAuth` / `WithCredentialStore` count a Credential Manager entry (`CredentialService.ListEpicCredentials`) as the sign-in's tokens, `owner.json` notes where they were (`TokensInCredentialManager`), `ValidateSavedV2Session` accepts such a copy and `SwitchToAccount` asks for a sign-in when its saved credential is missing. ADD ACCOUNT also sets the credential aside (`_signin_hold\credentials.sealed`, DPAPI for the user; `SaveProtected` / `LoadProtected`) and puts it back on cancel or at the next start.
  - Public: Fixed: accounts signed in with the new Epic Games Launcher asked to sign in again at every switch.
- Detection and switching with the new launcher (root causes): the old log path is gone and a 20-second fallback reported success that never happened (`LauncherConfirms` / `GetLiveIdentity` now need the new log's full `account_id=`; no fallback for the new launcher); the program was not found (`ResolveEpicLauncherExecutable`, `GetEpicInstallPaths` scan HKCU uninstall entries by display name); only old-launcher files were swapped, so the launcher always restored the same account. `LauncherLog` reads the newest per-run log incrementally (`ReadFile` cursor, whole lines only), parses `category=Auth.*` events and ignores the short EOS ids in new logs. `GetDetectedMetadata` uses the new `auth.json` name/e-mail. The new launcher gets no command-line switches. `CacheFilter` knows `EBWebView` and WebView2's disposable folders.
  - Public: Fixed: with the updated Epic Games Launcher the app could not tell who was signed in and could not switch.
- FIX IN GAME stopped on the new season (live 2026-12-09, 2560x1440): a row the list scrolled up covers the tab title, so `SettingsNavigator.FindRow` / `Focus` stopped with "The settings tab changed by itself". Now `EnsureTab` stops only for ANOTHER tab title; a hidden title is read again after a full wait and accepted only while the settings screen is still shown (`IsSettingsScreen`: BACK bar + rows). The GAME tab's "Turbo Delete In Creative Mode" row matched the deny list ("DELETE") and stopped the run: `InGameFix.KnownSettingNames` / `IsDenied` let that whole setting name through (the deny list itself is unchanged).
  - Public: Fixing settings in the game no longer stops on the Audio and Game tabs of the new season.
- FIX IN GAME changes the Battle Royale key bindings (`InGameFix.KeyMode` = `ESubGame::Athena`): checked live on Release-44.00, a key set on the Keyboard Controls screen is saved there, not in the "all modes" list the fixer used to target (which therefore never matched and was put back). Keys of a key another action keeps are shared, not skipped (the game's own defaults share keys between contexts).
  - Public: Fixing keyboard keys in the game works on the new Fortnite season.
- Keyboard Controls rows with short names (Jump, Reload) are found again: `SettingsNavigator.Rows` filters labels by their left edge (focused rows start at ~0.10 of the width on Release-44.00); scrolling to the top and through long tabs goes far enough for 400+ rows (about a row per 3 wheel notches) and looks again before deciding the list ended.
  - Public: Fixing finds every keyboard action again, also far down the list.
- The game's idle "sleep mode" screen no longer stops a fix: `SettingsNavigator` presses KEEP PLAYING (CLOSE FORTNITE is never clicked).
  - Public: Fixing goes on when Fortnite has gone idle in the meantime.
- Slider and key steps use whole pixels of the real game window (`IGameScreen.PixelWidth`, `LiveGameScreen`), so the screen size no longer matters.
  - Public: Fixing sliders works at any screen resolution.
- Game add-on slider setting on the new Fortnite season (Release-44.00, menus re-measured 2026-12-07 at 1920x1080): `SettingsNavigator.SetSlider` now tries the closest pixels again until one shows the closest value seen (the bar has play: the same pixel shows a neighbouring value depending on the side the pointer came from), steps one and two whole pixels of the game window (was 0.0004, under a pixel at 1920), re-reads a value that breaks the bar's order (OCR read "75.6%" as "1") and stops instead of settling when it still makes no sense or the closest value was not seen where the search ended. Every slider click is logged (`fix: slider x -> value`).
  - Public: Fixing sliders such as Targeting Sensitivity in the game works again on the new Fortnite season.
- `SettingsNavigator.FindApply` accepts one or two stray letters before APPLY (OCR reads the key icon as "IAPPLY"); before, FIX IN GAME stopped with "APPLY button not found".
  - Public: Fixing in the game no longer stops at the Apply button on the new season.
### Internal
- New `NewLauncherTests` (new log format, `auth.json` parsing incl. signed-out `encrypted_tokens: null`, maximum age, `ResolveSessionOwner`, program lookup, `EBWebView` cache filter, validation of a saved `EGLv2_Data` copy). docs\index.md section 1.1 (the two launcher generations), sections 3–5 and rule 14 updated; README section on the new launcher. Strings.resx regenerated.
- Docs audit 2026-12-07: the architectural guide moved from `project_structure.txt` to `docs\index.md`, the single entry (`project_structure.txt` is now a pointer; `AGENTS.md` / `CLAUDE.md` / `GEMINI.md`, `README.md`, `docs\SENSITIVE_DATA.md`, `docs\RELEASING.md` and a `QaAuditTests` comment point there). Its test-folder row is shortened and the repeated commit-check lines point to the PRIVATE DATA RULE. `docs\GAME_SYNC.md`: one add-on size (about 520 MB), any 16:9 window size, My settings entry point, last live check, lessons heading. `docs\GAME_SYNC_FLOW.md`: kept copies in the read step, key clear pass and speed in the fix flow, settings-set modules in the dependency map. `docs\RELEASING.md`: installer about 260 MB. Two outdated lines of the 3.1.1 notes were corrected.
- New `GameSyncSetsTests` (key boxes, sets store, to-do from a set, catalog kinds, speed, video values, key-clash plans); `GameSyncFixTests` navigator tests for clearing keys, a key in use (the game's question stops it), speed, sliders at 1280–3840 wide and sleep mode; `GameSyncFileTests` for "- / X" values and kept copies; `AccountServiceSafetyTests.BackupRoundTripsGameSettingsSets`; the add-on window smoke test opens MY SETTINGS. `GameKeys` / `GameInput` accept "NumPadOne" names. Strings.resx regenerated.
- `GameSyncFixTests`: the simulated game can land clicks on whole pixels (`ScreenWidth`), give the slider play (`SliderPlay`) and misread values (`Misread`); new tests `Navigator_SliderWithPlayAtFullHdStillSettles`, `Navigator_SliderMisreadIsReadAgainNeverSettledOn`, `Navigator_FindsApplyAsOcrReadsIt`. docs\GAME_SYNC.md screen map and lessons updated for 2026-12-07.

## [3.1.3] - 2026-12-06
### Fixed
- Account list saves merge instead of overwriting (QA audit 2026-12-05 #1): `AccountService.GetAccounts` / `SaveAccounts` remember per `Account` what its owner last read or wrote (`KnownState`, `KnownListIds`, not serialized); `SaveAccounts` writes only the values that owner changed since then and keeps the file's newer values and accounts added meanwhile (`MergeWithSavedList`). A list built from scratch (restore) still replaces the file. Before, an edit, reorder or undo in the window put back sign-in data a switch (add-on process or failed switch) had saved meanwhile.
  - Public: Renaming or reordering accounts no longer undoes sign-in data saved by a switch at the same time.
- Incomplete folder copies are no longer reported as complete (#2): `Globals.CopyFilesRecursive` returns false (and logs what was missed) when a file or folder could not be copied; `CopyDirectoryStrictAsync` retries and then fails; the folder-move fallback in `SafeMovePathAsync` / `SafeMovePathBlocking` (`CopyDirectoryThenDeleteSource`) deletes the source only after a complete copy and removes the partial copy otherwise.
  - Public: An account is no longer saved or switched with files missing when another program has them open; the app reports the problem instead.
- Start-up cleanup no longer deletes the only copy of a saved profile (#3): `CleanOrphanedTempFolders` first puts back `EG\<id>_rollback_xxxxxxxx` when `EG\<id>` is missing (app stopped between the two moves of `ReplacePathWithRollbackAsync`, `RecoverInterruptedProfileReplacements`) and never deletes such a folder.
  - Public: If the app stops in the middle of a switch, the saved account is put back at the next start instead of being lost.
- The window's add account / sign in to another, update sign-in, delete and restore wait while the game settings add-on runs (#4): `MainViewModel.IsBlockedByAddOnRun` (`ExternalAutomation.IsRunning`) in `StartCapture`, `StartFastLogin`, `RecaptureAccount`, `DeleteAccount`, `PerformRestore`; new text in `Strings.resx`.
  - Public: While Fortnite settings are being read, account changes wait with a message instead of interfering.
- Restoring a backup never overwrites uploaded photos (#5): `PlanBackupSkins` reuses the same picture already in the library or gives a different one a free name (`Photo_2.jpg`), `ResolveRestoredProfileImagePath` maps the restored accounts to it, and `CopyPlannedSkins` copies only during the swap (never over an existing file); photos it added are removed again when the restore fails.
  - Public: Restoring a backup no longer replaces your own uploaded photos.
- Switching no longer closes other Unreal Engine games' helpers (#6): `EnsureEpicIsClosed` no longer kills `CrashReportClient` / `UnrealCEFSubProcess` by name (taskkill /IM, Stop-Process); they are closed only when they run from the launcher's install folder (`GetEpicProcesses`).
  - Public: Switching accounts no longer closes parts of other games that are running.
- Update download Cancel works while the checksum is fetched (#7): `UpdateService.DownloadChecksumAsync` passes the cancellation token to `GetStringAsync`.
  - Public: Cancelling an update download now stops it right away.
### Internal
- New `Epic-Games_Account_Switcher-Tests\QaAuditTests.cs` (QA audit 2026-12-05): regression tests for the fixes above (#1-#7), plus coverage for rollback-leftover cleanup and an update checksum mismatch. Temp folders only; the update tests use a loopback socket on 127.0.0.1.

## [3.1.2] - 2026-12-05
### Added
- Game settings add-on ships with the app (user decision 2026-12-05: it is part of the product, not a beta). `Client.csproj` builds it in every configuration and new target `PublishGameSyncAddOn` publishes it into the installer payload (`AddOns\GameSync`); `GameSync.csproj` is self-contained (English resources only) so it runs without a separate .NET install; `build/app.json` signs its exe and dlls. "(beta)" removed from the Settings texts ("GAME SETTINGS", "Attach to launcher") and the docs.
  - Public: Settings now includes Compare Fortnite Settings: compare every account's Fortnite settings, see a report of what differs and fix them in the game.
### Fixed
- Frame mode: `LauncherFrameController.Frame` re-applied the frame's position, size and z-order (`SetWindowPos` below the launcher) on every 250 ms tick and every window event, even when nothing changed. It now skips the call when the frame already has the target rectangle and sits directly below the launcher (`LauncherFrameLifecycle.NeedsPlacement`, tested).
  - Public: The frame around Epic Games Launcher no longer flickers.
- Build: release assets (`assets` in `build/app.json`) count as deliverables, so the output cleanup no longer deletes the public `.cer` that `Copy-PublicCertificate.ps1` copies into `compiled/`. A release now stops before anything is pushed when a listed asset is missing; a dev build only warns (`build/RepoBuild/Program.cs` `ValidateOutputs`).
  - Public: -

## [3.1.1] - 2026-12-05
### Security
- Account ids are checked before they become folder paths (`AccountService.IsSafeAccountId` / `TryGetProfileFolder`: letters, digits, '-', max 128, no device names). `RestoreAccounts` refuses a backup with an unsafe id before changing anything; `DeleteAccount`, `SwitchToAccount`, capture/refresh, `BackupAccounts` and the add-on's `ClientSettingsFile.PathFor` never use an unsafe id as a path (a crafted legacy .zip could make Delete remove any folder). QA #1.
  - Public: A backup made by someone else can no longer make the app delete or read folders outside its own data.
- Private vault outside the repository (`docs/SENSITIVE_DATA.md`): `..\Projects_Sensitive_Data\Epic-Games_Account_Switcher` or `EGAS_SENSITIVE_DIR`. The private-key backup (`codesign.pfx`) and the public `.cer` moved there; `Create-CodeSigningCert.ps1` / `Sign-File.ps1` use it; the release copies the `.cer` from it (`developer_tools/Copy-PublicCertificate.ps1`, build step in `build/app.json`). The GitHub owner is no longer in the source: `Directory.Build.props` embeds it from `GITHUB_REPOSITORY_OWNER` (CI) or `<vault>\repository-owner.txt` as `AssemblyMetadata("RepositoryOwner")`; `UpdateService.RepositoryOwner` / `RepositoryUrl` / `HasUpdateSource` (a build without it runs normally, update check off). README / CHANGELOG use relative release links; `Release-Notes.ps1` takes the address from `git remote`. New `docs/GAME_SYNC_FLOW.md` (add-on call flow and dependencies for agents).
  - Public: -
- Private-data guard `developer_tools/Guard-PrivateData.ps1`, mandatory before every commit and push: it reads the real account names, e-mails (and their name part) and ids of this PC at run time (every `accounts.json` under `%LOCALAPPDATA%\EpicAccountSwitcher`, Fortnite's `Saved\Cloud\<id>` folders, the vault's `repository-owner.txt` and optional `private-terms.txt`, the Windows user, the PC name, the global git identity), never stores them, masks them in its output and blocks when one appears in a file, file name, commit message, author identity or any line ever added in history, plus unknown e-mails and `C:\Users\<name>` paths (public placeholders: `developer_tools/private-data-allow.txt`; real exceptions: the vault's `private-data-allow.txt`). It then runs the sanitizer on the project folder (never the vault); its findings block except git-ignored, never-committed build output. Hooks: `pre-commit` (`-Mode Staged`), new `commit-msg` (`-Mode CommitMsg`), `pre-push` (`-Mode Push`), all before `Run-Checks.ps1`; CI step "Private-data guard" (generic part). `CLAUDE.md` / `AGENTS.md` / `GEMINI.md` and `project_structure.txt` start with the mandatory rule (vault path, sanitizer + guard before every commit/push, every finding fixed, explained or decided by the user; never `--no-verify`); `docs/SENSITIVE_DATA.md` "Checking" is the full flow. `PrivateDataGuardTests` (temp repo + temp vault, invented values) keep it working.
  - Public: -
- `ssl-certificate\thumbprint.txt` is committed again (removed from `.gitignore`; the certificate files themselves live in the private vault), so every build embeds the update pin. Without it `UpdateService.VerifySignature` falls back to SHA-256 only, and that hash comes from the same release.
  - Public: Every build of the app now checks that updates are signed by the project's own certificate.
- `UpdateService.PinnedSigningThumbprints` accepts several pinned signers (`thumbprint.txt` + optional `ssl-certificate\trusted-thumbprints.txt`, joined in `Directory.Build.props`), so a future signing certificate can be trusted before releases switch to it.
  - Public: -
### Added
- Game settings compare add-on (beta, Debug builds only): new `Epic-Games_Account_Switcher-GameSync` WPF exe. It auto-detects Fortnite Settings > Video, reads it with local PaddleOCR (PP-OCRv5, CPU), saves the latest values per account (`<user data>\GameSync\fortnite-video.json`) and lists only the settings that differ (majority / "No majority" pick / "Not read"). APPLY SELECTED gives a to-do list and an optional click-through arrow over the game. Watch only: it never sends input to the game. The switcher shows "COMPARE FORTNITE SETTINGS…" in Settings only when `AddOns\GameSync` exists (`MainViewModel.GameSyncExePath`, `MainWindow.OpenGameSync_Click`, `App.IsDevMode`). Details: `docs\GAME_SYNC.md`.
  - Public: -
- Game settings add-on now compares each account's own Fortnite settings, fully automatic: `Core\ClientSettingsFile` decodes `FortniteGame\Saved\Cloud\<account id>\ClientSettings.Sav` (ECFD + zlib + UE 5.4 tagged properties; bindings keyed by action, game bookkeeping dropped, missing = "Game default"), `Core\FortniteLog` reads the game log, `FortniteRefresher` switches account, starts Fortnite through the launcher link, waits for this account's settings to load, closes the game and switches back at the end. New window: account ticks, REFRESH FROM FORTNITE / STOP, report and a to-do list that ticks off as Fortnite saves. Video settings are per PC (`GameUserSettings.ini`), so the Video screen reader is no longer used by the window.
  - Public: -
- Game settings add-on: FIX IN GAME. After the report is approved, `FortniteFixer` opens Fortnite per account and changes the selected settings in its menus: `Core\InGameFix` (plan, label / value matching, denylist, learned map `<user data>\GameSync\ingame-map.json`), `Core\SettingsNavigator` (menu → tab → row → arrows / slider / key box → APPLY; reads the screen with local OCR before every click), `LiveGameScreen`, `GameInput` (only input path, fixed timings). Each change is checked in the account's file after the game saves and put back when wrong. `FortniteRefresher.OpenGameAsync` shared; `FortniteLog.LastSaveFinishedUtc`; `--probe` developer tool. APPLY SELECTED renamed GUIDE ME. The report uses the game's own tab / row names and % values where known and learned defaults instead of "Game default" (`InGameFix.GameRow`, `ShownInGame`, `UseKnownDefaults`). Developer hooks `--fix-here` / `--fix-account`. Opening Settings checks the side menu is open and finds the gear by image (`Models\ui\gear.png`, `IGameScreen.FindIcon`) instead of a fixed spot (a fixed click once quit the game); Discover page left via GO TO LOBBY; stops at once when Windows is locked (`GameCapture.IsScreenLocked`). User decision 2026-12-04.
  - Public: -
- Game settings add-on, FIX IN GAME made reliable on the live game: a change is only checked after a save the game was asked for after APPLY (`FortniteLog.SaveFinishedAfter`; an earlier save finishing later held the old values and made a good change look wrong), and after the file on disk is newer; one more save is awaited before undoing. Sliders settle on the closest pixel when the exact value cannot be shown (`SettingsNavigator.SetSlider` with the reached value; the file check allows that step). The fixer refuses to run when Fortnite is signed in to another account than the one being fixed; `--fix-here` uses the game's signed-in account. Live tests pass on the real game: toggle and slider round trip, full run.
  - Public: -
- `Globals\ExternalAutomation`: named "automation running" signal. While the add-on holds it, the switcher treats launcher restarts as planned (`MainWindow.IsLauncherRestartExpected`), skips the new sign-in prompt and refuses its own switches with a message (`MainViewModel.SwitchToAccountCore`).
  - Public: -
- "Start with Windows" setting (default off): `StartupRegistration` writes HKCU Run `"<exe>" --tray`; `--tray` starts hidden in the notification area (`MainWindow.StartHiddenInTray`). Uninstall removes the value.
  - Public: The app can now start with Windows, hidden next to the clock (off unless you turn it on).
- `LauncherLog` reads the running launcher's own log (`EpicAccountId=abc...xyz`, `[EOS SDK: LoggedIn]`) as identity proof; `AccountService.GetLiveIdentity` / `LauncherConfirms` use it for the active card and to confirm a switch. `MainViewModel.RefreshActiveAccountAsync` re-checks every 5 s.
  - Public: The app now shows which account is really signed in, also when Epic Games Launcher opens after the app.
- The active card says "In use now" (`Account.LastPlayedDisplay` / `LastUsedLine`).
  - Public: The account you are signed in to now says "In use now" instead of when it was last used.
- `LauncherFrameLifecycle` (single rule table) + rewritten `LauncherFrameController`: frame mode follows the launcher when it is minimized, maximized (fit to the work area) or hidden to its tray; the frame X hides both; the switcher exits when the user closes Epic, but holds through planned restarts (switch, sign-in, capture).
  - Public: In attached mode the app and Epic Games Launcher now move, minimize, hide and close together.
- `LICENSE` (MIT; Epic's outfit artwork excluded) and `.github/workflows/build.yml` (free GitHub Actions CI: tests + unsigned installer artifact; SignPath signing step activates once its secret/variables exist). Prerequisites for the free SignPath Foundation open-source signing program; steps in `ssl-certificate/README.md`.
  - Public: -
- Own profile photos: "UPLOAD PHOTO…" in the avatar picker and "ADD YOUR OWN PHOTO…" in Settings open `ImageCropWindow` (drag/wheel/slider/arrow-key crop under a round mask with live previews, EXIF rotation, 512×512 JPEG). Photos are stored in `<user data>\Skin_Icons\Custom` (`SkinLibrary`); uploaded photos can be removed from the picker (right-click or Delete) unless a profile uses them.
  - Public: You can now upload your own profile photos and choose how they fit the round frame before saving.
- 20 new avatars in `Skin_Icons` (Peely, Fishstick, Raven, Drift, Midas, Renegade Raider, Black Knight, Aura, Crystal, Meowscles, Ghoul Trooper, Cuddle Team Leader, Brite Bomber, Lynx, The Reaper, Omega, Ikonik, Calamity, Jonesy The First, Leviathan).
  - Public: 20 popular Fortnite outfits were added to the avatar collection.
- Launcher window placement is kept across accounts: before `AccountService.SwitchToAccount` stops the launcher it reads the real window rectangle (`LauncherWindowPlacement.Capture`; the launcher is force-stopped and never saves it itself), merges it into the live `[WindowSettings] MainLauncherWindow` value (`LauncherWindowPlacement.Apply`, skipped on scaled displays) and writes that into the restored config (`ApplyKeptLauncherWindowSettings`), falling back to the account's own saved placement. New `AppSettings.KeepLauncherWindowPlacement` (default on) + Settings checkbox.
  - Public: Epic Games Launcher now reopens at the same size and position for every account. You can turn this off in Settings.
- Saved password is usable: SHOW/HIDE and COPY in the Add/Edit dialog, "COPY PASSWORD" in the card menu (`MainViewModel.CopyPassword`, `ClipboardHelper.CopySensitive`: kept out of clipboard history, removed after 30 s), `Account.HasSavedPassword`.
  - Public: A saved account password can now be shown or copied, for when Epic Games asks you to sign in again.
- Maximize/restore title-bar button; maximized bounds are pinned to the monitor work area (`MainWindow.ConstrainMaximizedBounds`, `WM_GETMINMAXINFO`); `AppSettings.WindowMaximized` remembers the state.
  - Public: The window now has a maximize button, fits the screen when maximized and remembers that it was maximized.
- Windows contrast themes: `ThemeManager` (`UiHelpers.cs`) swaps every brush token for system colours while a contrast theme is active and follows the setting live. Test switch `--force-high-contrast`.
  - Public: The app now follows Windows contrast themes.
- Localization: every user-facing text goes through `L.T("English text", args)` (`Globals/L.cs`) or `{local:T '...'}` (`TExtension`); `Globals/Strings.resx` is generated by `developer_tools\Extract-Strings.ps1`. Setup progress/detail lines stay English.
  - Public: The app is now ready to be translated into other languages.
- Keyboard zoom: Ctrl + Plus / Minus / 0 (`MainWindow.Window_PreviewKeyDown`).
  - Public: You can now zoom with Ctrl and the plus, minus and zero keys.
- Game settings add-on: easier report and safer runs (user decisions 2026-12-05). Report grouped by the game's tabs (counts, fold / unfold) with the change on each row ("Main, Alt: Off → On", `SettingsCompare.ChangeLine`) and the game's own names in report, guide, plan and results; "Make all accounts: the most common value / like <account>" above the list and "Use this value" per row (`SettingsCompare.TargetOf`, `ToChange`, `BuildTodo(majorityFallback)`); IGNORE / SHOW AGAIN (`IgnoredSettings`, `GameSync\ignored-settings.json`); 1 REFRESH → 2 REVIEW → 3 FIX header with one green button; plan before START; progress with account x of y, step, %, time left and Waiting / Working / Done / Failed per account (`RunProgress`, `ProgressTracker`, `RunAsync(..., Action<RunProgress>, ...)` in `FortniteRefresher` / `FortniteFixer`); results with icon and colour per outcome and RETRY FAILED; UNDO LAST FIX (`LastFix`, `GameSync\last-fix.json`, `FixResult.AccountId` / `From` / `To`); readings older than 3 days marked (`Freshness`). During a run: keep-awake under a safety timer (`KeepAwake`, `SafetyTimer`: 15 min per account + 30 s per change + 5 min, then stop safely and allow sleep), recovery of a cut-off run (`RunState`, `GameSync\run-in-progress.json`: banner offers to close Fortnite and switch back), sound + Windows notification + taskbar flash when it ends (`DoneAlert`), and a click-through status panel at the top center of the game (`StatusOverlay`, excluded from screen capture with `WDA_EXCLUDEFROMCAPTURE`, kept off while fixing if that fails; check `--overlay-demo <s> [visible]`). Dark ComboBox / ProgressBar styles, `OverlayBackground` / `AttentionForeground` tokens, `UseWindowsForms` (notification, screen bounds). Tests `GameSyncRunTests`.
  - Public: -

### Changed
- One "+ ADD ACCOUNT" button (`MainViewModel.StartCapture`): offers "Save {name}" or "Sign In to Another" when Epic has an unsaved account, else opens the sign-in window. Removed SIGN IN TO ADD… and EXIT FRAME MODE (`DisableLauncherFrameCommand`).
  - Public: Adding an account is now one button that offers the right next step.
- Settings: one gear in the title bar (both layouts); BACKUP…, RESTORE…, SHOW LOGS moved into a new DATA section; shorter setting labels; card menu "FIX SIGN-IN…" and "OVERWRITE WITH EPIC'S SIGN-IN…".
  - Public: Settings now opens from the gear at the top right and also holds backup, restore and logs; labels are shorter.
- Runtime: all projects except the installer bootstrapper move from .NET Framework 4.8 / C# 7.3 to .NET 10 (`net10.0-windows`, C# 14). The app ships self-contained with ReadyToRun (`Build.cmd` publish), so users need no .NET install; the installer grows from ~2 MB to ~68 MB. `SingleFilePacker` stays on .NET Framework 4.8 (always present on Windows) so the installer itself starts anywhere. NativeAOT/trimming are not used (WPF does not support them).
  - Public: The app now runs on the latest .NET and starts faster. No separate .NET download is needed.
- Backups are written in one streaming pass (files → ZIP → AES → disk) without temp copies, skip browser cache (`CacheFilter`), store shipped avatars by name and include uploaded photos (`Skin_Icons/Custom`); verify/restore decrypt in memory (temp file only above 64 MB) and restore swaps a staging folder in with a rename (`AccountService.Backup.cs`). Same `EGASBKP2` file format, so older backups still restore and older versions can read new ones. Measured on 9 real profiles: 713 MB → 10.7 MB, backup under 1 s, check 20 ms.
  - Public: Backups are now about 70 times smaller and take about a second instead of minutes. Old backups still restore.
- Saved profiles no longer keep throw-away browser cache (`CopyDirectoryStrictAsync` uses `CacheFilter.IsDisposable`; existing profiles are cleaned once in the background at startup by `AccountService.PruneSavedProfileCaches`). Sign-in data (cookies, local storage) is kept.
  - Public: Saved accounts take much less disk space (about 1.4 GB down to about 60 MB for 9 accounts), and switching copies less.
- Clicking the account that is already signed in no longer runs a switch: it only says so, or opens the launcher when it is closed (`MainViewModel.SwitchToAccount` compares with `AccountService.GetCurrentAccountId`). The full restore is the new card-menu item "RELOAD SAVED SIGN-IN…" on the active card.
  - Public: Clicking the account that is already active no longer restarts Epic Games Launcher.
- Zoom also applies to the Settings popup, card menus and dialogs (never below 100%, reduced when a dialog would not fit the screen): `DialogWindowHelper.UiZoom/PopupZoom/ApplyZoom`, `MainViewModel.PopupZoom`.
  - Public: Settings, menus and dialogs now grow with the zoom you choose.
- Frame mode: the frame stays in place while a switch restarts the launcher (`LauncherFrameController.SwitchHold`, `MainWindow.IsLauncherRestartExpected`), the window is no longer minimized after a switch, compact cards share one height, maximize is hidden.
  - Public: Frame mode now stays put while you switch accounts instead of collapsing and wrapping again.

### Fixed
- Interrupted restore: new `AccountService.RecoverInterruptedRestore` (run by `CleanOrphanedTempFolders` at startup and at the start of every `RestoreAccounts`) moves `EG_rb` back when `EG` has no account list (a partial `EG` is kept as `EG_interrupted_<time>`), and removes leftover `EG_restore_*` / `appsettings.restore_*.json`. Before, the accounts vanished without a message and the next restore deleted the only copy. `App.OnStartup` now runs the cleanup after the single-instance check, so a second launch never touches folders in use. QA #2.
  - Public: If the PC or app stops during a restore, your accounts come back on the next start instead of disappearing.
- Game settings add-on: `ReadingStore` keeps an unreadable `fortnite-video.json` as `fortnite-video.json.unreadable_<time>` (once per content) before the next save, and refuses to save when no copy could be made; the learned map `ingame-map.json` (`LearnedMap`) does the same. Shared helper `UnreadableFile.Preserve`. QA #3.
  - Public: -
- `AppSettings`: `RegistryKeysToSwap` / `DismissedUnsavedLoginIds` use `ObjectCreationHandling.Replace` (Newtonsoft appended the saved entries to the defaults, so `appsettings.json` grew by six lines on every load/save); new `AppSettings.FromJson` + normalization removes duplicates from files written by older versions. QA #4.
  - Public: The settings file no longer grows a little every time the app starts.
- Update check and download links point to the project's GitHub page (owner from the private vault, see the Security entry above).
  - Public: Update checks and download links now point to the project's real GitHub page.
- Startup no longer blocks the UI thread waiting for the launcher (`PrepareLauncherForInitialSync` runs in the background after the window shows; `MainWindow.StartLauncherAndDetectAsync`).
  - Public: The app opens right away and picks up the signed-in account as soon as Epic Games Launcher is ready.
- Adding an account no longer prefills a name/email belonging to another saved account (`IdentityRules`, used by `CaptureCurrentAccount`, `GetDetectedMetadata`, `CaptureAccountWindow`); a saved account keeps its own name/email on recapture.
  - Public: Adding an account no longer fills in the email of a different account.
- Embedded sign-in of an already-saved account asks before overwriting it (`CaptureFromExchangeCodeAsync` confirm callback) and snapshots the previous account before Epic's files are cleared.
  - Public: Signing in to an account you already saved now asks before replacing it, and the previous account's sign-in is kept safe.
- Launcher frame reacted slowly: `LauncherFrameController` waited 4 s after the launcher closed/minimized before restoring the normal layout, and enter/exit checks waited for a 250 ms background timer. Exit debounce is now 600 ms, enter 250 ms, with a one-shot check at the exact deadline (account-switch hold unchanged).
  - Public: The switcher now wraps around and releases the Epic Games Launcher almost instantly when it opens or closes.
- Manual BACKUP said "Backup Saved" without reading the file back: `MainViewModel` now calls `AccountService.VerifyBackupFile` after `BackupAccounts` (a failed check shows "Backup Failed") and reports the verified profile count.
  - Public: The app now checks every backup you make before saying it was saved.
- Restore copied avatars into the account data folder (`EG\Skin_Icons`) and each backup/restore cycle added another per-account copy of the chosen avatar (`<id>_<id>_X.jpg`). Copies of shipped avatars now map back to the shipped file (`SkinLibrary.FindBuiltInFor`) and restore keeps avatars out of the account folder.
  - Public: Restoring a backup no longer piles up duplicate copies of your avatars.
- `Build.cmd`/`Release.cmd` failed at signing/hashing when started from PowerShell 7 (its module path hid `Cert:` and `Get-FileHash` from Windows PowerShell); both scripts now set the Windows PowerShell module path.
  - Public: -
- Zoomed dashboard went blank in a small window: the applied zoom is `MainViewModel.EffectiveZoom` = chosen zoom capped by `ZoomFitLimit` (set from the window size in `MainWindow.UpdateZoomFitLimit`); toolbar columns are Auto/*/Auto so groups cannot overlap.
  - Public: Zooming in can no longer make the window content disappear in a small window.
- Maximizing overflowed the screen and hid the bottom toolbar behind the taskbar.
  - Public: Maximizing the window no longer hides the bottom buttons behind the taskbar.
- Add/Edit Account: field tooltips removed (they covered the inline error), invalid fields get a red outline, fixed form width, Esc/CANCEL/Alt+F4 ask before discarding changes (`CaptureAccountWindow.OnClosing`).
  - Public: The account form now shows its error messages clearly, keeps one size and asks before throwing away your changes.
- Card list keyboard navigation: arrow keys, Home and End move card to card in reading order (`MainWindow.AccountsList_PreviewKeyDown`); list items expose the account name to screen readers (`Account.AccessibleName`).
  - Public: Arrow keys now move between accounts predictably, and screen readers announce accounts by name.
- Unchecked boxes and text fields were nearly invisible: new `InputBorder` token (3:1 or better on every surface).
  - Public: Checkboxes and text fields now have a clearly visible outline.
- Card notes are capped at two lines (full text in the tooltip) and every card shows a "last used" line, so rows keep one height.
  - Public: Long notes no longer stretch the account cards, and all cards have the same size.
- BACKUP is disabled (with the reason) while no account is saved.
  - Public: You can no longer create an empty backup by mistake.
- A tray-menu switch refused while another operation runs is reported as a tray notification when the window is hidden (`MainWindow.Notify`).
  - Public: The notification area menu now tells you when it cannot switch yet.
- Message boxes: the text can be selected and copied, Ctrl+C copies the whole message; they are capped to the screen like the other dialogs.
  - Public: You can now copy the text of messages, for example a file location.
- Dev builds had no avatars: the skin copy target used `$(SolutionDir)`, which is empty when the project is built on its own.
  - Public: -
- UI/UX audit #6: raw exception text no longer reaches users. Error boxes (`CustomMessageBox`, Error style) get VIEW LOGS, which opens Explorer with the log file selected (`Globals.ShowLogFileInExplorer`, also the Settings button, renamed from SHOW LOGS). Only messages written for users are shown: `UpdateService.UpdateProblemException` (signature details only in the log; free-space check rethrows it), `ImageCropWindow.PhotoRejectedException`, `UserErrors.DescribeFileError` (moved from `MainViewModel`), plain switch-failure texts in `AccountService.Switch`, setup's fatal dialog. Add-on: `PlainMessageException`, `UnexpectedScreenException.ForUser`, VIEW LOGS button on problem statuses.
  - Public: Error messages now explain what to do in plain words, and VIEW LOGS opens the log file for you.
- UI/UX audit, add-on (#1-#5, #17): closing during a run asks STOP AND CLOSE / KEEP RUNNING and closes only after the accounts are switched back (`GameSyncWindow.OnClosing`, `CanCloseNow`, `CloseWhenIdle`); Ctrl+Alt+End stops a run (listen-only `RegisterHotKey`, only while running); settings with "No majority" are marked "Pick a value below" and skipped ones are counted in the status (`DiffRowVm.NeedsValue`, `UnpickedNote`); a second launch shows the open window (`ShowRequest` event); singular/plural texts, "SECTION" column.
  - Public: The game settings add-on can be stopped with Ctrl+Alt+End, no longer leaves accounts switched when closed, and points out settings you still need to pick.
- UI/UX audit, main window (#4, #7-#16, #18-#20): frame-mode UPDATE AVAILABLE opens UPDATE NOW / LATER / SKIP VERSION / WHAT'S NEW / CANCEL DOWNLOAD (`FrameUpdate_Click`); REPLACE SIGN-IN… shows a busy step while it looks for the signed-in account; the Settings popup scrolls at high zoom (`SettingsScroll`); CANCEL buttons are neutral (`CancelButton` based on `SecondaryButton`); one status wording "signed in" (badge SIGNED IN shown once per card, no NEW badge, "Not used yet", summary, toasts; the tray entry of the signed-in account is enabled like its card); "Replace" everywhere for overwriting a saved sign-in; "avatar" / "photo" / ADD PHOTO; dialog buttons always upper case (`CustomMessageBox.Caps`); ADD ACCOUNT goes straight to sign-in when the signed-in account is already saved; the card tooltip only adds usage and full notes; the card menu shows F2 / Del (`MenuItem` template shows `InputGestureText`); "Switch account" heading, "More options"; compact cards get a ⋯ button; F2 edits and Delete removes the focused card; the default avatar is redrawn when the contrast theme changes (`ThemeManager.ThemeApplied`, `ProfileImageConverter.ResetDefaultAvatar`, `Account.RefreshProfileImage`).
  - Public: Clearer, more consistent wording and buttons, keyboard shortcuts for edit and delete, and fixes for frame mode, high zoom and high contrast.

### Internal
- `docs\GAME_SYNC.md`: new runbook "When Fortnite's menus change" for AI agents (collect evidence, what to change for each kind of menu change, rules that never change, validation with unit and live tests). Linked from its start-here, `docs\index.md` and `project_structure.txt`.
- Agent onboarding: new `AGENTS.md` / `CLAUDE.md` / `GEMINI.md` and `project_structure.txt` step 0 send every AI agent to the private vault's `AGENT_NOTES.md` before any work (`docs/SENSITIVE_DATA.md`, `docs/index.md`). Some background notes on the game add-on moved there; the add-on's rules are unchanged (input only through `GameInput.cs`, no randomization, no memory access).
- QA audit (2026-12-04): new `Epic-Games_Account_Switcher-Tests\QaRegressionTests.cs` with the `KnownDefect` expected-failure marker (regression guards for QA #1-#4, see ### Security / ### Fixed) and coverage for account list persistence, delete, startup cleanup, tampered/truncated backups and cancelled restore. New `developer_tools\Run-Tests.ps1` (one log per test file in `logs\`, git-ignored; the PC name, user name and profile path are replaced with placeholders, and there is no MSTest deployment folder).
- Build: `dev.cmd`, `dev_build.cmd`, `build.cmd` are one identical argument-free wrapper over `build/Bootstrap.ps1` and the C# build tool `build/RepoBuild` (configured by `build/app.json`). `Release.cmd` is gone: `build.cmd` releases (automatic patch bump, full preflight incl. green CI and leak scan, red RELEASE BLOCKED banner, draft-first SHA-256-verified publish, retention). `dev_build.cmd` now runs the tests; `dev.cmd` keeps the dev data between runs.
- New `UpdateServiceTests` (thumbprint list parsing).
- Removed dead `<exe dir>\Payload\Skin_Icons` lookups from `AccountService.NormalizeProfileImagePath` / `FindSkinByFileName` (no install or dev build has that folder; matches `SkinLibrary`).
- `AccountService.cs` (~3,000 lines) split into partial files by area: `AccountService.cs` (accounts, avatars, shared paths), `.Session.cs` (validation, INI, current account), `.Switch.cs` (Epic processes, safe moves, capture, switching), `.Registry.cs`, `.Backup.cs`. No behaviour change.
- New tests: `CacheFilterOnlyMatchesBrowserCache`, `BackupSkipsBrowserCacheAndRoundTripsUploadedPhoto`, `LegacyPerAccountAvatarCopyMapsToShippedAvatar`.
- `Epic-Games_Account_Switcher-Tests/LocalizationTests.cs` (text lookup, placeholders, case variants, account labels) and `LauncherWindowPlacementTests.cs` (window value rewriting).
- Regression safety net: `UiContractTests` (XAML handlers/commands exist, Settings layout, removed buttons stay removed, CustomMessageBox rule), `StringCoverageTests`, `SwitchingRulesTests` (launcher log, identity rules, frame lifecycle, "In use now", startup command) and `AppSmokeTests` (starts the built app in dev mode with temp data, checks it through UI Automation, exits it via the shutdown event). `developer_tools\Run-Checks.ps1`, `.githooks\pre-commit` (fast) / `pre-push` (full), `developer_tools\Install-GitHooks.ps1`; CI runs the Strings.resx check. The test project references the client (build order only) and uses WPF for UI Automation.
- Tests: `GameSyncTests` (parser on real PP-OCRv5 output, merge, compare, to-do, store) and `GameSyncAddOnTests` (watch-only rule; real OCR on a rendered Video tab via `--selftest`; add-on window starts the OCR). `Extract-Strings.ps1`, `UiContractTests` and `StringCoverageTests` include the add-on. `.gitattributes`: `*.pdiparams binary`.
- Tests: `GameSyncFileTests` (settings file built in the game's layout, bindings by action, bookkeeping dropped, two-account compare with "Game default", real files and log on this PC, log parsing); `GameSyncAddOnTests` window test now checks the file-reading window.
- Tests: `GameSyncFixTests` (fix planning and skip reasons, learned map, OCR label matching, save time from the log, `SettingsNavigator` against a simulated Fortnite menu: pop-up, tabs that moved, scrolling, toggle / choice / non-linear slider / key slot, APPLY, DON'T SAVE, refund screen stop). `GameSyncLiveTests` (opt-in `EGAS_LIVE_GAME=1`): change a toggle / slider in the real game's menu, check the file and the report detect it, put it back and check the whole file matches; full run switch → start → fix → close. `AddOn_NeverSendsInputToTheGame` replaced by `AddOn_InputOnlyThroughGameInputAndNeverDisguised`.
- CI: artifact uploads in `.github/workflows/build.yml` are kept 7 days (`retention-days: 7`) to stay within the free storage quota.
- Docs: release/build docs follow `build.cmd` (Release.cmd is gone); commands are documented only in `docs\RELEASING.md` section 2; `build\` added to the file map; solution contents, sign-in, Settings and test-workflow descriptions corrected.

## [3.1.0] - 2026-10-24
### Changed
- UI/UX audit fixes (ISSUE_01-35 except 32): restore asks before replacing accounts; close is guarded while busy; `MessageBoxVisualStyle.Danger` (safe default button); friendly error text; card "⋯" menu + shared `AccountCardContextMenu`; banners/toolbar get their own rows; Settings popup replaces the Options expander; longer, hover-pausable toast with live-region announcements; inline validation with cached duplicate checks; account writes queued off the UI thread; dark implicit styles (CheckBox, MenuItem, ScrollBar, ToolTip, PasswordBox) and new tokens; tray notices; installer window no longer steals focus; reduced-motion support; zoom capped at 175% (`App.xaml`, `MainWindow.xaml(.cs)`, `MainViewModel*.cs`, all dialogs, `AppSettings` TrayHintShown/LastBackupFolder, `AccountModel` labels, `UpdateService`).
  - Public: Clearer, safer and more accessible app: confirmations before replacing accounts, plain-language messages, easier settings and account menus.

### Fixed
- Unreadable `accounts.json` no longer looks like "no accounts": `AccountService.GetAccounts` keeps a `accounts.json.unreadable_<time>` copy (or blocks `SaveAccounts` if no copy can be made), `TakeAccountsLoadProblem` + `MainViewModel.ShowAccountsLoadProblem` explain it and offer Restore.
  - Public: If your saved account list gets damaged, the app now tells you, keeps a copy, and offers to restore a backup instead of starting empty.
- `CaptureCurrentAccount` asks "Replace saved account?" before closing Epic Games Launcher; Cancel returns no error. Capture/exchange failures use plain-language messages (technical detail logged only).
  - Public: Cancelling "replace saved account" no longer closes Epic Games Launcher or shows an error, and save errors are easier to understand.
- Launching the app while it is hidden in the notification area now shows the running window (`App` show-request event `Local\EpicGamesAccountSwitcher.ShowRequest`, `MainWindow.ShowFromOtherInstance`).
  - Public: Opening the app again while it runs in the notification area now brings its window back.
- Add/Edit Account, Choose Avatar and Backup Password dialogs can be dragged, are capped to the screen and scroll (`DialogWindowHelper`); the avatar grid wraps at 4 per row.
  - Public: Dialogs can be moved and always fit on the screen, also on small or high-scaling displays.
- The sign-in window's temporary browser profile (Epic cookies) is erased on close and swept at startup (`EmbeddedLoginWindow.CleanupLeftoverProfiles`).
  - Public: Signing in to add an account no longer leaves sign-in data behind on your PC.
- A failed capture reopens the form with the entered details ("Try Again"); Edit confirms only after the file write succeeds and reverts on failure.
  - Public: If saving an account fails, what you typed is kept, and edits are only reported as saved when they really are.
- ADD SIGNED-IN ACCOUNT without a detected login asks "Sign In Here / Open Epic Games Launcher / Cancel" instead of silently opening the web sign-in.
  - Public: Adding an account when nobody is signed in to Epic now explains your options first.
- A successful switch shows "Switched to X" for a moment before the window minimizes.
  - Public: You now see a confirmation after switching accounts.
- Frame mode gets SETTINGS, "Save signed-in account" and "Update available" buttons; Ctrl+wheel zoom only affects the normal layout.
  - Public: The experimental frame mode now shows settings, update and save-account options.
- Cards show one status badge and one "Last used" line (usage bar and counts moved to the tooltip); relative times refresh every minute and use the Windows regional date/time format; skip-version toast says Settings.
  - Public: Account cards are tidier, and "last used" times stay current and follow your regional format.
- Launcher frame (`LauncherFrameController.cs`): follows the launcher through `SetWinEventHook` (global EVENT_OBJECT_SHOW + launcher-process move/minimize/hide/destroy events) with the 250 ms timer only as fallback; enter delay 1 s -> 300 ms; positions/stacks the frame with one `SetWindowPos` in device pixels and restores the saved pixel rect on exit; dragging/resizing the frame moves/resizes the launcher (`WM_MOVING`/`WM_SIZING`, async `SetWindowPos`); fade + side-card slide transitions (`MainWindow.FadeWindow`/`PlayFrameEnter`), skipped when Windows animations are off.
  - Public: Frame mode now follows Epic Games Launcher instantly, moves together with it as one window, and opens and closes with a smooth fade.

### Internal
- Docs audit: `project_structure.txt` gains runtime prerequisites (WebView2), `.sln`/`README.md` rows, dev.cmd side effects, App named events, Settings popup wording, new data-model paths, section 7 command line; installer status line compressed. `docs/RELEASING.md`: SETTINGS path, dev.cmd modes and side effects.

## [3.0.0] - 2026-10-16
### Security
- Installer no longer runs elevated code from the user-writable %TEMP%: `SingleFilePacker` is now `asInvoker`, verifies a SHA-256 of its embedded payload, extracts to `%ProgramFiles%\Epic-Games_Account_Switcher_Setup_*` when elevated, and removes it itself after the child exits. All `.bat` files in %TEMP% were replaced by an inline, tamper-proof `cmd /c` command restricted to our own folders (`App.xaml.cs`, `SingleFilePacker/Program.cs`, `app.manifest`).
  - Public: Setup is hardened so other programs on your PC can no longer interfere with it while it runs with administrator rights.
- Code signing with a free self-signed certificate (`ssl-certificate/`); builds pin the certificate thumbprint (`Directory.Build.props` -> `AssemblyMetadata("SigningThumbprint")`) and the updater checks `WinVerifyTrust` + signer thumbprint (`UpdateService.VerifySignature`).
  - Public: The app and installer are now digitally signed, and updates are only accepted when the signature matches.
- Every release publishes `Epic-Games_Account_Switcher.exe.sha256`; `Build.cmd` generates it.
  - Public: Each download now comes with a checksum so you can confirm the file is genuine.

### Added
- In-app updater (`Globals/UpdateService.cs`, `MainViewModel.Updates.cs`, banner in `MainWindow.xaml`): GitHub Releases check at startup (max once per 24h, 10s timeout, silent offline) plus OPTIONS -> "Check for updates now"; banner with Update now / Later / Skip version / What's new; download only on click, resumable reuse of verified downloads, free-space check, SHA-256 + signature verification, install only after explicit confirmation using `--update` mode.
  - Public: The app now tells you when a new version is out and can update itself in one click, only when you choose to.
- Experimental "launcher frame" (`LauncherFrameController.cs`, `MainViewModel.LauncherFrame.cs`): opt-in OPTIONS checkbox; the window wraps around the Epic Games Launcher with compact cards on both sides, restores the normal layout when the launcher closes.
  - Public: Try the new experimental frame mode that wraps the switcher around the Epic Games Launcher with your accounts on both sides.
- Graceful shutdown handshake: named event `Local\EpicGamesAccountSwitcher.ShutdownRequest`; the app finishes any running switch (`SessionOperationLock`) before exiting (`App.StartShutdownListener`, `RequestRunningAppsToExit`).
  - Public: Setup now waits for an account switch in progress to finish before closing the app.
- Version shown in the title bar (`MainViewModel.AppVersionLabel`).
  - Public: The app now shows its version number in the title bar.
- `AccountService.VerifyBackupFile` proves a backup decrypts and contains `accounts.json`.
  - Public: -

### Changed
- Versioning moved to SemVer 3.0.0 with a single source of truth (`Directory.Build.props` VersionPrefix -> assembly/file/product version of every project); `Globals.Version` now reads `AppVersion.Current`. Legacy calendar versions compare as older (`Globals/AppVersion.cs`).
  - Public: Version numbers now follow the standard format, starting with 3.0.0.
- Installer rewritten as two phases (`App.xaml.cs`): user phase (decisions, verified backup, user data, per-user cleanup) and elevated machine phase (staged copy to `*.new_*`, swap via `Directory.Move`, rollback on failure, uninstall registry entry, all-users shortcuts). Free-space check, payload size verification, `.pdb`/`payload.zip` no longer installed.
  - Public: Updates are now all-or-nothing: if anything goes wrong, your previous version keeps working.
- Downgrade guard: setup compares installed vs. setup version and requires explicit confirmation to install an older version (`RunUserPhase`, `RunMachinePhase`).
  - Public: Setup now warns you before replacing a newer version with an older one.
- Setup only says a backup exists after verifying it; Clean Install with a failed backup requires an explicit second choice. Automatic backups in Downloads are rotated (newest 3 kept) and only made when accounts exist.
  - Public: Setup now double-checks its safety backup and will never delete your accounts if the backup failed without asking you first.
- Uninstall keeps saved accounts by default ("Remove App, Keep My Accounts"); deleting accounts needs a second confirmation and makes a verified backup first. `UninstallString` no longer contains `--confirmed`/`--user-data`.
  - Public: Uninstalling no longer deletes your saved accounts unless you ask for it, and a backup is made first.
- Standard-user installs: user data operations run in the signed-in user's context; elevation only for Program Files/HKLM (`--stage2`, `--bootstrapper`).
  - Public: Installing from a standard Windows account now keeps your accounts in your own profile.
- `Build.cmd`: runs tests, strips debug symbols, signs, embeds payload hash, fails on missing payload, writes SHA-256; `dev_build.cmd` now wraps `Build.cmd --dev`; new `Release.cmd` (clean-tree check, version bump, notes promotion, annotated tag, `gh release create`).
  - Public: -
- README download link now always points to the latest release.
  - Public: -

### Fixed
- `IsMsiBusy` no longer treats the mere existence of `UpdateExeVolatile` as "busy" (checks `Flags`).
  - Public: Fixed setup sometimes refusing to run with a "System Busy" message.
- `Globals.InstalledToProgramFiles` only matches the real install folder (not setup staging folders).
  - Public: -

### Internal
- `.gitattributes`: CRLF enforced for `.cmd/.bat/.ps1`. `.gitignore`: private keys and payload artifacts. Docs: `docs/RELEASING.md`, `docs/CHANGELOG.md`, `docs/index.md`, updated `project_structure.txt`.
- Tests for `AppVersion` comparison (`Epic-Games_Account_Switcher-Tests/AppVersionTests.cs`).

# Game Settings Compare (#10, beta add-on)

Compares the Fortnite settings of every saved account, lists only what differs, and after the user approves the list changes those settings in the game itself, account by account. Fully automatic apart from that approval. Separate add-on app: `Epic-Games_Account_Switcher-GameSync\`.

## Start here (for agents)
- **User says Fortnite's menus changed (new season / chapter / version)?** Follow "When Fortnite's menus change: maintenance runbook" below. This is expected, recurring maintenance.
- **Call flow and dependencies, step by step:** `docs\GAME_SYNC_FLOW.md`. Private data (none of it in this repo): `docs\SENSITIVE_DATA.md`.
- **No AI decides anything.** There is no language model and no learning network that makes choices. The only neural networks are two small OCR models that turn screenshots into text (below). Every decision (what differs, what the target is, which row to click, whether a change worked) is plain C# rules, unit-tested.
- **Ground truth is the settings file, never the screen.** The screen is only used to find where to click; success is always checked by decoding `ClientSettings.Sav` after the game saves.
- **Entry points:** window → `GameSyncViewModel` (commands Refresh, FixInGame / StartFix / CancelFix, GuideMe); engine → `FortniteFixer.RunAsync` → `FortniteRefresher.OpenGameAsync` → `FixInGame` → `DoBatch` → `SettingsNavigator` → `LiveGameScreen` (OCR + `GameInput`).
- **Logs:** app log `C:\ProgramData\Epic-Games_Account_Switcher\Epic-Games_Account_Switcher.log` (lines `[GAMESYNC] fix: …`, one per click plus `<key> file <before> -> <after> (wanted <to>)`); Fortnite's log `%LOCALAPPDATA%\FortniteGame\Saved\Logs\FortniteGame.log` (timestamps are UTC); stop screenshots `%LOCALAPPDATA%\EpicAccountSwitcher\GameSync\fix-stopped-*.png`; learned map `%LOCALAPPDATA%\EpicAccountSwitcher\GameSync\ingame-map.json`.
- **Run the live tests** (Fortnite open in the lobby, PC unlocked, hands off): `$env:EGAS_LIVE_GAME='1'; dotnet test Epic-Games_Account_Switcher-Tests --filter "FullyQualifiedName~Live_ToggleInMenu|FullyQualifiedName~Live_SliderInMenu"`. Full run (Fortnite closed): also set `$env:EGAS_LIVE_ACCOUNT='<saved account id>'` and filter `Live_FullRun`. Last verified on the real game 2026-12-04 (toggle, slider, full run all passed; files back as before).
- **Never** stop Fortnite with a kill while it may be saving; the app closes it with `CloseMainWindow` and only kills after 60 s.

## What is installed (models and libraries)
| Item | Name / version | Size | Purpose |
| :--- | :--- | :--- | :--- |
| Text detector | PaddleOCR **PP-OCRv5 mobile det** (`Models\det\inference.*`) | ~5 MB | Finds *where* text is on a screenshot (boxes around words). |
| Text reader | PaddleOCR **en_PP-OCRv5_mobile_rec** (`Models\rec\inference.*`) | ~8 MB | Reads the letters inside each box (English). |
| Gear picture | `Models\ui\gear.png` (52×52 crop of the 2026 menu at 2560×1440) | 2 KB | Template image to find the Settings gear (OpenCV template match, score ≥ 0.8, scaled by window height / 1440). Not a neural network. |
| OCR engine | NuGet `Sdcb.PaddleOCR` 3.3.1 + `Sdcb.PaddleInference.runtime.win64.mkl` 3.3.1.70 | ~290 MB of DLLs (`paddle_inference_c`, `mklml`, `mkldnn`, `phi`, …) | Runs the two models on the CPU (oneDNN, 2 threads). No GPU, no internet. |
| Image library | NuGet `OpenCvSharp4.runtime.win` 4.14 | ~70 MB | Image conversion and the gear template match. |
Both models are Apache-2.0, taken from `Sdcb.PaddleOCR.Models.LocalV5` (only det + English rec, 13 MB instead of 116 MB). Angle classification and rotated text are off. The whole add-on folder is about 360 MB, almost all of it the runtime DLLs. `OcrReader.cs` loads the models; `GameCapture.cs` takes the screenshot (window capture, `LooksBlack` check).

## Measured screen map (2560×1440, 2026 menus; fractions of the game window)
- Lobby avatar (opens the side menu) `0.943, 0.063`. Side menu proof texts: "Just you", "Not in a game yet", "Invite only", "YOU". Icon row at y≈0.066: chat 0.749, **gear 0.8115**, ☰ 0.874, X 0.9417 (☰ leads to Exit: never click blind). The Discover page shows "ESC GO TO LOBBY" and ignores the avatar.
- Settings tabs: icons at y 0.045, x = 0.25 + 0.05·index (`InGameFix.Tabs` order); the tab title is read at y≈0.095. ACCOUNT AND PRIVACY (last) is never opened.
- Rows: unfocused labels x≈0.33–0.35, values 0.515; after clicking a row the layout shifts: labels x≈0.17–0.2, values ≈0.412.
- Arrows: value x −0.0967 / +0.0963; options wrap around. OCR reads the arrows as "<" and "1" (ignored by `IsArrow`).
- Slider bar: value x −0.1073 … +0.1088 (~553 px). Targeting Sensitivity is linear, ~0.18 % per pixel; mouse X/Y sensitivity is not linear. Arrow keys and the wheel do not move sliders (the wheel scrolls the list).
- Key boxes: slot 1 x 0.369, slot 2 x 0.4313; first click focuses the row, the next opens "Press Any Key"; the X button clears both slots.
- APPLY bottom bar (y ≥ 0.88; OCR often reads "A APPLY"); leaving with changes shows "SETTINGS CHANGED" → SAVE / DON'T SAVE.
- Scales (screen = file × scale): MouseSensitivityX/Y × 400, TargetingSlow / ScopedSlow × 100 (`InGameFix` seeds; others learned).

## Lessons from the live runs (2026-12-04)
- The launcher's "current account" can differ from the account the game is signed in to: always take the game's account from its log (`FortniteLog.Parse().AccountId`). The fixer refuses otherwise.
- A save that was requested before APPLY can finish after it and still hold the old values: only a "settings save was requested" at/after APPLY followed by "finished saving" counts (`SaveFinishedAfter`), then wait for the file's write time.
- A blind click where the gear "should" be once hit the menu that quits the game: always confirm the side menu by its text and find the gear by picture.
- One game session ignored all injected input; later sessions accepted it. The app stops ("did not react") and never tries to get around it.
- Locking Windows blacks out capture: `GameCapture.IsScreenLocked` stops at once.

## Where the settings come from
- **Per account:** `%LOCALAPPDATA%\FortniteGame\Saved\Cloud\<Epic account id>\ClientSettings.Sav`. Fortnite keeps this local copy in step with the account's copy on Epic's servers: at sign-in it compares the two and downloads the newer one (its log says "Local file hash matches cloud header" or "Local file cache updated"). It holds keyboard and controller bindings, sensitivity, HUD, audio, game options and the settings of other modes.
- **Not encrypted:** `ECFD` + 3 × uint32 (version, flag, uncompressed size) + a zlib stream of Unreal 5.4 tagged properties (name, type tree, size, flags, value; ends with `None`). The game only stores settings that were changed: a setting missing from a file is at its game default.
- **Per PC, not compared:** Video settings live in `%LOCALAPPDATA%\FortniteGame\Saved\Config\WindowsClient\GameUserSettings.ini`, shared by every account on the PC.

## Non-negotiable rules
- **Read only.** The add-on never writes the game's files (Fortnite replaces local edits with the cloud copy anyway) and never sends anything to Epic's servers.
- **Input only to fix approved settings, only through `GameInput.cs`.** Reading and refreshing never send input. FIX IN GAME clicks and presses keys in Fortnite's settings menus, by the user's decision (2026-12-04). No memory access, ever. `GameSyncAddOnTests.AddOn_InputOnlyThroughGameInputAndNeverDisguised` enforces both.
- **Plain input.** Fixed timings and positions; no randomization, ever (also enforced by that test).
- **Look before every click.** The navigator reads the screen (local OCR) before each action and only clicks what it has just recognised. It never clicks text such as purchase, refund, buy, delete, sign out or V-Bucks (`InGameFix.Denylist`), stops when such text shows on a settings screen, and never opens the ACCOUNT AND PRIVACY tab. Changes it did not apply are dropped with DON'T SAVE, never saved.
- **Removable.** The switcher shows the Settings entry only when `AddOns\GameSync\Epic-Games_Account_Switcher-GameSync.exe` exists next to it. The add-on runs as its own process.

## How it works
1. On open, the add-on reads every saved account's file (`Core\ClientSettingsFile`) and compares them (`Core\SettingsCompare`). Missing settings count as "Game default".
2. **REFRESH FROM FORTNITE** (`FortniteRefresher`), for each ticked account: switch the launcher with the switcher's own code (`AccountService.SwitchToAccount` + `WaitForLaunchedAccountAsync`), start Fortnite (`com.epicgames.launcher://apps/<namespace>:<item>:Fortnite?action=launch&silent=true`, from the launcher's install manifest), wait until Fortnite's log (`Core\FortniteLog`) shows this run signed in to that account and finished `DownloadingClientSettings`, let any settings save finish, close the game, next account. At the end the account signed in before is put back. Refuses to start while Fortnite is running.
3. While it runs, the add-on holds the `ExternalAutomation` signal (a named mutex). The switcher then treats launcher restarts as planned (frame mode does not exit), starts no switch of its own and asks nothing about new sign-ins.
4. The report lists only settings that differ, grouped by the game's tabs (in the game's order, with counts, fold / unfold). Each row says the change itself: "Main, Alt: Off → On" (`SettingsCompare.ChangeLine`); ⓘ shows every account's value and a "Use this value" list. Target (`SettingsCompare.TargetOf`): a value picked on the row, else "Make all accounts" (above the list: the most common value, the default, or "like <account>"), else nothing and the row asks for a value (a tie, or the chosen account has no value). IGNORE hides a setting for good (`IgnoredSettings`, `ignored-settings.json`); it moves to a folded "Ignored" group with SHOW AGAIN. Accounts read more than 3 days ago are shown amber with "refresh first" (`Freshness`). A 1 REFRESH → 2 REVIEW → 3 FIX header marks the step the user is on; only that step's button is green. Where the game's row is known (built in or learned while fixing) the report uses the game's own tab and row name, shows sliders as the game does ("0.0025 (1.0% in game)"), and replaces "Game default" with the learned default value so equal settings stop showing as different.
5. **GUIDE ME** lists what to change by hand on the signed-in account. The list re-reads that account's file every 5 s, so items tick off as Fortnite saves them.
6. **FIX IN GAME** (`FortniteFixer`) shows the plan first (per account: how many changes and which, the time it takes, hands off the mouse and keyboard, the stop key, the safety timer) and starts only on START. Then, for each ticked account that needs changes:
   1. switch, start Fortnite and wait for its settings (same steps as the refresh);
   2. `InGameFix.Plan` turns each approved item into a screen step: tab, row, kind (toggle, choice, number or slider, key) and target. Items that clicking cannot do are listed with the reason (controller buttons, other modes, layouts, mouse buttons, removing a key, unknown defaults);
   3. `SettingsNavigator`: dismiss lobby pop-ups (and leave the Discover page with GO TO LOBBY), open the menu (avatar), check the side menu is really open (its party text), find the gear by its picture (`Models\ui\gear.png`, never a fixed spot: the icon next to it opens a menu with Exit) → Settings, pick the tab by its title, scroll to the row by its label, click it, then use the < > arrows, click along the slider until the shown value is right, or click a key box and press the key. Then APPLY;
   4. Fortnite saves after APPLY, at once or about 20 s later (log: "settings save was requested" then "Client settings finished saving"). The fixer only counts a save that was asked for after its APPLY (`FortniteLog.SaveFinishedAfter`), waits for the file on disk, reads the account's file again and checks every change (if one does not match it waits once more for a second save before putting it back). Before it starts it checks Fortnite is signed in to that account (its own log), so changes are always checked in the right file. A change that did not come out right is put back on screen and applied again;
   5. close the game, next account; at the end switch back to the account signed in before. The results list each item with an icon and colour (✓ changed, = already right, ↺ put back, ✗ failed or not found, – skipped) and the reason, problems first. RETRY FAILED runs only the failed, not found and put-back items again.
7. **UNDO LAST FIX** puts back what the last fix changed, through the game like a fix (`LastFix`, `last-fix.json`: account, setting, value before and after). A setting changed again since then is left alone. A new fix replaces the record; an undo removes what it put back.
- During any run: progress in the window (account x of y, the current step, %, time left, and Waiting / Working… / Done / Failed per account; `RunProgress`, `ProgressTracker`) and a small status panel at the top center of the game (`StatusOverlay`, user decision 2026-12-05): click-through, never takes focus, sends nothing to the game. It is excluded from screen capture (`SetWindowDisplayAffinity`, `WDA_EXCLUDEFROMCAPTURE`) so the add-on's own screen reading never sees it; if Windows refuses that, the panel stays off while fixing. Check: `--overlay-demo <seconds> [visible]` (exit code 0 = as expected).
- The PC and screen are kept awake during a run (`KeepAwake`), under a safety timer (`SafetyTimer`: 15 minutes per account + 30 seconds per change + 5 minutes). When it runs out the run stops safely (close Fortnite, switch back) and sleep is allowed again; after 5 more minutes sleep is allowed even if stopping hangs. Closing the window always ends keep-awake.
- When a run ends by itself (finished, failed, stopped by the safety timer): a Windows sound, a Windows notification and a flashing taskbar button (`DoneAlert`). Not after the user stopped it.
- Cut-off run (app killed, crash, power cut): `run-in-progress.json` (`RunState`) holds the starting account while a run is busy. At the next open, if Fortnite is still running or another account is signed in, a banner offers CLOSE FORTNITE / SWITCH BACK TO <account> (or DISMISS).
- Stopping: STOP in the window, or **Ctrl+Alt+End** while the game is in front (a Windows hot key the add-on only listens to; registered only while a run is busy). Closing the window during a run asks STOP AND CLOSE / KEEP RUNNING; STOP AND CLOSE waits until the run has switched back, then closes. A second launch of the add-on brings the open window to the front.
- Ticked settings with no value to aim at (no majority, or the "like" account has no value) and nothing picked are skipped; the plan and the guide say so.

## Keeping up with new seasons
- Rows are found by their label on screen, not by fixed positions. Tabs are found by their title; when a season adds or moves a tab, the navigator tries the neighbouring places.
- A setting whose row is not known yet is matched by the words of its internal name (`InGameFix.HintScore`: "Inverted Pitch For Fighters Mouse" fits "Invert Fighter Mouse Controls"). Such a row is changed alone and applied alone. If the file shows a different setting changed, the row is put back and remembered as wrong.
- Rows that worked, slider scales (the shown % ÷ the file value) and game defaults (the value at which the file drops the setting) are stored in `<user data>\GameSync\ingame-map.json`, so later runs go straight to them.
- When the screen is not what was expected, fixing stops for that account and a screenshot is saved as `<user data>\GameSync\fix-stopped-*.png`.
- `--fix-here <folder> <key> <from> <to>` runs the real fixer for one setting on the game that is open now; `--fix-account <folder> <account id> <key> <to>` runs the whole FIX IN GAME flow for one setting (switch, start, fix, check, close, switch back). Both log to `<folder>`; used by the live tests.
- `--probe <folder> <steps>` (Debug add-on) captures screens with their OCR text and runs single clicks / keys, for re-measuring the menus when Epic redesigns them.

## When Fortnite's menus change: maintenance runbook (for AI agents)
Expect this regularly. Every new season, chapter or game version, the user may say something like "the menus changed", "FIX IN GAME stopped", "a setting is missing" or "there is a new setting". This is normal maintenance, not a bug hunt. Follow these steps in order. Small changes (a moved row, a renamed label) usually need no code at all, because the add-on finds rows by their label and learns them. Code changes are needed only when the layout itself, the settings file or the game changes.

**1. Collect evidence first (read only, never guess):**
- App log `[GAMESYNC] fix:` lines (path under "Start here"): the last screen text read and the step that stopped.
- `fix-stopped-*.png` screenshots, and `ingame-map.json` (learned rows, scales and defaults).
- Ask the user for what you cannot see: which setting failed, and a screenshot of the new Settings screen if there is none.
- With the user's go-ahead (it takes over the mouse and keyboard; Fortnite open, PC unlocked, hands off), map the new menus with `--probe <folder> focus shot lobby clicktext <tab title> shot tab …`. Each `shot` saves a PNG and the OCR boxes as JSON.

**2. Classify the change, then fix only that part:**

| What changed | Where to change it |
| :--- | :--- |
| A row moved within its tab | Nothing: rows are found by label. Confirm with a live test. |
| A row was renamed | Built-in rows in `InGameFix` (`Seeds`, `ActionRows`, `GameRow`). Stale learned entries are marked wrong and re-learned on their own. |
| A tab was added, removed or reordered | `InGameFix.Tabs` order; `SettingsNavigator` tab constants (`TabY`, `FirstTabX`, `TabStep`); the screen map above. |
| A new setting | It shows in the report automatically (it comes from the file). In game it is matched by its internal name (`HintScore`). If that fails, add a built-in row and, for sliders, a scale seed. |
| A setting was dropped | It stops appearing in the file; remove its built-in row and seed. Never delete the user's `ingame-map.json`: stale rows are skipped or re-learned. |
| A new value kind (a new kind of control) or a changed slider scale | `SettingsNavigator` (how to set it) and the `InGameFix` scale seeds. |
| Positions or layout moved (avatar, gear, arrows, slider bar, key slots, APPLY) | Re-measure with `--probe`, then update the `SettingsNavigator` constants (`AvatarX/Y`, `GearX/Y`, `ArrowLeft/Right`, `BarLeft/Right`, `KeySlot1X/2X`), the screen map above with its date, and `Models\ui\gear.png` if the gear icon changed (a new crop at 2560×1440). |
| New risky text on settings screens (purchase, account, sign-out wording) | Add it to `InGameFix.Denylist`. Only ever add to it. |
| Settings file format changed (compare shows "Not read" or errors) | `Core\ClientSettingsFile.cs` and its fixture in `GameSyncFileTests`. |
| Log lines changed (wrong account, never sees "saved") | `Core\FortniteLog.cs` and its tests. |
| A new game or major version (new folders, file names, launcher link) | Paths in `ClientSettingsFile.PathFor`, `FortniteLog` and `FortniteRefresher`. Treat it as a new feature: confirm the plan with the user first. |

**3. Rules that never change while adapting:**
- All input goes only through `GameInput.cs`, with no randomization and no memory access (rule 17).
- Never click blind on a fixed position.
- Never weaken the stop conditions (unknown screen, risky text, no save, the game not reacting) just to get past a new screen. If the game ignores input, report it; never work around it.
- Ground truth stays the settings file.

**4. Validate before saying done:**
- Update the simulated game in `GameSyncFixTests` to the new layout. The navigator tests must cover the new tab, row or value kind, and the stop-on-risky-text test must still pass.
- Run `developer_tools\Run-Checks.ps1`: all green.
- Run the live tests (see "Start here"; the user's OK is needed because they take over the mouse and keyboard). Toggle and slider must pass on the open game, then one `Live_FullRun` for a saved account. They pass only if the whole settings file ends up as it was.
- Update this file: the screen map date, "Last verified on the real game <date>", and anything learned under "Lessons". Add a `docs\changes.md` entry.
- Tell the user what changed, what was verified live, and what was not. Ask them to watch the first real FIX IN GAME run.

## Limits (beta)
- Labels come from the file's internal names ("Auto Pickup Weapons Console PC"), not always the exact words in the game's menus.
- A setting at its game default in one account and set to the same value in another shows as a difference ("Game default" vs the value): the game does not store defaults.
- About 1–2 minutes per account for a refresh (game start and sign-in); fixing adds about 30 s per APPLY (the game's save delay).
- If the game stops reacting to the app's clicks and keys (seen once on 2026-12-04, in a new game session), fixing stops with "the game did not react" and changes nothing. The app never tries to get around that.
- Windows must stay unlocked while fixing runs (lock screen / screen saver stops it straight away).
- Fixing is measured on a 16:9 game window (2560×1440, English menus). Other aspect ratios or languages may not be recognised; the navigator then stops without clicking.
- Keyboard bindings: only the "all modes" bindings, keyboard keys in slot 1 / 2. A key already used by another action makes the game ask a question; the fixer never answers it and drops the change.
- Sliders are set by clicking the bar, one screen pixel at a time. One pixel can move a value by more than the shown decimal (Targeting / Scope Sensitivity: about 0.18 % a pixel at 2560 wide), so the fixer settles on the closest value the bar can show, for example 55.1 % for 55.0 % (0.001 in the file). Arrow keys and the mouse wheel do not move the slider.
- Uses local OCR (PaddleOCR PP-OCRv5 on the CPU: 13 MB of models plus about 350 MB of runtime DLLs). **Not in the installer**: Debug builds copy the add-on to `AddOns\GameSync`.
- The status panel is hidden from all screen capture, so screen recordings and screenshots do not show it either. Over a game in exclusive Fullscreen no window can show; use Windowed Fullscreen to see it.

## Files
| Path | Purpose |
| :--- | :--- |
| `Core\ClientSettingsFile.cs` | Decodes `ClientSettings.Sav`, turns it into report rows (bindings keyed by action, bookkeeping dropped), "Game default" filling. Pure, unit-tested. |
| `Core\FortniteLog.cs` | Fortnite's log: run start time, signed-in account, settings loaded / saving. Pure, unit-tested. |
| `Core\SettingsCompare.cs` | Readings, compare (majority / no majority), to-do list. Pure, unit-tested. |
| `FortniteRefresher.cs` | The automatic switch → start → wait → close loop (`OpenGameAsync` is shared with fixing). |
| `Core\InGameFix.cs` | Approved items → screen steps, label / value matching, denylist, learned map (`ingame-map.json`). Pure, unit-tested. |
| `Core\SettingsNavigator.cs` | Lobby, menu, tabs, rows, arrows, slider, key boxes, APPLY, DON'T SAVE, through `IGameScreen`. Unit-tested against a simulated game. |
| `FortniteFixer.cs` | Fix in game, account by account: plan, navigate, check in the file, put back what did not come out right. |
| `LiveGameScreen.cs` | The real game for the navigator: capture + OCR to read, `GameInput` to act. |
| `GameInput.cs` | The only code that sends keys, clicks and scrolling to the game. |
| `Probe.cs` | Developer tool `--probe` for measuring the menus. |
| `GameSyncWindow.xaml(.cs)`, `GameSyncViewModel.cs` | Steps header, status and progress, accounts (tick to include, age, run state), grouped differences, plan, results, guide, recovery banner. |
| `Core\RunRecords.cs` | Record files (`ignored-settings.json`, `run-in-progress.json`, `last-fix.json`), safety timer, reading age, progress. Pure, unit-tested. |
| `StatusOverlay.cs` | The status panel at the top center of the game (click-through, hidden from capture); `--overlay-demo`. |
| `KeepAwake.cs`, `DoneAlert.cs` | Keep the PC awake during a run; sound + notification + taskbar flash when it ends. |
| `..\Epic-Games_Account_Switcher-Globals\ExternalAutomation.cs` | Cross-process "automation running" signal the switcher respects. |
| `GameCapture.cs`, `OcrReader.cs`, `Models\` | Screen capture of the game window and local OCR (used by fixing and `--probe`). |
| `Core\VideoTabParser.cs`, `Core\ReadingStore.cs`, `WatchService.cs`, `ArrowOverlay.cs`, `SelfTest.cs` | Earlier Video-tab screen reader (unused by the window). |

## Tests
- `GameSyncFileTests`: a settings file built in the game's layout (every value kind, bindings by action, bookkeeping dropped, garbage rejected), two-account compare with "Game default", the real files and log on this PC (Inconclusive where Fortnite was never played), log parsing (open time, account, loaded / failed / saving, older run never counts).
- `GameSyncTests`: parser, merge, compare, to-do, store.
- `GameSyncRunTests`: "make all like" targets, the change line, ignored settings, the cut-off-run record, undo of the last fix, safety timer, reading age, progress that never goes back.
- `GameSyncFixTests`: planning (steps, skip reasons, learned rows / scales / defaults), OCR label matching (cut-off and misread labels, finding a row by internal name), save time from the log, and the navigator against a simulated game: lobby pop-up → menu → tab (also after tabs moved) → scroll → toggle / choice / non-linear slider / key slot → APPLY, choices put back when no option fits, DON'T SAVE when leaving, stop on a refund screen without clicking, never the account tab.
- `GameSyncLiveTests` (category LiveGame, opt-in with `EGAS_LIVE_GAME=1`; they take over the mouse and keyboard): change a value in the real game's menu, check that the app reads it from the file and the compare report lists it, put it back, and check the whole settings file is as before. Toggle and slider on the open game (`--fix-here`); the full run with `EGAS_LIVE_ACCOUNT=<id>` and Fortnite closed (`--fix-account`).
- `GameSyncAddOnTests`: input only through `GameInput.cs` and no randomization; real OCR on a rendered Video tab (`--selftest`); the window opens, reads the files and shows its buttons. The last two are category Smoke (pre-push) and need a Debug build.

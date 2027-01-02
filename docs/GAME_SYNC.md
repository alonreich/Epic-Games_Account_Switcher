# Game Settings Compare (#10)

Compares the Fortnite settings of every saved account, lists only what differs, and after the user approves the list changes those settings in the game itself, account by account. Fully automatic apart from that approval. Separate app installed with the switcher: `Epic-Games_Account_Switcher-GameSync\`.

## Start here (for agents)
- **User says Fortnite's menus changed (new season / chapter / version)?** Follow "When Fortnite's menus change: maintenance runbook" below. This is expected, recurring maintenance.
- **Call flow and dependencies, step by step:** `docs\GAME_SYNC_FLOW.md`. Private data (none of it in this repo): `docs\SENSITIVE_DATA.md`.
- **No AI decides anything.** There is no language model and no learning network that makes choices. The only neural networks are two small OCR models that turn screenshots into text (below). Every decision (what differs, what the target is, which row to click, whether a change worked) is plain C# rules, unit-tested.
- **Ground truth is the settings file, never the screen.** The screen is only used to find where to click; success is always checked by decoding `ClientSettings.Sav` after the game saves.
- **Entry points:** window → `GameSyncViewModel` (commands Refresh, FixInGame / StartFix / CancelFix, GuideMe); My settings → `GameSyncViewModel.Sets.cs` (`FixToSetsCommand` → `SetWork` → the same plan and StartFix); engine → `FortniteFixer.RunAsync` → `FortniteRefresher.OpenGameAsync` → `FixInGame` → `DoBatch` → `SettingsNavigator` → `LiveGameScreen` (OCR + `GameInput`).
- **Logs:** app log `C:\ProgramData\Epic-Games_Account_Switcher\Epic-Games_Account_Switcher.log` (lines `[GAMESYNC] fix: …`, one per click plus `<key> file <before> -> <after> (wanted <to>)`); Fortnite's log `%LOCALAPPDATA%\FortniteGame\Saved\Logs\FortniteGame.log` (timestamps are UTC); stop screenshots `%LOCALAPPDATA%\EpicAccountSwitcher\GameSync\fix-stopped-*.png`; learned map `%LOCALAPPDATA%\EpicAccountSwitcher\GameSync\ingame-map.json`.
- **Run the live tests** (Fortnite open in the lobby, PC unlocked, hands off): `$env:EGAS_LIVE_GAME='1'; dotnet test Epic-Games_Account_Switcher-Tests --filter "FullyQualifiedName~Live_ToggleInMenu|FullyQualifiedName~Live_SliderInMenu"`. Full run (Fortnite closed): also set `$env:EGAS_LIVE_ACCOUNT='<saved account id>'` and filter `Live_FullRun`. Last verified on the real game 2026-12-07 (Fortnite Release-44.00, 1920×1080: toggle and slider passed; at 2560×1440 a Battle Royale key was set in box 2 and then removed with clear-and-set, both checked in the file; the full run was last verified 2026-12-04). Not verified live yet: a FIX run to My settings sets across several accounts.
- **Never** stop Fortnite with a kill while it may be saving; the app closes it with `CloseMainWindow` and only kills after 60 s.

## What is installed (models and libraries)
| Item | Name / version | Size | Purpose |
| :--- | :--- | :--- | :--- |
| Text detector | PaddleOCR **PP-OCRv5 mobile det** (`Models\det\inference.*`) | ~5 MB | Finds *where* text is on a screenshot (boxes around words). |
| Text reader | PaddleOCR **en_PP-OCRv5_mobile_rec** (`Models\rec\inference.*`) | ~8 MB | Reads the letters inside each box (English). |
| Gear picture | `Models\ui\gear.png` (52×52 crop of the 2026 menu at 2560×1440) | 2 KB | Template image to find the Settings gear (OpenCV template match, score ≥ 0.8, scaled by window height / 1440). Not a neural network. |
| OCR engine | NuGet `Sdcb.PaddleOCR` 3.3.1 + `Sdcb.PaddleInference.runtime.win64.mkl` 3.3.1.70 | ~290 MB of DLLs (`paddle_inference_c`, `mklml`, `mkldnn`, `phi`, …) | Runs the two models on the CPU (oneDNN, 2 threads). No GPU, no internet. |
| Image library | NuGet `OpenCvSharp4.runtime.win` 4.14 | ~70 MB | Image conversion and the gear template match. |
Both models are Apache-2.0, taken from `Sdcb.PaddleOCR.Models.LocalV5` (only det + English rec, 13 MB instead of 116 MB). Angle classification and rotated text are off. The whole add-on folder is about 520 MB (measured 2026-12-07), almost all of it the OCR runtime DLLs and the add-on's own .NET runtime. `OcrReader.cs` loads the models; `GameCapture.cs` takes the screenshot (window capture, `LooksBlack` check).

## Measured screen map (2560×1440 on 2026-12-04, re-checked at 1920×1080 on 2026-12-07 for Release-44.00; fractions of the game window)
- Lobby avatar (opens the side menu) `0.943, 0.063`. Side menu proof texts: "Just you", "Not in a game yet", "Invite only", "YOU". Icon row at y≈0.066: chat 0.749, **gear 0.8115**, ☰ 0.874, X 0.9417 (☰ leads to Exit: never click blind). The Discover page shows "ESC GO TO LOBBY" and ignores the avatar. Release-44.00: the lobby's top bar has SEASON and CREW (no TREASURE) and the side menu's icon row starts with a new party icon at 0.689; avatar and gear did not move.
- Settings tabs: icons at y 0.045, x = 0.25 + 0.05·index (`InGameFix.Tabs` order); the tab title is read at y≈0.095. ACCOUNT AND PRIVACY (last) is never opened.
- Rows: unfocused labels x≈0.33–0.35, values 0.515, with a list of the tab's sections on the left (Display, Graphics, …; GAME has ten); after clicking a row the layout shifts: the section list turns into dots, labels x≈0.17–0.2, values ≈0.412, and the right panel shows the row's description (and, for choices, its options in capitals, e.g. OFF / ON). Long labels are cut off at the left ("vert Fighter Mouse Cc"). Unfocused choices show position dots, the arrows only on the focused row.
- Arrows: value x −0.0967 / +0.0963; options wrap around. OCR reads the arrows as "<" and "1" (ignored by `IsArrow`).
- Slider bar (a filled bar since Release-44.00): value x −0.1073 … +0.1088 (~553 px at 2560, ~411 px at 1920). Targeting Sensitivity is linear, ~0.18 % per pixel at 2560 and ~0.25 % at 1920 (55.0 % cannot be shown at 1920: 54.8 / 55.1); the bar has play (a pixel can show a neighbouring value depending on the side the pointer came from); mouse X/Y sensitivity is not linear. The marker line runs through the value text and OCR can misread it ("75.6%" as "1"). Arrow keys and the wheel do not move sliders (the wheel scrolls the list).
- Key boxes (focused row): slot 1 x 0.369, slot 2 x 0.4313, X 0.490 (`KeyClearX`; unfocused: 0.478 / 0.519 / 0.568); first click focuses the row, the next opens "Press Any Key"; the X button clears both slots and asks nothing.
- Keyboard Controls (Release-44.00, 2026-12-07): 400+ rows; a focused row's short label (Jump, Reload) starts at ≈0.10 of the width while the section list on the left starts at ≈0.058, so `Rows()` filters labels by their left edge (> 0.08). The list scrolls animated, about one row per 3 wheel notches: always look again after a full wait before deciding the list ended. The screen edits the **Battle Royale** bindings (`kbd|ESubGame::Athena|…`, `InGameFix.KeyMode`), not the "all modes" list (`ESubGame::Invalid`).
- Idle "SLEEP MODE" screen (game left alone a while): KEEP PLAYING / CLOSE FORTNITE. The navigator presses KEEP PLAYING (`PopupButtons`); CLOSE FORTNITE is never clicked.
- Everything is a fraction of the game window, and pixel steps use the real window width (`IGameScreen.PixelWidth`), so the resolution does not matter (tested 1280–3840 wide).
- APPLY bottom bar (y ≥ 0.88, x≈0.62; OCR reads "A APPLY" or "IAPPLY"); leaving with changes shows "SETTINGS CHANGED" → SAVE / DON'T SAVE.
- Scales (screen = file × scale): MouseSensitivityX/Y × 400, TargetingSlow / ScopedSlow × 100 (`InGameFix` seeds; others learned).

## Lessons from the live runs (2026-12-04 unless a line gives its own date)
- 2026-12-09 (2560x1440, December season): once the list scrolls, a row can cover the tab title (OCR read "AUDI^" under "Picture In Picture"). Only another tab title means the tab changed (`SettingsNavigator.EnsureTab`). Setting names may contain deny-list words ("Turbo Delete In Creative Mode" on GAME): whole setting names go to `InGameFix.KnownSettingNames`, never into a smaller deny list.
- The launcher's "current account" can differ from the account the game is signed in to: always take the game's account from its log (`FortniteLog.Parse().AccountId`). The fixer refuses otherwise.
- A save that was requested before APPLY can finish after it and still hold the old values: only a "settings save was requested" at/after APPLY followed by "finished saving" counts (`SaveFinishedAfter`), then wait for the file's write time.
- A blind click where the gear "should" be once hit the menu that quits the game: always confirm the side menu by its text and find the gear by picture.
- One game session ignored all injected input; later sessions accepted it. The app stops ("did not react") and never tries to get around it.
- Locking Windows blacks out capture: `GameCapture.IsScreenLocked` stops at once.
- (2026-12-07, Release-44.00) The new season kept the settings file format, the tab order and every position the navigator uses; what broke was reading: the slider bar's play, a pixel step smaller than a pixel at 1920 wide, a misread slider value and "IAPPLY". Never trust one slider reading: the search checks that readings keep the bar's order and settles only on a value it sees again.
- A season update can empty the game's local settings cache (`Saved\Cloud`) of every account but the last one played: run REFRESH FROM FORTNITE for all accounts before comparing. Since 2026-12-07 the add-on keeps its own copy of each account's last scanned file (`SettingsSnapshots`), so the report and My settings still show it.
- (2026-12-07) A key set on Keyboard Controls lands in the Athena bindings; the fixer used to target the "all modes" list, so the file never matched and the change was put back. The game also shares keys between contexts by default (R = Reload and Rotate Primitive Clockwise) without asking: a key another action keeps is shared, never a reason to skip. Removing a key is done with the row's X (clears both boxes), then setting what stays.

## Where the settings come from
- **Per account:** `%LOCALAPPDATA%\FortniteGame\Saved\Cloud\<Epic account id>\ClientSettings.Sav`. Fortnite keeps this local copy in step with the account's copy on Epic's servers: at sign-in it compares the two and downloads the newer one (its log says "Local file hash matches cloud header" or "Local file cache updated"). It holds keyboard and controller bindings, sensitivity, HUD, audio, game options and the settings of other modes.
- **Not encrypted:** `ECFD` + 3 × uint32 (version, flag, uncompressed size) + a zlib stream of Unreal 5.4 tagged properties (name, type tree, size, flags, value; ends with `None`). The game only stores settings that were changed: a setting missing from a file is at its game default.
- **Per PC, not compared:** Video settings live in `%LOCALAPPDATA%\FortniteGame\Saved\Config\WindowsClient\GameUserSettings.ini`, shared by every account on the PC.

## Non-negotiable rules
- **Read only.** The add-on never writes the game's files (Fortnite replaces local edits with the cloud copy anyway) and never sends anything to Epic's servers.
- **Input only to fix approved settings, only through `GameInput.cs`.** Reading and refreshing never send input. FIX clicks and presses keys in Fortnite's settings menus, by the user's decision (2026-12-04). No memory access, ever. `GameSyncAddOnTests.AddOn_InputOnlyThroughGameInputAndNeverDisguised` enforces both.
- **Plain input.** Fixed timings and positions; no randomization, ever (also enforced by that test).
- **Look before every click.** The navigator reads the screen (local OCR) before each action and only clicks what it has just recognised. It never clicks text such as purchase, refund, buy, delete, sign out or V-Bucks (`InGameFix.Denylist`), stops when such text shows on a settings screen, and never opens the ACCOUNT AND PRIVACY tab. Changes it did not apply are dropped with DON'T SAVE, never saved.
- **Installed with the app.** Every build and the installer put it in `AddOns\GameSync\` next to the switcher (self-contained, like the switcher). Settings shows the entry when `AddOns\GameSync\Epic-Games_Account_Switcher-GameSync.exe` is there. It runs as its own process.

## How it works (summary)
Read every saved account's file and compare them (no input to the game) → optional **REFRESH FROM FORTNITE** (switch, start Fortnite, wait for its settings, close; only ticked accounts not read in the last day, or all ticked ones if every one is recent) → the user ticks what to change → **FIX** shows the plan, starts on START and, per account, switches, starts Fortnite, opens Settings by reading the screen, changes each row, presses APPLY, proves every change in the file, puts back what did not come out right and closes the game → switch back to the starting account. **GUIDE ME** and **UNDO LAST FIX** use the same parts.
**Local comparison** opens in a side-by-side table. Use NONE, then tick two profiles. The reference in Match selected to stays visible and is excluded from comparison fixes even when checked. Keyboard Controls starts with movement and shows both slots. Volume sliders use percentages. LIST opens groups on demand. RELOAD LOCAL reads saved files without starting Fortnite. Hover over a profile for the latest available local rank report by mode. Missing records and missing placements are separate states. MY SETTINGS shows one category at a time with scrollable rows. PAUSE waits between profiles with the safety timer active. STOP cancels the run and starts cleanup.

The window has two tabs, **COMPARE** (opens first) and **MY SETTINGS**, and one **FIX** button that works on the tab shown (user decision 2026-12-12). **MY SETTINGS** (user decisions 2026-12-07): named settings sets (the first is "Main"), each a copy of one account, edited in the app without the game and kept in `<user data>\GameSync\settings-sets.json`. Settings are grouped by the game's tabs with a search box; toggles, numbers as the game shows them, choices, two key boxes per keyboard action (click, press a key; X clears; a key taken by another action of the same mode is taken off it, KEEP BOTH shares it). Layouts, controller buttons, other modes and the PC's Video values are greyed, view only. Each setting can be marked "Lock" (never changed). Numbers use the game's unit and decimals once a fix has learned them (otherwise the box says "file value"), percent values must be 0–100, choices list the game's own options in its order once seen, and set values are compared with the file within the file's rounding (`SetLogic.SameValue`). Each account row picks its set; a new scan never changes a set, and an account that differs shows "out of step". **FIX** on MY SETTINGS lists per account what differs from its own set, then START fixes account after account; on COMPARE, "Match selected to" can also pick a set ("like set <name>"), which aims every ticked account at that set. **Speed** (chosen in the plan, next to START) Safer / Normal / Faster only scales the waits (×1.6 / ×1 / ×0.6, at least 100 ms); every click is still preceded by reading the screen and any reading that may come from a screen not ready yet is read again after a full wait. Sets are in every backup.
Every step, file, user-visible behaviour (report, plan, results, progress, status panel, keep-awake, alerts, recovery, stopping) and stop condition: `docs\GAME_SYNC_FLOW.md`.

## Keeping up with new seasons
- Rows are found by their label on screen, not by fixed positions. Tabs are found by their title; when a season adds or moves a tab, the navigator tries the neighbouring places.
- A setting whose row is not known yet is matched by the words of its internal name (`InGameFix.HintScore`: "Inverted Pitch For Fighters Mouse" fits "Invert Fighter Mouse Controls"). Such a row is changed alone and applied alone. If the file shows a different setting changed, the row is put back and remembered as wrong.
- Rows that worked, slider scales (the shown % ÷ the file value) and game defaults (the value at which the file drops the setting) are stored in `<user data>\GameSync\ingame-map.json`, so later runs go straight to them.
- When the screen is not what was expected, fixing stops for that account and a screenshot is saved as `<user data>\GameSync\fix-stopped-*.png`.
- `--fix-here <folder> <key> <from> <to>` runs the real fixer for one setting on the game that is open now; `--fix-account <folder> <account id> <key> <to>` runs the whole FIX flow for one setting (switch, start, fix, check, close, switch back). Both log to `<folder>`; used by the live tests.
- `--probe <folder> <steps>` (Debug add-on) captures screens with their OCR text and runs single clicks / keys, for re-measuring the menus when Epic redesigns them.

## When Fortnite's menus change: maintenance runbook (for AI agents)
Expect this regularly. Every new season, chapter or game version, the user may say something like "the menus changed", "FIX stopped", "a setting is missing" or "there is a new setting". This is normal maintenance, not a bug hunt. Follow these steps in order. Small changes (a moved row, a renamed label) usually need no code at all, because the add-on finds rows by their label and learns them. Code changes are needed only when the layout itself, the settings file or the game changes.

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
- Run `developer_tools\Run_Tests.cmd`: all green.
- Run the live tests (see "Start here"; the user's OK is needed because they take over the mouse and keyboard). Toggle and slider must pass on the open game, then one `Live_FullRun` for a saved account. They pass only if the whole settings file ends up as it was.
- Update this file: the screen map date, "Last verified on the real game <date>", and anything learned under "Lessons". Add a `docs\changes.md` entry.
- Tell the user what changed, what was verified live, and what was not. Ask them to watch the first real FIX run.

## Limits
- Labels come from the file's internal names ("Auto Pickup Weapons Console PC"), not always the exact words in the game's menus.
- A setting at its game default in one account and set to the same value in another shows as a difference ("Game default" vs the value): the game does not store defaults.
- About 1–2 minutes per account for a refresh (game start and sign-in); fixing adds about 30 s per APPLY (the game's save delay).
- If the game stops reacting to the app's clicks and keys (seen once on 2026-12-04, in a new game session), fixing stops with "the game did not react" and changes nothing. The app never tries to get around that.
- Windows must stay unlocked while fixing runs (lock screen / screen saver stops it straight away).
- Fixing works at any 16:9 game window size (positions are fractions of the window, pixel steps use its real width; tested 1280–3840 wide, live at 1920×1080 and 2560×1440). Other aspect ratios and non-English menus are untested and may not be recognised; the navigator then stops without clicking.
- Keyboard bindings: only the Battle Royale bindings (the ones the Keyboard Controls screen changes), keyboard keys in box 1 / 2; mouse buttons and other modes are view only. If the game asks a question about a key, the fixer never answers it and drops the change.
- Sliders are set by clicking the bar, one screen pixel at a time. One pixel can move a value by more than the shown decimal (Targeting / Scope Sensitivity: about 0.18 % a pixel at 2560 wide), so the fixer settles on the closest value the bar can show, for example 55.1 % for 55.0 % (0.001 in the file). Arrow keys and the mouse wheel do not move the slider.
- Uses local OCR (PaddleOCR PP-OCRv5 on the CPU; sizes: "What is installed" above). Installed with the app in `AddOns\GameSync` (size: "What is installed" above).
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
| `Core\SettingsSets.cs` | Settings sets and their store (`settings-sets.json`), speed, key boxes (`KeySlots`), what an account must change to match its set (`SetLogic`), which settings can be edited and how (`SettingCatalog`). Pure, unit-tested. |
| `Core\SettingsSetsSupport.cs` | WPF key → game key names, the add-on's own copy of each account's file (`snapshots\`), Video values from GameUserSettings.ini. Unit-tested. |
| `GameSyncViewModel.Sets.cs` | The MY SETTINGS tab: sets, editors, search, per-account set, fixing to each account's set (`SetWork`). |
| `Core\AccountPause.cs` | Cancellable wait between profiles and run readiness checks. |
| `Core\RunRecords.cs` | Record files (`ignored-settings.json`, `run-in-progress.json`, `last-fix.json`), safety timer, reading age, progress. Pure, unit-tested. |
| `StatusOverlay.cs` | The status panel at the top center of the game (click-through, hidden from capture); `--overlay-demo`. |
| `KeepAwake.cs`, `DoneAlert.cs` | Keep the PC awake during a run; sound + notification + taskbar flash when it ends. |
| `..\Epic-Games_Account_Switcher-Globals\ExternalAutomation.cs` | Cross-process "automation running" signal the switcher respects. |
| `GameCapture.cs`, `OcrReader.cs`, `Models\` | Screen capture of the game window and local OCR (used by fixing and `--probe`). |
| `Core\VideoTabParser.cs`, `Core\ReadingStore.cs`, `WatchService.cs`, `ArrowOverlay.cs`, `SelfTest.cs` | Earlier Video-tab screen reader (unused by the window). |

## Tests
- `GameSyncFileTests`: a settings file built in the game's layout (every value kind, bindings by action, bookkeeping dropped, garbage rejected), two-account compare with "Game default", the real files and log on this PC (Inconclusive where Fortnite was never played), log parsing (open time, account, loaded / failed / saving, older run never counts).
- `GameSyncTests`: parser, merge, compare, to-do, store.
- `GameSyncSetsTests`: key boxes, sets store, what differs from a set, editable / view-only kinds, speed, Video values, key plans (clear first, shared key, removal, swap).
- `GameSyncRunTests`: "make all like" targets, the change line, ignored settings, the cut-off-run record, undo of the last fix, safety timer, reading age, progress that never goes back.
- `GameSyncFixTests`: planning (steps, skip reasons, learned rows / scales / defaults), OCR label matching (cut-off and misread labels, finding a row by internal name), save time from the log, and the navigator against a simulated game: lobby pop-up → menu → tab (also after tabs moved) → scroll → toggle / choice / non-linear slider / key slot → APPLY, choices put back when no option fits, DON'T SAVE when leaving, stop on a refund screen without clicking, never the account tab.
- `GameSyncLiveTests` (category LiveGame, opt-in with `EGAS_LIVE_GAME=1`; they take over the mouse and keyboard): change a value in the real game's menu, check that the app reads it from the file and the compare report lists it, put it back, and check the whole settings file is as before. Toggle and slider on the open game (`--fix-here`); the full run with `EGAS_LIVE_ACCOUNT=<id>` and Fortnite closed (`--fix-account`).
- `GameSyncAddOnTests`: input only through `GameInput.cs` and no randomization; real OCR on a rendered Video tab (`--selftest`); the window opens, reads the files and shows its buttons. The last two are category Smoke (pre-push) and use the newest built add-on.

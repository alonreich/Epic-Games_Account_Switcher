# Game Settings Compare (#10, beta add-on)

Compares the Fortnite settings of every saved account, lists only what differs, and after the user approves the list changes those settings in the game itself, account by account. Fully automatic apart from that approval. Separate add-on app: `Epic-Games_Account_Switcher-GameSync\`.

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
4. The report lists only settings that differ (Player / Menu / Sub menu / Setting, values behind ⓘ). Target: the most common value; on a tie "No majority" and the user picks. Where the game's row is known (built in or learned while fixing) the report uses the game's own tab and row name, shows sliders as the game does ("0.0025 (1.0% in game)"), and replaces "Game default" with the learned default value so equal settings stop showing as different.
5. **GUIDE ME** lists what to change by hand on the signed-in account. The list re-reads that account's file every 5 s, so items tick off as Fortnite saves them.
6. **FIX IN GAME** (`FortniteFixer`) asks for confirmation first (it takes over the mouse and keyboard), then for each ticked account that needs changes:
   1. switch, start Fortnite and wait for its settings (same steps as the refresh);
   2. `InGameFix.Plan` turns each approved item into a screen step: tab, row, kind (toggle, choice, number or slider, key) and target. Items that clicking cannot do are listed with the reason (controller buttons, other modes, layouts, mouse buttons, removing a key, unknown defaults);
   3. `SettingsNavigator`: dismiss lobby pop-ups (and leave the Discover page with GO TO LOBBY), open the menu (avatar), check the side menu is really open (its party text), find the gear by its picture (`Models\ui\gear.png`, never a fixed spot: the icon next to it opens a menu with Exit) → Settings, pick the tab by its title, scroll to the row by its label, click it, then use the < > arrows, click along the slider until the shown value is right, or click a key box and press the key. Then APPLY;
   4. Fortnite saves after APPLY, at once or about 20 s later (log: "settings save was requested" then "Client settings finished saving"). The fixer only counts a save that was asked for after its APPLY (`FortniteLog.SaveFinishedAfter`), waits for the file on disk, reads the account's file again and checks every change (if one does not match it waits once more for a second save before putting it back). Before it starts it checks Fortnite is signed in to that account (its own log), so changes are always checked in the right file. A change that did not come out right is put back on screen and applied again;
   5. close the game, next account; at the end switch back to the account signed in before. A results list says what happened to each item.

## Keeping up with new seasons
- Rows are found by their label on screen, not by fixed positions. Tabs are found by their title; when a season adds or moves a tab, the navigator tries the neighbouring places.
- A setting whose row is not known yet is matched by the words of its internal name (`InGameFix.HintScore`: "Inverted Pitch For Fighters Mouse" fits "Invert Fighter Mouse Controls"). Such a row is changed alone and applied alone. If the file shows a different setting changed, the row is put back and remembered as wrong.
- Rows that worked, slider scales (the shown % ÷ the file value) and game defaults (the value at which the file drops the setting) are stored in `<user data>\GameSync\ingame-map.json`, so later runs go straight to them.
- When the screen is not what was expected, fixing stops for that account and a screenshot is saved as `<user data>\GameSync\fix-stopped-*.png`.
- `--fix-here <folder> <key> <from> <to>` runs the real fixer for one setting on the game that is open now; `--fix-account <folder> <account id> <key> <to>` runs the whole FIX IN GAME flow for one setting (switch, start, fix, check, close, switch back). Both log to `<folder>`; used by the live tests.
- `--probe <folder> <steps>` (Debug add-on) captures screens with their OCR text and runs single clicks / keys, for re-measuring the menus when Epic redesigns them.

## Limits (beta)
- Labels come from the file's internal names ("Auto Pickup Weapons Console PC"), not always the exact words in the game's menus.
- A setting at its game default in one account and set to the same value in another shows as a difference ("Game default" vs the value): the game does not store defaults.
- About 1–2 minutes per account for a refresh (game start and sign-in); fixing adds about 30 s per APPLY (the game's save delay).
- If the game stops reacting to the app's clicks and keys (seen once on 2026-12-04, in a new game session), fixing stops with "the game did not react" and changes nothing. The app never tries to get around that.
- Windows must stay unlocked while fixing runs (lock screen / screen saver stops it straight away).
- Fixing is measured on a 16:9 game window (2560×1440, English menus). Other aspect ratios or languages may not be recognised; the navigator then stops without clicking.
- Keyboard bindings: only the "all modes" bindings, keyboard keys in slot 1 / 2. A key already used by another action makes the game ask a question; the fixer never answers it and drops the change.
- Sliders are set by clicking the bar, one screen pixel at a time. One pixel can move a value by more than the shown decimal (Targeting / Scope Sensitivity: about 0.18 % a pixel at 2560 wide), so the fixer settles on the closest value the bar can show, for example 55.1 % for 55.0 % (0.001 in the file). Arrow keys and the mouse wheel do not move the slider.
- Uses local OCR (PaddleOCR PP-OCRv5 on the CPU, about 360 MB of models). **Not in the installer**: Debug builds copy the add-on to `AddOns\GameSync`.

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
| `GameSyncWindow.xaml(.cs)`, `GameSyncViewModel.cs` | Status, accounts (tick to include), differences, to-do. |
| `..\Epic-Games_Account_Switcher-Globals\ExternalAutomation.cs` | Cross-process "automation running" signal the switcher respects. |
| `GameCapture.cs`, `OcrReader.cs`, `Models\` | Screen capture of the game window and local OCR (used by fixing and `--probe`). |
| `Core\VideoTabParser.cs`, `Core\ReadingStore.cs`, `WatchService.cs`, `ArrowOverlay.cs`, `SelfTest.cs` | Earlier Video-tab screen reader (unused by the window). |

## Tests
- `GameSyncFileTests`: a settings file built in the game's layout (every value kind, bindings by action, bookkeeping dropped, garbage rejected), two-account compare with "Game default", the real files and log on this PC (Inconclusive where Fortnite was never played), log parsing (open time, account, loaded / failed / saving, older run never counts).
- `GameSyncTests`: parser, merge, compare, to-do, store.
- `GameSyncFixTests`: planning (steps, skip reasons, learned rows / scales / defaults), OCR label matching (cut-off and misread labels, finding a row by internal name), save time from the log, and the navigator against a simulated game: lobby pop-up → menu → tab (also after tabs moved) → scroll → toggle / choice / non-linear slider / key slot → APPLY, choices put back when no option fits, DON'T SAVE when leaving, stop on a refund screen without clicking, never the account tab.
- `GameSyncLiveTests` (category LiveGame, opt-in with `EGAS_LIVE_GAME=1`; they take over the mouse and keyboard): change a value in the real game's menu, check that the app reads it from the file and the compare report lists it, put it back, and check the whole settings file is as before. Toggle and slider on the open game (`--fix-here`); the full run with `EGAS_LIVE_ACCOUNT=<id>` and Fortnite closed (`--fix-account`).
- `GameSyncAddOnTests`: input only through `GameInput.cs` and no randomization; real OCR on a rendered Video tab (`--selftest`); the window opens, reads the files and shows its buttons. The last two are category Smoke (pre-push) and need a Debug build.

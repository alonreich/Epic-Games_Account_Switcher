# Game Settings Sync: end-to-end flow and dependencies (for agents)

Start at `docs\GAME_SYNC.md` (rules, runbook, screen map, limits); this file holds the call flow and dependencies. It answers "what calls what, in which order,
what does it read and write, and what can stop it". Everything named here exists in the code; if you rename something,
update this file in the same change.

## 0. One-paragraph summary
The add-on (`Epic-Games_Account_Switcher-GameSync.exe`, a separate WPF process started from the switcher's Settings)
**reads** every saved account's Fortnite settings file, **compares** them, shows only the differences, and after the
user ticks what to change and confirms, **fixes** them: for each account it switches the Epic launcher to that account,
starts Fortnite, opens Settings by reading the screen with local OCR and clicking, changes each row, presses APPLY,
waits for the game to save, **re-reads the file to prove the change**, puts back anything that did not come out right,
closes the game and moves on. No AI makes decisions; the only neural networks are two OCR models (screen → text).

## 1. Processes and projects
```
Epic-Games_Account_Switcher.exe (Client)                    Epic-Games_Account_Switcher-GameSync.exe (add-on)
  Settings → "SYNC FORTNITE SETTINGS…"   ── starts ──►     App.OnStartup → GameSyncWindow + GameSyncViewModel
  MainWindow.OpenGameSync_Click                               (args: --dev / --user-data / --log-dir passed through)
  shown only if AddOns\GameSync\…GameSync.exe exists          (hooks: --probe, --fix-here, --fix-account, --selftest)
  (MainViewModel.GameSyncExePath / IsGameSyncAvailable)
          ▲                                                          │ holds while automating
          └── respects ── Globals\ExternalAutomation (named mutex) ◄─┘ (switcher: launcher restarts are planned,
                                                                       no own switches, no sign-in questions)
Both reference Epic-Games_Account_Switcher-Globals (AccountService, Globals, L, ExternalAutomation).
Every build: Client.csproj target CopyGameSyncAddOn copies the add-on to <client bin>\AddOns\GameSync; publishing (installer payload) runs
PublishGameSyncAddOn, which publishes it self-contained to <payload>\AddOns\GameSync. build\app.json signs its exe and dlls.
```

## 2. Data sources (read) and files written
| What | Where | Read/written by |
| :--- | :--- | :--- |
| Per-account settings (truth) | `%LOCALAPPDATA%\FortniteGame\Saved\Cloud\<account id>\ClientSettings.Sav` | read: `Core\ClientSettingsFile.ReadAccount` (never written by the app; the game writes it) |
| Fortnite log | `%LOCALAPPDATA%\FortniteGame\Saved\Logs\FortniteGame.log` (UTC timestamps) | read: `Core\FortniteLog` (run start, signed-in account, settings loaded, save requested/finished) |
| Saved accounts | switcher data `%LOCALAPPDATA%\EpicAccountSwitcher\EG\accounts.json` | read: `AccountService.GetAccounts`; switching: `AccountService.SwitchToAccount` |
| Learned menu map | `%LOCALAPPDATA%\EpicAccountSwitcher\GameSync\ingame-map.json` | `LearnedMap.Load/Save` (rows, scales, defaults learned while fixing) |
| Settings sets | `%LOCALAPPDATA%\EpicAccountSwitcher\GameSync\settings-sets.json` | `SettingsSetStore` (MY SETTINGS: sets, which set each account uses, speed); in every backup (`AccountService` entry `gamesync-settings-sets.json`) |
| Kept copies of each account's file | `%LOCALAPPDATA%\EpicAccountSwitcher\GameSync\snapshots\<account id>.sav` | `SettingsSnapshots.Read`: copied when the game's file is newer, read when the game's file is gone (shown as "the app's copy"); FIX checks only the game's file |
| Stop screenshots | `%LOCALAPPDATA%\EpicAccountSwitcher\GameSync\fix-stopped-*.png` | `LiveGameScreen.SaveLastFrame` |
| Ignored settings | `%LOCALAPPDATA%\EpicAccountSwitcher\GameSync\ignored-settings.json` | `IgnoredSettings` (HIDE / SHOW) |
| Run in progress | `%LOCALAPPDATA%\EpicAccountSwitcher\GameSync\run-in-progress.json` | `RunState`: written at run start, removed at the end; still there at the next open = cut-off run (recovery banner) |
| Last fix | `%LOCALAPPDATA%\EpicAccountSwitcher\GameSync\last-fix.json` | `LastFix` (UNDO LAST FIX): per account, setting, value before / after |
| App log | `%PROGRAMDATA%\Epic-Games_Account_Switcher\Epic-Games_Account_Switcher.log` | `Globals.WriteToLog("[GAMESYNC] …")` |
| OCR models + gear picture | `<add-on>\Models\det`, `Models\rec`, `Models\ui\gear.png` | `OcrReader`, `LiveGameScreen.FindIcon` |
| Earlier Video-tab readings | `%LOCALAPPDATA%\EpicAccountSwitcher\GameSync\fortnite-video.json` | earlier Video-tab screen reader (unused by the window) |

An unreadable `ignored-settings.json`, `last-fix.json` or `run-in-progress.json` is kept aside as `<name>.unreadable_<time>`
and treated as empty; an unreadable `fortnite-video.json` is kept as `fortnite-video.json.unreadable_<time>`. Neither is
ever deleted automatically. Never delete the user's `ingame-map.json` (stale rows are skipped or re-learned).

## 3. Stage A: read and report (no input to the game)
1. `GameSyncViewModel` constructor / `ReadFilesCommand` → `ReadFilesAsync`:
   `SettingsSnapshots.Read(id, name)` for every saved account (`ClientSettingsFile.ReadAccount` on the game's file and a kept
   copy in `GameSync\snapshots`; the copy is used only when the game's file is gone) → `AccountReading` (key → value text; ECFD + zlib + UE tagged
   properties decoded by `Decode` → `Flatten`; bindings keyed by action; bookkeeping dropped).
2. `ClientSettingsFile.FillDefaults(readings)`: a key missing in one file = "Game default" there.
   `InGameFix.UseKnownDefaults(readings, learned)`: replaces "Game default" with a default learned while fixing.
3. `SettingsCompare.Scope` limits the view to checked profiles plus any reference. `FortniteRanks.RecentRanks` matches local progress records by account ID on a worker. `SettingsCompare.Compare(readings)` → `SettingDiff` list (only keys whose values differ; target = majority, tie = "No majority").
4. `Rebuild` → `DiffRowVm` rows, `RebuildGroups` → `DiffGroupVm` per game tab (ignored keys from `IgnoredSettings` last, folded).
   Each row's target is `SettingsCompare.TargetOf(diff, picked, "make all like" account)` and its change line
   `SettingsCompare.ChangeLine` ("Main, Alt: Off → On"). Where the game row is known (`InGameFix.GameRow`) the report shows the
   game's tab/row names and values as shown in game (`InGameFix.ShownInGame`, e.g. "0.55 (55.0% in game)").
   `Freshness.IsStale` marks readings older than 3 days.
5. Optional **REFRESH FROM FORTNITE** (`RefreshCommand` → `FortniteRefresher.RunAsync`): per ticked account not read in the last 24 hours (`Freshness.RefreshTargets`; all ticked ones when every one is recent, and the status line names the skipped ones) `OpenGameAsync`
   (below) then `CloseGameAsync`, finally switch back to the starting account; then `ReadFilesAsync` again.

## 4. The human step
User ticks rows (and picks a value where none is aimed at) and accounts, presses **FIX** (`FixCommand`: on MY SETTINGS `FixToSets`, see below; on COMPARE `FixInGame`, which, when "Match selected to" is a set, builds `SetWork` with that set for every ticked account (`ForcedSet`: row picks override it, unticked and hidden rows are locked); otherwise it builds the
work with `FixWork` (`BuildTodo(..., majorityFallback: false)` with the targets above), `ShowPlan` lists per account how many
changes and which, with time, stop key and safety timer) and then **START** (`StartFixCommand`). **UNDO LAST FIX**
(`UndoWork`: `LastFix.UndoTodo` per recorded account) and **RETRY FAILED** (the last builder, filtered to failed / not found /
put-back items) go through the same plan and run. Every run goes through `GameSyncViewModel.RunAsync`: `RunState` written
(starting account), `KeepAwake.Begin`, safety timer (`SafetyTimer.Budget`), progress (`RunProgress` → window + `StatusOverlay`),
then `KeepAwake.End`, `RunState.Clear`, `RunFinished` → `DoneAlert`. Nothing below asks the user anything; **STOP**
(`StopRefreshCommand`) cancels the token at any time.

## 4b. What the user sees (window behaviour)
- **Report**: only settings that differ, grouped by the game's tabs (in the game's order, with counts, fold / unfold). Each row says the change itself: "Main, Alt: Off → On"; clicking the row (▸ / ▾) shows every account's value, a "Value" list and HIDE. The row checkbox skips a setting for this fix only; "Apply to" in the open row unticks single accounts for that setting (`DiffRowVm.RowAccounts`, honoured by `FixWork` and the guide). Accounts unticked in the account list are greyed "(not included)" and do not count for the most common value (`SettingsCompare.Compare(readings, includedIds)`). LIST / **TABLE** switch the view; TABLE shows every account's value side by side (`DiffRowVm.Cells`: ✓ already right, old → new, not read, not included). Rows clicking cannot change (`SettingCatalog.Describe` view only) have no checkbox and say "Change by hand: <reason>"; stored data values show as "stored data A / B". Names taken from the file carry a "raw name" tag. The plan lists every change as "setting: old → new" per account. Target: a value picked on the row, else "Match selected to" (above the list: the most common value, the default, "like <account>", or "like set <name>", which aims every row at that set's value; a set without the setting, or with it locked, asks for a value), else nothing and the row asks for a value (a tie, or the chosen account has no value). HIDE hides a setting for good; it moves to a folded "Hidden" group with SHOW. Accounts read more than 3 days ago are shown amber with "refresh first". Two tabs at the top, COMPARE (opens first) and MY SETTINGS, show which view is on; REFRESH FROM FORTNITE is green while nothing has been read. GUIDE ME and UNDO LAST FIX sit on the left of the bottom bar, the one FIX button on the right. Where the game's row is known (built in or learned while fixing) the report uses the game's own tab and row name, shows numbers as the game does (one formatter `InGameFix.FormatFor` / `Shown`: scale, unit and decimals learned while fixing, e.g. "1.0%", "0.200 Seconds"; numbers whose game form is not known yet say "file value"), and replaces "Game default" with the learned default so equal settings stop showing as different.
- **REFRESH FROM FORTNITE** waits until Fortnite's log shows this run signed in to that account and finished `DownloadingClientSettings`, and lets any settings save finish before closing. It refuses to start while Fortnite is running. While any run holds `ExternalAutomation`, frame mode does not exit on the launcher restarts.
- **GUIDE ME** lists what to change by hand on the signed-in account. It re-reads that account's file every 5 s, so items tick off as Fortnite saves them.
- **Plan** (before START): the **Speed** picker, per account how many changes and which, the time it takes, hands off the mouse and keyboard, the stop key, the safety timer. Items clicking cannot do are listed with the reason (controller buttons, other modes, layouts, mouse buttons, keys of other modes, unknown defaults). Ticked settings with no value to aim at and nothing picked are skipped; the plan and the guide say so.
- **Results**: each item with an icon and colour (✓ changed, = already right, ↺ put back, ✗ failed or not found, – skipped) and the reason, problems first. RETRY FAILED runs only the failed, not found and put-back items again. Fortnite saves after APPLY at once or about 20 s later.
- **UNDO LAST FIX** goes through the game like a fix (`last-fix.json`: account, setting, value before and after). A setting changed again since then is left alone. A new fix replaces the record; an undo removes what it put back.
- **During any run**: progress in the window (account x of y, the current step, %, time left, and Waiting / Working… / Done / Failed per account; `RunProgress`, `ProgressTracker`) and a small status panel at the top center of the game (`StatusOverlay`, user decision 2026-12-05): click-through, never takes focus, sends nothing to the game. It is excluded from screen capture (`SetWindowDisplayAffinity`, `WDA_EXCLUDEFROMCAPTURE`) so the add-on's own screen reading never sees it; if Windows refuses that, the panel stays off while fixing. Check: `--overlay-demo <seconds> [visible]` (exit code 0 = as expected).
- **Keep-awake**: the PC and screen stay awake during a run (`KeepAwake`) under the safety timer (section 7). Closing the window always ends keep-awake.
- **Done alert**: when a run ends by itself (finished, failed, stopped by the safety timer): a Windows sound, a Windows notification and a flashing taskbar button (`DoneAlert`). Not after the user stopped it.
- **MY SETTINGS** (tab, `GameSyncViewModel.Sets.cs`): NEW SET copies one account (the first set is "Main" and is given to every account), RENAME, DELETE, a search box, rows grouped by `SettingCatalog.TabTitle`, an editor per `SettingKind` (toggle, number as the game shows it, choice, two key boxes with X, view only) and "Lock". Edits save at once and are refused while a run is busy. Each account row has a Set picker and "matches its set" / "Out of step: N" (`SetLogic.Todo`). A key picked for an action is taken off the others of the same mode (`SetLogic.AssignKey`); the note offers KEEP BOTH. **FIX** on this tab (`FixToSets` → `SetWork`) builds per account what differs from its set (only what clicking can do), then the same plan / START / run as on COMPARE, with the **Speed** chosen in the plan (`FortniteFixer(devMode, speed)` → `SettingsNavigator.Speed`).
- **Cut-off run** (app killed, crash, power cut): `run-in-progress.json` (`RunState`) holds the starting account while a run is busy. At the next open, if Fortnite is still running or another account is signed in, a banner offers CLOSE FORTNITE / SWITCH BACK TO <account> (or KEEP AS IS).
- **Stopping**: STOP in the window, or **Ctrl+Alt+End** while the game is in front (a Windows hot key the add-on only listens to; registered only while a run is busy). Closing the window during a run asks STOP AND CLOSE / KEEP RUNNING; STOP AND CLOSE waits until the run has switched back, then closes. A second launch of the add-on brings the open window to the front.

## 5. Stage B: fix in game (FortniteFixer)
```
StartFix → FortniteFixer.RunAsync(work, progress, ct)              [worker thread]
  ExternalAutomation.TryBegin  → refuse if another automation runs
  refuse if Fortnite is already running
  original = SafeCurrentAccountId()
  for each AccountWork (account + Todo(reading) callback):
    FixAccountAsync
      FortniteRefresher.OpenGameAsync(acc)
        SwitchAsync(acc.Id)            AccountService.SwitchToAccount + WaitForLaunchedAccountAsync
        StartGame()                    com.epicgames.launcher://apps/<ns>:<item>:Fortnite?action=launch&silent=true
        poll FortniteLog until: this run (IsFromRunStartedAfter), AccountId == acc.Id, SettingsLoaded, no save in progress
      todo = work.Todo(fresh reading)  SettingsCompare.BuildTodo on the file the game just refreshed
      steps = InGameFix.Plan(todo, reading, learned, skipped)
                                       tab / row / kind (Toggle, Choice, Number, Key) / target; items clicking cannot do → Skipped + reason
      FixInGame(acc, steps)            using LiveGameScreen (capture + OCR + GameInput)
        waits = Pause(ms × Speed: Safer 1.6 / Normal 1 / Faster 0.6, at least 100 ms); PauseFull (re-checks) never shortened
        check FortniteLog.AccountId == acc.Id   (else stop: "signed in to a different account")
        SettingsNavigator.WaitForLobby  (dismiss pop-ups, GO TO LOBBY from Discover)
        SettingsNavigator.OpenSettings  (avatar → verify side menu text → FindIcon("gear") → click)
        batches: known rows of one tab together; a row found by name for the first time alone
        for each batch → DoBatch
          SelectTab(tab) (by title; tries neighbours; never ACCOUNT AND PRIVACY)
          before = file values
          clear pass (ClearFirst key steps, all before any key is set; such a tab is one batch):
            FindStepRow → Focus → ClearKeys (row's X clears both boxes; never answers a question)
          per step DoStep:
            FindRow (scroll, read labels; LabelScore / HintScore) → Focus (click label)
            Toggle/Choice: SetByArrows (click < > until the value fits; wrap-around safe; restores on failure)
            Number slider: SetSlider (bisection along the bar, settles on the closest pixel; returns reached value)
            Number arrows: SetByArrows with direction
            Key: SetKey (click slot → "Press Any Key" → GameInput.Press; a question = stop)
          Apply (find APPLY in the bottom bar, click, verify gone)
          WaitForSave(acc, appliedUtc): FortniteLog.SaveFinishedAfter (save REQUESTED after APPLY, then finished)
                                        + file write time ≥ request; 90 s timeout
          after = file values; if a change does not match: wait once more for a second save (40 s)
          Matches(): value as wanted (numbers within tolerance; missing key = default reached)
            yes → Fixed + Learn (row, scale, default) ; no → Undo (set original on screen, APPLY, wait) → Undone/Failed
        LeaveSettings (Escape; DON'T SAVE if anything is pending)
        any UnexpectedScreenException → remaining steps Failed("Stopped: …"), screenshot, leave settings
        finally LearnedMap.Save
      CloseGameAsync (CloseMainWindow, again after 30 s, kill only after 60 s)
  finally: switch back to `original`
StartFix → ReadFilesAsync (report refreshes) → results list (FixReport)
```

## 6. Dependency map (who uses whom)
| Component | Depends on | Pure / tested by |
| :--- | :--- | :--- |
| `GameSyncViewModel` | ClientSettingsFile, SettingsCompare, InGameFix, LearnedMap, FortniteRefresher, FortniteFixer, AccountService | `GameSyncAddOnTests` (window smoke) |
| `GameSyncViewModel.Sets` (MY SETTINGS) | SettingsSets, SettingsSetsSupport, InGameFix, FortniteFixer | `GameSyncAddOnTests` (window smoke) |
| `Core\SettingsSets` (`SettingsSetStore`, `SetLogic`, `SettingCatalog`, `KeySlots`, `FixSpeeds`) | ClientSettingsFile, InGameFix, JsonFile (add-on data folder) | pure; `GameSyncSetsTests` |
| `Core\SettingsSetsSupport` (`KeyNames`, `SettingsSnapshots`, `VideoSettings`) | ClientSettingsFile, GameKeys, JsonFile | `GameSyncSetsTests`, `GameSyncFileTests` |
| `Core\ClientSettingsFile` | — | pure; `GameSyncFileTests` |
| `Core\FortniteLog` | — | pure; `GameSyncFileTests`, `GameSyncFixTests` |
| `Core\SettingsCompare` | — | pure; `GameSyncTests`, `GameSyncRunTests` |
| `Core\RunRecords` (`RunState`, `LastFix`, `IgnoredSettings`, `SafetyTimer`, reading age, progress) | — | pure; `GameSyncRunTests` |
| `Core\InGameFix` (+ `LearnedMap`, `GameKeys`) | Globals (paths) | pure; `GameSyncFixTests` |
| `Core\SettingsNavigator` | `IGameScreen` only | `GameSyncFixTests` against `FakeGame` (simulated menus) |
| `FortniteRefresher` | AccountService, FortniteLog, launcher manifest, Process | live tests |
| `FortniteFixer` | FortniteRefresher, InGameFix, SettingsNavigator, LiveGameScreen, ClientSettingsFile, FortniteLog | `GameSyncLiveTests` (opt-in) |
| `LiveGameScreen` (`IGameScreen`) | GameCapture, OcrReader, GameInput, OpenCvSharp | live tests |
| `OcrReader` | Sdcb.PaddleOCR + PaddleInference (CPU), `Models\det`, `Models\rec` | `GameSyncAddOnTests` (`--selftest`) |
| `GameCapture` | Win32 (window capture, `IsScreenLocked`) | live tests |
| `GameInput` | Win32 SendInput; the ONLY input path | `GameSyncAddOnTests.AddOn_InputOnlyThroughGameInputAndNeverDisguised` |
| `KeepAwake` | Windows (keeps the PC and screen awake) | — |
| `StatusOverlay` | WPF window, Windows capture exclusion | `--overlay-demo` |
| `DoneAlert` | Windows sound, notification, taskbar flash | — |
| `Probe` | everything above | developer tool |

## 7. What stops a run (by design) and where it is decided
| Condition | Where | Effect |
| :--- | :--- | :--- |
| Fortnite already running / another automation | `FortniteFixer.RunAsync` | refuses before starting |
| Switch or game start failed | `OpenGameAsync` | account Failed, next account |
| Game signed in to another account | `FixInGame` | account Failed, nothing clicked |
| Windows locked / window gone / black capture | `LiveGameScreen.Game/Read` | `UnexpectedScreenException` → stop this account |
| Denylisted text (buy, refund, sign out, V-Bucks…) on a settings screen | `SettingsNavigator.CheckSafe` | stop, never clicked |
| Game asks a question after a key | `SettingsNavigator.SetKey` | stop, change dropped (DON'T SAVE) |
| Game does not react to input | `OpenSettings` | stop ("did not react"); never worked around |
| No save within 90 s / save failed | `WaitForSave` | stop |
| STOP pressed, Ctrl+Alt+End (hot key, listen only), or window closed with STOP AND CLOSE | cancellation token | stops after the current action; leaving drops unapplied changes |
| Safety timer ran out (15 min per account + 30 s per change + 5 min) | `GameSyncViewModel.RunTick` | cancels like STOP (close Fortnite, switch back), then the PC may sleep; 5 min later sleep is allowed even if stopping hangs |

## 8. How to verify after a change
- Fast: `developer_tools\Run-Tests.ps1 -Fast` (unit tests incl. simulated game).
- Real game (hands off the PC, Windows unlocked): see "Start here" in `docs\GAME_SYNC.md` for the `EGAS_LIVE_GAME` /
  `EGAS_LIVE_ACCOUNT` commands. Each live test changes one harmless setting, checks the file and the report, puts it back
  and compares the whole file with before.
- Menu redesign by Epic: re-measure with `--probe <folder> focus shot s1 …` (screens + OCR JSON) and update the constants
  at the top of `SettingsNavigator` and the screen map in `docs\GAME_SYNC.md`.

# Game Settings Sync: end-to-end flow and dependencies (for agents)

Read this first, then `docs\GAME_SYNC.md` (rules, screen map, limits). This file answers "what calls what, in which order,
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
  Settings → "COMPARE FORTNITE SETTINGS…"   ── starts ──►     App.OnStartup → GameSyncWindow + GameSyncViewModel
  MainWindow.OpenGameSync_Click                               (args: --dev / --user-data / --log-dir passed through)
  shown only if AddOns\GameSync\…GameSync.exe exists          (hooks: --probe, --fix-here, --fix-account, --selftest)
  (MainViewModel.GameSyncExePath / IsGameSyncAvailable)
          ▲                                                          │ holds while automating
          └── respects ── Globals\ExternalAutomation (named mutex) ◄─┘ (switcher: launcher restarts are planned,
                                                                       no own switches, no sign-in questions)
Both reference Epic-Games_Account_Switcher-Globals (AccountService, Globals, L, ExternalAutomation).
Built only in Debug: Client.csproj target CopyGameSyncAddOn copies the add-on to <client bin>\AddOns\GameSync. Never in the installer.
```

## 2. Data sources (read) and files written
| What | Where | Read/written by |
| :--- | :--- | :--- |
| Per-account settings (truth) | `%LOCALAPPDATA%\FortniteGame\Saved\Cloud\<account id>\ClientSettings.Sav` | read: `Core\ClientSettingsFile.ReadAccount` (never written by the app; the game writes it) |
| Fortnite log | `%LOCALAPPDATA%\FortniteGame\Saved\Logs\FortniteGame.log` (UTC timestamps) | read: `Core\FortniteLog` (run start, signed-in account, settings loaded, save requested/finished) |
| Saved accounts | switcher data `%LOCALAPPDATA%\EpicAccountSwitcher\EG\accounts.json` | read: `AccountService.GetAccounts`; switching: `AccountService.SwitchToAccount` |
| Learned menu map | `%LOCALAPPDATA%\EpicAccountSwitcher\GameSync\ingame-map.json` | `LearnedMap.Load/Save` (rows, scales, defaults learned while fixing) |
| Stop screenshots | `%LOCALAPPDATA%\EpicAccountSwitcher\GameSync\fix-stopped-*.png` | `LiveGameScreen.SaveLastFrame` |
| Ignored settings | `%LOCALAPPDATA%\EpicAccountSwitcher\GameSync\ignored-settings.json` | `IgnoredSettings` (IGNORE / SHOW AGAIN) |
| Run in progress | `%LOCALAPPDATA%\EpicAccountSwitcher\GameSync\run-in-progress.json` | `RunState`: written at run start, removed at the end; still there at the next open = cut-off run (recovery banner) |
| Last fix | `%LOCALAPPDATA%\EpicAccountSwitcher\GameSync\last-fix.json` | `LastFix` (UNDO LAST FIX): per account, setting, value before / after |
| App log | `%PROGRAMDATA%\Epic-Games_Account_Switcher\Epic-Games_Account_Switcher.log` | `Globals.WriteToLog("[GAMESYNC] …")` |
| OCR models + gear picture | `<add-on>\Models\det`, `Models\rec`, `Models\ui\gear.png` | `OcrReader`, `LiveGameScreen.FindIcon` |

## 3. Stage A: read and report (no input to the game)
1. `GameSyncViewModel` constructor / `ReadFilesCommand` → `ReadFilesAsync`:
   `ClientSettingsFile.ReadAccount(id, name)` for every saved account → `AccountReading` (key → value text; ECFD + zlib + UE tagged
   properties decoded by `Decode` → `Flatten`; bindings keyed by action; bookkeeping dropped).
2. `ClientSettingsFile.FillDefaults(readings)`: a key missing in one file = "Game default" there.
   `InGameFix.UseKnownDefaults(readings, learned)`: replaces "Game default" with a default learned while fixing.
3. `SettingsCompare.Compare(readings)` → `SettingDiff` list (only keys whose values differ; target = majority, tie = "No majority").
4. `Rebuild` → `DiffRowVm` rows, `RebuildGroups` → `DiffGroupVm` per game tab (ignored keys from `IgnoredSettings` last, folded).
   Each row's target is `SettingsCompare.TargetOf(diff, picked, "make all like" account)` and its change line
   `SettingsCompare.ChangeLine` ("Main, Alt: Off → On"). Where the game row is known (`InGameFix.GameRow`) the report shows the
   game's tab/row names and values as shown in game (`InGameFix.ShownInGame`, e.g. "0.55 (55.0% in game)").
   `Freshness.IsStale` marks readings older than 3 days.
5. Optional **REFRESH FROM FORTNITE** (`RefreshCommand` → `FortniteRefresher.RunAsync`): per ticked account `OpenGameAsync`
   (below) then `CloseGameAsync`, finally switch back to the starting account; then `ReadFilesAsync` again.

## 4. The human step
User ticks rows (and picks a value where none is aimed at) and accounts, presses **FIX IN GAME** (`FixInGameCommand`: builds the
work with `FixWork` (`BuildTodo(..., majorityFallback: false)` with the targets above), `ShowPlan` lists per account how many
changes and which, with time, stop key and safety timer) and then **START** (`StartFixCommand`). **UNDO LAST FIX**
(`UndoWork`: `LastFix.UndoTodo` per recorded account) and **RETRY FAILED** (the last builder, filtered to failed / not found /
put-back items) go through the same plan and run. Every run goes through `GameSyncViewModel.RunAsync`: `RunState` written
(starting account), `KeepAwake.Begin`, safety timer (`SafetyTimer.Budget`), progress (`RunProgress` → window + `StatusOverlay`),
then `KeepAwake.End`, `RunState.Clear`, `RunFinished` → `DoneAlert`. Nothing below asks the user anything; **STOP**
(`StopRefreshCommand`) cancels the token at any time.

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
        check FortniteLog.AccountId == acc.Id   (else stop: "signed in to a different account")
        SettingsNavigator.WaitForLobby  (dismiss pop-ups, GO TO LOBBY from Discover)
        SettingsNavigator.OpenSettings  (avatar → verify side menu text → FindIcon("gear") → click)
        batches: known rows of one tab together; a row found by name for the first time alone
        for each batch → DoBatch
          SelectTab(tab) (by title; tries neighbours; never ACCOUNT AND PRIVACY)
          before = file values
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
| `Core\ClientSettingsFile` | — | pure; `GameSyncFileTests` |
| `Core\FortniteLog` | — | pure; `GameSyncFileTests`, `GameSyncFixTests` |
| `Core\SettingsCompare` | — | pure; `GameSyncTests` |
| `Core\InGameFix` (+ `LearnedMap`, `GameKeys`) | Globals (paths) | pure; `GameSyncFixTests` |
| `Core\SettingsNavigator` | `IGameScreen` only | `GameSyncFixTests` against `FakeGame` (simulated menus) |
| `FortniteRefresher` | AccountService, FortniteLog, launcher manifest, Process | live tests |
| `FortniteFixer` | FortniteRefresher, InGameFix, SettingsNavigator, LiveGameScreen, ClientSettingsFile, FortniteLog | `GameSyncLiveTests` (opt-in) |
| `LiveGameScreen` (`IGameScreen`) | GameCapture, OcrReader, GameInput, OpenCvSharp | live tests |
| `OcrReader` | Sdcb.PaddleOCR + PaddleInference (CPU), `Models\det`, `Models\rec` | `GameSyncAddOnTests` (`--selftest`) |
| `GameCapture` | Win32 (window capture, `IsScreenLocked`) | live tests |
| `GameInput` | Win32 SendInput; the ONLY input path | `GameSyncAddOnTests.AddOn_InputOnlyThroughGameInputAndNeverDisguised` |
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
- Fast: `developer_tools\Run-Checks.ps1 -Fast` (unit tests incl. simulated game).
- Real game (hands off the PC, Windows unlocked): see "Start here" in `docs\GAME_SYNC.md` for the `EGAS_LIVE_GAME` /
  `EGAS_LIVE_ACCOUNT` commands. Each live test changes one harmless setting, checks the file and the report, puts it back
  and compares the whole file with before.
- Menu redesign by Epic: re-measure with `--probe <folder> focus shot s1 …` (screens + OCR JSON) and update the constants
  at the top of `SettingsNavigator` and the screen map in `docs\GAME_SYNC.md`.

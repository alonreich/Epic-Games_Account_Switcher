# Game Settings Compare (#10, beta add-on)

Compares Fortnite **Settings > Video** across saved accounts and guides the user to align them. Separate add-on app: `Epic-Games_Account_Switcher-GameSync\`.

## Non-negotiable rules
- **Watch mode only.** The add-on reads the screen and never sends anything to the game: no keys, clicks, window messages or memory access. `GameSyncAddOnTests.AddOn_NeverSendsInputToTheGame` fails the build if such code appears.
- **Plain input.** Fixed timings; no randomization, ever.
- **Local only.** OCR runs on the PC (PaddleOCR, CPU). Screenshots are never saved or sent; only the read setting values are stored.
- **Removable.** The switcher shows the Settings entry only when `AddOns\GameSync\Epic-Games_Account_Switcher-GameSync.exe` exists next to it. The add-on runs as its own process, so a crash in the OCR libraries can't take the switcher down.

## How it works
1. The user signs in to an account with the switcher, starts Fortnite and opens Settings > Video.
2. Every 2 s, only while Fortnite is in front, `WatchService` copies the game's pixels (`GameCapture`), reads the text (`OcrReader`) and parses rows (`Core\VideoTabParser`). It reads only when at least 3 Video-tab labels are visible.
3. When two reads in a row agree, the rows are saved for the signed-in account (`AccountService.GetLiveIdentity`), merged with rows from other scroll positions (`Core\ReadingStore`: `<user data>\GameSync\fortnite-video.json`, latest value per setting).
4. `Core\SettingsCompare` lists only the settings where accounts differ. The target is the most common value; on a tie it shows "No majority" and the user picks a value. Accounts not read for a setting are shown in red.
5. **APPLY SELECTED** shows a to-do list for the signed-in account ("WINDOW MODE: Windowed → Fullscreen") and an optional see-through arrow over the game (`ArrowOverlay`). Items tick when the new value is read back. Then the user switches account in the switcher and repeats.
6. Watching pauses after 10 minutes without seeing the Video tab.

## Limits (prototype)
- Fortnite Video tab only, English UI only. Exclusive Fullscreen can capture black; the status line then asks for Windowed Fullscreen.
- About 1.3 s per 1080p read on 2 CPU threads; the same still frame is not read twice.
- Size: about 360 MB on disk (PaddleOCR + MKL + OpenCV native libraries, 13 MB of models). **Not in the installer**: Debug builds copy it to `AddOns\GameSync`; how to ship it (separate download) is decided after testing on the real game.
- First real test: accounts Player-A and Player-B, Video tab.

## Files
| Path | Purpose |
| :--- | :--- |
| `Core\VideoTabParser.cs` | OCR text -> setting rows (sections, labels, values, value position). Pure, unit-tested. |
| `Core\SettingsCompare.cs` | Readings, compare (majority / no majority / not read), to-do list. Pure, unit-tested. |
| `Core\ReadingStore.cs` | Saved readings (atomic JSON). |
| `GameCapture.cs` | Finds the Fortnite window, copies its pixels (read-only Win32). |
| `OcrReader.cs` | PaddleOCR PP-OCRv5 (detector + English reader from `Models\`). |
| `WatchService.cs` | Auto-detect loop, stable-read check, idle pause. |
| `GameSyncWindow.xaml(.cs)`, `GameSyncViewModel.cs` | Status, accounts, differences (Player / Menu / Sub menu / Setting, values behind ⓘ), guide. |
| `ArrowOverlay.cs` | Click-through topmost arrow over the game. |
| `SelfTest.cs` | `--selftest <image.png> <rows.json>`: real OCR on a picture, used by the tests. |
| `Models\det`, `Models\rec` | PP-OCRv5 models (Apache-2.0, from Sdcb.PaddleOCR.Models.LocalV5). |

## Tests
- `GameSyncTests`: parser (real PP-OCRv5 output with its noise), merge, compare, to-do, store.
- `GameSyncAddOnTests`: watch-only rule; real OCR on a rendered Video tab (`--selftest`); the window starts the OCR and waits for the game. The last two are category Smoke (pre-push) and need a Debug build.

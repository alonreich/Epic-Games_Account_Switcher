# Build, Version, Release & Update Workflow

## 1. Version (single source of truth)
- `Directory.Build.props` -> `<VersionPrefix>YY.M.D</VersionPrefix>` (date version; a second release on the same date gets a 4th number, YY.M.D.N). Every project inherits it; the app reads it at runtime (`Globals.Version` = `AppVersion.Current`).
- Never hard-code a version anywhere else. `build.cmd` bumps the patch number automatically on every release.
- MAJOR = breaking change or data-format change, MINOR = new feature, PATCH = fixes only.
- Legacy calendar versions (`2026.x.y.z`) always compare as older than 3.0.0.

## 2. Commands (run, local build, release)
All three are one identical, argument-free wrapper over `build/Bootstrap.ps1` and the build tool `build/RepoBuild`, configured by `build/app.json`.

| Command | What it does |
| :--- | :--- |
| `dev.cmd` | Debug launch with isolated dev data (never touches real profiles). The dev data is kept between runs. |
| `dev_build.cmd` | Local installer build, tests included. Never publishes. |
| `build.cmd` | Release: see section 3. |
| `developer_tools\Run_Tests.cmd` | Every check of `build\app.json`: Strings.resx check + build + all tests, behind the shared test overlay. |

Every change must add an entry to `docs\changes.md` -> `## [Unreleased]` (rules at the top of that file).

Runtime facts (.NET 10 self-contained, net48 bootstrapper, no NativeAOT): see `docs\index.md` section 1. Installer ≈ 260 MB (v3.1.3; most of it is the game add-on's OCR engine and the two .NET runtimes).

## 3. Release (build.cmd)
1. Writes the next date version into `VersionPrefix` (YY.M.D, or YY.M.D.N for another release that day).
2. Full preflight, including green CI and a leak scan. Any failure stops the release with a red RELEASE BLOCKED banner.
3. Validates `docs\changes.md` [Unreleased] (`developer_tools\Release-Notes.ps1 -Check`): entries exist, every user-facing entry has a jargon-free `Public:` line.
4. Tests, then publish self-contained + ReadyToRun for win-x64 (no .pdb) -> sign -> pack (+payload SHA-256) -> installer -> sign -> `compiled\*.exe.sha256`.
5. `Release-Notes.ps1 -Promote`:
   - `changes.md`: `[Unreleased]` -> `[x.y.z] - date`, fresh empty `[Unreleased]`.
   - `CHANGELOG.md`: prepends the consumer notes. Never removes older versions (aborts if the count would not grow by exactly one).
6. Publishes to GitHub draft-first and verifies SHA-256 before the release goes live: `Epic-Games_Account_Switcher.exe`, `.exe.sha256` and the public `.cer` (copied from the private vault into `compiled\` by `developer_tools\Copy-PublicCertificate.ps1`; see `docs\SENSITIVE_DATA.md`). Old local builds are pruned (retention).

Asset names are a contract with the in-app updater (`UpdateService.InstallerAssetName` / `ChecksumAssetName`). Do not rename them.

## 4. How users receive updates
- The app checks `releases/latest` at most once a day at startup (10 s timeout; silent when offline), and on demand from the Settings gear -> Updates.
- The banner offers **Update now / Later (24 h) / Skip version / What's new**. Nothing downloads until *Update now*.
- The download is verified with SHA-256, plus the Authenticode signature pinned to `ssl-certificate\thumbprint.txt` (+ any extra signer in optional `ssl-certificate\trusted-thumbprints.txt`). A verified download is reused instead of downloaded again.
- Changing the signing certificate: first release a version whose `trusted-thumbprints.txt` lists the new thumbprint, then sign with the new certificate. Otherwise existing installs reject the update.
- Installation starts only after the user confirms *Install & Restart Now*. The installer runs with `--update`: no questions, accounts kept, app reopens.

## 5. Installer guarantees (App.xaml.cs)
- **User phase** (not elevated): downgrade guard -> Upgrade/Clean choice -> graceful app shutdown (any account switch in progress finishes first) -> verified safety backup (rotated, newest 3) -> elevation.
- **Machine phase** (elevated, extracted to an admin-only folder in Program Files): free-space check -> staged copy and size verification -> `Directory.Move` swap -> uninstall entry -> rollback on any failure.
- User data is touched only after the machine phase succeeds. Clean Install with a failed backup requires a second explicit choice.
- **Uninstall** keeps accounts by default; deleting them requires confirmation and makes a verified backup first.

## 6. If a release goes wrong
- A failed preflight, build or test shows RELEASE BLOCKED and publishes nothing.
- Bad release already published: publish a higher PATCH version with the fix. Never delete or re-use a published tag, because users' updaters compare versions.

# Sensitive data: the private vault (read before touching certificates, keys, accounts or the release)

## Rule
**No personal data, keys, certificates, passwords, account ids or real player names live inside the repository folder**,
not even git-ignored. Local tools, AI agents, zip/backup copies and the sanitizer read the whole folder, so "ignored" is not
"private". Private files live in the **private vault**, a sibling folder of the repository:

```
<parent folder>\
  Epic-Games_Account_Switcher\                      ← this repository (public)
  Projects_Sensitive_Data\Epic-Games_Account_Switcher\   ← the vault (never in git)
    AGENT_NOTES.md                                  private notes every AI agent reads before any work (AGENTS.md / CLAUDE.md / GEMINI.md)
    repository-owner.txt                            GitHub owner of the release repository (one line)
    private-terms.txt                               optional: more private values the guard must block (one per line)
    private-data-allow.txt                          optional: real values that are fine in one place ("value" or "value | path glob")
    ssl-certificate\EpicGamesAccountSwitcher-CodeSigning.cer      public certificate (attached to releases)
    ssl-certificate\private\codesign.pfx            password-protected private-key backup (offline backup!)
```
Notes about anything that is not part of this repository (other projects, tools, folders or settings of the machine)
belong in the vault's `AGENT_NOTES.md` too; the repository only points there.

Override the location with the environment variable **`EGAS_SENSITIVE_DIR`** (full path of the vault). Every consumer
below uses the same rule: `EGAS_SENSITIVE_DIR`, else `<repo>\..\Projects_Sensitive_Data\Epic-Games_Account_Switcher`.

## Who reads the vault
| Consumer | Reads | Without it |
| :--- | :--- | :--- |
| AI agents (`AGENTS.md`, `CLAUDE.md`, `GEMINI.md`, `project_structure.txt` step 0) | `AGENT_NOTES.md`, before any work | The agent stops and asks the user. Never copy its content into the repository. |
| `Directory.Build.props` (every build) | `repository-owner.txt` → `AssemblyMetadata("RepositoryOwner")`. On GitHub Actions `GITHUB_REPOSITORY_OWNER` is used instead (set automatically). | App builds and runs normally; `UpdateService.HasUpdateSource` is false: "Check for updates" says the build does not know where updates are published, and the uninstall entry has no About link. |
| `UpdateService.RepositoryOwner` / `RepositoryUrl` (runtime) | the embedded metadata above | see above |
| `developer_tools\Copy-PublicCertificate.ps1` (build step in `build\app.json`) | `ssl-certificate\EpicGamesAccountSwitcher-CodeSigning.cer` → copied to `compiled\` and attached to the release | dev build: warning only; release build: error |
| `ssl-certificate\Sign-File.ps1` (legacy signer) | `ssl-certificate\private\codesign.pfx` only when the certificate is not in `Cert:\CurrentUser\My` | error if it is needed |
| `ssl-certificate\Create-CodeSigningCert.ps1` (one-time setup) | writes the `.cer` and `.pfx` into the vault; writes `thumbprint.txt` into the repo | — |
| `build\RepoBuild` signing | the signing key in `Cert:\CurrentUser\My` (no file at all) | dev builds stay unsigned; releases are blocked |
| `developer_tools\Guard-PrivateData.ps1` (git hooks, by hand) | `repository-owner.txt`, `private-terms.txt`, `private-data-allow.txt` (read only; the vault itself is never scanned) | the generic checks and the PC's own values still run |

`developer_tools\Release-Notes.ps1` takes the repository address from `git remote get-url origin` (not from a file).
`README.md` and `docs\CHANGELOG.md` use relative links (`../../releases/…`) so no owner name is written in them.

## What stays in the repository on purpose
- `ssl-certificate\thumbprint.txt`: the SHA-1 thumbprint of the public certificate. It is a hash, not a secret. Every build
  embeds it so the in-app updater only accepts installers signed by this certificate; CI builds need it too.
- `ssl-certificate\Create-CodeSigningCert.ps1`, `Sign-File.ps1`, `README.md`: scripts and instructions only.

## Tests and docs
- Tests use invented values: account ids like `0123456789abcdef0123456789abcdef`, names like `Player-A`.
- Live tests (`GameSyncLiveTests`) take the real account id from the environment (`EGAS_LIVE_ACCOUNT`), never from code.
- Docs never name real accounts, players, e-mails, PC names or Windows user names.
- Build output (`bin\`, `obj\`, `compiled\`, `Payload\`) is git-ignored and regenerated; it contains local paths by nature
  (NuGet cache, project path). Delete it before sharing the folder as a zip.

## Checking: mandatory before EVERY commit and EVERY push
Humans and AI agents alike. Nothing is committed or pushed until both checks are clean or every finding is explained.

1. **The sanitizer, on this project folder only** (never on the vault: the vault is private by design and never public).
   It also checks git history and what GitHub still has:
   ```powershell
   # from the repository root; the sanitizer sits next to the repository (<parent folder>\Sanitization)
   & "..\Sanitization\Compiled\ai-sanitize.exe" scan (Get-Location)
   ```
   Exit 0 = nothing Critical/High/Medium. Known false positive to ignore: NuGet version `3.3.1.70`
   (`Sdcb.PaddleInference.runtime.win64.mkl`) looks like an IP address.
2. **The private-data guard** (runs step 1 itself at the end, so it alone covers both):
   ```powershell
   powershell -ExecutionPolicy Bypass -File developer_tools\Guard-PrivateData.ps1
   ```
   The sanitizer knows patterns; the guard knows the REAL values of this PC. At run time it reads the saved account names,
   e-mails (and the name part before the @) and ids of every switcher data folder (`%LOCALAPPDATA%\EpicAccountSwitcher`),
   Fortnite's per-account folders, the vault's `repository-owner.txt` and `private-terms.txt`, the Windows user name,
   the PC name and the global git identity. It never writes them anywhere and masks them in its output (`Pl***A1`).
   It looks for them (any case, with `-`, `_`, `.`, space or nothing between the parts) in every file, file name,
   commit message, author identity and every line ever added in git history, plus e-mail addresses and `C:\Users\<name>`
   paths that are not public placeholders. Sanitizer findings block too, except git-ignored files that were never
   committed (build output cannot reach git; still delete it before sharing the folder as a zip).
3. **Read every finding** and decide for each one:
   - **Real leak**: remove it from the project (keep it in the vault), run again. A value that already reached a commit
     needs that commit fixed before it is pushed; ask the user before rewriting anything.
   - **Clearly a false positive**: explain why. A public placeholder goes into `developer_tools\private-data-allow.txt`
     (`email:`, `domain:`, `userpath:`); a real value that is fine in one place goes into the vault's
     `private-data-allow.txt` (`value` or `value | path glob`), never into the repository.
   - **Not sure**: stop and ask the user to decide.

The git hooks enforce it (turn them on once per clone: `developer_tools\Install-GitHooks.ps1`):

| Hook | Guard mode | What it checks |
| :--- | :--- | :--- |
| `pre-commit` | `-Mode Staged` | staged files, their names, the commit author; then the sanitizer (about a minute) |
| `commit-msg` | `-Mode CommitMsg` | the commit message |
| `pre-push` | `-Mode Push` | every pushed commit (added lines, messages, identities) and the pushed file tree; then the sanitizer |
| CI (`build.yml`) | `-Mode All -NoHistory -NoSanitizer` | the generic part only (CI has no local data): unknown e-mails and user folders |

Exit code: 0 clean, 1 blocked (findings), 2 error. Never bypass (`--no-verify`, `EGAS_SANITIZER=skip`): only the user
may decide that. `EGAS_SANITIZER` may point to another sanitizer path. The guard refuses to run inside the vault.

## History
2026-12-04: the private-key backup and the public certificate moved from `ssl-certificate\` to the vault; the GitHub
owner moved from `UpdateService.cs` / README / CHANGELOG / Release-Notes into `repository-owner.txt` (build-time);
real account ids and player names were replaced in tests; git history was rewritten to remove them, the owner name and
the author identity from all commits. The old in-repo paths `ssl-certificate\private\` and
`ssl-certificate\EpicGamesAccountSwitcher-CodeSigning.cer` must not be recreated.
2026-12-05: the private-data guard (`developer_tools\Guard-PrivateData.ps1`), the `commit-msg` hook and the CI step were
added; the agent files (`CLAUDE.md`, `AGENTS.md`, `GEMINI.md`) start with the mandatory private-data rule.

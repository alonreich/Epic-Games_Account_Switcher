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
    ssl-certificate\EpicGamesAccountSwitcher-CodeSigning.cer      public certificate (attached to releases)
    ssl-certificate\private\codesign.pfx            password-protected private-key backup (offline backup!)
```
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

## Checking
Run the sanitizer on the repository (it also checks git history and what GitHub still has):
```powershell
& "..\Sanitization\Compiled\ai-sanitize.exe" scan "."
```
Exit 0 = nothing Critical/High/Medium. Known false positive to ignore: NuGet version `3.3.1.70`
(`Sdcb.PaddleInference.runtime.win64.mkl`) looks like an IP address.

## History
2026-12-04: the private-key backup and the public certificate moved from `ssl-certificate\` to the vault; the GitHub
owner moved from `UpdateService.cs` / README / CHANGELOG / Release-Notes into `repository-owner.txt` (build-time);
real account ids and player names were replaced in tests; git history was rewritten to remove them, the owner name and
the author identity from all commits. The old in-repo paths `ssl-certificate\private\` and
`ssl-certificate\EpicGamesAccountSwitcher-CodeSigning.cer` must not be recreated.

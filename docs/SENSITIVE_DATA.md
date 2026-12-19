# Sensitive data: the private vault (read before touching certificates, keys, accounts or the release)

## Rule
**No personal data, keys, certificates, passwords, account ids or real player names live inside the repository folder**,
not even git-ignored. Local tools, AI agents, zip/backup copies and the sanitizer read the whole folder, so "ignored" is not
"private". Private files live in the **private vault**, a sibling folder of the repository:

```
<parent folder>\
  Epic-Games_Account_Switcher\                      ← this repository (public)
  Projects_Sensitive_Data\Epic-Games_Account_Switcher\   ← the vault (never in this repository)
    AGENT_NOTES.md                                  private notes every AI agent reads before any work (AGENTS.md / CLAUDE.md / GEMINI.md)
    repository-owner.txt                            GitHub owner of the release repository (one line)
    private-terms.txt                               optional: more private values the leak check must block (one per line)
    private-sources.txt                             where the leak check reads this PC's saved account names, e-mails and ids
    ssl-certificate\EpicGamesAccountSwitcher-CodeSigning.cer      public certificate (attached to releases)
    ssl-certificate\private\codesign.pfx            password-protected private-key backup (offline backup!)
```
Notes about anything that is not part of this repository (other projects, tools, folders or settings of the machine)
belong in the vault's `AGENT_NOTES.md` too; the repository only points there.

Override the location with the environment variable **`EGAS_SENSITIVE_DIR`** (full path of the vault). Every consumer
below uses the same rule: `EGAS_SENSITIVE_DIR`, else `<repo>\..\Projects_Sensitive_Data\Epic-Games_Account_Switcher`.

Never write a real value into this project, not even in a comment, a test, an example, a doc or a commit message: real account
names, nicknames, e-mails, account ids, the Windows user name, the PC name, the GitHub owner, keys, certificates, passwords.
Use invented values (`Player-A1`, `user@example.com`).

## Who reads the vault
| Consumer | Reads | Without it |
| :--- | :--- | :--- |
| AI agents (`AGENTS.md`, `CLAUDE.md`, `GEMINI.md`, `docs\index.md` step 0) | `AGENT_NOTES.md`, before any work | The agent stops and asks the user. Never copy its content into the repository. |
| `Directory.Build.props` (every build) | `repository-owner.txt` → `AssemblyMetadata("RepositoryOwner")`. On GitHub Actions `GITHUB_REPOSITORY_OWNER` is used instead (set automatically). | App builds and runs normally; `UpdateService.HasUpdateSource` is false: "Check for updates" says the build does not know where updates are published, and the uninstall entry has no About link. |
| `UpdateService.RepositoryOwner` / `RepositoryUrl` (runtime) | the embedded metadata above | see above |
| `developer_tools\Copy-PublicCertificate.ps1` (build step in `build\app.json`) | `ssl-certificate\EpicGamesAccountSwitcher-CodeSigning.cer` → copied to `compiled\` and attached to the release | dev build: warning only; release build: error |
| `ssl-certificate\Sign-File.ps1` (legacy signer) | `ssl-certificate\private\codesign.pfx` only when the certificate is not in `Cert:\CurrentUser\My` | error if it is needed |
| `ssl-certificate\Create-CodeSigningCert.ps1` (one-time setup) | writes the `.cer` and `.pfx` into the vault; writes `thumbprint.txt` into the repo | — |
| `build\RepoBuild` signing | the signing key in `Cert:\CurrentUser\My` (no file at all) | dev builds stay unsigned; releases are blocked |
| `..\Sanitization\Compiled\ai-sanitize.exe` (`developer_tools\Sanitize_Check.cmd`, git hooks) | `private-terms.txt`, `private-sources.txt` (read only; the vault itself is never scanned) | the generic checks and the PC's own values still run |

`developer_tools\Release-Notes.ps1` takes the repository address from `git remote get-url origin` (not from a file).
`README.md` (`../../releases/…`) and `docs\CHANGELOG.md` (`../../../releases/…`, one level deeper) use relative links, so no
owner name is written in them.

## What stays in the repository on purpose
- `ssl-certificate\thumbprint.txt`: the SHA-1 thumbprint of the public certificate. It is a hash, not a secret. Every build
  embeds it so the in-app updater only accepts installers signed by this certificate; CI builds need it too.
- `ssl-certificate\Create-CodeSigningCert.ps1`, `Sign-File.ps1`, `README.md`: scripts and instructions only.
- Never recreate `ssl-certificate\private\` or `ssl-certificate\EpicGamesAccountSwitcher-CodeSigning.cer` in the repository:
  both live only in the vault.

## Tests and docs
- Tests use invented values: account ids like `0123456789abcdef0123456789abcdef`, names like `Player-A`.
- Live tests (`GameSyncLiveTests`) take the real account id from the environment (`EGAS_LIVE_ACCOUNT`), never from code.
- Docs never name real accounts, players, e-mails, PC names or Windows user names.
- Build output (`bin\`, `obj\`, `compiled\`, `Payload\`) is git-ignored and regenerated; it contains local paths by nature
  (NuGet cache, project path). Delete it before sharing the folder as a zip.

## Checking: mandatory before EVERY commit and EVERY push
Humans and AI agents alike. Nothing is committed or pushed until the check is clean or every finding is explained.

1. **Run the shared leak check** on this project folder (never on the vault):
   ```powershell
   .\developer_tools\Sanitize_Check.cmd
   ```
   It knows the usual patterns and also the REAL values of this PC: the Windows user name, the PC name, the git identity,
   the vault's `private-terms.txt`, and what the vault's `private-sources.txt` lists (the saved account names, e-mails and
   ids in `%LOCALAPPDATA%\EpicAccountSwitcher`, Fortnite's per-account folder names). It never writes them anywhere.
   Exit 0 = safe. Full report: `..\Sanitization\Compiled\ai-sanitize.exe scan .`
2. **Read every finding** and decide for each one:
   - **Real leak**: remove it from the project (keep it in the vault), run again. A value that already reached a commit
     needs that commit fixed before it is pushed; ask the user before rewriting anything.
   - **Clearly a false positive**: leave the code alone and add a line to `build\sanitize-allowlist.txt`.
   - **Not sure**: stop and ask the user to decide.

The shared git hooks (`pre-commit`, `pre-push`, installed by `..\Sanitization\developer_tools\Sync-Projects.ps1`) run the
same check, and CI (`.github\workflows\leak-check.yml`) checks what each push adds. Never bypass them (`--no-verify`): only the
user may decide that.

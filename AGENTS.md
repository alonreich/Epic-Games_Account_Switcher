# Agent instructions

> ## STOP. PRIVATE DATA RULE. READ THIS FIRST, EVERY TIME. NO EXCEPTIONS.
>
> **This repository is PUBLIC. Private, sensitive and personal data is NEVER inside this project folder.** It lives ONLY
> in the private vault, a separate folder OUTSIDE the project folder, next to it (path from this repository's root):
>
> **`..\Projects_Sensitive_Data\Epic-Games_Account_Switcher\`**
> (the environment variable `EGAS_SENSITIVE_DIR` overrides the location; the full path is in nothing public)
>
> The vault is never public, never committed, never copied into this project and never scanned by the sanitizer.
> Never write a real value into this project, not even in a comment, a test, an example, a doc or a commit message:
> real account names, nicknames, e-mails, account ids, the Windows user name, the PC name, the GitHub owner, keys,
> certificates, passwords. Use invented values (`Player-A1`, `user@example.com`).
> Notes about anything that is not part of this repository (other projects, tools, folders or settings of this machine)
> are private too: they live only in the vault's `AGENT_NOTES.md` (step 1 below). Read them there; never write them here.
>
> **MANDATORY FLOW BEFORE EVERY `git commit` AND EVERY `git push`:**
> 1. Run the sanitizer on THIS PROJECT FOLDER ONLY (never on the vault folder):
>    from this repository's root: `& "..\Sanitization\Compiled\ai-sanitize.exe" scan (Get-Location)`
> 2. Run the private-data guard: `powershell -ExecutionPolicy Bypass -File developer_tools\Guard-PrivateData.ps1`
>    It looks for the REAL account names, nicknames, e-mails and ids of this PC (read at run time, never stored) in the
>    files, file names, commit messages and the whole git history, and then runs step 1 itself, so the guard alone
>    covers both steps. The git hooks run it on every commit and push and block them when it finds anything.
> 3. READ EVERY FINDING of both outputs and decide for each one:
>    - **Real leak** (anything real or personal from this PC): remove it from the project (keep it in the vault), run again.
>    - **Clearly a false positive**: say why in your reply to the user.
>    - **Not sure**: STOP and ask the user to decide. Never guess, never commit or push while unsure.
> 4. Commit or push only when both are clean, or every remaining finding is explained as a false positive.
>
> Never bypass the hooks, the guard or the sanitizer (`git commit --no-verify`, `git push --no-verify`,
> `EGAS_SANITIZER=skip`): only the user may decide that. Details: `docs\SENSITIVE_DATA.md`.

1. Before ANY work on this project, read the private agent notes: `..\Projects_Sensitive_Data\Epic-Games_Account_Switcher\AGENT_NOTES.md` (vault next to this repository; override with the environment variable `EGAS_SENSITIVE_DIR`; see docs\SENSITIVE_DATA.md). They hold rules that are kept out of this public repository on purpose. Follow them, never copy their content into this repository, and if the file cannot be read, stop and ask the user before doing anything else.
2. Then read `docs\index.md` (mandatory onboarding: architecture, rules, workflow; `project_structure.txt` only points there).

## This project

- **Entry doc:** steps 1 and 2 above, then only the docs `docs\index.md` names for your task.
- **Changelog:** technical line at the top of `docs\changes.md`, `## [Unreleased]`, with the user line under it as `  - Public: ...`. `docs\CHANGELOG.md` is generated from it at release: never edit it.
- **Build and test:** `powershell -ExecutionPolicy Bypass -File developer_tools\Run-Checks.ps1` (the git hooks run it too).
- **Leak check:** use `Sanitize_Check.cmd` while working; before the commit, the guard above decides. Its false alarms go into `developer_tools\private-data-allow.txt`.
- This file, `CLAUDE.md` and `GEMINI.md` stay identical.

<!-- shared:start (same text in every repository; edit it only in Sanitization/docs/agents/AGENTS.shared.md) -->
## The order of work (every task, every project)

1. **Look.** `git status -sb`. Files that were already changed belong to someone else: do not edit, revert or commit them unless the task needs it.
2. **Read little.** Open the entry doc named under "This project", then only the docs it points to for your task. Search big files instead of reading them whole. Do not re-read what you already have.
3. **Change the code.** Put no comments in it: what must be remembered goes into the docs.
4. **Docs and changelog, in the same change.** Correct every doc your change made wrong. Add to the top of the pending changelog section:
   - one plain-English line for users, if they will notice the change: what is better for them, no file names, no jargon. Users read it as "what is new" on the release page and in the in-app update.
   - one technical line for developers.
5. **Remove comments.** Run `.\developer_tools\Find_and_Remove_Comments.cmd` and read the list, then answer it: `"y" | .\developer_tools\Find_and_Remove_Comments.cmd`. It has no switches and looks only at uncommitted files. Line numbers have moved now: if (and only if) you edit a listed file again, read it again first.
6. **Build and test** with the command under "This project". If you must fix code, repeat 5 and 6.
7. **Check for leaks.** Run `.\developer_tools\Sanitize_Check.cmd` (about a second; it covers changed, staged and untracked files, unpushed commits and the commit identity). Judge every `LEAK` line:
   - real (a name, e-mail, PC, path, key or address of a real person or machine): replace it with an invented value. If it is already in a commit, stop and ask the user: that needs a history rewrite.
   - false alarm (a link, id, version, test value or update address the code needs): leave the code alone and add a line to `build/sanitize-allowlist.txt`.
   - not sure: ask the user.
8. **Commit and push, without asking,** once 4 to 7 are done and clean. One commit per finished change, only your own files (`git add -- <paths>`). `git fetch`, then push to `main`. Open a pull request only if `main` is protected. If the remote has commits you do not have, rebase only when your working tree is clean and there is no conflict; otherwise stop and report.

A change that touches only docs skips 5 and 6.

**Only when the user asks for it by name:** `.\build.cmd` (public release; use `.\dev_build.cmd` for a local build), deleting files, `git reset`, `restore`, `checkout --`, `clean`, `branch -D`, `push --force`, rewriting history, `ai-sanitize fix --all`.

**Never:** `--no-verify` or any other way around a hook or gate; a secret or real personal data in a file, test, doc, commit message or output; anything that costs money.

**End of task:** say what is done, what is pending and what you need from the user. Report a failed or skipped test as it is.
<!-- shared:end -->

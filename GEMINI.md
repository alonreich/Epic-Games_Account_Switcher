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

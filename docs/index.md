# Documentation Index

AI agents: first read the private agent notes in the vault (`AGENT_NOTES.md`, see `SENSITIVE_DATA.md`). Then start with **`../project_structure.txt`**. It is the mandatory onboarding file for humans and AI agents: architecture, file map, rules and the change-logging workflow.

| Document | Audience | Purpose |
| :--- | :--- | :--- |
| `../project_structure.txt` | Agents / developers | Architecture, file map, non-negotiable rules, task checklist. |
| `GAME_SYNC.md` | Agents / developers | Game settings add-on (#10): start-here for agents, maintenance runbook when Fortnite's menus change, installed OCR models, read → report → FIX IN GAME flow, measured screen map, rules, limits, live tests. |
| `GAME_SYNC_FLOW.md` | Agents / developers | Game settings add-on end to end: processes, data files, call flow read → report → fix → verify, dependency map, stop conditions. |
| `SENSITIVE_DATA.md` | Agents / maintainers | The private vault outside the repo (certificates, key backup, repository owner): layout, `EGAS_SENSITIVE_DIR`, who reads it, how to check with the sanitizer. |
| `RELEASING.md` | Maintainers | Versioning, build, signing, release and update pipeline. |
| `changes.md` | Agents / developers | Internal technical log. Every change is added under `[Unreleased]` with a plain-English `Public:` line. |
| `CHANGELOG.md` | Users | Public "What's new" history (all versions, newest first). Generated at release time. |
| `../ssl-certificate/README.md` | Maintainers | Free self-signed code-signing setup and limits. |
| `../README.md` | Users | Download, install, verify, update. |

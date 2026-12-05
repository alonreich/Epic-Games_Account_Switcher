<#
.SYNOPSIS
    Turns on the repository's git hooks (.githooks): checks run by themselves before every commit and push, so a change
    that leaks private data, breaks the build, a test, the window markup or the strings is stopped right away, whoever
    made it. pre-commit, commit-msg and pre-push first run the private-data guard (Guard-PrivateData.ps1: the real account
    names, e-mails and ids of this PC, then the sanitizer); pre-commit and pre-push then run the checks (Run-Checks.ps1).
    Run once per clone:   powershell -ExecutionPolicy Bypass -File developer_tools\Install-GitHooks.ps1
    Never bypass them. Only the user may decide an emergency bypass (git --no-verify); AI agents never do.
#>
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
git -C $repo config core.hooksPath .githooks
if ($LASTEXITCODE -ne 0) { throw 'git config failed.' }
Write-Host 'Git hooks on: the private-data guard runs before every commit (files and message) and push (developer_tools\Guard-PrivateData.ps1); pre-commit then runs the fast checks, pre-push all checks (developer_tools\Run-Checks.ps1).' -ForegroundColor Green

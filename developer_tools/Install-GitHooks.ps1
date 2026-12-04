<#
.SYNOPSIS
    Turns on the repository's git hooks (.githooks): checks run by themselves before every commit and push, so a change
    that breaks the build, a test, the window markup or the strings is stopped right away, whoever made it.
    Run once per clone:   powershell -ExecutionPolicy Bypass -File developer_tools\Install-GitHooks.ps1
    Bypass once (emergencies only):   git commit --no-verify   /   git push --no-verify
#>
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
git -C $repo config core.hooksPath .githooks
if ($LASTEXITCODE -ne 0) { throw 'git config failed.' }
Write-Host 'Git hooks on: pre-commit runs the fast checks, pre-push runs all checks (developer_tools\Run-Checks.ps1).' -ForegroundColor Green

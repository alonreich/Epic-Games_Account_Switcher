<#
.SYNOPSIS
    The project's safety net: builds the app and runs every check. Git runs it automatically (see Install-GitHooks.ps1):
    -Fast before each commit, the full run (with the end-to-end smoke test) before each push.

.DESCRIPTION
    1. Strings.resx is up to date (developer_tools\Extract-Strings.ps1 -Check).
    2. dotnet test: builds Globals, the app and the tests, then runs unit, contract and string-coverage tests.
       Without -Fast it also runs the smoke test, which starts the built app in dev mode with an empty temporary data
       folder, checks the main window and Settings, and closes it again (skipped when a dev instance is running).

    Run by hand:   powershell -ExecutionPolicy Bypass -File developer_tools\Run-Checks.ps1 [-Fast]
    Exit code 0 = all good.
#>
param([switch]$Fast)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
Push-Location $repo
try {
    Write-Host '[checks] Strings.resx...' -ForegroundColor Cyan
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Extract-Strings.ps1') -Check
    if ($LASTEXITCODE -ne 0) { Write-Host '[checks] FAILED: run developer_tools\Extract-Strings.ps1 and stage Strings.resx.' -ForegroundColor Red; exit 1 }

    $testArgs = @('test', 'Epic-Games_Account_Switcher-Tests/Epic-Games_Account_Switcher-Tests.csproj', '-v', 'minimal', '--nologo')
    if ($Fast) { $testArgs += @('--filter', 'TestCategory!=Smoke'); Write-Host '[checks] Build + tests (fast)...' -ForegroundColor Cyan }
    else { Write-Host '[checks] Build + all tests (with app smoke test)...' -ForegroundColor Cyan }
    & dotnet @testArgs
    if ($LASTEXITCODE -ne 0) { Write-Host '[checks] FAILED: fix the build or the failing tests above.' -ForegroundColor Red; exit 1 }

    Write-Host '[checks] All good.' -ForegroundColor Green
    exit 0
}
finally { Pop-Location }

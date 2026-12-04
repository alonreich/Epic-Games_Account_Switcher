<#
.SYNOPSIS
    Runs the test project one test FILE at a time and writes one result log per test file into .\logs\.

.DESCRIPTION
    For every *.cs file in Epic-Games_Account_Switcher-Tests that holds a [TestClass]:
      logs\<TestFile>.log    console output of that file's tests (overwritten on every run, never appended)
      logs\<TestFile>\       artifacts (TRX report); emptied before each run
    The test project is built once, then each file's classes run with `dotnet test --no-build --filter`.
    .\logs\ is git-ignored. Known defects are marked [KnownDefect("QA #n")] and show as Skipped with their real failure.

    Run:   powershell -ExecutionPolicy Bypass -File developer_tools\Run-Tests.ps1 [-Fast] [-File QaRegressionTests]
           -Fast  skips the desktop smoke tests (TestCategory Smoke), like Run-Checks.ps1 -Fast.
           -File  runs only the named test file(s) (without .cs).
    Exit code 0 = every file passed.
#>
param([switch]$Fast, [string[]]$File)

$ErrorActionPreference = 'Stop'
# "-File A,B" arrives as one string when called through powershell -File.
if ($File) { $File = @($File | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ }) }
$repo = Split-Path -Parent $PSScriptRoot
$testDir = Join-Path $repo 'Epic-Games_Account_Switcher-Tests'
$project = Join-Path $testDir 'Epic-Games_Account_Switcher-Tests.csproj'
$logs = Join-Path $repo 'logs'

# Replaces this PC's profile path, computer name and Windows user name with placeholders.
function Hide-PersonalData([string]$text) {
    if (-not $text) { return $text }
    $text = $text -replace [regex]::Escape($env:USERPROFILE), '%USERPROFILE%'
    $text = $text -replace ('(?i)(?<![A-Za-z0-9])' + [regex]::Escape($env:COMPUTERNAME) + '(?![A-Za-z0-9])'), 'MY-PC'
    $text = $text -replace ('(?i)(?<![A-Za-z0-9])' + [regex]::Escape($env:USERNAME) + '(?![A-Za-z0-9])'), 'user'
    return $text
}
New-Item -ItemType Directory -Force -Path $logs | Out-Null

Write-Host '[tests] Building...' -ForegroundColor Cyan
& dotnet build $project -v minimal --nologo
if ($LASTEXITCODE -ne 0) { Write-Host '[tests] Build failed.' -ForegroundColor Red; exit 1 }

$failed = @()
foreach ($cs in Get-ChildItem -Path $testDir -Filter *.cs -File) {
    $name = [IO.Path]::GetFileNameWithoutExtension($cs.Name)
    if ($File -and ($File -notcontains $name)) { continue }
    $text = Get-Content -Raw -Path $cs.FullName
    if ($text -notmatch '\[TestClass') { continue }
    $ns = [regex]::Match($text, 'namespace\s+([\w\.]+)').Groups[1].Value
    $classes = [regex]::Matches($text, '\[TestClass[^\]]*\](?:\s*\[[^\]]+\])*\s*public\s+(?:sealed\s+|static\s+)*class\s+(\w+)') | ForEach-Object { $_.Groups[1].Value }
    if (-not $classes) { continue }

    $filter = ($classes | ForEach-Object { "FullyQualifiedName~$ns.$_." }) -join '|'
    if ($Fast) { $filter = "($filter)&TestCategory!=Smoke" }

    $logFile = Join-Path $logs ($name + '.log')
    $artifacts = Join-Path $logs $name
    if (Test-Path $artifacts) { Remove-Item -Recurse -Force -Path $artifacts }
    New-Item -ItemType Directory -Force -Path $artifacts | Out-Null

    Write-Host "[tests] $name" -ForegroundColor Cyan
    # dotnet writes failures to stderr; keep them as log text instead of a PowerShell error.
    $ErrorActionPreference = 'Continue'
    # MSTest.DeploymentEnabled=false: no "Deploy_<user> <time>" folder named after the Windows user.
    $out = & dotnet test $project --no-build --nologo --filter $filter --results-directory $artifacts `
        --logger "trx;LogFileName=$name.trx" --logger 'console;verbosity=normal' '--' 'MSTest.DeploymentEnabled=false' 2>&1 | ForEach-Object { Hide-PersonalData "$_" }
    $code = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    $out | Out-File -FilePath $logFile -Encoding utf8 -Force
    # The TRX report records the PC and user name: scrub it like the log (no personal data in the project folder,
    # not even git-ignored; docs\SENSITIVE_DATA.md).
    Get-ChildItem -Path $artifacts -Recurse -File | ForEach-Object {
        $text = [IO.File]::ReadAllText($_.FullName)
        [IO.File]::WriteAllText($_.FullName, (Hide-PersonalData $text), [Text.UTF8Encoding]::new($false))
    }
    $summary = $out | Where-Object { $_ -match '^\s*(Passed!|Failed!|Total tests|\s*Passed:|\s*Failed:|\s*Skipped:)' -or $_ -match 'No test matches' }
    $summary | ForEach-Object { Write-Host "    $_" }
    if ($code -ne 0 -and -not ($out -match 'No test matches')) { $failed += $name }
}

if ($failed.Count -gt 0) { Write-Host ('[tests] FAILED: ' + ($failed -join ', ') + ' (see logs\<file>.log)') -ForegroundColor Red; exit 1 }
Write-Host '[tests] All test files passed. Logs: logs\' -ForegroundColor Green
exit 0

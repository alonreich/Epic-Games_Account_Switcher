<#
.SYNOPSIS
  Copies the PUBLIC code-signing certificate from the private vault into compiled\ so the release can attach it.

.DESCRIPTION
  Certificates never live inside the repository (docs\SENSITIVE_DATA.md). The public certificate is kept in
  <vault>\ssl-certificate\EpicGamesAccountSwitcher-CodeSigning.cer, where
  <vault> = ..\Projects_Sensitive_Data\Epic-Games_Account_Switcher next to the repo, or $env:EGAS_SENSITIVE_DIR.
  Called by build\app.json (build step) with -Mode release|dev.
  release: a missing certificate is an error (every release attaches it). dev: a warning only.
#>
param([ValidateSet('release', 'dev')][string]$Mode = 'dev')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$vault = if ($env:EGAS_SENSITIVE_DIR) { $env:EGAS_SENSITIVE_DIR } else { Join-Path (Split-Path $root -Parent) 'Projects_Sensitive_Data\Epic-Games_Account_Switcher' }
$cer = Join-Path $vault 'ssl-certificate\EpicGamesAccountSwitcher-CodeSigning.cer'
$outDir = Join-Path $root 'compiled'
if (-not (Test-Path -LiteralPath $cer)) {
    if ($Mode -eq 'release') { Write-Host "[CERT] ERROR: public certificate not found in the private vault: $cer (see docs\SENSITIVE_DATA.md)." -ForegroundColor Red; exit 1 }
    Write-Host "[CERT] Public certificate not in the private vault ($cer); the dev build continues without it." -ForegroundColor Yellow
    exit 0
}
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
Copy-Item -LiteralPath $cer -Destination (Join-Path $outDir (Split-Path $cer -Leaf)) -Force
Write-Host "[CERT] Public certificate copied to compiled\ for the release assets."
exit 0

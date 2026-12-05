<#
.SYNOPSIS
    Private-data guard: stops the real account names, e-mails and account ids of THIS PC (and other private values) from
    reaching git, then runs the sanitizer. The git hooks run it before every commit and push; CI runs the generic part.

.DESCRIPTION
    Real values are read at run time from local sources only. They are never written to any file and are masked in the
    output ("Wo***er"):
      - every accounts.json under %LOCALAPPDATA%\EpicAccountSwitcher (saved account names, e-mails and ids)
      - Fortnite's per-account folders (%LOCALAPPDATA%\FortniteGame\Saved\Cloud\<account id>)
      - the private vault (EGAS_SENSITIVE_DIR, else ..\Projects_Sensitive_Data\Epic-Games_Account_Switcher next to the
        repository): repository-owner.txt and the optional private-terms.txt (one private value per line)
      - the Windows user name, the PC name and the global git identity (when set)
    Generic checks need no local data (they also run on CI): e-mail addresses and C:\Users\<name> paths that are not
    public placeholders (developer_tools\private-data-allow.txt).
    Then the sanitizer (EGAS_SANITIZER, else ..\Sanitization\Compiled\ai-sanitize.exe next to the repository) scans the
    project folder (never the vault). Its findings block too, except files that are git-ignored and were never committed
    (build output: it cannot reach git).

    Modes:
      -Mode Staged                        pre-commit: staged files, their names and the commit identity; then the sanitizer
      -Mode CommitMsg -MessageFile <f>    commit-msg: the commit message
      -Mode Push                          pre-push: the commits being pushed (messages, identities, every added line) and
                                          the pushed trees; then the sanitizer
      -Mode All                           by hand and CI: the working folder (tracked + untracked, not ignored), all git
                                          history (unless -NoHistory); then the sanitizer (unless -NoSanitizer)

    Exit code: 0 = clean, 1 = findings (the commit / push is blocked), 2 = error.
    AI agents: read every finding. Real leak: fix it (move the value to the vault). Clearly a false positive: say why.
    Not sure: stop and ask the user. Never bypass (git --no-verify, EGAS_SANITIZER=skip): only the user may decide that.
    A real value that is fine where it is goes into the vault's private-data-allow.txt ("value" or "value | path glob").

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File developer_tools\Guard-PrivateData.ps1
#>
param(
    [ValidateSet('Staged', 'CommitMsg', 'Push', 'All')][string]$Mode = 'All',
    [string]$MessageFile,
    [switch]$NoHistory,
    [switch]$NoSanitizer
)

$ErrorActionPreference = 'Stop'
$script:Utf8 = New-Object System.Text.UTF8Encoding($false)
try { [Console]::OutputEncoding = $script:Utf8 } catch { }

$script:Findings = New-Object System.Collections.Generic.List[object]
$script:FindingKeys = @{}
$script:Terms = New-Object System.Collections.Generic.List[object]
$script:TermKeys = @{}
$script:SourceCounts = [ordered]@{}

function Out-Line([string]$text) { Write-Host $text }

# ---------------------------------------------------------------- git helpers

function Format-Arg([string]$a) {
    if ($a -match '[\s"]') { return '"' + ($a -replace '"', '\"') + '"' }
    return $a
}

function Invoke-GitText([string[]]$GitArgs, [switch]$AllowFailure) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = 'git'
    $psi.Arguments = (@('-c', 'core.quotepath=off') + $GitArgs | ForEach-Object { Format-Arg $_ }) -join ' '
    $psi.WorkingDirectory = $script:Repo
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = $script:Utf8
    $p = [System.Diagnostics.Process]::Start($psi)
    $err = $p.StandardError.ReadToEndAsync()
    $out = $p.StandardOutput.ReadToEnd()
    $p.WaitForExit()
    if ($p.ExitCode -ne 0) {
        if ($AllowFailure) { return $null }
        throw ('git ' + $psi.Arguments + ' failed: ' + $err.Result.Trim())
    }
    return $out
}

function Open-BlobReader {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = 'git'
    $psi.Arguments = 'cat-file --batch'
    $psi.WorkingDirectory = $script:Repo
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    return [System.Diagnostics.Process]::Start($psi)
}

function Read-Blob($reader, [string]$sha) {
    $reader.StandardInput.Write($sha + "`n")
    $reader.StandardInput.Flush()
    $s = $reader.StandardOutput.BaseStream
    $header = New-Object System.IO.MemoryStream
    while ($true) {
        $b = $s.ReadByte()
        if ($b -lt 0) { throw 'git cat-file ended early.' }
        if ($b -eq 10) { break }
        $header.WriteByte([byte]$b)
    }
    $parts = [System.Text.Encoding]::ASCII.GetString($header.ToArray()).Split(' ')
    if ($parts.Length -lt 3) { return $null }   # "<sha> missing"
    $size = [int64]$parts[2]
    $buffer = New-Object byte[] $size
    $read = 0
    while ($read -lt $size) {
        $n = $s.Read($buffer, $read, [int]($size - $read))
        if ($n -le 0) { throw 'git cat-file ended early.' }
        $read += $n
    }
    [void]$s.ReadByte()
    return , $buffer
}

function ConvertTo-Text([byte[]]$bytes) {
    if ($null -eq $bytes -or $bytes.Length -eq 0) { return '' }
    if ($bytes.Length -gt 8MB) { return $null }
    if ($bytes.Length -ge 2 -and $bytes[0] -eq 0xFF -and $bytes[1] -eq 0xFE) { return [System.Text.Encoding]::Unicode.GetString($bytes, 2, $bytes.Length - 2) }
    if ($bytes.Length -ge 2 -and $bytes[0] -eq 0xFE -and $bytes[1] -eq 0xFF) { return [System.Text.Encoding]::BigEndianUnicode.GetString($bytes, 2, $bytes.Length - 2) }
    if ([Array]::IndexOf($bytes, [byte]0, 0, [Math]::Min($bytes.Length, 8000)) -ge 0) { return $null }   # binary
    return $script:Utf8.GetString($bytes)
}

# ---------------------------------------------------------------- private values of this PC

function Add-Count([string]$source) {
    if ($script:SourceCounts.Contains($source)) { $script:SourceCounts[$source]++ } else { $script:SourceCounts[$source] = 1 }
}

function Add-Term([string]$text, [string]$source, [switch]$Exact) {
    if ([string]::IsNullOrWhiteSpace($text)) { return }
    $t = $text.Trim().Trim('.', ',', ';', ':', '"', "'", '<', '>')
    if ($t.Length -lt 4) { return }
    $key = $t.ToLowerInvariant()
    if ($script:TermKeys.ContainsKey($key)) { return }
    $script:TermKeys[$key] = $true
    if ($Exact) { $core = [regex]::Escape($t) }
    else {
        # "Player-A1" also finds "player_a1", "PlayerA1" and "player a1".
        $pieces = @($t -split '[-_. ]+' | Where-Object { $_ } | ForEach-Object { [regex]::Escape($_) })
        if ($pieces.Count -eq 0) { return }
        $core = $pieces -join '[-_. ]?'
    }
    $script:Terms.Add([pscustomobject]@{ Text = $t; Source = $source; Core = $core })
    Add-Count $source
}

function Add-Email([string]$email, [string]$source) {
    if ([string]::IsNullOrWhiteSpace($email) -or $email -notmatch '@') { return }
    Add-Term $email $source -Exact
    $local = $email.Split('@')[0]
    if ($local.Length -ge 5) { Add-Term $local ($source + ' (name part)') }
}

function Get-VaultFolder {
    if ($env:EGAS_SENSITIVE_DIR) { return $env:EGAS_SENSITIVE_DIR }
    return Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'Projects_Sensitive_Data\Epic-Games_Account_Switcher'
}

function Read-ValueLines([string]$path) {
    if (-not (Test-Path -LiteralPath $path)) { return @() }
    return @(Get-Content -LiteralPath $path -Encoding UTF8 | ForEach-Object { $_.Trim() } | Where-Object { $_ -and -not $_.StartsWith('#') })
}

function Import-PrivateValues {
    $app = Join-Path $env:LOCALAPPDATA 'EpicAccountSwitcher'
    if (Test-Path -LiteralPath $app) {
        foreach ($file in Get-ChildItem -LiteralPath $app -Filter 'accounts.json' -Recurse -File -ErrorAction SilentlyContinue) {
            try { $accounts = ConvertFrom-Json (Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8) } catch { continue }
            foreach ($a in $accounts) {
                # Only names, e-mails and ids are used. Sign-in data and passwords are never read into the guard.
                if ($a.PSObject.Properties['Name']) { Add-Term ([string]$a.Name) 'saved account name' }
                if ($a.PSObject.Properties['Email']) { Add-Email ([string]$a.Email) 'saved account e-mail' }
                if ($a.PSObject.Properties['Id']) { Add-Term ([string]$a.Id) 'saved account id' -Exact }
            }
        }
    }
    $cloud = Join-Path $env:LOCALAPPDATA 'FortniteGame\Saved\Cloud'
    if (Test-Path -LiteralPath $cloud) {
        foreach ($d in Get-ChildItem -LiteralPath $cloud -Directory -ErrorAction SilentlyContinue) {
            if ($d.Name -match '^[0-9a-fA-F]{32}$') { Add-Term $d.Name 'Fortnite account folder (id)' -Exact }
        }
    }
    $vault = Get-VaultFolder
    foreach ($v in Read-ValueLines (Join-Path $vault 'repository-owner.txt')) { Add-Term $v 'vault repository-owner.txt' }
    foreach ($v in Read-ValueLines (Join-Path $vault 'private-terms.txt')) { if ($v -match '@') { Add-Email $v 'vault private-terms.txt' } else { Add-Term $v 'vault private-terms.txt' } }
    # On CI these belong to the build machine (runneradmin, a random host name), not to a person.
    if ($env:GITHUB_ACTIONS -ne 'true') {
        Add-Term $env:USERNAME 'Windows user name'
        Add-Term $env:COMPUTERNAME 'PC name'
    }
    $gitName = Invoke-GitText @('config', '--global', 'user.name') -AllowFailure
    $gitEmail = Invoke-GitText @('config', '--global', 'user.email') -AllowFailure
    if ($gitName) { Add-Term $gitName.Trim() 'global git name' }
    if ($gitEmail) { Add-Email $gitEmail.Trim() 'global git e-mail' }

    # Private exceptions (real values that are fine in one place) live in the vault too.
    $script:PrivateAllow = @()
    foreach ($v in Read-ValueLines (Join-Path $vault 'private-data-allow.txt')) {
        $parts = $v.Split('|')
        $script:PrivateAllow += , @($parts[0].Trim(), $(if ($parts.Length -gt 1) { $parts[1].Trim() } else { '' }))
    }
}

function Import-PublicAllowList {
    $script:AllowEmails = @{}; $script:AllowDomains = @{}; $script:AllowUserPaths = @{}
    foreach ($v in Read-ValueLines (Join-Path $PSScriptRoot 'private-data-allow.txt')) {
        $i = $v.IndexOf(':')
        if ($i -lt 0) { continue }
        $kind = $v.Substring(0, $i).Trim().ToLowerInvariant()
        $value = $v.Substring($i + 1).Trim().ToLowerInvariant()
        switch ($kind) {
            'email' { $script:AllowEmails[$value] = $true }
            'domain' { $script:AllowDomains[$value] = $true }
            'userpath' { $script:AllowUserPaths[$value] = $true }
        }
    }
}

function Build-Regexes {
    $opts = [System.Text.RegularExpressions.RegexOptions]'IgnoreCase, CultureInvariant'
    $script:TermRegex = $null
    if ($script:Terms.Count -gt 0) {
        $alts = for ($i = 0; $i -lt $script:Terms.Count; $i++) { '(?<t' + $i + '>' + $script:Terms[$i].Core + ')' }
        $script:TermRegex = New-Object regex ('(?<![A-Za-z0-9])(?:' + ($alts -join '|') + ')(?![A-Za-z0-9])'), $opts
    }
    $script:EmailRegex = New-Object regex '(?<![A-Za-z0-9._%+-])[A-Za-z0-9._%+-]+@(?<domain>[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.(?<tld>[A-Za-z]{2,}))(?![A-Za-z0-9])', $opts
    $script:UserPathRegex = New-Object regex '(?:\b[A-Za-z]:\\{1,2}|(?<![A-Za-z0-9])/[A-Za-z]/)Users(?:\\{1,2}|/)(?<name>[A-Za-z0-9][^\\/\s"''<>|*?:,;%$`{}()\[\]]*)', $opts
    # Not e-mail addresses: "icon@2x.png" and similar.
    $script:FileTlds = @{}
    foreach ($t in 'png', 'jpg', 'jpeg', 'gif', 'svg', 'ico', 'webp', 'bmp', 'dll', 'exe', 'json', 'xml', 'xaml', 'cs', 'md', 'txt', 'ps1', 'js', 'ts', 'css', 'html', 'zip', 'pdb') { $script:FileTlds[$t] = $true }
}

# ---------------------------------------------------------------- scanning

function Hide-Value([string]$v) {
    if ($v.Length -le 4) { return $v.Substring(0, 1) + '***' }
    return $v.Substring(0, 2) + '***' + $v.Substring($v.Length - 2)
}

function Hide-All([string]$s) {
    $evaluator = [System.Text.RegularExpressions.MatchEvaluator] { param($m) Hide-Value $m.Value }
    if ($script:TermRegex) { $s = $script:TermRegex.Replace($s, $evaluator) }
    return $script:EmailRegex.Replace($s, $evaluator)
}

function Test-PrivateAllowed([string]$value, [string]$path) {
    foreach ($a in $script:PrivateAllow) {
        if ([string]::Equals($a[0], $value, [System.StringComparison]::OrdinalIgnoreCase) -and ($a[1] -eq '' -or $path -like $a[1])) { return $true }
    }
    return $false
}

function Test-EmailAllowed($match) {
    $email = $match.Value.ToLowerInvariant()
    if ($script:AllowEmails.ContainsKey($email)) { return $true }
    if ($script:FileTlds.ContainsKey($match.Groups['tld'].Value.ToLowerInvariant())) { return $true }
    $d = $match.Groups['domain'].Value.ToLowerInvariant()
    while ($d) {
        if ($script:AllowDomains.ContainsKey($d)) { return $true }
        $i = $d.IndexOf('.')
        if ($i -lt 0) { break }
        $d = $d.Substring($i + 1)
    }
    return $false
}

function Add-Finding([string]$kind, [string]$source, [string]$where, [string]$value, [string]$lineText) {
    $masked = Hide-Value $value
    $key = $kind + '|' + $where + '|' + $value.ToLowerInvariant()
    if ($script:FindingKeys.ContainsKey($key)) { return }
    $script:FindingKeys[$key] = $true
    $context = $lineText
    if ($null -ne $context) {
        $context = $context.Trim()
        $at = $context.IndexOf($value, [System.StringComparison]::OrdinalIgnoreCase)
        if ($context.Length -gt 150) {
            $start = [Math]::Max(0, $at - 60)
            $context = $context.Substring($start, [Math]::Min(150, $context.Length - $start))
        }
        $context = (Hide-All $context).Replace('|', '\|')
    }
    $script:Findings.Add([pscustomobject]@{ Kind = $kind; Source = $source; Where = $where; Value = $masked; Context = $context })
}

function Get-LineStarts([string]$text) {
    $starts = New-Object System.Collections.Generic.List[int]
    $starts.Add(0)
    $i = $text.IndexOf("`n")
    while ($i -ge 0) { $starts.Add($i + 1); $i = $text.IndexOf("`n", $i + 1) }
    return , $starts.ToArray()
}

function Get-LineText([string]$text, [int[]]$starts, [int]$lineIndex) {
    $start = $starts[$lineIndex]
    $end = $(if ($lineIndex + 1 -lt $starts.Length) { $starts[$lineIndex + 1] - 1 } else { $text.Length })
    return $text.Substring($start, $end - $start).TrimEnd("`r")
}

# Scans one text. $path: file path (for allow rules); $where: what to print; $lineNumbers: real line numbers (history).
function Search-Text([string]$text, [string]$path, [string]$where, [int[]]$lineNumbers) {
    if ([string]::IsNullOrEmpty($text)) { return }
    $starts = $null
    $hits = New-Object System.Collections.Generic.List[object]
    if ($script:TermRegex) {
        foreach ($m in $script:TermRegex.Matches($text)) {
            if (Test-PrivateAllowed $m.Value $path) { continue }
            $source = 'private value'
            for ($i = 0; $i -lt $script:Terms.Count; $i++) { if ($m.Groups['t' + $i].Success) { $source = $script:Terms[$i].Source; break } }
            $hits.Add(@('private', $source, $m))
        }
    }
    foreach ($m in $script:EmailRegex.Matches($text)) {
        if (Test-EmailAllowed $m) { continue }
        if ($script:TermRegex -and $script:TermRegex.IsMatch($m.Value)) { continue }   # already reported as a private value
        $hits.Add(@('email', 'e-mail address', $m))
    }
    foreach ($m in $script:UserPathRegex.Matches($text)) {
        if ($script:AllowUserPaths.ContainsKey($m.Groups['name'].Value.ToLowerInvariant())) { continue }
        $hits.Add(@('user-path', 'Windows user folder in a path', $m.Groups['name']))
    }
    foreach ($h in $hits) {
        if ($null -eq $starts) { $starts = Get-LineStarts $text }
        $idx = [Array]::BinarySearch($starts, $h[2].Index)
        if ($idx -lt 0) { $idx = (-bnot $idx) - 1 }
        $lineNo = $(if ($lineNumbers) { $lineNumbers[[Math]::Min($idx, $lineNumbers.Length - 1)] } else { $idx + 1 })
        Add-Finding $h[0] $h[1] ($where + ':' + $lineNo) $h[2].Value (Get-LineText $text $starts $idx)
    }
}

function Search-WorkingFolder {
    $list = Invoke-GitText @('ls-files', '-z', '-co', '--exclude-standard')
    $paths = @($list.Split([char]0) | Where-Object { $_ })
    Search-Text ($paths -join "`n") '' 'file names'
    $n = 0
    foreach ($p in $paths) {
        $full = Join-Path $script:Repo $p
        if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { continue }
        $text = ConvertTo-Text ([System.IO.File]::ReadAllBytes($full))
        if ($null -eq $text) { continue }
        Search-Text $text $p $p $null
        $n++
    }
    return $n
}

function Search-Staged {
    $raw = Invoke-GitText @('diff', '--cached', '--raw', '-z', '--no-abbrev', '--no-renames', '--diff-filter=ACM')
    $tokens = $raw.Split([char]0)
    $reader = Open-BlobReader
    $n = 0
    $names = New-Object System.Collections.Generic.List[string]
    try {
        for ($i = 0; $i -lt $tokens.Length - 1; $i++) {
            if (-not $tokens[$i].StartsWith(':')) { continue }
            $meta = $tokens[$i].Split(' ')
            $path = $tokens[$i + 1]
            $i++
            $names.Add($path)
            if ($meta[1] -eq '160000') { continue }   # submodule
            $text = ConvertTo-Text (Read-Blob $reader $meta[3])
            if ($null -eq $text) { continue }
            Search-Text $text $path $path $null
            $n++
        }
    }
    finally { try { $reader.StandardInput.Close(); $reader.WaitForExit(5000) | Out-Null } catch { } }
    Search-Text ($names -join "`n") '' 'staged file names'
    foreach ($who in 'GIT_AUTHOR_IDENT', 'GIT_COMMITTER_IDENT') {
        $ident = Invoke-GitText @('var', $who) -AllowFailure
        if ($ident) { Search-Text ($ident -replace '\s+\d+\s+[+-]\d{4}\s*$', '') '' ('commit identity (' + $who + ')') $null }
    }
    return $n
}

function Search-Tree([string]$rev) {
    $raw = Invoke-GitText @('ls-tree', '-r', '-z', '--full-tree', $rev)
    $reader = Open-BlobReader
    $n = 0
    $names = New-Object System.Collections.Generic.List[string]
    try {
        foreach ($entry in $raw.Split([char]0)) {
            if (-not $entry) { continue }
            $tab = $entry.IndexOf("`t")
            $meta = $entry.Substring(0, $tab).Split(' ')
            $path = $entry.Substring($tab + 1)
            $names.Add($path)
            if ($meta[1] -ne 'blob') { continue }
            $text = ConvertTo-Text (Read-Blob $reader $meta[2])
            if ($null -eq $text) { continue }
            Search-Text $text $path ($path + ' @' + $rev.Substring(0, [Math]::Min(8, $rev.Length))) $null
            $n++
        }
    }
    finally { try { $reader.StandardInput.Close(); $reader.WaitForExit(5000) | Out-Null } catch { } }
    Search-Text ($names -join "`n") '' ('file names @' + $rev.Substring(0, [Math]::Min(8, $rev.Length)))
    return $n
}

# Commit messages, identities and every added line of the commits in the range (also lines removed again later).
function Search-History([string[]]$range) {
    $meta = Invoke-GitText (@('log') + $range + @('--format=%H%x1f%an <%ae>%x1f%cn <%ce>%x1f%B%x1e'))
    $commits = 0
    foreach ($rec in $meta.Split([char]0x1e)) {
        $f = $rec.Trim("`r", "`n").Split([char]0x1f)
        if ($f.Length -lt 4) { continue }
        $short = $f[0].Substring(0, 8)
        Search-Text ($f[1] + "`n" + $f[2]) '' ('commit ' + $short + ' identity') $null
        Search-Text $f[3] '' ('commit ' + $short + ' message') $null
        $commits++
    }
    $patch = Invoke-GitText (@('log') + $range + @('-p', '-U0', '--no-color', '--no-ext-diff', '--no-renames', '--format=@@EGAS-COMMIT %H'))
    $commit = ''; $path = ''; $newLine = 0; $inHeader = $false
    $sb = New-Object System.Text.StringBuilder
    $nums = New-Object System.Collections.Generic.List[int]
    $flush = {
        if ($sb.Length -gt 0) { Search-Text $sb.ToString() $path ('history ' + $commit.Substring(0, 8) + ' ' + $path) $nums.ToArray() }
        [void]$sb.Clear(); $nums.Clear()
    }
    foreach ($line in $patch.Split([char]10)) {
        if ($line.StartsWith('@@EGAS-COMMIT ')) { & $flush; $commit = $line.Substring(14).Trim(); $path = ''; $inHeader = $false; continue }
        if ($line.StartsWith('diff --git ')) { & $flush; $path = ''; $inHeader = $true; continue }
        if ($inHeader) {
            if ($line.StartsWith('+++ ')) {
                $p = $line.Substring(4).TrimEnd("`r", "`t")
                $path = $(if ($p -eq '/dev/null') { '' } elseif ($p.StartsWith('b/')) { $p.Substring(2) } else { $p })
            }
            if ($line.StartsWith('@@')) { $inHeader = $false } else { continue }
        }
        if ($line.StartsWith('@@')) { if ($line -match '\+(\d+)') { $newLine = [int]$Matches[1] }; continue }
        if ($line.StartsWith('+')) { [void]$sb.Append($line.Substring(1).TrimEnd("`r")).Append("`n"); $nums.Add($newLine); $newLine++ }
    }
    & $flush
    return $commits
}

function Search-Push {
    $stdin = ''
    if ([Console]::IsInputRedirected) { $stdin = [Console]::In.ReadToEnd() }
    $refs = @($stdin.Split([char]10) | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    if ($refs.Count -eq 0) { $refs = @('HEAD ' + (Invoke-GitText @('rev-parse', 'HEAD')).Trim() + ' none 0000000000000000000000000000000000000000') }
    $commits = 0; $files = 0
    foreach ($r in $refs) {
        $p = $r -split '\s+'
        if ($p.Length -lt 4 -or $p[1] -match '^0+$') { continue }   # deleting a branch: nothing is sent
        $local = $p[1]; $remote = $p[3]
        $range = @($local, '--not', '--remotes')
        if ($remote -notmatch '^0+$' -and $null -ne (Invoke-GitText @('cat-file', '-e', $remote) -AllowFailure)) { $range = @($remote + '..' + $local) }
        $commits += Search-History $range
        $files += Search-Tree $local
    }
    return 'commits=' + $commits + ' | tree_files=' + $files
}

# ---------------------------------------------------------------- sanitizer

function Invoke-Sanitizer {
    $exe = $env:EGAS_SANITIZER
    if (-not $exe) { $exe = Join-Path (Split-Path $script:Repo -Parent) 'Sanitization\Compiled\ai-sanitize.exe' }
    if ($exe -eq 'skip') {
        Out-Line 'SANITIZER | skipped (EGAS_SANITIZER=skip) | only the user may set this; AI agents never do'
        return 'skipped'
    }
    if (-not (Test-Path -LiteralPath $exe)) {
        Out-Line ('SANITIZER | NOT FOUND | ' + $exe + ' | install it there or set EGAS_SANITIZER to its path (the user may set EGAS_SANITIZER=skip on a PC without it)')
        return 'blocking'
    }
    Out-Line ('SANITIZER | running | ' + $exe + ' scan "' + $script:Repo + '" (about a minute; the vault is never scanned)')
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'   # a line on stderr must not stop the guard
    $lines = @(& $exe scan $script:Repo 2>&1 | ForEach-Object { [string]$_ })
    $ErrorActionPreference = $old
    $code = $LASTEXITCODE
    foreach ($l in $lines) { Out-Line ('  ' + $l) }
    if ($code -eq 0) { return 'clean' }
    if ($code -ne 1) { Out-Line ('SANITIZER | ERROR | exit ' + $code); return 'blocking' }
    $blocking = 0; $local = 0
    foreach ($l in $lines) {
        if ($l -match '^\s*NOT-CHECKED') { $blocking++; continue }
        if ($l -notmatch '^\s*F ') { continue }
        $fields = @{}
        foreach ($part in ($l -split ' \| ')) { $i = $part.IndexOf('='); if ($i -gt 0) { $fields[$part.Substring(0, $i).Trim()] = $part.Substring($i + 1) } }
        # Git-ignored and never committed (build output with local paths): it cannot reach git. Reported, not blocking.
        if ($fields['state'] -eq 'gitignored-never-committed' -and $fields['where'] -eq 'file') { $local++ } else { $blocking++ }
    }
    if ($local -gt 0) { Out-Line ('SANITIZER | ' + $local + ' finding(s) only in git-ignored files that were never committed (cannot reach git; delete build output before sharing the folder as a zip): not blocking') }
    if ($blocking -gt 0) { Out-Line ('SANITIZER | ' + $blocking + ' finding(s) that can reach git: BLOCKING'); return 'blocking' }
    return 'clean'
}

# ---------------------------------------------------------------- main

function Invoke-GitTextAt {
    $psi = New-Object System.Diagnostics.ProcessStartInfo 'git', 'rev-parse --show-toplevel'
    $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true; $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
    $psi.WorkingDirectory = (Get-Location).ProviderPath
    $p = [System.Diagnostics.Process]::Start($psi)
    $out = $p.StandardOutput.ReadToEnd(); $p.WaitForExit()
    if ($p.ExitCode -ne 0) { return $null }
    return [System.IO.Path]::GetFullPath($out.Trim())
}

try {
    $script:Repo = Invoke-GitTextAt
    if (-not $script:Repo) { Out-Line 'GUARD | ERROR | not inside a git repository'; exit 2 }
    $vault = [System.IO.Path]::GetFullPath((Get-VaultFolder))
    if ($script:Repo.TrimEnd('\').StartsWith($vault.TrimEnd('\'), [System.StringComparison]::OrdinalIgnoreCase)) {
        Out-Line 'GUARD | ERROR | this is the private vault: it is never scanned and never pushed to a public repository'
        exit 2
    }
    Import-PrivateValues
    Import-PublicAllowList
    Build-Regexes
    $sources = $(if ($script:SourceCounts.Count -eq 0) { 'none on this PC (generic checks only)' } else { ($script:SourceCounts.GetEnumerator() | ForEach-Object { $_.Key + ': ' + $_.Value }) -join ', ' })
    Out-Line ('GUARD | mode=' + $Mode + ' | repo=' + $script:Repo + ' | private values: ' + $sources)

    $scanned = ''
    switch ($Mode) {
        'Staged' { $scanned = 'staged_files=' + (Search-Staged) }
        'CommitMsg' {
            if (-not $MessageFile -or -not (Test-Path -LiteralPath $MessageFile)) { Out-Line 'GUARD | ERROR | -MessageFile missing'; exit 2 }
            $msg = (Get-Content -LiteralPath $MessageFile -Encoding UTF8 | Where-Object { -not $_.StartsWith('#') }) -join "`n"
            Search-Text $msg '' 'commit message' $null
            $scanned = 'commit_message=1'
        }
        'Push' { $scanned = Search-Push }
        'All' {
            $scanned = 'files=' + (Search-WorkingFolder)
            if (-not $NoHistory) { $scanned += ' | commits=' + (Search-History @('--all')) }
        }
    }

    foreach ($f in $script:Findings) {
        Out-Line ('  FOUND | ' + $f.Kind + ' | ' + $f.Source + ' | at=' + $f.Where + ' | value=' + $f.Value + ' | context=' + $f.Context)
    }
    $guard = $(if ($script:Findings.Count -eq 0) { 'clean' } else { 'blocking' })
    Out-Line ('GUARD | ' + $scanned + ' | findings=' + $script:Findings.Count + ' | ' + $guard)

    $sanitizer = 'not run'
    $runSanitizer = -not $NoSanitizer -and $Mode -ne 'CommitMsg'
    if ($runSanitizer -and $guard -eq 'blocking' -and $Mode -ne 'All') { $sanitizer = 'not run (fix the findings above first)' }
    elseif ($runSanitizer) { $sanitizer = Invoke-Sanitizer }

    $blocked = $guard -eq 'blocking' -or $sanitizer -eq 'blocking'
    Out-Line ('END | guard=' + $guard + ' | sanitizer=' + $sanitizer + ' | exit=' + $(if ($blocked) { 1 } else { 0 }))
    if ($blocked) {
        Out-Line 'BLOCKED: nothing private may reach git. Real leak: remove it (keep it in the vault). Clearly a false positive:'
        Out-Line '  add it to the vault''s private-data-allow.txt (real values) or developer_tools\private-data-allow.txt (public'
        Out-Line '  placeholders), or ignore it in the sanitizer. Not sure: ask the user. Never bypass with --no-verify.'
        exit 1
    }
    exit 0
}
catch {
    Out-Line ('GUARD | ERROR | ' + $_.Exception.Message)
    exit 2
}

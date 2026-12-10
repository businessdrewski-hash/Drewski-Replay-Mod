#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$MissionPath,
    [switch]$CheckOnly,
    [switch]$RequireInstalled
)
$ErrorActionPreference = 'Stop'
$windows = $PSVersionTable.PSEdition -eq 'Desktop' -or $env:OS -eq 'Windows_NT'
$nameComparison = [StringComparison]::Ordinal
if ($windows) { $nameComparison = [StringComparison]::OrdinalIgnoreCase }
$selected = Get-Item -LiteralPath $MissionPath -Force
if ($selected -is [IO.FileInfo]) {
    if (![String]::Equals($selected.Name,'mission.sqm',$nameComparison)) { throw 'Choose the unpacked mission folder or its mission.sqm. Open a packed mission from its Eden source first.' }
    $selected = $selected.Directory
}
$root = $selected.FullName
$missionFile = Join-Path $root 'mission.sqm'
if (!(Test-Path -LiteralPath $missionFile -PathType Leaf)) { throw 'This folder needs a mission.sqm file. Select the individual Eden mission folder.' }

. (Join-Path $PSScriptRoot 'MissionConfig.ps1')

function Assert-RegularPath([string]$Path, [string]$Boundary) {
    $pathName = [IO.Path]::GetFullPath($Path)
    $limit = [IO.Path]::GetFullPath($Boundary).TrimEnd('\','/')
    if (![String]::Equals($pathName,$limit,[StringComparison]::Ordinal) -and !$pathName.StartsWith($limit + [IO.Path]::DirectorySeparatorChar, [StringComparison]::Ordinal)) { throw "Path leaves the selected directory: $Path" }
    while ($true) {
        if (Test-Path -LiteralPath $pathName) {
            $part = Get-Item -LiteralPath $pathName -Force
            if ($part.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Use a regular mission directory. This path redirects elsewhere: $pathName" }
        }
        if ([String]::Equals($pathName,$limit,[StringComparison]::Ordinal)) { break }
        $pathName = [IO.Path]::GetDirectoryName($pathName)
    }
}
function Get-Digest([byte[]]$Bytes) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($Bytes)).Replace('-','').ToLowerInvariant() } finally { $sha.Dispose() }
}
# Arma paths keep a backslash on every host; disk paths use the host separator.
function Resolve-MissionPath([string]$Boundary,[string]$Relative) {
    $path = $Boundary
    foreach ($part in ($Relative -split '[\\/]+')) { if ($part) { $path = Join-Path $path $part } }
    return $path
}
function Add-Change([string]$Relative,[byte[]]$Bytes) {
    $file = Resolve-MissionPath $root $Relative
    Assert-RegularPath $file $root
    $original = $null
    if (Test-Path -LiteralPath $file) {
        $original = [IO.File]::ReadAllBytes($file)
        if ((Get-Digest $original) -eq (Get-Digest $Bytes)) { return }
    }
    $pending.Add([pscustomobject]@{ Relative=$Relative; File=$file; Bytes=$Bytes; Original=$original })
}
function Write-Atomic([string]$File,[byte[]]$Bytes) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($File))
    $tempFile = $File + '.new-' + [guid]::NewGuid().ToString('N')
    try {
        [IO.File]::WriteAllBytes($tempFile,$Bytes)
        if ([IO.File]::Exists($File)) {
            # PowerShell 5.1 marshals $null as an empty string for File.Replace.
            [IO.File]::Replace($tempFile,$File,[System.Management.Automation.Language.NullString]::Value)
        } else { [IO.File]::Move($tempFile,$File) }
    } finally { if ([IO.File]::Exists($tempFile)) { [IO.File]::Delete($tempFile) } }
}

Assert-RegularPath $missionFile $root
$backupBase = Join-Path (Join-Path $selected.Parent.FullName '.drewski-replay-backups') $selected.Name
Assert-RegularPath $backupBase $selected.Parent.FullName
$lock = $null
$pending = [Collections.Generic.List[object]]::new()
try {
    if (!$CheckOnly -and !$RequireInstalled) {
        [void][IO.Directory]::CreateDirectory($backupBase)
        $lockFile = Join-Path $backupBase 'install.lock'
        Assert-RegularPath $lockFile $selected.Parent.FullName
        try {
            $lock = [IO.FileStream]::new($lockFile,[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None,1,[IO.FileOptions]::DeleteOnClose)
        } catch { throw "Cannot lock this mission for installation. Another install may be running or the parent directory may be read-only. $($_.Exception.Message)" }
    }
    $known = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'upgrade-hashes.json') | ConvertFrom-Json
    $payload = Join-Path $PSScriptRoot 'payload'
    foreach ($entry in $known.PSObject.Properties) {
        $relative = 'bellum\' + $entry.Name
        $file = Resolve-MissionPath $root $relative
        Assert-RegularPath $file $root
        $bytes = [IO.File]::ReadAllBytes((Resolve-MissionPath $payload $relative))
        if ([IO.File]::Exists($file)) {
            $digest = Get-Digest ([IO.File]::ReadAllBytes($file))
            if ($digest -ne (Get-Digest $bytes) -and $digest -notin $entry.Value) { throw "The mission has a customized $relative. Back up and reconcile that recorder file before installation." }
        }
        Add-Change $relative $bytes
    }
    $initPath = Join-Path $root 'init.sqf'
    Assert-RegularPath $initPath $root
    $init = Read-MissionText $initPath
    $hook = '[] execVM "bellum\init.sqf";'
    $hookPattern = '(?im)\b(?:execVM|preprocessFileLineNumbers)\s+["'']bellum[\\/]init\.sqf["'']'
    $active = @(Get-CodeMatches $init.Text $hookPattern)
    if ($active.Count -eq 0) {
        $newInit = "// Drewski Replay Mod$($init.NewLine)$hook$($init.NewLine)" + $init.Text
        Add-Change 'init.sqf' (Encode-Text $init $newInit)
    } elseif ($active.Count -gt 1) {
        throw 'Multiple recorder launch statements are active in init.sqf. Keep one startup that runs on every machine.'
    } else { Write-Output 'Existing recorder startup retained. It must execute on the server, clients and headless clients.' }
    Merge-RecorderPolicy
    if ($pending.Count -eq 0) { Write-Output 'Recorder is already installed.'; return }
    if ($RequireInstalled) { throw "The recorder needs installation or an update ($($pending.Count) files). Choose Install recorder, then export this mission." }
    if ($CheckOnly) {
        Write-Output "Ready to install. $($pending.Count) file(s) would change."
        foreach ($change in $pending) { Write-Output $change.Relative }
        return
    }
    $transaction = (Get-Date -Format 'yyyyMMdd-HHmmss-fff') + '-' + [Guid]::NewGuid().ToString('N').Substring(0,8)
    $backup = Join-Path $backupBase $transaction
    Assert-RegularPath $backup $selected.Parent.FullName
    [void][IO.Directory]::CreateDirectory($backup)
    $manifest = foreach ($change in $pending) {
        if ($null -ne $change.Original) {
            $saved = Resolve-MissionPath $backup $change.Relative
            [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($saved))
            [IO.File]::WriteAllBytes($saved,$change.Original)
        }
        [ordered]@{ path=$change.Relative; existed=($null -ne $change.Original); installedHash=(Get-Digest $change.Bytes) }
    }
    $manifestFile = Join-Path $backup 'install-manifest.json'
    [IO.File]::WriteAllText($manifestFile,(ConvertTo-Json -InputObject @($manifest) -Depth 3))
    $applied = [Collections.Generic.List[object]]::new()
    try {
        foreach ($change in $pending) {
            Assert-RegularPath $change.File $root
            $exists = [IO.File]::Exists($change.File)
            if ($exists -ne ($null -ne $change.Original) -or ($exists -and (Get-Digest ([IO.File]::ReadAllBytes($change.File))) -ne (Get-Digest $change.Original))) { throw "Changed during installation: $($change.Relative). Close other editors and retry." }
            Write-Atomic $change.File $change.Bytes
            $applied.Add($change)
            if ((Get-Digest ([IO.File]::ReadAllBytes($change.File))) -ne (Get-Digest $change.Bytes)) { throw "Write verification failed: $($change.Relative)" }
        }
    } catch {
        $fail = $_.Exception.Message
        $rollbackErrors = @()
        for ($i = $applied.Count - 1; $i -ge 0; $i--) {
            $change = $applied[$i]
            try {
                if ($null -eq $change.Original) { [IO.File]::Delete($change.File) } else { Write-Atomic $change.File $change.Original }
            } catch { $rollbackErrors += $_.Exception.Message }
        }
        if ($rollbackErrors.Count) { throw "$fail Rollback needs attention. Backups: $backup. $($rollbackErrors -join ' ')" }
        throw "$fail Original mission files restored. Backups: $backup"
    }
    Write-Output "Installed the recorder. $($applied.Count) file(s) verified."
    Write-Output "Backup: $backup"
    Write-Output 'For a dedicated server, export this edited mission for multiplayer in Eden and deploy the resulting PBO. Collect the server RPT after the round.'
} finally { if ($null -ne $lock) { $lock.Dispose() } }

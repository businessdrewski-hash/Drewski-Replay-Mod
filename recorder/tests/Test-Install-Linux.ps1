#requires -Version 7
# pwsh 7 leg for the recorder installer. The Windows leg is Test-Install.ps1.
$ErrorActionPreference = 'Stop'
$recorder = Split-Path $PSScriptRoot
$install = Join-Path $recorder 'Install-Recorder.ps1'
$payload = Join-Path $recorder 'payload'
$known = Get-Content -Raw -LiteralPath (Join-Path $recorder 'upgrade-hashes.json') | ConvertFrom-Json
$parent = [IO.Path]::GetTempPath()
$area = [IO.Path]::Combine($parent,'Drewski-recorder-linux-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($area)
function Write-Source([string]$File,[string]$Text) { [IO.File]::WriteAllText($File,$Text,[Text.UTF8Encoding]::new($false)) }
function New-TestMission([string]$Name) {
    $dir = [IO.Directory]::CreateDirectory([IO.Path]::Combine($area,$Name+'.VR')).FullName
    Write-Source (Join-Path $dir 'mission.sqm') 'version=12;'
    Write-Source (Join-Path $dir 'init.sqf') 'if (!isServer) exitWith {};'
    return $dir
}
function Expect([bool]$Pass,[string]$Description) {
    if (!$Pass) { throw $Description }
}
function Expect-Rejection([string]$Dir,[string]$Message) {
    try { $null = & $install -MissionPath $Dir } catch {
        if ($_.Exception.Message -notlike "*$Message*") { throw }
        return
    }
    throw "Expected installer to reject: $Message"
}
try {
    $names = @($known.PSObject.Properties.Name)
    $expected = @($names | ForEach-Object { 'bellum\' + $_ }) + @('init.sqf')
    $mission = New-TestMission 'Linux leg'

    $preview = @(& $install -MissionPath $mission -CheckOnly)
    $listed = [Collections.Generic.List[string]]::new()
    $ready = $false
    foreach ($line in $preview) {
        if ($ready) { if ($line) { $listed.Add($line) } }
        elseif ($line -like 'Ready to install*') { $ready = $true }
    }
    Expect $ready 'CheckOnly did not print its summary'
    Expect (($listed -join '|') -ceq ($expected -join '|')) 'CheckOnly list differs from the payload manifest'
    Expect (!(Test-Path -LiteralPath (Join-Path $mission 'bellum'))) 'CheckOnly wrote the recorder'

    $null = & $install -MissionPath $mission
    $folder = Join-Path $mission 'bellum'
    Expect ([IO.Directory]::Exists($folder)) 'The recorder was not written to a bellum folder'
    Expect (!([IO.Directory]::GetFileSystemEntries($mission) | Where-Object { [IO.Path]::GetFileName($_) -like '*\*' })) 'A backslash appeared in a mission path'
    foreach ($name in $names) {
        $installed = Join-Path $folder $name
        Expect ([IO.File]::Exists($installed)) "Missing installed file: bellum\$name"
        $actual = (Get-FileHash -LiteralPath $installed -Algorithm SHA256).Hash
        $wanted = (Get-FileHash -LiteralPath (Join-Path (Join-Path $payload 'bellum') $name) -Algorithm SHA256).Hash
        Expect ($actual -eq $wanted) "Installed bytes differ: bellum\$name"
    }
    $backups = @(Get-ChildItem -LiteralPath (Join-Path (Join-Path $area '.drewski-replay-backups') 'Linux leg.VR') -Directory)
    Expect ($backups.Count -eq 1) 'Missing the install backup'
    Expect ($backups[0].Name -notlike '*\*') 'The backup folder name contains a backslash'

    $null = & $install -MissionPath $mission -RequireInstalled
    Expect ((& $install -MissionPath $mission | Out-String) -match 'already installed') 'Repeated install was not idempotent'

    $folded = New-TestMission 'Folded case'
    Move-Item -LiteralPath (Join-Path $folded 'mission.sqm') -Destination (Join-Path $folded 'Mission.sqm')
    Expect-Rejection (Join-Path $folded 'Mission.sqm') 'Choose the unpacked mission folder'

    Write-Source (Join-Path $folder 'config.sqf') 'customized recorder config'
    Expect-Rejection $mission 'customized'

    $linked = New-TestMission 'Linked'
    $outside = [IO.Directory]::CreateDirectory([IO.Path]::Combine($area,'linked-payload')).FullName
    $null = New-Item -ItemType SymbolicLink -Path (Join-Path $linked 'bellum') -Target $outside
    Expect-Rejection $linked 'redirects elsewhere'

    Write-Output 'PASS: preview list, install, payload bytes, idempotent reinstall, no backslash paths, case-fold refusal, customized file protection, redirected folder refusal.'
} finally {
    $full = [IO.Path]::GetFullPath($area)
    if ([IO.Path]::GetDirectoryName($full).TrimEnd([IO.Path]::DirectorySeparatorChar) -eq $parent.TrimEnd([IO.Path]::DirectorySeparatorChar) -and [IO.Path]::GetFileName($full) -match '^Drewski-recorder-linux-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $full -Recurse -Force
    }
}

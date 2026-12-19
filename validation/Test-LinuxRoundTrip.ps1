#requires -Version 7
<#
.SYNOPSIS
Runs the Linux headless server round trip: install the recorder, record a round,
convert the log and validate the replay PBO.

.DESCRIPTION
The log, config, profile and output live in a temporary directory. The server
install is only read: because -mpmissions accepts a path relative to the server
directory, the mission copy goes into one uniquely named folder there, which the
script removes on success and failure alike. This build writes diag_log to the
error stream and its banner to the output stream, so the launcher merges both
into one log.

.EXAMPLE
pwsh -File validation/Test-LinuxRoundTrip.ps1 `
    -ServerDirectory "/ext/SteamLibrary/steamapps/common/Arma 3 Server" `
    -GameDirectory "/ext/SteamLibrary/steamapps/common/Arma 3"
#>
[CmdletBinding()]
param(
    [string]$ServerDirectory,
    [string]$GameDirectory,
    [string]$Mission,
    [ValidateRange(30,3600)][int]$TimeoutSeconds = 300,
    [switch]$KeepArtifacts
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$server = $null
$area = $null
$workspace = $null
$keep = [bool]$KeepArtifacts

function Fail([int]$Code,[string]$Message) {
    [Console]::Error.WriteLine($Message)
    exit $Code
}
function Find-Addons([string]$Game) {
    $preferred = Join-Path $Game 'Addons'
    if (Test-Path -LiteralPath $preferred -PathType Container) { return $preferred }
    foreach ($entry in [IO.Directory]::GetDirectories($Game)) {
        if ([IO.Path]::GetFileName($entry) -ieq 'Addons') { return $entry }
    }
    return $preferred
}
function Stop-Server([Diagnostics.Process]$Process) {
    if (!$Process -or $Process.HasExited) { return }
    & /bin/kill -TERM $Process.Id 2>$null
    if (!$Process.WaitForExit(30000)) {
        $Process.Kill($true)
        [void]$Process.WaitForExit(5000)
        throw 'The server did not stop within 30 seconds of SIGTERM.'
    }
}

if (!$ServerDirectory -or !$GameDirectory) {
    Fail 2 'Usage: Test-LinuxRoundTrip.ps1 -ServerDirectory <server> -GameDirectory <client> [-Mission <mission folder>] [-TimeoutSeconds 300] [-KeepArtifacts]'
}
$ServerDirectory = [IO.Path]::GetFullPath($ServerDirectory)
$GameDirectory = [IO.Path]::GetFullPath($GameDirectory)
if (!$Mission) { $Mission = Join-Path $root 'recorder/tests/RecorderSmoke.VR' }
$Mission = [IO.Path]::GetFullPath($Mission)

$serverBinary = Join-Path $ServerDirectory 'arma3server_x64'
if (!(Test-Path -LiteralPath $serverBinary -PathType Leaf)) { Fail 3 "No arma3server_x64 in $ServerDirectory" }
$animations = Join-Path (Find-Addons $GameDirectory) 'anims_f_data.pbo'
if (!(Test-Path -LiteralPath $animations -PathType Leaf)) {
    Fail 3 "No Addons/anims_f_data.pbo in $GameDirectory. A client installation is required for the bake; a dedicated-server package holds a different animation archive."
}
if (!(Test-Path -LiteralPath (Join-Path $Mission 'mission.sqm') -PathType Leaf)) { Fail 3 "No mission.sqm in $Mission" }
if (!(Get-Command node -ErrorAction SilentlyContinue)) { Fail 3 'Node.js 22 or later is required for the conversion step.' }
$tool = $null
foreach ($candidate in @(
    (Join-Path $root 'producer/cli/bin/linux-x64/drewski-replay'),
    (Join-Path $root 'producer/cli/bin/Release/net10.0/drewski-replay'))) {
    if (!$tool -and (Test-Path -LiteralPath $candidate -PathType Leaf)) { $tool = $candidate }
}
if (!$tool) {
    $found = Get-Command drewski-replay -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($found) { $tool = $found.Source }
}
if (!$tool) {
    Fail 3 'The drewski-replay tool is missing. Run: pwsh -NoProfile -File scripts/publish-cli.ps1 -Runtime linux-x64'
}

$area = Join-Path ([IO.Path]::GetTempPath()) ('DrewskiLinuxRoundTrip-' + [guid]::NewGuid().ToString('N'))
if ($area.Contains(' ')) {
    Fail 3 "The temporary path contains a space, which this server launch cannot pass: $area"
}
$missionName = [IO.Path]::GetFileName($Mission)
$profiles = Join-Path $area 'profiles'
$config = Join-Path $area 'server.cfg'
$basic = Join-Path $area 'basic.cfg'
$logPath = Join-Path $area 'server.rpt'
$outDir = Join-Path $area 'out'
$decoded = Join-Path $area 'decoded'
$installDir = Join-Path $area 'install'

try {
    foreach ($path in @($area,$profiles,$outDir,$decoded,$installDir)) {
        [void][IO.Directory]::CreateDirectory($path)
    }

    # -mpmissions takes a path relative to the server directory, so the mission
    # copy needs one uniquely named folder beside the server binary.
    $workspace = Join-Path $ServerDirectory ('drewski-roundtrip-' + [guid]::NewGuid().ToString('N'))
    try { [void][IO.Directory]::CreateDirectory((Join-Path $workspace 'missions')) }
    catch { Fail 3 "The server directory is not writable, so -mpmissions cannot use a temporary folder: $($_.Exception.Message)" }
    $missionCopy = Join-Path $workspace "missions/$missionName"
    Copy-Item -LiteralPath $Mission -Destination $missionCopy -Recurse
    & (Join-Path $root 'recorder/Install-Recorder.ps1') -MissionPath $missionCopy | Out-Null

    @"
hostname = "Drewski replay Linux round trip";
password = "";
passwordAdmin = "roundtrip";
verifySignatures = 0;
kickDuplicate = 0;
allowedFilePatching = 2;
BattlEye = 0;
logFile = "server_console.log";
allowedLoadFileExtensions[] = {"hpp","sqf","csv","log"};
allowedPreprocessFileExtensions[] = {"hpp","sqf"};
class Missions
{
    class LinuxRoundTrip
    {
        template = "$missionName";
        difficulty = "custom";
    };
};
persistent = 1;
"@ | Set-Content -LiteralPath $config -Encoding utf8NoBOM
    @"
language="English";
adapter=-1;
"@ | Set-Content -LiteralPath $basic -Encoding utf8NoBOM

    $missionsRelative = [IO.Path]::GetFileName($workspace) + '/missions'
    $arguments = @(
        '-server','-nosound','-noPause','-noSplash',
        "-config=$config","-cfg=$basic","-profiles=$profiles",
        "-name=linux-round-trip","-mpmissions=$missionsRelative",'-autoInit')
    foreach ($argument in $arguments) {
        if ($argument.Contains(' ')) { throw "A server argument contains a space: $argument" }
    }

    # This build writes diag_log to the error stream and its banner to the
    # output stream, so both are merged into one log by a shell that execs the
    # server. exec keeps the server's own process id, so SIGTERM still reaches it.
    foreach ($path in @($serverBinary,$logPath)) {
        if ($path.Contains("'")) { throw "A path contains a quote, which the launcher cannot pass: $path" }
    }
    $launcher = Join-Path $area 'launch.sh'
    @"
#!/bin/sh
exec '$serverBinary' "`$@" > '$logPath' 2>&1
"@ | Set-Content -LiteralPath $launcher -Encoding utf8NoBOM

    Write-Output 'Starting the server. Startup takes about two minutes.'
    $server = Start-Process -FilePath '/bin/sh' -WorkingDirectory $ServerDirectory `
        -ArgumentList (@($launcher) + $arguments) -PassThru

    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    $started = $false
    while ($true) {
        Start-Sleep -Seconds 2
        if (Test-Path -LiteralPath $logPath) {
            $text = Get-Content -LiteralPath $logPath -Raw -ErrorAction SilentlyContinue
            if ($text -and !$started -and $text -match 'DREWSKI_CAPTURE_CAPS') {
                $started = $true
                Write-Output 'The recorder started on the server.'
            }
            if ($text -and $text -match 'DRQA_DONE' -and $text -match '\[""end""') { break }
        }
        if ($server.HasExited) { throw "The server exited with code $($server.ExitCode) before the end marker." }
        if ([DateTime]::UtcNow -gt $deadline) {
            throw "No end marker after $TimeoutSeconds seconds. Set -TimeoutSeconds higher on a slow host."
        }
    }
    Stop-Server $server
    Write-Output 'The server reached the end marker and stopped.'

    $decodedOut = & $tool decode --input $logPath --output $decoded
    if ($LASTEXITCODE -ne 0) { $decodedOut | Write-Output; throw "The decoder exited $LASTEXITCODE." }
    $sessions = @(Get-ChildItem -LiteralPath $decoded -Filter '*.aar.gz' -File)
    if (!$sessions.Count) { throw 'The decoder wrote no session archive.' }

    & node (Join-Path $root 'recorder/tests/check-capture.cjs') $logPath $sessions[0].FullName | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "check-capture.cjs exited $LASTEXITCODE." }

    & $tool convert --input $logPath --out $outDir --game $GameDirectory | Write-Output
    if ($LASTEXITCODE -ne 0) { throw "The converter exited $LASTEXITCODE." }
    $pbo = @(Get-ChildItem -LiteralPath $outDir -Filter '*.pbo' -File)
    if ($pbo.Count -ne 1) { throw "The converter wrote $($pbo.Count) replay PBOs, expected one." }
    $pboPath = $pbo[0].FullName
    $receipt = Get-Content -LiteralPath "$pboPath.json" -Raw | ConvertFrom-Json

    & $tool install-replay $pboPath $installDir | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "install-replay exited $LASTEXITCODE." }

    $probe = Join-Path $area 'pbo-check.cjs'
    @'
const fs=require('node:fs');
const {openPbo,sha}=require(process.argv[2]);
const names=openPbo(process.argv[3]).map(e=>e.name);
if(!names.includes('replay\\actors.sqf')){console.error('Missing replay scripts');process.exit(1);}
if(!names.includes('mission.sqm')){console.error('Missing mission.sqm');process.exit(1);}
console.log(JSON.stringify({members:names.length,sha256:sha(fs.readFileSync(process.argv[3]))}));
'@ | Set-Content -LiteralPath $probe -Encoding utf8NoBOM
    $structure = & node $probe (Join-Path $root 'producer/portable/lib/pbo-runtime.cjs') $pboPath
    if ($LASTEXITCODE -ne 0) { throw "The PBO structure check exited $LASTEXITCODE." }
    $shape = $structure | ConvertFrom-Json
    $sha = (Get-FileHash -LiteralPath $pboPath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($sha -ne $shape.sha256) { throw 'The PBO hash differs between Get-FileHash and the shared reader.' }

    Write-Output ''
    Write-Output 'Linux round trip passed.'
    Write-Output "  Server:     $ServerDirectory"
    Write-Output "  Game:       $GameDirectory"
    Write-Output "  Log:        $logPath"
    Write-Output "  Sessions:   $($sessions.Count)"
    Write-Output "  Receipt:    session $($receipt.session), terrain $($receipt.terrain), durationMs $($receipt.durationMs)"
    Write-Output "  PBO:        $pboPath ($((Get-Item -LiteralPath $pboPath).Length) bytes, $($shape.members) members)"
    Write-Output "  PBO SHA256: $sha"
    if ($keep) { Write-Output "  Artifacts:  $area" }
} catch {
    $keep = $true
    [Console]::Error.WriteLine("Round trip failed: $($_.Exception.Message)")
    if ($logPath -and (Test-Path -LiteralPath $logPath)) {
        [Console]::Error.WriteLine("Server log: $logPath")
        Get-Content -LiteralPath $logPath -Tail 15 | ForEach-Object { [Console]::Error.WriteLine("  $_") }
    }
    if ($area) { [Console]::Error.WriteLine("Artifacts kept in $area") }
    exit 4
} finally {
    if ($server) {
        try { Stop-Server $server } catch { Write-Warning $_.Exception.Message }
    }
    # The workspace lives in the server tree, so it is always removed.
    if ($workspace -and (Test-Path -LiteralPath $workspace)) {
        $full = [IO.Path]::GetFullPath($workspace)
        if ((Split-Path -Parent $full) -eq $ServerDirectory -and (Split-Path -Leaf $full) -match '^drewski-roundtrip-[a-f0-9]{32}$') {
            Remove-Item -LiteralPath $full -Recurse -Force -ErrorAction SilentlyContinue
        } else {
            Write-Warning "Not removing an unexpected workspace path: $full"
        }
    }
    if (!$keep -and $area -and (Test-Path -LiteralPath $area)) {
        Remove-Item -LiteralPath $area -Recurse -Force -ErrorAction SilentlyContinue
    }
}

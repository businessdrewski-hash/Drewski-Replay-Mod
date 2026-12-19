[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$InputPath,
    [Parameter(Mandatory=$true)][string]$OutputDirectory,
    [ValidateRange(0,65535)][int]$Session = 0,
    [string]$GameDirectory,
    [switch]$RecoverDamagedRows,
    [string]$BankDirectory
)
# Compatibility wrapper. The .NET tool owns the conversion; this script keeps the
# parameter names and messages that the desktop app and existing users call.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -lt 5) {
    throw 'Run Convert-Replay.ps1 with Windows PowerShell 5.1, PowerShell 7 or open Replay Studio.'
}
$windows = $PSVersionTable.PSEdition -eq 'Desktop' -or $env:OS -eq 'Windows_NT'
$name = 'drewski-replay'
$rid = 'linux-x64'
if ($windows) { $name = 'drewski-replay.exe'; $rid = 'win-x64' }
$tool = $null
foreach ($configuration in @('Release','Debug')) {
    foreach ($platform in @('linux-x64','win-x64')) {
        $candidate = Join-Path $PSScriptRoot "cli/bin/$configuration/net10.0/$platform/$name"
        if (!$tool -and (Test-Path -LiteralPath $candidate -PathType Leaf)) { $tool = $candidate }
    }
}
$packaged = Join-Path $PSScriptRoot "cli/bin/$rid/$name"
if (!$tool -and (Test-Path -LiteralPath $packaged -PathType Leaf)) { $tool = $packaged }
# The release ZIP puts the published binary beside this script, at producer/cli/.
$toolkit = Join-Path $PSScriptRoot "cli/$name"
if (!$tool -and (Test-Path -LiteralPath $toolkit -PathType Leaf)) { $tool = $toolkit }
if (!$tool) {
    $found = Get-Command $name -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($found) { $tool = $found.Source }
}
if (!$tool) {
    throw "The replay converter is not installed. Run scripts/publish-cli.ps1, or run: dotnet publish producer/cli -c Release -r $rid --self-contained true -p:PublishSingleFile=true"
}
$arguments = @('convert','--input',$InputPath,'--out',$OutputDirectory)
if ($Session) { $arguments += @('--session',[string]$Session) }
if ($GameDirectory) { $arguments += @('--game',$GameDirectory) }
if ($RecoverDamagedRows) { $arguments += '--recover' }
if ($BankDirectory) { $arguments += @('--bank',$BankDirectory) }
& $tool @arguments
exit $LASTEXITCODE

[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$InputPath,
    [Parameter(Mandatory=$true)][string]$OutputDirectory,
    [ValidateRange(0,65535)][int]$Session = 0,
    [switch]$RecoverDamagedRows
)
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'rpt/Load-Converter.ps1')
. (Join-Path $PSScriptRoot 'rpt/Progress.ps1')
$source = (Get-Item -LiteralPath $InputPath).FullName
$output = [IO.Path]::GetFullPath($OutputDirectory)
$decoder = New-Object Bellum.ReplayConverter
$decoder.RecoverDamagedRows = [bool]$RecoverDamagedRows
$decoder.RequestedSession = $Session
$decoder.Start($source,$output)
try { Wait-Conversion $decoder 'Reading server log' } finally { $decoder.Cancel() }
Get-ChildItem -LiteralPath $output -Filter '*.aar.gz' -File | ForEach-Object {
    if ($_.Name -notmatch '_(\d+)\.aar\.gz$') { throw 'Unrecognized session filename from decoder.' }
    [pscustomobject]@{ Number = [int]$Matches[1]; File = $_.FullName }
} | Sort-Object Number

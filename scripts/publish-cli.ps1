[CmdletBinding()]
param(
    [ValidateSet('linux-x64','win-x64','all')][string]$Runtime = 'all'
)
# Self-contained single-file publishes. No AOT and no trimming, so decimal
# parsing and formatting stay identical to the framework build.
$ErrorActionPreference='Stop'
$root=(Get-Item -LiteralPath (Join-Path $PSScriptRoot '..')).FullName
$project=Join-Path $root 'producer/cli/DrewskiReplay.Cli.csproj'
$targets=@($Runtime)
if ($Runtime -eq 'all') { $targets=@('linux-x64','win-x64') }
foreach ($rid in $targets) {
    $output=Join-Path $root "producer/cli/bin/$rid"
    dotnet publish $project -c Release -r $rid --self-contained true -p:PublishSingleFile=true -o $output
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $rid." }
    $name='drewski-replay'
    if ($rid -like 'win-*') { $name='drewski-replay.exe' }
    $binary=Join-Path $output $name
    if (!(Test-Path -LiteralPath $binary -PathType Leaf)) { throw "The publish step wrote no $binary" }
    Write-Output "Published $binary"
}

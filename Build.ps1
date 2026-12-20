[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $framework 'csc.exe'
if (!(Test-Path -LiteralPath $csc)) { throw 'Install the Windows .NET Framework 4.7.2 or newer desktop components first.' }
$nuget = Join-Path $PSScriptRoot '.build\nuget-6.14.0.exe'
$packages = Join-Path $PSScriptRoot '.build\packages'
if (!(Test-Path -LiteralPath $nuget -PathType Leaf)) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($nuget))
    $download = "$nuget."+[guid]::NewGuid().ToString('N')+'.tmp'
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -UseBasicParsing -Uri 'https://dist.nuget.org/win-x86-commandline/v6.14.0/nuget.exe' -OutFile $download
        [IO.File]::Move($download,$nuget)
    } finally { if ([IO.File]::Exists($download)) { [IO.File]::Delete($download) } }
}
& $nuget install Velopack -Version 1.2.161 -OutputDirectory $packages -Framework net472 -DependencyVersion Lowest -Source 'https://api.nuget.org/v3/index.json' -NonInteractive -Verbosity quiet
if ($LASTEXITCODE -ne 0) { throw 'Velopack package installation failed.' }
$runtime = @(
    (Join-Path $packages 'Velopack.1.2.161\lib\net472\Velopack.dll'),
    (Join-Path $packages 'Newtonsoft.Json.13.0.4\lib\net45\Newtonsoft.Json.dll')
)
foreach ($dll in $runtime) {
    if (!(Test-Path -LiteralPath $dll -PathType Leaf)) { throw "Required package DLL is missing: $dll" }
}
$references = @('PresentationCore.dll','PresentationFramework.dll','WindowsBase.dll') | ForEach-Object { '/reference:' + (Join-Path "$framework\WPF" $_) }
$references += @('System.IO.Compression.dll','System.IO.Compression.FileSystem.dll','System.Net.Http.dll','System.Web.dll') | ForEach-Object { '/reference:' + (Join-Path $framework $_) }
$references += $runtime | ForEach-Object { '/reference:' + $_ }
$temp = Join-Path $PSScriptRoot ("app-" + [guid]::NewGuid().ToString('N') + ".exe")
try {
    & $csc /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /reference:System.Xaml.dll /reference:System.Windows.Forms.dll @references "/resource:$PSScriptRoot\app\Theme.xaml,theme.xaml" "/out:$temp" "$PSScriptRoot\app\AssemblyInfo.cs" "$PSScriptRoot\app\ReplayTools.cs" "$PSScriptRoot\app\AppUpdates.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Desktop app compilation failed.' }
    foreach ($dll in $runtime) {
        [IO.File]::Copy($dll,(Join-Path $PSScriptRoot ([IO.Path]::GetFileName($dll))),$true)
    }
    $dest = Join-Path $PSScriptRoot 'Drewski Replay Tools.exe'
    if ([IO.File]::Exists($dest)) {
        $old = "$temp.previous"
        [IO.File]::Replace($temp,$dest,$old)
        [IO.File]::Delete($old)
    } else { [IO.File]::Move($temp,$dest) }
    $config = "$dest.config"
    if ([IO.File]::Exists($config)) { [IO.File]::Delete($config) }
    Write-Output "Built $dest"
} finally { if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) } }

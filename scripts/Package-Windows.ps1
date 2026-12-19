[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$DestinationZip)
$ErrorActionPreference='Stop'
$root=(Get-Item -LiteralPath (Join-Path $PSScriptRoot '..')).FullName
$zipPath=[IO.Path]::GetFullPath($DestinationZip)
if ([IO.File]::Exists($zipPath)) { throw 'Choose a new filename for the package.' }
if ($zipPath.StartsWith($root+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) { throw 'Put the ZIP outside the source checkout.' }
Add-Type -AssemblyName System.IO.Compression,System.IO.Compression.FileSystem
# Only ship the runtime folders, manuals and their explicitly recognized file types.
# QA runs, local settings and source-control metadata have no place in a release archive.
$files=[Collections.Generic.List[string]]::new()
foreach ($relative in 'Drewski Replay Tools.exe','Start here.txt','LICENSE.md','docs/Using the toolkit.md','docs/Server-admin-guide.md','docs/Third-party notices.md','runtime/node.exe','runtime/NODE-LICENSE.txt','scripts/mission-files.cjs','scripts/Install-Viewer.ps1','scripts/viewer-hashes.json','producer/cli/bin/win-x64/drewski-replay.exe') {
    $file=Join-Path $root $relative
    if (!([IO.File]::Exists($file))) {throw "Required distribution file is missing: $relative"}
    $files.Add($file)
}
foreach($folder in 'recorder','producer','viewer/@DrewskiReplayMod'){
    $base=Join-Path $root $folder
    foreach($file in (Get-ChildItem -LiteralPath $base -Recurse -File)){
        $relative=$file.FullName.Substring($root.Length+1).Replace('\','/')
        # The toolkit ships the compiled CLI binary, never the CLI project or build tree.
        if($relative -match '/tests/|/AUDIT\.md$|/.*validation.*\.json$|^producer/cli/'){continue}
        $allowed=$file.Extension -in '.sqf','.sqm','.hpp','.ext','.cs','.cpp','.ps1','.cjs','.txt','.md','.json'
        $allowed=$allowed -or ($relative -match '^viewer/@DrewskiReplayMod/(?:addons/[^/]+\.(pbo|bisign)|keys/[^/]+\.bikey|mod\.cpp)$')
        $allowed=$allowed -or ($relative -in 'producer/portable/lib/deflate.dll','producer/portable/lib/deflate-helper.exe','producer/rpt/BellumArchive.exe')
        if(!$allowed){throw "Unreviewed package member $relative"}
        $files.Add($file.FullName)
    }
}
foreach($needed in 'viewer/@DrewskiReplayMod/addons/dr_portable.pbo','producer/Convert-Replay.ps1','recorder/Install-Recorder.ps1'){
    if(!(Test-Path -LiteralPath (Join-Path $root $needed) -PathType Leaf)){throw "Missing $needed"}
}
[void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($zipPath))
$partial=$zipPath+'.'+[guid]::NewGuid().ToString('N')+'.tmp'
$members=@{}
try {
    $archive=[IO.Compression.ZipFile]::Open($partial,[IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach($file in ($files | Sort-Object -Unique)){
            $rel=$file.Substring($root.Length+1).Replace('\','/')
            $rel=$rel -replace '^producer/cli/bin/[^/]+/drewski-replay\.exe$','producer/cli/drewski-replay.exe'
            if ($rel -match '^(producer|recorder|runtime|scripts)/') { $rel='Support/'+$rel }
            $name='Drewski Replay Tools/'+$rel
            $members.Add($name,$file)
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$file,$name,[IO.Compression.CompressionLevel]::Optimal)
        }
    } finally {$archive.Dispose()}
    $verify=[IO.Compression.ZipFile]::OpenRead($partial)
    try {
        $hash=[Security.Cryptography.SHA256]::Create()
        try {
            foreach($entry in $verify.Entries){
                $sourceFile=$members[$entry.FullName]
                $s=$entry.Open()
                try {$actual=[BitConverter]::ToString($hash.ComputeHash($s)).Replace('-','')} finally {$s.Dispose()}
                if ((Get-FileHash -LiteralPath $sourceFile).Hash -ne $actual) { throw "ZIP verification failed for $($entry.FullName)" }
            }
        } finally {$hash.Dispose()}
    } finally {$verify.Dispose()}
    [IO.File]::Move($partial,$zipPath)
} finally {if([IO.File]::Exists($partial)){[IO.File]::Delete($partial)}}
Get-FileHash -LiteralPath $zipPath


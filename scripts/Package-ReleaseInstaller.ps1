[CmdletBinding()]
param(
    [string]$Tag,
    [string]$Repository=$env:GITHUB_REPOSITORY,
    [string]$Workspace=$env:RUNNER_TEMP,
    [switch]$FunctionsOnly
)
$ErrorActionPreference='Stop'

function Get-InstallerVersion([string]$ReleaseTag) {
    $version=$ReleaseTag -creplace '^v',''
    $number='(?:0|[1-9][0-9]*)'
    $identifier='(?:0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*)'
    $semver="\A$number\.$number\.$number(?:-$identifier(?:\.$identifier)*)?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z"
    if ($version -cnotmatch $semver) { throw "Release tag '$ReleaseTag' must be a SemVer such as 1.2.3 or v1.2.3." }
    return $version
}

function Invoke-InstallerGh([string[]]$Arguments) {
    & gh @Arguments
    if ($LASTEXITCODE -ne 0) { throw "GitHub command failed: gh $($Arguments -join ' ')" }
}

function Get-InstallerRelease([string]$ReleaseTag,[string]$Repo) {
    $json=Invoke-InstallerGh @('release','view','--repo',$Repo,'--json','tagName,assets,isDraft,isPrerelease','--',$ReleaseTag)
    return ($json | ConvertFrom-Json)
}

function Compare-InstallerVersion([string]$Left,[string]$Right) {
    $leftParts=$Left.Split('+')[0].Split([char[]]'-',2)
    $rightParts=$Right.Split('+')[0].Split([char[]]'-',2)
    $leftCore=$leftParts[0].Split('.')
    $rightCore=$rightParts[0].Split('.')
    for ($i=0; $i -lt 3; $i++) {
        $order=([bigint]$leftCore[$i]).CompareTo([bigint]$rightCore[$i])
        if ($order) { return $order }
    }
    if ($leftParts.Count -eq 1 -and $rightParts.Count -eq 1) { return 0 }
    if ($leftParts.Count -eq 1) { return 1 }
    if ($rightParts.Count -eq 1) { return -1 }
    $leftLabels=$leftParts[1].Split('.')
    $rightLabels=$rightParts[1].Split('.')
    for ($i=0; $i -lt [Math]::Min($leftLabels.Count,$rightLabels.Count); $i++) {
        $leftNumeric=$leftLabels[$i] -match '^[0-9]+$'
        $rightNumeric=$rightLabels[$i] -match '^[0-9]+$'
        if ($leftNumeric -and $rightNumeric) {
            $order=([bigint]$leftLabels[$i]).CompareTo([bigint]$rightLabels[$i])
        } elseif ($leftNumeric -ne $rightNumeric) {
            if ($leftNumeric) { return -1 } else { return 1 }
        } else {
            $order=[StringComparer]::Ordinal.Compare($leftLabels[$i],$rightLabels[$i])
        }
        if ($order) { return $order }
    }
    return $leftLabels.Count.CompareTo($rightLabels.Count)
}

function Get-InstallerBaseline([string]$Repo,[string]$Version,[bool]$IncludePrerelease) {
    $json=Invoke-InstallerGh @('api','--paginate','--slurp',"repos/$Repo/releases?per_page=100")
    $best=$null
    foreach ($page in ($json | ConvertFrom-Json)) {
        foreach ($release in $page) {
            if ($release.draft -or (!$IncludePrerelease -and $release.prerelease)) { continue }
            if (!@($release.assets | Where-Object { $_.name -eq 'releases.win.json' }).Count) { continue }
            foreach ($asset in $release.assets) {
                if ($asset.name -cnotmatch '^DrewskiReplayTools-(.+)-full\.nupkg$') { continue }
                $candidate=Get-InstallerVersion $Matches[1]
                if ((Compare-InstallerVersion $candidate $Version) -ge 0) { continue }
                if (!$best -or (Compare-InstallerVersion $candidate $best.Version) -gt 0) {
                    $best=[pscustomobject]@{Tag=$release.tag_name;FileName=$asset.name;Version=$candidate}
                }
            }
        }
    }
    return $best
}

function Expand-InstallerToolkit([string]$Zip,[string]$Destination,[string]$Version,[switch]$RequirePortable,[switch]$RequireRootLayout) {
    Add-Type -AssemblyName System.IO.Compression,System.IO.Compression.FileSystem
    $base=[IO.Path]::GetFullPath($Destination)+[IO.Path]::DirectorySeparatorChar
    $members=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $archive=[IO.Compression.ZipFile]::OpenRead($Zip)
    try {
        foreach ($entry in $archive.Entries) {
            $name=$entry.FullName.Replace('/','\')
            if (!$name.StartsWith('Drewski Replay Tools\',[StringComparison]::Ordinal) -or $name.Contains(':')) {
                throw "Unexpected ZIP member: $($entry.FullName)"
            }
            foreach ($part in $name.TrimEnd('\').Split('\')) {
                if (!$part -or $part -eq '.' -or $part -eq '..' -or $part.EndsWith('.') -or $part.EndsWith(' ') -or
                    $part -match '^(?i:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)') {
                    throw "Unsafe ZIP member: $($entry.FullName)"
                }
            }
            $path=[IO.Path]::GetFullPath((Join-Path $Destination $name))
            if (!$path.StartsWith($base,[StringComparison]::OrdinalIgnoreCase) -or !$members.Add($path)) {
                throw "Unsafe or duplicate ZIP member: $($entry.FullName)"
            }
        }
    } finally { $archive.Dispose() }
    [IO.Compression.ZipFile]::ExtractToDirectory($Zip,$Destination)
    $toolkit=Join-Path $Destination 'Drewski Replay Tools'
    $portable=Test-Path -LiteralPath (Join-Path $toolkit '.portable') -PathType Leaf
    if ($RequirePortable -and !$portable) { throw 'Velopack did not produce a portable ZIP.' }
    $content=$toolkit
    if ($portable) {
        foreach ($name in 'Update.exe','Drewski Replay Tools.exe','current\Drewski Replay Tools.exe',
            'current\Velopack.dll','current\Newtonsoft.Json.dll','current\sq.version') {
            if (!(Test-Path -LiteralPath (Join-Path $toolkit $name) -PathType Leaf)) {
                throw "The portable ZIP is missing '$name'."
            }
        }
        $content=Join-Path $toolkit 'current'
        $manifest=[xml](Get-Content -LiteralPath (Join-Path $content 'sq.version') -Raw)
        if ($manifest.package.metadata.id -cne 'DrewskiReplayTools' -or
            ($Version -and $manifest.package.metadata.version -cne $Version)) {
            throw 'The portable ZIP manifest does not match this application and release version.'
        }
        $rootLayout=Test-Path -LiteralPath (Join-Path $toolkit 'Support') -PathType Container
        if ($RequireRootLayout -and !$rootLayout) { throw 'The portable ZIP must keep the toolkit contents beside its launcher.' }
        if (!$rootLayout) { $toolkit=$content }
    }
    foreach ($name in 'Drewski Replay Tools.exe','Velopack.dll','Newtonsoft.Json.dll',
        'Start here.txt','docs\Third-party notices.md','Support\runtime\node.exe','Support\producer\Convert-Replay.ps1',
        'Support\recorder\Install-Recorder.ps1','viewer\@DrewskiReplayMod\addons\dr_portable.pbo') {
        if (!(Test-Path -LiteralPath (Join-Path $toolkit $name) -PathType Leaf)) {
            throw "The release ZIP is missing '$name'. Upload a complete toolkit ZIP built with Velopack support."
        }
    }
    if ($portable -and $rootLayout) {
        # Reassemble the app payload only in scratch space, never package the launcher as the app.
        foreach ($name in 'docs','Support','viewer','Start here.txt','LICENSE.md','Velopack.dll','Newtonsoft.Json.dll') {
            $file=Join-Path $toolkit $name
            if (Test-Path -LiteralPath $file) { Copy-Item -LiteralPath $file -Destination $content -Recurse -Force }
        }
    }
    return $content
}

function New-PortableInstallerZip([string]$PortableZip,[string]$Destination,[string]$Version) {
    Add-Type -AssemblyName System.IO.Compression,System.IO.Compression.FileSystem
    $source=[IO.Compression.ZipFile]::OpenRead($PortableZip)
    try {
        $target=[IO.Compression.ZipFile]::Open($Destination,[IO.Compression.ZipArchiveMode]::Create)
        try {
            $members=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
            foreach ($entry in $source.Entries) {
                $name=$entry.FullName.Replace('\','/')
                $names=@($name)
                if ($name -cmatch '^current/((?:docs|Support|viewer)(?:/.*)?|Start here\.txt|LICENSE\.md|Velopack\.dll|Newtonsoft\.Json\.dll)$') {
                    $names=@($Matches[1])
                    # The app still loads its assemblies from current; expose copies beside the launcher too.
                    if ($name.EndsWith('.dll',[StringComparison]::Ordinal)) { $names+=@($name) }
                }
                foreach ($name in $names) {
                    if (!$members.Add($name.TrimEnd('/'))) { throw "Duplicate portable ZIP member: $name" }
                    $copy=$target.CreateEntry('Drewski Replay Tools/'+$name,[IO.Compression.CompressionLevel]::Optimal)
                    $inputStream=$entry.Open()
                    try {
                        $outputStream=$copy.Open()
                        try { $inputStream.CopyTo($outputStream) } finally { $outputStream.Dispose() }
                    } finally { $inputStream.Dispose() }
                }
            }
        } finally { $target.Dispose() }
    } finally { $source.Dispose() }
    $check=Join-Path ([IO.Path]::GetTempPath()) ('Drewski-portable-check-'+[guid]::NewGuid().ToString('N'))
    try {
        [void](Expand-InstallerToolkit $Destination $check $Version -RequirePortable -RequireRootLayout)
    } finally {
        if (Test-Path -LiteralPath $check) { Remove-Item -LiteralPath $check -Recurse -Force }
    }
}

function Assert-InstallerRootLayoutSupport([string]$Toolkit) {
    $assembly=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Join-Path $Toolkit 'Drewski Replay Tools.exe')))
    $paths=$assembly.GetType('Drewski.Replay.Paths')
    if (!$paths -or !$paths.GetMethod('PreparePortableToolkit',[Reflection.BindingFlags]'NonPublic,Static')) {
        throw 'Rebuild the app and upload a new toolkit ZIP before packaging: this executable does not support toolkit assets beside the portable launcher.'
    }
}

function New-InstallerArtifacts([string]$Toolkit,[string]$Version,[string]$Output,[switch]$RequireDelta) {
    Assert-InstallerRootLayoutSupport $Toolkit
    if (!(Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'Install the .NET 10 SDK to run the Velopack packaging CLI.' }
    Push-Location (Join-Path $PSScriptRoot '..')
    try {
        & dotnet tool restore --tool-manifest (Join-Path $PSScriptRoot '..\.config\dotnet-tools.json') --verbosity quiet
        if ($LASTEXITCODE -ne 0) { throw 'Velopack CLI restore failed.' }
        & dotnet tool run vpk -- pack --packId DrewskiReplayTools --packTitle 'Drewski Replay Tools' `
            --packVersion $Version --packDir $Toolkit --mainExe 'Drewski Replay Tools.exe' `
            --runtime win-x64 --framework net472 --delta BestSpeed --outputDir $Output
        if ($LASTEXITCODE -ne 0) { throw 'Velopack packaging failed. The ZIP must contain an executable with Velopack startup integration.' }
    } finally { Pop-Location }
    $setup=@(Get-ChildItem -LiteralPath $Output -Filter '*-Setup.exe' -File)
    if ($setup.Count -ne 1) { throw 'Velopack did not produce exactly one installer.' }
    $installer=Join-Path $Output 'Drewski-Replay-Tools-Setup.exe'
    [IO.File]::Move($setup[0].FullName,$installer)
    $feed=Join-Path $Output 'releases.win.json'
    if (!(Test-Path -LiteralPath $feed -PathType Leaf)) { throw 'Velopack did not produce the Windows update feed.' }
    $manifest=Get-Content -LiteralPath $feed -Raw | ConvertFrom-Json
    $assets=@($manifest.Assets | Where-Object { $_.Version -eq $Version })
    $full=@($assets | Where-Object { $_.Type -eq 'Full' })
    if ($full.Count -ne 1) {
        throw 'Velopack did not produce the full update package referenced by its feed.'
    }
    $delta=@($assets | Where-Object { $_.Type -eq 'Delta' })
    if ($RequireDelta -and $delta.Count -ne 1) { throw 'Velopack did not produce a delta update package from the previous release.' }
    foreach ($asset in $assets) {
        if (!(Test-Path -LiteralPath (Join-Path $Output $asset.FileName) -PathType Leaf)) {
            throw "Velopack did not produce the update package '$($asset.FileName)' referenced by its feed."
        }
    }
    # GitHub's updater combines releases; each release must describe only its own packages.
    $manifest.Assets=$assets
    [IO.File]::WriteAllText($feed,($manifest | ConvertTo-Json -Depth 10),[Text.UTF8Encoding]::new($false))
    $portable=@(Get-ChildItem -LiteralPath $Output -Filter '*-Portable.zip' -File)
    if ($portable.Count -ne 1) { throw 'Velopack did not produce exactly one portable ZIP.' }
    New-PortableInstallerZip $portable[0].FullName (Join-Path $Output 'Drewski-Replay-Tools-Windows-x64.zip') $Version
}

function Invoke-ReleaseInstaller([string]$ReleaseTag,[string]$Repo,[string]$Scratch) {
    if (!$ReleaseTag -or $Repo -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') { throw 'Supply a release tag and an owner/repository.' }
    $release=Get-InstallerRelease $ReleaseTag $Repo
    $installerName='Drewski-Replay-Tools-Setup.exe'
    $hasInstaller=@($release.assets | Where-Object { $_.name -eq $installerName }).Count -gt 0
    $version=Get-InstallerVersion $release.tagName
    $zipName='Drewski-Replay-Tools-Windows-x64.zip'
    if (@($release.assets | Where-Object { $_.name -eq $zipName }).Count -ne 1) {
        throw "Release '$($release.tagName)' must contain '$zipName'. Upload it, then run this workflow again."
    }
    if (!$Scratch) { $Scratch=[IO.Path]::GetTempPath() }
    $work=Join-Path ([IO.Path]::GetFullPath($Scratch)) ('Drewski-installer-'+[guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($work)
    try {
        Invoke-InstallerGh @('release','download',$release.tagName,'--repo',$Repo,'--pattern',$zipName,'--dir',$work)
        $toolkit=Expand-InstallerToolkit (Join-Path $work $zipName) (Join-Path $work 'extracted') $version
        $isPortable=Test-Path -LiteralPath (Join-Path ([IO.Path]::GetDirectoryName($toolkit)) '.portable') -PathType Leaf
        $hasRootLayout=$isPortable -and (Test-Path -LiteralPath (Join-Path ([IO.Path]::GetDirectoryName($toolkit)) 'Support') -PathType Container)
        if ($hasInstaller -and $hasRootLayout) {
            if (@($release.assets | Where-Object { $_.name -eq 'releases.win.json' }).Count -ne 1 -or
                @($release.assets | Where-Object { $_.name -like '*-full.nupkg' }).Count -ne 1) {
                throw 'The release has a portable ZIP and installer but is missing its update artifacts.'
            }
            Write-Host "Portable ZIP and installer already exist on $($release.tagName); nothing to do."
            return
        }
        $output=Join-Path $work 'artifacts'
        [void][IO.Directory]::CreateDirectory($output)
        $baseline=$null
        if (!$hasInstaller) {
            $baseline=Get-InstallerBaseline $Repo $version $release.isPrerelease
            if ($baseline) {
                Write-Host "Building delta from $($baseline.Version) to $version."
                Invoke-InstallerGh @('release','download',$baseline.Tag,'--repo',$Repo,'--pattern',$baseline.FileName,'--dir',$output)
            } else {
                Write-Host 'No compatible earlier Windows update package exists; building a full-only release.'
            }
        }
        New-InstallerArtifacts $toolkit $version $output -RequireDelta:($null -ne $baseline)
        $feed=Get-Item -LiteralPath (Join-Path $output 'releases.win.json')
        $files=@((Get-Content -LiteralPath $feed.FullName -Raw | ConvertFrom-Json).Assets | ForEach-Object {
            Get-Item -LiteralPath (Join-Path $output $_.FileName)
        } | Sort-Object Name)
        $files+=@($feed)
        $release=Get-InstallerRelease $release.tagName $Repo
        foreach ($file in $files) {
            $exists=@($release.assets | Where-Object { $_.name -eq $file.Name }).Count -gt 0
            if ($hasInstaller) {
                if (!$exists) { throw "The existing installer is missing update artifact '$($file.Name)'. Repair the incomplete release before retrying." }
                # Preserve the original installer's feed and package when upgrading only its ZIP.
            } elseif ($exists) {
                $existing=Join-Path $work 'existing'
                [void][IO.Directory]::CreateDirectory($existing)
                Invoke-InstallerGh @('release','download',$release.tagName,'--repo',$Repo,'--pattern',$file.Name,'--dir',$existing)
                if ((Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath (Join-Path $existing $file.Name)).Hash) {
                    throw "Conflicting release artifact '$($file.Name)'. Review/remove incomplete installer artifacts before retrying; existing assets will not be overwritten."
                }
            } else {
                Invoke-InstallerGh @('release','upload',$release.tagName,$file.FullName,'--repo',$Repo)
            }
        }
        if (!$hasRootLayout) {
            Invoke-InstallerGh @('release','upload',$release.tagName,(Join-Path $output $zipName),'--repo',$Repo,'--clobber')
        }
        # Upload the installer last, so its presence marks a completed release.
        if (!$hasInstaller) {
            Invoke-InstallerGh @('release','upload',$release.tagName,(Join-Path $output $installerName),'--repo',$Repo)
        }
        Write-Host "Portable ZIP, installer and update artifacts are ready on $($release.tagName)."
    } finally { Remove-Item -LiteralPath $work -Recurse -Force }
}

if (!$FunctionsOnly) { Invoke-ReleaseInstaller $Tag $Repository $Workspace }

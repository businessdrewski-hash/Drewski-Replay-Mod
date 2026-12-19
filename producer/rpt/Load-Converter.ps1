if (!('Bellum.ReplayConverter' -as [type])) {
    $sources=foreach ($name in 'FastReplayJson.cs','ReplayConverter.cs','MissionExporter.cs','MissionCombat.cs','MissionTracks.cs','MissionStateBlocks.cs') { Join-Path $PSScriptRoot $name }
    if ($PSVersionTable.PSEdition -eq 'Desktop') {
        Add-Type -Path $sources -ReferencedAssemblies 'System.Core','System.IO.Compression'
    } else {
        Add-Type -Path $sources
    }
}

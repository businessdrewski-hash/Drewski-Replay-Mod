if (!('Bellum.ReplayConverter' -as [type])) {
    $sources=foreach ($name in 'FastReplayJson.cs','ReplayConverter.cs','MissionExporter.cs','MissionCombat.cs','MissionTracks.cs','MissionStateBlocks.cs') { Join-Path $PSScriptRoot $name }
    Add-Type -Path $sources -ReferencedAssemblies 'System.Core','System.IO.Compression'
}

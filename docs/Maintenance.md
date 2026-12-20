# Maintenance map

## From mission to replay

```text
Desktop app  app/ReplayTools.cs
  Mission recorder
    recorder/Install-Recorder.ps1    check and install capture scripts
    scripts/mission-files.cjs       package the editable mission for hosting
  Replay converter
    producer/Convert-Replay.ps1     select input, rounds and output
      producer/rpt/                 decode RPT records and build checkpoints
      producer/export.cjs           assemble one mission per round
        producer/bake/              build animation corrections
        producer/runtime/           supply the replay mission and its menus
        producer/portable/          encode, verify and write the PBO
  Viewer setup
    scripts/mission-files.cjs       install a finished replay
    scripts/Install-Viewer.ps1      verify and install the shared server addon
```

## Where to make a change

| Change | Start here | Check afterwards |
| --- | --- | --- |
| Desktop menus or help | `app/ReplayTools.cs` and `app/Theme.xaml` | Desktop workflow, including from an extracted ZIP |
| Mission installation or remote execution | `recorder/Install-Recorder.ps1` and `recorder/MissionConfig.ps1` | Installer, reinstall and backup tests |
| Recorded entity fields | `recorder/payload/bellum/replay-capture.sqf`, `local.sqf` and `vehicle-capture.sqf` | Capture on the owning machine and decode the resulting RPT |
| Server acceptance and output | `BAR_fnc_receive` and `BAR_fnc_emit` in `recorder/payload/bellum/init.sqf`, plus `delivery.sqf` and `wire.sqf` | Converter round trip, packet gaps and round boundaries |
| Conversion or file size | `producer/export.cjs`, `producer/rpt/ReplayConverter.cs` and `producer/portable/lib/direct.cjs` | Decoded pages, schedules, receipt and size check |
| Playback and scrubbing | `producer/runtime/replay/bootstrap.sqf`, `player.sqf` and `seek-state.sqf` | Forward and backward seeks, repeated requests and actor restoration |
| In-game menus | `navigation.sqf` for the roster and guide, `hud.sqf` for the timeline, `lighting.sqf` and `portrait-ui.sqf` for lighting | In-game replay UI probe |
| Camera input | `producer/runtime/replay/camera.sqf` and `manual-camera.sqf` | Follow, mounts, deliberate release and key guide |
| Shared addon | `viewer/addon-source/` and `viewer/build-viewer.cjs` | Rebuild, compare addon contents and verify server installation |

The in-game menus are embedded in each exported mission. Convert a new replay to exercise a template change. Existing PBOs keep their embedded scripts. Legacy 3.6.5 conversions have a separate compatibility path in `direct.cjs`.

## Build on Windows

1. Run `.\Build.ps1` in Windows PowerShell to compile the WPF executable with the .NET Framework compiler.
2. Use `.\scripts\Prepare-Runtime.ps1 -NodeArchive <upstream-zip>` to stage the pinned Windows x64 Node runtime. Supply `-LegacyArchiveReader <reader-exe>` to include the supported BRL reader. The script validates the input digests.
3. To build the viewer payload, run `node viewer/build-viewer.cjs "<Arma 3 installation>" "<new output folder>"`. For a signed distribution, stage matching signed PBOs and their public key under `viewer/@DrewskiReplayMod`. The server installer checks `scripts/viewer-hashes.json` against that directory. Keep private keys outside the checkout.
4. Run the [validation checks](../validation/README.md). Create a Windows ZIP with `.\scripts\Package-Windows.ps1 -DestinationZip <new-zip-outside-checkout>`. The packager verifies every archived file against its staged source.

The Windows ZIP places the executable and start guide at its root. **viewer** contains the launcher mod, **docs** contains user instructions and notices, and **Support** holds the producer, recorder, scripts and Node runtime. The source tree keeps these components at the root for editing.

## Installer releases and updates

Build and upload `Drewski-Replay-Tools-Windows-x64.zip` as before, then publish the release with a SemVer tag such as `v1.2.3`. The **Package Windows installer** action automatically packages that ZIP; it does not rebuild the app or change the release's publication status. The action installs its own .NET 10 SDK and restores the pinned Velopack CLI, so no additional local tools or build commands are needed.

The action adds `Drewski-Replay-Tools-Setup.exe`, the full update package, a delta package when a compatible earlier release exists, and `releases.win.json` to the same release. It replaces the existing ZIP with an updater-enabled portable copy, retaining the download filename and toolkit folders beside the launcher. Keep its `Update.exe`, `.portable`, and `current` contents intact, and retain the `.nupkg` files and feed as release assets for updates.

For a draft release or a ZIP uploaded after publication, use **Actions -> Package Windows installer -> Run workflow** and enter the release tag. Rerunning a complete release is a no-op; conflicting partial uploads fail without overwriting installer or update assets.

`app/AppUpdates.cs` checks published stable releases and provides download/restart actions for installed and portable copies. Updates are not applied automatically, and restart is blocked during active toolkit jobs. Installers are unsigned unless signing credentials are supplied separately.

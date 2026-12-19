# Record, convert and watch

## Record a mission

1. Extract the Windows ZIP. Open **Drewski Replay Tools.exe** and select **Mission recorder**.
2. Choose the editable mission's `mission.sqm`. In Eden, **Scenario → Open Scenario Folder** opens its location. If you only have a PBO, obtain the editable source from the mission author.
3. Use **Check mission** to preview the installation. For an Eden test, choose **Install recorder**. For a dedicated server, choose a destination and **Install and export PBO**. Upload that PBO to the server's multiplayer missions folder and select it when hosting.
4. Run the mission with its usual mod preset and RPT logging enabled. Keep the host's RPT when the round ends.

The installer saves the files it changes in a sibling `.drewski-replay-backups` folder. A conflict in an existing recorder or remote-execution configuration appears in the job log. Keep the original mission and its backup when resolving a conflict.

## Convert the recording

In **Replay converter**, select the host's log. Windows clients and listen servers normally write RPTs to `%LOCALAPPDATA%\Arma 3`. For a dedicated server, look in the directory selected by its `-profiles` launch parameter, or in the local application data of the server account.

Choose **Singleplayer**, **Multiplayer**, or **Custom folder**, then **Convert and export**. The default exports all recorded rounds. Use **Round and legacy options** to choose one round. Conversion requires a local Arma 3 installation and temporary space. The Windows toolkit includes its conversion runtime.

| Input | How to use it |
| --- | --- |
| `.rpt` or `.rpt.gz` | Select a log from a mission with the recorder installed. |
| `.aar.gz` | Select a decoded recording. Use all rounds to read the archive regardless of its original round number. |
| `.brl` | Select a completed background recording. This format requires the bundled legacy reader. |
| Original 3.6.5 producer PBO | Supply its matching animation bank in the legacy options. |
| Finished replay PBO | Open **Viewer setup** to install it directly. |

Keep the source log. The conversion report identifies missing packets and incomplete rounds. If an output file already exists, use a new folder. The exporter checks the replay against its 300 MiB per-mission budget.

## Command line

The .NET tool `drewski-replay` runs the same conversion as the app. It runs on Windows and Linux. `producer\Convert-Replay.ps1` is a wrapper that passes its parameters to the tool.

| Task | Command | Equivalent |
| --- | --- | --- |
| Decode a log | `drewski-replay decode --input <log> --output <folder> [--session <n>] [--recover]` | None. The app converts in one step. |
| Convert a log | `drewski-replay convert --input <log> --out <folder> [--game <path>] [--session <n>] [--recover] [--bank <folder>]` | `producer\Convert-Replay.ps1 -InputPath <log> -OutputDirectory <folder>`, or **Replay converter** in the app |
| Pack a mission | `drewski-replay prepare <mission folder> <destination>` | **Install and export PBO** in **Mission recorder**, or `node scripts\mission-files.cjs prepare <mission> <destination>` |
| Install a replay | `drewski-replay install-replay <replay pbo> <destination>` | **Install replay** in **Viewer setup**, or `node scripts\mission-files.cjs install <pbo> <destination>` |

- The input file ends in `.rpt`, `.rpt.gz`, `.aar.gz`, `.brl` or `.pbo`.
- `--game <path>` selects the Arma 3 installation for the animation files. `ARMA3_PATH` sets the same path once. Point it at a client installation: a dedicated-server package holds a different animation archive, and the converter cannot read it.
- `--node <path>` selects the Node.js runtime. `convert`, `prepare` and `install-replay` need Node.js 22 or later.
- `--session <n>` converts one round. Without it, every round is converted.
- `--recover` keeps damaged rows.
- A `.brl` input needs `BellumArchive.exe` in `producer\rpt`. That reader runs on Windows only. On Linux, convert the server log instead.
- Exit codes: `0` success, `2` usage, `3` a missing input, game or Node.js, `4` a failed conversion.

If the tool is missing, publish it:

```
pwsh -NoProfile -File scripts/publish-cli.ps1 -Runtime linux-x64
```

Use `-Runtime win-x64` for Windows, or `-Runtime all` for both. The output is `producer/cli/bin/<rid>/`.

## Watch or share

For Workshop installation, [subscribe to Drewski Replay Mod](https://steamcommunity.com/sharedfiles/filedetails/?id=3850818884) and enable it in Arma 3 Launcher. You can include it in your regular mod preset. For local installation, open **Viewer setup → Open mod location**. In Arma 3 Launcher, use **Mods → Local mod** to enable `viewer\@DrewskiReplayMod`. Load the original terrain and content preset. Use **Install replay** for the finished PBO and open **Singleplayer → Scenarios**. To share, send the PBO and identify the required mod preset. Keep the PBO filename and terrain suffix.

For dedicated replay hosting, put the PBO in the server's multiplayer missions folder. **Copy mod and key** installs the viewer and its public signature key. Load the viewer in the normal mod list on both host and client. The exported mission provides one spectator slot.

## Replay menus

| Menu | Controls |
| --- | --- |
| **Players** | Double-click a player to follow through timeline seeks. **Jump** moves once. **Back** restores the previous view. **Refresh** updates nearest-first ordering. |
| **Environment** | Drag the time slider to preview lighting. Adjust cloud, rain and fog, then choose **Apply weather**. Time and weather have separate restore buttons. |
| **Subject lights** | Select a palette, brightness and distance. Pin players or enable team colors and override individual assignments. |
| **Controls** | See the keys for playback, seeking, free camera, mounts, shoulder camera and lighting. |

Press **Tab** to open or close the menus, **H** to show or hide the HUD, and **M** to release a follow or camera mount.

## Troubleshooting

- **No recording found.** Check that the host ran the edited mission and that you selected its RPT.
- **Missing DRPortableDirect.** Enable the shared viewer and restart Arma. For any other missing addon, check the original terrain and gameplay preset.
- **Existing installation differs.** Preserve the existing copy and follow the file-specific message in the job log. Choose a separate output folder when testing another build.

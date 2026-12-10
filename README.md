# Drewski Replay Mod

## Description

Drewski Replay Mod lets you revisit an Arma 3 operation from another player's perspective. Follow a player, move the camera freely, or scrub the timeline to see what happened elsewhere during the match. Server admins use **Drewski Replay Tools**, a Windows app, to record a mission and share each round as a playable Arma 3 mission file (`.pbo`). Players open that file in Arma 3 with **Drewski Replay Mod**, the viewer mod available on Steam Workshop.

## Installation

**I want to…**

- [Record a mission and share the replay](#record-a-mission-and-share-it) — I’m preparing an operation for my group.
- [Watch a replay](#watch-a-replay) — I already have a replay file (`.pbo`).

### Record a mission and share it

1. Download **Drewski Replay Tools**. In Windows File Explorer, right-click the ZIP, choose **Extract All**, then open **Drewski Replay Tools.exe** inside the extracted folder. [Download Drewski Replay Tools for Windows](https://github.com/businessdrewski-hash/Drewski-Replay-Mod/releases/latest/download/Drewski-Replay-Tools-Windows-x64.zip)
2. Before the operation, select **Mission recorder** in the app. Choose the `mission.sqm` file inside your editable Arma 3 mission folder, pick an output folder, and click **Install and export PBO**. Run the resulting `.pbo` mission on your server to record the match.
3. After the operation, select **Replay converter** in the same app. Choose the Arma 3 log file (`.rpt`) from the computer that hosted the match, select an output folder, and click **Convert and export**. Send your group the new replay file ending in `.pbo`. [Server admin guide with mission and log locations](docs/Server-admin-guide.md)

### Watch a replay

1. **Install Drewski Replay Mod**, the Steam Workshop mod that lets Arma 3 play the recorded animations. Open its Workshop page and click **Subscribe**. [Drewski Replay Mod on Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3850818884)
2. In **Arma 3 Launcher → Mods**, enable **Drewski Replay Mod** along with the terrain and other mods used in the match. For clans, save it in your usual **mod preset** (the list of mods your group loads for an operation) so members can select that same preset to watch afterward.
3. In your **Steam Library**, right-click **Arma 3 → Manage → Browse local files**. Copy the replay file your admin sent you (`.pbo`) into the **Missions** folder there. Launch Arma 3, open **Singleplayer → Scenarios**, select the replay, and click **Play**. [Full viewing instructions](docs/Server-admin-guide.md#watch-a-replay-on-your-own-pc)

For camera controls and conversion options, see the [toolkit guide](docs/Using%20the%20toolkit.md).

## Working on the source

The recorder, the converter and the packer run on Windows and Linux. The desktop app runs on Windows only. [Linux server setup](docs/Server-admin-guide.md#linux-server) covers the headless server and the command line.

Start with the function map to find the owner of a menu, capture field, conversion step or playback behavior. Use the validation guide to run the matching check.

| Directory | Responsibility |
| --- | --- |
| `app/` | Desktop UI and job selection |
| `recorder/` | Mission installation and live capture |
| `producer/` | Log decoding, animation preparation, mission export and in-game replay scripts |
| `viewer/` | Shared Arma addon, build inputs and engine fixtures |
| `scripts/` | Packaging, runtime setup and installation helpers |
| `validation/` | Test guide, desktop workflow test and replay UI probe |
| `docs/` | User guide, function map, build steps and third-party notices |

[Function map and build steps](docs/Maintenance.md) · [Validation guide](validation/README.md) · [Third-party notices](docs/Third-party%20notices.md)

## License

The project uses the [Arma Public License Share Alike (APL-SA)](LICENSE.md) for covered code and documentation. You may modify and redistribute that material for noncommercial Arma use with credit and share-alike terms. See the [license scope](LICENSE.md#scope) for earlier contributions and third-party material.

## Contributors

- [@ValerieOSD](https://github.com/ValerieOSD) — Editor objects, hidden terrain, doors, ragdolls, playback performance and timeline scrubbing.
- [@pellpk](https://github.com/pellpk) — Multiplayer recording, damaged recording recovery and ACE Advanced Throwing support.
- **Goonsix** — Diagnosed the vehicle animation limit and provided a working solution.

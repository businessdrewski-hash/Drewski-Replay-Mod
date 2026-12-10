# Validation

Run commands from the source root. Use a disposable mission and destination folder for installation and conversion checks.

| Check | Command or fixture | Pass condition |
| --- | --- | --- |
| Desktop build | `.\Build.ps1` | Produces the Windows executable |
| Recorder installation | `.\recorder\tests\Test-Install.ps1` | Preflight, repeat installation, local edits, backup handling and remote execution checks pass |
| Recording and conversion | `node producer/tests/smoke.cjs` on a PC with Arma 3 and Node | Selects the requested round, preserves samples and gestures, verifies the PBO, and handles invalid or duplicate destinations |
| Decode parity | `node producer/tests/decode.cjs --engine pwsh`, `--engine powershell`, or `--engine cli --binary <tool>` | One combined SHA-256 for every engine |
| JSON contract | `node producer/tests/json.cjs` | 20 typed cases and 8 malformed or depth cases pass |
| CLI parity | `node producer/tests/cli.cjs` | Equal hashes, exit codes 0, 2, 3 and 4, and the locator cases pass |
| Game data folder | `node producer/tests/game-data.cjs` | Upper-case and lower-case `addons` folders resolve |
| Packer parity | `node scripts/tests/mission-files.cjs` | The recorded PBO SHA-256 and member order match on both hosts |
| Recorder installer on Linux | `pwsh -File recorder/tests/Test-Install-Linux.ps1` | Preview list, payload bytes, case-fold refusal and path checks pass |
| Linux round trip | `pwsh -File validation/Test-LinuxRoundTrip.ps1 -ServerDirectory "<server>" -GameDirectory "<client>"` | Records one round on a headless server, converts the log and validates the replay PBO; `-TimeoutSeconds` and `-KeepArtifacts` control time and cleanup |
| Packaged application | `powershell.exe -STA -File validation/Desktop-Smoke.ps1 -ToolkitDirectory "<extracted app folder>" -Recording "<test RPT>"` | App buttons install, export and convert a mission, then install the replay and verify the server mod and key |
| Retail capture | `recorder/tests/RecorderSmoke.VR`; then `node recorder/tests/check-capture.cjs "<RPT>" "<decoded.aar.gz>"` | Compare expected actor state, equipment, vehicle state and writer output against the decoded log |
| Retail playback | `viewer/tests/prepare-observed-replay.cjs` and `viewer/tests/observe.sqf` | Stage a converted VR fixture in a new test mission. Inspect its RPT for completed playback checks and failures |
| In-game menus | `validation/replay-ui-probe.sqf` | Append to the client init of an isolated VR replay fixture with the actor and seat timings specified in the probe. Look for `DR_UI_DONE`, pass records and zero failure records |

Run the retail recording checks once with vanilla Arma and again with the supported server preset. Include a connected client when exercising ownership or network delivery. A local conversion test measures the producer; it cannot measure server frame time or multiplayer transfer.

Before distributing, inspect both ZIP inventories. Keep recordings, generated missions, local profiles, previous test results, repository metadata and private signing keys outside the download. Retain the component licenses and the viewer's public signature key.

## Vehicle and recording regressions

Run `node producer/tests/smoke.cjs` on a Windows converter machine to check all channel names and phases at widths 32, 96, 97, 104, 107 and 256.

For multiplayer delivery, install the recorder into a disposable copy of `recorder/tests/VehicleDelivery.VR`. Start a private VR dedicated server with two local headless clients. Run with vanilla content and again with CBA and ACE. Keep logging enabled on all three machines. Wait for LAB_DONE in the server log and shut down the test instances before reading the logs.

```powershell
.\recorder\tests\Decode-Delivery.ps1 server.rpt decoded
node recorder/tests/check-destruction.cjs (Get-Item decoded/*.aar.gz).FullName server.rpt hc1.rpt hc2.rpt
```

The test checks four vehicles per owner, three owners, the exact destruction data sent and received, the independent server event, and the delivery counters. Audit logging belongs only in this test mission.

For private historical recordings, keep the original server log and trusted PBO JSON receipts outside the repository. Use one baseline folder per log. Supply a new destination for each test. The optional minimum width applies to every round. For an intentional format change, review differences before replacing any baseline.

```powershell
.\validation\Test-Recording.ps1 -InputLog server.rpt -Baseline previous -Destination fresh -MinimumChannels 107
```

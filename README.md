# SkyWright

<p align="center"><img src="docs/images/skywright-readme.png" alt="SkyWright" width="420"></p>

SkyWright finds where Skyrim mods clash in the 3D world and lets you look at each clash and fix it by hand. It reads a Mod Organizer 2 instance and profile, runs a set of probes over the load order (object overlap, placement contact, navmesh ownership, route cuts and others), shows each conflict in a 3D view, and writes your fixes into a patch plugin in an Output Folder you choose. The patch does nothing until you enable it in MO2.

### Reading placement changes

Open **Findings** and expand **record details** to see which position, rotation or scale won.
An object can change height and still fit. If a barrel intersects a shelf, the overlap appears once
for that pair. A second shelf can produce a separate finding. A different base or a changed enable
parent can still appear as a record issue on the same barrel.

**Physical coverage** shows which checks ran on the selected setup, what they measured and where
evidence was missing. No warning for the barrel does not establish that the shelf was checked.
A skipped check or a missing mesh leaves the pair unresolved. See [how to read the evidence](docs/placement-reporting.md).

### Writing into a mod's own plugin

By default every fix goes into a new patch and no mod's own file is touched. To write into a mod's plugin instead, open
the **Settings** tab and turn on **Allow editing**; the edit scene's **Write to** list then offers the plugins that
place the objects you moved, beside "a new patch". The game's own files (Skyrim.esm, Update.esm, the DLC, Creation Club
files), plugins not in the profile's load order, plugins outside the instance's mods and overwrite folders, and read-only
or open files are always refused. With **Auto backups** on (the default), SkyWright first saves a copy of the plugin to
`<instance>\SkyWright Backups\<mod folder>\<plugin>.backup.<date_time>` (xEdit's naming; outside MO2's mods and overwrite
folders, so neither the game nor MO2 loads or shows it; **Backup folder** on the Settings tab chooses another folder, never one
inside MO2's mods, overwrite or profiles folders or the game's Data folder) and checks the copy is identical before changing
anything. SkyWright never deletes a backup. Backups made before this version are in `overwrite\SkyWright Backups`, where
they stay until you move them. While a write runs, a small record `<plugin>.writing.json` sits beside its backup; if
it is still there when a scene opens (SkyWright ended while the write ran, showing or putting back the write failed, the
session file could not be saved, or the record itself could not be removed), the scene names the plugin, says whether it is
as it was before that write, and gives the backup to copy back, until you delete that record. A record whose plugin holds
nothing of its write is removed by itself, and one left because the session file could not be saved goes at the next save
that succeeds. A plugin is written into
only for the objects it wins in the load order: if a later plugin places one of them, the whole write is refused and the
banner names that plugin. If a write fails after the plugin has changed, SkyWright puts the plugin back from the backup at
once and says so. Revert on a written object takes back that whole write by returning the plugin to the backup, newest
write first (an older write waits until the later ones are reverted); without a backup, once the plugin changed again, or
after SkyWright was restarted, Revert says where the backup is so you can copy it back by hand, or to restore the mod from
MO2. A plugin SkyWright wrote into says so in its own header: the last line of its description (xEdit's File Header,
`SNAM`) reads `Edited by SkyWright <date>.` (the Gregorian date, whatever the machine's calendar), after the author's text, which is kept whole, and the next write updates that
line. Revert takes it away with the rest. SkyWright writes nothing to the mod's `meta.ini`. When the description has no room
for the line (SkyWright keeps a description to 512 bytes, its own choice, not a limit of the plugin format), the write
still happens, the description stays as it was, and SkyWright says so and to what size to shorten it.

SkyWright is in development. It is not released, and this repository is not yet public.

### Checking moving doors

A Start page scan with **Overlapping objects** on also checks how far doors can move when the
probe cannot read a usable fixed surface. The check covers enabled, in-scope doors admitted
by the overlap check's plugin and state rules. For an independently placed prop,
look for a pair whose surfaces start apart and cross at a sampled door pose. A lead
requires a selected mod to add a reference absent from the baseline. For example, a
new cabinet in the swing of another mod's door can merit inspection. The ordinary
surface test, its conflict count and its repair checks stay unchanged.

**Settings → Reuse motion calculations between scans** starts on. Turn it off to run the
same checks without reading or saving motion results. Free mode remembers the choice.
Existing entries remain in %LOCALAPPDATA%\SkyWright\motion-v2. The cache holds at most
512 MiB of entries in 16 buckets and evicts the oldest writes first. The prepared world and
overlap pair caches are independent. The global SKYWRIGHT_MOTION_CACHE=off also prevents
reuse. See [scan coverage and cache diagnostics](docs/scan-motion.md).

## Build and run

Requirements: Windows, the .NET 10 SDK, the .NET 9 runtime (the rulebook generator, `SkyWright.Rulebook`, runs on it), and git.

```
git clone <this repository>
powershell -File scripts\build.ps1
```

`scripts\build.ps1` makes the record rulebook (`corpus.json`) with `SkyWright.Rulebook` when it is missing (`-Rulebook` remakes it), then builds the Debug and the Release configuration, each followed by the houseCARL integration module (below). Each build of the app is one folder at the top of the checkout:

```
bin\Debug\net10.0-windows10.0.19041.0\SkyWright.exe        (and bin\Release\... the same)
```

| Path in the build folder | What |
|---|---|
| `SkyWright.exe` | The app |
| `Probes\<name>\<name>.exe` | Every probe, and conflictdiff, navedit, ordermap and viewprobe |
| `Tools\runcontrol\runcontrol.exe` | The run controller |
| `Data\` | The check registry, the severity table, the grouping of review rows (`scene-policy.json`), the rest of `data\`, and the record rulebook (`corpus.json`) |
| `Tests\workbench.tests\` | The app's tests, which run against this build |
| `skywright-layout.json` | The marker: which configuration, and where each piece is |

The app, run controller and integration module use SkyWright's owned libraries. The module's default record reader is runcontrol's read-only stdio command; operations that need an installed houseCARL use the caller's named provider. The build packages no houseCARL server program.

Debug is for working on the app; Release is optimized, so evaluations and anything timed use it. `dotnet build SkyWright.sln -c Debug` (or `-c Release`) builds one configuration of the app alone.

**How each program finds its pieces.** First a `WB_*` override (`WB_CORPUS`, `WB_REGISTRY`, `WB_SEVERITY`, `WB_RUNCONTROL`, `WB_HARNESS`, `WB_SCENE_POLICY`, and `WB_NAVOWNPROBE`, `WB_CONFLICTDIFF`, `WB_PROBE_DIRS`), which the app names in its log when it starts. Then the build the program sits in: its own folder (the app) or two folders up (a probe, a tool), where `skywright-layout.json` is. There is no other search, so pieces of two builds never mix unless an override names one. A scan is the exception: it always uses its own build's check registry and rulebook, and `runcontrol run` refuses to start while `WB_REGISTRY` or `WB_CORPUS` is set. A rebuild replaces the programs of that build, so do not rebuild a checkout while it runs an evaluation; parallel work uses its own git worktree, which has its own `bin\`.

Set `WB_MCP_PORT` to a port number to serve the app's state tools (`workbench_state`, `workbench_act`) on `http://127.0.0.1:<port>/`.

## Layout

| Path | What |
|---|---|
| `_geometry-harness/workbench/` | The app (`SkyWright.exe`) |
| `_geometry-harness/runcontrol/` | The run controller: census through bundle |
| `_geometry-harness/*probe/`, `_shared/` | The probes and the code they share |
| `_geometry-harness/viewprobe/` | The renderer host the 3D view uses (on SkyRender) |
| `_geometry-harness/*.py`, `tests/`, `planeassess/` | Detector development tools and bundle enrichment, and their tests; not shipped in the app. They find built programs through `buildlayout.py` |
| `integration/housecarl/` | The houseCARL integration module: tools for an AI that drives SkyWright (the AI-driven evaluation of a lab entry, which runs runcontrol for census to bundle and captures its records; the report, reel, narration and capture Python; the evaluation settings and the model agents; the in-game switch flips; `lookprobe`) and their data and tests. It uses SkyWright; nothing outside it refers into it (the `fence` guard). Its own solution builds to `integration\housecarl\bin\<Configuration>\` (its own probes and tools, with no bundled houseCARL server), never into the app's build folder, and its Python finds SkyWright and the module's own build through `skywright_paths.py` |
| `src/SkyWright.Engine/`, `src/SkyWright.Engine.Tests/` | The engine the probes and the app share: reading the world (placements, land heights, archive reads, what stands near a reference), geometry, contact, navmesh, Havok, reach, and the child runner, on `SkyWright.Core`, and its tests |
| `src/SkyWright.Guards/` | Checks a build and the unit tests do not reach: `harness-suites` runs the Python suites and the probes' self-tests (the module's too); `run-coverage` and `tool-index` check `docs/run-coverage.json` and `docs/TOOLS.md` by SkyWright's own rules; `fence` checks that nothing outside `integration/housecarl/` refers into it and that nothing reads houseCARL's reporting or compatibility skill folders or its agents; `child-runner` runs the engine's child runner on real children and the real clock; `no-console-windows` checks that every program SkyWright starts has no console window of its own (in the source, and live from a parent with no console) |
| `data/` | The check registry, the severity table, the grouping of review rows, the record field scope and the overlap triage policy |
| `scripts/build.ps1` | Builds the rulebook when missing, then Debug and Release, each with the integration module |
| `scripts/runlog.py` | SkyWright's run log for Python tools: the same records `SkyWright.RunLog` writes |
| `docs/clash-list-format.md` | The clash list format: clashes an AI, a script or a person writes for SkyWright to list and show |

## Checks

```
powershell -File scripts\build.ps1
bin\Release\net10.0-windows10.0.19041.0\Tools\runcontrol\runcontrol.exe --self-test
dotnet test bin\Release\net10.0-windows10.0.19041.0\Tests\workbench.tests\workbench.tests.dll
dotnet test bin\Release\net10.0-windows10.0.19041.0\Tests\SkyWright.Engine.Tests\SkyWright.Engine.Tests.dll
bin\Release\net10.0-windows10.0.19041.0\Tools\SkyWright.Guards\SkyWright.Guards.exe harness-suites
bin\Release\net10.0-windows10.0.19041.0\Tools\SkyWright.Guards\SkyWright.Guards.exe run-coverage
bin\Release\net10.0-windows10.0.19041.0\Tools\SkyWright.Guards\SkyWright.Guards.exe tool-index
bin\Release\net10.0-windows10.0.19041.0\Tools\SkyWright.Guards\SkyWright.Guards.exe fence
bin\Release\net10.0-windows10.0.19041.0\Tools\SkyWright.Guards\SkyWright.Guards.exe child-runner
bin\Release\net10.0-windows10.0.19041.0\Tools\SkyWright.Guards\SkyWright.Guards.exe no-console-windows
dotnet test integration\housecarl\bin\Release\Tests\HousecarlIntegration.Tests\HousecarlIntegration.Tests.dll
```

Eight workbench tests read real evaluation output and fail without the environment variables that point at it.

## Credits and license

SkyWright began inside [houseCARL](https://github.com/Avick3110/houseCARL), by Aaron (Avick3110), and reuses its code with his agreement. It is built on [Mutagen](https://github.com/Mutagen-Modding/Mutagen) and [SkyRender](https://www.nuget.org/packages/SkyRender). SkyWright is licensed under the GNU General Public License, version 3.0 only (`LICENSE`); see `THIRD-PARTY-NOTICES.md`. Where its history came from: `HISTORY.md`.

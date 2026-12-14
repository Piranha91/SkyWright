# Start, settings and scan coverage

The Start tab builds its controls in C#. No XAML resource file supplies its labels.

| Surface | Sources traced | Observation before editing |
| --- | --- | --- |
| Opening a profile, recent files, and selecting mods or individual plugins | `LauncherView`, `LoadMenu`, `Launcher`, `ProfileView`, `PreloadRun` | Five equally prominent open buttons precede every scan. The profile name appears twice. Mode choices expose command values. |
| Scan options, reports, and actions | `LauncherView`, `StartPage`, `ReportChoice`, `ScanScope` | The report selector shares the scan action row. The ready message incorrectly implies every check is on. |
| Progress, stopping, resuming and partial results | `Launcher`, `StartPage`, `ScanPipeline`, `PipelineView`, `CheckCoverage` | Distinguish stopping one check from stopping a whole scan. Keep unfinished, unread and skipped results visible. |
| Check names, hover descriptions and help | `ProbeNames` in `ProbeRuns`, `ProbeHelp`, `ProbeHelpPopup`, `PipelineView` | Hover text and help summaries can describe the same check differently. The help popup opens at full technical depth. |
| Instance, output, working folder and editing settings | `LauncherView`, `LauncherSettings`, `PathBox`, `DiskUse`, `EditingSettings`, `EditingSwitches` | The folder pickers repeat “Browse” without accessible context. Read and save failures have separate recovery information. |
| Dragon marker and navmesh display, view colours and navigation shortcuts | `LauncherView`, `ColoursSettings`, `ControlsSettings`, `Palette`, `ViewGestures` | Every colour and key binding occupies a permanent row. The two groups can be opened independently. |

The main coverage report covers the Load menu, editing and output warnings, and view controls shared with other screens.


## Changes and examples

- Start now leads with the opened profile and mods to check. Open another source reopens the file choices. More sources holds the clash list and folder browser. Selecting which results to show precedes the scan actions.
- “Check compatibility with my load order” became “Check load order”. The disabled button says how to enable it. The finished button opens Conflicts and has its own tooltip. “Include some” became “Choose disabled mods”. That action names the mods and the appropriate button for checking them together.
- “Conflict Detection Workflow” became “Scan checks”. The previous ready message said all checks would run. The revised ready state distinguishes checking one mod from checking several together, including when some checks are off.
- The profile selection no longer displays the internal mode keys. The Browse buttons and mod or plugin checkboxes now have accessible names. A mod’s list of plugins opens with a standard keyboard-operable toggle.
- A single summary supplies the hover description and help for each of the 22 runnable checks. For example, the occlusion summary now says “Looks for outdoor objects an occlusion plane may hide from view. Confirm each result in game.” Method details and limits remain available under How it works. A check that is off by default no longer says it cannot run.
- Removed the repeated “What it does” heading, the tooltip explaining the Mod Organizer 2 heading, and the separate headings above the colour and shortcut rows. The two Settings sections now open independently.

## Further design work

A long scan still has one row per check. A compact progress view would need to preserve individual stop and run actions and expose skips, errors and checks awaiting validation. Very large profiles still present a long list of mods. The existing filter helps by name or enabled state.

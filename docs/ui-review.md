# SkyWright UI review

Starting commit `21fc53e8b7fb056c9609efbc1f425afe8558244e` on `codex/ui-clarity`.

## Surface inventory

The workbench constructs WPF controls in C#. The control templates are embedded in Theme.cs. Start at Program and Shell.EnsureWindow to follow loaded inputs into their views.

| Surface | Presentation and text sources | Questions for the review |
| --- | --- | --- |
| Open and first run | OpenBar, LoadMenu, InputReaders, DataFolderOrder, SessionLog, Shell, LauncherView | Do the names match what the pickers accept? Can someone reach a profile, results and the session log from the keyboard? |
| Start, Settings and check progress | Launcher, LauncherView, LauncherSettings, ScanPipeline, ScanScope, PipelineView, ProfileView, ProbeHelp, ProbeHelpPopup, ProbeRuns, controls and colour settings, check registry | Are check scope, unavailable checks, interrupted work, and unsaved settings clear? |
| Conflicts, other issues and earlier results | Shell, ShellModel, BundleConflicts, FindingReaders, ResultsReader, ResultDetail, ResultsView, ResultTable, ClashList, ranking, decisions, coverage, check-specific wording and linked probe reports | Can users tell possible issues from verified changes? Are filters, imports, limitations and next actions intelligible? |
| Explore and load-order comparison | WorldView, WorldIndex, WorldMap, WorldMapTiles, WorldMapBuildings, LoadOrderPanel, LoadOrderIndexes, LiveCells, SceneDirector, Loading, WorldReadPrepare | Can users search a narrow pane, navigate by cell, and tell what an on-screen plugin switch changes? |
| 3D view, legends and camera | WorkbenchHost, ViewLayers, ViewState, ViewChoices, ViewGestures, LayerOverlays, FrameStats, WeatherChoice, DragonLandingChoice, ConflictMarks and ResultMarks | How many controls compete with the view? Do keyboard users have access to overlays and menus? |
| Object edits, context and patches | WorkbenchHost and its Parents partial, ContextRead, EditSession, MoveRules, Nudge, Recheck, Repair, WriteCloser, ParentGate, ExistingPlugin, PatchWriter | Can users distinguish a preview from a staged or written change? Are limits and irreversible actions visible? |
| Record conflict window | RecordConflictView, RecordConflictWindow, RecordConflictState, RecordConflictSource, parent record choices | Do actions identify their target and what saving does? |
| Integration surfaces | integration/housecarl/evalsettings_window.html, evalsettings option definitions, evalreport_templates and their report builder | Are settings, evidence, report sections and saved-file instructions understandable to a human reader? |
| State and automation | Script, StateTools, StateSurface, Shell.State, output schemas and tests | Follow anything also displayed in the app. Preserve action names, serialized values, tags, file formats and diagnostics. |


## What changed

| Area | Outcome |
| --- | --- |
| Opening data | Three common sources lead the Start page. Clash lists and other folders sit under More sources. Load and its Recent submenu work from the other tabs. The editable top path has a visible label. |
| Scan setup and settings | A loaded profile brings its mod selection forward. Scan controls and report filters sit in separate groups. All 22 runnable checks use the same short summary in their tooltip and help window. Details of the method, colours and input bindings open on demand. |
| Findings and saved evaluations | Counts distinguish interrupted, unassessed and completed checks. Patch comparisons identifies matching edits in words alongside the colour and shape. An empty comparison offers to open a saved evaluation. Older lighting reports lose the unsupported recommendation to disable a light. |
| World and 3D view | Common overlays stay visible. Scenery, issue highlights, marker types and view settings have separate controls. Map search waits until a load order is available. Arrow keys pan the map, + and − zoom, and Home fits it to the panel. |
| Editing and writing | Edit object, Visibility and Review decision group commands by task. Editing tools precede the lists. Related objects keeps move choices and incomplete-check warnings visible. Full check details expand. Patch creation, direct plugin writes and whole-plugin recovery identify their destinations. |
| Navmesh repair | A repairable finding offers Preview repair. Writing requires a preview for the same row. Outstanding parent decisions and taking back the last repair stay reachable when the selection changes. |
| Integration | The evaluation settings page puts default explanations and file details behind disclosure controls. Saving has an announced status and the offline page gives a working checkout-relative command. HTML and Markdown reports use the same image-source heading. |
| Automation and saved data | Changes to controls use the same loading, selecting, staging and writing methods as the other command paths. Stored check IDs, verdicts, settings keys and evidence files retain their formats. The Results key and the earlier visible tab name still select Patch comparisons. |

The source survey includes the 132 C# files in the workbench directory and the app-facing paths into the engine and the houseCARL integration. Lower-level exception messages can still appear as diagnostic details when a read, write or external tool fails. The per-surface notes follow the paths from report data, profile state and patch operations to the controls that present them.

- [Start, settings and scan checks](ui-review-start.md)
- [Findings, comparisons and record values](ui-review-results.md)
- [Editing, writing and recovery](ui-review-editing.md)
- [Terminology guide](ui-terminology.md)

## Representative edits

| Previously | Revised |
| --- | --- |
| “Conflict Detection Workflow” | “Scan checks” |
| “Dry run” | “Preview write” |
| “Write patch” when the destination was an existing plugin | “Update plugin”, with the destination named in the edit status |
| “Harmless to look at; safe to disable.” | Removed. The finding reports that the light reaches no measured surface. |
| “The Edits list marks each one written.” | Removed. The success message identifies the written file. |
| Column-layout instructions and a disabled future A/B control in the record window | Removed. Column headings identify plugins and the patch preview. |
| “Image provenance” | “Image source” |

## Independent review

Two fresh reviewers approached the interface as first-time modders. One read launcher and minimum-size screenshots before checking the source. The other read the edit, patch and comparison language, then inspected the populated Whiterun scene and record window. Their findings led to these additional changes.

- The empty Other issues message wraps at minimum width. Unavailable repair commands no longer crowd that screen. The World tab offers a working profile picker on first run.
- Settings distinguishes a profile source from an instance folder. The Patch comparisons tab identifies which saved files it accepts. Its filters and results table appear when an evaluation opens.
- The edit commands moved above the lists. Full source and destination paths moved out of the status line. Undo and write controls reflect whether the operation is available.
- The whole-plugin restore dialog names the file, lists the affected references and defaults to Cancel. Nudge messages describe what was actually checked. References from a quest and an initially disabled flag no longer imply a particular outcome in game.
- Record comparison identifies the plugin that wins before the patch. A single-plugin record explains how to inspect its values. Wide comparisons scroll to the patch column. Its footer reports unresolved values for this record only.
- The first profile capture used an empty test profile. The repeated capture shows a checked mod and an enabled Check load order button. An empty loaded profile now has a message of its own.

## Follow-up review, December 13

The original seven commits through `b8cfb644` form a single revision. Verification below describes the initial review. The follow-up run folder is `C:/hc-runs/2026-12-13-ui-clarity`. Use its recorded commit to identify the exact build tested.

- The load order panel now shows counts and priority. A permanent paragraph about rebuilding the cell is gone. Disabled plugin names are available on hover and the confirmation names the affected plugins or their count.
- “Continue the rest of the scan” on **Stop this check** became “Stop only this check and keep the scan running.” A shared check names the other checks that will stop.
- Write refusals give a reason and a next action. A missing **Patch output folder** directs users to **Settings**. The disabled Write control names any remaining parent decisions once earlier prerequisites pass. **Write repair** requires a preview on the same row. **Take back repair** and **Parent records** appear only when applicable.
- The restore tests check the plugin and edit history after cancellation, confirmation and an intervening write. Camera controls keep their previous mouse focus behavior.
- The two empty light summaries dropped advice about disabling objects. Earlier reports use the same wording on display. Verdicts, classes, counts and readings are unchanged. A stable summary identifier would avoid matching legacy prose.
- Evaluation setting keys, defaults and allowed values are unchanged. Eight known answers track revised default labels. The offline save command uses `integration/housecarl/evalsettings.py`.

## Larger design work

Large MO2 profiles and long scans still require scrolling through lists of individual mods and checks. A compact progress view would need to preserve failed, skipped and unassessed checks and their individual actions. The scene inspector also shares a narrow window with the world tree. At minimum size the tool tabs wrap and the Write controls and edit list can require scrolling. View settings starts collapsed for each scene. A detachable inspector or adjustable split between scene and editor would give either task more room.

The record comparison has one column per plugin. Pinning the record field and patch preview while scrolling across large load orders would make those comparisons easier. A write-history view could group affected records by plugin backup so users can inspect the scope of a restore before initiating it.

The new-patch and existing-plugin writers differ in which nudge checks they enforce. The UI describes the applicable command. Harmonizing the write policy would change editing behavior and needs its own design decision.

## Verification, December 12

The Release build compiled SkyWright, its rulebook and the houseCARL integration module. The build reported existing analyzer, nullability and ImageSharp dependency warnings. The workbench suite passed 2,076 tests, with 24 skipped by the suite. This run excluded tests marked for an external saved evaluation or exclusive timing. A targeted rerun of comparison, record, visibility and related UI tests passed 121 tests with one skipped. The 33 engine tests for the lighting check passed. The integration fixtures passed all 190 cases covering settings, saved defaults, report wording and comparison types.

The running WPF application was inspected with a disposable MO2 instance. Captures cover the empty Start page, a profile with a selected mod, Settings, Conflicts, Other issues, Patch comparisons, World, a populated Whiterun scene, the scenery menu and a cell record window. On the 200% display the two window sizes produced 2,854 × 1,609 and 1,534 × 889 client captures. Windows UI Automation measured the scene overlay, edit and write buttons at 56 physical pixels high (28 device-independent pixels). The smaller scene keeps Move, Drop to surface, Nudge and Disable visible. The single-plugin cell identifies Skyrim.esm and gives the All rows action for seeing its values.

Opening a saved evaluation in the running app revealed a setup selector that displayed both its stored key and its label. The selector now shows the user-facing choice and retains the stored setup for automation. The loaded comparison includes the result table with matching, unmatched and other edits.

WPF fixtures exercise narrow scan panels, filter menus, loaded and unavailable checks, and record comparisons with held-back, chosen and unwritable values. The three- and five-plugin record tests measure text against the cell boundary and scroll the patch column into view when necessary. The integration settings page was rendered in Edge at widths of 480 and 960 pixels.

The screenshots, test result files and command receipts are under `C:/hc-runs/2026-12-12-ui-clarity`. Use `launcher-final` for the launcher and profile, `scene-final` for the revised scene, `comparison-verified` for the empty and loaded evaluation, and `render`, `record-render` and `integration` for the fixtures. Visual review used the default theme. Screen readers, Windows high-contrast mode and an in-game playthrough remain unverified.

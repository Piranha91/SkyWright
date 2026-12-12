# Results and record comparison

| User surface | Sources | Review focus |
| --- | --- | --- |
| Previous Results | ResultsView, ResultsReader, ResultTable, ResultDetail, ResultMarks | Patch coverage, mod pairs, scene selection, filters, empty states, row details and clipboard |
| Scan findings and review decisions | FindingReaders, ConflictRanking, ReviewList, ClashList, BundleConflicts, Decisions, DecisionCompare, ConflictMarks | Report inputs, ranking, saved decisions and view availability |
| Per-check findings | DoorWords, RouteWords, OverlapWords, StrandedWords, SwitchWords, LightRows, OcclusionRows, CheckCoverage | Possible issues, measured results, unavailable data and unfinished searches |
| Record comparison and patch preview | RecordConflictWindow, RecordConflictView, RecordConflictState, RecordConflictSource | Value sources, writable and read-only views, per-property and record-wide choices, undo and warnings |
| Loss of work | NotKeptFact and consumers | Which changes were lost and what the user can recover |

The comparison table used color alone for the result. Its details described an untouched record as proof that a clash remained. The record window repeated the write status, displayed a disabled future command, and explained its column layout above every record. The experimental occlusion summary led with pixel counts and an internal camera ID.

## Changes and examples

- Patch comparisons opens with a file picker and a brief description of the saved evaluation it accepts. Loading an evaluation reveals the mod-pair chooser, result filters and table. Each result names its relationship to a patch edit alongside its colour. A matching edit still needs checking in game.
- “Not addressed” became “No matching edit”. “Patch change (3: a new value)” became “Other patch edit (new value)”. The detail view distinguishes a patch edit to the same object from evidence that the problem has cleared. A later plugin can still override the patch.
- An older report could say a light was “safe to disable”. New reports describe the measured reach. The workbench also removes that reassurance when displaying a saved report from an older version.
- Experimental occlusion findings name the plane, the object it may hide and the viewpoint. The coverage panel reports unchecked pairs and viewpoints. Continue explains whether more viewpoints can be checked or whether the outdoor search area must be identified again.
- The record window puts symbol definitions behind Value symbols and names the plugin supplying each column. Removed the repeated explanation of the columns and the unavailable A/B control. “BEFORE PATCH” identifies which plugin wins before the previewed patch loads. Reset record choices applies to the current record.
- The record table wraps long values, scrolls horizontally when plugin columns need more space and remembers the scroll position on redraw. Enter and Space choose a readable value. Unreadable values explain why the choice is unavailable.

The findings list and saved comparison answer different questions. The findings list reports checks on a load order. The comparison joins predictions to edits in an existing patch. Their filters and empty states use those distinctions.

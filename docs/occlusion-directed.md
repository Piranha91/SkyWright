# Directed occlusion search

## Reading a selected-mod search

**Try search** runs the experimental exterior check separately from **Run all**.
Use the result to choose a place to inspect. The check cannot confirm that
something disappeared in Skyrim.

* Each row names one plane and one object it may hide. If the same crate
  might disappear from six viewpoints, you get one row. Open it to preview
  the view with the largest affected pixel count. Right-click to choose
  any of the six saved viewpoints. The pixel count sums the visible pixels of
  predicted hidden shapes in rows 262 through 937 of the 1200-square image.
  Overlapping shapes can count the same pixel twice. This is neither a
  percentage of the screen nor an in-game measurement.
* With complete input and no witness, a negative result covers the assessed
  views only. Geometry can also rule out every candidate before a pixel check.
  In that case there are no measured views. A selection with no outdoor
  placements has nowhere to search.
* Coverage can be incomplete even after the search runs out of work. A
  returned view with an unreadable blocker was never assessed. A failure to
  find a standing place happens before rendering. Neither counts as an
  assessed view. Unread records and missing dependencies can also leave
  objects off the worklist. New receipts carry these gaps even when all
  known pairs were visited. Earlier receipts may lack these counts. Check
  the original search result for its input counts.
* Continue advances unfinished work. If the list is exhausted and inputs
  were missing, restore them and start a new search. A completed search
  cannot rule out a problem at an untested viewpoint.

### Checking a proposed fix

For example, if a wall moved and the old plane now crosses a doorway, keep
the wall and the visible object fixed. Record the observer cell, eye, aim
and field of view from the evidence. Compare the same view in the same
load order with just that plane disabled in a disposable test patch.
Check that the object is actually visible with the plane off. If a wall
still hides it, that view cannot demonstrate a benefit. If disabling the
plane restores the object, try aligning the plane with the new wall in a
separate patch and repeat the comparison from both sides. Recheck nearby
views and the unpatched control. Keep the edit separate until verified.
The witness preview is read-only. The search does not write a fix, prove
a performance benefit or mark a repair as resolved.

## Search inputs and scope

`occlprobe --directed REQUEST.json --occlusion-rule RULE.json --out RESULT.json`
investigates a finite exterior scope using the existing attribution and station
proof owners. `--measure-directed` adds exact-camera rendering of proven
candidates. It does not sample a route through the whole worldspace.

Requests use schema `occlprobe/directed-request/1`, state `load-time`, and a
`worlds` array. Each world has a plugin-qualified `worldspace`, explicit `cells`
and explicit `childWorldspaces`. The command also accepts the usual load-order
and instance arguments. `--target PLUGIN` may be repeated.

For selected mods, worklist construction asks the existing conservative
version/enable-parent ownership question once per distinct reference. A plane
that may involve the selection keeps every content candidate. Other planes
share a filtered content list. Missing or unread dependencies remain eligible.
The later attribution rule still decides whether a selected mod is responsible.
Without targets, the instrument search retains every ownership candidate.

The default `spatial-pairs-v2` policy builds the existing conservative bounds
index once per shared content population. A plane queries its complete station
square envelope plus the existing content reach, with unpruned height. This is
the same `MayOverlap` decision previously made after scheduling each pair:
placement origins, giant and off-origin spheres, touching bounds and unknown
models keep their existing meaning. Equal envelopes share their shortlists.
The exact floor-record dependency enumeration is lazy; a full-world snapshot
does not need to repeat it merely to obtain a station envelope.

Known bounds are scheduled first across all planes, followed by every unknown
bound pair. Both passes use the existing finite per-plane slices. Planes that a
checked mod (or, without targets, any mod) may add or change come first. Among
known bounds, objects that look largest from the middle of the plane's area come
first; unknown ones keep their original order. Unknown-only planes cannot delay all
readable geometry. This changes discovery order, not station or attribution
rules. The checkpoint stores and validates each list's known/unknown partition.
`WB_OCCL_PAIR_INDEX=0` retains the Cartesian scheduling/reference path. The
selector is part of the request binding, so continuation cannot cross policies.

Coverage separates `inventoryPairs`, `excludedTargetPairs`, `excludedBoundsPairs`, and `potentialPairs`
(the eligible worklist). `completedPairs`, `notAttempted` and `counts` describe
that eligible worklist only. Excluded pairs do not get individual checkpoint
rows. An interrupted inventory remains unknown; it is not a completed empty
search. Stable dense ordinals apply to the eligible worklist. Checkpoints from
another build are refused by their existing binding.

Shortlist cost counters report distinct bound reads, indexes, regions and tree
queries. Memory diagnostics distinguish private committed memory from managed
heap estimates. Acquisition allocation counters are current-thread and nested:
environment work can include context construction and physical model reads;
those counters must not be added as exclusive phase totals.

The first full independent UME/eFPS diagnostic excluded 737,720 of 912,435
target-eligible pairs with the exact spatial rule. Making unused floor scopes
lazy reduced shortlist setup from 26.374 to 4.442 seconds in subsequent finite
acceptance runs. All 16,184 common completed pair results matched, ignoring
scheduling ordinal. Both two-minute searches remained incomplete and produced
no candidate view; these are intermediate diagnostics, not a full production
benchmark or evidence that the overall performance target has been reached.

The default allowance is 120 seconds for setup, geometry and requested renders
together. Exit 3 preserves incomplete work. Final input verification is
mandatory and may extend the allowance. `--resume CHECKPOINT.work.jsonl`
continues only when configuration, assets, rules, code, camera and renderer
identities still match; every invocation writes a new output/checkpoint.

Geometry and measured summaries use schema 2. Full pair and view details live
in the newline-committed checkpoint, including rejected and unknown work; the
summary holds counts and measured evidence. The checkpoint stores shared content
lists and plane entries, then validates each completed pair against the existing
scheduler's exact prefix. It does not retain a completed-pair list or a set of all
pair identities in memory. Report projection streams the journal, verifies all
summary counts, and retains only the candidate views needed for measured results.
Candidate and measurement evidence still grows with actual candidate work.

Replay checks the journal hash on a handle that excludes writers. A stopped
continuation that has not revalidated its earlier prefix refuses publication and
tells the caller to keep the previous checkpoint. Schema-1/build-mismatched
checkpoints require a fresh search; previously verified result bundles remain
viewable. These storage changes retain per-event durable writes and additional
hash/replay passes, so reduced retained memory is not a production speed claim.

Sampling without a witness is not a clear-world conclusion. The measured path
retains exact camera, attribution, input refusals and pixel facts under its
declared static scene policy. Game admission remains held; this optimization
changes neither the pixel threshold nor the behavioral claim.

The automatic scope builder reads each selected plugin's placed sections once
and follows global holder directories, including moved and deleted versions.
It retains every lightweight exterior cell in each touched world, so a plane
filed outside the selected cell is not lost. Child navigation footprints come
from the shared world-metadata owner's declared parent relations. Interior
cells, missing world metadata, parent cycles and absent exterior footprints
stay explicit. Physical geometry is still read only by the directed search.

This scope covers source/holder worlds. It does not claim a global survey of
indirect reverse dependencies in other worlds. An absent exterior footprint
supplies no visibility negative.

`occlprobe --check --target PLUGIN --out RESULT.json` derives this scope for
every plugin owned by the selected mod and measures proven candidates under
one allowance, including scope preparation. It uses the packaged research
rule A12 unless `--occlusion-rule` names another rule. A12 accepts an upright
PortalBox whose normal has an absolute vertical component up to 0.021,
or an upright Box whose two horizontal axes each meet that limit.
The horizontal PortalBox test keeps its 0.001 limit. For example, a fence
behind a slightly leaning panel can now appear as a place to check. The
panel's tilt alone says nothing about whether the fence disappears.
Earlier A10 results retain their own rule. Start a new search to apply A12.
The original A10 bytes remain in `data/occlusion-rule-held.json`.
World topology
comes from world records only and is reused by later scene preparation.

The normal result uses `skywright.occlusion-check/1`. It carries held possible
witnesses with their exact cameras and pixel facts, unassessed pairs and views,
unknown inventory, remaining work, and hashed portable artifacts. Exit 3 is a
partial result, including a budget exhausted before scope construction. A
finished finite search still makes no clear-world or admitted game claim.
`--resume` accepts its portable checkpoint and writes a new segment. If scope
preparation never completed there is no checkpoint; retry the check.

The registry exposes `environment.occlusion` as a held, optional opt-in check
on the selected order. Runcontrol accepts exit 3 only for a validated partial
result whose configuration and targets match the plan. Both partial and
finished results remain inconclusive while admission is held. Every portable
artifact becomes a receipt output. Run integrity, reuse checks and bundle
verification reject an artifact omitted from the receipt even if the remaining
files and manifest were rehashed.

Exhausting the available pair worklist is separate from establishing its record
inventory. Exit 0 means that finite worklist finished; when records or dependencies
are unknown the stop text says the inventory remains incomplete, and coverage
retains those unknowns. It never means a complete visibility survey. Even if every
pair is unassessed, exhausting the worklist produces `finished` and exit 0: these
report completion of attempts, not successful assessment. The app disables
Continue for such a result because the unchanged worklist has no remaining work.
After supplying missing inputs or changing the assessment rules, start a new
search; continuation must not silently reinterpret already completed attempts.
The unassessed counts and held status remain visible.

A renderer
crash or a successful child missing requested reports is reported as a renderer
failure, with completed reports retained for continuation, not as spent time.

Station construction refuses missing, duplicate or deleted base metadata before
large-reference reach filtering. Otherwise an unknown giant floor outside the
ordinary neighbour cells could disappear before its geometry reader is called.

The extended default renderer report adds configuration/depth-input identity
fields. Its input hash can differ from reports from older builds even where
pixels agree. Compare shared input facts, camera and measurements explicitly;
do not treat whole-report byte equality across these versions as the contract.

Asset receipts keep the resolver's ordered winning provider and the exact bytes
consumed. Multiple providers are ordinary overrides, not unknown precedence:
the receipt retains the resolver's `Ambiguous` contention flag without treating
it as incomplete. Missing bytes, an incomplete resolver read, a changed winner,
or decoding a losing provider still prevents a complete measured result.

An explicit runcontrol `resume` schedules one further bounded segment of an
unfinished accepted search. It checks the previous result and artifacts before
launching, then the probe rechecks its checkpoint binding. Every segment has a
fresh destination. Receipts and the recovery journal retain the last accepted
result across interruption or rejection; finite completion clears that marker
and is reused on later resumes. If scope never finished, resume retries scope
without inventing a checkpoint. There is no automatic loop. Repeating ordinary
`run` retains the partial result; only an explicit resume requests more search.

The app exposes an experimental Try search action and explicit selection; Run
all leaves this held check out. Results retain possible witnesses, partial or
unknown coverage and scope limits. Opening a witness uses its saved observer
cell, eye, aim and field of view in a read-only scene preview, which is not a
new measurement or an in-game confirmation.

Continue scan applies to the launcher's own latest unfinished result. It resumes
the original plan after the controller checks its inputs, finalizes, writes a
new bundle and verifies that bundle before displaying it. Earlier bundles stay
available if a later step fails or is aborted. Other unfinished checks in that
same plan may also run; this action does not adopt new selections. A relocated
checkpoint remains usable through the probe's explicit CLI; the app does not
silently adopt a foreign bundle as a runnable local plan.

Portable checkpoint export copies the exact completed measurement reports beside
the new checkpoint and stores contained relative paths. Moving that package
does not depend on the original run folder. Export checks report bytes before
and after copying; changed bytes invalidate the attempted export. Existing
destinations are refused. Continuation still enforces the original input and
code binding and revalidates assets and measurement semantics. Older run-local
checkpoints with absolute report paths remain readable.


Station acquisition shares one immutable navigation cell directory across the
planes and designated child worlds of the same input read. Each graph closure
still owns its seeds, pending links, decoded sections and reachability facts;
no previous plane can donate a proved connection or consume another plane's
allowance. World grouping preserves the original plugin/row order and retains
unknown bounds. `WB_OCCL_NAV_DIRECTORY=0` constructs separate directories for
comparison. This changes acquisition only, not the prepared-file schema or
station rule. The report records inclusive allocation costs for floor inputs,
navigation, classification and model reads; nested counters are not additive.

Floor models use the existing 256 MiB charged-byte budget, including metadata
for empty and unread models. Retention no longer stops at 512 entries while
most of that budget is unused. Oversized values are evaluated normally without
entering the cache or evicting its useful contents. Asset receipts and final
byte/provider verification survive eviction. `WB_STATION_MODELS=count` retains
the 512-entry comparison limit; the report exposes hits, evictions, oversized
values and retained model count alongside charged bytes.


### Outer-cell rendering

Directed measurements explicitly request the shared `RingReach.EdgeRadius` square (`--ring 2` under the current inferred grid policy). The renderer's default diagnostic 3x3 omitted subjects in the second loaded cell, including Ultimate Markarth 00080A seen from MarkarthKeep. This previously failed an entire renderer child rather than measuring the requested subject. The selected report remains a projection of the full requested scene; it does not load only the subject or omit blockers. Renderer evidence now records the requested ring and cell count, and labels bounds-reaching edge/large-reference additions. This finite static population does not certify live streaming or LOD. Material, pose, population and missing-subject refusals are unchanged. The directed measurement identity advances to version2; earlier measurement evidence cannot silently join it.

The compact driver checks exercise the actual renderer parser without graphics and refuse a regression to ring1. Cell record reuse also retains an owned copy of the loaded-cell boundary: every shot restores it for persistent, edge, water and LOD admission. Previously a repeated wide-ring shot silently returned to the default boundary while retaining wider raw records. Copy-isolation controls catch a deliberately shared mutable boundary. Native replay of both originally failed batches (four shots) matches fresh-process renders exactly in pixels, reports and artifact sets; both requested subjects are present. The repeated identical camera retains 25 cells and 3,611 references in each shot. These scenes remain incomplete for depth admission because of unsupported inputs. Earlier failures remain in the combined campaign evidence.

The render comparator compares receipt `ArchivePath` and `LooseFilePath` fields as literal input identities. Unlike output paths, these must not be normalized away; changed-provider controls enforce that distinction.

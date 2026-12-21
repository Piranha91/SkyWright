# Occlusion geometry and attribution

`occlprobe` calls `OcclusionAttribution` and `OcclusionRule`. Its geometry candidates are not visible-loss findings.
The recorded-station mode and its options are described at the top of `Program.cs`.

Recorded mode reads prepared cell sections through `WorldRead`, then follows every required version and enable
parent globally, including interiors and other worldspaces. Persistent-cell records remain in the inventory even
when their origins are distant. A remote dependency does not become a scene object merely because its cell was
read. Missing bases/models are unassessed geometry; nondeleted records without placement or with duplicate
versions remain explicit unassessed inventory. Deleted, moved-out, marker and base-only populations have separate
counts. Preparation and section-read costs are reported, and plugin changes refuse publication.
`--world-read-cache DIR` selects the shared prepared-file folder; a cold preparation still reads the plugins once.

To explain particular candidates without a station survey, use:

```text
occlprobe --audit-views request.json --occlusion-rule rule.json --out audit.json --instance DIR --profile NAME --game DIR
```

The request names between one and 128 exact views:

```json
{
  "schema": "occlprobe/view-audit-request/1",
  "views": [
    { "id": "example", "plane": "000800:Planes.esp", "content": "000801:Objects.esp", "eye": [100, 200, 300] }
  ]
}
```

Ids must be distinct, FormKeys plugin-qualified, and eye coordinates finite. Unknown, missing and repeated fields
refuse the request. This mode cannot be combined with survey filters. It retains all versions of the named records
and their enable parents, including nonlocal parents, up to 256 keys; an over-limit closure refuses rather than truncates.
It reads the required versions' models and does not construct a world scene.

The output contains the request/rule identities, configuration identity, model source and byte hashes, content
spheres and the attribution owner's steps in evaluation order. A step says which mods were removed, which version
remained, and whether it was hidden, outside, absent, disabled, unreadable or unsupported. The trace is observational:
turning it on does not change the attribution result. Missing records and nondeleted records without placement remain
unassessed. Existing output files are preserved; publication is atomic after plugin/model rechecks.

This audit establishes geometry at the supplied eye only. It does not validate a standing place, render blockers,
measure visible loss or prove in-game behavior. Removal of a mod follows record versions while retaining winning base
and asset facts; it is an attribution approximation, not a promise that the reduced load order can run. The trace
retains the dependent-plugin disclosure. Earlier evidence without input hashes cannot be assumed byte-identical.

Version chains are frozen before evaluation so discovered bounds and attribution share the same record facts.
Nondeleted records without placement facts remain unassessed, including earlier versions and enable parents;
an explicit deletion still establishes absence. A deleted enable parent cannot inherit an enabled state.

`--audit-records keys.txt` exports only the bounded record/parent chains and needs no rule or models. Both audit modes
share the same record reader. `--self-test` checks parsing and refusals without game data; engine tests own the rule.

Under policy `occlusion-directed-observing/6` the camera uses water from the exterior grid cell.
At (0, 0) a worldspace's persistent cell can carry the same coordinates. Its objects still count.
Two different exterior cells at the same coordinates still leave the station unassessed.
Start a fresh search for checkpoints made under an earlier policy.

The directed-view provider uses k = [0.5, 1], lateral = [0], and bearings =
[0, 45, 135, 180, 225, 315] degrees. That gives twelve PortalBox or twenty-four Box proposals per pair. The existing
observing composer supplies physical floor, water, eye height and level gaze; the target XY changes where
the camera looks while preserving its height. At each eye the camera looks at the content shape inside the plane's
shadow that is nearest in plan (a tie goes to the smaller x, then the smaller y), so the order the model lists its
shapes in cannot change a view; with none inside, a one-shape content keeps that shape as its target and a
many-shape content looks at the plane's centre. Policy `/1` aimed at the first listed shape; its checkpoints refuse.
The subjects are the model's drawn shapes: a hidden shape is not one, nor is a shape named `EditorMarker` (the shared
`ShapeDrawing` rule; policy `/3` kept it), and an effect-shader shape is. A model read only in
part (a shape block the reader did not enumerate, or any shape posed at run time) cannot prove that nothing is hidden:
its pair is unassessed with the reason "the mesh could not be read completely, so SkyWright cannot tell whether a plane
hides part of it; look at the object in the game to check". Its drawn rigid shapes with a stored sphere still nominate views, and a view keeps its witness, but
an eye whose verdict rests on one of its versions being outside a shadow cannot tell (policy `/5`; `/3` and `/4` made
no views for it). Policy `/2` took every listed shape, hidden or posed, at its stored sphere; its checkpoints refuse.
Each proposal keeps a stable id and its composition, station or
attribution outcome. A finite search without a witness is not evidence that every possible view is clear.

`--directed request.json --occlusion-rule rule.json --out result.json` connects this provider to live prepared inputs.
The request is explicit about plane cells and child footprints:

```json
{
  "schema": "occlprobe/directed-request/1",
  "state": "load-time",
  "worlds": [
    { "worldspace": "000800:Example.esp", "cells": ["000801:Example.esp"], "childWorldspaces": [] }
  ]
}
```

Plane inventory includes references ever filed in those cells or their persistent cell whose winner remains in the
requested world. Lightweight content records cover the relevant worlds so remotely filed and giant models cannot
vanish from the search. Models are decoded lazily, after target filtering; complete source bounds can exclude content
outside the finite station-square envelope plus the recorded path's 6144-unit content reach. Unknown bounds remain
unassessed. The request does not claim exhaustive plane discovery outside its named cells.

Work order gives each plane eight potential pairs per pass. Contexts retain two planes and two floor fields each;
physical model storage retains at most 256 MiB of estimated geometry and 512 entries. Oversized models are used once,
not truncated. Each plane may follow the same deterministic prefix of at most 64 remote navigation lookups, independently
of prior pairs or cache history; an unproved connection remains unassessed. No route sampler runs.

The default `--allowance-seconds 120` includes setup. Cancellation and the 6 GiB process-memory allowance are cooperative:
an in-flight decode or cold prepared read may finish before stopping. Mandatory final plugin/provider/byte verification
also contributes to the reported total. Exit 3 means partial work; exit 130 means a handled user cancellation; exit 4
means a continued check stopped (time, memory, a stop from the keyboard) before it had its earlier results back, wrote no
result and left those results as they were, to be continued again; exit 6 means a continued check refused its earlier
results because they belong to other inputs (the load order, the mods or SkyWright itself changed since they were made,
which includes a mesh they were made from that provably differs now: other bytes, another winning mod, added or removed),
wrote no result, and needs a new search; earlier results that are damaged or cannot all be read back (the check cannot go
on from them, and says to start a new search), or a mesh that cannot be read, stay exit 2. A finite
completed geometry search exits 0 even when individual pairs remain unassessed; the coverage block preserves those cases.
None of these statuses establishes general game visibility or an exhaustive negative.

`--stop-after-pairs N` is a test aid, never an option for a real check. With `--check` or `--directed`, the search stops itself
once N pairs are done (pairs copied from earlier results count), through the same stop as a spent allowance: the same
checkpoint, exit code (3 for a first search; 4 for a continuation stopped before its earlier pairs are all copied) and
sentence. The result's `stop` and a `stopped` event in the checkpoint name the request, so such a result never reads as an
allowance that ran out. It makes a stop with saved work repeatable on a small fixture (runcontrol's real-occlprobe cases).

Add `--measure-directed` to measure proven candidates during the search, under the same allowance. This emits
`occlprobe/directed-measured/1`: selected subjects receive isolated draws against the unchanged full renderer blocker
population. Worklists use the camera's own unique winning cell and exact reconstructed yaw/pitch camera. Reports must
match the configuration, rule, ordered plugins, renderer build, plane and subject geometry, selection and consumed
model/alpha inputs. Incomplete scenes remain unassessed even when they contain positive samples. The static loaded-grid
scope and game-admission hold are explicit; a measured view is not a general game-visibility certificate.

The renderer is a contained child with the search deadline and cancellation token. A completed report survives a later
interrupted shot; the unfinished views remain pending. Setup and mandatory final identity verification are included in
the reported elapsed time and may extend the cooperative allowance. The child reports its stop/exit and log identity.

The first candidate pair launches immediately. Later candidates share a child after eight pairs or
two seconds of collection, checked between completed pairs; finite completion flushes the tail.
Every view keeps its own exact hashed plane/subject selection through a worklist selection map.
The existing renderer reuses scenes under its dependency checks; grouping never substitutes a
cell-name match for input identity. The global allowance and cancellation still stop the child,
and completed pairs whose views were not reached remain pending in the checkpoint. Batch membership
does not affect a saved report's selection identity or its strict import on continuation.

Each result has a `.work.jsonl` checkpoint. `--resume previous.json.work.jsonl --out next.json` validates configuration,
request/targets, state, rule, camera policy, executable/engine/asset-reader builds and all previously read asset providers
and bytes. Only complete newline-terminated pair events are reusable; an interrupted last pair is attempted again.
Each invocation writes new artifacts and preserves earlier evidence. A changed input refuses continuation. Model receipts
survive geometry eviction, including missing assets that could become available later. Measured mode also binds the
renderer package through runcontrol's existing package identity, and journals completed report paths plus content hashes.
Continuation revalidates the report bytes and their consumed assets before scoring them again. Changed mode/code/package
or inputs refuse reuse. Each invocation has a fresh render directory; prior reports are never overwritten.

Before a proposal becomes a geometric render candidate, it needs a complete station proof for that exact eye.
The route owner's per-point validator supplies reachability, clearance and child-worldspace checks without running
the route sampler. A cut or otherwise incomplete dependency context remains unassessed. The live command has synthetic
plugin checks; real-render equivalence, production measurements, held-out directed recall and scan integration remain pending.

The station input consumer reads prepared sections around a finite set of proposed squares, retaining persistent,
moved and large-reference floor candidates through the existing floor-filing owners. Base bounds, model paths,
worldspace defaults and large-reference lists share one top-level read per record snapshot. Floor models are decoded
only when a physical floor field asks for them. Incomplete scope stops before those reads; missing models, unresolved
enable chains and diagnostic render fallback remain unassessed. Raw record paths and prepared cells share a source
identity, and the caller must recheck plugin/model bytes before publishing any proof.

The navmesh consumer resolves winning records and outgoing links incrementally. It retains deleted, moved, unread
and missing targets, and can stop once the graph owner has enough facts for a requested positive door connection.
It does not classify an unfinished or unsuccessful graph search as inaccessible. Schema 6 of the prepared reader
preserves cross-cell duplicate NAVM flags and actual vertex-grid bounds with explicit completeness. The local navmesh
reader uses those bounds to retain nearby giant geometry filed remotely and every unknown bound. It resolves local
seeds before remote links, so a long graph branch cannot starve the covering-mesh population. These consumers have
synthetic-plugin checks, not a production speed claim.

Directed station proofs opt into `RouteStations.Classify(..., requireDoorConnection: true)`. That mode requires a
connection through supplied navmesh nodes to a door triangle, using the existing graph and link policy. A dangling
edge or an unread target outside the local area cannot establish access. Failure to find a door connection stays
unassessed: it does not prove every possible access route absent. This is a sufficient proof under the existing
door-triangle convention, not new evidence about door behavior. The default route survey retains its own exit rule;
its classifications cannot be substituted for directed proofs. A directed proof cannot invoke the route sampler.

`proofprobe --only stations` runs the existing station proof, including its frozen default-camera hashes, independently
of the other proof suites. It checks that omitting the new target gaze preserves the earlier observing behavior.
`proofprobe --only route-stations` runs the existing route survey proof independently.

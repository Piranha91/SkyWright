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

The directed-view provider uses policy `occlusion-directed-observing/1`: k = [0.5, 1], lateral = [0], and bearings =
[0, 45, 135, 180, 225, 315] degrees. That gives twelve PortalBox or twenty-four Box proposals per pair. The existing
observing composer supplies physical floor, water, eye height and level gaze; the optional target XY changes where
the camera looks while preserving its height. Each proposal keeps a stable id and its composition, station or
attribution outcome. A finite search without a witness is not evidence that every possible view is clear.

Before a proposal becomes a geometric render candidate, it needs a complete station proof for that exact eye.
The route owner's per-point validator supplies reachability, clearance and child-worldspace checks without running
the route sampler. A cut or otherwise incomplete dependency context remains unassessed. The provider is currently
checked on synthetic inputs; connecting the live input consumers to directed scanning and scan integration remains pending.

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

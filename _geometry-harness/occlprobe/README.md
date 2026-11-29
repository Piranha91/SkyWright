# Occlusion geometry and attribution

`occlprobe` calls `OcclusionAttribution` and `OcclusionRule`. Its geometry candidates are not visible-loss findings.
The recorded-station mode and its options are described at the top of `Program.cs`.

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
checked on synthetic inputs; live snapshot construction and scan integration are separate pending units.

`proofprobe --only stations` runs the existing station proof, including its frozen default-camera hashes, independently
of the other proof suites. It checks that omitting the new target gaze preserves the earlier observing behavior.

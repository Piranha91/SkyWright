# Door arrival facts

`doorprobe --arrival-facts` adds an optional physical read after the normal
prepared door-record scan. Use the usual `--instance`, `--profile`, `--game`,
`--order`, `--cells` and `--emit` arguments. It requires `--world-read on`.
The `.doors.json` sidecar contains an `arrivalFacts` object with schema
`door-arrival-facts/1`; ordinary conflict rows keep their existing contract.

The source door's teleport supplies the arrival position. The destination
door supplies the containing cell. Each arrival is read in the combined load
order and in the source winner's own plugin/master view. Arrivals sharing a
destination and view share scene acquisition, navigation and physical geometry
preparation. A bounded decoded-model cache is shared across views.

Each fact retains all physical surfaces and navigation triangles containing the
arrival's horizontal position, with heights and suppliers. Navigation includes
weak-component membership, directed links and unresolved graph boundaries.
These facts do not select the player's actual landing, infer a snap rule, or
establish that a character can walk away. Physical floors and navmesh heights
are separate measurements.

`--arrival-body BOTTOM,TOP,RADIUS` supplies an optional capsule hypothesis,
relative to the authored arrival. Dimensions must be finite, radius positive,
and height at least twice the radius. There is no calibrated default body.
Without this option, support and navigation are still read; body contact stays
unmeasured. With it, contact uses the shared `MeshAnchor` predicate over authored
actor-solid geometry. Fallback or unread geometry retains an incomplete reason.
Runtime poses, swaps and transition behavior are outside this static policy.

`--arrival-allowance-seconds N` controls one allowance for the whole physical
phase (default 120 seconds, maximum 3600). Cancellation keeps completed facts
and explicitly lists every unvisited request. Exit 3 indicates an incomplete
search; input errors use exit 2. Consumed plugin and asset bytes are verified
before publication, including after cancellation, so final verification can
extend the allowance. Cost fields include that verification time.

`SearchCompleted` means every requested arrival was visited, not that every
input was readable. Inspect each fact's `GeometryComplete`, `LocalNavComplete`,
`GraphClosed` and `Unassessed` fields. Neither completion nor a clear static
capsule result promotes a held player or character verdict. Live admission and
normal scan integration have separate gates.

The primary conflict output also carries separate coverage for physical
support and local navigation when this phase is requested. These counts survive
the existing verified-bundle path even if a consumer does not load the detailed
sidecar. They never increase the judged counts for player or character behavior.
The normal held door scan continues to read record pairing without requiring
every destination's physical payload.

## Arrival-model disposition

The recorded character trials contradict a rule that makes continuation a
monotonic function of distance from navigation: an exterior sequence was usable
at 67.6 units, unusable at 130.9, then usable at 259.7. The lowest tested interior
distance, 60.9, also failed. Changing the distance cutoff cannot explain that
sequence. This rejects the distance-only model; it does not calibrate a different
geometric rule.

Two explanations remain unresolved. A support/landing/connectivity model could
explain different outcomes if the actual landing or usable route changes.
Alternatively, transition and actor-movement behavior may require information
outside a static graph. Existing observations do not identify the actual landing
triangle and a fixed continuation endpoint in every trial, so they cannot
distinguish these explanations. A weakly connected component is not a usable
directed route, and the nearest triangle is not an observed landing.

The player evidence must also retain its original quantities. The recorded
vertical band measured signed offset from navigation, not from a physical floor.
The wall band measured depth past a wall face, not capsule clearance. Exterior
snapping/pushing contradicted transferring those indoor bands. Protected test
falls do not establish safety from fall damage. Registered scorer exclusions and
exploratory far-side observations remain separate evidence; neither is silently
relabeled to make a model pass.

## Flat interior control, 19 December 2026

Piranha approved judging continuation from the actual landing to a fixed
exit. Keep that question separate from a return link in the records. The
return link is the primary coverage line that runcontrol validates. A held
walking check still records every unassessed arrival.

The [DevBench study](C:/Users/Piranha/.codex/visualizations/2026/12/20/01a290c7-9952-76f2-bd5e-34ef5620aa20/extension/walk/WALK.md)
varied only the outgoing link between two triangles across one level floor.
The reverse link remained. The player used the door in both directions. The
two character landings were 0.95 units apart. From each landing a clothed
walker reached the same target within 64 units in 3D on the first request.

| Forward link | Closest after transition | Closest after direct placement |
| --- | ---: | ---: |
| Present | 32.24 | 32.65 |
| Removed | 32.99 | 32.65 |

The missing forward link did not prevent either walk. This rules out using
that stored link alone to label the landing unusable. It does not show how
the engine handled the edge or how actors behave with a blocked route.
The bounded study stops here. A replacement rule would need discriminating
controls and the separate G2 and G3 real-mod evidence. A harmful fall needs
a measurement that accounts for protection effects.

Current admission remains `load-door/2-held-arrival`: record pairing only;
support, body collision, harmful fall and character continuation remain held.
The acquisition and bundle coverage are implemented independently of those
behavioral gates. There is no admitted physical threshold to implement for the
held clauses yet.

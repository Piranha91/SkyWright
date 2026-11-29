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

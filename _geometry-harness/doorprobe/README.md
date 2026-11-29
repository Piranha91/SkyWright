# Door evidence

`doorprobe` keeps the direction of travel explicit: the source door's teleport
states the arrival pose, while the far door's containing cell states where that
pose belongs. Return-link comparisons retain intentional one-way and declared
master exemptions. A return link does not establish a safe or usable arrival.

Rule `load-door/2-held-arrival` withdraws the provisional nearest-navmesh-distance
classification. Recorded character outcomes are nonmonotonic with distance;
neither a larger offset nor a nearest connected triangle proves what happens
after transition. Character rows and reverse predicates remain `Unmeasured`,
including when re-asking an old distance-based row. They cannot establish a new
defect or a successful repair. Missing far doors keep their pairing row without
an additional arrival row; coverage still records unassessed arrival behavior.

The sidecar lists separate admission states for return links, player support,
player collision, harmful falls and character continuation. Player support,
collision, fall and continuation remain held. The recorded interior vertical
quantity was a navmesh offset, not depth below physical collision; wall-face
penetration is not a nearest-triangle or clearance measurement. Exterior snapping
prevents transferring the interior bands. Protected falls do not establish safety.

Static arrival facts and game observations are separate. Supporting surfaces,
multiple possible landings, unreadable geometry and an incomplete graph must
remain explicit. Physical facts must come from the shared geometry readers.
No threshold, graph surrogate, or absence of a finding admits a held clause.

The default record scan uses prepared world files. Selected source cells seed
door keys; batches follow all holders of those doors, their far doors and enable
parents. Moved winners, cleared teleports and deletions replace older facts.
Unrelated placed records are decoded only when they share a required cell section
and are not retained in the door history. Each view uses its own destination-cell
metadata. Return-link checks request no navigation, LAND or model payloads; their
physical arrival reading remains explicitly unmeasured. A cold shared-file build
still prepares plugin contents once, so preparation and scan costs are separate.

`--world-read off` retains the previous whole-order scan for comparison, including
its descriptive nearest-navmesh readings. Those readings do not establish a
landing or a complete graph. `--world-read-cache DIR` chooses the shared cache.
The sidecar records read identity, preparation/reuse, sections read, records
decoded and versions retained, plus arrival rotation, NoAlarm and enable state.
An unresolved enable chain is reported as unresolved, never trusted as enabled.
An unknown source-cell selector refuses; a baseline pair outside selected source
cells stays `Unmeasured` instead of becoming resolved through absence.

The registry remains opt-in and held. Required game confirmation and the existing
launch allowance are unchanged. `--self-test` exercises the parser and synthetic
record views; `runcontrol --doors-self-test` checks the registry and the actual
differential owner. Neither is a substitute for game admission.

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

The registry remains opt-in and held. Required game confirmation and the existing
launch allowance are unchanged. `--self-test` exercises the parser and synthetic
record views; `runcontrol --doors-self-test` checks the registry and the actual
differential owner. Neither is a substitute for game admission.

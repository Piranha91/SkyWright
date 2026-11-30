# Route proof input acquisition

The repair route arm previously enumerated every placed record, navmesh and LAND in every plugin to judge a small `--near` or `--near-file` question. `BlockReadFeed` now acquires the question's complete worldspaces or interiors from `WorldRead`, follows all reference and navmesh holders, and recursively follows every historical enable parent. `BlockWalk`, `LastSighting`, `FloorFeed`, actor-band selection and the route rule still own admission and measurement.

The initial selection includes every version of the target cell's space facts. Exterior spaces include their persistent cells and every filed grid cell; there is no new distance limit or assumed maximum mesh size. A reference or navmesh moved to a different space still contributes its later record, so it removes its old copy. A deletion without placement or geometry does the same. Parent chains can leave the selected spaces and can contain cycles or missing records. Missing facts retain the existing unresolved result.

All top-level base, race, NPC, collision-layer and worldspace facts are still read in load order. The prepared walk passes the existing floor owner its large-reference lists and base bounds. Records from a remote holder cell are filtered to the followed keys, so unrelated references do not enter the population through that cell.

The original full walk remains the comparison path with `SKYWRIGHT_WORLD_READ=off`. An active Base Object Swapper file, an explicit state, a duplicate holder, an unreadable prepared file or an exceeded planning budget selects the full walk with a stated reason. The planning budget counts retained references, navmesh vertices and triangles (two million); it is a workload bound rather than a claim about exact heap bytes. Ordinary scans without a near question retain their existing walk.

Proof JSON and asset receipts are unchanged. Console acquisition and whole-index census counts now describe the records actually acquired. The route proof continues to compare per-reference judgeability and binds both arms to their configurations, requested positions and consumed asset bytes. This unit makes no in-game admission claim.

Validation includes the original moved-reference/navmesh and large-floor fixtures through both readers; remote enable ancestors, a missing parent, a deleted ancestor and a navmesh-only remote holder; a forced planning-budget failure; and whole-document comparisons for actual single and batch fixture CLI runs. Real production timing is recorded separately from these correctness controls.

# Contact dependency closure

The repair population must include questions whose answers can change, including
previously harmless relationships. A list of old findings or a three-cell-wide
ring around edited records is insufficient.

The counterexample in `test_contact_scope_closure.py` writes actual plugins and
collision meshes. A giant support with no useful OBND reaches a dependent four
cells away. Another mod moved the dependent's original small support. Moving
the giant away creates a Stranded finding against that other mod. The previous
population rule omitted it because neither endpoint was a seed or in the ring.
The inverse fixture restores the giant and removes the finding; the unpatched
arm therefore needs the patch file's new pose as well as its own old poses.

`PopulationScope.ContactSeedPlacements` supplies historical bases and poses plus
the raw patch placements, with rotation and scale. `ContactIndex.AffectedDependents`
queries the existing complete dependent hash using those bodies' geometry and
the rule's collision-radius padding. These affected dependent keys extend the
existing seed/region test. The existing moved-host discovery and complete
winning-host index still judge every retained question. No previous finding list,
observed support graph or duplicate record index replaces those owners.
Base-only overrides can change a dependent's body without adding a placement
step. A small supplemental hash holds those winning bodies, so their extended
bounds also participate in discovery. It does not change the original authoring
hash or the full scan's rule population; an unreadable changed body is retained
as an affected question.
Discovery is bounded independently of mesh size: a changed dependent spanning
more than 4,096 hash tiles is kept as affected without insertion, and a seed
query exceeding 65,536 tiles retains its whole space. These limits change only
how much work proves the scope; they never exclude a contact or change a verdict.

The whole pass's historical host-radius prefix is retained even when a scoped
pass skips that host's contact measurements. This preserves the subsequent
candidate visitation order and carries the radius into the mesh pass. Unknown
enable chains still pass through the existing rule gates and remain unjudged.

Missing base metadata, missing/nonfinite bounds, or an uncertified replacement
mesh retain the whole affected space; an unknown space retains the whole order.
The replacement-mesh test uses the existing per-body `ModelFromDeltaFolder`
owner. An unrelated NIF in the same selection does not widen every seed.
Current winning bounds do not establish the removed or not-yet-enabled mesh's
extent. This fallback can cost a whole-world contact pass for a folder selection;
it is printed in the run log and is not a claim of bounded work for that case.
Ordinary placement-only patches with known bodies stay local.

Scoped measurement identity includes `contact/geometry-dependency-closure/1`.
`WB_CONTACT_DOMAIN=0` retains the old region-only path for comparison. It is not
the safe path for proving a patch harmless. Contact verdicts, tolerances, full
scan behavior, and the existing geometry/rotation limitations are unchanged.

Validation covers remove/restore support in both arms, one and two workers,
full emitted row equality, missing-body fallback, collision radii and scale,
missing metadata/space, asset counterfactual uncertainty and monotonic radius
retention. The existing population suite still compares every retained row
field with its whole scan. Its folder-selection table now includes the remote
K3 row because the changed exterior meshes require the stated whole-world
fallback. The new known-geometry fixture separately forbids that fallback.
Production cost is measured with the combined benchmark, not inferred from
these small correctness fixtures.

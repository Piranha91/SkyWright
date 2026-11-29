# Clearance only when the stranded rule needs it

`StrandedRule.BeforeClearance` owns the existing body/reach prefix of the rule.
`Decide` calls that same prefix. The scanner can therefore stop on a guaranteed
no-row verdict before building a room's other-mod bodies or measuring their gaps.
This avoids an entire room geometry read when every eligible subject is already
within reach or outside the rule's form in its own view.

Both winning and own-view distances are still measured. A known winning distance
does not erase an unknown own-view distance, especially for triggers. All emitted
rows, including unjudged rows, retain their full clearance and explanatory
geometry; this optimization skips only work for objects the rule never emits.
The population, authoring cuts, physical predicates and thresholds are unchanged.

Clearance reads also ask enable-state questions. A separate resolver verifies a
room's references before allowing work to be skipped. If any chain is unresolved,
the room retains the original clearance path and query order, including cycle
fallback. This inspection never changes the live resolver's memo or coverage.

`WB_STRAND_CLEARANCE=0` selects the previous full-clearance scanner for comparison.
The `.reach.json` instrument adds `work` counters for clearance questions, room
populations and no-row shortcuts. Coverage counts and no-row reasons are unchanged.
It also counts rooms that retain the full path because enable chains are uncertain.

The actual plugin-reader fixture compares every row and its geometry, every
no-row reason and coverage entry under both paths. A separate within-reach room
contains an unread other-mod model that cannot affect the result: the old scanner
requests it twice and builds one blocker population; the demand path makes zero
model requests and builds none. Unknown own-view and trigger controls prevent
moving a winning-distance shortcut ahead of refusal handling. Full production
timings remain part of the combined benchmark.

# First acceptable nudge and Try again

Nudge now tries four lateral separations suggested by the two objects' bounds,
ordered by distance, followed by its existing radial candidates. These bounds
only propose a move. Every candidate is settled by the existing drop owner,
checked against the full 107-unit displacement cap and prior choices, then
judged against the complete neighbourhood by the existing exact quick rule.
The first passing candidate stops the search. A batch applies each earlier
choice before judging the next object and retains its final combined proof.

The chosen place can differ from the nearest-search result. The app promises
an acceptable proposal, not the shortest possible move. It still stages that
proposal as unproven and requires the existing proof before commit.
`WB_NUDGE_SEARCH=nearest` selects the nearest passing candidate instead of stopping
at the first passing candidate. It is a search-order comparison switch, not a full
behavior rollback: bounds-based proposals, staged-neighbour geometry, exclusion of
previous choices, and keeping the current choice when a replacement fails remain
in effect. Reverting the complete feature requires reverting its implementation.

The **Try again** button and `nudge` operation `again` request another choice.
They stop and await this object's running proof first. The current staged
choice remains until a replacement passes; exhaustion, refusal or cancellation
keeps it. Success appends normal edit history, so Undo restores the previous
choice, while commit still sees one net edit for the object. A previous proof
cannot confirm a replacement merely because it has the same coordinates.

Choice history belongs to the object, the neighbourhood's load-order generation
and the other staged geometry. A changed context clears old evaluations, while
the current choice remains excluded when asking to replace it. Single-object
judging uses the same staged-neighbour seed owner as batch nudging. A changed
context during the search refuses staging. Quick checks carry each staged
neighbour's complete pose and disables; the proof writes that same combined
layout, including edits outside the nudge. A change to those surroundings while
the proof runs prevents accepting its result. Later geometry changes invalidate
accepted proofs too, except where the existing drop-rejected dependency check
explicitly proves a retained move unaffected. Manual, disabled, written and batch
edits retain their existing gates. Single/batch preflight is serialized across
awaits to prevent competing presses.

Validation: 105 nudge app checks per configuration and 105 Release checks with
the nearest selector. Six faults were caught: accepting without the judge,
omitting the whole-move cap, omitting exclusions, continuing after the first
accepted choice, reusing history from another generation, and replacing a
different staged edit. The real quick-judge control rejects a bounds separation
that clears its original peer but hits a third object. Exact source restoration
preceded the final checks.

Native app acceptance and complete production timing are separate gates; these
compact tests do not establish first-press latency or proof performance.

# Choosing a position with Nudge

Open an overlap in an editable scene, select one of its two placed objects
and click **Nudge**. The original stays in place while the workbench draws
translucent suggestions. **Settings → Nudge suggestions** controls how many
to show, from one to six. The default is three.

Hover over a suggestion to highlight it. The tooltip shows the result first,
then the distance and compass direction, then the controls. Height changes
are listed separately. The closest ghost under the pointer gets the click.

| Control | Effect |
|---|---|
| Left-click a ghost | Stage exactly that position as an ordinary manual move. Undo restores the original. Writing the edit is a separate action. |
| Right-click a ghost | Check that position in the background. Hover over the **?** in the result banner for details. No edit is staged. |
| Right-drag | Look around the scene. |
| Esc | Dismiss the choices and cancel an active suggestion check. |
| Stop nudge check | Stop the check and keep the choices. |

The workbench ranks nearby positions within 107 units using the drawn
object’s footprint, surfaces under its centre and nearby geometry at two
heights. It favors short moves with space around them and separates the
suggestions. The estimate can miss collisions, overhangs or uneven ground.
The ghosts can show through foreground geometry so that all choices are
visible even inside a clash. Inspect from another angle when needed.

Right-click uses the existing single-position dependency rules and trial
checks. A refusal can end the check before any trial. A trial may report
existing contacts, incomplete evidence or unavailable walking-route checks.
“A path stays blocked” means it was already blocked before the move.
“Blocks a walking path” means the trial adds a blockage nearby. While the check
runs, you can still accept or cancel. Right-click returns when the check ends.
The result is advisory. Left-click remains an explicit manual edit, even
after a warning, and carries no claim of validation. Selection, row or edit
changes discard the suggestions. The picker never writes a plugin to the
output folder.

## Check a move with other edits

Suppose you disable a crate and want a sack in its place. Leave the crate
disabled in **Edits**. Open the sack’s overlap, choose **Nudge** and
right-click a suggestion. SkyWright checks that position together with
your staged changes in one temporary patch. You can keep editing without
writing a patch to your output folder.

SkyWright checks the sack for new overlaps, looks for objects that lost
support and checks nearby walking paths around both objects. For example,
the sack might fit while a cup that rested on the crate would float.
**Check the other edits** means the proposed scene still has a problem.
Hover over **?** to see which objects are involved.

An old blockage is listed separately. A new blockage near several edits
can affect all of them. If SkyWright cannot finish a required check, the
move stays unconfirmed. Include **Overlapping objects**, **Floating or sunken
objects** and **Blocked NPC paths** in the scan. Left-click still accepts a position as a manual
edit. Undo takes back that move.

## Automatic search and Try another position

**Nudge options → Find and check a position automatically** retains the
automated search. The workbench tool’s existing nudge verb and the cell
and plugin operations keep their previous behaviour. A pending automatic
move keeps its existing recheck or retry controls.

Automatic search tries four lateral separations suggested by the two objects' bounds,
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

The **Try another position** menu item and `nudge` operation `again` request another choice.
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

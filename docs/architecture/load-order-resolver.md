# Load-order winner selection

This note adapts the partial-form contract from houseCARL `c5735ad8` to the owned SkyWright implementation. It does not import that revision's type index or mid-call tracking.

`SkyWright.Core.LoadOrderResolver` builds a structural index over the injected active plugin paths. A captured `IndexView` pins winner, touching list, containment, excluded-plugin facts and epoch to one build; bodies are fetched on demand through its overlay session. Readable plugin keys are merged only after the complete context walk succeeds.

The selected S48 rule chooses the latest full copy, not necessarily the last provider. `PartialForms.InEffect` is shared by the readable context walk, excluded-plugin header walk and off-order write-source checks. A copy acts as partial when it overrides another plugin's FormKey, carries flag `0x4000`, and is a CELL, WRLD or DIAL. A defining copy is full. A CELL contained by a worldspace is full unless this copy's Persistent flag (`0x400`) is set; a stray grid does not make an interior CELL exterior. A master-flagged plugin receives the same treatment. When every readable copy is partial, the newest remains the fallback winner.

The Persistent bit comes from this copy, while xEdit can consult the defining copy. This is the selected software rule, not a new claim about game behavior. `CellBoundaryIndex` and `WorldspaceLargeReferences` still apply different world-reading rules; the disagreement is recorded in `docs/upstream-register.md` and awaits the coordinator's in-game ruling.

Partial copies remain in membership, touching lists and override depth. Named reads still return them. `Displaced` stores the winner's position when partial copies follow it; sparse `PartialCopies` facts mark each readable provider position, including duplicate positions. `ConflictTree.WinnerAt`, winner-first streams and the patch-layer fold use these facts rather than assuming the final node wins. Duplicate copies in one malformed plugin do not gain independently addressable bodies.

S47 keeps excluded header facts separate from readable positions. An excluded full copy prevents writing an all-partial fallback; an excluded partial copy does not displace a readable full winner. Writes also check containing parents. When an excluded plugin's keys cannot be listed, successful writes explicitly name the missing protection instead of pretending the known-key guard covers it. Literal removal does not copy a winner and retains its existing undo behavior.

An explicit forward or field CopyFrom refuses an effective partial source and names the full winner to use. Off-order sources are classified from their actual contexts during their existing read walk. Implicit containing records are handled by `CarriedParents`, including preservation of prior deliberate parent edits; see `write-path.md`.

Evidence is in `PartialFormWinnerTests`, `ExcludedPluginTouchTests`, `CarriedParentWinnerTests` and `stage-2f/{S47,S48,CARRIED-PARENT}-RESULT.md` under the coordination run store. These tests use synthetic plugins and independent on-disk read-back.

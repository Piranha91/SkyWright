# Load-order winner selection

This note adapts the partial-form contract from houseCARL `c5735ad8` to the owned SkyWright implementation. It does not import that revision's type index or mid-call tracking.

`SkyWright.Core.LoadOrderResolver` builds a structural index over the injected active plugin paths. A captured `IndexView` pins winner, touching list, containment, excluded-plugin facts and epoch to one build; bodies are fetched on demand through its overlay session. Readable plugin keys are merged only after the complete context walk succeeds.

The selected S48 rule chooses the latest full copy, not necessarily the last provider. `PartialForms.InEffect` is shared by the readable context walk, excluded-plugin header walk and off-order write-source checks. A copy acts as partial when it overrides another plugin's FormKey, carries flag `0x4000`, and is a CELL, WRLD or DIAL. A defining copy is full. CELL containment, grid data and the Persistent flag do not change this rule. A master-flagged plugin receives the same treatment. When every readable copy is partial, the newest remains the fallback winner.

The [2026-11-30 game run](C:/hc-runs/2026-11-30-partial-form-ingame/RESULT.md) measured SkyrimSE 1.7.104.0: a flagged non-defining WRLD and an ordinary exterior, non-persistent CELL ignored changed water fields, in both an .esp and an .esm after the previous winner. Unflagged positive controls changed the water. This establishes that Persistent is not a condition for that exterior CELL. Applying the rule to persistent/interior cells, DIAL and other fields is an extension, not a measurement from this run. Defining flagged records, child-reference loading, Skyrim VR and other runtimes were not tested. `CellBoundaryIndex` and `WorldspaceLargeReferences` remain different until the coordinator's separate world-rule lane lands.

Partial copies remain in membership, touching lists and override depth. Named reads still return them. `Displaced` stores the winner's position when partial copies follow it; sparse `PartialCopies` facts mark each readable provider position, including duplicate positions. `ConflictTree.WinnerAt`, winner-first streams and the patch-layer fold use these facts rather than assuming the final node wins. Duplicate copies in one malformed plugin do not gain independently addressable bodies.

S47 keeps excluded header facts separate from readable positions. An excluded full copy prevents writing an all-partial fallback; an excluded partial copy does not displace a readable full winner. Writes also check containing parents. When an excluded plugin's keys cannot be listed, successful writes explicitly name the missing protection instead of pretending the known-key guard covers it. Literal removal does not copy a winner and retains its existing undo behavior.

An explicit forward or field CopyFrom refuses an effective partial source and names the full winner to use. Off-order sources are classified from their actual contexts during their existing read walk. Implicit containing records are handled by `CarriedParents`, including preservation of prior deliberate parent edits; see `write-path.md`.

Evidence is in `PartialFormWinnerTests`, `ExcludedPluginTouchTests`, `CarriedParentWinnerTests` and `stage-2f/{S47,S48,CARRIED-PARENT}-RESULT.md` under the coordination run store. These tests use synthetic plugins and independent on-disk read-back.

When a plugin's keys cannot be listed, the write warning is per captured order, not per target record: its unknown keys cannot prove whether this particular write is affected. The sentence names the plugins and suggests repairing or disabling them in MO2. Known affected records still refuse.

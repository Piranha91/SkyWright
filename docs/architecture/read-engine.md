# Record reads and partial providers

This note adapts houseCARL `c5735ad8`'s partial-provider tree contract to `SkyWright.Core` and `SkyWright.Patch`. The core read engine reads the body it is handed; `RecordReads` chooses the source using one captured resolver view. A default read uses that view's full winner, while a named read can deliberately inspect a partial copy. The selected rule and its limits are in `load-order-resolver.md`.

The patch layer's `TreeFold` walks each provider plugin once per chunk in descending load order. A partial provider above the actual winner is encountered first: its fields and child-bearing answers are materialized while that plugin is open, and its body is released with the plugin's share. Those answers wait until the winner supplies the row's comparison baseline. The fold does not retain every provider's live record tree.

The fold's node zero is the highest-priority provider. The core's provider positions are ascending, so `RecordPoles.TreeBatch` translates positions when reading indexed partial flags. Winner and reference are independent: a named partial reference is allowed and does not become the winner. JSON preserves the existing winner/reference/delta fields and adds `is_partial:true` only to effective partial nodes; full nodes omit the property.

`recordprobe`'s lost-edit check excludes partial copies from loser candidates, comparison providers and made-with candidates, counting the skipped copies in coverage. Mutagen's padded defaults are not treated as authored edits. `LostEditSelfTest` LE29 demonstrates the former false CELL finding and retains a full-copy control that must still produce a row. Public tree JSON is checked separately in `PartialFormWinnerTests`.

The water-field behavior of a flagged WRLD and ordinary exterior CELL was measured on SkyrimSE 1.7.104.0; the evidence and untested extensions are listed in `load-order-resolver.md`. The existing water/cell and large-reference rules remain unchanged until the coordinator's separate alignment lane lands. The ordinary placed-reference `WorldIndex.VersionWithout` lookup is scoped to placed records, for which the CELL/WRLD/DIAL partial rule does not apply.

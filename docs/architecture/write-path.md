# Owner ranks on the write path

A faction owner's COED second word is a signed rank. An NPC owner's second word is a Global FormID. Without a link cache Mutagen can expose either as `UntypedOwner`; treating a faction rank as a link can change -1 into a positive FormID and add a phantom master.

`OwnerRanks.Settle` visits mutable `ExtraData` through Mutagen's declared property types. It converts an untyped owner only when its predicate identifies the owner as a faction, preserving the signed rank. Typed owners, unknown owner keys and NPC Global links retain their existing meanings. The writer and dry-run master preview settle before enumerating references. Remap builders settle before moving keys; their serializer does not classify those keys again after they have moved.

Two predicates have different contracts:

- `FactionIn(IndexView)` asks whether the captured order's winning record is a FACT. SkyWright has no type index, so it reads that record with a short-lived session and remembers the answer within the call. The session closes before serialization. Disk faults can escape the predicate and must be reported by its caller; memory failures are rethrown.
- `FactionsIn(mods)` captures FACT keys present in the supplied mod objects, including injected factions and the patch's own definitions. It does not select a load-order winner. The explicit-master rewrite supplies its complete open context. The single-source `WritePatch` overload supplies its source and patch and now settles owners too.

This correction does not make every getter walk typed. `TryScanMergeDonor` and `MergeInjection.UnremappableLink`, external-referencer scans, and `ClosureCopy.FindBoundLeak` can still see the rank word when walking an untyped getter. The public merge preflight can falsely refuse a donor with a cross-plugin negative faction rank. In-place compaction can also lose the original faction classification after replacing its source file. These unused public methods are scheduled for removal after 2f under the owner's 2026-11-30 ruling; their faults are not claimed fixed. `ClosureCopy.BuildAndWrite` has no SkyWright caller, so the upstream getter-copy `Settled` helper remains unimported.

`OwnerRankWriteTests` reads TES4 master names and raw COED words independently of the fix, then checks typed owners through a separate link cache. It covers negative and positive ranks, NPC Global links, injected factions, the reached writes, dry-run behavior and memory failures. Low-level remap tests do not establish that every public compact/merge path succeeds. These synthetic files establish written bytes, not an in-game outcome.

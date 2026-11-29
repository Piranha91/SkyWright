# Record check costs

Completed `recordprobe` checks write `OUT.json.costs.json` beside their existing
emit. The receipt names the check and configuration fingerprint, elapsed time,
exclusive phase times and call counts. Nested work is subtracted from its parent:
delegated library calls, own-view setup and asset harvesting are not charged again
to classification. Unassigned time includes other setup, cleanup, logging and
instrumentation overhead. Writing the timing receipt itself is outside its total.

The phases distinguish configuration resolution, explicit service initialization,
each library tool in the combined or own-mod view, queried-plugin record
enumeration, asset-link lookup and harvesting, residual classification, and
serialization. Lazy library initialization is charged to the tool that triggers
it. Counters record asset-link requests, plugins opened, major records enumerated,
own views opened and own-view cache hits. No record values or tool arguments are
included in this timing receipt. `WB_RECORD_COSTS=0` disables collection and output
for a correctness comparison.

The existing filters and batching remain: contested-field checks select relevant
records and batch deltas; missing-asset checks deduplicate paths and ask own-mod
views only for files established missing in the combined view. Uncertain archive
coverage remains unjudgeable. Asset-link extraction still lazily enumerates each
queried winning plugin through the pinned library's record/asset schema.

Use production phase receipts to decide whether that enumeration warrants a
selective library projection or whether another acquisition stage dominates.
The compact fixture validates instrumentation and identical findings/coverage;
it is not a production cost estimate or a speedup claim. No shared mutable
service or full-load-order projection is introduced.

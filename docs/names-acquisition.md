# Names acquisition

Names enrichment asks the existing record reader once per source and question. The
reader opens and walks an off-order plugin on every call; transport batches of 100
keys therefore multiplied full plugin walks without narrowing the underlying work.
`NamesRecords` keeps source order, projections, limits, missing rows and the existing
field fold. Quest discovery batches unresolved questions by source, retaining the
first exact editor-ID definition and the last nonempty name override. The explicit
comparison selector `WB_NAMES_READ=legacy` restores the previous request schedule.

Only the reader's explicit `spilled.reason=over_inline_ceiling` response with a
nonempty spill path permits splitting a question into disjoint halves. Its partial
rows are discarded. A single-key spill, unknown spill shape, unexplained truncation,
short answer, active-order redirection or reader error refuses enrichment. Splits
retain the full transcript and require at most `2*n-1` calls. No houseCARL pin change
or duplicated record-reading rule is needed.

`runcontrol --names-self-test` exercises the real request/framing/refusal owner and
the bundle integration. Historical byte goldens explicitly select the old schedule;
new controls compare both schedules and exercise the production spill envelope.

The full retained EP enrichment comparison on 2026-11-29 reduced 801 reader calls to
40. All names, placements, owners, quests and missing/unknown entries matched: 5,115
object entries (420 unread) and 820 base entries (none unread). Only the two capture
hashes differ; their paths and actual file hashes were verified independently.
The first overstrict whole-document comparison is preserved. Retained-data
enrichment took 13.9 seconds versus 153.7 seconds in the preceding production run;
these timings were not collected as a controlled pair. The final full pipeline
benchmark is the production latency evidence.

Evidence: `C:/hc-runs/2026-11-29-codex-combined/names-real/`, `names-faults/` and
`names-faults-completion/`. Both configurations pass 91 focused/integration checks;
five deliberate faults are detected. The original fault-run reporting-label error
is retained, and exact source restoration is recorded.

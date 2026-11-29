# Reuse nudge query preparation

Each `NudgeScope` now shares a `PreparedMeshCache` across its home readings,
candidate positions, subjects and batch rechecks. `NudgeJudgeRule.At` passes
that cache into the existing `SurfaceQueryOutcome.QueryPlaced` owner. This
reuses preparation and completed validation for unchanged neighbour soups;
it does not cache candidate verdicts or change candidate selection.

Pair-frame recentering, model zero-area handling, invalid geometry, query
limits, unknown outcomes and staged neighbour poses retain their existing
owners. The scope still owns its model and placed soups. The preparation LRU
targets 64 MiB of estimated data, retaining one oversize entry if necessary;
concurrent queries can also hold entries after eviction. This is not a hard
process-memory limit. Zero-area and eviction metadata use weak keys so those
tables do not retain every abandoned candidate soup.

The default is enabled. `WB_NUDGE_PREPARED=0` selects the previous uncached
path for comparison or rollback. Scope serialization is unchanged.

Validation: 25 engine checks (two optional lab checks skipped), 118 overlap
checks and 90 app nudge checks per configuration. Three faults were caught:
retaining evicted soups, reporting no zero-area triangles, and bypassing
preparation reuse. Exact source restoration was followed by Debug/Release
checks.

The retained Markarth scope compared eight subjects, each at 64 positions,
then repeated those positions through the word API. All home, neighbour,
place and word fields matched. Aggregate judging time was 13.569 seconds
uncached and 1.048 seconds cached, with 43,687 hits, 1,141 misses and 631
evictions. Peak charged data was 68,244,932 bytes. The whole test job peaked
at 474.7 MiB; this does not isolate either mode's memory. These are compact
judging measurements, not cold press, proof or production benchmark times.

Evidence: `C:/hc-runs/2026-11-29-codex-combined/nudge-prepared-real/`,
`nudge-prepared-faults/` and `nudge-prepared-restored/` in the same parent.

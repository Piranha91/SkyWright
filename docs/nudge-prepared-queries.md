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

## Validating a single Nudge

For an open overlap, the workbench still checks the selected pair, existing
edits, required inputs and the drawn position against the load order before
search. The quick judge stages a preview. The move remains unproven and
cannot be written while its checks are pending.

The background check reads the object's own record and base, incoming
references and marker model. It applies the same `nudge-refusals.json`
rules before creating a trial patch. If a dependency blocks the move or
the read fails, the preview stays visible with the reason. Choose Nudge to
recheck that position or discard the edit. A geometry rejection still tries
a different position on the next press. Stopping a check releases the
preview for a later recheck. A shared index read already underway may finish
in the background.

A restored preview and a replacement go through the same validation. Only
after the dependency check passes do the overlap, support and walking route
probes run. The existing rules for applying their results still require
the same staged edit, nearby changes and load order. Cell and plugin
batches continue to screen movers before search.

## Timing a single Nudge in the app

Set `WB_NUDGE_TIMING=1` for two independent clocks. Leave it unset for
normal use. Both traces report successive intervals in milliseconds.
Within one line they sum to `total`, allowing for rounding.

- `NUDGE TIMING` measures the press through return from the search lane.
  `scopeWait` is the remaining neighbourhood wait. `prepareQueue`, `prepare`
  and `prepareResume` separate dispatch, quick-judge preparation and the
  return to the UI. `lane` covers search, staging and dispatch of the proof
  on success. The usual search timer stops at staging.
- `NUDGE DEPENDENCIES` measures the reads in the proof worker. `ownFacts`
  covers the reference, base and large-reference checks, `references`
  covers finding records that name the object, and `markerModel` covers the
  marker mesh check. A recheck of a staged pose only runs this second clock.
  A stopped or failed read may produce no completed timing line.

A background read can overlap other work. Do not add the two clocks or
the full neighbourhood read to estimate the time until a preview. An
awaited call includes time spent waiting for shared work. Neither trace
measures proof completion or screen paint.

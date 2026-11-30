# Sharing route fields between states

`stateprobe` shares a cell's actor band and physical floor when named states have
the same resolved enable population over every reference used by those owners.
It still evaluates every state's arriving/departing questions, keeps their labels,
and calls the existing route predicates separately. It does not reuse findings.

The existing baseline shortcut runs first. For a changed field, `StateFieldKey`
canonicalizes the cell's own and floor-neighbourhood reference keys and enabled
values. A key is used only within that cell and the current immutable run: its
placements, geometry, terrain, actor/race facts and fallback policy are already
fixed. Another cell or process cannot consume this field. Key construction is
memoized per requested cell/state, and fields remain lazy.

Signature resolution uses a separate population and baseline memo. A missing
parent, cycle, or unresolved baseline of a flipped switch prevents sharing;
the original per-state fallback and query order remain. Checking the flip's
baseline matters because the state wrapper makes that switch parentless.

`WB_STATE_FIELD_REUSE=0` retains the previous baseline-or-state implementation
for comparisons. This is a field construction selector, not a measurement policy
or finding threshold. Field counts, candidate construction tallies and grouped
floor diagnostics can change; named state questions, findings, unknown coverage
and physical readings must not. Floor reads retain the existing concurrent owner.

`proofprobe --only state-field` covers neighbour floors, own actors, remote flips,
order/duplicate independence, missing parents and cycles. The real CLI fixture
`tests/test_state_field_reuse.py` uses physical NIFs/navmeshes and three named
states, comparing every emitted conflict/coverage entry and all non-timing JSON
facts with reuse disabled, enabled, and two worker threads. It requires five
field constructions to become three, with RW's three copies becoming one and
all three question labels retained. Production impact remains to be measured.

# Geometry reuse during repair proofs

Single trials, batch trials and post-write rechecks share completed overlap pair
answers within the open scene. The unpatched arm can use earlier trials' answers;
the patched arm can also use its unpatched arm's answers. Each arm still reads the
current load order and assets, discovers its full current population of candidate
pairs, and recomputes provenance, classifications and baseline predicates.

`SurfaceQuery` owns reuse: its key covers both world meshes, model meshes and
placements, tolerance, triangle-pair limit and code identity. The file header also
binds the pair time limit. A changed model or pose is a different question. Identical
geometry can be shared across different patch population identities without
claiming that their finding lists or negative query domains are interchangeable.
Timed-out, cancelled and failed queries are never retained.

`RecheckPairReuse` adds the app boundary: only the installed local overlap probe
gets these optional arguments. Historical builds selected from a bundle retain
their commands. Every offered file came from a successful arm under the same
complete package digest, and its SHA-256 is checked before use, after the child
exits and at proof completion. A file changed during the proof refuses the proof.
Failed, aborted or rebuilt runs cannot publish a new receipt. At most six files
and 128 MiB of compressed artifacts are offered; the geometry owner retains at
most 100,000 answers. Exceeding capacity produces cache misses. Old proof files
are preserved when their session receipts are forgotten.

For fidelity/performance comparisons, `WB_RECHECK_PAIR_REUSE=0` disables the
optional arguments. Compare each arm's rows, predicates, attribution and unknowns;
record pair-cache hits/misses from the probe log separately from total user wait.
Proof coverage continues to count both arms as measured and zero baseline emits
as reused. This is geometry reuse, not a complete implementation of local repair
domain certification or contact/route baseline reuse.

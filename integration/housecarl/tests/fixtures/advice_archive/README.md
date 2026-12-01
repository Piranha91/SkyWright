# Full provider archive for adviceprobe

34228.raw.json is the complete retained houseCARL Nexus catalogue archive of
Cities of the North - Morthal Patch Collection, read on 2026-10-16. No request
was made for this fixture; provenance.json records the read-only local source.
SHA256: 99fe7bec59f929578ce0a7dbb6ae1b586c2162cbb869e38b065b9f28c4fa20a0.

The archive is never rewritten. The test passes it through the real adviceprobe,
requires the full description, and finds the generic patch-after-masters statement
beyond the tool rendering limit of 6000 characters in the report. The earlier
inline three-patch list also survives in the description; the extractor's existing
interpretation rules are unchanged. Wrong IDs, stale origin/snapshot identity,
missing full fields and source dates are rejected using altered scratch copies.
Neither an explicit archive nor a catalogue-origin read writes the source store.

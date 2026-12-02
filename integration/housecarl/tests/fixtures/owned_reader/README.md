# Pinned reader replies

Captured once on 2026-11-30 from houseCARL pin `0ddd0592`, built by main
`6211c84879fb787b72e4f088347436ff5d5fbd0a`, before removing its module build.
`provenance.json` holds the command, private folders, input hashes, loaded package
hashes and rulebook hash. The retained recorder is `capture-pin-reader.py.txt`;
its scratch evidence stays outside the checkout. The recordings name the capture's
folder `<pin-reader-world>`, a placeholder for the private folder they were made in.
It uses the real `evalrecords.Session`, not a substitute transport.

`reader_fixture.py` makes a synthetic 400-record plugin and loose asset copies,
including an overwrite winner. It copies no game data. The six requests cover
all three reads, a 90,984-byte reply, an automatic spill and an explicit file.
The capture checked unchanged plugin, metadata, profile and overwrite bytes,
and normal exit on EOF. No live service or user store was used.

The pin ignores `HouseCarl__OverwriteDir` in its explicit-path startup (its
Program.cs calls WithExplicitPaths without that argument), so its asset answer
names ReaderMod. Parity runs omit that input; a separate owned-reader regression
requires the explicit overwrite copy to win by its content hash. This is a named
behavior difference, not an identity normalization.

`*.raw.txt` and `transcript/` preserve original tool bodies and complete wire
messages. The corresponding `*.txt` files replace only the fixture's root,
epoch, render timing, generated spill filename and artifact creation time, as
well as the two path-dependent response-length counts in an overrun sentence
(BinderContractTests.Canon rule 7), as listed in `stable_body`. Every other byte, including formatting and order,
is compared. This does not claim literal equality of volatile clock values.
Asset-status has none of these volatile fields and is compared literally too.

The owned reader truthfully identifies itself as `SkyWright record reader` with
the loaded owned-assembly identity. Unlike the pin, it advertises no logging or
dynamic tool-list capability, emits no startup notifications and only accepts
the three read calls. These envelope changes do not alter the tool bodies.

The original automatic-spill and explicit-file JSONL artifacts are now retained as `spill.jsonl` and `to-file.jsonl`,
with hashes in provenance. They come from the original private capture, not a new server run. The parity check compares
every normalized header and row byte, in addition to the reply body and row count. The capture helper's checkout path
is parameterized after capture, and the two provenance commands redact only that location; private originals remain
in `stage-4/fixture-provenance-originals`.

The stdio reader's version label now says SkyWright stdio record reader while retaining the shared content identity.
Caller argument mistakes receive a caller remedy; the in-process app binder keeps its prior wording. Pin extra-argument
handling was not captured, so no parity claim is made for that error envelope. `stable_body` is a deliberate JSON subset
of BinderContractTests.Canon; keeping the normalization classes aligned remains a documented maintenance limitation.

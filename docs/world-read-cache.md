# Prepared world data

`WorldRead` keys prepared files by plugin content, the binary format (`Schema`),
and the reader compatibility identity (`ReaderVersion`). `EngineVersion` remains
an API alias for that reader identity. It no longer means the whole Engine module
ID: unrelated engine changes and Debug/Release builds can reuse the same facts.

`WorldReadSourceIdentity` hashes the reader/writer sources embedded by the Engine
project, plus the shipped Mutagen parser libraries and their non-framework
dependency closure. Checkout paths, timestamps, module IDs, and source line
endings do not affect it. The existing header stores the first 128 bits of the
SHA-256 identity. A missing source manifest or dependency file refuses the read.

The source inputs are `WorldRead*.cs`, `WorldGrid`, `PlacementExtract`, `LoadDoors`, `LandHeight`,
`BaseModel`, `EnableState`, and houseCARL's pinned `PluginTextEncoding`. When
preparation starts calling another source helper, add it to the project's resource
list. Changes to those files invalidate old prepared values automatically.
Conditional compilation in this source set is refused: variants must acquire
separate identities before sharing prepared data. Bump `Schema` when changing
the stored layout; a source identity change does not replace format versioning.

The change does not delete old caches or replace plugin/asset byte verification,
atomic publication, corrupt-section rebuilding, or bounded preparation waits.
Executables and render evidence retain their full build/package identities.

Schema 7 preserves the directed teleport facts added to placed references: far
door, arrival position, rotation and No Alarm. A missing teleport differs from
a teleport naming no door. Winning removal does not inherit an earlier link.
Schema 5 and 6 headers are refused and rebuilt, preserving the format boundary.

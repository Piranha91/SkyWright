# Prepared world data

`WorldRead` keys prepared files by plugin content, the binary format (`Schema`),
and the reader compatibility identity (`ReaderVersion`). `EngineVersion` remains
an API alias for that reader identity. It no longer means the whole Engine module
ID: unrelated engine changes and Debug/Release builds can reuse the same facts.

To share prepared files across launchers, set `SKYWRIGHT_WORLD_READ_CACHE` to
the same absolute, writable folder in each launcher's environment before
starting SkyWright. Choose a folder outside AppData if a packaged launcher
redirects local application data. The setting overrides the workbench's
Work Folder default. An explicit `--world-read-cache DIR` still takes
precedence, so tests can use a temporary cache. Changing folders leaves
previously prepared files in place.

`WorldReadSourceIdentity` hashes the reader/writer sources embedded by the Engine
project, plus the shipped Mutagen parser libraries and their non-framework
dependency closure. Checkout paths, timestamps, module IDs, and source line
endings do not affect it. The existing header stores the first 128 bits of the
SHA-256 identity. A missing source manifest or dependency file refuses the read.

The source inputs are `WorldRead*.cs`, `WorldGrid`, `PlacementExtract`, `LoadDoors`, `LandHeight`,
`BaseModel`, `EnableState`, `BaseObjectSwaps`, and houseCARL's pinned
`PluginTextEncoding` and `RecordNaming`. The BOS cell projection and placed-record
type naming both shape stored facts, so their sources participate even though
they live outside the reader files. The actual writer/extractor call closure was
reviewed: other non-framework helpers are in these sources or the hashed parser
dependencies (including Noggog); `Vec3` is defined in `PlacementExtract`. When
preparation starts calling another source helper, add it to the project's resource
list. Changes to those files invalidate old prepared values automatically.
Conditional compilation in this source set is refused: variants must acquire
separate identities before sharing prepared data. Bump `Schema` when changing
the stored layout; a source identity change does not replace format versioning.

Missing, unloadable, unreadable or invalid parser files are reported as a
`WorldReadException` with a rebuild instruction before cache access, preserving
the underlying exception for diagnostics. Missing required embedded sources also
refuse; they cannot silently produce a smaller compatibility key.

On Windows, the first read of a nonempty plugin list registers a process-lifetime
lease on the generation. If another process holds the maintenance lock for more
than 250 ms, this reader skips cleanup and still registers its lease. The
cleaner checks for those late leases before deleting each file.
The first holder trims the current generation toward
1 GiB, oldest first, protecting files this read needs. Other generations become
eligible after a day of inactivity. Maintenance skips leased generations,
files written in the last day, open files, reparse points and files whose
name, header, length or directory cannot be matched to the writer. The size
target is soft. Older binaries lack leases, so the age and open-file checks
are the protection for those builds. A removed file can be rebuilt from its plugin.
Plugin and asset verification, atomic publication and corrupt-section rebuilding
still apply. Executables and render evidence retain their full build/package identities.

Schema 7 preserves the directed teleport facts added to placed references: far
door, arrival position, rotation and No Alarm. A missing teleport differs from
a teleport naming no door. Winning removal does not inherit an earlier link.
Schema 5 and 6 headers are refused and rebuilt, preserving the format boundary.

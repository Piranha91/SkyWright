# Door reach in scans

The Start page asks for door reach in the child environment. Runcontrol adds
`--door-reach` only to population-scoped overlapprobe jobs, including the argument in
the job key. Other probes receive their usual arguments. A new scan still needs Overlapping
objects enabled. The cache switch never selects a check or a sampling method.

The overlap probe collects enabled door references in the population that lack usable
strict surfaces because of an unsupported pose or partial geometry. It uses the normal
candidate filters and state gates. It calls MeshReach on the placed model with the
standard target of 0.5 units and budget of 4,096. Only a certified finite box contributes
a broad-phase candidate. This does not require the optional physics or particle rules.

The DoorReach block retains the number of doors checked, bounded and near a strict
shape. Nearby counts are diagnostics. Older files recorded only some neighbouring
pairs, so they cannot support a new crossing. A new file stores every witnessed pair.
The status line shows cache counters for the opened setup and its verified baseline
separately. A busy writer skips a save. An unavailable directory counts as an error.

For each bounded door, the probe checks all strict neighbours in the same space. The
pose check covers containers, furniture, trees and flora from independent plugins.
It excludes official masters, same-plugin and declared master pairs, the swapper's
synthetic placements and architectural statics such as door surrounds. For each clip
it asks the placed surface predicate about the start and four equally spaced later
poses. A lead needs separation at the start and a surface crossing at a later pose.
One witness suffices for that pair. A refused pose supplies no positive evidence.
Each result concerns those samples only. A door can pass between them.

The desktop requires an accepted comparison, compatible motion reports, distinct
known mod folders and a reference added by its responsible selected plugin that was
absent from the baseline order. It subtracts baseline pairs by both reference keys.
For example, a selected mod may move a base-game door through another mod's barrel.
The crossing is visible in the samples, but the selected mod added neither object.
The status counts such pairs once, separately from inspection prompts, even when
both kinds occur together. Missing folder information also leaves attribution open.
An older baseline with only nearby boxes leaves the comparison unassessed.
The inspection text is supplementary. No box enters strict geometry or a repair proof.
Unbounded doors, pairs of moving objects, other prop types and unmeasured poses
remain outside this evidence. No conclusion about game playback or passage follows.

This scope favors an inspection question about entrances over running swept geometry
for every unmeasurable object. Some animated machines take minutes for a first region.
Ordinary contactprobe emits check displaced supports. Their numeric reach argument is
a distance and those jobs have no surface-review input pairs. Swept contact review
remains an explicit probe operation with its existing search and cache eligibility.

The overlap emit, geometry manifest and swept contact surface review report motion
cache counters. Hits, misses, writes and errors describe the measuring process at
the time it produced the file. A rejected or damaged entry can be a miss. An unavailable
folder leaves the calculation running. A repeated answer can still require asset reads
to validate dependencies. Cache keys, policy and eviction come from MotionDiskCache.
Set SKYWRIGHT_MOTION_CACHE_DIR to isolate the folder. Test suites that launch swept
contact reviews default to no reuse and accept SKYWRIGHT_TEST_MOTION_CACHE for a
private test directory.

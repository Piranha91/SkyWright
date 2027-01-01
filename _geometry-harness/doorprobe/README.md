# doorprobe

The `geometry.load-door` check. It compares records of load doors between two
mods and asks two questions about each door:

- **Return link** (`DOOR-PAIR`). The far door led back with the records the
  door's own mod was made with, and now leads elsewhere, leads nowhere or was
  removed.
- **Arrival point** (`DOOR-ARRIVAL-POINT`). One mod set the point where you
  arrive for where the far door stood, and another mod stands the far door more
  than 64 units from there, measured in 3D. Which of the two loads later does
  not matter. The 64 units only leave out small nudges.

Rule `load-door/3-links-and-arrivals` (`src/SkyWright.Engine/LoadDoorRule.cs`)
owns both decisions and finds who set each value. A plugin that only carries a
value on is not blamed for it: the row names the mod that made the change and
shows the plugin that loads last beside it.

Left out: one-way doors as their mod made them, the game's own files and the
unofficial patch among themselves, a plugin that has the other one among its
masters, and doors switched off for good. A record that is missing or cannot be
read is counted as not judged.

Both are differences between records. Where the game finally stands the player
is not measured, and recorded arrivals did not follow the distance to walkable
ground, so the check does not guess from it.

With `--base FILE`, each earlier row is asked again under the current order. It
is gone only when the far door leads back again, or the arrival point is again
within 64 units of its earlier distance from the far door. A door that is now
missing, unread or leads elsewhere stays unmeasured.

The scan uses prepared world files. Selected source cells pick the doors, and
the far doors and enable parents follow wherever they stand. `--world-read off`
walks the whole load order instead, for comparison. `OUT.json.doors.json` lists
every door's facts. `--self-test` runs the known answers.

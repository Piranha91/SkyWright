# Navmesh repair input acquisition

The repair planner keeps a complete directory of winning incoming links. It
reverses that directory once, then reads the navmeshes needed by the existing
member-growth and border-matching rules. Incoming links have no grid-distance
cutoff, and links naming an absent target remain in the directory. Multiple links
from one source require one payload; source order remains stable.

`PlacementExtract.ReadNavmesh` walks the same structural cell directory as the
full placement reader, including interior, persistent and exterior cells. It
decodes only the requested NAVM. It does not read unrelated placed references,
LAND or other navmesh payloads. Duplicate and undecodable occurrences retain the
full reader's first-decodable-occurrence behavior; deletion is retained as a fact.
The repair lookup then rejects a deleted result, as before.

Within one plan, winning payloads and absent answers are memoized. Selected source
versions already have their own memo. The existing planner still grows the carried
set to a fixed point, checks incoming and outgoing borders, handles NAVI changes,
and rechecks the write through its current owners. This changes acquisition cost;
it adds no claim that navigation across the whole load order is sound.

Controls compare selected and full decoding with independent expected positions,
edge/door tables, duplicates, missing data and deletions. App tests exercise preview,
write, read-back, recheck and undo, including a fixed patch hash. The `set-inbound`
fixture has a neighbour that points into the carried set without an outgoing path
back to that neighbour; omitting incoming-link discovery must make its preview
test fail. Runtime performance remains part of the combined benchmark.

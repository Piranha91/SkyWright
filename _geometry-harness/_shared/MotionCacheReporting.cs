using SkyWright.Engine;

namespace HarnessShared;

internal static class MotionCacheReporting
{
    internal static MotionCacheReport Snapshot(MotionDiskCache? disk) => disk is null
        ? new(false, 0, 0, 0, 0)
        : new(true, disk.Hits, disk.Misses, disk.Writes, disk.Errors, disk.BusyWrites);
}

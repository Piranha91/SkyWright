using HarnessShared;

namespace ViewProbe;

/// <summary>The way the window's whole-scene builds take, decided from free memory before each build (Piranha's rule, as
/// MemoryRoute.cs applies it to contactprobe: fast when the memory is there; when other programs hold it, warn, name them
/// and take the lean way; lean when the machine or a limit does not have it; never a bare failure).
///
/// <para>The fast way reads a scene's distinct meshes on half the cores ahead of the build and keeps the session's resolver
/// and mesh reads for its next scene (TexturedScene.ReadAhead, SceneSessionReuse), and keeps the archived files it read in
/// memory, up to TexturedScene.ArchiveStoreBudgetBytes. The lean way is the one-thread build: the read-ahead on one
/// thread, a new resolver, nothing kept between scenes, and archived files extracted to disk. What the fast way costs
/// beyond it is <see cref="FastExtraBytes"/>, measured.</para>
///
/// <para>Uses the readings MemoryRoute.cs takes (MemoryReadingsReader, which honours its test stand-in
/// <see cref="MemoryReadingsReader.TestVariable"/>) and its list of the programs to close; the need is this build's own,
/// not contactprobe's.</para></summary>
internal static class SceneMemoryRoute
{
    /// <summary>What the fast way needs beyond the lean way: the largest measured rise of the app's peak commit, 4.2 GB.
    /// The fast way now also keeps archived files in memory (TexturedScene.ArchiveStoreBudgetBytes, 1536 MiB) where the
    /// lean way extracts them, so this is measured on that build (scene-build-profile round 3, logs/budget-table.txt):
    /// seven-scene sessions on the fast way peaked at 8,386 and 8,779 MiB commit (runs r1-s-c1536, r2-s-c1536) and the
    /// lean way at 4,812 to 5,343 MiB (round 2's lean-s1 and mlean-s1, round 3's r3-s-lean); the largest rise is 8,779 -
    /// 4,812 = 3,967 MiB, 4.16 GB, rounded up. Round 1's 1.2 GB was measured on the extracting build before part 2.</summary>
    internal const long FastExtraBytes = 4_200_000_000L;

    /// <summary>The fast way's need with MemoryRoute's margin: memory that must be free for it.</summary>
    internal static long FastNeed => (long)Math.Ceiling(FastExtraBytes * (1 + MemoryRoute.Margin));

    internal sealed record Decision(MemoryCase Case, bool Lean, int Threads, string Line, string? Warning);

    static string Gb(long b) => $"{b / 1e9:0.0} GB";

    /// <summary>Pure: the way for these readings. <paramref name="fastThreads"/> is the fast way's read-ahead threads
    /// (half the cores), <paramref name="from"/> where the readings came from.</summary>
    internal static Decision Decide(MemoryReadings r, IReadOnlyList<ProcessUse> others, int fastThreads, string from)
    {
        long need = FastNeed;
        long ceiling = Math.Min(r.TotalPhysical, r.ProcessLimit ?? long.MaxValue);
        long free = r.AvailablePhysical ?? r.TotalPhysical;
        string readings = $"free {Gb(free)}, the fast way needs {Gb(need)} more (readings: {from})";
        if (ceiling - r.OwnPrivate < need)
        {
            string limit = r.ProcessLimit is { } l && l < r.TotalPhysical ? $"this process may use {Gb(l)} ({r.LimitSource})" : $"this machine has {Gb(r.TotalPhysical)}";
            return new(MemoryCase.Absent, true, 1,
                $"scene memory: lean (memory absent) - {limit} and the app holds {Gb(r.OwnPrivate)}; one thread, nothing kept between scenes; {readings}", null);
        }
        if (free < need)
        {
            string progs = MemoryRoute.Programs(others, need - free);
            string warning = $"Memory is short: other programs hold the memory the fast scene build needs ({Gb(free)} free, {Gb(need)} needed)"
                           + (progs.Length > 0 ? $"; closing {progs} frees it" : "")
                           + ". Scenes are built the slower, lean way until it is free.";
            return new(MemoryCase.Contended, true, 1,
                $"scene memory: lean (contended) - other programs hold the memory; one thread, nothing kept between scenes; {readings}", warning);
        }
        return new(MemoryCase.Free, false, Math.Max(1, fastThreads),
            $"scene memory: fast (memory free) - {fastThreads} read-ahead thread(s), the session keeps its reads; {readings}", null);
    }

    /// <summary>The way for this machine now (or the test stand-in's readings). Read before every non-live build, a
    /// probe's shots included, so the way follows the memory as it changes. Only a contended reading lists the other
    /// programs (to name the ones holding the memory): that list cost a median 108 ms of the 137 ms a full read took per
    /// build (round-3 measure, 40 calls, logs/memroute-cost.txt); the readings alone take microseconds.</summary>
    internal static Decision Read()
    {
        long own = MemoryReadingsReader.OwnPrivate();
        int threads = Math.Max(1, Environment.ProcessorCount / 2);
        var (readings, none, from) = MemoryReadingsReader.Read(own, withOthers: false);
        var decision = Decide(readings, none, threads, from);
        if (decision.Case != MemoryCase.Contended) return decision;
        var (again, others, fromAgain) = MemoryReadingsReader.Read(own);
        return Decide(again, others, threads, fromAgain);
    }

    /// <summary>The last whole-scene build's decision, for the window's status; null before any.</summary>
    internal static Decision? Last { get; set; }
}

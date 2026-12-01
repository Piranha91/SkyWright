using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using SkyRender;

namespace ViewProbe;

/// <summary>
/// Where the scene-build stage's time goes: a permanent, always-on breakdown of the stage
/// <see cref="RenderStages.SceneBuild"/> ("resolving and building every reference's meshes and textures"), written as
/// one console line and one run-log note when a build ends. Totals and counts only, never a per-reference log.
///
/// <para>The cost is two <see cref="Stopwatch.GetTimestamp"/> reads and three interlocked adds per timed call: per
/// distinct mesh, per texture request, per placed shape and per archive read, against milliseconds of work each.</para>
///
/// <para>Parts nest where the libraries nest them, and the line says so: an archive locate and an extraction happen
/// inside a mesh or texture resolve (SkyRender's resolver calls SkyWright's archive provider), so they are "of which"
/// the resolve and texture times, not added to them. Phases are wall-clock spans of the stage, back to back.</para>
///
/// <para>Attribution, so the numbers are read for what they are: the totals are one set for the whole process, not one
/// per build. A timed call from any thread while a build's stage is open counts towards that build: on the World tab's
/// live path the background prefetch workers' archive reads and resolves made during a slice are in that slice's line.
/// <see cref="Begin"/> clears the totals while such a worker may be adding to them (a call then lands in the old build or
/// the new one, never torn). <see cref="EndedAt"/> is the last build's end, whichever build that was. Numbers only: no
/// decision reads them.</para>
/// </summary>
internal static class SceneBuildProfile
{
    internal enum Part
    {
        /// <summary>Resolving a mesh path to a file (loose, or located in an archive and extracted).</summary>
        MeshResolve,
        /// <summary>Reading a mesh's bytes for its identity and stored bounds (hash and NIF geometry measure).</summary>
        BoundsRead,
        /// <summary>SkyRender's NIF parse and shape build (BuildFromFile), with the root strip.</summary>
        MeshBuild,
        /// <summary>Reading a mesh's bytes again to hash what the renderer read.</summary>
        MeshIdentity,
        /// <summary>Placing one shape: the per-vertex transform into the world and the vertex interleave.</summary>
        Place,
        /// <summary>Handing one placed shape's vertices and indices to the graphics card (GlMesh.Upload).</summary>
        MeshUpload,
        /// <summary>One texture request through SkyRender's texture manager: resolve (and extraction), read, parse,
        /// decode when it falls back, upload; a request it has already served is a cache hit.</summary>
        TextureLoad,
        /// <summary>One environment-map request (cube map or 2D fallback).</summary>
        EnvMapLoad,
        /// <summary>SkyWright's archive provider: which archive wins a path (inside a resolve).</summary>
        ArchiveLocate,
        /// <summary>SkyWright's archive provider: reading one entry's bytes out of an archive (inside a resolve).</summary>
        ArchiveRead,
        /// <summary>SkyWright's archive provider: writing that entry to the extraction folder (inside a resolve).</summary>
        ArchiveWrite,
        /// <summary>The build handing the window's thread back to the window (its progress strip, input).</summary>
        Window,
    }

    static readonly int N = Enum.GetValues<Part>().Length;
    static readonly long[] Ticks = new long[N], Calls = new long[N], Bytes = new long[N];
    static readonly ConcurrentDictionary<int, byte> Threads = new();
    static readonly List<(string Name, double Ms)> Phases = new();
    static long _begun, _phaseAt, _distinctMeshes, _refs, _shapes;
    static volatile bool _active;
    static string _what = "";

    /// <summary>The process clock at which the last build's breakdown was written; 0 before any. A host reads it to
    /// say how long its own set-up took after the build.</summary>
    internal static long EndedAt { get; private set; }

    internal static bool Active => _active;

    /// <summary>A build starts (the scene-build stage opens): every total starts again at zero.</summary>
    internal static void Begin(string what)
    {
        Array.Clear(Ticks); Array.Clear(Calls); Array.Clear(Bytes);
        Threads.Clear();
        lock (Phases) Phases.Clear();
        _distinctMeshes = _refs = _shapes = 0;
        _what = what;
        _begun = _phaseAt = Stopwatch.GetTimestamp();
        _active = true;
    }

    internal static long Start() => Stopwatch.GetTimestamp();

    /// <summary>One timed call of <paramref name="part"/>, begun at <paramref name="t0"/> (<see cref="Start"/>).</summary>
    internal static void Stop(Part part, long t0, long bytes = 0)
    {
        if (!_active) return;
        int i = (int)part;
        Interlocked.Add(ref Ticks[i], Stopwatch.GetTimestamp() - t0);
        Interlocked.Increment(ref Calls[i]);
        if (bytes > 0) Interlocked.Add(ref Bytes[i], bytes);
        Threads.TryAdd(Environment.CurrentManagedThreadId, 0);
    }

    /// <summary>The build's population: references walked, distinct meshes read, shapes drawn.</summary>
    internal static void Population(long refs, long distinctMeshes, long shapes)
    { _refs = refs; _distinctMeshes = distinctMeshes; _shapes = shapes; }

    /// <summary>A phase of the stage ends here: the wall time since the previous phase ended is its span.</summary>
    internal static void Phase(string name)
    {
        if (!_active) return;
        long now = Stopwatch.GetTimestamp();
        lock (Phases) Phases.Add((name, Ms(now - _phaseAt)));
        _phaseAt = now;
    }

    static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
    static string F(double ms) => ms >= 10000 ? (ms / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " s"
                                             : ms.ToString("0", CultureInfo.InvariantCulture) + " ms";
    static string MiB(long b) => (b / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MiB";
    static string P(Part p) => $"{F(Ms(Ticks[(int)p]))} / {Calls[(int)p]:N0}";

    /// <summary>The build ends: the breakdown as one line (also noted in the run log). <paramref name="textures"/> are
    /// the managers this build loaded through, <paramref name="bsa"/> the resolver's archive counters taken at the
    /// stage's start and now.</summary>
    internal static string End(IEnumerable<GlTextureManager?> textures, AssetCache cache, BsaAssetStats? bsaBefore, BsaAssetStats? bsaNow,
                               int uploadsBefore, double decodeMsBefore, long decodeCallsBefore)
    {
        if (!_active) return "";
        Phase("rest");
        _active = false;
        long now = Stopwatch.GetTimestamp();
        EndedAt = now;
        var d = textures.OfType<GlTextureManager>().Distinct().SelectMany(m => m.UploadDiagnostics).Skip(uploadsBefore).ToList();
        double readParse = d.Sum(x => x.ReadParseMs), fileRead = d.Sum(x => x.ReadMs ?? 0), parse = d.Sum(x => x.ParseMs ?? 0), upload = d.Sum(x => x.UploadMs);
        long texBytes = d.Sum(x => x.UploadedBytes);
        int fresh = d.Count(x => x.Route is "compressed-authored" or "decoded");
        double texMs = Ms(Ticks[(int)Part.TextureLoad]);
        string phases;
        lock (Phases) phases = string.Join(", ", Phases.Select(p => $"{p.Name} {F(p.Ms)}"));
        string bsa = bsaBefore is { } b0 && bsaNow is { } b1
            ? $"; archive files made available {b1.Materialized - b0.Materialized:N0} ({MiB(b1.MaterializedBytes - b0.MaterializedBytes)}) in {F(b1.MaterializeMs - b0.MaterializeMs)}"
              + (b1.InMemoryMode
                  // the resolver's store of archived files' bytes (bounded; an evicted file is read from its archive again)
                  ? $" (in memory, nothing written to disk; the store holds {MiB(b1.StoreResidentBytes)}, {b1.StoreHits - b0.StoreHits:N0} reads served from it, "
                    + $"{b1.ReReads - b0.ReReads:N0} read from the archive again after eviction ({MiB(b1.ReReadBytes - b0.ReReadBytes)}) in {F(b1.ReReadMs - b0.ReReadMs)})"
                  : $" (extracted to disk, {MiB(Bytes[(int)Part.ArchiveWrite])} written)")
            : "";
        string line = $"scene build breakdown ({_what}): {F(Ms(now - _begun))} in all; phases: {phases}; "
            + $"{_refs:N0} refs, {_distinctMeshes:N0} distinct meshes, {_shapes:N0} shapes; parts (time / calls, summed over the threads that worked): "
            + $"mesh resolve {P(Part.MeshResolve)}, bounds read {P(Part.BoundsRead)} ({MiB(Bytes[(int)Part.BoundsRead])}), "
            + $"mesh build {P(Part.MeshBuild)}, mesh identity {P(Part.MeshIdentity)} ({MiB(Bytes[(int)Part.MeshIdentity])}), "
            + $"place {P(Part.Place)}, mesh upload {P(Part.MeshUpload)} ({MiB(Bytes[(int)Part.MeshUpload])}); "
            + $"texture requests {P(Part.TextureLoad)}: {fresh:N0} read fresh, {Calls[(int)Part.TextureLoad] - d.Count:N0} served from the cache, "
            + $"of which file read {F(fileRead)}, parse {F(parse)} (read+parse {F(readParse)}), upload {F(upload)} ({MiB(texBytes)}), "
            + $"CPU decode {F(cache.TotalDecodeMs - decodeMsBefore)} / {cache.TotalDecodeCalls - decodeCallsBefore:N0}, "
            + $"resolve and the rest {F(Math.Max(0, texMs - readParse - upload - (cache.TotalDecodeMs - decodeMsBefore)))}; "
            + $"env maps {P(Part.EnvMapLoad)}; "
            + $"archive provider (inside the resolves): locate {P(Part.ArchiveLocate)}, entry read {P(Part.ArchiveRead)} ({MiB(Bytes[(int)Part.ArchiveRead])}), "
            + $"write {P(Part.ArchiveWrite)}{bsa}; "
            + $"window answered {P(Part.Window)}; threads that worked {Threads.Count}; "
            // the managed heap as the last collection left it, and what the process has committed: what a build holds on to
            + $"managed heap after the last collection {MiB(GC.GetGCMemoryInfo().HeapSizeBytes)}, promoted at it {MiB(GC.GetGCMemoryInfo().PromotedBytes)}, working set {MiB(Environment.WorkingSet)}";
        SkyWright.RunLog.RunLog.Current?.Note(line);
        return line;
    }
}

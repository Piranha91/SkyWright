using System.Diagnostics;
using SkyWright.Core;

namespace SkyWright.Engine;

/// <summary>A nudge neighbourhood's models prepared before the scope asks for them one by one (proposal 04 N2, 2026-11-29):
/// each winner's bytes read through one <see cref="ArchiveReadScope"/> (each archive's table walked once, not once per model as
/// <see cref="AssetResolver.TryReadArchiveEntry"/> walks it), then every distinct content measured once, on several threads,
/// into the caller's content cache (<see cref="NifRenderGeometryCache.MeasureAll"/>). On the lab's Markarth scene the 708
/// one-by-one archive reads took 3.5 to 3.9 s of a 6 s scope build.
///
/// It decides nothing: the caller still resolves each path and takes the same winner, and a later
/// <see cref="NifRenderGeometryCache.Measure"/> of the same bytes returns the very outcome measured here. A winner whose bytes
/// this could not read is not prepared (<see cref="BytesOf"/> is null), so the caller's own read runs for it and says what it
/// always said. Tests: NudgeModelPrefetchTests (NP-1 to NP-3).</summary>
public sealed class NudgeModelPrefetch
{
    readonly Dictionary<(AssetKind Kind, string? Archive, string Entry, string? Loose), byte[]> _bytes = new();

    static (AssetKind, string?, string, string?) Key(PlacementSource s)
        => (s.Kind, s.ArchivePath?.ToLowerInvariant(), AssetResolver.Normalize(s.EntryPath).ToLowerInvariant(), s.LooseFilePath?.ToLowerInvariant());

    /// <summary>Winners read.</summary>
    public int Files => _bytes.Count;
    /// <summary>Distinct contents measured here (contents already in the cache are not measured again).</summary>
    public int Measured { get; private set; }
    /// <summary>Winners whose bytes could not be read here; the caller reads each itself.</summary>
    public int Left { get; private set; }
    public int Archives { get; private set; }
    public double ReadSeconds { get; private set; }
    public double MeasureSeconds { get; private set; }

    /// <summary>The bytes read for <paramref name="s"/>, or null when this did not read them.</summary>
    public byte[]? BytesOf(PlacementSource s) => _bytes.TryGetValue(Key(s), out var b) ? b : null;

    /// <summary>Read every winner through <paramref name="archives"/> (the caller's scope for this pass), then measure the
    /// distinct contents into <paramref name="cache"/> on up to <paramref name="threads"/> threads.</summary>
    public static NudgeModelPrefetch Run(IEnumerable<PlacementSource> winners, ArchiveReadScope archives, NifRenderGeometryCache cache, int threads)
    {
        var p = new NudgeModelPrefetch();
        var clock = Stopwatch.StartNew();
        int tables = archives.TablesRead;
        foreach (var s in winners)
        {
            var k = Key(s);
            if (p._bytes.ContainsKey(k)) continue;
            var (bytes, _) = archives.ReadPlacementSource(s);
            if (bytes is null) { p.Left++; continue; }
            p._bytes[k] = bytes;
        }
        p.Archives = archives.TablesRead - tables;
        p.ReadSeconds = clock.Elapsed.TotalSeconds;
        clock.Restart();
        p.Measured = cache.MeasureAll(p._bytes.Values, includeTriangles: true, threads);
        p.MeasureSeconds = clock.Elapsed.TotalSeconds;
        return p;
    }

    public string Describe() => FormattableString.Invariant(
        $"nudge scope models prepared: {Files:N0} file(s) read, {Archives:N0} archive table(s) read once each, {ReadSeconds:0.00} s; {Measured:N0} distinct content(s) measured, {MeasureSeconds:0.00} s; {Left:N0} left to the one-by-one read");
}

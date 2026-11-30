using System.Diagnostics;
using System.Text;

using HousecarlCore;

namespace SkyWright.Engine;

public readonly record struct NudgeTransform(Vec3 Position, Vec3 Rotation, float Scale);

/// <summary>A nudge's neighbourhood as overlapprobe judges it (Gate F): every candidate the probe's own rules admit around one
/// or more objects (its population, its state gates, its strict render soups), and the objects near them with no shape it can
/// read. overlapprobe <c>--nudge-scope</c> writes it once per neighbourhood; the app reads it and judges a nudge's places in
/// its own process, on the very soups the probe judges (the app's drawn shapes are not those: GATE-F-DESIGN.md (a)). The file
/// format is this type's; nothing else reads or writes it.</summary>
public sealed class NudgeScope
{
    const string Magic = "SWNUDGESCOPE";
    public const int Version = 2;

    /// <summary>One placed candidate: its key, the responsible plugin (an index into <see cref="Plugins"/>), its base, its model
    /// (an index into <see cref="Models"/>), its winning pose, and the space it stands in (worldspace or interior cell).</summary>
    public sealed record Entry(string Key, int Plugin, string Base, int Model, Vec3 Pos, Vec3 Rot, float Scale, string Space, bool Interior);

    public IReadOnlyList<string> Plugins { get; }
    public IReadOnlyList<bool> BaseGame { get; }
    public IReadOnlyList<TriangleSoup> Models { get; }
    public IReadOnlyList<Entry> Entries { get; }
    /// <summary>Objects of an obstructing type near the subjects with no shape the probe can read (counted, not judged).</summary>
    public IReadOnlyList<(string Key, string Space, Vec3 Pos)> NoGeometry { get; }
    /// <summary>The objects whose neighbourhoods this scope holds.</summary>
    public IReadOnlyList<string> Seeds { get; }
    /// <summary>What the probe read: its load order in words, for a refusal when the app's differs.</summary>
    public string Order { get; }
    /// <summary>Every square (<see cref="NudgeQuick.Square"/>) whose objects this scope holds in full: the neighbourhoods of its
    /// placed seeds. An object whose own neighbourhood lies inside them can be judged on this scope (<see cref="Covers"/>).</summary>
    public IReadOnlyList<string> Squares { get; }
    readonly HashSet<string> _squares;

    readonly Dictionary<string, Entry> _byKey;
    readonly Dictionary<string, NudgeShape> _shapes = new(StringComparer.Ordinal);
    readonly object _sync = new();

    // Scope ownership shares unchanged neighbours across subjects and candidate
    // positions. The existing cache evicts by estimated bytes, retaining at most
    // one oversize entry. Pair-frame and invalid-geometry rules remain QueryPlaced's.
    internal PreparedMeshCache? Prepared { get; set; } = Environment.GetEnvironmentVariable("WB_NUDGE_PREPARED") != "0"
        ? new PreparedMeshCache(64L * 1024 * 1024) : null;

    public NudgeScope(IReadOnlyList<string> plugins, IReadOnlyList<bool> baseGame, IReadOnlyList<TriangleSoup> models, IReadOnlyList<Entry> entries,
                      IReadOnlyList<(string Key, string Space, Vec3 Pos)> noGeometry, IReadOnlyList<string> seeds, string order,
                      IReadOnlyList<string>? squares = null)
    {
        Plugins = plugins; BaseGame = baseGame; Models = models; Entries = entries; NoGeometry = noGeometry; Seeds = seeds; Order = order;
        Squares = squares ?? Array.Empty<string>();
        _squares = Squares.ToHashSet(StringComparer.Ordinal);
        _byKey = entries.GroupBy(e => e.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
    }

    public Entry? Find(string key) => _byKey.TryGetValue(key, out var e) ? e : null;

    /// <summary>This scope can judge <paramref name="key"/>: it holds the object, and every square of its neighbourhood in full
    /// (a second object of the same area needs no second read).</summary>
    public bool Covers(string key)
        => Find(key) is { } e && NudgeQuick.NeighbourSquares(e.Interior, e.Space, e.Pos).All(_squares.Contains);

    /// <summary>The entry as the judge reads it, made once (its world soup is the model at its pose, as the probe places it).</summary>
    public NudgeShape ShapeOf(Entry e)
    {
        lock (_sync)
        {
            if (_shapes.TryGetValue(e.Key, out var s)) return s;
            return _shapes[e.Key] = new NudgeShape(e.Key, Models[e.Model], e.Pos, e.Rot, e.Scale);
        }
    }

    /// <summary>The entry's shape at a staged pose, including a neighbour's manual rotation or scale,
    /// for a batch's places already chosen; it never touches the load-order shape <see cref="ShapeOf(Entry)"/> caches.
    /// Made once per full pose in a cache separate from load-order geometry.</summary>
    public NudgeShape ShapeOf(Entry e, Vec3 at, Vec3? rotation = null, float? scale = null)
    {
        lock (_sync)
        {
            if (_atPlaces.TryGetValue((e.Key, at, rotation ?? e.Rot, scale ?? e.Scale), out var s)) return s;
            return _atPlaces[(e.Key, at, rotation ?? e.Rot, scale ?? e.Scale)] = new NudgeShape(e.Key, Models[e.Model], at, rotation ?? e.Rot, scale ?? e.Scale);
        }
    }
    readonly Dictionary<(string Key, Vec3 At, Vec3 Rotation, float Scale), NudgeShape> _atPlaces = new();

    /// <summary>The world bounds of an entry without making its world soup twice.</summary>
    public Aabb BoundsOf(Entry e) => ShapeOf(e).Bounds;

    /// <summary>How far <see cref="ReachOf"/> grows the placed model box: float rounding at the world's coordinates (about 0.016
    /// near 170,000 units) can put a placed vertex a hair outside the box placed from the same transform, never a unit.</summary>
    public const float ReachSlack = 1f;

    /// <summary>A box that holds the entry's placed shape at <paramref name="at"/> (its own place when null), made without
    /// placing its soup: its model's bounds (one per model, made once) placed as the soup is (<see cref="SpatialOverlap.ToWorld"/>,
    /// the composition <see cref="SpatialOverlap.TransformSoup"/> applies to every vertex), grown by <see cref="ReachSlack"/>. A
    /// place whose box is apart from this one is apart from the shape; it can only rule a neighbour out, never in
    /// (proposal 04 N3: the quick judge's neighbourhood builds only the shapes it may need).</summary>
    public Aabb ReachOf(Entry e, Vec3? at = null, Vec3? rotation = null, float? scale = null)
    {
        Aabb model;
        lock (_sync)
        {
            if (!_modelBounds.TryGetValue(e.Model, out model)) _modelBounds[e.Model] = model = SpatialOverlap.SoupBounds(Models[e.Model]);
        }
        var w = SpatialOverlap.ToWorld(model, at ?? e.Pos, rotation ?? e.Rot, scale ?? e.Scale);
        return w.IsEmpty ? w : new Aabb(new Vec3(w.Min.X - ReachSlack, w.Min.Y - ReachSlack, w.Min.Z - ReachSlack),
                                        new Vec3(w.Max.X + ReachSlack, w.Max.Y + ReachSlack, w.Max.Z + ReachSlack), false);
    }
    readonly Dictionary<int, Aabb> _modelBounds = new();

    /// <summary>How many placed shapes this scope has made (its load-order ones and a batch's places).</summary>
    public int ShapesMade { get { lock (_sync) return _shapes.Count + _atPlaces.Count; } }

    // ---- the file ----------------------------------------------------------------------------------------------------
    public void Write(string path)
    {
        var tmp = path + ".tmp";
        using (var f = new BinaryWriter(File.Create(tmp), Encoding.UTF8))
        {
            f.Write(Magic); f.Write(Version); f.Write(Order);
            f.Write(Plugins.Count); for (int i = 0; i < Plugins.Count; i++) { f.Write(Plugins[i]); f.Write(BaseGame[i]); }
            f.Write(Models.Count);
            foreach (var m in Models)
            {
                f.Write(m.Vertices.Length); foreach (var v in m.Vertices) { f.Write(v.X); f.Write(v.Y); f.Write(v.Z); }
                f.Write(m.Indices.Length); foreach (var i in m.Indices) f.Write(i);
            }
            f.Write(Entries.Count);
            foreach (var e in Entries)
            {
                f.Write(e.Key); f.Write(e.Plugin); f.Write(e.Base); f.Write(e.Model); P(f, e.Pos); P(f, e.Rot); f.Write(e.Scale); f.Write(e.Space); f.Write(e.Interior);
            }
            f.Write(NoGeometry.Count); foreach (var (k, s, p) in NoGeometry) { f.Write(k); f.Write(s); P(f, p); }
            f.Write(Seeds.Count); foreach (var s in Seeds) f.Write(s);
            f.Write(Squares.Count); foreach (var q in Squares) f.Write(q);
        }
        File.Move(tmp, path, overwrite: true);
    }

    static void P(BinaryWriter f, Vec3 v) { f.Write(v.X); f.Write(v.Y); f.Write(v.Z); }
    static Vec3 P(BinaryReader f) => new(f.ReadSingle(), f.ReadSingle(), f.ReadSingle());

    /// <summary>The scope in <paramref name="path"/>; a file of another kind or version is refused in one sentence.</summary>
    public static NudgeScope Read(string path)
    {
        try
        {
            using var f = new BinaryReader(File.OpenRead(path), Encoding.UTF8);
            if (f.ReadString() != Magic) throw new InvalidDataException($"{path} is not a nudge neighbourhood file; press Nudge again to have it written anew.");
            int v = f.ReadInt32();
            if (v != Version) throw new InvalidDataException($"{path} is a nudge neighbourhood of format {v} and this build reads format {Version}; press Nudge again to have it written anew.");
            var order = f.ReadString();
            var plugins = new List<string>(); var baseGame = new List<bool>();
            for (int n = f.ReadInt32(); n > 0; n--) { plugins.Add(f.ReadString()); baseGame.Add(f.ReadBoolean()); }
            var models = new List<TriangleSoup>();
            for (int n = f.ReadInt32(); n > 0; n--)
            {
                var verts = new System.Numerics.Vector3[f.ReadInt32()];
                for (int i = 0; i < verts.Length; i++) verts[i] = new(f.ReadSingle(), f.ReadSingle(), f.ReadSingle());
                var idx = new int[f.ReadInt32()];
                for (int i = 0; i < idx.Length; i++) idx[i] = f.ReadInt32();
                models.Add(new TriangleSoup(verts, idx));
            }
            var entries = new List<Entry>();
            for (int n = f.ReadInt32(); n > 0; n--)
                entries.Add(new Entry(f.ReadString(), f.ReadInt32(), f.ReadString(), f.ReadInt32(), P(f), P(f), f.ReadSingle(), f.ReadString(), f.ReadBoolean()));
            var none = new List<(string, string, Vec3)>();
            for (int n = f.ReadInt32(); n > 0; n--) none.Add((f.ReadString(), f.ReadString(), P(f)));
            var seeds = new List<string>();
            for (int n = f.ReadInt32(); n > 0; n--) seeds.Add(f.ReadString());
            var squares = new List<string>();
            for (int n = f.ReadInt32(); n > 0; n--) squares.Add(f.ReadString());
            return new NudgeScope(plugins, baseGame, models, entries, none, seeds, order, squares);
        }
        catch (EndOfStreamException) { throw new InvalidDataException($"{path} is not a whole nudge neighbourhood file (it ends early); press Nudge again to have it written anew."); }
    }
}

/// <summary>The quick judge's answer for one object: a one-sentence refusal, or its home and each place's word, with how many
/// neighbours were judged and how many near it have no readable shape.</summary>
public sealed record NudgeQuickAnswer(string? Refused, NudgePlace? Home, IReadOnlyList<(int N, NudgeWord Word)> Places, int Neighbours, int NoGeometry, double Seconds);

/// <summary>The quick judge prepared for one object of a scope: the neighbourhood chosen by bounds, the home place judged once,
/// then any number of places. overlapprobe <c>--nudge</c> and the app both go through it (one owner of the refusals, the
/// neighbourhood rule and the word), on the scope's soups.</summary>
public sealed class NudgeQuick
{
    public NudgeShape Subject { get; }
    public string Other { get; }
    /// <summary>Gate D: every other object the subject's places must clear (one for the one-object nudge).</summary>
    public IReadOnlySet<string> Others { get; }
    /// <summary>The neighbourhood at the load order's places: the home place is judged against it.</summary>
    public IReadOnlyList<NudgeShape> Near { get; }
    /// <summary>Gate D: the same neighbourhood with a batch's places applied and its staged disables left out: every candidate
    /// place is judged against it (the one-object nudge: the same list as <see cref="Near"/>).</summary>
    public IReadOnlyList<NudgeShape> NearMoved { get; }
    public NudgePlace Home { get; }
    public int NoGeometry { get; }
    public double PrepareSeconds { get; }
    readonly NudgeScope _scope;

    NudgeQuick(NudgeScope scope, NudgeShape subject, IReadOnlySet<string> others, IReadOnlyList<NudgeShape> near, IReadOnlyList<NudgeShape> nearMoved,
               NudgePlace home, int noGeometry, double seconds)
    {
        _scope = scope; Subject = subject; Others = others; Other = others.Order(StringComparer.Ordinal).First(); Near = near; NearMoved = nearMoved;
        Home = home; NoGeometry = noGeometry; PrepareSeconds = seconds;
    }

    static (int X, int Y) Grid(Vec3 p) => WorldGrid.Of(p);

    /// <summary>The reference mode for the equivalence tests only: every neighbour's exact shape is made before its bounds are
    /// tested, as before N3 (<see cref="NudgeScope.ReachOf"/>). Per thread: <see cref="Prepare(NudgeScope, string, IReadOnlySet{string}, Vec3?, float, IReadOnlyDictionary{string, Vec3}?, IReadOnlySet{string}?, CancellationToken)"/>
    /// runs on its caller's thread.</summary>
    [ThreadStatic] internal static bool Exact;

    /// <summary>Which objects a nudge's judge reads for an object (the rule's one owner; overlapprobe calls it): an interior's own
    /// cell; outdoors, the 3x3 grid squares of the worldspace around the object's square, by where each object's origin is.</summary>
    public static bool InNeighbourhood(bool interior, string space, Vec3 pos, bool otherInterior, string otherSpace, Vec3 otherPos)
    {
        if (interior) return otherInterior && otherSpace == space;
        if (otherInterior || otherSpace != space) return false;
        var a = Grid(pos); var b = Grid(otherPos);
        return Math.Abs(a.X - b.X) <= 1 && Math.Abs(a.Y - b.Y) <= 1;
    }

    /// <summary>The square an object stands in, for <see cref="InNeighbourhood"/>: an interior's cell, or the worldspace's grid
    /// square of its origin.</summary>
    public static string Square(bool interior, string space, Vec3 pos)
    {
        if (interior) return space;
        var g = Grid(pos);
        return $"{space}|{g.X}|{g.Y}";
    }

    /// <summary>Every square whose objects are in an object's neighbourhood (<see cref="InNeighbourhood"/>, said as squares, so
    /// a scope over many objects tests each reference once against a set).</summary>
    public static IEnumerable<string> NeighbourSquares(bool interior, string space, Vec3 pos)
    {
        if (interior) { yield return space; yield break; }
        foreach (var (x, y) in NeighbourGrid(pos)) yield return $"{space}|{x}|{y}";
    }

    /// <summary>The grid squares of an exterior object's neighbourhood (<see cref="NeighbourSquares"/>): its own and the eight
    /// round it.</summary>
    public static IEnumerable<(int X, int Y)> NeighbourGrid(Vec3 pos)
    {
        var g = Grid(pos);
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++) yield return (g.X + dx, g.Y + dy);
    }

    /// <summary>Prepare the judge for <paramref name="subject"/> against the conflict's <paramref name="other"/> object, or say in
    /// one sentence why it cannot judge. <paramref name="home"/>, when given, is where the caller's scene places the subject; a
    /// scope that places it elsewhere read another load order. <paramref name="reach"/> is the neighbourhood's margin round the
    /// subject's bounds (the cap plus 30 units).</summary>
    public static (NudgeQuick? Judge, string? Refused) Prepare(NudgeScope scope, string subject, string other, Vec3? home, float reach, CancellationToken ct = default)
        => Prepare(scope, subject, new HashSet<string>(StringComparer.Ordinal) { other }, home, reach, null, null, ct);

    /// <summary>Gate D: the judge for one object of a batch. <paramref name="others"/>: every row's other object of this mover (a
    /// place must clear them all). <paramref name="moved"/>: the places already chosen in this batch, and every staged move
    /// outside it, by key; each candidate place is judged against those entries at those places, the home place against the
    /// load order's (as the proof's unpatched run). <paramref name="removed"/>: entries a staged disable takes out of the game,
    /// left out of the places' neighbourhood.</summary>
    public static (NudgeQuick? Judge, string? Refused) Prepare(NudgeScope scope, string subject, IReadOnlySet<string> others, Vec3? home, float reach,
                                                                IReadOnlyDictionary<string, Vec3>? moved, IReadOnlySet<string>? removed, CancellationToken ct = default,
                                                                IReadOnlyDictionary<string, NudgeTransform>? placements = null)
    {
        var clock = Stopwatch.StartNew();
        if (others.Count == 0) throw new ArgumentException("a nudge clears at least one other object", nameof(others));
        if (scope.Find(subject) is not { } se)
            return (null, scope.Seeds.Contains(subject, StringComparer.Ordinal)
                ? $"{subject} has no complete drawn shape this probe can read (or it is a marker or not present at load), so where it may move cannot be judged; move it by hand."
                : $"{subject} is not placed in this load order, so it has nothing to judge; reopen the scene.");
        foreach (var other in others.Order(StringComparer.Ordinal))
            if (scope.Find(other) is null)
                return (null, $"the conflict's other object {other} has no complete drawn shape this probe can read, so a clear position cannot be judged; move it by hand.");
        if (home is { } h && (MathF.Abs(h.X - se.Pos.X) > 0.5f || MathF.Abs(h.Y - se.Pos.Y) > 0.5f || MathF.Abs(h.Z - se.Pos.Z) > 0.5f))
            return (null, FormattableString.Invariant($"the load order the probe read places {subject} at ({se.Pos.X:0.##}, {se.Pos.Y:0.##}, {se.Pos.Z:0.##}), not where the scene has it ({h.X:0.##}, {h.Y:0.##}, {h.Z:0.##}); reopen the scene so both read the same load order."));
        var me = scope.ShapeOf(se);
        var hb = me.Bounds;
        var box = new Aabb(new Vec3(hb.Min.X - reach, hb.Min.Y - reach, hb.Min.Z - reach), new Vec3(hb.Max.X + reach, hb.Max.Y + reach, hb.Max.Z + reach), false);
        var near = new List<NudgeShape>();
        bool batch = moved is { Count: > 0 } || removed is { Count: > 0 } || placements is { Count: > 0 };
        var nearMoved = batch ? new List<NudgeShape>() : near;
        foreach (var e in scope.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (e.Key == subject) continue;
            var pose = placements is not null && placements.TryGetValue(e.Key, out var staged) ? staged : new NudgeTransform(e.Pos, e.Rot, e.Scale);
            if (moved is not null && moved.TryGetValue(e.Key, out var chosen)) pose = pose with { Position = chosen };
            bool homeNear = InNeighbourhood(se.Interior, se.Space, se.Pos, e.Interior, e.Space, e.Pos);
            bool stagedNear = InNeighbourhood(se.Interior, se.Space, se.Pos, e.Interior, e.Space, pose.Position);
            if (!homeNear && !stagedNear) continue;
            // N3: a neighbour whose placed model box is apart from the reach box is apart by its exact bounds too, so its world
            // soup is never made; every other is tested on its exact bounds, as before
            NudgeShape? s = homeNear && (Exact || SpatialOverlap.BoxDistance(box, scope.ReachOf(e)) <= 0) ? scope.ShapeOf(e) : null;
            if (s is not null && SpatialOverlap.BoxDistance(box, s.Bounds) <= 0) near.Add(s);
            if (!batch || removed?.Contains(e.Key) == true) continue;
            // Gate D: the entry where the batch (or a staged move) puts it, its bounds tested there
            NudgeShape? m = pose == new NudgeTransform(e.Pos, e.Rot, e.Scale) ? s
                : stagedNear && (Exact || SpatialOverlap.BoxDistance(box, scope.ReachOf(e, pose.Position, pose.Rotation, pose.Scale)) <= 0)
                ? scope.ShapeOf(e, pose.Position, pose.Rotation, pose.Scale) : null;
            if (m is not null && SpatialOverlap.BoxDistance(box, m.Bounds) <= 0) nearMoved.Add(m);
        }
        int noGeometry = scope.NoGeometry.Count(n => n.Key != subject && n.Space == se.Space
                                                     && MathF.Abs(n.Pos.X - se.Pos.X) <= reach + 512 && MathF.Abs(n.Pos.Y - se.Pos.Y) <= reach + 512);
        var homePlace = NudgeJudgeRule.At(me, se.Pos, near, others, ct: ct, prepared: scope.Prepared);
        return (new NudgeQuick(scope, me, others, near, nearMoved, homePlace, noGeometry, clock.Elapsed.TotalSeconds), null);
    }

    /// <summary>The place's crossings at one position (Gate D's re-judge reads which objects it crosses).</summary>
    public NudgePlace PlaceAt(Vec3 pos, CancellationToken ct = default) => NudgeJudgeRule.At(Subject, pos, NearMoved, Others, ct: ct, prepared: _scope.Prepared);

    /// <summary>The word for each place.</summary>
    public IReadOnlyList<(int N, NudgeWord Word)> Judge(IReadOnlyList<(int N, Vec3 Pos)> places, CancellationToken ct = default)
        => places.Select(p => (p.N, NudgeJudgeRule.Word(Home, NudgeJudgeRule.At(Subject, p.Pos, NearMoved, Others, ct: ct, prepared: _scope.Prepared)))).ToList();

    /// <summary>"same mod", "other mod" or "base game" for a neighbour, against the subject's responsible plugin.</summary>
    public string Who(string key)
    {
        var e = _scope.Find(key); var me = _scope.Find(Subject.Key);
        if (e is null || me is null) return "?";
        return _scope.BaseGame[e.Plugin] ? "base game" : e.Plugin == me.Plugin ? "same mod" : "other mod";
    }

    public string PluginOf(string key) => _scope.Find(key) is { } e ? _scope.Plugins[e.Plugin] : "?";
}

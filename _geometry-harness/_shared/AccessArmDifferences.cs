using System.Diagnostics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

namespace HarnessShared;

// WHERE TWO SETUPS OF AN EVALUATION DIFFER, ROOM BY ROOM (plan 10R.3 item 1, 12.7; the arm census's own code, shared in stage S3
// turn 8 so the real run enumerates its rooms by the same rule). Two walks (AccessOrderRead), each with its own files, are
// compared by content: records by their tokens, model files by their access content (AccessMeshContent), use inputs by who names
// a use and where a door leads. A room no changed plugin and no changed file can reach is left out before it is viewed
// (MayDiffer), so the comparison's cost follows what the selected mods change.

/// <summary>A model file as one setup serves it: which file it is (the same identity: the same loose file or archive entry, so
/// nothing needs reading to compare), its bytes, and how the checks read them.</summary>
public sealed record AccessModelFile(string Identity, string? Provider, Func<(byte[]? Bytes, string? Error)> Bytes, Func<byte[], AccessShapeRead> Read);

/// <summary>One setup as the comparison reads it: its walk, its plugins' paths in load order, and its winning model files.</summary>
public sealed class AccessArmSide(string id, AccessOrderRead read, IReadOnlyList<string> paths, Func<string, AccessModelFile?> file)
{
    public string Id => id;
    public AccessOrderRead Read => read;
    public IReadOnlyList<string> Paths => paths;
    public AccessModelFile? File(string model) => file(model);
    IReadOnlyDictionary<FormKey, List<(FormKey? Actor, string Origin, FormKey? ActorCell, bool ActorInterior, FormKey? Package)>>? _named;
    public IReadOnlyDictionary<FormKey, List<(FormKey? Actor, string Origin, FormKey? ActorCell, bool ActorInterior, FormKey? Package)>> Named => _named ??= read.NamedTargets(null);
    Func<AccessOrderRead.ViewRef, string?>? _inputs;
    /// <summary>The inputs of a use its target's record does not carry (AccessArmCompare.UseInputs), and the height of each actor
    /// a use is named for: a race or an NPC record another plugin edits gives the actor another body wherever it stands.</summary>
    public Func<AccessOrderRead.ViewRef, string?> UseInputs => _inputs ??= WithHeights(AccessArmCompare.UseInputs(read, Named, null));
    Func<AccessOrderRead.ViewRef, string?> WithHeights(Func<AccessOrderRead.ViewRef, string?> records) =>
        r => HeightsToken(r.Ref.FormKey) is { } h ? $"{records(r)} {h}" : records(r);

    /// <summary>The bodies (race, sex and heights) of the actors a reference is named for (null: nobody placed names it).</summary>
    public string? HeightsToken(FormKey reference)
    {
        if (!Named.TryGetValue(reference, out var l)) return null;
        var parts = l.Select(n => n.Actor).OfType<FormKey>().Distinct().Select(a => read.PlacedActorHeight(a) is { } h
            ? FormattableString.Invariant($"{a} {h.Race}/{h.Sex}/{h.RaceHeight}/{h.OwnHeight}/{h.PlacedScale}/{(h.NotReadWhy is null ? "read" : "not read")}{(h.Possible is { } p ? "/" + p : "")}") : null).OfType<string>().Order(StringComparer.Ordinal).ToList();
        return parts.Count == 0 ? null : "heights " + string.Join("; ", parts);
    }
}

/// <summary>Each model of one setup against another: its file's content id and its access content (AccessMeshContent), read
/// once per source file and kept on disk by the file's hash and the engine build (MotionDiskCache), so a file is read for
/// its collision and markers once ever. <see cref="Clock"/> holds the time spent reading and comparing model files.</summary>
public sealed class AccessModelCompare(Func<string, AccessModelFile?> a, Func<string, AccessModelFile?> b, MotionDiskCache? disk)
{
    public readonly Stopwatch Clock = new();
    static readonly AccessMeshContent NoFile = new(true, "", false, "no file", "", "", null, null, null);
    readonly Dictionary<string, (string Byte, AccessMeshContent C)> _bySource = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, ((string Byte, AccessMeshContent C) A, (string Byte, AccessMeshContent C) B)> _models = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, (AccessModelFile? A, AccessModelFile? B, bool Same)> _src = new(StringComparer.OrdinalIgnoreCase);

    (string Byte, AccessMeshContent C) ReadSource(AccessModelFile? src)
    {
        if (src is null) return ("none", NoFile);
        if (_bySource.TryGetValue(src.Identity, out var hit)) return hit;
        var (bytes, err) = src.Bytes();
        if (bytes is null) return _bySource[src.Identity] = ("unreadable:" + src.Identity, new AccessMeshContent(false, $"{src.Identity}|the file could not be read ({err})", true, "", "", "", null, null, null));
        string sha = "sha256:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
        AccessMeshContent Compute() => AccessArmCompare.ContentOf(src.Read(bytes));
        var c = disk is null ? Compute() : disk.GetOrCompute("npcaccessprobe.mesh-access-content", bytes, new { schema = 2 }, null, _ => Compute(), _ => true);
        return _bySource[src.Identity] = (sha, c);
    }

    /// <summary>The two setups' files of a model and whether they are the same file (then nothing needs reading to compare).</summary>
    (AccessModelFile? A, AccessModelFile? B, bool Same) Sources(string model)
    {
        if (_src.TryGetValue(model, out var hit)) return hit;
        AccessModelFile? sa = a(model), sb = b(model);
        bool same = sa is null && sb is null || sa is not null && sb is not null && string.Equals(sa.Identity, sb.Identity, StringComparison.OrdinalIgnoreCase);
        return _src[model] = (sa, sb, same);
    }

    /// <summary>Whether both setups read the same file for this model (no read needed).</summary>
    public bool Same(string model) => Sources(model).Same;

    /// <summary>The two setups' files of a model.</summary>
    public (AccessModelFile? A, AccessModelFile? B) Files(string model) { var s = Sources(model); return (s.A, s.B); }

    ((string Byte, AccessMeshContent C) A, (string Byte, AccessMeshContent C) B) Get(string model)
    {
        if (_models.TryGetValue(model, out var hit)) return hit;
        Clock.Start();
        try
        {
            var (sa, sb, same) = Sources(model);
            if (same)
            {
                var one = ReadSource(sa); one.Byte = SameId(sa);
                return _models[model] = (one, one);
            }
            return _models[model] = (ReadSource(sa), ReadSource(sb));
        }
        finally { Clock.Stop(); }
    }
    static string SameId(AccessModelFile? s) => "same:" + (s is null ? "none" : s.Identity);

    /// <summary>The file content ids (the "file bytes" rule).</summary>
    public (string A, string B) Ids(string model)
    {
        var (sa, _, same) = Sources(model);
        if (same) return (SameId(sa), SameId(sa));
        var g = Get(model); return (g.A.Byte, g.B.Byte);
    }
    public AccessMeshContent Content(string model, bool sideB) { var g = Get(model); return sideB ? g.B.C : g.A.C; }
    /// <summary>The access content ids (collision, layers and markers): the rule the checks measure by.</summary>
    public (string A, string B) AccessIds(string model)
    {
        var (sa, _, same) = Sources(model);
        if (same) return (SameId(sa), SameId(sa));
        var g = Get(model); return g.A.Byte == g.B.Byte ? (g.A.Byte, g.B.Byte) : (g.A.C.Id, g.B.C.Id);
    }
    /// <summary>The collision ids (markers left out).</summary>
    public (string A, string B) CollisionIds(string model)
    {
        var (sa, _, same) = Sources(model);
        if (same) return (SameId(sa), SameId(sa));
        var g = Get(model); return g.A.Byte == g.B.Byte ? (g.A.Byte, g.B.Byte) : (g.A.C.CollisionId, g.B.C.CollisionId);
    }
    public AccessMeshOutcome Outcome(string model) => Same(model) ? AccessMeshOutcome.Identical : Get(model) is var g && g.A.Byte == g.B.Byte ? AccessMeshOutcome.Identical : AccessArmCompare.Outcome(g.A.C, g.B.C);
    public IEnumerable<string> Differing => _src.Where(p => !p.Value.Same).Select(p => p.Key).Where(m => Ids(m).A != Ids(m).B).ToList();
    public IEnumerable<string> DifferingCollision => _src.Where(p => !p.Value.Same).Select(p => p.Key).Where(m => CollisionIds(m).A != CollisionIds(m).B).ToList();
    public IEnumerable<string> DifferingAccess => _src.Where(p => !p.Value.Same).Select(p => p.Key).Where(m => AccessIds(m).A != AccessIds(m).B).ToList();
    public int Count => _src.Count;
    /// <summary>Model files actually read for their content (the rest were the same file in both setups and needed no read).</summary>
    public int Read => _bySource.Count;
    /// <summary>The model's collision in one setup: whether it has any (an unread model counts as having some), its id and extent.</summary>
    public (bool Solid, string Collision, float? Extent) Shape(string model, bool sideB)
    {
        var c = Content(model, sideB);
        return (!c.Read || c.Solid, c.CollisionId, c.Extent);
    }
    /// <summary>Whether a reference matters to access in one setup (AccessArmCompare.Relevant, with this setup's model collision);
    /// a reference either setup names for a use always does.</summary>
    public bool Relevant(AccessOrderRead.ViewRef r, bool sideB, IReadOnlySet<FormKey> named) =>
        named.Contains(r.Ref.FormKey) || AccessArmCompare.Relevant(r.Ref, r.Base, m => Shape(m, sideB).Solid);
    /// <summary><see cref="Relevant(AccessOrderRead.ViewRef, bool, IReadOnlySet{FormKey})"/>, except that a reference the
    /// other setup's view holds unchanged (the same record, lock and base, and its model the same file) is taken in without
    /// reading its model: it gives the same units in both setups, so it can differ in neither.</summary>
    public bool Relevant(AccessOrderRead.ViewRef r, bool sideB, IReadOnlySet<FormKey> named, IReadOnlyDictionary<FormKey, AccessOrderRead.ViewRef> other)
    {
        if (other.TryGetValue(r.Ref.FormKey, out var o) && o.Presence.Enabled == r.Presence.Enabled
            && AccessArmCompare.RefToken(o.Ref, o.Lock) == AccessArmCompare.RefToken(r.Ref, r.Lock)
            && (o.Base is null) == (r.Base is null) && (r.Base is null || AccessArmCompare.BaseToken(o.Base!) == AccessArmCompare.BaseToken(r.Base))
            && (r.Base?.Model is not { } m || Same(m)))
            return true;
        return Relevant(r, sideB, named);
    }
    /// <summary>How far a reference reaches in one setup.</summary>
    public float Reach(AccessOrderRead.ViewRef r, bool sideB) =>
        AccessArmCompare.Reach(r.Ref, r.Base, r.Base?.Model is { } m ? Shape(m, sideB).Extent : null);
    public string? ProviderB(string model) => Files(model).B?.Provider;
}

/// <summary>Two setups compared (previous, candidate): the rule by which a room differs, and which rooms can.</summary>
public sealed class AccessArmDifferences
{
    public AccessArmSide Previous { get; }
    public AccessArmSide Candidate { get; }
    public AccessModelCompare Models { get; }
    /// <summary>References either setup names for a use: a unit in both.</summary>
    public IReadOnlySet<FormKey> NamedKeys { get; }
    /// <summary>The plugins of each setup the other does not load (or loads from another file), by place in its order; null when
    /// the plugins both load stand in another order, so every room may differ.</summary>
    public (IReadOnlySet<int> Previous, IReadOnlySet<int> Candidate)? ChangedPlugins { get; }
    readonly HashSet<FormKey> _useInputsDiffer = new();
    readonly Dictionary<FormKey, bool> _chain = new();
    readonly Dictionary<FormKey, bool> _base = new();

    public AccessArmDifferences(AccessArmSide previous, AccessArmSide candidate, MotionDiskCache? disk = null)
    {
        Previous = previous; Candidate = candidate;
        Models = new AccessModelCompare(previous.File, candidate.File, disk);
        NamedKeys = previous.Named.Keys.Concat(candidate.Named.Keys).ToHashSet();
        static string Id(string path) => Path.GetFullPath(path).ToLowerInvariant();
        List<string> a = previous.Paths.Select(Id).ToList(), b = candidate.Paths.Select(Id).ToList();
        HashSet<string> inA = a.ToHashSet(), inB = b.ToHashSet();
        if (a.Where(inB.Contains).SequenceEqual(b.Where(inA.Contains)))
            ChangedPlugins = (Enumerable.Range(0, a.Count).Where(i => !inB.Contains(a[i])).ToHashSet(), Enumerable.Range(0, b.Count).Where(i => !inA.Contains(b[i])).ToHashSet());
        foreach (var k in NamedKeys)
            if (NamedToken(previous, k) != NamedToken(candidate, k) || previous.HeightsToken(k) != candidate.HeightsToken(k)) _useInputsDiffer.Add(k);
    }

    /// <summary>For a room's uses in the candidate setup: the plugin that changed whether an object is there when the room loads
    /// between the two setups (its own record, or the first one up its enable chain that differs), or null. A use whose presence
    /// the selected mods changed on purpose is not a lost way to it.</summary>
    public Func<AccessOrderRead.ViewRef, string?> StateChange(FormKey cell)
    {
        var before = Previous.Read.ViewOf(cell, Previous.Read.Combined, only: _ => true).Refs.ToDictionary(r => r.Ref.FormKey, r => r.Presence.Enabled);
        return v => before.TryGetValue(v.Ref.FormKey, out bool was) && was != v.Presence.Enabled
                    && AccessArmCompare.PresenceCause(Previous.Read, Candidate.Read, v.Ref.FormKey) is { Plugin: >= 0 } cause ? Candidate.Read.Names[cause.Plugin] : null;
    }

    static string NamedToken(AccessArmSide s, FormKey k) => AccessArmCompare.NamedToken(s.Named, k) ?? "";

    /// <summary>Every interior cell of either setup, in form key order.</summary>
    public IReadOnlyList<FormKey> Rooms() =>
        Previous.Read.Cells.Concat(Candidate.Read.Cells).Distinct().OrderBy(c => c.ToString(), StringComparer.Ordinal).ToList();

    bool ByChanged(FormKey record, Func<AccessOrderRead, FormKey, int?> plugin) =>
        plugin(Previous.Read, record) is { } p && ChangedPlugins!.Value.Previous.Contains(p)
        || plugin(Candidate.Read, record) is { } c && ChangedPlugins!.Value.Candidate.Contains(c);

    /// <summary>Whether the two setups can differ in a room at all, read from which plugins and files changed and without viewing the
    /// room: a changed plugin has a record in it; or a reference in it was last seen in one, or hangs on an enable parent that was, or
    /// stands on a base record or leads to a door that one holds; or its model is another file by access content; or who names it
    /// changed. False only when none of these holds, and then every unit of the room is the same in both.</summary>
    public bool MayDiffer(FormKey cell)
    {
        if (ChangedPlugins is not { } changed) return true;
        if (Previous.Read.PluginsOf(cell).Overlaps(changed.Previous) || Candidate.Read.PluginsOf(cell).Overlaps(changed.Candidate)) return true;
        foreach (var r in Candidate.Read.SightingsIn(cell))
        {
            if (_useInputsDiffer.Contains(r.FormKey)) return true;
            if (ByChanged(r.FormKey, (x, k) => x.LastOf(k)?.P)) return true;
            if (r.EnableParent is { } parent && ChainChanged(parent)) return true;
            if (r.Base is { } b && BaseChanged(b)) return true;
            if (r.Teleport is { } tp && ByChanged(tp.Door, (x, k) => x.DoorLastOf(k, null)?.P)) return true;
        }
        return false;
    }

    bool ChainChanged(FormKey parent)
    {
        if (_chain.TryGetValue(parent, out var hit)) return hit;
        var seen = new HashSet<FormKey>();
        bool res = false;
        for (FormKey? k = parent; k is { } at && seen.Add(at) && !res; k = Candidate.Read.EnableParentOf(at))
            res = ByChanged(at, (x, r) => x.LastOf(r)?.P);
        return _chain[parent] = res;
    }

    bool BaseChanged(FormKey b)
    {
        if (_base.TryGetValue(b, out var hit)) return hit;
        bool res = ByChanged(b, (x, k) => x.BaseLastOf(k)?.P)
                   || Candidate.Read.BaseLastOf(b)?.B.Model is { } m && Models.AccessIds(m) is var ids && ids.A != ids.B;
        return _base[b] = res;
    }

    /// <summary>The units a room's two views disagree on, model files compared by <paramref name="ids"/> (the checks' rule:
    /// <see cref="AccessModelCompare.AccessIds"/>), use inputs compared when <paramref name="useInputs"/>.</summary>
    public IReadOnlyList<AccessDifferingUnit> Differing(AccessOrderRead.View p, AccessOrderRead.View c, Func<string, (string A, string B)> ids, bool useInputs = true)
    {
        var byP = p.Refs.ToDictionary(r => r.Ref.FormKey); var byC = c.Refs.ToDictionary(r => r.Ref.FormKey);
        return AccessArmCompare.Settle(AccessCellRule.Differing(
            AccessArmCompare.Units(p, m => ids(m).A, r => Models.Relevant(r, false, NamedKeys, byC), useInputs ? Previous.UseInputs : null),
            AccessArmCompare.Units(c, m => ids(m).B, r => Models.Relevant(r, true, NamedKeys, byP), useInputs ? Candidate.UseInputs : null)), p, c);
    }

    /// <summary>The window squares in which the two setups differ outdoors (references by reach, navmeshes, terrain), with how many
    /// differences each holds, and how many of the squares differ in terrain.</summary>
    public Dictionary<(FormKey World, int X, int Y), int> Outdoors(IReadOnlySet<(FormKey World, int X, int Y)> squares, out int terrain)
    {
        var res = AccessArmCompare.ExteriorDiff(AccessArmCompare.ExteriorVersions(Previous.Read, squares, 2, m => Models.Ids(m).A),
                                                AccessArmCompare.ExteriorVersions(Candidate.Read, squares, 2, m => Models.Ids(m).B),
                                                (m, side) => { var x = Models.Shape(m, side); return (x.Solid, x.Extent); }, squares);
        AccessOrderRead a = Previous.Read, b = Candidate.Read;
        foreach (var k in a.ExteriorNavmeshes.Keys.Union(b.ExteriorNavmeshes.Keys))
        {
            a.ExteriorNavmeshes.TryGetValue(k, out var x); b.ExteriorNavmeshes.TryGetValue(k, out var y);
            if (ReferenceEquals(x.G, y.G) && x.World == y.World && x.Grid == y.Grid) continue;       // one shared reading of one record
            string tx = x.G is null ? "none" : AccessOrderRead.NavToken(x.G), ty = y.G is null ? "none" : AccessOrderRead.NavToken(y.G);
            if (tx == ty) continue;
            var hit = new HashSet<(FormKey, int, int)>();
            if (x.Grid is { } ga && squares.Contains((x.World, ga.X, ga.Y))) hit.Add((x.World, ga.X, ga.Y));
            if (y.Grid is { } gb && squares.Contains((y.World, gb.X, gb.Y))) hit.Add((y.World, gb.X, gb.Y));
            foreach (var sq in hit) res[sq] = res.GetValueOrDefault(sq) + 1;
        }
        terrain = 0;
        foreach (var sq in a.ExteriorTerrain.Keys.Union(b.ExteriorTerrain.Keys))
        {
            if (!squares.Contains(sq)) continue;
            if (a.ExteriorTerrain.GetValueOrDefault(sq) != b.ExteriorTerrain.GetValueOrDefault(sq)) { res[sq] = res.GetValueOrDefault(sq) + 1; terrain++; }
        }
        return res;
    }
}

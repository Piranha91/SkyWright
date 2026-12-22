using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Mutagen.Bethesda.Plugins;
using SkyWright.Core;
using SkyWright.Engine;

namespace HarnessShared;

// THE ACCESS CHECKS' ARMS (plan 2026-12-21 interaction access, section 10R; stage S1b). The access checks compare the
// evaluation's own arms: the previous arm (in place `without-selection`, lab `dependencies`) against the candidate arm
// (`combined`). This file holds what the probe needs to see both: the arm-orders file and its refusals (10R.1, 10R.2), the
// comparison of two arms by content (records by content, model files by the sha-256 of their bytes, never by which folder
// served them), the door graph of one arm, and the measured set as a closure (10R.3). Each arm is walked on its own
// (AccessOrderRead.Walk over that arm's files): the previous arm can load another file under a plugin name the candidate also
// loads, so it is never a subset of the candidate's walk.

/// <summary>One selected mod of the evaluation: the plugins of it the candidate arm loads, and its folders.</summary>
public sealed record AccessArmSelectionMod(string Mod, IReadOnlyList<string> Plugins, IReadOnlyList<string> Folders);

/// <summary>One arm named in the arm-orders file: its id and its candidate file.</summary>
public sealed record AccessArmRef(string Arm, string Candidate);

/// <summary>The arm-orders file (`--arm-orders`): the previous arm, the candidate arm, the kind of entry and the selection
/// record. Paths of candidate files may be relative to the arm-orders file's own folder.</summary>
public sealed record AccessArmOrders(int Schema, string EntryKind, AccessArmRef Previous, AccessArmRef Candidate,
                                     IReadOnlyList<AccessArmSelectionMod> Selection)
{
    public const int CurrentSchema = 1;
    public const string InPlace = "in-place", Lab = "lab";

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>The previous and candidate arm ids the access checks accept for an entry kind (10R.1).</summary>
    public static (string Previous, string Candidate)? Pairing(string entryKind) => entryKind switch
    {
        InPlace => ("without-selection", "combined"),
        Lab => ("dependencies", "combined"),
        _ => null,
    };

    /// <summary>One sentence when the file cannot be used as it is; null when it can. Checks the schema, the entry kind, the
    /// pairing of arm ids, the selection record, and that each candidate file exists and names the same arm.</summary>
    public string? Refusal(string folder)
    {
        if (Schema != CurrentSchema)
            return $"The arm-orders file has schema {Schema}, but this program reads schema {CurrentSchema}; write it again with the current runcontrol.";
        if (Pairing(EntryKind) is not { } want)
            return $"The arm-orders file names the entry kind \"{EntryKind}\", which is neither \"{InPlace}\" nor \"{Lab}\"; name one of those two.";
        if (Previous is null || Candidate is null)
            return "The arm-orders file must name both the previous arm and the candidate arm; add the one that is missing.";
        if (!string.Equals(Previous.Arm, want.Previous, StringComparison.Ordinal) || !string.Equals(Candidate.Arm, want.Candidate, StringComparison.Ordinal))
            return $"The access checks compare {want.Previous} with {want.Candidate} in an {EntryKind} entry, not {Previous.Arm} with {Candidate.Arm}; name those two arms.";
        if (Selection is null || Selection.Count == 0)
            return "The arm-orders file names no selected mod, so there is nothing to evaluate; list the mods the entry selects.";
        foreach (var m in Selection)
            if (string.IsNullOrWhiteSpace(m.Mod) || (m.Plugins?.Count ?? 0) == 0 && (m.Folders?.Count ?? 0) == 0)
                return $"The selected mod \"{m.Mod}\" lists neither a plugin nor a folder, so its changes cannot be told apart; list what it holds.";
        foreach (var (role, arm) in new[] { ("previous", Previous), ("candidate", Candidate) })
        {
            string path = PathOf(folder, arm.Candidate);
            if (!File.Exists(path))
                return $"The {role} arm's candidate file {path} does not exist; write the arm-orders file again from the evaluation's candidates folder.";
            string? named;
            try { named = CandidateArm(CandidateFile.Read(path)); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
            { return $"The {role} arm's candidate file {path} could not be read ({ex.Message.TrimEnd('.')}); write it again from the evaluation."; }
            if (named is not null && !string.Equals(named, arm.Arm, StringComparison.Ordinal))
                return $"The {role} arm's candidate file {path} is the {named} arm, not {arm.Arm}; point the arm-orders file at the {arm.Arm} candidate.";
        }
        return null;
    }

    /// <summary>The arm id a candidate file's provenance records (runcontrol writes it as `arm`); null when it records none.</summary>
    public static string? CandidateArm(CandidateFile c) =>
        c.Provenance is { } p && p.TryGetValue("arm", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : null;

    public static string PathOf(string folder, string path) => Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(folder, path));

    /// <summary>Read and check an arm-orders file; a refusal is thrown as one sentence.</summary>
    public static AccessArmOrders Read(string path)
    {
        AccessArmOrders? a;
        try { a = JsonSerializer.Deserialize<AccessArmOrders>(File.ReadAllText(path), Json); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        { throw new InvalidDataException($"The arm-orders file {path} could not be read ({ex.Message.TrimEnd('.')}); write it again with the current runcontrol."); }
        if (a is null) throw new InvalidDataException($"The arm-orders file {path} is empty; write it again with the current runcontrol.");
        string folder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".";
        if (a.Refusal(folder) is { } why) throw new InvalidDataException(why);
        return a with
        {
            Previous = a.Previous with { Candidate = PathOf(folder, a.Previous.Candidate) },
            Candidate = a.Candidate with { Candidate = PathOf(folder, a.Candidate.Candidate) },
        };
    }

    public void Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".");
        File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
    }

    /// <summary>The arm-orders file of an in-place evaluation already on disk: the entry's selection (`selection.mods`, one
    /// selected mod per folder, as runcontrol's record of the choice keeps it), the two candidate files of its candidates folder
    /// (told apart by the arm their provenance records), and per selected mod the plugins its folder holds that the candidate
    /// arm loads (SkyWright.Core.PluginFile.NamesIn, the rule runcontrol's PluginChoice reads a folder by).</summary>
    public static AccessArmOrders FromInPlaceRun(string entryPath, string candidatesDir, string modsDir)
    {
        using var entry = JsonDocument.Parse(File.ReadAllText(entryPath));
        if (!entry.RootElement.TryGetProperty("inPlace", out _))
            throw new InvalidDataException($"{entryPath} is not an in-place entry; this helper writes the arm-orders file of an in-place run only.");
        var mods = entry.RootElement.GetProperty("selection").GetProperty("mods").EnumerateArray().Select(e => e.GetString()!).ToList();
        string? prev = null, cand = null; CandidateFile? candFile = null;
        foreach (var f in Directory.GetFiles(candidatesDir, "*.json").Order(StringComparer.Ordinal))
        {
            var c = CandidateFile.Read(f);
            switch (CandidateArm(c))
            {
                case "without-selection": prev = f; break;
                case "combined": cand = f; candFile = c; break;
            }
        }
        if (prev is null || cand is null || candFile is null)
            throw new InvalidDataException($"{candidatesDir} does not hold both the without-selection and the combined candidate; point it at the evaluation's candidates folder.");
        var loads = candFile.Plugins.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sel = mods.Select(m => new AccessArmSelectionMod(m,
            PluginFile.NamesIn(Path.Combine(modsDir, m)).Where(loads.Contains).Order(StringComparer.OrdinalIgnoreCase).ToList(), [m])).ToList();
        return new AccessArmOrders(CurrentSchema, InPlace, new AccessArmRef("without-selection", prev), new AccessArmRef("combined", cand), sel);
    }

    /// <summary>The selected mod a plugin belongs to (null: none).</summary>
    public string? ModOfPlugin(string plugin) =>
        Selection.FirstOrDefault(m => m.Plugins.Contains(plugin, StringComparer.OrdinalIgnoreCase))?.Mod;
}

/// <summary>Comparing two arms by content.</summary>
public static class AccessArmCompare
{
    /// <summary>What one model path is in each of two arms, as a content id: the same id when both arms read the same file
    /// (the same loose file or the same archive entry), else the sha-256 of each arm's bytes, so the same bytes served from
    /// another folder compare equal. "none" when the arm has no file of that path; "unreadable:" when its bytes cannot be read.</summary>
    public static (string A, string B) ModelIds(PlacementSource? a, PlacementSource? b, Func<PlacementSource, byte[]?> read)
    {
        if (a is null && b is null) return ("none", "none");
        if (a is not null && b is not null && string.Equals(Identity(a), Identity(b), StringComparison.OrdinalIgnoreCase))
            return ("same:" + Identity(a), "same:" + Identity(a));
        return (Content(a, read), Content(b, read));
    }

    static string Content(PlacementSource? s, Func<PlacementSource, byte[]?> read)
    {
        if (s is null) return "none";
        var bytes = read(s);
        return bytes is null ? "unreadable:" + Identity(s) : "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    /// <summary>A model's collision as content: whether it has any solid collision triangle (an unread model counts as having
    /// one) and a hash of its triangles, layers and completeness, so two files that differ only in what is drawn compare equal.</summary>
    public static (bool Solid, string Collision) CollisionOf(AccessShapeRead r)
    {
        if (r.Facts is not { } f) return (true, "unread:" + (r.ContentSha256 ?? r.UnreadWhy ?? "no file"));
        if (f.Triangles.Count == 0 && f.Collision.Count == 0) return (false, f.CollisionComplete ? "no collision" : "no collision, incomplete");
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[4];
        void F(float x) { BitConverter.TryWriteBytes(buf, MathF.Round(x, 2)); h.AppendData(buf); }
        foreach (var t in f.Triangles) { F(t.A.X); F(t.A.Y); F(t.A.Z); F(t.B.X); F(t.B.Y); F(t.B.Z); F(t.C.X); F(t.C.Y); F(t.C.Z); h.AppendData(System.Text.Encoding.UTF8.GetBytes(t.Layer)); }
        foreach (var bx in f.Collision) { F(bx.Min.X); F(bx.Min.Y); F(bx.Min.Z); F(bx.Max.X); F(bx.Max.Y); F(bx.Max.Z); h.AppendData(System.Text.Encoding.UTF8.GetBytes(bx.Layer)); }
        h.AppendData(f.CollisionComplete ? [1] : [0]);
        return (true, "coll:" + Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant()[..32]);
    }

    public static string Identity(PlacementSource s) =>
        $"{s.Kind}|{(s.LooseFilePath is { } l ? Path.GetFullPath(l) : "")}|{(s.ArchivePath is { } ap ? Path.GetFullPath(ap) : "")}|{s.EntryPath}".ToLowerInvariant();

    /// <summary>Whether a placed reference can matter to access: it has a primitive (a box marker), it is a load door, it can
    /// be a use's target, or its model has collision (<paramref name="solidModel"/>; a model that cannot be read counts). A
    /// light, a sound marker or a decoration without collision is no unit.</summary>
    public static bool Relevant(PlacedRef r, AccessBaseRecord? b, Func<string, bool> solidModel) =>
        r.Primitive is not null || r.Teleport is not null
        || b is not null && (AccessOrderRead.CanBeUseTarget(b) || b.Model is { } m && solidModel(m));

    /// <summary>A cell view's units for comparing two arms (10R.3 item 1): each navmesh by content; each present reference
    /// (not an actor) that <paramref name="relevant"/> keeps (all when null), by its placement record's content (base,
    /// position, rotation, scale, primitive, collision layer, its door link and its lock); the base record of each such
    /// reference by content; each model file such a reference reads, by <paramref name="modelId"/> (10R.6: a file that differs
    /// is its own unit, not a difference of every reference using it). Nothing names a plugin or a folder.</summary>
    public static Dictionary<(AccessUnitKind Kind, string Key), string> Units(AccessOrderRead.View v, Func<string, string> modelId,
                                                                             Func<AccessOrderRead.ViewRef, bool>? relevant = null)
    {
        var u = new Dictionary<(AccessUnitKind, string), string>();
        foreach (var (key, g) in v.Nav.Geo) u[(AccessUnitKind.WalkingGround, key)] = AccessOrderRead.NavToken(g);
        foreach (var r in v.Refs)
        {
            if (!r.Presence.Enabled || r.Ref.RecordType == "PlacedNpc" || relevant is not null && !relevant(r)) continue;
            u[(AccessUnitKind.Solid, r.Ref.FormKey.ToString())] = RefToken(r.Ref, r.Lock);
            if (r.Base is { } b)
            {
                u[(AccessUnitKind.BaseRecord, b.Key.ToString())] = BaseToken(b);
                if (b.Model is { } m) u[(AccessUnitKind.Mesh, m.ToLowerInvariant())] = modelId(m);
            }
        }
        return u;
    }

    /// <summary>A placement record's content, positions to 0.01 u and angles to 0.0001 rad (a re-save that moves a reference by
    /// less does not change where anything stands for a check on a 16 u grid).</summary>
    public static string RefToken(PlacedRef r, AccessLockRecord? lk) => FormattableString.Invariant(
        $"{r.Base} {r.Position.X:F2},{r.Position.Y:F2},{r.Position.Z:F2} {r.Rotation.X:F4},{r.Rotation.Y:F4},{r.Rotation.Z:F4} {r.Scale:0.###} {r.Primitive} {r.CollisionLayerIndex} {r.InitiallyDisabled} {r.EnableParent} {r.EnableParentOpposite} {r.Teleport?.Door} {r.Teleport?.Arrival} {lk}");

    /// <summary>What differs between two versions of one placement: base, position (beyond 0.01 u), rotation (beyond 0.0001
    /// rad), scale, primitive, collision layer, enable state, door link, lock. Empty: the same placement to those tolerances.</summary>
    public static List<string> PlacementChanges(PlacedRef a, AccessLockRecord? la, PlacedRef b, AccessLockRecord? lb)
    {
        var f = new List<string>();
        static float D(Vec3 x, Vec3 y) => MathF.Sqrt((x.X - y.X) * (x.X - y.X) + (x.Y - y.Y) * (x.Y - y.Y) + (x.Z - y.Z) * (x.Z - y.Z));
        if (a.Base != b.Base) f.Add("base");
        if (D(a.Position, b.Position) > 0.01f) f.Add("position");
        if (D(a.Rotation, b.Rotation) > 0.0001f) f.Add("rotation");
        if (MathF.Abs(a.Scale - b.Scale) > 0.0005f) f.Add("scale");
        if (!Equals(a.Primitive, b.Primitive)) f.Add("primitive");
        if (a.CollisionLayerIndex != b.CollisionLayerIndex) f.Add("collision layer");
        if (a.InitiallyDisabled != b.InitiallyDisabled || a.EnableParent != b.EnableParent || a.EnableParentOpposite != b.EnableParentOpposite) f.Add("enable state");
        if (!Equals(a.Teleport, b.Teleport)) f.Add("door link");
        if (!Equals(la, lb)) f.Add("lock");
        return f;
    }

    /// <summary>The differing units with the placements that are the same to <see cref="PlacementChanges"/>'s tolerances left
    /// out (their tokens can still differ where a rounding boundary falls between two re-saved values).</summary>
    public static IReadOnlyList<AccessDifferingUnit> Settle(IReadOnlyList<AccessDifferingUnit> d, AccessOrderRead.View a, AccessOrderRead.View b) =>
        d.Where(u => u.Kind != AccessUnitKind.Solid || u.Baseline is null || u.Combined is null
                     || a.Of(FormKey.Factory(u.Key)) is not { } x || b.Of(FormKey.Factory(u.Key)) is not { } y
                     || PlacementChanges(x.Ref, x.Lock, y.Ref, y.Lock).Count > 0).ToList();

    public static string BaseToken(AccessBaseRecord b) =>
        $"{b.RecordType}|{b.EditorId}|{b.Model}|{b.MarkerFlag}|{b.Bounds}|" + string.Join(";", b.Markers.Select(m => $"{m.Index}:{m.Enabled}:{m.Animation}:{(int)m.Sides}:{(int)m.Disabled}"));

    /// <summary>The grid square (4096 u) a point stands in.</summary>
    public static (int X, int Y) GridOf(float x, float y) => ((int)MathF.Floor(x / 4096f), (int)MathF.Floor(y / 4096f));
}

/// <summary>One load door of an arm as the door graph takes it: the cell it stands in ("outside" for any exterior), the cell
/// it leads to, the door reference, its lock (null: none) and, for an exterior door, where it stands.</summary>
public sealed record AccessDoorEdge(string From, string To, string Door, AccessLockRecord? Lock, FormKey? World = null, (int X, int Y)? Grid = null)
{
    public const string Outside = "outside";
    /// <summary>A lock that needs a key and cannot be picked: the stored level 255 (Mutagen's RequiresKey).</summary>
    public bool KeyOnly => Lock is { Level: 255 };
}

public static class AccessDoorGraph
{
    /// <summary>The load doors of one arm: every present door with a door link in an interior cell, and every exterior one,
    /// with the cell its far door stands in (a far door no plugin places is left out).</summary>
    public static List<AccessDoorEdge> Of(AccessOrderRead read, IEnumerable<AccessOrderRead.View> interiorViews)
    {
        var edges = new List<AccessDoorEdge>();
        string Node(FormKey farDoor) => read.LastOf(farDoor) is { } l ? (l.Interior ? l.Cell.ToString() : AccessDoorEdge.Outside) : "";
        foreach (var v in interiorViews)
            foreach (var r in v.Refs)
                if (r.Ref.Teleport is { } tp && r.Presence.Enabled && Node(tp.Door) is { Length: > 0 } to)
                    edges.Add(new AccessDoorEdge(v.Cell.ToString(), to, r.Ref.FormKey.ToString(), r.Lock));
        foreach (var (k, (p, world, r)) in read.ExteriorRefs)
            if (r?.Teleport is { } tp && read.PresenceOf(k).Enabled && Node(tp.Door) is { Length: > 0 } to && to != AccessDoorEdge.Outside)
                edges.Add(new AccessDoorEdge(AccessDoorEdge.Outside, to, k.ToString(), read.LockOf(p, k), world, AccessArmCompare.GridOf(r.Position.X, r.Position.Y)));
        return edges;
    }

    /// <summary>The cells reachable from outside over the edges <paramref name="passable"/> lets through.</summary>
    public static HashSet<string> ReachableFromOutside(IEnumerable<AccessDoorEdge> edges, Func<AccessDoorEdge, bool> passable)
    {
        var adj = edges.Where(passable).GroupBy(e => e.From).ToDictionary(g => g.Key, g => g.Select(e => e.To).ToList());
        var seen = new HashSet<string> { AccessDoorEdge.Outside };
        var q = new Queue<string>(); q.Enqueue(AccessDoorEdge.Outside);
        while (q.Count > 0)
            foreach (var n in adj.GetValueOrDefault(q.Dequeue()) ?? [])
                if (seen.Add(n)) q.Enqueue(n);
        seen.Remove(AccessDoorEdge.Outside);
        return seen;
    }
}

/// <summary>Why a cell is in the measured set (10R.3).</summary>
public enum AccessMeasuredReason
{
    /// <summary>The candidate arm differs from the previous arm inside it.</summary>
    Differs,
    /// <summary>A load door of it leads outside, and the outdoor window around that door holds a differing unit.</summary>
    DoorWindow,
    /// <summary>A door of a measured cell leads into it (an upper bound: which doors are lost is the player check's measurement).</summary>
    BehindDoor,
    /// <summary>It holds a use named for an actor whose door path to it crosses a measured cell.</summary>
    NamedActorPath,
}

/// <summary>A use a package or alias names for an actor: the actor's place (a cell, or outside) and the target's cell.</summary>
public sealed record AccessNamedPath(string ActorPlace, string TargetCell);

public sealed record AccessMeasuredCell(string Cell, AccessMeasuredReason Reason, int Depth, string? Via);

/// <summary>The measured set as a closure (10R.3).</summary>
public static class AccessMeasuredSet
{
    /// <summary>The window around an exterior door: its grid square and the squares within <paramref name="radius"/>.</summary>
    public static IEnumerable<(FormKey World, int X, int Y)> Window(FormKey world, (int X, int Y) grid, int radius)
    {
        for (int dx = -radius; dx <= radius; dx++)
            for (int dy = -radius; dy <= radius; dy++)
                yield return (world, grid.X + dx, grid.Y + dy);
    }

    /// <summary>Close the measured set: start from the cells that differ; add the interiors whose load door's outdoor window holds
    /// a differing exterior square; then, until nothing is added, every cell a door of a measured cell leads into (at most
    /// <paramref name="depth"/> doors from where the following started) and every target cell of a named use whose actor's
    /// shortest door path (at most <paramref name="depth"/> doors) crosses a measured cell before it. Edges of both arms may be
    /// given; the door graph is their union.</summary>
    public static Dictionary<string, AccessMeasuredCell> Close(IEnumerable<string> differing, IReadOnlySet<(FormKey World, int X, int Y)> differingExterior,
        IReadOnlyList<AccessDoorEdge> edges, IReadOnlyList<AccessNamedPath> named, int depth, int windowRadius)
    {
        var set = new Dictionary<string, AccessMeasuredCell>(StringComparer.Ordinal);
        foreach (var c in differing) set.TryAdd(c, new AccessMeasuredCell(c, AccessMeasuredReason.Differs, 0, null));
        // 2: an exterior door into the cell, or the exterior far side of the cell's own door, with a differing square in its window
        var outdoorOf = edges.Where(e => e.From == AccessDoorEdge.Outside && e.World is not null && e.Grid is not null).ToList();
        foreach (var e in outdoorOf)
            if (!set.ContainsKey(e.To) && Window(e.World!.Value, e.Grid!.Value, windowRadius).Any(differingExterior.Contains))
                set[e.To] = new AccessMeasuredCell(e.To, AccessMeasuredReason.DoorWindow, 0, $"{e.Door} at {e.Grid}");
        var adj = edges.GroupBy(e => e.From).ToDictionary(g => g.Key, g => g.Select(e => e.To).Distinct().ToList());
        bool grew = true;
        while (grew)
        {
            grew = false;
            // 3a: behind a door of a measured cell, breadth first by depth
            var q = new Queue<string>(set.Values.Where(m => m.Depth < depth).Select(m => m.Cell));
            while (q.Count > 0)
            {
                var from = set[q.Dequeue()];
                if (from.Depth >= depth) continue;
                foreach (var to in adj.GetValueOrDefault(from.Cell) ?? [])
                    if (to != AccessDoorEdge.Outside && !set.ContainsKey(to))
                    {
                        set[to] = new AccessMeasuredCell(to, AccessMeasuredReason.BehindDoor, from.Depth + 1, from.Cell);
                        q.Enqueue(to); grew = true;
                    }
            }
            // 3b: a named actor's shortest door path crosses a measured cell before the target
            foreach (var n in named)
            {
                if (set.ContainsKey(n.TargetCell) || ShortestPath(adj, n.ActorPlace, n.TargetCell, depth) is not { } path) continue;
                var crossed = path.Take(path.Count - 1).FirstOrDefault(set.ContainsKey);
                if (crossed is null) continue;
                set[n.TargetCell] = new AccessMeasuredCell(n.TargetCell, AccessMeasuredReason.NamedActorPath, Math.Min(depth, set[crossed].Depth + 1), crossed);
                grew = true;
            }
        }
        return set;
    }

    /// <summary>The shortest door path from one place to a cell (both ends included), at most <paramref name="depth"/> doors;
    /// null when there is none that short. Ties go to the first edge in the given order.</summary>
    public static List<string>? ShortestPath(IReadOnlyDictionary<string, List<string>> adj, string from, string to, int depth)
    {
        if (from == to) return [from];
        var prev = new Dictionary<string, string>(StringComparer.Ordinal) { [from] = "" };
        var frontier = new List<string> { from };
        for (int d = 0; d < depth && frontier.Count > 0; d++)
        {
            var next = new List<string>();
            foreach (var n in frontier)
                foreach (var m in adj.GetValueOrDefault(n) ?? [])
                {
                    if (!prev.TryAdd(m, n)) continue;
                    if (m == to)
                    {
                        var path = new List<string> { m };
                        for (var c = n; c != ""; c = prev[c]) path.Add(c);
                        path.Reverse(); return path;
                    }
                    next.Add(m);
                }
            frontier = next;
        }
        return null;
    }

    /// <summary>Of the cells added behind a door, those every way in from outside passes through another measured cell: the
    /// cells a lost door could cut off (the rest keep a way in that avoids the measured cells).</summary>
    public static HashSet<string> CutOffCandidates(IReadOnlyDictionary<string, AccessMeasuredCell> set, IReadOnlyList<AccessDoorEdge> edges)
    {
        var res = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in set.Values.Where(m => m.Reason == AccessMeasuredReason.BehindDoor))
        {
            var reach = AccessDoorGraph.ReachableFromOutside(edges, e => e.To == c.Cell || !set.ContainsKey(e.To));
            if (!reach.Contains(c.Cell)) res.Add(c.Cell);
        }
        return res;
    }
}

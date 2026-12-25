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

/// <summary>What a mesh holds that can change access, as the checks read it (plan 12.7): its solid collision (the triangles
/// and boxes, their placement in the model and whether the collision read was complete: <see cref="Volume"/>), the layer of
/// each (<see cref="Layers"/>), and its furniture markers (offset, heading, animation, entry points: <see cref="Markers"/>),
/// with the collision's bounds and extent. A model that could not be read keeps why and its file's hash
/// (<see cref="Why"/>), so it is never taken as unchanged. The collision filter beyond the layer is not read by the checks
/// (NifGeometry reads the layer only), so it is not here either.</summary>
public sealed record AccessMeshContent(bool Read, string Why, bool Solid, string Volume, string Layers, string Markers,
                                       float[]? Min, float[]? Max, float? Extent)
{
    /// <summary>Nothing that can change access: no solid collision and no marker (a light, an effect, a decoration).</summary>
    public bool None => Read && !Solid && Markers.Length == 0;
    public string Id => Read ? (None ? "no access content" : $"{Volume}|{Layers}|{Markers}") : $"unread|{Why}";
    /// <summary>The collision alone (volume and layers, markers left out).</summary>
    public string CollisionId => Read ? (Solid ? $"{Volume}|{Layers}" : "no collision") : $"unread|{Why}";
}

/// <summary>How a model's access content compares between two arms.</summary>
public enum AccessMeshOutcome { NoAccessContent, Identical, CollisionDiffers, LayerOnly, MarkersOnly, Unread }

/// <summary>Comparing two arms by content.</summary>
public static class AccessArmCompare
{
    /// <summary>The access content of one read model (see <see cref="AccessMeshContent"/>).</summary>
    public static AccessMeshContent ContentOf(AccessShapeRead r)
    {
        if (r.Facts is not { } f) return new AccessMeshContent(false, $"{r.ContentSha256 ?? "no file"}|{r.UnreadWhy}", true, "", "", "", null, null, null);
        using var vol = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var lay = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[4];
        var min = new[] { float.MaxValue, float.MaxValue, float.MaxValue }; var max = new[] { float.MinValue, float.MinValue, float.MinValue };
        void P(System.Numerics.Vector3 v)
        {
            foreach (var x in new[] { v.X, v.Y, v.Z }) { BitConverter.TryWriteBytes(buf, MathF.Round(x, 2)); vol.AppendData(buf); }
            min[0] = MathF.Min(min[0], v.X); min[1] = MathF.Min(min[1], v.Y); min[2] = MathF.Min(min[2], v.Z);
            max[0] = MathF.Max(max[0], v.X); max[1] = MathF.Max(max[1], v.Y); max[2] = MathF.Max(max[2], v.Z);
        }
        void L(string layer) => lay.AppendData(System.Text.Encoding.UTF8.GetBytes(layer + "\n"));
        foreach (var t in f.Triangles) { P(t.A); P(t.B); P(t.C); L(t.Layer); }
        foreach (var bx in f.Collision) { P(bx.Min); P(bx.Max); L(bx.Layer); }
        vol.AppendData(f.CollisionComplete ? [1] : [0]);
        bool solid = f.Triangles.Count > 0 || f.Collision.Count > 0;
        string markers = f.Entries.Count == 0 ? "" : string.Join(";", f.Entries.Select(e =>
            $"{e.Offset.X:F2},{e.Offset.Y:F2},{e.Offset.Z:F2} {e.Heading:F4} {e.AnimationType} {e.EntryPoints}"));
        string H(IncrementalHash h) => Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant()[..32];
        return new AccessMeshContent(true, "", solid, solid ? H(vol) : (f.CollisionComplete ? "none" : "none, incomplete"), solid ? H(lay) : "",
                                     markers, solid ? min : null, solid ? max : null, ExtentOf(r));
    }

    /// <summary>The outcome of comparing one model's access content in two arms.</summary>
    public static AccessMeshOutcome Outcome(AccessMeshContent a, AccessMeshContent b)
    {
        if (!a.Read || !b.Read) return AccessMeshOutcome.Unread;
        if (a.None && b.None) return AccessMeshOutcome.NoAccessContent;
        if (a.Id == b.Id) return AccessMeshOutcome.Identical;
        if (a.Volume != b.Volume) return AccessMeshOutcome.CollisionDiffers;
        if (a.Layers != b.Layers) return AccessMeshOutcome.LayerOnly;
        return AccessMeshOutcome.MarkersOnly;
    }

    /// <summary>How the collision bounds change from <paramref name="a"/> to <paramref name="b"/>, for counting only (plan 12.7
    /// point 2: never used to drop a change; equal bounds can hide a narrower opening, and a smaller mesh can remove a support):
    /// "equal", "shrinks", "grows by more than 25 %" / "10 %" / "5 %" / "0 %" in some axis (growth is how far the new bounds
    /// reach past the old on that axis, against the old size), or "no collision in one arm".</summary>
    public static string BoundsChange(AccessMeshContent a, AccessMeshContent b)
    {
        if (a.Min is null || a.Max is null || b.Min is null || b.Max is null) return "no collision in one arm";
        double grow = 0; bool smaller = false;
        for (int i = 0; i < 3; i++)
        {
            double size = Math.Max(a.Max[i] - a.Min[i], 1e-3);
            double outward = Math.Max(a.Min[i] - b.Min[i] - 0.01, 0) + Math.Max(b.Max[i] - a.Max[i] - 0.01, 0);
            grow = Math.Max(grow, outward / size);
            if (b.Min[i] > a.Min[i] + 0.01f || b.Max[i] < a.Max[i] - 0.01f) smaller = true;
        }
        if (grow == 0) return smaller ? "shrinks" : "equal";
        return grow > 0.25 ? "grows by more than 25 %" : grow > 0.10 ? "grows by more than 10 %" : grow > 0.05 ? "grows by more than 5 %" : "grows by more than 0 %";
    }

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

    /// <summary>A cell view's units for comparing two arms (10R.3 item 1): each navmesh by content; each present actor by its
    /// placement (a start of the uses named for it); each present reference (not an actor) that <paramref name="relevant"/>
    /// keeps (all when null), by its placement record's content (base, position, rotation, scale, primitive, collision layer,
    /// its door link and its lock); the base record of each such reference by content; each model file such a reference reads,
    /// by <paramref name="modelId"/> (10R.6: a file that differs is its own unit, not a difference of every reference using
    /// it); and each present reference's use inputs that are not in its own record (<paramref name="useInputs"/>: who names it,
    /// where its door leads). Nothing names a plugin or a folder.</summary>
    public static Dictionary<(AccessUnitKind Kind, string Key), string> Units(AccessOrderRead.View v, Func<string, string> modelId,
                                                                             Func<AccessOrderRead.ViewRef, bool>? relevant = null,
                                                                             Func<AccessOrderRead.ViewRef, string?>? useInputs = null)
    {
        var u = new Dictionary<(AccessUnitKind, string), string>();
        foreach (var (key, g) in v.Nav.Geo) u[(AccessUnitKind.WalkingGround, key)] = AccessOrderRead.NavToken(g);
        foreach (var r in v.Refs)
        {
            if (!r.Presence.Enabled) continue;
            if (r.Ref.RecordType == "PlacedNpc") { u[(AccessUnitKind.Actor, r.Ref.FormKey.ToString())] = RefToken(r.Ref, null); continue; }
            if (useInputs?.Invoke(r) is { } ui) u[(AccessUnitKind.UseInput, r.Ref.FormKey.ToString())] = ui;
            if (relevant is not null && !relevant(r)) continue;
            u[(AccessUnitKind.Solid, r.Ref.FormKey.ToString())] = RefToken(r.Ref, r.Lock);
            if (r.Base is { } b)
            {
                u[(AccessUnitKind.BaseRecord, b.Key.ToString())] = BaseToken(b);
                if (b.Model is { } m) u[(AccessUnitKind.Mesh, m.ToLowerInvariant())] = modelId(m);
            }
        }
        return u;
    }

    /// <summary>The inputs of a use that its target's own record does not carry, in one arm: the actors and packages or aliases
    /// that name it with each actor's cell (a changed task or start), and the cell its door leads to (a far door moved
    /// elsewhere). Null when there is none. A package is compared by its form key and its targets, never by its editor id (plan
    /// 13.18: a rename is not a change, a switch to another package of the same name is); its schedule and conditions are not
    /// read.</summary>
    public static Func<AccessOrderRead.ViewRef, string?> UseInputs(AccessOrderRead read,
        IReadOnlyDictionary<FormKey, List<(FormKey? Actor, string Origin, FormKey? ActorCell, bool ActorInterior, FormKey? Package)>> named,
        AccessOrderRead.PluginSet? set = null) => r =>
    {
        var parts = new List<string>();
        if (NamedToken(named, r.Ref.FormKey) is { } token) parts.Add(token);
        if (r.Ref.Teleport is { } tp)
            parts.Add("leads to " + (read.DoorLastOf(tp.Door, set) is { } d ? (d.Interior ? d.Cell.ToString() : "outside") : "no placed door"));
        return parts.Count == 0 ? null : string.Join(" ", parts);
    };

    /// <summary>Who names a reference for a use, as <see cref="UseInputs"/> compares it (null: nobody).</summary>
    public static string? NamedToken(IReadOnlyDictionary<FormKey, List<(FormKey? Actor, string Origin, FormKey? ActorCell, bool ActorInterior, FormKey? Package)>> named, FormKey reference) =>
        named.TryGetValue(reference, out var l)
            ? "named " + string.Join("; ", l.Select(n => $"{n.Actor}|{n.Package?.ToString() ?? n.Origin}|{(n.ActorInterior ? n.ActorCell?.ToString() : n.ActorCell is null ? "not placed" : "outside")}").Order(StringComparer.Ordinal))
            : null;

    /// <summary>When a reference's presence differs between two arms, the record that makes the difference: the reference
    /// itself when its own record differs (or only one arm places it), else the first record up its enable chain in the
    /// candidate arm that differs, so an unchanged child is charged to the plugin that changed its parent, never to its own.
    /// Returns that record and the candidate arm's plugin index holding its winning version (-1: none places it there); null
    /// when no record on the chain differs (the difference is not in the records read).</summary>
    public static (FormKey Record, int Plugin)? PresenceCause(AccessOrderRead previous, AccessOrderRead candidate, FormKey reference)
    {
        var k = reference;
        var seen = new HashSet<FormKey>();
        while (seen.Add(k))
        {
            var a = previous.RefOf(k); var b = candidate.RefOf(k);
            if (a is null || b is null) return (k, b?.P ?? candidate.LastOf(k)?.P ?? -1);
            if (RefToken(a.Value.R, null) != RefToken(b.Value.R, null)) return (k, b.Value.P);
            if (b.Value.R.EnableParent is not { } parent) return null;
            k = parent;
        }
        return null;
    }

    /// <summary>How far a placed reference reaches from its origin (u): a primitive's stated bounds, else the model's collision
    /// extent, else the base record's object bounds, times the reference's scale; 0 when none is known.</summary>
    public static float Reach(PlacedRef r, AccessBaseRecord? b, float? modelExtent)
    {
        float s = r.Scale > 0 ? r.Scale : 1;
        if (r.Primitive is { } p) return new System.Numerics.Vector3(p.Bounds.X, p.Bounds.Y, p.Bounds.Z).Length() * s;
        if (modelExtent is { } m) return m * s;
        if (b?.Bounds is { } bb) return MathF.Max(bb.Min.Length(), bb.Max.Length()) * s;
        return 0;
    }

    /// <summary>A model's collision extent: the farthest collision vertex or box corner from its origin (null: not read).</summary>
    public static float? ExtentOf(AccessShapeRead r)
    {
        if (r.Facts is not { } f) return null;
        float m = 0;
        foreach (var t in f.Triangles) m = MathF.Max(m, MathF.Max(t.A.Length(), MathF.Max(t.B.Length(), t.C.Length())));
        foreach (var bx in f.Collision) m = MathF.Max(m, MathF.Max(bx.Min.Length(), bx.Max.Length()));
        return m;
    }

    /// <summary>One exterior reference as one arm holds it, for the window comparison: its worldspace, record, effective
    /// presence (its enable chain read in that arm), lock, base, and the base's content with its model's content id.</summary>
    public sealed record ExteriorVersion(FormKey World, PlacedRef R, bool Present, AccessLockRecord? Lock, AccessBaseRecord? Base, string BaseToken)
    {
        public string Token => $"{World} {Present} {RefToken(R, Lock)}|{BaseToken}";
    }

    /// <summary>The exterior references of one arm whose origin stands within <paramref name="margin"/> squares of a window
    /// square, as <see cref="ExteriorVersion"/>s.</summary>
    public static Dictionary<FormKey, ExteriorVersion> ExteriorVersions(AccessOrderRead read, IReadOnlySet<(FormKey World, int X, int Y)> squares,
                                                                         int margin, Func<string, string> modelId)
    {
        var near = new HashSet<(FormKey, int, int)>();
        foreach (var (w, x, y) in squares) for (int dx = -margin; dx <= margin; dx++) for (int dy = -margin; dy <= margin; dy++) near.Add((w, x + dx, y + dy));
        var baseTok = new Dictionary<FormKey, (AccessBaseRecord?, string)>();
        var res = new Dictionary<FormKey, ExteriorVersion>();
        foreach (var (k, (p, world, r)) in read.ExteriorRefs)
        {
            if (r is null) continue;
            var g = GridOf(r.Position.X, r.Position.Y);
            if (!near.Contains((world, g.X, g.Y))) continue;
            (AccessBaseRecord? b, string bt) = (null, "");
            if (r.Base is { } bk)
            {
                if (!baseTok.TryGetValue(bk, out var hit))
                {
                    var rec = read.BaseIn(bk, read.Combined);
                    hit = baseTok[bk] = (rec, rec is null ? "-" : BaseToken(rec) + (rec.Model is { } m ? "|" + modelId(m) : ""));
                }
                (b, bt) = hit;
            }
            res[k] = new ExteriorVersion(world, r, read.PresenceOf(k).Enabled, read.LockOf(p, k), b, bt);
        }
        return res;
    }

    /// <summary>The window squares where two arms' exterior references differ, with the number of differing references in each:
    /// a reference differs when its record, worldspace, effective presence, lock, base or model differs; it is counted in
    /// every window square it reaches in either arm (<paramref name="shape"/> gives a model's collision and extent per arm:
    /// false for the previous, true for the candidate), so a large obstacle whose origin stands outside a window, and both the
    /// old and the new place of a moved one, count. A reference that matters to access in neither arm is left out. A reach is
    /// taken up to <paramref name="maxReach"/> u.</summary>
    public static Dictionary<(FormKey World, int X, int Y), int> ExteriorDiff(IReadOnlyDictionary<FormKey, ExteriorVersion> a, IReadOnlyDictionary<FormKey, ExteriorVersion> b,
        Func<string, bool, (bool Solid, float? Extent)> shape, IReadOnlySet<(FormKey World, int X, int Y)> squares, float maxReach = 2 * 4096f)
    {
        var res = new Dictionary<(FormKey, int, int), int>();
        foreach (var k in a.Keys.Union(b.Keys))
        {
            var va = a.GetValueOrDefault(k); var vb = b.GetValueOrDefault(k);
            if (va?.Token == vb?.Token) continue;
            var hit = new HashSet<(FormKey, int, int)>();
            foreach (var (v, side) in new[] { (va, false), (vb, true) })
            {
                if (v is null || !v.Present) continue;
                if (!Relevant(v.R, v.Base, m => shape(m, side).Solid)) continue;
                float reach = MathF.Min(maxReach, Reach(v.R, v.Base, v.Base?.Model is { } m ? shape(m, side).Extent : null));
                foreach (var sq in SquaresOf(v.World, v.R.Position, reach)) if (squares.Contains(sq)) hit.Add(sq);
            }
            foreach (var sq in hit) res[sq] = res.GetValueOrDefault(sq) + 1;
        }
        return res;
    }

    /// <summary>The exterior squares a reference reaching <paramref name="reach"/> u from its origin touches.</summary>
    public static IEnumerable<(FormKey World, int X, int Y)> SquaresOf(FormKey world, Vec3 at, float reach)
    {
        var lo = GridOf(at.X - reach, at.Y - reach); var hi = GridOf(at.X + reach, at.Y + reach);
        for (int x = lo.X; x <= hi.X; x++)
            for (int y = lo.Y; y <= hi.Y; y++)
                yield return (world, x, y);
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
/// it leads to, the door reference, its lock (null: none), for an exterior door where it stands (for a door out of an
/// interior, where its far door stands outside), and the arm it was read from (empty: not stated).</summary>
public sealed record AccessDoorEdge(string From, string To, string Door, AccessLockRecord? Lock, FormKey? World = null, (int X, int Y)? Grid = null,
                                    string Arm = "")
{
    public const string Outside = "outside";
    /// <summary>A lock that needs a key and cannot be picked: the stored level 255 (Mutagen's RequiresKey).</summary>
    public bool KeyOnly => Lock is { Level: 255 };
}

public static class AccessDoorGraph
{
    /// <summary>Whether a load door can bring anyone in: it is there when the room loads, or its enable chain could not be read to
    /// its end (a parent no plugin places, or a loop), which leaves it a possible way in and never a door that is not there.</summary>
    public static bool MayBeThere(EnableResolution presence) => presence.Enabled || !presence.Resolved;

    /// <summary>The load doors of one arm: every door with a door link in an interior cell that is there or may be (<see cref="MayBeThere"/>), and every exterior one,
    /// with the cell its far door stands in (a far door no plugin places is left out), each labelled with <paramref name="arm"/>.</summary>
    public static List<AccessDoorEdge> Of(AccessOrderRead read, IEnumerable<AccessOrderRead.View> interiorViews, string arm = "")
    {
        var edges = new List<AccessDoorEdge>();
        string Node(FormKey farDoor) => read.LastOf(farDoor) is { } l ? (l.Interior ? l.Cell.ToString() : AccessDoorEdge.Outside) : "";
        foreach (var v in interiorViews)
            foreach (var r in v.Refs)
                if (r.Ref.Teleport is { } tp && MayBeThere(r.Presence) && Node(tp.Door) is { Length: > 0 } to)
                {
                    // a door out of an interior carries where its far door stands outside (the place the walk comes out)
                    FormKey? w = null; (int, int)? g = null;
                    if (to == AccessDoorEdge.Outside && read.ExteriorRefs.TryGetValue(tp.Door, out var far) && far.R is { } fr)
                    { w = far.World; g = AccessArmCompare.GridOf(fr.Position.X, fr.Position.Y); }
                    edges.Add(new AccessDoorEdge(v.Cell.ToString(), to, r.Ref.FormKey.ToString(), r.Lock, w, g, arm));
                }
        foreach (var (k, (p, world, r)) in read.ExteriorRefs)
            if (r?.Teleport is { } tp && MayBeThere(read.PresenceOf(k)) && Node(tp.Door) is { Length: > 0 } to && to != AccessDoorEdge.Outside)
                edges.Add(new AccessDoorEdge(AccessDoorEdge.Outside, to, k.ToString(), read.LockOf(p, k), world, AccessArmCompare.GridOf(r.Position.X, r.Position.Y), arm));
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
    /// <summary>The candidate arm differs from the previous arm inside it (a placement, a base, a model file, walking ground,
    /// an actor, or an input of a use: who names it, where a door of it leads).</summary>
    Differs,
    /// <summary>A load door of it leads outside, and the outdoor window around that door (in either arm) holds a differing unit.</summary>
    DoorWindow,
    /// <summary>A door of a measured cell leads into it (an upper bound: which doors are lost is the player check's measurement).</summary>
    BehindDoor,
    /// <summary>It holds a use named for an actor with a door path to it, within the depth, that passes a measured cell.</summary>
    NamedActorPath,
    /// <summary>The arms differ in the files a movement setup is read from, so every use's movement input changed.</summary>
    MovementSetup,
}

/// <summary>A use a package or alias names for an actor: the actor's place (a cell, or outside) and the target's cell.</summary>
public sealed record AccessNamedPath(string ActorPlace, string TargetCell);

/// <summary>One link by which a cell joined the measured set: the measured cell (or "outside") it was reached from, the door
/// or the named path, and the arms whose door graph holds that link ("+"-joined; empty when not stated).</summary>
public sealed record AccessMeasuredLink(string From, string Door, string Arms);

/// <summary>A measured cell: why, at which depth (doors from a cell measured for its own reason), and every link that reaches
/// it at that depth (all predecessors, not one).</summary>
public sealed record AccessMeasuredCell(string Cell, AccessMeasuredReason Reason, int Depth, IReadOnlyList<AccessMeasuredLink> Via);

/// <summary>A continuation the closure did not follow because of the depth limit: from a cell at the limit through a door to a
/// cell outside the set, or a named actor's path to its target that is longer than the limit.</summary>
public sealed record AccessDepthLimit(string From, string To, string Door, string Arms, string What);

/// <summary>The closure: the cells, the continuations left at the depth limit, and the cells that join only by chaining a link
/// of one arm onto a link of the other (neither arm's door graph alone reaches them).</summary>
public sealed record AccessClosure(Dictionary<string, AccessMeasuredCell> Cells, IReadOnlyList<AccessDepthLimit> Unvisited, IReadOnlySet<string> CrossArmOnly);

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

    /// <summary>The cells of <see cref="CloseFull"/>.</summary>
    public static Dictionary<string, AccessMeasuredCell> Close(IEnumerable<string> differing, IReadOnlySet<(FormKey World, int X, int Y)> differingExterior,
        IReadOnlyList<AccessDoorEdge> edges, IReadOnlyList<AccessNamedPath> named, int depth, int windowRadius) =>
        CloseFull(differing, differingExterior, edges, named, depth, windowRadius).Cells;

    /// <summary>Close the measured set. Seeds: the cells that differ, and the interiors an exterior door of either arm leads into
    /// whose window holds a differing square (every door record is taken, so a door that moved brings both its windows). Then,
    /// to a fixed point: a cell behind a door of a measured cell, at one more than that cell's depth when that is within
    /// <paramref name="depth"/>; and the target cell of a named use when some measured cell M lies on a door walk from the
    /// actor's place to the target of at most <paramref name="depth"/> doors that visits no place twice (outside is one place, so
    /// a cell whose only door is to outside lies on no such walk unless the actor or the target is in it; every such walk
    /// counts, whatever the edge order). Each cell keeps its least
    /// depth and every link reaching it at that depth; a better depth found later replaces it and is carried on. The door graph
    /// is the union of the arms' edges; the cells that only a chain across the two arms reaches are listed, and so is every
    /// continuation left at the depth limit. The result does not depend on the order of the inputs.</summary>
    public static AccessClosure CloseFull(IEnumerable<string> differing, IReadOnlySet<(FormKey World, int X, int Y)> differingExterior,
        IReadOnlyList<AccessDoorEdge> edges, IReadOnlyList<AccessNamedPath> named, int depth, int windowRadius, bool perArm = true)
    {
        var seeds = differing.Distinct().Order(StringComparer.Ordinal).ToList();
        // one link per (from, to, door), with the arms that hold it
        var links = edges.GroupBy(e => (e.From, e.To, e.Door))
                         .Select(g => (g.Key.From, g.Key.To, g.Key.Door, Arms: string.Join("+", g.Select(e => e.Arm).Where(a => a.Length > 0).Distinct().Order(StringComparer.Ordinal))))
                         .OrderBy(l => l.From, StringComparer.Ordinal).ThenBy(l => l.To, StringComparer.Ordinal).ThenBy(l => l.Door, StringComparer.Ordinal).ToList();
        var adj = links.GroupBy(l => l.From).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var radj = links.GroupBy(l => l.To).ToDictionary(g => g.Key, g => g.Select(l => l.From).Distinct().ToList(), StringComparer.Ordinal);
        var fwdAdj = links.GroupBy(l => l.From).ToDictionary(g => g.Key, g => g.Select(l => l.To).Distinct().ToList(), StringComparer.Ordinal);

        var best = new Dictionary<string, (int Depth, AccessMeasuredReason Reason, SortedSet<AccessMeasuredLink> Via)>(StringComparer.Ordinal);
        static SortedSet<AccessMeasuredLink> NewVia() => new(Comparer<AccessMeasuredLink>.Create((a, b) =>
            string.CompareOrdinal($"{a.From}\n{a.Door}\n{a.Arms}", $"{b.From}\n{b.Door}\n{b.Arms}")));
        foreach (var c in seeds) best[c] = (0, AccessMeasuredReason.Differs, NewVia());
        // 2: windows of every exterior door record of either arm
        foreach (var e in edges.Where(e => e.From == AccessDoorEdge.Outside && e.World is not null && e.Grid is not null)
                               .OrderBy(e => e.To, StringComparer.Ordinal).ThenBy(e => e.Door, StringComparer.Ordinal))
        {
            if (!Window(e.World!.Value, e.Grid!.Value, windowRadius).Any(differingExterior.Contains)) continue;
            if (best.TryGetValue(e.To, out var b) && b.Reason == AccessMeasuredReason.Differs) continue;
            if (!best.ContainsKey(e.To)) best[e.To] = (0, AccessMeasuredReason.DoorWindow, NewVia());
            best[e.To].Via.Add(new AccessMeasuredLink(AccessDoorEdge.Outside, $"{e.Door} at {e.World}:{e.Grid}", e.Arm));
        }
        var namedSorted = named.Distinct().OrderBy(n => n.ActorPlace, StringComparer.Ordinal).ThenBy(n => n.TargetCell, StringComparer.Ordinal).ToList();
        bool Offer(string cell, int d, AccessMeasuredReason reason, AccessMeasuredLink link)
        {
            if (best.TryGetValue(cell, out var b))
            {
                if (d > b.Depth) return false;
                if (d == b.Depth) return b.Reason == reason && b.Via.Add(link);
            }
            var via = NewVia(); via.Add(link);
            best[cell] = (d, reason, via);
            return true;
        }
        // the cells on some simple door walk (no place twice: outside is one place, so a walk does not leave a cell's only door
        // and come back in) of at most `depth` doors from each named actor's place to its target, with the fewest doors left
        // from each to the target on such a walk; fixed before the fixpoint, so the edge order cannot change it
        var namedOn = new List<(AccessNamedPath N, Dictionary<string, int> On)>();
        var capped = new List<AccessNamedPath>();
        foreach (var n in namedSorted)
        {
            var on = OnSimpleWalks(fwdAdj, radj, n.ActorPlace, n.TargetCell, depth, out bool cut);
            if (cut) capped.Add(n);
            if (on.Count > 0) namedOn.Add((n, on));
        }
        bool grew = true;
        while (grew)
        {
            grew = false;
            // 3a: behind a door of a measured cell
            foreach (var u in best.Keys.Order(StringComparer.Ordinal).ToList())
            {
                int du = best[u].Depth;
                if (du >= depth) continue;
                foreach (var l in adj.GetValueOrDefault(u) ?? [])
                    if (l.To != AccessDoorEdge.Outside && Offer(l.To, du + 1, AccessMeasuredReason.BehindDoor, new AccessMeasuredLink(u, l.Door, l.Arms)))
                        grew = true;
            }
            // 3b: a named actor's door walk of at most `depth` doors passes a measured cell before the target
            foreach (var (n, on) in namedOn)
                foreach (var (m, r) in on)
                {
                    if (!best.TryGetValue(m, out var bm)) continue;
                    if (Offer(n.TargetCell, Math.Min(depth, bm.Depth + r), AccessMeasuredReason.NamedActorPath,
                              new AccessMeasuredLink(m, $"named path from {n.ActorPlace}", ""))) grew = true;
                }
        }
        var cells = best.ToDictionary(p => p.Key, p => new AccessMeasuredCell(p.Key, p.Value.Reason, p.Value.Depth, p.Value.Via.ToList()), StringComparer.Ordinal);
        // what the depth limit left: doors out of a cell at the limit into a cell outside the set, and named paths too long
        var unvisited = new List<AccessDepthLimit>();
        foreach (var (u, m) in cells.OrderBy(p => p.Key, StringComparer.Ordinal))
            if (m.Depth >= depth)
                foreach (var l in adj.GetValueOrDefault(u) ?? [])
                    if (l.To != AccessDoorEdge.Outside && !cells.ContainsKey(l.To))
                        unvisited.Add(new AccessDepthLimit(u, l.To, l.Door, l.Arms, "a door past the depth limit, not followed"));
        foreach (var n in namedSorted)
        {
            if (cells.ContainsKey(n.TargetCell)) continue;
            var fwd = Bounded(fwdAdj, n.ActorPlace, depth);
            if (fwd.ContainsKey(n.TargetCell)) continue;
            // the frontier the search stopped at: places `depth` doors away with doors not followed. Whether a longer walk
            // reaches the target is not known; none within the limit does.
            var frontier = fwd.Where(p => p.Value == depth && (fwdAdj.GetValueOrDefault(p.Key) ?? []).Any(t => !fwd.ContainsKey(t)))
                              .Select(p => p.Key).Order(StringComparer.Ordinal).ToList();
            if (frontier.Count > 0)
                unvisited.Add(new AccessDepthLimit(n.ActorPlace, n.TargetCell, "", "",
                    $"no door walk of at most {depth} doors from the named actor's place reaches its target; the search stopped at {frontier.Count} place(s) {depth} doors away "
                    + $"({string.Join(", ", frontier.Take(5))}{(frontier.Count > 5 ? ", ..." : "")}) whose further doors were not followed, so whether a longer walk reaches it is not known"));
        }
        foreach (var n in capped)
            unvisited.Add(new AccessDepthLimit(n.ActorPlace, n.TargetCell, "", "", "a named actor's walks to its target are too many to follow; the ones past the first 200,000 steps were not followed"));
        // cells only a chain across the two arms reaches
        var cross = new HashSet<string>(StringComparer.Ordinal);
        var arms = edges.Select(e => e.Arm).Where(a => a.Length > 0).Distinct().ToList();
        if (perArm && arms.Count > 1)
        {
            var single = new HashSet<string>(StringComparer.Ordinal);
            foreach (var arm in arms)
                single.UnionWith(CloseFull(seeds, differingExterior, edges.Where(e => e.Arm == arm).ToList(), named, depth, windowRadius, perArm: false).Cells.Keys);
            cross.UnionWith(cells.Keys.Where(c => !single.Contains(c)));
        }
        return new AccessClosure(cells, unvisited, cross);
    }

    /// <summary>Every place on a simple walk (no place twice) of at most <paramref name="depth"/> doors from
    /// <paramref name="from"/> to <paramref name="to"/>, the target left out, with the fewest doors from it to the target along
    /// such a walk. A walk is pruned when the reverse distance shows the target cannot be reached in the doors left; after
    /// 200,000 steps the search stops and <paramref name="cut"/> says so.</summary>
    public static Dictionary<string, int> OnSimpleWalks(IReadOnlyDictionary<string, List<string>> adj, IReadOnlyDictionary<string, List<string>> radj,
                                                        string from, string to, int depth, out bool cut)
    {
        var res = new Dictionary<string, int>(StringComparer.Ordinal);
        cut = false;
        if (from == to) return res;
        var rev = Bounded(radj, to, depth);
        if (!rev.TryGetValue(from, out var d0) || d0 > depth) return res;
        var path = new List<string> { from };
        var onPath = new HashSet<string>(StringComparer.Ordinal) { from };
        int steps = 0; bool stop = false;
        void Walk(string at, int left)
        {
            if (stop) return;
            foreach (var next in (adj.GetValueOrDefault(at) ?? []).Order(StringComparer.Ordinal))
            {
                if (++steps > 200_000) { stop = true; return; }
                if (next == to)
                {
                    for (int i = 0; i < path.Count; i++)
                    {
                        int r = path.Count - i;
                        if (!res.TryGetValue(path[i], out var old) || r < old) res[path[i]] = r;
                    }
                    continue;
                }
                if (left <= 1 || onPath.Contains(next) || !rev.TryGetValue(next, out var rn) || rn > left - 1) continue;
                path.Add(next); onPath.Add(next);
                Walk(next, left - 1);
                path.RemoveAt(path.Count - 1); onPath.Remove(next);
            }
        }
        Walk(from, depth);
        cut = stop;
        return res;
    }

    /// <summary>Door distance from <paramref name="from"/> to every place within <paramref name="depth"/> doors over
    /// <paramref name="adj"/> (forward or reverse), the start at 0.</summary>
    public static Dictionary<string, int> Bounded(IReadOnlyDictionary<string, List<string>> adj, string from, int depth)
    {
        var dist = new Dictionary<string, int>(StringComparer.Ordinal) { [from] = 0 };
        var frontier = new List<string> { from };
        for (int d = 1; d <= depth && frontier.Count > 0; d++)
        {
            var next = new List<string>();
            foreach (var n in frontier)
                foreach (var m in adj.GetValueOrDefault(n) ?? [])
                    if (dist.TryAdd(m, d)) next.Add(m);
            frontier = next;
        }
        return dist;
    }

    /// <summary>The shortest door path from one place to a cell (both ends included), at most <paramref name="depth"/> doors;
    /// null when there is none that short. Ties go to the first edge in the given order (one path only: the closure does not use it).</summary>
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

    /// <summary>The measured cells a cell's links lead back to, transitively (every predecessor route, not one).</summary>
    /// <summary>Every measured cell from which <paramref name="cell"/> can be reached inside the measured set, over every door
    /// of either arm between measured cells and every named-path link, by any walk (not only the shortest): the cells whose
    /// changes can reach a use in <paramref name="cell"/>. This is the set the census counts candidates over.</summary>
    /// The cells on every named actor's walk to a target (<paramref name="walks"/>) count for that target whatever brought them
    /// into the set: a target's own change does not hide the walk (Home, outside, Inn keeps Home when the Inn changed too).
    public static HashSet<string> Contributors(IReadOnlyDictionary<string, AccessMeasuredCell> set, IReadOnlyList<AccessDoorEdge> edges, string cell,
                                               IReadOnlyList<AccessNamedDependency>? walks = null)
    {
        var into = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        void Link(string from, string to) { if (from != to && set.ContainsKey(from) && set.ContainsKey(to)) (into.TryGetValue(to, out var l) ? l : into[to] = new()).Add(from); }
        foreach (var e in edges) Link(e.From, e.To);
        foreach (var (c, m) in set) foreach (var l in m.Via) Link(l.From, c);
        foreach (var w in walks ?? []) foreach (var c in w.Cells) Link(c, w.Path.TargetCell);
        var seen = new HashSet<string>(StringComparer.Ordinal) { cell };
        var stack = new Stack<string>(); stack.Push(cell);
        while (stack.Count > 0)
            foreach (var f in into.GetValueOrDefault(stack.Pop()) ?? [])
                if (seen.Add(f)) stack.Push(f);
        seen.Remove(cell);
        return seen;
    }

    /// <summary>The cells on the least-depth links into <paramref name="cell"/>, followed back: an estimate that leaves out
    /// every contributor reached only by a longer walk (see <see cref="Contributors"/>). A minimum-depth result is never used
    /// to invalidate or reuse a cache entry, to decide a repair, or to prune a longer route.</summary>
    public static HashSet<string> Ancestors(IReadOnlyDictionary<string, AccessMeasuredCell> set, string cell)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { cell };
        var stack = new Stack<string>(); stack.Push(cell);
        while (stack.Count > 0)
            if (set.TryGetValue(stack.Pop(), out var m))
                foreach (var l in m.Via)
                    if (set.ContainsKey(l.From) && seen.Add(l.From)) stack.Push(l.From);
        seen.Remove(cell);
        return seen;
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

/// <summary>What one named actor's use depends on in one setup (an arm), kept whatever brought any cell into the measured set:
/// the actor, every cell on every simple door walk of at most the depth from the actor's place to the target, every door those
/// walks use, and the outdoor squares around each place a walk crosses the outside (where it comes out and where it goes in).
/// <see cref="Withheld"/> names each walk that could not be followed and where it stopped; a result that depends on such a walk
/// is withheld, and the dependency is kept all the same. This is the input a later reuse key takes
/// (<see cref="AccessNamedWalks.ReuseInput"/>).</summary>
/// <summary>One outdoor leg the route search proved: every outdoor square the route crossed, in the order it crossed them.</summary>
public sealed record AccessOutdoorLeg(IReadOnlyList<(FormKey World, int X, int Y)> Crossed);

public sealed record AccessNamedDependency(string Setup, string Actor, AccessNamedPath Path, IReadOnlyList<string> Cells, IReadOnlyList<string> Doors,
                                           IReadOnlyList<(FormKey World, int X, int Y)> OutdoorSquares, IReadOnlyList<string> Withheld, int Walks)
{
    public bool IsWithheld => Withheld.Count > 0;
}

/// <summary>The named actors' walks of one setup (13.4). The census does not measure outdoor reach, so a walk that crosses the
/// outside is followed only where <c>outdoorProved</c> proves that leg for that exact pair of doors (the door the walk comes out
/// by, or null when the actor itself stands outside, and the door it goes in by); a proof for one pair is never lent to another.</summary>
public static class AccessNamedWalks
{
    /// <summary>The 13.11 (4) shape: the outdoor route search answers each leg (the door the walk comes out by, or null when the
    /// actor stands outside, and the door it goes in by) with the leg it proved, carrying the squares that route crossed, or null
    /// when no route is proved. The crossed squares are the leg's own dependency list. Not yet taken into the dependency (the
    /// reuse input is a later turn of stage S2): this overload follows the proved legs exactly as the yes-or-no form does.</summary>
    public static AccessNamedDependency Of(string setup, string actor, AccessNamedPath n, IReadOnlyList<AccessDoorEdge> setupEdges, int depth, int windowRadius,
                                           Func<AccessDoorEdge?, AccessDoorEdge, AccessOutdoorLeg?> outdoorRoute) =>
        Of(setup, actor, n, setupEdges, depth, windowRadius, (exit, entry) => outdoorRoute(exit, entry) is not null);

    public static AccessNamedDependency Of(string setup, string actor, AccessNamedPath n, IReadOnlyList<AccessDoorEdge> setupEdges, int depth, int windowRadius,
                                           Func<AccessDoorEdge?, AccessDoorEdge, bool>? outdoorProved = null)
    {
        var adj = setupEdges.GroupBy(e => e.From, StringComparer.Ordinal)
                            .ToDictionary(g => g.Key, g => g.OrderBy(e => e.To, StringComparer.Ordinal).ThenBy(e => e.Door, StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        var radj = setupEdges.GroupBy(e => e.To, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(e => e.From).Distinct().ToList(), StringComparer.Ordinal);
        var rev = AccessMeasuredSet.Bounded(radj, n.TargetCell, depth);
        var cells = new SortedSet<string>(StringComparer.Ordinal);
        var doors = new SortedSet<string>(StringComparer.Ordinal);
        var squares = new HashSet<(FormKey, int, int)>();
        var withheld = new SortedSet<string>(StringComparer.Ordinal);
        int walks = 0, steps = 0; bool stop = false;
        var legs = new List<AccessDoorEdge>();
        var onPath = new HashSet<string>(StringComparer.Ordinal) { n.ActorPlace };
        string Place(AccessDoorEdge e) => e.World is { } w && e.Grid is { } g ? $"{e.Door} at {w}:{g.X},{g.Y}" : $"{e.Door} (where it stands outside is not read)";
        void Square(AccessDoorEdge e) { if (e.World is { } w && e.Grid is { } g) squares.UnionWith(AccessMeasuredSet.Window(w, g, windowRadius)); }
        void Found()
        {
            walks++;
            string? stopped = null;
            for (int i = 0; i < legs.Count; i++)
            {
                var e = legs[i]; doors.Add(e.Door);
                if (e.From != AccessDoorEdge.Outside) cells.Add(e.From);
                if (e.To != AccessDoorEdge.Outside) cells.Add(e.To);
                if (e.From != AccessDoorEdge.Outside) continue;
                // an outdoor leg: from the door before it (or the actor's own outdoor place) to this door
                AccessDoorEdge? exit = i > 0 ? legs[i - 1] : null;
                if (exit is not null) Square(exit);
                Square(e);
                if (stopped is null && outdoorProved?.Invoke(exit, e) != true)
                    stopped = exit is null
                        ? $"it starts outside and would go in by door {Place(e)}; no outdoor route from the actor's place to that door is proved"
                        : $"it comes out by door {Place(exit)} and would go in by door {Place(e)}; no outdoor route between them is proved";
            }
            if (stopped is not null)
                withheld.Add($"{actor}'s walk {string.Join(" > ", legs.Select(l => l.From).Append(n.TargetCell))} was not followed: {stopped}");
        }
        void Walk(string at, int left)
        {
            if (stop) return;
            foreach (var e in adj.GetValueOrDefault(at) ?? [])
            {
                if (++steps > 200_000) { stop = true; return; }
                legs.Add(e);
                if (e.To == n.TargetCell) Found();
                else if (left > 1 && !onPath.Contains(e.To) && rev.TryGetValue(e.To, out var rn) && rn <= left - 1)
                {
                    onPath.Add(e.To);
                    Walk(e.To, left - 1);
                    onPath.Remove(e.To);
                }
                legs.RemoveAt(legs.Count - 1);
            }
        }
        if (n.ActorPlace != AccessDoorEdge.Outside) cells.Add(n.ActorPlace);
        cells.Add(n.TargetCell);
        if (n.ActorPlace != n.TargetCell) Walk(n.ActorPlace, depth);
        if (stop) withheld.Add($"{actor}'s walks from {n.ActorPlace} to {n.TargetCell} are too many to follow; the ones past the first 200,000 steps were not followed");
        if (n.ActorPlace != n.TargetCell && walks == 0)
            withheld.Add($"{actor}'s walk from {n.ActorPlace} to {n.TargetCell} was not followed: no door walk of at most {depth} doors reaches the target");
        return new AccessNamedDependency(setup, actor, n, cells.ToList(), doors.ToList(),
            squares.OrderBy(q => q.Item1.ToString(), StringComparer.Ordinal).ThenBy(q => q.Item2).ThenBy(q => q.Item3).ToList(), withheld.ToList(), walks);
    }

    /// <summary>The reuse input of a named use: a hash over its setup, actor, target, and the current content token of every cell,
    /// door and outdoor square it depends on. Any change to any of them changes it, so a saved answer is refused.</summary>
    public static string ReuseInput(AccessNamedDependency d, Func<string, string> cellToken, Func<string, string> doorToken,
                                    Func<(FormKey World, int X, int Y), string> squareToken)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(d.Setup).Append('\n').Append(d.Actor).Append('\n').Append(d.Path.ActorPlace).Append('\n').Append(d.Path.TargetCell).Append('\n');
        foreach (var c in d.Cells) sb.Append("cell ").Append(c).Append('=').Append(cellToken(c)).Append('\n');
        foreach (var x in d.Doors) sb.Append("door ").Append(x).Append('=').Append(doorToken(x)).Append('\n');
        foreach (var q in d.OutdoorSquares) sb.Append("square ").Append(q.ToString()).Append('=').Append(squareToken(q)).Append('\n');
        if (d.IsWithheld) sb.Append("withheld\n");
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sb.ToString())));
    }
}

/// <summary>One synthesised arm of 10R.1 as lists: its plugins and mod folders in the candidate arm's load order and priority,
/// the selected mods it carries (with the selected masters they need), or why it cannot be built.</summary>
public sealed record AccessSynthesisedArm(IReadOnlyList<string> Plugins, IReadOnlyList<string> Mods, IReadOnlyList<string> SelectedMods, string? Refusal)
{
    /// <summary>Two arms with the same plugins and folders in the same order are one arm.</summary>
    public string Identity => string.Join("\n", Plugins).ToLowerInvariant() + "\n|\n" + string.Join("\n", Mods).ToLowerInvariant();
}

/// <summary>Building the synthesised arms (i) and (ii) of 10R.1 from the candidate arm's lists.</summary>
public static class AccessArmSynthesis
{
    /// <summary>The selected mods <paramref name="mods"/> need, closed over the masters of their plugins that other selected
    /// mods hold (a mod's arm without the selected mod holding its master cannot load).</summary>
    public static List<string> WithSelectedMasters(AccessArmOrders o, IEnumerable<string> mods, Func<string, IReadOnlyList<string>?> mastersOf)
    {
        var need = new HashSet<string>(mods, StringComparer.Ordinal);
        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach (var sm in o.Selection.Where(x => need.Contains(x.Mod)).ToList())
                foreach (var pl in sm.Plugins)
                    foreach (var ms in mastersOf(pl) ?? [])
                        if (o.ModOfPlugin(ms) is { } mm && need.Add(mm)) grew = true;
        }
        return o.Selection.Where(x => need.Contains(x.Mod)).Select(x => x.Mod).ToList();
    }

    /// <summary>(i) for a set of selected mods: the previous arm's plugins and folders plus those mods' (and the selected mods
    /// holding their masters), kept in the candidate arm's order, so load order and folder priority are the candidate's.</summary>
    public static AccessSynthesisedArm ArmI(AccessArmOrders o, IReadOnlyList<string> prevPlugins, IReadOnlyList<string> prevMods,
        IReadOnlyList<string> candPlugins, IReadOnlyList<string> candMods, IEnumerable<string> mods, Func<string, IReadOnlyList<string>?> mastersOf, string label)
    {
        var sel = WithSelectedMasters(o, mods, mastersOf);
        var selMods = o.Selection.Where(x => sel.Contains(x.Mod)).ToList();
        var pp = prevPlugins.ToHashSet(StringComparer.OrdinalIgnoreCase); var pm = prevMods.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var plugins = candPlugins.Where(p => pp.Contains(p) || selMods.Any(s => s.Plugins.Contains(p, StringComparer.OrdinalIgnoreCase))).ToList();
        var folders = candMods.Where(f => pm.Contains(f) || selMods.Any(s => s.Folders.Contains(f, StringComparer.OrdinalIgnoreCase))).ToList();
        return new AccessSynthesisedArm(plugins, folders, sel, MissingMaster(plugins, mastersOf, label));
    }

    /// <summary>(ii) for one selected mod: its plugins, the closure of their masters and the base game's plugins, with the
    /// folders providing those plugins and the mod's own folders, kept in the candidate arm's order.</summary>
    public static AccessSynthesisedArm ArmII(AccessArmSelectionMod sm, IReadOnlyList<string> candPlugins, IReadOnlyList<string> candMods,
        Func<string, IReadOnlyList<string>?> mastersOf, Func<string, bool> isBaseGame, Func<string, string?> providerOf, string label)
    {
        var set = new HashSet<string>(sm.Plugins, StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<string>(sm.Plugins);
        while (stack.Count > 0) foreach (var ms in mastersOf(stack.Pop()) ?? []) if (set.Add(ms)) stack.Push(ms);
        foreach (var p in candPlugins) if (isBaseGame(p)) set.Add(p);
        var plugins = candPlugins.Where(set.Contains).ToList();
        var providers = plugins.Select(providerOf).Where(x => x is not null).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folders = candMods.Where(f => providers.Contains(f) || sm.Folders.Contains(f, StringComparer.OrdinalIgnoreCase)).ToList();
        return new AccessSynthesisedArm(plugins, folders, [sm.Mod], MissingMaster(plugins, mastersOf, label));
    }

    /// <summary>The base game's plugins alone, with the folders that provide them, in the candidate arm's order.</summary>
    public static AccessSynthesisedArm BaseGame(IReadOnlyList<string> candPlugins, IReadOnlyList<string> candMods, Func<string, IReadOnlyList<string>?> mastersOf,
        Func<string, bool> isBaseGame, Func<string, string?> providerOf, string label)
    {
        var plugins = candPlugins.Where(isBaseGame).ToList();
        var providers = plugins.Select(providerOf).Where(x => x is not null).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new AccessSynthesisedArm(plugins, candMods.Where(providers.Contains).ToList(), [], MissingMaster(plugins, mastersOf, label));
    }

    /// <summary>One sentence when a plugin of the list needs a master the list does not load (or a listed plugin is not known);
    /// null when every master is there.</summary>
    public static string? MissingMaster(IReadOnlyList<string> plugins, Func<string, IReadOnlyList<string>?> mastersOf, string label)
    {
        var have = plugins.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var p in plugins)
        {
            if (mastersOf(p) is not { } ms) return $"The arm {label} cannot be built: the candidate arm does not load {p}, so its masters are unknown.";
            foreach (var m in ms)
                if (!have.Contains(m)) return $"The arm {label} cannot be built: {p} needs the master {m}, which that arm would not load.";
        }
        return null;
    }
}

/// <summary>The content of every input a census reads, so a saved result is reused only when nothing it read has changed.</summary>
public static class AccessArmPin
{
    /// <summary>The sha-256 of a file's bytes ("missing" when there is none).</summary>
    public static string FileSha(string path)
    {
        if (!File.Exists(path)) return "missing";
        using var f = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
    }

    /// <summary>The files a movement setup is read from in an arm (every file under SKSE\Plugins of each folder: the plugin
    /// libraries and their settings), keyed "folder\relative path", by content.</summary>
    public static SortedDictionary<string, string> MovementFiles(IEnumerable<(string Name, string Folder)> folders)
    {
        var res = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, folder) in folders)
        {
            var dir = Path.Combine(folder, "SKSE", "Plugins");
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                res[$"{name}\\{Path.GetRelativePath(folder, f)}"] = FileSha(f);
        }
        return res;
    }

    /// <summary>A pin: each file by the sha-256 of its bytes (hashed in parallel), with contents already known (a plugin's
    /// recorded hash, a movement file's) added as given.</summary>
    public static Dictionary<string, string> Of(IEnumerable<(string Key, string Path)> files, IEnumerable<(string Key, string Content)> known)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, c) in known) d[k] = c;
        foreach (var (k, sha) in files.DistinctBy(f => f.Key).AsParallel().Select(f => (f.Key, FileSha(f.Path))).ToList()) d[k] = sha;
        return d;
    }

    /// <summary>One sentence naming the first input whose content differs between a saved result's pin and the current one
    /// (an input added or gone counts); null when they are the same.</summary>
    public static string? Refusal(IReadOnlyDictionary<string, string> saved, IReadOnlyDictionary<string, string> now)
    {
        foreach (var k in saved.Keys.Union(now.Keys).Order(StringComparer.Ordinal))
        {
            var a = saved.GetValueOrDefault(k); var b = now.GetValueOrDefault(k);
            if (a == b) continue;
            return a is null ? $"The saved census did not read {k}, which the current inputs hold; it is not reused."
                 : b is null ? $"The saved census read {k}, which the current inputs no longer hold; it is not reused."
                 : $"The saved census was made from another version of {k}; it is not reused.";
        }
        return null;
    }
}

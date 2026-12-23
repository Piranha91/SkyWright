using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

namespace HarnessShared;

// WHICH OF THE ROOMS THAT DIFFER ONLY IN REPLACED MODELS CAN LOSE AN NPC USE (plan 12.7 (2), (5)). A room is screened out only
// when all of this holds, each read from the two setups: every difference in it is a model file supplied by both; no plugin the
// two setups do not share has a record in it, a base record its objects stand on, or the placed record of an actor a use there is
// named for (so the earlier setup of every use in it is the previous one, and only the two setups compared matter); and no part
// of any replaced model's collision that differs touches the space an NPC's walk is measured in (AccessNpcSpace). Anything not
// read keeps the room.

/// <summary>How differing rooms are screened: not at all; by where the collision differs; or by whether the collision's outer
/// bounds grow, which is run for comparison only (equal bounds can hide a narrower opening, and a smaller mesh can remove a
/// support).</summary>
public enum AccessScreenRule { None, Shape, BoundsGrow }

public sealed class AccessRoomScreen(AccessArmDifferences d, AccessCalibration cal, AccessScreenRule rule = AccessScreenRule.Shape)
{
    readonly Dictionary<string, AccessShapeChange> _changes = new(StringComparer.OrdinalIgnoreCase);
    public AccessScreenRule Rule => rule;
    /// <summary>Each replaced model compared, with where its versions differ.</summary>
    public IReadOnlyDictionary<string, AccessShapeChange> Changes => _changes;
    public double Seconds { get; private set; }

    /// <summary>Why the room cannot lose an NPC use although it differs (null: it is judged; <paramref name="kept"/> says why).</summary>
    public string? Out(FormKey cell, IReadOnlyList<AccessDifferingUnit> units, AccessOrderRead.View p, AccessOrderRead.View c, out string kept)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try { return OutOf(cell, units, p, c, out kept); } finally { Seconds += sw.Elapsed.TotalSeconds; }
    }

    string? OutOf(FormKey cell, IReadOnlyList<AccessDifferingUnit> units, AccessOrderRead.View p, AccessOrderRead.View c, out string kept)
    {
        kept = "";
        string? Keep(string why, out string k) { k = why; return null; }
        if (rule == AccessScreenRule.None) return Keep("no screen", out kept);
        if (units.FirstOrDefault(u => u.Kind != AccessUnitKind.Mesh || u.Baseline is null || u.Combined is null) is { } other)
            return Keep($"a difference that is not a replaced model ({other.Kind})", out kept);
        if (rule == AccessScreenRule.BoundsGrow)
        {
            foreach (var u in units)
            {
                var a = d.Models.Content(u.Key, false); var b = d.Models.Content(u.Key, true);
                if (!a.Read || !b.Read) return Keep("a model not read", out kept);
                if (!a.Solid && b.Solid || AccessArmCompare.BoundsChange(a, b).StartsWith("grows", StringComparison.Ordinal)) return Keep("a model whose bounds grow", out kept);
            }
            return "no replaced model's outer bounds grow";
        }
        if (d.ChangedPlugins is not { } changed) return Keep("the shared plugins stand in another order", out kept);
        AccessOrderRead a0 = d.Previous.Read, b0 = d.Candidate.Read;
        if (a0.PluginsOf(cell).Overlaps(changed.Previous) || b0.PluginsOf(cell).Overlaps(changed.Candidate)) return Keep("a selected mod has a record in it", out kept);
        foreach (var r in c.Refs)
        {
            if (r.Base is { } rb && (b0.BaseLastOf(rb.Key) is { } bl && changed.Candidate.Contains(bl.P) || a0.BaseLastOf(rb.Key) is { } al && changed.Previous.Contains(al.P)))
                return Keep("an object in it stands on a selected mod's base record", out kept);
            foreach (var n in d.Candidate.Named.GetValueOrDefault(r.Ref.FormKey) ?? [])
                if (n.Actor is { } actor && b0.LastOf(actor) is { } at && changed.Candidate.Contains(at.P)) return Keep("a use in it is named for an actor a selected mod places", out kept);
        }
        var navs = p.Nav.Geo.Values.Concat(c.Nav.Geo.Values);
        var seats = c.Refs.Where(r => r.Base?.RecordType == "Furniture").Select(r => V(r.Ref.Position)).ToList();
        AccessNpcSpace? space = null;
        foreach (var u in units)
        {
            var change = Change(u.Key);
            if (change.Whole is { } whole) return Keep(whole, out kept);
            if (change.None) continue;
            Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
            foreach (var t in change.Pieces) { lo = Vector3.Min(lo, Vector3.Min(t.A, Vector3.Min(t.B, t.C))); hi = Vector3.Max(hi, Vector3.Max(t.A, Vector3.Max(t.B, t.C))); }
            space ??= new AccessNpcSpace(cal, navs, seats);
            foreach (var r in p.Refs.Concat(c.Refs))
            {
                if (!r.Presence.Enabled || !string.Equals(r.Base?.Model, u.Key, StringComparison.OrdinalIgnoreCase)) continue;
                if (r.Base!.RecordType == "Furniture") return Keep("the replaced model is a seat's own", out kept);
                var rot = SpatialOverlap.RefrRotation(r.Ref.Rotation); var pos = V(r.Ref.Position); float scale = r.Ref.Scale;
                Vector3 W(Vector3 m) => Vector3.Transform(m * scale, rot) + pos;
                // the differing parts' own box first: most of a room's replaced models stand nowhere near its walking ground
                Vector3 wl = new(float.MaxValue), wh = new(float.MinValue);
                for (int i = 0; i < 8; i++)
                {
                    var q = W(new((i & 1) == 0 ? lo.X : hi.X, (i & 2) == 0 ? lo.Y : hi.Y, (i & 4) == 0 ? lo.Z : hi.Z));
                    wl = Vector3.Min(wl, q); wh = Vector3.Max(wh, q);
                }
                if (!space.Touches(wl, wh, wl)) continue;
                foreach (var t in change.Pieces)
                    if (space.Touches(W(t.A), W(t.B), W(t.C))) return Keep($"{u.Key} differs where an NPC walks", out kept);
            }
        }
        return "every replaced model stops and carries a body where it did, wherever an NPC walks";
    }

    AccessShapeChange Change(string model)
    {
        if (_changes.TryGetValue(model, out var hit)) return hit;
        AccessMeshFacts? Facts(AccessModelFile? f) => f is not null && f.Bytes() is { Bytes: { } bytes } && f.Read(bytes) is { UnreadWhy: null } r ? r.Facts : null;
        var (a, b) = d.Models.Files(model);
        return _changes[model] = AccessShapeChange.Between(Facts(a), Facts(b));
    }

    static Vector3 V(Vec3 v) => new(v.X, v.Y, v.Z);
}

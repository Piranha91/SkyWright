using System.Numerics;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

/// <summary>Where a door model's solid triangles stand at the ends of its two animations, read from the model's bytes alone. It says nothing of any one placed door: the scene chooses for each reference
/// (<see cref="AccessDoorQuestion"/>). A door that starts open loads at the first key of Close (NifMotion's rest pose, measured for a mesh with exactly one clamped Open and one clamped Close); that was not
/// measured where this key and the last one of Open differ. <see cref="Not"/> says why there are no poses, and the lists are then empty.</summary>
public sealed record AccessDoorPoses(string? Not, IReadOnlyList<AccessTriangle> CloseStart, IReadOnlyList<AccessTriangle> OpenEnd, IReadOnlyList<AccessTriangle> OpenStart, IReadOnlyList<AccessTriangle> CloseEnd)
{
    /// <summary>Two placements closer than this are one (AccessArmCompare.PlacementChanges goes by the same distance).</summary>
    public const float Same = 0.01f;

    public static AccessDoorPoses None(string why) => new(why, [], [], [], []);

    /// <summary>The poses of a model, whose stored triangles are <paramref name="stored"/>. Only the model's own bytes are read: a door moved by a behaviour graph has no poses here.</summary>
    public static AccessDoorPoses Of(byte[] nif, IReadOnlyList<AccessTriangle> stored)
    {
        MotionModel m; bool? follows;
        try { m = NifMotion.Read(nif, null, new MotionPlacement("DOOR", true)); follows = NifMotion.SolidFollows(nif, m); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return None(AccessDoorPoseWords.Unread); }
        if (m.Status == "refused") return None(AccessDoorPoseWords.Unread);
        if (m.Poses.FirstOrDefault(p => p.Rest)?.AnimationId != "seq:Close") return None(AccessDoorPoseWords.Pair);
        if (follows != true) return None(AccessDoorPoseWords.Still);
        IReadOnlyList<AccessTriangle>? Tris(MotionPoseSoup p) => p.Soup is not { } q || q.Indices.Length != stored.Count * 3 ? null
            // a pose carries no layer: each triangle takes that of the stored one of its number, and that the numbers agree is shown by the stored pose
            : [.. stored.Select((t, i) => new AccessTriangle(q.Vertices[q.Indices[3 * i]], q.Vertices[q.Indices[3 * i + 1]], q.Vertices[q.Indices[3 * i + 2]], t.Layer))];
        IReadOnlyList<AccessTriangle>? At(string name) => Tris(NifMotion.Pose(nif, m, name, VolumeGeometry.Collision));
        return stored.Count > 0 && Tris(NifMotion.Pose(nif, m, "stored", 0f, VolumeGeometry.Collision)) is { } now && Alike(now, stored, 0.05f)
               && At("rest") is { } closeStart && At("seq:Open@end") is { } openEnd && At("seq:Open@start") is { } openStart && At("seq:Close@end") is { } closeEnd
            ? new(null, closeStart, openEnd, openStart, closeEnd) : None(AccessDoorPoseWords.Unread);
    }

    public static bool Alike(IReadOnlyList<AccessTriangle> a, IReadOnlyList<AccessTriangle> b, float within = Same) =>
        a.Count == b.Count && a.Zip(b).All(x => Vector3.Distance(x.First.A, x.Second.A) <= within && Vector3.Distance(x.First.B, x.Second.B) <= within && Vector3.Distance(x.First.C, x.Second.C) <= within);
}

/// <summary>A placed door that starts open and whose position is not settled: why, and in how many positions a use is judged (one: the others are not known, <see cref="Bounded"/> false).</summary>
public sealed record AccessDoorQuestion(int Ref, FormKey Key, string Plugin, string Why, string? Detail, int Poses)
{
    public bool Bounded => Poses > 1;
    /// <summary>The first position, in which the door stands where nothing else is asked, is the one its model stores, and not the open one its Close animation begins in.</summary>
    public bool AsStored { get; init; }
}

/// <summary>In which of its positions each door in question stands (0 where it is not listed), or, with <see cref="Every"/>, each of them in all of its positions at once: what is clear then is clear however they stand.</summary>
public sealed record AccessDoorWorld(IReadOnlyDictionary<FormKey, int> Pick, bool Every = false)
{
    public bool Changes(AccessDoorQuestion q) => q.Bounded && (Every || Pick.GetValueOrDefault(q.Key) > 0);
    public string Name => Every ? "every" : string.Join(" ", Pick.Where(p => p.Value > 0).OrderBy(p => p.Key.ToString(), StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"));
}

/// <summary>How a placed door that starts open stands in a scene.</summary>
static class AccessDoorStand
{
    /// <summary>The positions to judge a door in, the first being the one it is given where nothing else is asked, and the question that leaves open (null: it stands where its record says it loads).</summary>
    public static (IReadOnlyList<IReadOnlyList<AccessTriangle>?> Poses, AccessDoorQuestion? Question) Of(int idx, AccessSceneInputRef input, AccessMeshFacts facts)
    {
        var r = input.Ref; var p = facts.DoorPoses?.Invoke() ?? AccessDoorPoses.None(AccessDoorPoseWords.Unread);
        // null: as the model stores it
        AccessDoorQuestion Q(string why, string? detail, int poses) => new(idx, r.FormKey, input.Plugin, why, detail, poses);
        if (!AccessDoorPoseWords.IsSize(r.Scale)) return ([null], Q(AccessDoorPoseWords.NoSize, null, 1));
        if (p.Not is { } not) return ([null], Q(not, null, 1));
        if (input.Scripts.Count > 0) return ([null], Q(AccessDoorPoseWords.Script, string.Join(" and ", input.Scripts.Distinct(StringComparer.OrdinalIgnoreCase)), 1));
        if (input.Lock is not null) return ([null], Q(AccessDoorPoseWords.Locked, null, 1));
        var stored = facts.Triangles;
        IReadOnlyList<IReadOnlyList<AccessTriangle>?> Apart(bool asStored, params IReadOnlyList<AccessTriangle>[] of)
        {
            var l = new List<IReadOnlyList<AccessTriangle>?>(); if (asStored) l.Add(null);
            foreach (var x in of) if (!l.Any(y => y is null ? facts.Collision.Count == 0 && AccessDoorPoses.Alike(stored, x) : AccessDoorPoses.Alike(y, x))) l.Add(x);
            return l;
        }
        string? by = r.ActivateParents is { Count: > 0 } ? AccessDoorPoseWords.Activator : r.EnableParent is not null ? AccessDoorPoseWords.Parent : null;
        bool scaled = AccessDoorPoseWords.IsScaled(r.Scale);
        var poses = by is not null ? Apart(true, p.OpenStart, p.CloseEnd, p.CloseStart, p.OpenEnd) : scaled ? Apart(true, p.CloseStart, p.OpenEnd) : Apart(false, p.CloseStart, p.OpenEnd);
        return (poses, poses.Count == 1 ? null : Q(by ?? (scaled ? AccessDoorPoseWords.Scale : AccessDoorPoseWords.Ends), by is null && scaled ? AccessDoorPoseWords.Number(r.Scale) : null, poses.Count) with { AsStored = poses[0] is null });
    }
}

/// <summary>Why the position of a door that starts open is not settled, as short fixed values, and how a door's scale is read and written.</summary>
public static partial class AccessDoorPoseWords
{
    public const string Stands = "stands", Detail = "detail";
    /// <summary>The values of <see cref="Stands"/>. The first seven leave no other position to judge in or were not judged in every one; the next gave different answers. The last three stand beside the reason of a use judged in one position: <see cref="Open"/> and <see cref="Stored"/>, that what is said was found with the
    /// door in the open position its Close animation begins in, or where its model stores it, with every door and how it stood in <see cref="Detail"/>
    /// ("open 057D41:Skyrim.esm|stored 03ECAB:Skyrim.esm", the one named first); and <see cref="Wherever"/>, that it holds wherever
    /// the doors stand, with the same list. <see cref="Unread"/> is never saved: it is what the reason says without the part.</summary>
    public const string NoSize = "no size", Pair = "no pair", Unread = "unread", Still = "still", Script = "script", Locked = "lock", Several = "several",
                        Ends = "ends", Scale = "scale", Parent = "parent", Activator = "activator",
                        Open = "judged open", Stored = "judged as stored", Wherever = "wherever";

    /// <summary>Whether a placed object's scale is one an object can have.</summary>
    internal static bool IsSize(float scale) => float.IsFinite(scale) && scale > 0;

    /// <summary>Whether a door is scaled: its scale differs from 1 by more than the comparison of placed objects takes as the same. Asked where the reason is made and where a saved one is read.</summary>
    internal static bool IsScaled(float scale) => IsSize(scale) && MathF.Abs(scale - 1) > 0.0005f;

    /// <summary>A scale as it is said and saved: the shortest digits that read back as the same number, without an exponent wherever a plain number can hold them.</summary>
    internal static string Number(float scale)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture; string s = scale.ToString("R", inv);
        return s.Contains('E') && decimal.TryParse(s, System.Globalization.NumberStyles.Float, inv, out var d) && d.ToString(inv) is var plain && float.Parse(plain, inv) == scale ? plain : s;
    }
}

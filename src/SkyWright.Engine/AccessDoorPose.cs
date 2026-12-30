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

/// <summary>The words of a reason that says why the position of a door that starts open is not settled. The parts <see cref="Stands"/> and <see cref="Detail"/> choose them and are saved with the reason.</summary>
public static class AccessDoorPoseWords
{
    public const string Stands = "stands", Detail = "detail";
    /// <summary>The values of <see cref="Stands"/>. The first seven leave no other position to judge in or were not judged in every one; the next gave different answers. The last three stand beside the reason of a use judged in one position: <see cref="Open"/> and <see cref="Stored"/>, that what is said was found with the
    /// door in the open position its Close animation begins in, or where its model stores it, with every door and how it stood in <see cref="Detail"/>
    /// ("open 057D41:Skyrim.esm|stored 03ECAB:Skyrim.esm", the one named first); and <see cref="Wherever"/>, that it holds wherever
    /// the doors stand, with the same list. <see cref="Unread"/> is never saved: it is what the reason says without the part.</summary>
    public const string NoSize = "no size", Pair = "no pair", Unread = "unread", Still = "still", Script = "script", Locked = "lock", Several = "several",
                        Ends = "ends", Scale = "scale", Parent = "parent", Activator = "activator",
                        Open = "judged open", Stored = "judged as stored", Wherever = "wherever";
    static readonly string[] WithDetail = [Script, Several, Scale, Open, Stored, Wherever];
    static readonly string[] All = [NoSize, Pair, Still, Script, Locked, Several, Ends, Scale, Parent, Activator, Open, Stored, Wherever];

    const string Opens = "{object} from {mod}, a door in {place}, starts open by its record";
    const string Unknown = " is not known, so whether {target} can be used is not known either.";

    /// <summary>Whether a reason only limits what stands before it to the position it was found in, or says that no position changes it.</summary>
    public static bool IsLimit(NotAssessedReason r) => r.Code == NotAssessedCode.NpcDoorPositionOpen && r.Parts.GetValueOrDefault(Stands) is Open or Stored or Wherever;

    /// <summary>Whether an outcome has such a limit as no scan saves it: as the reason itself, or more than one of them.</summary>
    internal static bool LimitMisplaced(AccessOutcome o) => o.Reason is { } r && IsLimit(r) || o.AlsoWithheldBy.Count(w => IsLimit(w.Reason)) > 1;

    /// <summary>The parts of such a limit: whether what is said holds wherever the doors stand, and each door, the one named first, with whether it was judged where its model stores it.</summary>
    internal static (string, string)[] Limit(bool wherever, IReadOnlyList<(FormKey Door, bool Stored)> doors) =>
        [(Stands, wherever ? Wherever : doors[0].Stored ? Stored : Open), (Detail, string.Join('|', doors.Select(d => (d.Stored ? "stored " : "open ") + d.Door)))];

    // the two words exactly; a plugin's name in any case, as in every other saved key
    static readonly System.Text.RegularExpressions.Regex Stood = new(@"^(open|stored) ((?i:[0-9A-F]{6}:[^:|]+\.es[pml]))$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>The doors of a saved list and how each stood, or null for a list no scan writes: the one reader of what <see cref="Limit"/> writes.</summary>
    static IReadOnlyList<(string Door, bool Stored)>? Doors(string? list)
    {
        var each = (list ?? "").Split('|').Select(x => Stood.Match(x)).ToList();
        if (!each.All(m => m.Success)) return null;
        var doors = each.Select(m => (m.Groups[2].Value, m.Groups[1].Value == "stored")).ToList();
        return doors.Select(d => d.Item1).Distinct(StringComparer.OrdinalIgnoreCase).Count() == doors.Count ? doors : null;
    }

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

    /// <summary>The door positions the reasons of a use that is not assessed were found in, where that is all they hold for; null for any other use.</summary>
    public static NotAssessedReason? FoundIn(AccessOutcome o) =>
        o.Kind == AccessOutcomeKind.NotAssessed ? o.AlsoWithheldBy.Select(w => w.Reason).FirstOrDefault(r => IsLimit(r) && r.Parts[Stands] != Wherever) : null;

    /// <summary>Why a use is not assessed, with the door positions it was found in (<see cref="FoundIn"/>); null for any other use.</summary>
    public static string? WhyNot(AccessOutcome o) => o is { Kind: AccessOutcomeKind.NotAssessed, Reason: { } why } ? why.Sentence + (FoundIn(o) is { } limit ? " " + limit.Sentence : "") : null;

    /// <summary>What is wrong with these parts, or null.</summary>
    internal static string? Damage(NotAssessedCode code, IReadOnlyDictionary<string, string> parts)
    {
        if (code != NotAssessedCode.NpcDoorPositionOpen) return null;
        parts.TryGetValue(Detail, out var d);
        if (!parts.TryGetValue(Stands, out var why)) return d is null ? null : $"{Detail} is '{d}' with no {Stands}";
        if (!All.Contains(why)) return $"{Stands} is '{why}'";
        if (d is not null != WithDetail.Contains(why)) return $"{Detail} is '{d}' with {why}";
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        return why is Open or Stored or Wherever && !(Doors(d) is { } doors && (why == Wherever || doors[0].Stored == (why == Stored)))
               || why == Several && !(int.TryParse(d, System.Globalization.NumberStyles.None, inv, out int n) && n > 1 && n.ToString(inv) == d)
               || why == Scale && !(float.TryParse(d, System.Globalization.NumberStyles.Float, inv, out float s) && IsScaled(s) && Number(s) == d) || d is not null && string.IsNullOrWhiteSpace(d) ? $"{Detail} is '{d}' with {why}" : null;
    }

    internal static (string Why, string? Detail)? Take(NotAssessedCode code, IDictionary<string, string> parts)
    {
        if (code != NotAssessedCode.NpcDoorPositionOpen) return null;
        if (Damage(code, new Dictionary<string, string>(parts)) is { } bad) throw new ArgumentException($"the not-assessed reason {code} was given what no check writes: {bad}");
        return parts.Remove(Stands, out var why) ? (why, parts.Remove(Detail, out var d) ? d : null) : null;
    }

    /// <summary>In which position the check had each door, the named one first: "the open position at the start of the closing animation for {object} and 2 other doors, and the position stored in the model for 1 other".</summary>
    static string Used(IReadOnlyList<(string Door, bool Stored)> doors)
    {
        static string At(bool stored) => stored ? "the position stored in the model" : "the open position at the start of the closing animation";
        bool first = doors[0].Stored; var other = doors.Where(d => d.Stored != first).ToList();
        return At(first) + " for {object}" + And(doors.Count - 1 - other.Count) + (other.Count == 0 ? "" : $", and {At(!first)} for {(other.Count == 1 ? "1 other" : $"{other.Count} others")}");
    }
    static string Others(int n) => n == 1 ? "1 other door" : $"{n} other doors";
    static string And(int n) => n == 0 ? "" : " and " + Others(n);

    internal static (string Established, string StillOpen) Words(string why, string? detail)
    {
        const string both = " The check of {target} comes out differently for the positions the door may stand in.";
        var doors = why is Open or Stored or Wherever ? Doors(detail)! : []; string stand = doors.Count == 1 ? "The door" : "They";
        return why switch
        {
            Ends => (Opens + ". Its model's Open animation ends in another position than its Close animation begins in, and the check of {target} comes out differently for the two.", "In which of the two the door stands after a load" + Unknown),
            Scale => (Opens + $" and is placed at scale {detail}." + both, "Whether a door at that scale stands open after a load, as one at scale 1 does," + Unknown),
            Parent => (Opens + ", and another object switches it on and off." + both, "Whether such a door stands open after a load" + Unknown),
            Activator => (Opens + ", and another object opens and closes it." + both, "Whether it is open when an NPC comes to it" + Unknown),
            Script => (Opens + $" and has a script on it ({detail}).", "Whether the script moves the door" + Unknown),
            Locked => (Opens + " and has a lock.", "Whether a door with a lock stands open after a load" + Unknown),
            NoSize => (Opens + ", but the scale in its record is not a number above zero.", "Where the door stands after a load" + Unknown),
            Pair => (Opens + ", but its model does not have the one Open and one Close animation that give a door's open position.", "Where the door stands after a load" + Unknown),
            Still => (Opens + ", but in its model the solid parts are not attached to the parts that move.", "Whether the door's collision opens with it" + Unknown),
            Open or Stored => ("The check used " + Used(doors) + ".", stand + " may stand differently after loading, which could change the route."),
            Wherever => ("This holds wherever {object}" + And(doors.Count - 1) + (doors.Count == 1 ? " stands" : " stand") + " after loading.", "The way there was not checked in every position."),
            Several => (Opens + $". It is one of {detail} doors whose position after a load is not settled, counted in the rooms read for this use, not only on the way. The check did not find a way to {{target}} that is clear in every combination of them.", "How these doors stand together" + Unknown),
            _ => (Opens + ", but its open position could not be read from its model.", "Where the door stands after a load" + Unknown),
        };
    }
}

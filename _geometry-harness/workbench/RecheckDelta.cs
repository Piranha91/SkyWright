using System.Security.Cryptography;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;

namespace Workbench;

/// <summary>One reference the patch holds, read back from the patch's bytes and compared with its winner in the load order
/// the probes measured (proposal 03 R0). <see cref="Fields"/> names every field that differs from the winner, numbers
/// compared as numbers (<see cref="DisableReadBack.Differences"/>); <see cref="Kind"/> is what those differences make it.</summary>
internal sealed record DeltaRef(string Key, string Kind, Vec3 Position, Vec3 Rotation, Vec3? WinnerPosition, Vec3? WinnerRotation,
                                string? WinnerPlugin, IReadOnlyList<string> Fields);

/// <summary>What the patch actually changes, from its own bytes: every placed reference with its kind, the parent records it
/// carries (cells, worldspaces) and every other record. <see cref="Sha256"/> is the hash of the bytes read, so a proof can show
/// the probes measured these same bytes.</summary>
internal sealed record PatchDelta(string Plugin, string Sha256, IReadOnlyList<DeltaRef> Refs, IReadOnlyList<string> Containers,
                                  IReadOnlyList<string> Other)
{
    /// <summary>The patch class (R0): only placed-reference moves, disables or both are the first eligible class; anything
    /// else keeps the existing proof and cannot use a scoped one.</summary>
    public string Class => Other.Count > 0 ? PatchClass.Outside
        : Refs.Any(r => r.Kind is PatchChange.OtherFields or PatchChange.Created) ? PatchClass.Outside
        : Refs.Any(r => r.Kind == PatchChange.Disabled || r.Kind == PatchChange.MovedAndDisabled) && Refs.Any(r => r.Kind == PatchChange.Moved) ? PatchClass.Mixed
        : Refs.Any(r => r.Kind is PatchChange.Disabled or PatchChange.MovedAndDisabled) ? PatchClass.Disables
        : PatchClass.Moves;

    /// <summary>R5: the navmesh records the patch carries (NAVM, NAVI). A placement proof judges none of them: navigation over a
    /// changed navmesh is the navmesh repair's own check (NavRepair's read-back), whole component, never this proof.</summary>
    public IReadOnlyList<string> Navmesh => Other.Where(o => o.EndsWith("(NavigationMesh)", StringComparison.Ordinal) || o.EndsWith("(NavigationMeshInfoMap)", StringComparison.Ordinal)).ToList();

    /// <summary>Every reference whose place the patch changes (a move, or a move with a disable).</summary>
    public IEnumerable<DeltaRef> Moved => Refs.Where(r => r.Kind is PatchChange.Moved or PatchChange.MovedAndDisabled);
}

internal static class PatchChange
{
    internal const string Moved = "moved", Disabled = "disabled", MovedAndDisabled = "moved and disabled", Unchanged = "unchanged",
                          OtherFields = "changed in other fields", Created = "new record";
}

internal static class PatchClass
{
    internal const string Moves = "placed-reference moves", Disables = "placed-reference disables", Mixed = "placed-reference moves and disables",
                          Outside = "outside the placed-reference class";
}

/// <summary>One staged edit as the proof was asked for it: the reference, its load-order place and the place staged, and
/// whether it is a disable.</summary>
internal sealed record RequestedEdit(string Key, Vec3 Home, Vec3 At, Vec3 AtRotation, bool Disable);

/// <summary>The patch against the request: changed references nobody asked for, requested ones the patch does not change as
/// asked, and the one sentence a proof says when they differ (null when the patch is exactly the request).</summary>
internal sealed record DeltaCheck(IReadOnlyList<string> Extra, IReadOnlyList<string> Missing, IReadOnlyList<string> Displaced, string? Sentence)
{
    public bool Exact => Sentence is null;
}

/// <summary>R0: the patch read back, never the request taken as the delta. Forwarded or carried records, other fields and
/// edits staged before this one can enlarge it; the proof describes the patch actually evaluated.</summary>
internal static class RecheckDelta
{
    /// <summary>Position tolerance (units) and rotation tolerance (radians) between the place staged and the place written,
    /// the patch writer's own placement tolerance (<see cref="PatchWriter.Mismatch"/>).</summary>
    internal const float PositionTolerance = 0.01f, RotationTolerance = 1e-4f;

    internal static string Sha256Of(string path)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
    }

    /// <summary>Read <paramref name="patchPath"/> and compare each placed reference with its winner among <paramref name="order"/>
    /// (the load order before the patch, first to last, the patch itself skipped). One pass per plugin, last first, for all
    /// references at once.</summary>
    internal static PatchDelta Read(string patchPath, IReadOnlyList<string> order)
    {
        var sha = Sha256Of(patchPath);
        using var patch = SkyrimMod.CreateFromBinaryOverlay(patchPath, SkyrimRelease.SkyrimSE);
        var written = new Dictionary<FormKey, PlacedObject>();
        var containers = new List<string>();
        var other = new List<string>();
        foreach (var rec in patch.EnumerateMajorRecords())
        {
            switch (rec)
            {
                case IPlacedObjectGetter po: written[po.FormKey] = (PlacedObject)po.DeepCopy(); break;
                case ICellGetter or IWorldspaceGetter: containers.Add($"{rec.FormKey} ({rec.Registration.ClassType.Name})"); break;
                default: other.Add($"{rec.FormKey} ({rec.Registration.ClassType.Name})"); break;
            }
        }
        var winners = new Dictionary<FormKey, (PlacedObject Rec, string Plugin)>();
        var want = written.Keys.ToHashSet();
        foreach (var path in order.Reverse())
        {
            if (want.Count == 0) break;
            if (string.Equals(Path.GetFullPath(path), Path.GetFullPath(patchPath), StringComparison.OrdinalIgnoreCase)) continue;
            using var mod = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE);
            // a plugin can hold a reference only when the reference's own plugin is it or one of its masters
            var masters = mod.ModHeader.MasterReferences.Select(m => m.Master).Append(mod.ModKey).ToHashSet();
            if (!want.Any(k => masters.Contains(k.ModKey))) continue;
            foreach (var po in mod.EnumerateMajorRecords<IPlacedObjectGetter>())
                if (want.Remove(po.FormKey)) winners[po.FormKey] = ((PlacedObject)po.DeepCopy(), Path.GetFileName(path));
        }
        var refs = written.OrderBy(kv => kv.Key.ToString(), StringComparer.Ordinal).Select(kv =>
        {
            var w = kv.Value;
            var at = V(w.Placement?.Position); var rot = V(w.Placement?.Rotation);
            if (!winners.TryGetValue(kv.Key, out var win))
                return new DeltaRef(kv.Key.ToString(), PatchChange.Created, at, rot, null, null, null, new[] { "(no winner before the patch)" });
            var fields = DisableReadBack.Differences(win.Rec, w);
            bool placed = fields.Contains(nameof(PlacedObject.Placement));
            long added = w.MajorRecordFlagsRaw & ~win.Rec.MajorRecordFlagsRaw, lost = win.Rec.MajorRecordFlagsRaw & ~w.MajorRecordFlagsRaw;
            bool disabled = added == DisableRule.InitiallyDisabled && lost == 0;
            // the flag fields are one fact read through several properties; a disable is exactly the 0x800 bit added
            var rest = fields.Where(f => f != nameof(PlacedObject.Placement) && !(disabled && IsFlagField(f))).ToList();
            string kind = rest.Count > 0 ? PatchChange.OtherFields
                : placed && disabled ? PatchChange.MovedAndDisabled : placed ? PatchChange.Moved : disabled ? PatchChange.Disabled : PatchChange.Unchanged;
            return new DeltaRef(kv.Key.ToString(), kind, at, rot, V(win.Rec.Placement?.Position), V(win.Rec.Placement?.Rotation), win.Plugin, fields);
        }).ToList();
        return new PatchDelta(Path.GetFileName(patchPath), sha, refs, containers, other);
    }

    static bool IsFlagField(string f) => f is nameof(PlacedObject.MajorRecordFlagsRaw) or nameof(PlacedObject.SkyrimMajorRecordFlags) or "IsDeleted" or "Disable";

    static Vec3 V(Noggog.P3Float? p) => p is { } q ? new Vec3(q.X, q.Y, q.Z) : new Vec3(0, 0, 0);

    /// <summary>The patch against what was staged: every staged move written at its staged place, every staged disable written as
    /// a disable, and nothing else changed. An unchanged carried copy of a reference is not a change.</summary>
    internal static DeltaCheck Against(PatchDelta d, IReadOnlyList<RequestedEdit> asked, string? tryThis = null)
    {
        var byKey = d.Refs.ToDictionary(r => r.Key, StringComparer.OrdinalIgnoreCase);
        var askedKeys = asked.Select(a => a.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var extra = d.Refs.Where(r => r.Kind != PatchChange.Unchanged && !askedKeys.Contains(r.Key)).Select(r => $"{r.Key} ({r.Kind})").ToList();
        extra.AddRange(d.Other);
        var missing = new List<string>(); var displaced = new List<string>();
        foreach (var a in asked)
        {
            if (!byKey.TryGetValue(a.Key, out var r)) { missing.Add($"{a.Key} (not in the patch)"); continue; }
            if (a.Disable)
            {
                if (r.Kind is not (PatchChange.Disabled or PatchChange.MovedAndDisabled)) missing.Add($"{a.Key} (staged as a disable, written {r.Kind})");
                continue;
            }
            if (r.Kind is not (PatchChange.Moved or PatchChange.MovedAndDisabled)) { missing.Add($"{a.Key} (staged as a move, written {r.Kind})"); continue; }
            if (!Near(r.Position, a.At, PositionTolerance) || !NearAngles(r.Rotation, a.AtRotation, RotationTolerance))
                displaced.Add(FormattableString.Invariant($"{a.Key} (staged at {a.At.X:0.##},{a.At.Y:0.##},{a.At.Z:0.##}, written at {r.Position.X:0.##},{r.Position.Y:0.##},{r.Position.Z:0.##})"));
            else if (r.WinnerPosition is { } home && !Near(home, a.Home, PositionTolerance))
                displaced.Add(FormattableString.Invariant($"{a.Key} (its load-order place is {home.X:0.##},{home.Y:0.##},{home.Z:0.##}, not the {a.Home.X:0.##},{a.Home.Y:0.##},{a.Home.Z:0.##} the move started from)"));
        }
        string? sentence = extra.Count + missing.Count + displaced.Count == 0 ? null
            : $"the patch {d.Plugin} is not the change that was staged"
              + (extra.Count > 0 ? $": it also changes {Few(extra)}" : "")
              + (missing.Count > 0 ? $"{(extra.Count > 0 ? ";" : ":")} it does not write {Few(missing)}" : "")
              + (displaced.Count > 0 ? $"{(extra.Count + missing.Count > 0 ? ";" : ":")} it writes {Few(displaced)}" : "")
              + (tryThis is null ? ", so its proof is not called resolved; write the trial patch again from the staged edits." : $"; {tryThis}.");
        return new DeltaCheck(extra, missing, displaced, sentence);
    }

    /// <summary>R2: the references the arms read by object (contact words, the route arm, what a moved object still touches) judge:
    /// the ones asked for, then every other reference the patch moves (<see cref="Added"/>). Each gets the two places the route arm
    /// needs: the caller's where it gave them, else the winner's place and the written one, from the read-back. The dependency
    /// closure of what the probes measure (model providers, enable parents, base records) stays the population's
    /// (<c>PopulationScope</c> S1-S4); this only stops the arms read by object from judging fewer references than the patch moves.</summary>
    internal static (IReadOnlyList<string> Moved, IReadOnlyList<(string Key, Vec3 Home, Vec3 At)> At, IReadOnlyList<string> Added) Enlarge(
        IReadOnlyList<string> moved, IReadOnlyList<(string Key, Vec3 Home, Vec3 At)>? at, PatchDelta d)
    {
        var have = moved.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = d.Moved.Where(r => !have.Contains(r.Key)).Select(r => r.Key).ToList();
        var all = moved.Concat(added).ToList();
        var byDelta = d.Moved.Where(r => r.WinnerPosition is not null).ToDictionary(r => r.Key, StringComparer.OrdinalIgnoreCase);
        var places = new List<(string Key, Vec3 Home, Vec3 At)>();
        foreach (var k in all)
        {
            if (at?.FirstOrDefault(x => string.Equals(x.Key, k, StringComparison.OrdinalIgnoreCase)) is { Key: not null } given) places.Add(given);
            else if (byDelta.TryGetValue(k, out var r)) places.Add((k, r.WinnerPosition!.Value, r.Position));
        }
        return (all, places, added);
    }

    static string Few(List<string> xs) => xs.Count <= 3 ? string.Join(", ", xs) : $"{string.Join(", ", xs.Take(3))} and {xs.Count - 3} more";

    static bool Near(Vec3 a, Vec3 b, float t) => MathF.Abs(a.X - b.X) <= t && MathF.Abs(a.Y - b.Y) <= t && MathF.Abs(a.Z - b.Z) <= t;
    static bool NearAngles(Vec3 a, Vec3 b, float t)
    {
        static float D(float x, float y) { var d = MathF.Abs(x - y) % (2 * MathF.PI); return MathF.Min(d, 2 * MathF.PI - d); }
        return D(a.X, b.X) <= t && D(a.Y, b.Y) <= t && D(a.Z, b.Z) <= t;
    }
}

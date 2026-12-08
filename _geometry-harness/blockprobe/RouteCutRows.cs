using System.Text.Json;
using HarnessShared;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;

// blockprobe --rows FILE: the route-cut listing as rows the report can read (2026-10-24). Every Blocked, LikelyBlocked,
// NoLine and Unjudgeable reference the route-cut rule measured, objects and navcut boxes, UNCAPPED (the printed listing stops
// at --list x 3). Each row states what the listing states: the verdict, the old rule's verdict, the object, its cell, its
// mesh, the target(s) that place it there, the passage beside it (rounded as the listing prints it; null where it prints
// "-"), the passage share the rule states (DetectorModel.LikelyBlockedPassageShare, on a LikelyBlocked row only) and the
// rule's sentence. The file adds nothing the listing does not say; the console is unchanged.
// Gate E (2026-11-27) adds two fields beside them, the listing unchanged: Judged, every reference the run judged with its
// verdict (the six, or NotMeasured / NotJudged with the reason), so a reference judged fine is no longer as absent as one
// never tested; and Near, what a --near run was asked (the reference, the other places, the cells, the route margin).
static class RouteCutRows
{
    public sealed record Row(string Verdict, string? OldRule, string FormKey, string Cell, string? Mesh, IReadOnlyList<string> By,
                             int Touched, int? Passage, int? PassageLeft, int? PassageRight, int? PassageCap, string? PassageShare,
                             bool Navcut, string Why)
    {
        /// <summary>The cell's FormKey (Cell is its editor ID, for reading): the viewer opens the row by it (item 29).</summary>
        public string? CellKey { get; init; }
        /// <summary>The path line the rule measured, as Skyrim-space points on the navmesh, whole units: each point at the
        /// navmesh's height under it, with a point wherever the line crosses a triangle edge (RouteDrape, item 46), so the
        /// viewer's line follows the ground. Null when no line was found or the row was not judged.</summary>
        public IReadOnlyList<int[]>? Route { get; init; }
    }

    public sealed record Judged(string FormKey, string Cell, string Verdict, bool Navcut, string? Why)
    {
        /// <summary>Gate D (--near-file only): the listed near references whose route window admitted this one.</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<string>? NearOf { get; init; }
        /// <summary>Gate D's drop rule (--near-file only): the listed near references whose floor shape, at any of their places,
        /// gives an up-facing surface within a floor reading's reach at a point this reference's route measurement read the floor
        /// at (so could change what that reading returns); empty when its verdict read no floor (it was not measured) or no near
        /// reference could change what it read.</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<string>? FloorFrom { get; init; }
    }
    public sealed record Near(string Reference, IReadOnlyList<float[]> AlsoAt, IReadOnlyList<string> Cells, float RouteMargin)
    {
        /// <summary>Gate D (--near-file only): every listed near reference.</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<string>? References { get; init; }
    }

    static int? Round(float v) => float.IsFinite(v) ? (int)Math.Round(v, MidpointRounding.AwayFromZero) : null;

    public static bool Listed(RouteCutVerdict v) =>
        v is RouteCutVerdict.Blocked or RouteCutVerdict.LikelyBlocked or RouteCutVerdict.NoLine or RouteCutVerdict.Unjudgeable;

    public static Row Of(RouteCutVerdict v, string? old, string cell, string? mesh, FormKey fk, IReadOnlyList<string> by,
                         int touched, RouteLine? line, string why, bool navcut, string? cellKey = null, float z = float.NaN,
                         IReadOnlyList<System.Numerics.Vector3>? ground = null)
    {
        var l = line;
        bool hasPassage = l is not null && float.IsFinite(l.Passage);
        return new Row(v.ToString(), old, fk.ToString(), cell, mesh, by, touched,
                       hasPassage ? Round(l!.Passage) : null,
                       l is null ? null : Round(l.PassageLeft), l is null ? null : Round(l.PassageRight),
                       hasPassage ? Round(l!.PassageCap) : null,
                       v == RouteCutVerdict.LikelyBlocked ? DetectorModel.LikelyBlockedPassageShare : null,
                       navcut, why)
        {
            CellKey = cellKey,
            Route = ground is { Count: >= 2 }
                ? ground.Select(p => new[] { (int)MathF.Round(p.X), (int)MathF.Round(p.Y), (int)MathF.Round(p.Z) }).ToList()
                : l is { Points.Length: >= 2 } && float.IsFinite(z)
                ? l.Points.Select(p => new[] { (int)MathF.Round(p.X), (int)MathF.Round(p.Y), (int)MathF.Round(z) }).ToList()
                : null,
        };
    }

    public static void Write(string path, IReadOnlyList<string> targets, string population,
                             IReadOnlyDictionary<RouteCutVerdict, int> tally, IReadOnlyList<Row> rows,
                             IReadOnlyList<Judged> judged, Near? near, RouteCutInputs? inputs = null)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var doc = new
        {
            Probe = "blockprobe", Schema = "route-cut-rows/1", Targets = targets, Population = population,
            Tally = Enum.GetValues<RouteCutVerdict>().ToDictionary(v => v.ToString(), v => tally.TryGetValue(v, out var n) ? n : 0),
            Rows = rows,
            Near = near,
            Judged = judged,
            Inputs = inputs,
        };
        File.WriteAllText(path, JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true }));
    }
}

/// <summary>--near's reach (Gate E): another object's route-cut verdict can depend on the asked reference only through the floor
/// inside that object's route window, which is its box grown by the route margin in plan (RouteConnectivity.Measure); so it
/// is in the set when that window meets the asked reference's box at any of its places.</summary>
static class NearReach
{
    public static bool Reaches(Aabb box, IReadOnlyList<Aabb> asked, float margin) =>
        asked.Any(nb => box.Min.X - margin <= nb.Max.X && box.Max.X + margin >= nb.Min.X && box.Min.Y - margin <= nb.Max.Y && box.Max.Y + margin >= nb.Min.Y);
}

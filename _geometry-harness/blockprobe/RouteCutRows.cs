using System.Text.Json;
using HarnessShared;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;

// blockprobe --rows FILE: the route-cut listing as rows the report can read (2026-10-24). Every Blocked, LikelyBlocked,
// NoLine, NoThroughRoute and Unjudgeable reference, UNCAPPED (the printed listing stops at --list x 3), with every object
// that could not be tested and why. Each row states what the listing states: the verdict, the object, its cell, its
// mesh, the target(s) that place it there, the passage beside it (rounded as the listing prints it; null where it prints
// "-"), the passage share the rule states (DetectorModel.LikelyBlockedPassageShare, on a LikelyBlocked row only) and the
// rule's sentence. The file adds nothing the listing does not say; the console is unchanged.
// Gate E (2026-11-27) adds two fields beside them, the listing unchanged: Judged, every reference the run judged with its
// verdict (the seven, or NotMeasured / NotJudged with the reason), so a reference judged fine is no longer as absent as one
// never tested; and Near, what a --near run was asked (the reference, the other places, the cells, the route margin).
static class RouteCutRows
{
    public sealed record Row(string Verdict, string FormKey, string Cell, string? Mesh, IReadOnlyList<string> By,
                             int Touched, int? Passage, int? PassageLeft, int? PassageRight, int? PassageCap, string? PassageShare,
                             bool Navcut, string Why)
    {
        /// <summary>The cell's FormKey (Cell is its editor ID, for reading): the viewer opens the row by it (item 29).</summary>
        public string? CellKey { get; init; }
        /// <summary>The path line the rule measured, as Skyrim-space points on the navmesh, whole units: each point at the
        /// navmesh's height under it, with a point wherever the line crosses a triangle edge (RouteDrape, item 46), so the
        /// viewer's line follows the ground. Null when no line was found, the row was not judged, or no point of the line
        /// lies over walkable ground (then <see cref="RouteNote"/> says so; B16: never drawn flat at the storey's height).</summary>
        public IReadOnlyList<int[]>? Route { get; init; }
        /// <summary>Why a judged row's measured line is not drawn (<see cref="RouteDrape.NotDrawn"/>), or not all of it
        /// (<see cref="RouteDrape.PartlyDrawn"/>), in a modder's words; null when it is drawn whole or there was no line (B16).</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? RouteNote { get; init; }
        /// <summary>That Base Object Swapper picks this object at random and only the first possibility was tested, in a
        /// modder's words (<see cref="BosHook.RandomNote"/>); null when the game always does the same thing to it.</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? SwapNote { get; init; }
        /// <summary>On a cut row (Blocked, LikelyBlocked): how far the object's lowest surface floats above the floor at the
        /// cut, how far it rises above the floor there, and whether every contact at the cut is on stairs, whole units; the
        /// figures the rule's sentence states, as fields so the app can say them in its own words (item 46). Null when the
        /// rule did not measure them.</summary>
        public int? CutFloat { get; init; }
        /// <summary>The EditorID of the base the object loads with (after the swap layer), when it has one: the app names
        /// the row's object by it, as it names an Overlap row's (item 46).</summary>
        public string? BaseEditorId { get; init; }
        public int? CutRise { get; init; }
        /// <summary>The navmesh record(s) the tested path is on (item 61 (a), B1): those whose triangles the drawn path grounded
        /// on, else the cell's own navmeshes, which the rule measured on.</summary>
        public IReadOnlyList<string>? GroundNavmeshes { get; init; }
        /// <summary>The plugin that wins each of those navmeshes in the checked load order: a blocked path's second party, whose
        /// ground the object stands across (B1, B30).</summary>
        public IReadOnlyList<string>? GroundBy { get; init; }
        /// <summary>The other plugins of the order with a version of those navmeshes, which do not win them: named in the
        /// row's tooltip, never a party (B30).</summary>
        public IReadOnlyList<string>? GroundEditors { get; init; }
        public bool? OnStairs { get; init; }
        /// <summary>On a cut row: the stretch of <see cref="Route"/> where the check's sweep met the object, from the first
        /// sample that met it to the last, as Skyrim-space points on the drawn path, whole units: the place the check found
        /// the path closed, which the app marks on the band (C5). Null when the line was not cut or that stretch is not drawn.</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<int[]>? Closed { get; init; }
        /// <summary>Why the object was not tested, in a modder's words, when the reason is not the verdict's own (B13: it
        /// stands beside a navcut box on a triangle the cut took out whole); null otherwise.</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? NotTested { get; init; }
    }

    /// <summary>A blocked path's ground parties (B30): the plugin that wins each navmesh the path is on in the checked load order
    /// (<paramref name="winnerOf"/>), and the other plugins with a version of them (<paramref name="versionsOf"/>, in load
    /// order), which edited the ground but do not decide it. A navmesh with no winner read gives no party.</summary>
    public static (List<string> Winners, List<string> Editors) Ground(IEnumerable<Mutagen.Bethesda.Plugins.FormKey> navmeshes,
        Func<Mutagen.Bethesda.Plugins.FormKey, string?> winnerOf, Func<Mutagen.Bethesda.Plugins.FormKey, IReadOnlyList<string>?> versionsOf)
    {
        var navs = navmeshes.ToList();
        var winners = navs.Select(winnerOf).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var editors = navs.SelectMany(k => versionsOf(k) ?? Array.Empty<string>())
                          .Where(p => !winners.Contains(p, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return (winners, editors);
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
        v is RouteCutVerdict.Blocked or RouteCutVerdict.LikelyBlocked or RouteCutVerdict.NoLine or RouteCutVerdict.NoThroughRoute or RouteCutVerdict.Unjudgeable;

    public static Row Of(RouteCutVerdict v, string cell, string? mesh, FormKey fk, IReadOnlyList<string> by,
                         int touched, RouteLine? line, string why, bool navcut, string? cellKey = null, float z = float.NaN,
                         IReadOnlyList<System.Numerics.Vector3>? ground = null)
    {
        var l = line;
        bool hasPassage = l is not null && float.IsFinite(l.Passage);
        return new Row(v.ToString(), fk.ToString(), cell, mesh, by, touched,
                       hasPassage ? Round(l!.Passage) : null,
                       l is null ? null : Round(l.PassageLeft), l is null ? null : Round(l.PassageRight),
                       hasPassage ? Round(l!.PassageCap) : null,
                       v == RouteCutVerdict.LikelyBlocked ? DetectorModel.LikelyBlockedPassageShare : null,
                       navcut, why)
        {
            CellKey = cellKey,
            // the line as laid on the ground; a measured line with no ground under it is not drawn at all, and the row says
            // why (B16): drawn flat at the storey's height it would float or sink with nothing to say so
            Route = ground is { Count: >= 2 }
                ? Distinct(ground.Select(p => new[] { (int)MathF.Round(p.X), (int)MathF.Round(p.Y), (int)MathF.Round(p.Z) }))
                : null,
            RouteNote = ground is not { Count: >= 2 } && l is { Points.Length: >= 2 } && float.IsFinite(z) ? RouteDrape.NotDrawn
                      : ground is RouteDrape.Draped { Partly: true, Count: >= 2 } ? RouteDrape.PartlyDrawn : null,
            CutFloat = l is { Cut: true } && float.IsFinite(l.CutFloat) ? Round(l.CutFloat) : null,
            CutRise = l is { Cut: true } && float.IsFinite(l.CutRise) ? Round(l.CutRise) : null,
            OnStairs = l is { Cut: true } ? l.CutOnStairs : null,
            Closed = l is { Cut: true } && ground is { Count: >= 2 } && RouteDrape.Stretch(ground, l.Points, l.CutFrom, l.CutTo) is { } closed
                ? closed.Select(p => new[] { (int)MathF.Round(p.X), (int)MathF.Round(p.Y), (int)MathF.Round(p.Z) }).ToList()
                : null,
        };
    }

    /// <summary>The points with a point equal to the one before it (after rounding) left out.</summary>
    static List<int[]> Distinct(IEnumerable<int[]> pts)
    {
        var res = new List<int[]>();
        foreach (var p in pts)
            if (res.Count == 0 || !res[^1].AsSpan().SequenceEqual(p)) res.Add(p);
        return res;
    }

    public static void Write(string path, IReadOnlyList<string> targets, string population,
                             IReadOnlyDictionary<RouteCutVerdict, int> tally, IReadOnlyList<Row> rows,
                             IReadOnlyList<Judged> judged, Near? near, RouteCutInputs? inputs = null)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var doc = new
        {
            Probe = "blockprobe", Schema = "route-cut-rows/1", MeasurementPolicy = RouteGate.MeasurementPolicy,   // R127
            Targets = targets, Population = population,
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

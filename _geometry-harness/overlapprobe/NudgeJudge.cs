using System.Diagnostics;
using System.Text.Json;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

/// <summary>A nudge candidate's word from the cheap judge (Gate C layer 1): clear, or why not. <paramref name="Inherited"/>:
/// what it crosses that it already crossed at its load-order place, which is not held against it.</summary>
public sealed record NudgeVerdict(int N, bool Clear, bool OtherHit, IReadOnlyList<(FormKey Key, string Who, string Relation)> NewCrossings,
                                  IReadOnlyList<FormKey> NewUnknown, IReadOnlyList<FormKey> Inherited);

/// <summary>overlapprobe --nudge: the cheap judge of a nudge's candidate positions (Gate C). It only chooses; the proof is the
/// probes' re-check of a trial patch, and nothing here says "resolved".
///
/// The rule, its one owner: a candidate is rejected when the subject there still crosses the row's other object, or crosses any
/// object it did not cross at its load-order place (another mod's, the same mod's or the base game's: a nudge must not push an
/// object into a wall the probes never pair), or meets a pair the mesh query cannot decide that was decided at home. Crossings
/// already there at home are not held against it. The predicate is the one this probe pairs with
/// (<see cref="SurfaceQueryOutcome.QueryPlaced"/>), over the same candidates (its geometry, state and marker rules), the base
/// game included; the neighbourhood is chosen by bounds (Gate A side discovery 5): every reference of the 3x3 grid squares
/// around the subject (its cell, for an interior), kept when its bounds come within <c>reach</c> of the subject's.</summary>
public static class NudgeJudge
{
    /// <summary>The subject at its load-order place and at each pose (its rotation and scale kept) against every neighbour whose
    /// bounds reach it.</summary>
    public static (NudgeVerdict Home, IReadOnlyList<NudgeVerdict> Candidates) JudgeAll(SurfaceOverlapCandidate subject, FormKey other,
        IReadOnlyList<SurfaceOverlapCandidate> near, IReadOnlyList<(int N, Vec3 Pos)> poses, Func<int, bool> isBaseGame, Func<int, string> pluginName)
    {
        // the rule and the pair test are the engine's (NudgeJudgeRule, Gate F), the same the app's quick judge calls
        var byKey = near.Where(c => c.Key != subject.Key && c.Win.Space == subject.Win.Space && c.Model is not null).ToDictionary(c => c.Key.ToString());
        var shapes = byKey.Values.Select(Shape).ToList();
        var me = Shape(subject);
        string otherKey = other.ToString();
        string Who(string k)
        {
            var c = byKey[k];
            return isBaseGame(c.Win.Plugin) ? "base game" : c.Win.Plugin == subject.Win.Plugin ? "same mod" : "other mod";
        }
        var home = NudgeJudgeRule.At(me, subject.Win.Pos, shapes, otherKey);
        var homeVerdict = new NudgeVerdict(0, false, home.OtherHit, Array.Empty<(FormKey, string, string)>(),
                                           home.Unknown.Select(k => FormKey.Factory(k)).ToList(), home.Hits.Select(h => FormKey.Factory(h.Key)).ToList());
        var list = new List<NudgeVerdict>();
        foreach (var (n, pos) in poses)
        {
            var w = NudgeJudgeRule.Word(home, NudgeJudgeRule.At(me, pos, shapes, otherKey));
            list.Add(new NudgeVerdict(n, w.Clear, w.OtherHit, w.NewCrossings.Select(h => (FormKey.Factory(h.Key), Who(h.Key), h.Relation)).ToList(),
                                      w.NewUnknown.Select(k => FormKey.Factory(k)).ToList(), w.Inherited.Select(k => FormKey.Factory(k)).ToList()));
        }
        return (homeVerdict, list);
    }

    /// <summary>A candidate as the engine's nudge judge reads it: its model soup at its winning pose, its world soup reused.</summary>
    public static NudgeShape Shape(SurfaceOverlapCandidate c) => new(c.Key.ToString(), c.Model!, c.Win.Pos, c.Win.Rot, c.Win.Scale, c.WorldSoup);

    /// <summary>Which references the judge reads geometry for: the subject's 3x3 grid squares in its worldspace, or its cell
    /// (the engine's rule, <see cref="NudgeQuick.InNeighbourhood"/>, which the app's quick judge applies to a scope too).</summary>
    public static bool InNeighbourhood(Snap subject, Snap s)
        => NudgeQuick.InNeighbourhood(subject.Interior, subject.Space.ToString(), subject.Pos, s.Interior, s.Space.ToString(), s.Pos);

    /// <summary>The neighbourhood of <paramref name="seeds"/> as this probe judges it (Gate F): the candidates it is given (its
    /// population, state gates and strict render soups), each model's soup once, and the objects near them with no readable
    /// shape. The one builder of a <see cref="NudgeScope"/>: <c>--nudge</c> judges it in memory, <c>--nudge-scope</c> writes it
    /// for the app.</summary>
    public static NudgeScope Scope(OverlapIndex idx, IReadOnlyList<SurfaceOverlapCandidate> cands, IReadOnlyList<FormKey> seeds,
                                   IReadOnlyList<(FormKey Key, Snap Pose)> noGeometry, Func<int, bool> isBaseGame, Func<int, string> pluginName, string order,
                                   IReadOnlyCollection<string>? squares = null)
    {
        var models = new List<TriangleSoup>();
        var modelIndex = new Dictionary<TriangleSoup, int>(ReferenceEqualityComparer.Instance);
        var entries = new List<NudgeScope.Entry>();
        foreach (var c in cands)
        {
            if (c.Model is not { } m) continue;
            if (!modelIndex.TryGetValue(m, out int mi)) { mi = models.Count; models.Add(m); modelIndex[m] = mi; }
            entries.Add(new NudgeScope.Entry(c.Key.ToString(), c.Win.Plugin, c.Base.ToString(), mi, c.Win.Pos, c.Win.Rot, c.Win.Scale, c.Win.Space.ToString(), c.Win.Interior));
        }
        int plugins = entries.Count == 0 ? 0 : entries.Max(e => e.Plugin) + 1;
        return new NudgeScope(Enumerable.Range(0, plugins).Select(pluginName).ToList(), Enumerable.Range(0, plugins).Select(isBaseGame).ToList(), models, entries,
                              noGeometry.Select(n => (n.Key.ToString(), n.Pose.Space.ToString(), n.Pose.Pos)).ToList(),
                              seeds.Select(k => k.ToString()).ToList(), order,
                              (squares ?? entries.Where(e => seeds.Any(k => k.ToString() == e.Key)).SelectMany(e => NudgeQuick.NeighbourSquares(e.Interior, e.Space, e.Pos)).Distinct().ToList()).ToList());
    }

    /// <summary>The scope of the placed <paramref name="seeds"/> over this run's index: every candidate in their 3x3 grid squares
    /// (their cell, for an interior), and the obstructing objects there with no readable shape.</summary>
    public static NudgeScope ScopeOver(IReadOnlyList<FormKey> seeds, OverlapIndex idx, Func<Func<FormKey, Snap, bool>, List<SurfaceOverlapCandidate>> candidatesNear,
                                       Func<int, bool> isBaseGame, Func<int, string> pluginName, Func<FormKey, bool> drawnWithoutGeometry, string order)
    {
        var placed = seeds.Select(k => (Key: k, Pose: idx.WinningGeometryPose(k))).Where(x => x.Pose is not null).Select(x => (x.Key, Pose: x.Pose!.Value)).ToList();
        // the neighbourhood rule said as squares: one set lookup per reference, however many objects are asked for
        var squares = placed.SelectMany(p => NudgeQuick.NeighbourSquares(p.Pose.Interior, p.Pose.Space.ToString(), p.Pose.Pos)).ToHashSet(StringComparer.Ordinal);
        bool In(Snap s) => squares.Contains(NudgeQuick.Square(s.Interior, s.Space.ToString(), s.Pos));
        var cands = candidatesNear((k, s) => In(s));
        var keys = cands.Select(c => c.Key).ToHashSet();
        var none = idx.History.Refs.Select(kv => kv.Key)
            .Select(k => (Key: k, Pose: idx.WinningGeometryPose(k)))
            .Where(x => x.Pose is { } s && In(s) && !keys.Contains(x.Key) && drawnWithoutGeometry(x.Key))
            .Select(x => (x.Key, x.Pose!.Value)).ToList();
        return Scope(idx, cands, placed.Select(p => p.Key).ToList(), none, isBaseGame, pluginName, order, squares);
    }

    /// <summary>The state gates of a candidate (the main pass and the nudge's): a load-time chain the run could not read to
    /// the end, or a Base Object Swapper resolution that is random or not one base, sets it aside, counted.</summary>
    public static bool StateGate(OverlapIndex idx, EnableArms arms, PopulationMode popMode, SurfaceOverlapCandidate c, CandidateSkips s)
    {
        return StateGate(idx, arms, popMode, c.Key, s);
    }

    public static bool StateGate(OverlapIndex idx, EnableArms arms, PopulationMode popMode, FormKey key, CandidateSkips s)
    {
        if (popMode != PopulationMode.Flags && !arms.Winner(key).Resolved) { s.EnableStateUnresolved++; return false; }
        if (idx.BosSwaps.TryGetValue(key, out var bos) && (bos.Random || bos.PerSession || bos.PropertiesRandom || bos.Alternatives.Count != 1))
        { s.BosUnresolved++; return false; }
        return true;
    }

    /// <summary>The nudge's candidates among the references <paramref name="include"/> admits: this probe's candidates with the
    /// base game included, through its state gates.</summary>
    public static List<SurfaceOverlapCandidate> Candidates(OverlapIndex idx, Func<FormKey, (TriangleSoup? Soup, char Src, string? Reason)> geometryOf,
        ISet<string> obstructing, Func<FormKey, bool>? enabledOf, Func<FormKey, bool> markerModel, Func<SurfaceOverlapCandidate, CandidateSkips, bool> stateGates,
        Func<FormKey, Snap, bool> include)
        => idx.SurfaceCandidates(geometryOf, obstructing, _ => false, out var nudgeSkips, enabledOf, include, markerModel)
              .Where(c => stateGates(c, nudgeSkips)).ToList();

    /// <summary>An obstructing, present, non-marker reference whose base has no strict render soup: near a nudge, counted, not judged.</summary>
    public static bool NoGeometry(OverlapIndex idx, FormKey k, Func<FormKey, bool>? enabledOf, ISet<string> obstructing, Func<FormKey, bool> markerModel,
                                  Func<FormKey, TriangleSoup?> soupOf)
        => enabledOf?.Invoke(k) != false && idx.RefBase.TryGetValue(k, out var nb) && idx.BaseInfo.TryGetValue(nb, out var nbi) && obstructing.Contains(nbi.Type)
           && DetectorModel.ClassifyHost(nbi.Type, nbi.Edid, idx.BaseIsMarker.Contains(nb)) != HostClass.Marker && !markerModel(nb) && soupOf(nb) is null;

    static float[] P(JsonElement e) => e.EnumerateArray().Select(x => x.GetSingle()).ToArray();

    /// <summary>The --nudge mode: read the request, judge, write the answer; exit 0 with an answer, 2 with a one-sentence
    /// refusal in the answer and on stderr. The judging is the app's: <see cref="NudgeQuick"/> over this run's scope.</summary>
    public static int Run(string requestPath, string outPath, OverlapIndex idx, Func<Func<FormKey, Snap, bool>, List<SurfaceOverlapCandidate>> candidatesNear,
                          Func<int, bool> isBaseGame, Func<int, string> pluginName, Func<FormKey, bool> drawnWithoutGeometry, string order)
    {
        var clock = Stopwatch.StartNew();
        int Refuse(string why)
        {
            File.WriteAllText(outPath, JsonSerializer.Serialize(new { schema = "nudge-answer/1", refused = why }, new JsonSerializerOptions { WriteIndented = true }));
            Console.Error.WriteLine(why);
            return 2;
        }
        JsonDocument req;
        try { req = JsonDocument.Parse(File.ReadAllText(requestPath)); }
        catch (Exception ex) when (ex is IOException or JsonException) { return Refuse($"the nudge request {requestPath} could not be read ({ex.Message}); ask for the nudge again."); }
        using var _ = req;
        var root = req.RootElement;
        if (!FormKey.TryFactory(root.GetProperty("subject").GetString() ?? "", out var sk) || !FormKey.TryFactory(root.GetProperty("other").GetString() ?? "", out var ok))
            return Refuse("the nudge request does not name its object and the conflict's other object as FormKeys; ask for the nudge again.");
        float reach = root.TryGetProperty("reach", out var r) ? r.GetSingle() : 137f;
        var scope = ScopeOver(new[] { sk }, idx, candidatesNear, isBaseGame, pluginName, drawnWithoutGeometry, order);
        Vec3? home = root.TryGetProperty("home", out var h) && P(h) is { Length: 3 } hp ? new Vec3(hp[0], hp[1], hp[2]) : null;
        var (judge, refused) = NudgeQuick.Prepare(scope, sk.ToString(), ok.ToString(), home, reach);
        if (judge is null) return Refuse(refused!);
        var poses = root.GetProperty("candidates").EnumerateArray().Select(c => (c.GetProperty("n").GetInt32(), P(c.GetProperty("position")) is var p ? new Vec3(p[0], p[1], p[2]) : default)).ToList();
        var words = judge.Judge(poses);
        string Name(string k) => $"{k} [{judge.PluginOf(k)}]";
        var answer = new
        {
            schema = "nudge-answer/1", subject = sk.ToString(), other = ok.ToString(), refused = (string?)null,
            rule = "rejected when it still crosses the other object, or crosses any object (another mod's, the same mod's or the base game's) it did not cross at its load-order place, or meets a pair the mesh query cannot decide; crossings already there at home are not held against it",
            home = new { otherHit = judge.Home.OtherHit, crossings = judge.Home.Hits.Select(x => Name(x.Key)).ToList(), undecided = judge.Home.Unknown.Select(Name).ToList() },
            neighbours = judge.Near.Count, noGeometry = judge.NoGeometry,
            candidates = words.Select(v => new
            {
                n = v.N, clear = v.Word.Clear, otherHit = v.Word.OtherHit,
                newCrossings = v.Word.NewCrossings.Select(c => $"{c.Key} ({judge.Who(c.Key)}, {judge.PluginOf(c.Key)})").ToList(),
                newUndecided = v.Word.NewUnknown.Select(Name).ToList(), inherited = v.Word.Inherited.Select(Name).ToList(),
            }).ToList(),
            seconds = clock.Elapsed.TotalSeconds,
        };
        File.WriteAllText(outPath, JsonSerializer.Serialize(answer, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"nudge: {sk} against {judge.Near.Count:N0} neighbour(s) by bounds ({judge.NoGeometry} near it with no readable shape); {words.Count(v => v.Word.Clear)} of {words.Count} candidate(s) clear; {clock.Elapsed.TotalSeconds:0.0} s -> {outPath}");
        return 0;
    }

    /// <summary>The objects a --nudge-scope request names, or the one-sentence refusal when it cannot be read; read before the
    /// load order, so a bad request refuses at once.</summary>
    public static (List<FormKey>? Seeds, string? Refused) ReadScopeSeeds(string requestPath)
    {
        List<FormKey> seeds;
        try
        {
            using var req = JsonDocument.Parse(File.ReadAllText(requestPath));
            seeds = req.RootElement.GetProperty("subjects").EnumerateArray().Select(e => FormKey.TryFactory(e.GetString() ?? "", out var k) ? k : FormKey.Null)
                       .Where(k => !k.IsNull).Distinct().ToList();
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return (null, $"the nudge neighbourhood request {requestPath} could not be read ({ex.Message}); press Nudge again.");
        }
        if (seeds.Count == 0) return (null, "the nudge neighbourhood request names no object as a FormKey; press Nudge again.");
        return (seeds, null);
    }

    /// <summary>The --nudge-scope mode (Gate F): the neighbourhood of every object the request names (<see cref="ReadScopeSeeds"/>),
    /// written for the app's quick judge (<see cref="NudgeScope"/>); exit 0 with the file.</summary>
    public static int RunScope(IReadOnlyList<FormKey> seeds, string outPath, OverlapIndex idx, Func<Func<FormKey, Snap, bool>, List<SurfaceOverlapCandidate>> candidatesNear,
                               Func<int, bool> isBaseGame, Func<int, string> pluginName, Func<FormKey, bool> drawnWithoutGeometry, string order)
    {
        var clock = Stopwatch.StartNew();
        var scope = ScopeOver(seeds, idx, candidatesNear, isBaseGame, pluginName, drawnWithoutGeometry, order);
        scope.Write(outPath);
        long tris = scope.Models.Sum(m => (long)m.TriangleCount);
        Console.WriteLine($"nudge scope: {scope.Seeds.Count} of {seeds.Count} object(s) placed; {scope.Entries.Count:N0} candidate(s), {scope.Models.Count:N0} model(s) ({tris:N0} model triangles), {scope.NoGeometry.Count:N0} with no readable shape; {clock.Elapsed.TotalSeconds:0.0} s -> {outPath}");
        return 0;
    }
}

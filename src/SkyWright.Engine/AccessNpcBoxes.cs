using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

// INVISIBLE BOXES NOBODY MEASURED. A use keeps its verdict only where the check gives the same one with every such box left out of the room (the scene it always read) and with every one of them standing in it, and
// where stepping up on one could not change it.
//
// Why two judgings are enough for any number of boxes, of which each may be solid or not:
//   - with the boxes standing, the strict body is stopped by any it meets, one it could step on as well; only a top so near its feet that no solid of any shape would stop it there is not met (AccessNpcGround.Runs). So a way it is credited with meets none of them, and is there whichever
//     of them are solid. (Were it let on to a low one, two would not be enough: a box that rests on another is a step where both are solid and hangs in the way where the lower one is not.)
//   - an NPC who gets nowhere with none of them there gets nowhere with some of them there, except by standing on one. The walk keeps to the height of the navmesh and never tries that, so a verdict
//     that rests on such a walk is withheld where it came beside a box low enough to step on to (AccessNpcGround.BoxesToStepOn).
// What this gives up: a use whose only way crosses a box low enough to step over is not assessed, although it may work either way.

/// <summary>A setup's scenes with every unsettled box standing but those in <paramref name="without"/>; all else is the setup's own. The doors are put in their position first (<paramref name="posed"/>), and the boxes stand in that room.</summary>
sealed class BoxesStandingView(IAccessArmView of, Func<string, AccessScene, AccessScene> posed, IReadOnlySet<FormKey> without) : IAccessArmView
{
    readonly Dictionary<string, (AccessScene? Of, AccessScene? Standing)> _scenes = new(StringComparer.Ordinal);
    public AccessScene? Scene(string cell)
    {
        var its = of.Scene(cell);
        return _scenes.TryGetValue(cell, out var had) && ReferenceEquals(had.Of, its) ? had.Standing : (_scenes[cell] = (its, its is null ? null : posed(cell, its).WithBoxesStanding(without))).Standing;
    }
    public void LetGo() => _scenes.Clear();
    public IReadOnlyList<string> Cells => of.Cells;
    public AccessPlayableHeights? PlayableHeights => of.PlayableHeights;
    public IReadOnlyList<AccessCandidateUse> Uses(string cell) => of.Uses(cell);
    public IReadOnlyList<AccessArrival> Arrivals(string cell) => of.Arrivals(cell);
    public IReadOnlyList<AccessCandidateUse> UsesOf(string cell) => of.UsesOf(cell);
    public bool? LeadsOutdoors(string cell) => of.LeadsOutdoors(cell);
    public string? CellOf(FormKey reference) => of.CellOf(reference);
    public IReadOnlyList<string>? RoomsBeyond(string cell) => of.RoomsBeyond(cell);
    public AccessAtLoad? AtLoad(FormKey reference) => of.AtLoad(reference);
    public AccessUnreadSwitch? SwitchUnread(FormKey reference) => of.SwitchUnread(reference);
    public IReadOnlyList<AccessSwitchNotRead>? SwitchesNotRead => of.SwitchesNotRead;
    public string Name(FormKey reference) => of.Name(reference);
    public string Place(string cell) => of.Place(cell);
    public string? WinnerPlugin(FormKey reference) => of.WinnerPlugin(reference);
    public IReadOnlyList<AccessUseActor>? ActorsOf(AccessCandidateUse use) => of.ActorsOf(use);
}

/// <summary><paramref name="posed"/> gives a room as the doors stand in it, by the setup it is of (null: one with changes put back, which has the name of the setup they were put back in and is not that setup).</summary>
sealed class BoxesStandingSource(IAccessSceneSource of, Func<string, AccessArmBuild> built, Func<string?, string, AccessScene, AccessScene> posed, IReadOnlySet<FormKey> without) : IAccessSceneSource
{
    AccessArmBuild Standing(AccessArmBuild b, string? arm) => b.View is { } v ? b with { View = new BoxesStandingView(v, (cell, s) => posed(arm, cell, s), without) } : b;
    public AccessArmBuild Build(string arm, IReadOnlyList<RepairUnit> undo) => undo.Count == 0 ? Standing(built(arm), arm) : Standing(of.Build(arm, undo), null);
    public AccessArmBuild Build(string arm, IReadOnlyList<RepairUnit> undo, string baseline) => undo.Count == 0 ? Standing(built(arm), arm) : Standing(of.Build(arm, undo, baseline), null);
}

sealed partial class NpcAccessRun
{
    /// <summary>The runs that judge a use with unsettled boxes standing, by the boxes left out ("": none).</summary>
    readonly Dictionary<string, NpcAccessRun> _boxRuns = new(StringComparer.Ordinal);
    bool _boxesStand, _worksOnly;
    /// <summary>For a run with boxes standing: the run without them, whose rooms it reads.</summary>
    NpcAccessRun? _bareRun;

    /// <summary>A room with boxes standing, laid over the same room without them; the very same room where no box stands in it. Null in a setup only this run has (changes put back).</summary>
    AccessNpcGround? OverBare(string arm, string cell, AccessNpcWalker who, AccessScene scene)
    {
        if (_bareRun is null || !Table || !SavedMoves || _undo.ContainsKey(arm) || _bareRun.Ground(arm, cell, who) is not { } bare) return null;
        if (ReferenceEquals(bare.Scene, scene)) return bare;
        if (scene.BoxesStanding.Count == 0) return null;
        return AccessNpcGround.WithBoxes(bare, scene, _moves.TryGetValue((arm, cell), out var mv) ? mv : _moves[(arm, cell)] = new(scene, _cal));
    }
    double _boxSeconds; int _boxUses;

    /// <summary>How many boxes a walk is stopped by are tried one by one, how often a walk is let on past those it was stopped by, and how many runs are kept.</summary>
    const int BoxesTriedAlone = 4, TimesLetOn = 4, BoxRunsKept = 6;

    /// <summary>The run that judges a use with every unsettled box standing but <paramref name="without"/>, made ready for <paramref name="c"/>. It shares this run's setups, with the doors as this run has them, and nothing it has worked out.</summary>
    NpcAccessRun BoxRun(AccessCandidateUse c, params FormKey[] without)
    {
        string key = string.Join(" ", without.Select(k => k.ToString()).Order(StringComparer.Ordinal));
        if (_boxRuns.Count > BoxRunsKept) foreach (string k in _boxRuns.Keys.Where(k => k != "" && k != key).ToList()) _boxRuns.Remove(k);
        if (!_boxRuns.TryGetValue(key, out var run))
            run = _boxRuns[key] = new(input with { Scenes = new BoxesStandingSource(input.Scenes!, Arm, AsItStands, without.ToHashSet()), Base = null })
            {
                _boxesStand = true, _bareRun = this, SavedMoves = SavedMoves, Table = Table,
                Options = Options with { Progress = null, Heartbeat = null, Point = null, Narrowed = null, GroundBuilt = null, RestsOn = null, Naming = null, Budget = null, Stop = Over },
            };
        run._reachOf.Clear(); run._useAt.Clear(); run._legs.Clear(); run._walks.Clear(); run._rounds.Clear(); run._restsOn.Clear(); run._measurements.Clear();
        (run._serving, run._walkOnly) = (c.Use.ToString(), _walkOnly);
        return run;
    }

    /// <summary>What a run with boxes standing read is what the use rests on too. Not so a setup with changes put back that this run did not read for this very use:
    /// it may know it by its name alone and could not build it, and no repair rests on it, since one the two runs do not both find is not listed. What was tried for other uses (_undo holds every one of the run) says nothing here.</summary>
    void RestsOn(NpcAccessRun run) { _restsOn.UnionWith(run._restsOn.Where(x => !run._undo.ContainsKey(x.Arm) || _restsOn.Any(y => y.Arm == x.Arm)).ToList()); _readBeyond.AddRange(run._readBeyond.Except(_readBeyond).ToList()); }

    void LetGoOfBoxRuns() => _boxRuns.Clear();

    /// <summary>Whether a use works with boxes standing: the walk gets there and nothing on it is open.</summary>
    static bool Works(NpcAccessRun run, AccessCandidateUse c)
    {
        // a reason that cannot be named is asked for only where the walk stops: it does not get there
        run._worksOnly = true;
        try { return run.Proved(AccessArms.Combined, c).Strict is { Failed: null, Held: null }; } catch (NpcNamingFault) { return false; } finally { run._worksOnly = false; }
    }

    AccessUseResult WithBoxes(AccessCandidateUse c, AccessUseResult done)
    {
        if (_boxesStand || done.Outcome.Kind == AccessOutcomeKind.NotAssessed) return done;
        if (Boxes().Count == 0) return done;
        var clock = Stopwatch.StartNew(); _boxUses++;
        try { return Judged(); } finally { _boxSeconds += clock.Elapsed.TotalSeconds; }

        // the unsettled boxes of every room and setup the use rests on, the target's own room first
        List<(string Arm, string Cell, FormKey Key)> Boxes() => [.. _restsOn.Append((Arm: AccessArms.Combined, c.Cell)).Distinct().Where(x => Asked(x.Cell))
            .OrderBy(x => x.Arm == AccessArms.Combined ? 0 : 1).ThenBy(x => x.Cell == c.Cell ? 0 : 1).ThenBy(x => x.Arm, StringComparer.Ordinal).ThenBy(x => x.Cell, StringComparer.Ordinal)
            .SelectMany(x => Arm(x.Arm).View?.Scene(x.Cell) is { UnsettledBoxes.Count: > 0 } s ? s.UnsettledBoxes.Select(b => (x.Arm, x.Cell, s.Refs[b.Ref].Key)) : []).DistinctBy(x => x.Item3)];

        AccessUseResult Judged()
        {
            bool works = done.Outcome.Kind == AccessOutcomeKind.Accessible;
            if (!works && SteppedOn(c, done) is { Count: > 0 } on) return Withheld(on, carries: true);
            var all = BoxRun(c);
            if (works)
            {
                bool still = Works(all, c); var met = still ? [] : all.BoxesMet(c);
                // the use as judged with the boxes there claims no more than what holds without them: whoever gets there past them gets there without them
                if (still && all.AsRead(c) is { Outcome.Kind: AccessOutcomeKind.Accessible } with) { RestsOn(all); return with; }
                RestsOn(all);
                return Withheld(Decisive(met), carries: false);
            }
            AccessUseResult? same = null;
            try { same = all.AsRead(c); } catch (NpcNamingFault) { }
            RestsOn(all);
            // The loss stands where the two runs differ in nothing but what the search for a repair found. A repair stands only where the two agree in the whole row and in every measurement under it: the same change is
            // not the same repair where it was proved otherwise, restores something else or was looked for within other limits
            string key = AccessIdentity.Use(c.Use);
            string Row(NpcAccessRun run, AccessUseResult r)
            {
                // a measurement's number is its place among all of its run's: here it is its place among those of this use
                var its = run._measurements.Where(m => AccessIdentity.Same.Equals(m.UseKey, key)).ToList(); string text = AccessJson.Write(r) + AccessJson.Write(its);
                for (int i = 0; i < its.Count; i++) text = text.Replace($"\"{its[i].Id}\"", $"\"its {i}\"", StringComparison.Ordinal);
                return text;
            }
            static AccessUseResult Bare(AccessUseResult r) => r with { Repairs = [], Needed = [], Search = null, WorkedTogether = [], Notes = [] };
            if (same is null || AccessJson.Write(Bare(done)) != AccessJson.Write(Bare(same))) return Withheld(Boxes(), carries: false);
            if (Row(this, done) == Row(all, same)) return done;
            _measurements.RemoveAll(m => AccessIdentity.Same.Equals(m.UseKey, key));
            return Bare(done) with { Search = done.Search is null ? null : new RepairSearch(false, 0, BoxWhy(Boxes(), false, c, NotAssessedCode.RepairBoxUnsettled), []) };
        }

        // The boxes the answer turns on. A box is named only where the use works again with that one alone taken out; which box is nearest, or first in the room, says nothing.
        // Where no single one does it, those the walk was stopped by, if it works with all of those gone; else every box there is
        IReadOnlyList<(string Arm, string Cell, FormKey Key)> Decisive(IReadOnlyList<FormKey> met)
        {
            var every = Boxes();
            if (every.Count == 1) return every;
            bool Without(params FormKey[] out_) { var run = BoxRun(c, out_); bool works = Works(run, c); RestsOn(run); return works; }
            IReadOnlyList<(string Arm, string Cell, FormKey Key)> These(IEnumerable<FormKey> keys) { var its = keys.ToHashSet(); return [.. every.Where(b => its.Contains(b.Key))]; }
            if (met.Count is > 0 and <= BoxesTriedAlone && met.Where(k => Without(k)).ToList() is { Count: > 0 } alone) return These(alone);
            // past those it was stopped by the walk may be stopped by others
            var gone = met.ToHashSet(); bool through = false;
            for (int i = 0; i < TimesLetOn && gone.Count > 0; i++)
            {
                var run = BoxRun(c, [.. gone]); through = Works(run, c); var more = through ? [] : run.BoxesMet(c); RestsOn(run);
                if (through || more.All(gone.Contains)) break;
                gone.UnionWith(more);
            }
            if (!through) return every;
            // those that shut the way again when put back
            if (gone.Count is > 1 and <= BoxesTriedAlone && gone.Where(k => !Without([.. gone.Where(x => x != k)])).ToArray() is { Length: > 0 } needed && needed.Length < gone.Count && Without(needed)) return These(needed);
            return These(gone);
        }

        // The row starts afresh: nothing the walk without the boxes found is in it, neither whom it got there from nor what it was compared with, nor a repair or the measurements of one
        AccessUseResult Withheld(IReadOnlyList<(string Arm, string Cell, FormKey Key)> boxes, bool carries)
        {
            string key = AccessIdentity.Use(c.Use); _measurements.RemoveAll(m => AccessIdentity.Same.Equals(m.UseKey, key));
            var why = BoxWhy(boxes, carries, c);
            return NotJudgedFor(c, why) with { Outcome = new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.OnTheWay, why) { TiedToNobody = done.Outcome.TiedToNobody, UsersNotJudged = done.Outcome.UsersNotJudged }, HeadRoom = done.HeadRoom };
        }
    }

    /// <summary>The unsettled boxes the strict walk of the combined setup is stopped by at the edge of what it covers, in any room it was in.</summary>
    IReadOnlyList<FormKey> BoxesMet(AccessCandidateUse c) => [.. Covered(AccessArms.Combined, c, AccessPass.Strict).ToList()
        .SelectMany(x => x.Ground.FrontierSolids(x.Reach, AccessPass.Strict, null).Where(x.Ground.Scene.BoxesStanding.Contains).Select(b => x.Ground.Scene.Refs[b].Key)).Distinct().OrderBy(k => k.ToString(), StringComparer.Ordinal)];

    /// <summary>What the walk of a use covered in one setup, room by room, the target's own room first.</summary>
    IEnumerable<(string Cell, AccessNpcGround Ground, IReadOnlySet<int> Reach)> Covered(string arm, AccessCandidateUse c, AccessPass pass)
    {
        string use = c.Use.ToString(), own = "";
        if (_reachOf.TryGetValue((arm, use), out var here)) { own = here.Ground.Scene.Cell.ToString(); yield return (own, here.Ground, here.Reach[pass]); }
        if (_legs.TryGetValue((arm, use, pass), out var leg))
            foreach (var (cell, reached) in leg.Way.Reached.OrderBy(x => x.Key, StringComparer.Ordinal))
                if (cell != own && Ground(arm, cell, leg.Who) is { } g) yield return (cell, g, g.Union(reached));
    }

    /// <summary>For a verdict that rests on a walk that does not get there: the boxes beside what that walk covered that an NPC might step on to. The combined setup's walk bears on every such verdict; an
    /// earlier setup's where the verdict says it was out of reach there too.</summary>
    IReadOnlyList<(string Arm, string Cell, FormKey Key)> SteppedOn(AccessCandidateUse c, AccessUseResult done)
    {
        var arms = done.Outcome.Kind == AccessOutcomeKind.Lost ? [] : done.Comparisons.Where(x => x.NoPreviousUse == NoPreviousUseKind.MeasuredFailure || x.Verdict == AccessComparisonVerdict.NoLoss).Select(x => x.From);
        foreach (var arm in arms.Prepend(AccessArms.Combined).Distinct(StringComparer.Ordinal).ToList())
            if (Covered(arm, c, AccessPass.Generous).ToList().SelectMany(x => x.Ground.BoxesToStepOn(x.Reach).Select(b => (arm, x.Cell, x.Ground.Scene.Refs[b].Key))).ToList() is { Count: > 0 } on) return on;
        return [];
    }

    NotAssessedReason BoxWhy(IReadOnlyList<(string Arm, string Cell, FormKey Key)> boxes, bool carries, AccessCandidateUse c, NotAssessedCode code = NotAssessedCode.NpcBoxUnsettled)
    {
        // one place is said: that of the first room there is any in, and the boxes of other rooms are counted with it as the ways to it
        var it = boxes.OrderBy(b => b.Key.ToString(), StringComparer.Ordinal).Select(b =>
        {
            var view = Arm(b.Arm).View!; var scene = view.Scene(b.Cell)!; int i = scene.Refs.First(r => r.Key == b.Key).Index;
            return (Name: $"{view.Name(b.Key)} from {scene.Refs[i].Plugin}", Box: scene.UnsettledBoxes.First(x => x.Ref == i), Place: view.Place(b.Cell));
        }).ToList();
        string noun = it.Select(x => x.Box.Word).Distinct().ToList() is [var one] ? one : "object", many = noun == "box" ? "boxes" : noun + "s";
        string which = it.Count == 1 ? $"the invisible {noun} {it[0].Name}" : it.Count <= 3 ? $"the invisible {many} {string.Join(", ", it.SkipLast(1).Select(x => x.Name))} and {it[^1].Name}" : $"{it.Count.ToString(CultureInfo.InvariantCulture)} invisible {many}";
        string unknown = it.Count == 1 ? AccessSentences.BoxUnknown(it[0].Box) : "Nothing measured shows whether they stop NPCs or carry them";
        if (carries) unknown += it.Count == 1 ? ". An NPC might also be able to step onto it" : ". An NPC might also be able to step onto one of them";
        return NotAssessedReason.Of(code, ("boxes", which), ("place", string.Join(" and ", it.Select(x => x.Place).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))),
            ("why", unknown), ("target", FormKey.TryFactory(c.Use.Target, out var t) ? Arm(AccessArms.Combined).View!.Name(t) : c.Use.Target));
    }
}

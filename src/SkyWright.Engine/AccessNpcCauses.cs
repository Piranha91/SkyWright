using System.Globalization;
using System.Numerics;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

// THE NPC CHECK'S CAUSE SEARCH (plan 2.8, 12.4, 13.5; brief S2 turn 13 item 2). It runs on a loss the check has already
// decided and changes nothing of the decision: it only adds the repairs, the "needed" facts and the search's state. The
// candidates are the units that differ between the combined setup and the previous state the loss was decided against, in the
// target's room and the rooms behind its doors. Undo sets are built through the scene source (Build(combined, undo set),
// plan 10R.7) and each is measured once: the re-measured rooms answer every use in them. A repair is a set after which the
// use's lost step is reached in the strict pass, by a walk that is a proof (Proved), while every proper subset leaves it out of reach in the generous pass, each
// measurement saved as the proof; reached only in the generous pass, it is "likely, not proved", naming what is unknown.

sealed partial class NpcAccessRun
{
    Dictionary<string, (IReadOnlyList<RepairUnit> Units, string Baseline)> _undo = new(StringComparer.Ordinal);
    readonly Dictionary<(string Arm, string Use), (AccessNpcGround Ground, Dictionary<AccessPass, IReadOnlySet<int>> Reach)> _reachOf = new();
    readonly Dictionary<(string Arm, string Use), IReadOnlySet<int>> _useAt = new();

    /// <summary>What a named NPC's way was followed through: the ground it covered in each room, and each load door it took with the places
    /// before that door and the room it leads into.</summary>
    sealed record NpcFollowed(Dictionary<string, List<IReadOnlySet<int>>> Reached, List<(string From, IReadOnlyList<int> Before, string To)> Ways)
    {
        /// <summary>Each door the walk goes through: its room, the place an NPC comes to it at, and where it comes out.</summary>
        public IReadOnlyList<(string Cell, FormKey Door, Vector3 Here, string To, Vector3 Landing)> Through { get; init; } = [];
        /// <summary>For each door of <see cref="Through"/>, the one of them by which the walk had come to it (-1: from its start). A room can be come into more than once, in parts that do not join.</summary>
        public IReadOnlyList<int> By { get; init; } = [];
        /// <summary>The door by which it first comes to the use's own place, in the order of the fewest doors, else first into the target's room; null where it does not come into that room by a door.</summary>
        public int? Gets { get; init; }
        /// <summary>The places it comes into each room at.</summary>
        public IReadOnlyDictionary<string, HashSet<int>> Arrived { get; init; } = new Dictionary<string, HashSet<int>>();

        /// <summary>The landings met on the way where something stands on the place and the ground there does not lead on to the use: they
        /// open no way, and are said beside a loss.</summary>
        public List<(FormKey Door, string Cell, Vector3 At)> Aside { get; } = [];
    }
    NpcFollowed _followed = new([], []);
    readonly Dictionary<(string Arm, string Use, AccessPass Pass), (AccessNpcWalker Who, NpcFollowed Way)> _legs = new();
    readonly List<AccessMeasurement> _measurements = new();
    readonly HashSet<string> _leaving = new(StringComparer.Ordinal);
    readonly Dictionary<string, HashSet<string>> _roomSets = new(StringComparer.Ordinal);
    readonly HashSet<string> _setsTried = new(StringComparer.Ordinal);
    int _searches, _budgetStops, _pastLikely, _pastLooked, _pastStops;

    string SetupName => input.Setup.Setup?.Name ?? "not identified";

    AccessWork Work()
    {
        var re = Worked().Where(g => _undo.ContainsKey(g.Arm))
                         .SelectMany(g => new[] { AccessPass.Strict, AccessPass.Generous }.Where(p => g.Work[p].Requests > 0).Select(p => (g.Cell, Pass: p, g.Arm)))
                         .GroupBy(x => (x.Cell, x.Pass))
                         .Select(g => new AccessRemeasurement(g.Key.Cell, g.Key.Pass, g.Select(x => x.Arm).Distinct().Count()))
                         .OrderBy(r => r.Cell, StringComparer.Ordinal).ThenBy(r => r.Pass).ToList();
        return new AccessWork(_built, _searches) { UndoSetsTried = _setsTried.Count, UndoSetsLeavingObjects = _leaving.Count, RoomsUndecided = _undecidedRooms.Count, UsesUndecided = _withheld, BudgetStops = _budgetStops, UndoSetsPastLikely = _pastLikely, UndoSetsLookedAt = _pastLooked, PastLikelyStops = _pastStops, Remeasured = re };
    }

    /// <summary>The saved measurement table, every measurement under the run's own configuration key.</summary>
    IReadOnlyList<AccessMeasurement> Measurements()
    {
        string key = Identity().Key;
        return _measurements.Select(m => m with { ConfigurationKey = key }).ToList();
    }

    static string SetKey(IEnumerable<RepairUnit> units) => string.Join("\n", units.Select(u => u.Identity).Order(StringComparer.Ordinal));

    /// <summary>The arm key of the combined setup with <paramref name="units"/> put back to <paramref name="baseline"/>'s versions
    /// (the empty set: the combined setup).</summary>
    string UndoArm(IReadOnlyList<RepairUnit> units, string baseline)
    {
        if (units.Count == 0) return AccessArms.Combined;
        string key = AccessArms.Combined + "|undo|" + baseline + "|" + SetKey(units);
        _undo.TryAdd(key, (units, baseline));
        return key;
    }

    AccessUseResult Search(AccessCandidateUse c, AccessUseResult lost, string baseline, AccessStep lostAt, NpcStepResult cs, NpcStepResult cg)
    {
        _searches++;
        string useKey = AccessIdentity.Use(c.Use), setup = SetupName;
        var view = Arm(AccessArms.Combined).View!;
        string targetName = FormKey.TryFactory(c.Use.Target, out var tk) ? view.Name(tk) : c.Use.Target;
        var untested = new List<NotAssessedReason>();
        var cands = Candidates(c, baseline, untested, targetName, out bool onlyThese, out string? notScanned);
        var targetBase = view.Scene(c.Cell)?.Refs.FirstOrDefault(r => r.Key == tk)?.Base?.ToString();
        var refused = new HashSet<string>(StringComparer.Ordinal);
        int n = _measurements.Count;
        string Save(IReadOnlyList<RepairUnit> undone, AccessPass pass, NpcStepResult? r, string? abort)
        {
            var id = "m" + (++n).ToString(CultureInfo.InvariantCulture);
            _measurements.Add(new AccessMeasurement(id, useKey, setup, "", AccessArms.Combined, baseline, undone, pass,
                                                    abort is null ? AccessMeasurementStatus.Completed : AccessMeasurementStatus.Aborted,
                                                    r is null ? null : LastOf(r), abort) { Held = r?.Held, Further = Further(r) });
            return id;
        }
        bool Reaches(NpcStepResult r) => LastOf(r) is { } s && AccessSteps.AtOrBeyond(ActorClass.Npc, s, lostAt);

        // the combined setup itself: the measurements detection made, saved as the proof's empty subset
        var sets = new Dictionary<string, (string Strict, string Generous, bool StrictOk, bool GenerousOk, string Arm)>(StringComparer.Ordinal)
        {
            [""] = (Save([], AccessPass.Strict, cs, null), Save([], AccessPass.Generous, cg, null), Reaches(cs), Reaches(cg), AccessArms.Combined),
        };
        var repairs = new List<AccessRepair>();
        int tried = 0;
        bool stopped = false;
        int budget = input.Limits.ContinuedMeasurementsPerCell;
        var room = _roomSets.TryGetValue(c.Cell, out var rs) ? rs : _roomSets[c.Cell] = new(StringComparer.Ordinal);
        int max = Math.Min(input.Limits.MaxUndoSetSize, AccessRepair.MaxUnits);
        // a set is refused for what it leaves itself: objects without their switch, or switches that hang on each other. That is not a setup a modder can make, so it is neither measured nor taken as measured to fail, and
        // a larger set is judged for itself. Of a change refused alone it is known which others a set must hold before it can be another matter; any other set asks the setup. Each such undo is said once as not tried
        var hangOn = new Dictionary<string, AccessLeftObjects>(StringComparer.Ordinal);
        var refusedSets = new HashSet<string>(StringComparer.Ordinal); var saidLeft = new HashSet<string>(StringComparer.Ordinal);
        var together = new List<AccessWorkedTogether>();
        bool Leaves(IReadOnlyList<RepairUnit> units) => refusedSets.Contains(SetKey(units)) || units.Any(u => hangOn.TryGetValue(u.Identity, out var left) && left.Still(k => units.Any(x => x.FormKey == k)));
        bool NeverTried(RepairUnit u) => refused.Contains(u.Identity) || hangOn.TryGetValue(u.Identity, out var left) && (left.All.Count >= max || left.Still(k => cands.Any(x => x.FormKey == k)));
        bool OpenedTogether(IReadOnlyList<RepairUnit> units) => together.Any(t => t.Units.All(x => units.Any(u => u.Identity == x.Identity)));
        static bool Holds(IReadOnlyList<RepairUnit> units, AccessRepair r) => r.Units.All(u => units.Any(x => x.Identity == u.Identity));
        for (int k = 1; k <= max && !stopped; k++)
            foreach (var combo in Combinations(cands.Count, k))
            {
                var units = combo.Select(i => cands[i]).ToList();
                if (units.Any(u => refused.Contains(u.Identity)) || Leaves(units) || OpenedTogether(units)) continue;
                // a set holding a repair already found (proved or likely) cannot be a smaller change
                if (repairs.Any(r => Holds(units, r))) continue;
                // every proper subset must have been measured and stayed out of reach in the generous pass
                bool open = true;
                foreach (var sub in ProperSubsets(units).Where(sub => !Leaves(sub)))
                    if (!sets.TryGetValue(SetKey(sub), out var m) || m.GenerousOk) { open = false; break; }
                if (!open) continue;
                if (!Try(units)) break;
            }
        // where only likely repairs were found, a larger set round one of them may leave a way that is proved: a likely one leaves a way that is not
        // settled, for instance because another object still stands on a short way. The sets made of likely repairs alone come first. The bound counts
        // every combination looked at, also one passed over, and each is made only when it is looked at
        bool cut = false;
        int looked = 0, past = 0;
        if (!stopped && repairs.Count > 0 && repairs.All(r => r.Strength == RepairStrength.Likely))
        {
            var likely = repairs.ToList();
            var first = cands.Where(u => likely.Any(r => Holds([u], r) || r.Units.Any(x => x.Identity == u.Identity))).ToList();
            IEnumerable<List<RepairUnit>> Larger(int k)
            {
                foreach (bool alone in new[] { true, false })
                    foreach (var r in likely.Where(r => r.Units.Count < k))
                    {
                        var others = (alone ? first : cands).Where(u => r.Units.All(x => x.Identity != u.Identity)).ToList();
                        foreach (var add in Combinations(others.Count, k - r.Units.Count))
                            yield return cands.Where(u => r.Units.Any(x => x.Identity == u.Identity) || add.Any(i => others[i].Identity == u.Identity)).ToList();
                    }
            }
            for (int k = 2; k <= max && !stopped && !cut && repairs.All(r => r.Strength == RepairStrength.Likely); k++)
                foreach (var units in Larger(k))
                {
                    if (looked >= input.Limits.UndoSetsPastLikely) { cut = true; break; }
                    looked++;
                    if (units.Any(u => refused.Contains(u.Identity)) || Leaves(units) || OpenedTogether(units) || sets.ContainsKey(SetKey(units)) || ProperSubsets(units).Any(sub => !Leaves(sub) && !sets.ContainsKey(SetKey(sub)))) continue;
                    past++;
                    if (!Try(units, larger: true)) break;
                }
            // more changes than the largest set tried holds: what a larger one gives is not known either
            if (!stopped && repairs.All(r => r.Strength == RepairStrength.Likely) && cands.Count(u => !NeverTried(u)) > max) cut = true;
            _pastLikely += past; _pastLooked += looked;
            if (cut) _pastStops++;
        }

        // one set put back and walked; false when the room's budget is used up
        bool Try(List<RepairUnit> units, bool larger = false)
        {
                string key = SetKey(units);
                string measured = baseline + "\n" + key;   // the same units put back to another earlier setup is another measurement
                if (!room.Contains(measured) && room.Count >= budget) { stopped = true; return false; }
                room.Add(measured); _setsTried.Add(measured); tried++;
                string arm = UndoArm(units, baseline);
                var me = Proved(arm, c);
                if (Arm(arm).LeftWithoutSwitch is { Count: > 0 } left)
                {
                    _leaving.Add(measured);
                    Save(units, AccessPass.Strict, null, me.Unbuilt);
                    refusedSets.Add(key);
                    var broken = units.Where(u => left.ContainsKey(u.FormKey)).ToList();
                    if (units.Count == 1) hangOn[units[0].Identity] = left[units[0].FormKey];
                    if (broken.Count(u => saidLeft.Add(u.Identity)) > 0)
                        untested.Add(NotAssessedReason.Of(NotAssessedCode.UndoLeavesObjects, ("unit", string.Join(" together with ", broken.Concat(units.Except(broken)).Select(Word))), ("mod", string.Join(" and ", units.Select(u => u.Plugin).Distinct(StringComparer.OrdinalIgnoreCase))),
                                                          ("left", left[broken[0].FormKey].Would(k => FormKey.TryFactory(k, out var at) ? view.Name(at) : k)), ("target", targetName)));
                    return true;
                }
                if (me.Unbuilt is { } why)
                {
                    Save(units, AccessPass.Strict, null, why);
                    if (units.Count == 1) refused.Add(units[0].Identity);
                    untested.Add(NotAssessedReason.Of(NotAssessedCode.UndoNotPerformed, ("unit", string.Join(" and ", units.Select(Word))), ("target", targetName), ("why", why)));
                    return true;
                }
                if (me.Strict is not { } us || me.Generous is not { } ug)
                {
                    string gone = me.Gone;
                    Save(units, AccessPass.Strict, null, gone);
                    if (units.Count == 1) refused.Add(units[0].Identity);
                    untested.Add(NotAssessedReason.Of(NotAssessedCode.UndoNotPerformed, ("unit", string.Join(" and ", units.Select(Word))), ("target", targetName), ("why", gone)));
                    return true;
                }
                var entry = (Save(units, AccessPass.Strict, us, null), Save(units, AccessPass.Generous, ug, null), Reaches(us), Reaches(ug), arm);
                sets[key] = entry;
                // beside a smaller set that could not be measured, nothing shows that this one is the smallest change
                if (ProperSubsets(units).Any(Leaves))
                {
                    if (entry.Item3) together.Add(new AccessWorkedTogether(useKey, setup, lostAt, units, entry.Item1));
                    return true;
                }
                var subs = ProperSubsets(units).Select(sub => sets[SetKey(sub)].Generous).ToList();
                // the use's own target put back is a repair only where the use then works, every step proved (plan 13.2)
                bool own = units.Any(u => u.FormKey == c.Use.Target || u.Kind == RepairUnitKind.BaseRecord && u.FormKey == targetBase);
                if (own && (us.AsWalked ?? us).Failed is not null) { }
                else if (entry.Item3)
                    repairs.Add(new AccessRepair(useKey, setup, lostAt, units, RepairStrength.Proved, entry.Item1, subs)
                    { Restores = Restored(c, arm, units), NavmeshesBefore = NavmeshesIn(arm, units), AsBefore = larger && onlyThese && units.Count == cands.Count });
                else if (entry.Item4 && !larger)
                    repairs.Add(new AccessRepair(useKey, setup, lostAt, units, RepairStrength.Likely, entry.Item2, subs,
                                                 us.Why ?? NotAssessedReason.Of(NotAssessedCode.NotImplemented, ("part", "that names why the strict pass stopped with these changes undone")),
                                                 entry.Item1));
                return true;
        }
        if (stopped) _budgetStops++;

        var proved = repairs.Where(r => r.Strength == RepairStrength.Proved).ToList();
        // a likely repair with another change put back beside it, passed over because some other repair was proved already: that is said, never left out
        bool Left(string at) => !sets.ContainsKey(at);
        string? untried = !stopped && proved.Count > 0 && sets.Keys.Select(k => cands.Where(u => k.Split('\n').Contains(u.Identity)).ToList())
                .Where(m => repairs.Any(r => r.Strength == RepairStrength.Likely && Holds(m, r)) && !proved.Any(r => Holds(m, r)))
                .Any(m => cands.Any(u => !refused.Contains(u.Identity) && !Leaves([.. m, u]) && !OpenedTogether([.. m, u]) && m.All(x => x.Identity != u.Identity) && Left(SetKey([.. m, u])) && !proved.Any(r => Holds([.. m, u], r))))
            ? $"Other combinations of changes were not tried once {string.Join(" or ", proved.Select(r => AccessRepairWords.Undoing(r, c.Use.Target, Word)))} was proved to open a way to {targetName}." : null;
        var every = proved.Count == 0 ? new List<RepairUnit>() : proved[0].Units.Where(u => untried is null && repairs.All(r => r.Units.Any(x => x.Identity == u.Identity)) && together.All(t => t.Units.Any(x => x.Identity == u.Identity))).ToList();
        // needed only by plan 2.8's argument: the most generous world that leaves the unit alone. The engine builds it only
        // where no other unit differs in the rooms followed, so that world is the combined setup itself, already measured out
        // of reach in the generous pass; elsewhere the unit is "part of every repair found". Not claimed either where the
        // target itself differs or a room behind the doors was not followed: something else could then differ
        var needed = new List<NeededFact>();
        if (onlyThese && cands.Count == 1 && every.Count == 1 && untested.Count == 0)
        {
            const string why = "no other change differs between the two setups in the rooms followed";
            needed.Add(new NeededFact(useKey, setup, lostAt, every[0], sets[""].Generous,
                                      Enum.GetValues<NeededDimension>().Select(d => new NeededCoverage(d, [], why)).ToList()));
        }
        string place = view.Place(c.Cell);
        NotAssessedReason? stopAt = stopped && repairs.Count == 0
            ? NotAssessedReason.Of(NotAssessedCode.BlameSearchLimit, ("place", place), ("tried", tried.ToString(CultureInfo.InvariantCulture)),
                                   ("changes", cands.Count.ToString(CultureInfo.InvariantCulture)), ("target", targetName))
            : cut && proved.Count == 0 ? NotAssessedReason.Of(NotAssessedCode.RepairSearchLimit, ("place", place), ("tried", past.ToString(CultureInfo.InvariantCulture)),
                                                              ("changes", cands.Count.ToString(CultureInfo.InvariantCulture)), ("target", targetName))
            : null;
        string? after = stopped && repairs.Count > 0
            ? $"In {place}, the search stopped at its budget after {tried} combinations of the {cands.Count} changes on the way to {targetName}; the repairs listed are those it found before it stopped."
            : null;
        var search = new RepairSearch(!stopped && !(cut && proved.Count == 0) && untried is null && untested.Count == 0, tried, stopAt, untested)
        {
            NeededNotTold = needed.Count == 0 && notScanned is not null && cands.Count == 1 && every.Count == 1 && untested.Count == 0
                ? $"Whether another change would do instead could not be told, because {notScanned} was not scanned." : null,
            Candidates = cands, InEveryRepair = needed.Count > 0 ? new List<RepairUnit>() : every, StoppedAfterRepairs = after, LeftUntried = untried,
            NotIsolatedAmong = repairs.Count == 0 && needed.Count == 0 ? cands.Count : null,
        };
        return lost with { Repairs = repairs, Needed = needed, Search = search, WorkedTogether = together };
    }

    static bool Owns(AccessSelectedMod m, RepairUnit u) =>
        new[] { m.Mod }.Concat(m.Plugins).Concat(m.Folders).Contains(u.Plugin, StringComparer.OrdinalIgnoreCase);

    /// <summary>Plan 13.24 (5) with 13.27 (1): whether a loss that is there with a mod and its masters alone needs the changes of a master
    /// that is itself a mod. Every change in the rooms followed that is not the mod's own is put back to the base game's version: within
    /// reach then, the others are needed; open and not settled then, they are not shown to have no part, and the loss stays with that said. Out of reach then says so only of the mod itself where the same setup without the mod's own
    /// changes is within reach; otherwise the limit is returned, in one sentence.</summary>
    (bool Needed, string? Limit) OthersPart(AccessCandidateUse c, AccessSelectedMod m, AccessStep lostAt)
    {
        var game = AccessPreviousState.BaseGameAlone.Key;
        static IEnumerable<string> Names(AccessArmBuild b) => b.LoadOrder.Select(p => Path.GetFileName(p)!);
        var masters = Names(Arm(AccessPreviousState.MastersAlone(m.Mod).Key)).Except(Names(Arm(game)).Concat(m.Plugins), StringComparer.OrdinalIgnoreCase).ToList();
        if (masters.Count == 0) return (false, null);
        string target = FormKey.TryFactory(c.Use.Target, out var tk) ? Arm(AccessArms.Combined).View!.Name(tk) : c.Use.Target;
        var untested = new List<NotAssessedReason>();
        var all = Candidates(c, game, untested, target, out _, out _);
        // a record the mod only carries on as another mod left it is that other mod's change (plan 13.24 (3))
        var rest = input.Arms!.Selection.Select(x => x.Mod).Where(x => x != m.Mod).ToArray();
        var without = (rest.Length == 0 ? AccessPreviousState.OfArm(AccessArms.WithoutSelection) : AccessPreviousState.ModsOwnArm(rest)).Key;
        var own = Candidates(c, without, untested, target, out _, out _).Where(u => Owns(m, u)).Select(u => (u.Kind, u.Cause)).ToHashSet();
        var others = all.Where(u => !own.Contains((u.Kind, u.Cause))).ToList();
        (bool, string?) Limit(string why) =>
            (false, $"Whether {target} would be out of reach without the changes of {string.Join(" and ", masters)} is not known, because {why}.");
        if (untested.Count > 0) return Limit("not every change in the rooms on the way could be compared with the base game");
        if (others.Count == 0) return (false, null);
        bool Reaches(NpcStepResult? r) => r is not null && LastOf(r) is { } s && AccessSteps.AtOrBeyond(ActorClass.Npc, s, lostAt);
        NpcUseMeasure Of(IReadOnlyList<RepairUnit> units)
        {
            var r = Proved(UndoArm(units, game), c);
            foreach (var (pass, got) in new[] { (AccessPass.Strict, r.Strict), (AccessPass.Generous, r.Generous) })
                _measurements.Add(new AccessMeasurement("m" + (_measurements.Count + 1).ToString(CultureInfo.InvariantCulture), AccessIdentity.Use(c.Use), SetupName, "",
                                                        AccessArms.Combined, game, units, pass, got is null ? AccessMeasurementStatus.Aborted : AccessMeasurementStatus.Completed,
                                                        got is null ? null : LastOf(got), got is null ? r.Unbuilt ?? r.Gone : null) { Held = got?.Held, Further = Further(got) });
            return r;
        }
        var alone = Of(others);
        if (alone.Unbuilt is { } why) return Limit($"the setup with them undone could not be built: {why.TrimEnd('.')}");
        if (Reaches(alone.Strict)) return (true, null);
        // what the walk met that it cannot judge, never only that it did
        string Met(NpcUseMeasure walk, string setup) => $"Whether {target} would be out of reach without the changes of {string.Join(" and ", masters)} is not known. {setup}: "
            + ((walk.Strict?.Held ?? walk.Strict?.Why)?.Sentence ?? $"{target} or its NPC is not placed there.");
        if (alone.Generous is null || Reaches(alone.Generous)) return (true, Met(alone, $"With only the changes of {m.Mod}"));
        var none = Of(all);
        return Reaches(none.Strict) ? (false, null)
            : none.Generous is null || Reaches(none.Generous) ? (false, Met(none, $"With the changes of them and of {m.Mod} undone"))
            : Limit($"the way is cut with them undone even without {m.Mod}");
    }

    /// <summary>What stops a walk further on that is held at its start already.</summary>
    static NotAssessedReason? Further(NpcStepResult? r) => r?.AsWalked?.Why is { } on && !on.Equals(r.Held) ? on : null;

    /// <summary>The last step a pass established: every step when nothing failed, else the step before the one that failed
    /// (null when it failed at the start).</summary>
    static AccessStep? LastOf(NpcStepResult r) => r.Failed is { } f ? AccessSteps.LastBefore(ActorClass.Npc, f) : r.Last;

    static IEnumerable<int[]> Combinations(int n, int k)
    {
        var idx = Enumerable.Range(0, k).ToArray();
        if (k > n) yield break;
        while (true)
        {
            yield return (int[])idx.Clone();
            int i = k - 1;
            while (i >= 0 && idx[i] == n - k + i) i--;
            if (i < 0) yield break;
            idx[i]++;
            for (int j = i + 1; j < k; j++) idx[j] = idx[j - 1] + 1;
        }
    }

    /// <summary>Every proper subset of <paramref name="units"/>, the empty set included.</summary>
    static IEnumerable<List<RepairUnit>> ProperSubsets(IReadOnlyList<RepairUnit> units)
    {
        for (int mask = 0; mask < (1 << units.Count) - 1; mask++)
            yield return Enumerable.Range(0, units.Count).Where(i => (mask & (1 << i)) != 0).Select(i => units[i]).ToList();
    }

    static string Word(RepairUnit u) => u.Label ?? $"{u.FormKey} of {u.Plugin}";

    // ---- the candidates (plan 2.8) ------------------------------------------------------------------------------------------

    /// <summary>Every unit that differs between the combined setup and <paramref name="baseline"/> in the target's room and the
    /// rooms behind its doors (followed in either setup up to the door-follow depth), in plan 2.8's order: those touching what the earlier setup
    /// reached, those touching the combined setup's generous reach, then the rest; within each, by identity. The reach is the
    /// target's room's; a change in a room behind its doors is among the rest. <paramref name="onlyThese"/>: nothing else is
    /// known to differ or left unlooked at (the target is the same in both setups, every room behind the doors was compared).</summary>
    List<RepairUnit> Candidates(AccessCandidateUse c, string baseline, List<NotAssessedReason> untested, string targetName, out bool onlyThese, out string? notScanned)
    {
        // a use of the room's own NPCs starts at the room's arrivals and placed actors: a change elsewhere reaches it only
        // through an arrival; a named actor's walk comes through the other rooms, so each of them has to be compared
        bool named = !AccessActors.IsToken(c.Use.ActorOrClass);
        onlyThese = true;
        notScanned = null;   // a room behind the doors that is not among the scan's rooms
        var comb = Arm(AccessArms.Combined).View!;
        var prev = Arm(baseline).View;
        var head = AccessNpcBody.HeadRoomSpeaksFor(_cal, WithOwner(Judged(c), c.Actors, comb, c.Cell, c), comb.PlayableHeights);
        var h = AccessNpcWalker.Of(_cal, Judged(c), head);
        static HashSet<(FormKey, Vector3)> Came(IAccessArmView? v, string cell) => v is null ? [] : v.Arrivals(cell).Select(a => (a.Door, a.Point)).ToHashSet();
        if (!Came(comb, c.Cell).SetEquals(Came(prev, c.Cell))) onlyThese = false;
        var cells = new List<string>();
        var queue = new Queue<(string Cell, int Depth)>();
        void Visit(string cell, int depth) { if (!cells.Contains(cell)) { cells.Add(cell); queue.Enqueue((cell, depth)); } }
        Visit(c.Cell, 0);
        while (queue.Count > 0)
        {
            var (cell, depth) = queue.Dequeue();
            foreach (var (arm, v) in new[] { (AccessArms.Combined, comb), (baseline, prev) })
                if (v is not null && Asked(cell) && Ground(arm, cell, h) is { } g)
                    foreach (var d in g.Scene.LoadDoors)
                    {
                        // a door whose far side no record places, or outdoors, or a room not asked for, or past the depth: not compared
                        if (v.CellOf(d.OtherDoor) is { } there && Asked(there) && (depth < input.Limits.DoorFollowDepth || cells.Contains(there))) Visit(there, depth + 1);
                        else if (named)
                        {
                            onlyThese = false;
                            if (v.CellOf(d.OtherDoor) is { } left && !Asked(left)) notScanned ??= v.Place(left);
                        }
                    }
        }

        FormKey.TryFactory(c.Use.Target, out var target);
        (AccessNpcGround Ground, Dictionary<AccessPass, IReadOnlySet<int>> Reach)? combReach = _reachOf.TryGetValue((AccessArms.Combined, c.Use.ToString()), out var cr) ? cr : null;
        (AccessNpcGround Ground, Dictionary<AccessPass, IReadOnlySet<int>> Reach)? prevReach = _reachOf.TryGetValue((baseline, c.Use.ToString()), out var pr) ? pr : null;
        var found = new Dictionary<string, (RepairUnit Unit, int Tier)>(StringComparer.Ordinal);
        void Add(RepairUnit u, bool touchesBefore, bool touchesNow)
        {
            int tier = touchesBefore ? 0 : touchesNow ? 1 : 2;
            if (!found.TryGetValue(u.Identity, out var f) || f.Tier > tier) found[u.Identity] = (u, tier);
        }
        foreach (var cell in cells)
        {
            var ga = Ground(AccessArms.Combined, cell, h);
            var gb = Ground(baseline, cell, h);
            if (ga is null || gb is null)
            {
                untested.Add(NotAssessedReason.Of(NotAssessedCode.UndoNotPerformed, ("unit", "the changes in " + comb.Place(cell)), ("target", targetName),
                                                  ("why", $"the room could not be read in {(ga is null ? "the combined" : "the earlier")} setup")));
                continue;
            }
            var a = ga.Scene.Refs.ToDictionary(r => r.Key);
            var b = gb.Scene.Refs.ToDictionary(r => r.Key);
            // a door that starts open in one of the two alone stands elsewhere there, though its record places it at the same spot
            HashSet<int> opensNow = [.. ga.Scene.Doors.Where(d => d.OpenByDefault).Select(d => d.Ref)], openedThen = [.. gb.Scene.Doors.Where(d => d.OpenByDefault).Select(d => d.Ref)];
            bool Touch(AccessNpcGround g, int owner, (AccessNpcGround Ground, Dictionary<AccessPass, IReadOnlySet<int>> Reach)? at, AccessPass pass) =>
                at is { } x && x.Ground.Scene.Cell.ToString() == cell && g.Bounds(owner) is { } box && Near(x.Ground, x.Reach[pass], box.Min, box.Max);
            foreach (var (k, ra) in a)
            {
                // taking away a target a mod newly places is no repair (plan 13.2); an existing one may be put back
                if (k == target && !b.ContainsKey(k)) { onlyThese = false; continue; }
                if (!b.TryGetValue(k, out var rb))
                {
                    Add(new RepairUnit(RepairUnitKind.PlacedReference, k.ToString(), ra.Plugin, UndoKind.ReferenceRemoved, comb.Name(k)),
                        Touch(ga, ra.Index, prevReach, AccessPass.Strict), Touch(ga, ra.Index, combReach, AccessPass.Generous));
                    continue;
                }
                bool before = Touch(gb, rb.Index, prevReach, AccessPass.Strict) || Touch(ga, ra.Index, prevReach, AccessPass.Strict);
                bool now = Touch(ga, ra.Index, combReach, AccessPass.Generous) || Touch(gb, rb.Index, combReach, AccessPass.Generous);
                bool elsewhere = ra.Position != rb.Position || ra.Rotation != rb.Rotation || ra.Scale != rb.Scale || ra.Base != rb.Base, opens = opensNow.Contains(ra.Index), other = opens != openedThen.Contains(rb.Index);
                if (elsewhere || other)
                    Add(new RepairUnit(RepairUnitKind.PlacedReference, k.ToString(), ra.Plugin, UndoKind.ReferencePutBack, comb.Name(k))
                    {
                        Door = !other || ra.Base != rb.Base ? null : elsewhere ? opens ? AccessDoorChange.MovedAndStartsOpen : AccessDoorChange.MovedAndStartsClosed : opens ? AccessDoorChange.StartsOpen : AccessDoorChange.StartsClosed,
                    }, before, now);
                if (ra.Base != rb.Base) continue;   // another object in its place: the placement is the change
                if (ra.Base is { } bk && ra.BasePlugin != rb.BasePlugin && ra.BasePlugin is { } bp)
                    Add(new RepairUnit(RepairUnitKind.BaseRecord, bk.ToString(), bp, UndoKind.BaseRecordBackToBaseline, "the base record of " + comb.Name(k)), before, now);
                // the same record and model, another file behind it: the mesh file is the change (plan 10R.6)
                else if (ra.ContentSha256 != rb.ContentSha256 && ra.ModelPath is { } model && ra.Provider is { } mod)
                    Add(RepairUnit.MeshFile(mod, model), before, now);
            }
            foreach (var (k, rb) in b)
            {
                if (a.ContainsKey(k) || k == target) continue;
                bool before = Touch(gb, rb.Index, prevReach, AccessPass.Strict), now = Touch(gb, rb.Index, combReach, AccessPass.Generous);
                string name = prev?.Name(k) ?? k.ToString();
                if (comb.WinnerPlugin(k) is { } by && by != rb.Plugin)
                    Add(new RepairUnit(RepairUnitKind.PlacedReference, k.ToString(), by, UndoKind.ReferenceRestored, name), before, now);
                else
                    untested.Add(NotAssessedReason.Of(NotAssessedCode.UndoNotPerformed, ("unit", name), ("target", targetName),
                                                      ("why", "the plugin that takes it out of the combined setup was not found")));
            }
            var na = ga.Scene.Navmeshes.ToDictionary(x => x.Geometry.FormKey);
            var nb = gb.Scene.Navmeshes.ToDictionary(x => x.Geometry.FormKey);
            bool NavTouch(AccessNpcGround g, FormKey mesh, (AccessNpcGround Ground, Dictionary<AccessPass, IReadOnlySet<int>> Reach)? at, AccessPass pass) =>
                at is { } x && x.Ground.Scene.Cell.ToString() == cell && x.Reach[pass].Any(i => x.Ground.Samples[i].Tri.Mesh == mesh)
                || at is { } y && y.Ground.Scene.Cell.ToString() == cell && g.Scene.Navmeshes.FirstOrDefault(m => m.Geometry.FormKey == mesh) is { } nm
                   && Near(y.Ground, y.Reach[pass], new Vector3(nm.Geometry.Min.X, nm.Geometry.Min.Y, nm.Geometry.Min.Z), new Vector3(nm.Geometry.Max.X, nm.Geometry.Max.Y, nm.Geometry.Max.Z));
            foreach (var (k, ma) in na)
            {
                _navmeshRoom[k] = cell;
                bool before = NavTouch(ga, k, prevReach, AccessPass.Strict), now = NavTouch(ga, k, combReach, AccessPass.Generous);
                if (!nb.TryGetValue(k, out var mb))
                    Add(new RepairUnit(RepairUnitKind.NavmeshRecord, k.ToString(), ma.Plugin, UndoKind.NavmeshRemoved, "navmesh " + comb.Place(cell)), before, now);
                else if (ma.Plugin != mb.Plugin)
                    Add(new RepairUnit(RepairUnitKind.NavmeshRecord, k.ToString(), ma.Plugin, UndoKind.NavmeshBackToBaseline, "navmesh " + comb.Place(cell)), before, now);
            }
            foreach (var (k, _) in nb.Where(x => !na.ContainsKey(x.Key)))
                untested.Add(NotAssessedReason.Of(NotAssessedCode.UndoNotPerformed, ("unit", "navmesh " + comb.Place(cell)), ("target", targetName),
                                                  ("why", $"the plugin that takes the navmesh {k} out of the combined setup was not found")));
        }
        return found.Values.OrderBy(f => f.Tier).ThenBy(f => f.Unit.Identity, StringComparer.Ordinal).Select(f => f.Unit).ToList();
    }

    readonly Dictionary<FormKey, string> _navmeshRoom = new();

    /// <summary>The navmeshes these changes put back, as they are in the setup <paramref name="arm"/> that the proof walked; null: none, or none that a later scan could compare.</summary>
    IReadOnlyList<AccessNavmeshState>? NavmeshesIn(string arm, IReadOnlyList<RepairUnit> units) =>
        units.Where(AccessNavmeshProof.IsEdit).Select(u => FormKey.TryFactory(u.FormKey, out var k) && _navmeshRoom.TryGetValue(k, out var cell) && Arm(arm).View?.Scene(cell) is { } scene ? AccessNavmeshState.Of(scene, k).State : null)
             .OfType<AccessNavmeshState>().ToList() is { Count: > 0 } kept ? kept : null;

    /// <summary>Whether a reached sample of <paramref name="g"/> lies within a body's radius and one raster step of the box (in
    /// plan view, at heights the body spans).</summary>
    static bool Near(AccessNpcGround g, IReadOnlySet<int> reach, Vector3 min, Vector3 max)
    {
        float r = g.Body(AccessPass.Generous).Radius + AccessNpcGround.Step;
        foreach (var i in reach)
        {
            var p = g.Samples[i].P;
            if (p.X >= min.X - r && p.X <= max.X + r && p.Y >= min.Y - r && p.Y <= max.Y + r && p.Z <= max.Z + r && p.Z + AccessNpcBody.StandingUnit * 1.3f >= min.Z - r)
                return true;
        }
        return false;
    }

    // ---- what a proved repair restores (plan 2.9 "The join" (b)) -------------------------------------------------------------

    /// <summary>The connections a proved repair restores on the way to this use: with the units undone, each clear move between
    /// two neighbouring samples of the strict reach from a place the combined setup's generous pass reached to one it did not,
    /// where the newly reached ground it leads into holds the use's place (a second way the same undo opens elsewhere is not on
    /// this use's way). A move from one navmesh
    /// triangle to another of one record is that record's edge (when the two share one); over the border of two navmeshes one of which
    /// is among the units, it is each link the combined setup still stores there, from the navmesh and triangle that hold it to the
    /// triangle it names; for a placed reference among the
    /// units whose box the move passes, it is that obstacle on the move between the two triangles. A named NPC's way
    /// is read in every room it passes, the use's place in an earlier room being the places before the doors that lead on.</summary>
    IReadOnlyList<AccessConnection> Restored(AccessCandidateUse c, string arm, IReadOnlyList<RepairUnit> units)
    {
        if (_reachOf.GetValueOrDefault((arm, c.Use.ToString())) is not { Ground: { } gu } undone) return [];
        if (_reachOf.GetValueOrDefault((AccessArms.Combined, c.Use.ToString())) is not { Ground: { } gc } comb) return [];
        if (gu.Scene.Cell != gc.Scene.Cell) return [];
        var res = new Dictionary<string, AccessConnection>(StringComparer.Ordinal);
        RestoredIn(res, units, gu, gc, undone.Reach[AccessPass.Strict], comb.Reach[AccessPass.Generous], _useAt.GetValueOrDefault((arm, c.Use.ToString()), new HashSet<int>()));
        if (_legs.TryGetValue((arm, c.Use.ToString(), AccessPass.Strict), out var way) && _legs.TryGetValue((AccessArms.Combined, c.Use.ToString(), AccessPass.Generous), out var was))
        {
            // the rooms from which a door followed leads towards the target's room, by how many doors are left
            var left = new Dictionary<string, int>(StringComparer.Ordinal) { [c.Cell] = 0 };
            for (int n = 1; way.Way.Ways.Where(w => !left.ContainsKey(w.From) && left.ContainsKey(w.To)).Select(w => w.From).Distinct().ToList() is { Count: > 0 } next; n++)
                foreach (var cell in next) left[cell] = n;
            foreach (var cell in left.Keys.Where(k => k != c.Cell))
                if (Ground(arm, cell, way.Who) is { } a && Ground(AccessArms.Combined, cell, was.Who) is { } b)
                    RestoredIn(res, units, a, b, a.Union(way.Way.Reached[cell].ToList()), b.Union(was.Way.Reached.GetValueOrDefault(cell) ?? []),
                               way.Way.Ways.Where(w => w.From == cell && left.TryGetValue(w.To, out var n) && n < left[cell]).SelectMany(w => w.Before).ToHashSet());
        }
        return res.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Value).ToList();
    }

    /// <summary><see cref="Restored"/> in one room: the ground reached with the units undone, the ground reached now, and the places the way
    /// goes to there.</summary>
    static void RestoredIn(Dictionary<string, AccessConnection> res, IReadOnlyList<RepairUnit> units, AccessNpcGround gu, AccessNpcGround gc,
                           IReadOnlySet<int> reach, IReadOnlySet<int> reachedNow, IReadOnlySet<int> goal)
    {
        static (int, int, int) Key(Vector3 p) => ((int)MathF.Round(p.X), (int)MathF.Round(p.Y), (int)MathF.Round(p.Z));
        var was = reachedNow.Select(i => Key(gc.Samples[i].P)).ToHashSet();
        var fresh = reach.Where(i => !was.Contains(Key(gu.Samples[i].P))).ToHashSet();
        var at = reach.GroupBy(i => (gu.Samples[i].I, gu.Samples[i].J)).ToDictionary(g => g.Key, g => g.ToList());
        IEnumerable<int> Beside(int i)
        {
            var a = gu.Samples[i];
            foreach (var (di, dj) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                if (at.TryGetValue((a.I + di, a.J + dj), out var nbs))
                    foreach (var j in nbs) if (gu.Clear(a.P, gu.Samples[j].P, AccessPass.Strict)) yield return j;
        }
        var navUnits = units.Where(u => u.Kind == RepairUnitKind.NavmeshRecord).Select(u => u.FormKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // the newly reached ground joined to the use's place. One record may hold edits that have nothing to do with each other, and the ground
        // each opens may touch: a move into new ground belongs to this use's way back only where it gets to the use through the fewest separate
        // edits, so another edit's connections are not taken for this use's (plan 13.217)
        var edits = Edits(gu, gc, navUnits);
        var toUse = new Dictionary<int, List<int>>();   // each place of the new ground with the last edit passed on a way from the use to it
        var known = new Dictionary<(int Sample, int Last), int>();
        var walk = new LinkedList<(int Sample, int Last, int Edits)>();
        void To(int j, int last, int count)
        {
            if (edits.TryGetValue(gu.Samples[j].Tri, out var edit) && edit != last) { last = edit; count++; }
            if (known.TryGetValue((j, last), out var had) && had <= count) return;
            if (!known.ContainsKey((j, last))) (toUse.TryGetValue(j, out var lasts) ? lasts : toUse[j] = new()).Add(last);
            known[(j, last)] = count;
            // fewest edits first: a step inside the same edit, or over ground no edit changed, adds none
            if (walk.First is { } f && count > f.Value.Edits) walk.AddLast((j, last, count)); else walk.AddFirst((j, last, count));
        }
        foreach (var i in goal.Where(fresh.Contains)) To(i, -1, 0);
        while (walk.First is { } next)
        {
            walk.RemoveFirst();
            var (i, last, count) = next.Value;
            if (known[(i, last)] < count) continue;
            foreach (var j in Beside(i)) if (fresh.Contains(j)) To(j, last, count);
        }
        // (asked only where there is more than one edit: it looks at every move into the new ground once more)
        int fewest = edits.Values.Distinct().Count() < 2 ? int.MaxValue : reach.Where(i => was.Contains(Key(gu.Samples[i].P))).SelectMany(i => Beside(i).Where(toUse.ContainsKey).Select(j => Through(i, j))).DefaultIfEmpty(0).Min();
        // the edits passed on the way from the use over new ground j to reached ground i, that ground's own triangle with them: a place on
        // the edge of a cut is reached now and still belongs to the triangle that was cut
        int Through(int i, int j) => toUse[j].Min(last => known[(j, last)] + (edits.TryGetValue(gu.Samples[i].Tri, out var edit) && edit != last ? 1 : 0));
        var refUnits = units.Where(u => u.Kind == RepairUnitKind.PlacedReference).ToList();
        foreach (var i in reach)
        {
            var a = gu.Samples[i];
            if (!was.Contains(Key(a.P))) continue;
            foreach (var j in Beside(i))
            {
                if (!toUse.ContainsKey(j) || fewest != int.MaxValue && Through(i, j) > fewest) continue;
                var b = gu.Samples[j];
                if (a.Tri.Mesh == b.Tri.Mesh && a.Tri.Index != b.Tri.Index && navUnits.Contains(a.Tri.Mesh.ToString())
                    && SharedEdge(gu, a.Tri, b.Tri) is { } e)
                {
                    var edge = AccessConnections.NavmeshEdge(a.Tri.Mesh.ToString(), a.Tri.Index, b.Tri.Index, e.A, e.B);
                    res.TryAdd(edge.Key, edge);
                }
                if (a.Tri.Mesh != b.Tri.Mesh && (navUnits.Contains(a.Tri.Mesh.ToString()) || navUnits.Contains(b.Tri.Mesh.ToString())))
                    foreach (var link in LinksOver(gu, gc, a.Tri.Mesh, b.Tri.Mesh, a.P, b.P).Concat(LinksOver(gu, gc, b.Tri.Mesh, a.Tri.Mesh, a.P, b.P)))
                        res.TryAdd(link.Key, link);
                foreach (var u in refUnits)
                    if (FormKey.TryFactory(u.FormKey, out var rk) && gc.Scene.Refs.FirstOrDefault(r => r.Key == rk) is { } placed
                        && gc.Bounds(placed.Index) is { } box && Crosses(a.P, b.P, box.Min, box.Max, gc.Body(AccessPass.Generous).Radius))
                    {
                        var o = AccessConnections.Obstacle(u.FormKey, new AccessTransition(a.Tri.Mesh.ToString(), a.Tri.Index.ToString(CultureInfo.InvariantCulture), b.Tri.Index.ToString(CultureInfo.InvariantCulture), false));
                        res.TryAdd(o.Key, o);
                    }
            }
        }
    }

    /// <summary>The separate edits <paramref name="records"/> hold: each triangle the combined setup no longer has as it stands with the units
    /// undone, numbered by the group of such triangles it shares edges with. Triangles that meet in a corner alone are not joined there, as an
    /// NPC's walk is not.</summary>
    static Dictionary<NavGraph.TriRef, int> Edits(AccessNpcGround undone, AccessNpcGround now, IReadOnlySet<string> records)
    {
        var res = new Dictionary<NavGraph.TriRef, int>();
        static (int, int, int) At(NavmeshGeometry nm, int k) => ((int)MathF.Round(nm.Vertices[k].X * 8), (int)MathF.Round(nm.Vertices[k].Y * 8), (int)MathF.Round(nm.Vertices[k].Z * 8));
        static (int, int, int)[] Corners(NavmeshGeometry nm, NavTri t) => [.. new[] { At(nm, t.A), At(nm, t.B), At(nm, t.C) }.Order()];
        int edits = 0;
        foreach (var nm in undone.Scene.Navmeshes.Select(n => n.Geometry).Where(n => records.Contains(n.FormKey.ToString())))
        {
            var left = now.Scene.Navmeshes.Where(n => n.Geometry.FormKey == nm.FormKey && !n.Geometry.Deleted)
                .SelectMany(n => n.Geometry.Triangles.Where(t => !NavmeshReach.IsDeleted((ushort)t.Flags)).Select(t => Corners(n.Geometry, t))).Select(c => (c[0], c[1], c[2])).ToHashSet();
            var byEdge = new Dictionary<((int, int, int), (int, int, int)), List<int>>();
            var changed = new Dictionary<int, (int, int, int)[]>();
            for (int i = 0; i < nm.Triangles.Count; i++)
            {
                if (NavmeshReach.IsDeleted((ushort)nm.Triangles[i].Flags)) continue;
                var c = Corners(nm, nm.Triangles[i]);
                if (left.Contains((c[0], c[1], c[2]))) continue;
                changed[i] = c;
                foreach (var e in new[] { (c[0], c[1]), (c[1], c[2]), (c[0], c[2]) }) (byEdge.TryGetValue(e, out var l) ? l : byEdge[e] = new()).Add(i);
            }
            foreach (var start in changed.Keys)
            {
                if (!res.TryAdd(new(nm.FormKey, start), edits)) continue;
                var todo = new Stack<int>([start]);
                while (todo.Count > 0)
                    if (changed[todo.Pop()] is var c)
                        foreach (var e in new[] { (c[0], c[1]), (c[1], c[2]), (c[0], c[2]) })
                            foreach (var j in byEdge[e]) if (res.TryAdd(new(nm.FormKey, j), edits)) todo.Push(j);
                edits++;
            }
        }
        return res;
    }

    /// <summary>The links from one navmesh to another that the move p to q uses with the units undone, as the combined setup stores them: a
    /// link is found again by the edge it leaves over, since a navmesh cut anew numbers its triangles anew.</summary>
    static IEnumerable<AccessConnection> LinksOver(AccessNpcGround undone, AccessNpcGround now, FormKey from, FormKey to, Vector3 p, Vector3 q)
    {
        var used = BorderLinks(undone, from, to).Where(l => Meets(p, q, l.A, l.B)).ToList();
        return BorderLinks(now, from, to).Where(l => used.Any(u => Near(u.A, l.A) && Near(u.B, l.B) || Near(u.A, l.B) && Near(u.B, l.A)))
            .Select(l => AccessConnections.NavmeshLink(from.ToString(), to.ToString(), l.Target, l.Source));
        static bool Near(Vector3 x, Vector3 y) => Vector3.DistanceSquared(x, y) < 0.01f;
    }

    /// <summary>Every link a navmesh record stores to another, with the triangle and the edge that hold it.</summary>
    static IEnumerable<(int Source, int Target, Vector3 A, Vector3 B)> BorderLinks(AccessNpcGround g, FormKey from, FormKey to)
    {
        if (g.Scene.Navmeshes.FirstOrDefault(n => n.Geometry.FormKey == from)?.Geometry is not { EdgeLinks: { } table } nm) yield break;
        Vector3 V(int k) => new(nm.Vertices[k].X, nm.Vertices[k].Y, nm.Vertices[k].Z);
        for (int i = 0; i < nm.Triangles.Count; i++)
        {
            var t = nm.Triangles[i];
            foreach (var (link, bit, a, b) in new[] { (t.EdgeLink01, 0x01, t.A, t.B), (t.EdgeLink12, 0x02, t.B, t.C), (t.EdgeLink20, 0x04, t.C, t.A) })
                if ((t.Flags & bit) != 0 && link >= 0 && link < table.Count && table[link].Mesh == to) yield return (i, table[link].TriangleIndex, V(a), V(b));
        }
    }

    /// <summary>Whether the move p to q meets the edge a to b in plan view.</summary>
    static bool Meets(Vector3 p, Vector3 q, Vector3 a, Vector3 b)
    {
        static float Side(Vector3 o, Vector3 d, Vector3 x) => (d.X - o.X) * (x.Y - o.Y) - (d.Y - o.Y) * (x.X - o.X);
        return Side(p, q, a) * Side(p, q, b) <= 0 && Side(a, b, p) * Side(a, b, q) <= 0;
    }

    static (Vector3 A, Vector3 B)? SharedEdge(AccessNpcGround g, NavGraph.TriRef t1, NavGraph.TriRef t2)
    {
        var nm = g.Scene.Navmeshes.FirstOrDefault(n => n.Geometry.FormKey == t1.Mesh)?.Geometry;
        if (nm is null || t1.Index >= nm.Triangles.Count || t2.Index >= nm.Triangles.Count) return null;
        Vector3 V(int k) => new(nm.Vertices[k].X, nm.Vertices[k].Y, nm.Vertices[k].Z);
        var x = nm.Triangles[t1.Index]; var y = nm.Triangles[t2.Index];
        var p = new[] { V(x.A), V(x.B), V(x.C) }; var q = new[] { V(y.A), V(y.B), V(y.C) };
        var shared = p.Where(v => q.Any(w => Vector3.DistanceSquared(v, w) < 0.01f)).ToList();
        return shared.Count == 2 ? (shared[0], shared[1]) : null;
    }

    /// <summary>Whether the move a to b, widened by <paramref name="r"/>, meets the box in plan view.</summary>
    static bool Crosses(Vector3 a, Vector3 b, Vector3 min, Vector3 max, float r)
    {
        for (int s = 0; s <= 8; s++)
        {
            var p = Vector3.Lerp(a, b, s / 8f);
            if (p.X >= min.X - r && p.X <= max.X + r && p.Y >= min.Y - r && p.Y <= max.Y + r) return true;
        }
        return false;
    }
}

using HarnessShared;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;

// CHECK 2's DECISIONS (Program.cs): where a package puts an actor, which alias pairs the quest states, which pairs came
// apart and survive the reach filter, and which of them are emitted. Held in their own classes so --self-test runs exactly
// the code a real run runs; Program.cs keeps the console text, the sweep and the emit writing.

/// <summary>Where an alias's reference can stand: a non-actor stays at its placement; an actor by its packages, resolved
/// against the winning order (the DECISION on what the numbers mean is DetectorModel.ClassifyReach).</summary>
sealed class ActorReach
{
    readonly Dictionary<FormKey, PackFacts> packFacts; readonly Func<FormKey, Snap?> Winning;
    readonly Dictionary<FormKey, FormKey> refBase; readonly Dictionary<FormKey, FormKey[]> npcPackages; readonly HashSet<FormKey> npcTemplated;

    public ActorReach(Dictionary<FormKey, PackFacts> packFacts, Func<FormKey, Snap?> winning, Dictionary<FormKey, FormKey> refBase,
                      Dictionary<FormKey, FormKey[]> npcPackages, HashSet<FormKey> npcTemplated)
    {
        this.packFacts = packFacts; Winning = winning; this.refBase = refBase; this.npcPackages = npcPackages; this.npcTemplated = npcTemplated;
    }

    public DetectorModel.PackageAnchor? AnchorOf(FormKey packageKey, Snap at)
    {
        if (!packFacts.TryGetValue(packageKey, out var f)) return null;
        if (f.Locations.Count == 0)
            return new DetectorModel.PackageAnchor(false, false, false, null, 0, f.Scheduled, f.ScheduleMinutes);

        bool allAtPlacement = true, anyUnresolved = false;
        float? worst = null;
        uint reach = 0;
        foreach (var (arm, radius, link) in f.Locations)
        {
            if (arm == PackFacts.EditorArm || arm == PackFacts.SelfArm) { reach = Math.Max(reach, radius); continue; }
            allAtPlacement = false;
            // Only a placed reference has a position this order can read. A cell, a keyword, an
            // object type, an alias and the player all resolve at run time or not at all.
            if (arm != PackFacts.RefArm || link.IsNull || Winning(link) is not { } w || w.Cell != at.Cell)
            { anyUnresolved = true; continue; }
            // HORIZONTAL distance. A package radius bounds where an actor wanders on the floor; the
            // anchor for a temple's sandbox sits 328u above the priests' heads, and counting that gap
            // put Rorlund 8u outside a radius he is 404u inside of.
            float d = DistXY(w.Pos, at.Pos);
            if (d > radius) worst = MathF.Max(worst ?? 0f, d);
            else reach = Math.Max(reach, (uint)MathF.Ceiling(d + radius));
        }
        return new DetectorModel.PackageAnchor(true, allAtPlacement, anyUnresolved, worst, reach,
                                               f.Scheduled, f.ScheduleMinutes);
    }

    /// <summary>Whether the reference is a character, who has routines of their own; anything else stays where it is placed.</summary>
    public bool IsActor(FormKey refKey) => npcPackages.ContainsKey(refBase.GetValueOrDefault(refKey));

    public (ReachVerdict Verdict, uint Radius, string Why) ReachOf(FormKey refKey, Snap at, bool byCoverage = false)
    {
        var baseKey = refBase.GetValueOrDefault(refKey);
        if (!npcPackages.TryGetValue(baseKey, out var pkgs))
            return (ReachVerdict.PlacementBound, 0, "not an actor: it stays where it is placed");
        return DetectorModel.ClassifyReach(pkgs.Select(k => AnchorOf(k, at)).ToArray(),
                                           npcTemplated.Contains(baseKey), byCoverage);
    }

    static float DistXY(Vec3 a, Vec3 b)
    {
        float dx = a.X - b.X, dy = a.Y - b.Y;
        return MathF.Sqrt(dx * dx + dy * dy);
    }
}


/// <summary>The alias pairs a quest STATES belong together: two actors of one of its scenes, or an alias whose package
/// targets another alias. Every other pair is proximity only. Each pair carries the plugin that stated it: the writer of the
/// package's targets, or <see cref="ByTheQuest"/> when a scene does. A pair several records state keeps the earliest.</summary>
static class AliasStated
{
    /// <summary>The emit's coverage line for these pairs.</summary>
    public const string Population = "pairs of roles that quests name";

    /// <summary>The pair is as old as the quest's own roles.</summary>
    public const int ByTheQuest = -1;

    /// <summary>An unordered alias pair.</summary>
    public static (int, int) Pair(int a, int b) => a <= b ? (a, b) : (b, a);

    static bool IsPlayerRef(FormKey k) => k.ID == 0x14;

    public static FormKey? AliasRef(AliasInfo a, Dictionary<FormKey, List<FormKey>> npcPlaced)
    {
        if (a.Forced is { } f) return IsPlayerRef(f) ? null : f;
        if (a.UniqueNpc is { } n && npcPlaced.TryGetValue(n, out var l) && l.Count == 1) return l[0];
        return null;
    }

    public static Dictionary<FormKey, Dictionary<(int, int), int>> Of(Dictionary<FormKey, (FormKey Quest, int[] Actors)> scenes,
                                                                     Dictionary<FormKey, QuestInfo> quests, Dictionary<FormKey, PackTargets> packageTargets)
    {
        var statedPairs = new Dictionary<FormKey, Dictionary<(int, int), int>>();   // quest -> unordered alias pairs, each with who stated it

        void AddStated(FormKey quest, int a, int b, int by)
        {
            if (a == b) return;
            if (!statedPairs.TryGetValue(quest, out var set)) statedPairs[quest] = set = new Dictionary<(int, int), int>();
            var pair = Pair(a, b);
            set[pair] = set.TryGetValue(pair, out var was) ? Math.Min(was, by) : by;
        }

        foreach (var sc in scenes.Values)
        {
            if (sc.Quest.IsNull || sc.Actors.Length < 2) continue;
            for (int i = 0; i < sc.Actors.Length; i++)
                for (int j = i + 1; j < sc.Actors.Length; j++)
                    AddStated(sc.Quest, sc.Actors[i], sc.Actors[j], ByTheQuest);
        }

        foreach (var q in quests.Values)
            foreach (var a in q.Aliases)
                foreach (var pk in a.Packages)
                    if (packageTargets.TryGetValue(pk, out var targets))
                        foreach (var t in targets.Aliases)
                            AddStated(q.Key, a.Id, t, targets.Plugin);
        return statedPairs;
    }
}
/// <summary>CHECK 2's split test over every winning quest: each alias resolved to its authoring view and its winning
/// placement (counted when it cannot be), each pair judged by DetectorModel.CameApart, then the reach filter, then stated
/// and patched. Each call returns its own coverage counts; nothing carries from one threshold to the next.</summary>
sealed class AliasSplits
{
    readonly Dictionary<FormKey, QuestInfo> quests; readonly Dictionary<FormKey, List<FormKey>> npcPlaced;
    readonly Dictionary<FormKey, Dictionary<(int, int), int>> statedPairs; readonly bool reachFilter; readonly ActorReach reach;
    readonly Func<AliasInfo, FormKey?> aliasRef; readonly Func<FormKey, int, Snap?> asSeenBy; readonly Func<FormKey, Snap?> winning;
    readonly Func<FormKey, int?> deletedBy; readonly Func<int, int, bool> patchExists; readonly Func<int, string> pluginName; readonly Func<FormKey, string> nameOf, cellOf;

    public AliasSplits(Dictionary<FormKey, QuestInfo> quests, Dictionary<FormKey, List<FormKey>> npcPlaced,
                       Dictionary<FormKey, Dictionary<(int, int), int>> statedPairs, bool reachFilter, ActorReach reach,
                       Func<AliasInfo, FormKey?> aliasRef, Func<FormKey, int, Snap?> asSeenBy, Func<FormKey, Snap?> winning,
                       Func<FormKey, int?> deletedBy, Func<int, int, bool> patchExists, Func<int, string> pluginName, Func<FormKey, string> nameOf, Func<FormKey, string> cellOf)
    {
        this.quests = quests; this.npcPlaced = npcPlaced; this.statedPairs = statedPairs; this.reachFilter = reachFilter; this.reach = reach;
        this.aliasRef = aliasRef; this.asSeenBy = asSeenBy; this.winning = winning; this.deletedBy = deletedBy;
        this.patchExists = patchExists; this.pluginName = pluginName; this.nameOf = nameOf; this.cellOf = cellOf;
    }

    FormKey? AliasRef(AliasInfo a) => aliasRef(a);
    Snap? AsSeenBy(FormKey refKey, int byPlugin) => asSeenBy(refKey, byPlugin);
    Snap? Winning(FormKey refKey) => winning(refKey);
    (ReachVerdict Verdict, uint Radius, string Why) ReachOf(FormKey refKey, Snap at, bool byCoverage = false) => reach.ReachOf(refKey, at, byCoverage);
    bool PatchExists(int questPlugin, int moverPlugin) => patchExists(questPlugin, moverPlugin);
    string PluginName(int p) => pluginName(p);
    string NameOf(FormKey refKey) => nameOf(refKey);
    string CellOf(FormKey c) => cellOf(c);
    static (int, int) Pair(int a, int b) => AliasStated.Pair(a, b);
    static void Bump(Dictionary<string, int> d, string k) => d[k] = d.GetValueOrDefault(k) + 1;

    /// <summary>The splits --emit writes: stated ones only, each with the records a repair has to touch (the moved references);
    /// a stated split with nothing identifiable moved is not judgeable and not written.</summary>
    public static IEnumerable<(Split s, List<ConflictRecord> necessary)> Emitted(List<Split> split)
    {
        foreach (var s in split.Where(s => s.Stated))
        {
            // A repair has to reconcile the PLACEMENT that changed. Re-pointing the quest's alias is the
            // other legitimate fix and is reported as an alternative rather than scored, because a patch
            // that overrides the quest may well be doing something unrelated to this pair.
            var necessary = s.MovedRefs.Select(k => new ConflictRecord(k.ToString(), "moved-ref", s.CellThen)).ToList();
            if (necessary.Count == 0) continue;                       // nothing identifiable moved; not judgeable
            yield return (s, necessary);
        }
    }

    /// <summary>The pairs that came apart at the "together" threshold <paramref name="nearU"/>, and what this call judged
    /// and could not.</summary>
    public (List<Split> Split, SplitCoverage Coverage) Find(float nearU)
    {
        var split = new List<Split>();
        long skipNonPositional = 0, skipMultiPlacement = 0, skipNoAuthoringView = 0, skipNoWinning = 0, skipDeleted = 0;
        long statedClear = 0, statedApart = 0;
        var statedUnread = new Dictionary<string, long>(); var statedOutside = new Dictionary<string, long>();
        long aliasesResolved = 0, pairsJudged = 0, reachOverlap = 0, reachReadingDisagrees = 0;
        var reachDropped = new Dictionary<string, int>();
        foreach (var q in quests.Values)
        {
            var resolved = new List<(AliasInfo A, FormKey Ref, Snap Then, Snap Now)>();
            var unread = new Dictionary<int, string>();                 // role -> why it has no position to compare
            var named = statedPairs.GetValueOrDefault(q.Key);           // the pairs this quest names
            var outcome = new Dictionary<(int, int), PairOutcome>();    // what became of each named pair that was compared
            foreach (var a in q.Aliases)
            {
                if (AliasRef(a) is not { } rk)
                {
                    bool several = a.UniqueNpc is { } n0 && npcPlaced.TryGetValue(n0, out var l0) && l0.Count > 1;
                    if (several) skipMultiPlacement++; else skipNonPositional++;
                    unread[a.Id] = several ? "a character is placed in several spots" : Unfilled(a);
                    continue;
                }
                // A deleted object has no position now, and its old one says nothing about where anything stands: it is
                // reported as deleted (DeletedTarget), never as a pair pulled apart.
                if (deletedBy(rk) is not null) { skipDeleted++; unread[a.Id] = "a mod deletes one of the objects"; continue; }
                if (AsSeenBy(rk, q.Plugin) is not { } then || then.Deleted) { skipNoAuthoringView++; unread[a.Id] = "no position known from when the quest was written"; continue; }
                if (Winning(rk) is not { } now) { skipNoWinning++; unread[a.Id] = "no position in this load order"; continue; }
                resolved.Add((a, rk, then, now));
            }
            aliasesResolved += resolved.Count;

            for (int i = 0; i < resolved.Count; i++)
                for (int j = i + 1; j < resolved.Count; j++)
                {
                    var (a1, r1, t1, n1) = resolved[i];
                    var (a2, r2, t2, n2) = resolved[j];
                    var pair = Pair(a1.Id, a2.Id);
                    int statedBy = AliasStated.ByTheQuest;
                    bool stated = named is not null && named.TryGetValue(pair, out statedBy);
                    void Became(PairOutcome o) { if (stated) outcome[pair] = o; }
                    if (r1 == r2) { Became(PairOutcome.OneObject); continue; }
                    // A routine changed by a later plugin states its pair as that plugin saw the world.
                    int author = q.Plugin;
                    if (statedBy > author && AsSeenBy(r1, statedBy) is { Deleted: false } s1 && AsSeenBy(r2, statedBy) is { Deleted: false } s2)
                        (author, t1, t2) = (statedBy, s1, s2);
                    // Counted here, where the pair is actually compared: the emit's Coverage must say how many
                    // pairs the split test JUDGED, not how many came out split. Zero findings over a judged
                    // population and zero findings because nothing was judged are different answers.
                    pairsJudged++;
                    // One place is one interior, or one outdoor world: an object can be filed under another of the world's
                    // squares, or under the world itself, without standing anywhere else.
                    bool togetherThen = t1.Space == t2.Space;
                    float was = togetherThen ? Dist(t1.Pos, t2.Pos) : float.PositiveInfinity;
                    bool apartNow = n1.Space != n2.Space;
                    float isNow = apartNow ? float.PositiveInfinity : Dist(n1.Pos, n2.Pos);
                    // The split decision is DetectorModel.CameApart — proven by construction in proofprobe:
                    // together = same place within nearU; split = different places now, or drawn apart past
                    // max(nearU, 3× the authored distance). A pair that moved TOGETHER is fine.
                    if (!DetectorModel.CameApart(togetherThen, was, !apartNow, isNow, nearU))
                    { Became(togetherThen && was <= nearU ? PairOutcome.Clear : PairOutcome.NeverTogether); continue; }

                    // THE REACH FILTER (2026-08-31). CameApart is a statement about two AUTHORED
                    // placements; the field test showed that only predicts runtime distance when each
                    // actor's own packages keep it at its placement. Ask that first, and where the answer
                    // is yes, ask the question the placements can then answer: are the two reachable
                    // areas disjoint? Anything else is not a weaker finding, it is not a finding.
                    if (reachFilter)
                    {
                        var reach1 = ReachOf(r1, n1);
                        var reach2 = ReachOf(r2, n2);
                        bool boundByPriority = reach1.Verdict == ReachVerdict.PlacementBound
                                            && reach2.Verdict == ReachVerdict.PlacementBound;
                        var cov1 = ReachOf(r1, n1, byCoverage: true);
                        var cov2 = ReachOf(r2, n2, byCoverage: true);
                        bool boundByCoverage = cov1.Verdict == ReachVerdict.PlacementBound
                                            && cov2.Verdict == ReachVerdict.PlacementBound;
                        if (boundByPriority != boundByCoverage) reachReadingDisagrees++;
                        if (reach1.Verdict != ReachVerdict.PlacementBound) { Bump(reachDropped, reach1.Verdict.ToString()); Became(PairOutcome.Routine); continue; }
                        if (reach2.Verdict != ReachVerdict.PlacementBound) { Bump(reachDropped, reach2.Verdict.ToString()); Became(PairOutcome.Routine); continue; }
                        if (!DetectorModel.BubblesDisjoint(isNow, reach1.Radius, reach2.Radius)) { reachOverlap++; Became(PairOutcome.Clear); continue; }
                    }

                    bool objTarget = q.Objectives.Any(o => o.TargetAliasIds.Contains(a1.Id) || o.TargetAliasIds.Contains(a2.Id));
                    // Moved means it stands somewhere else now. A winner that put an object back, or only switched it off,
                    // is a later version of it and no move: there is nothing to repair on it and nobody to name for it.
                    var moved = new[] { (Key: r1, Then: t1, Now: n1), (Key: r2, Then: t2, Now: n2) }.Where(x => Moved(x.Then, x.Now)).ToArray();
                    if (moved.Length == 0) { Became(PairOutcome.Clear); continue; }
                    Became(PairOutcome.Apart);
                    bool patched = PatchExists(author, moved[0].Now.Plugin);
                    var moverIdxList = moved.Select(x => x.Now.Plugin).Distinct().ToArray();
                    var moverList = moverIdxList.Select(PluginName).ToArray();
                    string movers = string.Join("+", moverList);
                    // The cells intent classification judges the mover's work against: where the pair was
                    // authored (FIRST — its interior flag is the scope-mismatch input) plus wherever the
                    // pair stands now.
                    var affectedCells = new[] { t1.Cell, n1.Cell, n2.Cell }.Distinct().ToArray();
                    split.Add(new Split(q.Label, PluginName(author), a1.Name, a2.Name,
                                        NameOf(r1), NameOf(r2), CellOf(t1.Cell), CellOf(n1.Cell), CellOf(n2.Cell),
                                        was, isNow, apartNow, movers, objTarget, stated, patched,
                                        q.Objectives.Where(o => o.TargetAliasIds.Contains(a1.Id) || o.TargetAliasIds.Contains(a2.Id))
                                                    .Select(o => o.Text).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t)),
                                        moved.Select(x => x.Key).ToArray(),
                                        new[] { r1, r2 }, q.Key, moverList, moverIdxList, affectedCells)
                    { Left = stated ? null : LeftBehind(q, (a1, r1, t1, n1), (a2, r2, t2, n2)) });
                }

            foreach (var (a, b) in named?.Keys.ToArray() ?? [])
            {
                string Why(int id) => unread.GetValueOrDefault(id) ?? "";
                if (outcome.TryGetValue((a, b), out var o))
                {
                    if (o == PairOutcome.Clear) statedClear++;
                    else if (o == PairOutcome.Apart) statedApart++;
                    else if (o == PairOutcome.Routine) Count(statedUnread, "a character's routine may take them elsewhere");
                    else Count(statedOutside, o == PairOutcome.OneObject ? "both roles are one object" : "not together when the quest was written");
                }
                else Count(statedUnread, Why(a) is { Length: > 0 } wa ? wa : Why(b) is { Length: > 0 } wb ? wb : "the quest has no such role");
            }
        }
        return (split, new SplitCoverage(aliasesResolved, pairsJudged, skipNonPositional, skipMultiPlacement, skipNoAuthoringView,
                                         skipNoWinning, reachDropped, reachOverlap, reachReadingDisagrees, skipDeleted,
                                         new NamedPairs(statedClear, statedApart, statedUnread, statedOutside)));
    }

    enum PairOutcome { Clear, Apart, Routine, NeverTogether, OneObject }

    static void Count(Dictionary<string, long> d, string k) => d[k] = d.GetValueOrDefault(k) + 1;

    /// <summary>Why a role has no object whose place the load order gives.</summary>
    static string Unfilled(AliasInfo a) =>
        a.Forced is not null ? "the player fills a role"
        : a.UniqueNpc is not null ? "a character is placed nowhere"
        : a.Arm is "LocationAlias" or "SpecificLocation" ? "a role stands for a location, not an object"
        : "the game fills a role while you play";

    /// <summary>Whether the object stands somewhere else now. The tolerance is the placement history's own (Snap.SameAs).</summary>
    static bool Moved(Snap then, Snap now) => then.Space != now.Space
        || MathF.Abs(then.Pos.X - now.Pos.X) >= 0.01f || MathF.Abs(then.Pos.Y - now.Pos.Y) >= 0.01f || MathF.Abs(then.Pos.Z - now.Pos.Z) >= 0.01f;

    /// <summary>The object one of the quest's objectives points at, when it stayed and the quest's other object beside it was
    /// taken away. An objective target that itself moved is not one: its marker follows it. Characters are left out on both
    /// sides, because nothing but their routines says where they stand, and no scene or routine names this pair.</summary>
    LeftObject? LeftBehind(QuestInfo q, (AliasInfo A, FormKey Ref, Snap Then, Snap Now) x, (AliasInfo A, FormKey Ref, Snap Then, Snap Now) y)
    {
        if (reach.IsActor(x.Ref) || reach.IsActor(y.Ref)) return null;
        bool Stayed((AliasInfo A, FormKey Ref, Snap Then, Snap Now) e) =>
            e.Then.Space == e.Now.Space && PlacementHistory.Dist(e.Then.Pos, e.Now.Pos) <= PlacementHistory.MoveThreshold;
        foreach (var (stays, left) in new[] { (x, y), (y, x) })
        {
            if (!Stayed(stays) || Stayed(left)) continue;
            var points = q.Objectives.Where(o => o.TargetAliasIds.Contains(stays.A.Id)).ToList();
            if (points.Count == 0) continue;
            return new LeftObject(stays.Ref, NameOf(stays.Ref), CellOf(stays.Now.Cell), left.Ref, NameOf(left.Ref), PluginName(left.Now.Plugin),
                                  points.Select(o => o.Text).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)));
        }
        return null;
    }

    static float Dist(Vec3 a, Vec3 b)
    {
        float dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
        return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
    }
}

/// <summary>What one split-test call judged and could not: the counts the console prints and the emit's Coverage lines.</summary>
sealed record SplitCoverage(long AliasesResolved, long PairsJudged, long SkipNonPositional, long SkipMultiPlacement,
                            long SkipNoAuthoringView, long SkipNoWinning, IReadOnlyDictionary<string, int> ReachDropped,
                            long ReachOverlap, long ReachReadingDisagrees, long SkipDeleted, NamedPairs Named)
{
    /// <summary>The emit's "quest aliases", "alias pairs" and named-pair lines for this call, whose splits are <paramref name="split"/>.</summary>
    public CoverageLine[] Lines(bool reachFilter, List<Split> split) => new CoverageLine[]
    {
        new("quest aliases (positional resolution)", AliasesResolved,
            new Dictionary<string, long>
            {
                ["NonPositionalArm"] = SkipNonPositional,
                ["MultiPlacementUniqueActor"] = SkipMultiPlacement,
                ["NoAuthoringView"] = SkipNoAuthoringView,
                ["NoWinningPlacement"] = SkipNoWinning,
                ["DeletedObject"] = SkipDeleted,
            }),
        new("alias pairs (split test)", PairsJudged,
            null,
            reachFilter
                ? new Dictionary<string, long>
                {
                    ["ReachFilterDropped"] = ReachDropped.Values.Sum(),
                    ["ReachAreasStillOverlap"] = ReachOverlap,
                    ["GoverningReadingsDisagree"] = ReachReadingDisagrees,
                }
                : null,
            reachFilter ? $"reach filter on; {split.Count:N0} pair(s) split, {split.Count(s => s.Stated):N0} of them stated"
                        : $"--no-reach: raw placement distance; {split.Count:N0} pair(s) split, {split.Count(s => s.Stated):N0} of them stated"),
        Named.Line(),
    };
}

/// <summary>What became of every pair of roles the quests name (<see cref="AliasStated"/>). Each pair is counted once: clear,
/// pulled apart, not assessed with the reason, or never a pair to check with the reason.</summary>
sealed record NamedPairs(long Clear, long Apart, IReadOnlyDictionary<string, long> NotAssessed, IReadOnlyDictionary<string, long> NotApplicable)
{
    public long Total => Clear + Apart + NotAssessed.Values.Sum() + NotApplicable.Values.Sum();

    static string List(IReadOnlyDictionary<string, long> why) => why.Count == 0 ? ""
        : " (" + string.Join("; ", why.OrderByDescending(k => k.Value).ThenBy(k => k.Key, StringComparer.Ordinal).Select(k => $"{k.Value:N0} {k.Key}")) + ")";

    /// <summary>The line in words, for the console and for the app.</summary>
    public string Words => $"Quests name {Total:N0} pairs of characters or objects in a scene or a routine: {Clear:N0} clear, {Apart:N0} pulled apart, "
        + $"{NotAssessed.Values.Sum():N0} not assessed{List(NotAssessed)}, {NotApplicable.Values.Sum():N0} not applicable{List(NotApplicable)}.";

    public CoverageLine Line() => new(AliasStated.Population, Clear + Apart, NotAssessed, NotApplicable, Words);
}

/// <summary>An object an objective points at that stayed when another of the quest's objects was taken away from it.</summary>
sealed record LeftObject(FormKey Ref, string Name, string Cell, FormKey Partner, string PartnerName, string Mover, string? Objective);

/// <summary>A quest's object that a later mod deletes: one per object, however many quests or roles name it.</summary>
sealed record DeletedTarget(FormKey Ref, string Name, string DeletedBy, string QuestPlugin, IReadOnlyList<(FormKey Key, string Label)> Quests, string? Objective)
{
    /// <summary>Every deleted object a role names, unless the quest's own plugin or one of its masters deleted it: the quest was
    /// then made without the object, and no other mod broke it. <paramref name="sawPlugin"/>: whether the first plugin is the
    /// second or has it among its masters.</summary>
    public static List<DeletedTarget> Of(IEnumerable<QuestInfo> quests, Func<AliasInfo, FormKey?> aliasRef, Func<FormKey, int?> deletedBy,
                                         Func<int, int, bool> sawPlugin, Func<int, string> pluginName, Func<FormKey, string> nameOf) =>
        quests.SelectMany(q => q.Aliases.Select(a => (Quest: q, Role: a, Ref: aliasRef(a))))
              .Where(x => x.Ref is { } r && deletedBy(r) is { } d && !sawPlugin(x.Quest.Plugin, d))
              .GroupBy(x => x.Ref!.Value)
              .Select(g =>
              {
                  var all = g.OrderBy(x => x.Quest.Plugin).ThenBy(x => x.Quest.Key.ToString(), StringComparer.Ordinal).ToList();
                  // the quest named first is one whose objective points at the object, where there is one
                  var first = all.FirstOrDefault(x => x.Quest.Objectives.Any(o => o.TargetAliasIds.Contains(x.Role.Id)));
                  if (first.Quest is null) first = all[0];
                  var named = all.Select(x => x.Quest).Prepend(first.Quest).DistinctBy(q => q.Key).Select(q => (q.Key, q.Label)).ToList();
                  return new DeletedTarget(g.Key, nameOf(g.Key), pluginName(deletedBy(g.Key)!.Value), pluginName(first.Quest.Plugin), named,
                      first.Quest.Objectives.Where(o => o.TargetAliasIds.Contains(first.Role.Id)).Select(o => o.Text).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)));
              })
              .OrderBy(x => x.Ref.ToString(), StringComparer.Ordinal).ToList();
}

using System.Globalization;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

// A DOOR THAT STARTS OPEN AND WHOSE POSITION IS NOT SETTLED (AccessDoorQuestion). A use that rests on a room with such a door is judged again with the door in each other position. What every position gives stands, and no
// more: a use clear in all of them from a start they share is clear from the starts they share, and a loss keeps the repairs they share. A start one position alone proves is neither counted nor denied, and is said beside. Where the
// kind, step or first reason differs, or no start is shared, there is no answer: the use is not assessed and the door is named, a loss in one position alone included. Which object a reason names is never
// asked, since a shut door can send the walk to another obstacle.
//
// Doors stand each for itself. With two or more, all closed and all open can both be clear while one of each is not (two ways round, one shut in each position). What is judged again, by what the use is with the doors as first taken:
//  - CLEAR: once. With one door of two positions the other position is every other there is. Else every such door is put in all of its positions at once: each combination holds some of those solids and none beside them, so by the
//    assumption below a use that is clear there from a start is clear from it in every combination (of these positions; the swing between them is not looked at). What is not clear there is left open with the doors counted, and never
//    called lost: one of the combinations may still be clear.
//  - LOST, or changed otherwise: every combination, up to MostCombinations, and past that it is left open with the doors counted. A loss is never told, and a repair never listed, from one position.
//  - NOT ASSESSED for what no door can make false (NotAssessedReason.WhereverDoorsStand, marked where the reason is made: it reads the records, the target's own markers and the navmesh, and no solid, reach or passage): not again. The
//    reason stands, and beside it that the way was not looked at in every position (AccessDoorPoseWords.Wherever).
//  - NOT ASSESSED for anything else, which is what a reason is that nobody marked: not again either. The reason stands as what was found with the doors as first taken, and that limit is saved beside it, with how each door then stood (AccessDoorPoseWords.Open and Stored).
//    With more combinations than are judged, a reason that names an object is not told: one of so many doors may stand before it, and the doors are named first.
//  - a walk outdoors that was not measured: all positions at once, and every combination where that gives another answer, up to MostCombinations. Whether the way out is come to hangs on the doors. No door's position lifts it: where the
//    answers differ both are told, in the one order every reason of this check is put in (NotAssessedOrder: by step, then by code, a walk that was not measured before a door whose position is not settled).
// A reason found in every combination that was judged stands beside the door's; one found in some alone is not told.
//
// THE ASSUMPTION THE ALL-AT-ONCE JUDGING RESTS ON: a solid more never makes a use clearer, never gives it a start and never turns its first reason toward clear. It fails where a solid is taken for a support, a floor or a
// cover, or for a reason to ask no more. Those places, and what holds there:
//  - a floor under a body (AccessScene.Floors): a door in all its positions is none (AccessSceneBuilder);
//  - a solid that grounds a hanging one and so makes a step of what stops the body (AccessNpcGround.Joined): a shape with such a door in it is never a step;
//  - a solid that covers a start, or the ground nearest to it, so that the start is left out or moved: only the starts proved in that judging too are kept, and a walk from ground taken for the nearest proves nothing clear
//    (AccessNpcGround.AssumedLanding);
//  - the heights read over a break in the navmesh (AccessNpcGround.UnderBreak, from the floors): they word a crossing that is not proved, and prove none.
//
// AN INVISIBLE BOX NOBODY MEASURED is judged in every position by itself (AccessNpcBoxes): each position keeps a verdict only where the boxes, standing in the room as the doors then stand, take nothing from it.
sealed partial class NpcAccessRun
{
    internal const int MostCombinations = 8;

    AccessDoorWorld? _world; NpcAccessRun? _from;
    readonly Dictionary<string, NpcAccessRun> _worlds = new(StringComparer.Ordinal);
    /// <summary>The rooms as this run's doors stand in them: one scene for every NPC judged there.</summary>
    readonly Dictionary<(string Arm, string Cell), AccessScene> _stood = new();
    double _posing; int _judgings, _combined;

    /// <summary>A room of a setup with the doors as this run has them, made once for each setup and room. Without a setup's name (<paramref name="arm"/> null) it is made each time.</summary>
    AccessScene AsItStands(string? arm, string cell, AccessScene s)
    {
        if (_world is not { } w || !s.DoorsInQuestion.Any(w.Changes)) return s;
        return arm is null ? s.Standing!(w) : _stood.TryGetValue((arm, cell), out var there) ? there : _stood[(arm, cell)] = s.Standing!(w);
    }

    /// <summary>This run with doors standing otherwise. Its setups, and every room without such a door, are this run's own.</summary>
    /// The setups with changes put back are shared too, both ways: a repair tried in another position alone is known here by the name it rests on.
    string? _posedIn;

    NpcAccessRun In(AccessDoorWorld w) => _worlds.TryGetValue(w.Name, out var r) ? r : _worlds[w.Name] = new NpcAccessRun(input)
    {
        _arms = _arms, _undo = _undo, SavedMoves = SavedMoves, Table = Table, _world = w, _from = this,
        Options = Options with { Budget = null, Stop = Over, Progress = null, Heartbeat = null, Point = null, InputShares = false },
    };

    List<(string Cell, AccessDoorQuestion Door)> DoorsAsked() =>
        [.. _restsOn.Where(x => Asked(x.Cell)).OrderBy(x => x.Arm == AccessArms.Combined ? 0 : 1).ThenBy(x => x.Cell, StringComparer.Ordinal).ThenBy(x => x.Arm, StringComparer.Ordinal)
            .SelectMany(x => (Arm(x.Arm).View?.Scene(x.Cell)?.DoorsInQuestion ?? []).Select(d => (x.Cell, d))).GroupBy(x => x.d.Key)
            // one door may be in question for one reason in this load order and for another in an earlier one: the one with the most positions, and one with no known positions before all
            .Select(g => (g.First().Cell, g.Select(x => x.d).OrderBy(d => d.Bounded ? 1 : 0).ThenByDescending(d => d.Poses).First() with { AsStored = g.First().d.AsStored }))];

    /// <summary>Whether two positions give one answer, whatever starts and repairs stand beside it. Two clear uses of no common start share none.</summary>
    static bool SameAnswer(AccessUseResult a, AccessUseResult b) =>
        a.Outcome.Kind == b.Outcome.Kind && a.Outcome.Step == b.Outcome.Step && Equals(a.Outcome.Reason, b.Outcome.Reason) && a.Outcome.Mod == b.Outcome.Mod && a.Outcome.OtherMod == b.Outcome.OtherMod && Equals(a.WayNotProved, b.WayNotProved)
        && (a.Outcome.Kind == AccessOutcomeKind.Accessible ? a.ReachedFrom.Intersect(b.ReachedFrom).Any() || a.ReachedFrom.Count + b.ReachedFrom.Count == 0 : a.PreviousState?.Key == b.PreviousState?.Key);

    static bool OneAnswer(IReadOnlyList<AccessUseResult> each) => each.All(r => SameAnswer(each[0], r))
        && (each[0].Outcome.Kind != AccessOutcomeKind.Accessible || each[0].ReachedFrom.Count == 0 || each[0].ReachedFrom.Any(s => each.All(r => r.ReachedFrom.Contains(s))));

    static bool NamesNoObject(AccessUseResult r) => r.Outcome is { Kind: AccessOutcomeKind.NotAssessed, Reason: { } why } && !why.Parts.ContainsKey("object");

    /// <summary>Whether a reason is one no door's position settles: it was marked so where it was made, or it is of the walk outdoors, which this check does not measure.</summary>
    static bool HangsOnNoDoor(NotAssessedReason r) => r.Code == NotAssessedCode.OutdoorLegUnmeasured || r.WhereverDoorsStand;

    /// <summary>Whether nothing said of a use that is not assessed can be made false by a door: neither its first reason nor any beside it, and no walk of a named NPC is told with it.</summary>
    static bool Wherever(AccessUseResult r) => r.Outcome is { Kind: AccessOutcomeKind.NotAssessed, Reason.WhereverDoorsStand: true } o && o.AlsoWithheldBy.All(x => x.Reason.WhereverDoorsStand) && r.WayNotProved is null && r.NamedElsewhere.Count == 0;

    /// <summary>A use not assessed for a reason that names no object, with what else was found that hangs on no door's position.</summary>
    AccessUseResult OfNoObject(AccessCandidateUse c, AccessUseResult r) => Bare(r, r.Outcome with { AlsoWithheldBy = [.. r.Outcome.AlsoWithheldBy.Where(x => HangsOnNoDoor(x.Reason))] }) with { Covers = CoverOf(c, []), PreviousState = r.PreviousState };

    /// <summary>What a result says of its use whatever was walked: from the records alone, one in every position. Of a result judged in several positions these are taken as they are (<see cref="Shared"/>).</summary>
    internal static readonly string[] OfTheRecords = [nameof(AccessUseResult.Use), nameof(AccessUseResult.Cell), nameof(AccessUseResult.EvidenceClass), nameof(AccessUseResult.OriginName), nameof(AccessUseResult.TargetName),
        nameof(AccessUseResult.PlaceName), nameof(AccessUseResult.TargetPlugin), nameof(AccessUseResult.NotTraced), nameof(AccessUseResult.SpeaksFor), nameof(AccessUseResult.SpeaksForNotRead), nameof(AccessUseResult.FactionMembersRead),
        nameof(AccessUseResult.SpeaksForPossible), nameof(AccessUseResult.CreaturesNotJudged), nameof(AccessUseResult.MannequinsNotJudged), nameof(AccessUseResult.DeadNotJudged), nameof(AccessUseResult.Users),
        // whom the head room is judged for is read from the NPCs' records and heights before anything is walked
        nameof(AccessUseResult.HeadRoom)];

    /// <summary>A result with this outcome and nothing found by walking. It is made anew and not copied, so that a field added to a result says nothing here until it is decided what it says of several positions.</summary>
    static AccessUseResult Bare(AccessUseResult r, AccessOutcome o) => new(r.Use, r.Cell, o, [], [], [], null, r.EvidenceClass, [])
    {
        OriginName = r.OriginName, TargetName = r.TargetName, PlaceName = r.PlaceName, TargetPlugin = r.TargetPlugin, NotTraced = r.NotTraced, SpeaksFor = r.SpeaksFor, SpeaksForNotRead = r.SpeaksForNotRead,
        FactionMembersRead = r.FactionMembersRead, SpeaksForPossible = r.SpeaksForPossible, CreaturesNotJudged = r.CreaturesNotJudged, MannequinsNotJudged = r.MannequinsNotJudged, DeadNotJudged = r.DeadNotJudged, Assessment = r.Assessment, HeadRoom = r.HeadRoom, Users = r.Users,
    };

    /// <summary>One answer given in several positions of <paramref name="doors"/>, with what was found beside it in every one of them alone.</summary>
    AccessUseResult InCommon(AccessCandidateUse c, IReadOnlyList<AccessUseResult> each, IReadOnlyList<(string Cell, AccessDoorQuestion Door)> doors, bool everyOne = true)
    {
        var view = Arm(AccessArms.Combined).View!; var d = doors[0].Door;
        var both = Shared(each, AccessSentences.RepairPastDoor(view.Name(d.Key), d.Plugin, doors.Count - 1).Text); var alone = each.SelectMany(r => r.ReachedFrom).Distinct().Except(both.ReachedFrom).ToList();
        // of a start that fell short with every door in all of its positions at once nothing is proved for the combinations between: said once, of the use
        both = both with { DoorsNotInEveryCombination = !everyOne && both.NotReachedFrom is not null ? doors.Count : null };
        if (alone.Count == 0) return both;
        var covers = CoverOf(c, both.ReachedFrom);
        return both with { Covers = both.Outcome.Kind == AccessOutcomeKind.Accessible ? [.. covers, StartsPastDoor(c, alone, doors)] : covers };
    }

    /// <summary>What several results of one use say alike, where they give one answer (<see cref="SameAnswer"/>: its kind, step, reason and mods are taken from the first): whichever comes first, the same is said. A list keeps what all of them hold, and a single value stands where all of them give it.
    /// A repair is kept where all of them found it for the same step, with the same strength and the same unknown, and it restores what it restored in all of them; what any search left open stays said, and where one found a repair another did not,
    /// <paramref name="hangs"/> is said. The measurements a repair cites are those of the first position, whose table is saved.
    /// Of a clear use each start is said once: got there from in every position, short of it in one and the same way in every position, got there from in one position alone, or else, where they do not agree on what it fell short by or one of them
    /// says nothing of it, hanging on the doors.</summary>
    internal static AccessUseResult Shared(IReadOnlyList<AccessUseResult> each, string? hangs = null)
    {
        var a = each[0]; var rest = each.Skip(1).ToList();
        IReadOnlyList<T> All<T>(Func<AccessUseResult, IReadOnlyList<T>> of) => [.. of(a).Where(x => rest.All(r => of(r).Contains(x)))];
        bool Same<T>(Func<AccessUseResult, IEnumerable<T>> of) => rest.All(r => of(r).ToHashSet().SetEquals(of(a)));
        T? One<T>(Func<AccessUseResult, T?> of) => rest.All(r => Equals(of(r), of(a))) ? of(a) : default;
        static string Key(AccessRepair r) => r.Strength + " " + r.ClaimedStep + " " + (r.Unknown is { } u ? AccessJson.Write(u) : "") + " " + string.Join("+", r.Units.Select(u => u.Identity).Order(StringComparer.Ordinal));
        static string Tried(AccessWorkedTogether w) => w.ClaimedStep + " " + string.Join("+", w.Units.Select(u => u.Identity).Order(StringComparer.Ordinal));
        static string Need(NeededFact n) => n.ClaimedStep + " " + n.Unit.Identity;
        // the same change may open another part of the way in another position: only what it restores in all of them joins its use to another's, or parts them
        AccessRepair Common(AccessRepair x)
        {
            var same = rest.Select(r => r.Repairs.First(y => Key(x) == Key(y))).ToList();
            return x with
            {
                Restores = [.. x.Restores.Where(c => same.All(y => y.Restores.Any(o => o.Key == c.Key))).OrderBy(c => c.Key, StringComparer.Ordinal)], AsBefore = same.All(y => y.AsBefore) && x.AsBefore,
                NavmeshesBefore = same.All(y => (y.NavmeshesBefore ?? []).SequenceEqual(x.NavmeshesBefore ?? [])) ? x.NavmeshesBefore : null,
            };
        }
        bool starts = a.Outcome.Kind == AccessOutcomeKind.Accessible && AccessActors.IsToken(a.Use.ActorOrClass);
        var not = !starts ? [] : each.SelectMany(r => r.ReachedFrom.Concat((r.NotReachedFrom ?? []).Select(n => new AccessStart(n.Kind, n.Subject)))).Distinct().Where(s => !each.All(r => r.ReachedFrom.Contains(s)))
            .Select(s =>
            {
                var gaps = each.Select(r => r.NotReachedFrom?.FirstOrDefault(n => n.Kind == s.Kind && n.Subject == s.Subject)?.Gap).Distinct().ToList();
                return new AccessStartNotReaching(s.Kind, s.Subject, each.Any(r => r.ReachedFrom.Contains(s)) ? AccessStartGap.InOneDoorPosition : gaps is [{ } one] ? one : AccessStartGap.HangsOnDoor);
            }).OrderBy(n => n.Kind).ThenBy(n => n.Subject, StringComparer.Ordinal).ToList();
        var fills = !starts ? [] : each.SelectMany(r => r.StartsNotOneNpc ?? []).DistinctBy(f => f.Subject).OrderBy(f => f.Subject, StringComparer.Ordinal).ToList();
        bool repaired = Same(r => r.Repairs.Select(Key)) && Same(r => r.WorkedTogether.Select(Tried));
        var o = new AccessOutcome(a.Outcome.Kind, a.Outcome.Step, a.Outcome.Reason, a.Outcome.Mod)
        {
            AlsoWithheldBy = All(r => r.Outcome.AlsoWithheldBy), Conditions = All(r => r.Outcome.Conditions), TiedToNobody = One(r => r.Outcome.TiedToNobody), UsersNotJudged = One(r => r.Outcome.UsersNotJudged), OtherMod = a.Outcome.OtherMod, Note = One(r => r.Outcome.Note), Move = One(r => r.Outcome.Move),
        };
        return Bare(a, o) with
        {
            PreviousState = One(r => r.PreviousState?.Key) is null ? null : a.PreviousState, WayNotProved = One(r => r.WayNotProved),
            Comparisons = All(r => r.Comparisons), Notes = All(r => r.Notes), ReachedFrom = All(r => r.ReachedFrom), Covers = All(r => r.Covers), DependsOn = All(r => r.DependsOn),
            Repairs = [.. a.Repairs.Where(x => rest.All(r => r.Repairs.Any(y => Key(x) == Key(y)))).Select(Common)], WorkedTogether = [.. a.WorkedTogether.Where(x => rest.All(r => r.WorkedTogether.Any(y => Tried(x) == Tried(y))))],
            Needed = repaired ? [.. a.Needed.Where(x => rest.All(r => r.Needed.Any(y => Need(x) == Need(y))))] : [], Search = Searched([.. each.Select(r => r.Search).OfType<RepairSearch>()], repaired, hangs),
            NotReachedFrom = not.Count > 0 ? not : null, StartsNotOneNpc = fills.Count > 0 ? fills : null,
            ObstacleDepth = One(r => r.ObstacleDepth), WalkedPastHeadRoom = One(r => r.WalkedPastHeadRoom),
        };
    }

    /// <summary>What the searches of several positions say together: complete where all of them are, and every limit any of them met.</summary>
    static RepairSearch? Searched(IReadOnlyList<RepairSearch> of, bool repaired, string? hangs)
    {
        if (of.Count == 0) return null;
        static IReadOnlyList<RepairUnit> Sorted(IEnumerable<RepairUnit> units) => [.. units.DistinctBy(u => u.Identity).OrderBy(u => u.Identity, StringComparer.Ordinal)];
        static string? Told(IEnumerable<string?> said) => said.OfType<string>().Distinct().Order(StringComparer.Ordinal).ToList() is { Count: > 0 } some ? string.Join(" ", some) : null;
        var stopped = of.Select(s => s.StoppedAt).OfType<NotAssessedReason>().DistinctBy(r => AccessJson.Write(r)).OrderBy(r => AccessJson.Write(r), StringComparer.Ordinal).ToList();
        return new(repaired && of.All(s => s.Complete), of.Sum(s => s.Measurements), stopped.FirstOrDefault(),
                   [.. stopped.Skip(1).Concat(of.SelectMany(s => s.UntestedUndos)).DistinctBy(r => AccessJson.Write(r)).OrderBy(r => AccessJson.Write(r), StringComparer.Ordinal)])
        {
            NotIsolatedAmong = repaired ? of.Max(s => s.NotIsolatedAmong) : null, Candidates = Sorted(of.SelectMany(s => s.Candidates)),
            InEveryRepair = repaired ? Sorted(of[0].InEveryRepair.Where(u => of.All(s => s.InEveryRepair.Any(x => x.Identity == u.Identity)))) : [],
            NeededNotTold = Told(of.Select(s => s.NeededNotTold)), StoppedAfterRepairs = Told(of.Select(s => s.StoppedAfterRepairs)),
            // a sentence that names a repair one position alone proved is not said of all of them
            LeftUntried = repaired ? Told(of.Select(s => s.LeftUntried)) : hangs,
        };
    }

    /// <summary>The fields <see cref="Shared"/> decides, beside those <see cref="OfTheRecords"/>; and those no judging has set yet when positions are compared.</summary>
    internal static readonly string[] Decided = [nameof(AccessUseResult.Outcome), nameof(AccessUseResult.PreviousState), nameof(AccessUseResult.WayNotProved), nameof(AccessUseResult.Comparisons), nameof(AccessUseResult.Notes),
        nameof(AccessUseResult.ReachedFrom), nameof(AccessUseResult.Covers), nameof(AccessUseResult.DependsOn), nameof(AccessUseResult.Repairs), nameof(AccessUseResult.WorkedTogether), nameof(AccessUseResult.Needed), nameof(AccessUseResult.Search),
        nameof(AccessUseResult.ObstacleDepth), nameof(AccessUseResult.WalkedPastHeadRoom), nameof(AccessUseResult.Assessment),
        nameof(AccessUseResult.NotReachedFrom), nameof(AccessUseResult.StartsNotOneNpc)], NotYetSet = [nameof(AccessUseResult.BySetup), nameof(AccessUseResult.NamedElsewhere), nameof(AccessUseResult.UsersNotReaching),
        nameof(AccessUseResult.DoorsNotInEveryCombination),
        // The use receives the candidate's furniture facts once, after trying the door positions.
        nameof(AccessUseResult.Furniture)];

    string StartsPastDoor(AccessCandidateUse c, IReadOnlyList<AccessStart> starts, IReadOnlyList<(string Cell, AccessDoorQuestion Door)> doors)
    {
        var view = Arm(AccessArms.Combined).View!; var d = doors[0].Door;
        var said = starts.Select(s => s.Kind == AccessStartKind.DoorArrival ? $"where NPCs come in through {view.Name(FormKey.Factory(s.Subject))}" : $"where {view.Name(FormKey.Factory(s.Subject))} stands").Order(StringComparer.Ordinal).ToList();
        string from = said.Count <= 3 ? string.Join(" and ", said) : string.Join(", ", said.Take(3)) + $" and {said.Count - 3} other places";
        return AccessSentences.StartsPastDoor(from, view.Name(FormKey.Factory(c.Use.Target)), view.Name(d.Key), d.Plugin, doors.Count - 1).Text;
    }

    /// <summary>What is said of a use judged as <paramref name="done"/> once the doors in question were moved.</summary>
    AccessUseResult InEveryPosition(AccessCandidateUse c, AccessUseResult done)
    {
        if (_from is not null || DoorsAsked().Count == 0 || NamedForNoPerson(c) is not null || NobodyToJudge(c) is not null) return done;
        return Phase(ref _posing, () => Judge());

        AccessUseResult Judge()
        {
            var seen = new Dictionary<string, AccessUseResult>(StringComparer.Ordinal);
            bool counted = false;
            AccessUseResult At(AccessDoorWorld w)
            {
                if (seen.TryGetValue(w.Name, out var r)) return r;
                if (seen.Count > 0 && !counted) { counted = true; _combined++; }
                var run = In(w); run._serving = _serving; run._walkOnly = _walkOnly; run._restsOn.Clear(); _judgings++;
                // what a position gives is what it gives with the unsettled boxes standing there too, as with the doors as first taken
                r = seen[w.Name] = run.WithBoxes(c, run.AsRead(c));
                foreach (var x in run._restsOn) _restsOn.Add(x);
                run._reachOf.Clear(); run._useAt.Clear(); run._legs.Clear(); run._walks.Clear(); run._rounds.Clear();
                return r;
            }
            // the other positions keep the room of the use at hand alone: a walk of a named NPC may go through any room, and every room in every position is too much to hold
            if (_posedIn != c.Cell) { _posedIn = c.Cell; foreach (var run in _worlds.Values) run.LetGo([c.Cell]); }
            static AccessDoorWorld Pick(IEnumerable<(FormKey, int)> p) => new(p.ToDictionary(x => x.Item1, x => x.Item2));
            while (true)
            {
                var doors = DoorsAsked(); var asked = doors.Where(d => d.Door.Bounded).ToList(); int n = asked.Count;
                // a walk in another position, or a repair tried in one alone, may rest on another room, setup or door, or on the same door with other positions
                static string Set(IEnumerable<(string Cell, AccessDoorQuestion Door)> of) => string.Join(" ", of.Select(d => $"{d.Door.Key}/{d.Door.Bounded}/{d.Door.Poses}").Order(StringComparer.Ordinal));
                bool Grew() => Set(DoorsAsked()) != Set(doors);
                var kept = done;
                (string Cell, AccessDoorQuestion Door) Alone(Func<AccessUseResult, bool> differs) => asked.OrderBy(d => d.Door.Why == AccessDoorPoseWords.Ends ? 1 : 0).FirstOrDefault(d =>
                    Enumerable.Range(1, d.Door.Poses - 1).Any(p => differs(At(Pick(asked.Select(a => (a.Door.Key, a.Door.Key == d.Door.Key ? p : 0)))))));
                if (n > 0)
                {
                    long all = asked.Aggregate(1L, (p, d) => Math.Min(p * d.Door.Poses, 1_000_000));
                    if (done.Outcome.Kind == AccessOutcomeKind.Accessible)
                    {
                        // the one position left of a single door, or all positions of every door at once: either speaks for every combination (see above)
                        bool last = all == 2; var other = At(last ? Pick(asked.Select(d => (d.Door.Key, d.Door.Poses - 1))) : new(new Dictionary<FormKey, int>(), true));
                        if (Grew()) continue;
                        if (!OneAnswer([done, other])) return Open(asked[0], n > 1 ? n : 0, [done, other]);
                        kept = InCommon(c, [done, other], asked, everyOne: last);
                        // a use lost against an earlier setup with every door in all positions at once need not be lost against it in each combination
                        if (!last) kept = kept with { Comparisons = [.. kept.Comparisons.Where(x => x.Verdict == AccessComparisonVerdict.NoLoss)] };
                    }
                    else if (done.Outcome is { Kind: AccessOutcomeKind.NotAssessed, Reason: { } reason } && reason.Code != NotAssessedCode.OutdoorLegUnmeasured)
                    {
                        if (!Wherever(done) && all > MostCombinations && !NamesNoObject(done)) return Open(asked[0], n, [done], limits: true);
                        kept = FoundAsRecorded(asked);
                    }
                    else
                    {
                        // the walk that goes outdoors with every door in all of its positions at once goes there in every combination
                        if (done.Outcome.Kind == AccessOutcomeKind.NotAssessed && all is > 2 and <= MostCombinations && At(new(new Dictionary<FormKey, int>(), true)) is var whole && !Grew() && OneAnswer([done, whole]))
                            return Unknown(InCommon(c, [done, whole], asked));
                        if (all > MostCombinations)
                        {
                            if (done.Outcome.Kind != AccessOutcomeKind.NotAssessed) return Open(asked[0], n, [done], limits: true);
                            var every = At(new(new Dictionary<FormKey, int>(), true));
                            if (Grew()) continue;
                            return Equals(every.Outcome.Reason, done.Outcome.Reason) ? OfNoObject(c, InCommon(c, [done, every], asked)) : Open(asked[0], n, [done], limits: true);
                        }
                        var each = new List<AccessUseResult> { done };
                        for (int i = 1; i < all; i++)
                        {
                            int left = i;
                            each.Add(At(Pick(asked.Select(d => { int at = left % d.Door.Poses; left /= d.Door.Poses; return (d.Door.Key, at); }))));
                        }
                        if (Grew()) continue;
                        if (!OneAnswer(each))
                        {
                            // the one door that makes the difference by itself, where there is one
                            var alone = Alone(r => !SameAnswer(done, r));
                            return alone.Door is null ? Open(asked[0], n > 1 ? n : 0, each) : Open(alone, 0, each);
                        }
                        // a start is said of the door that decides it by itself, where one does
                        var from = done.ReachedFrom.ToHashSet(); var by = Alone(r => !from.SetEquals(r.ReachedFrom));
                        kept = InCommon(c, each, by.Door is null ? asked : [by]);
                    }
                }
                return Unknown(kept);

                // where a door has positions that are not known, nothing found with it as the model stores it is told of the others
                AccessUseResult Unknown(AccessUseResult kept) => doors.FirstOrDefault(d => !d.Door.Bounded) is { Door: not null } unknown ? kept.Outcome.Reason is { } said && HangsOnNoDoor(said) ? OfNoObject(c, kept) : Open(unknown, 0, [kept], limits: true) : kept;
            }
        }

        List<(string, string)> Named((string Cell, AccessDoorQuestion Door) at)
        {
            var view = Arm(AccessArms.Combined).View!;
            return [("object", view.Name(at.Door.Key)), ("mod", at.Door.Plugin), ("place", view.Place(at.Cell)), ("target", FormKey.TryFactory(c.Use.Target, out var t) ? view.Name(t) : c.Use.Target)];
        }

        // the use as it was found with the doors as first taken, and beside its reasons, after all of them, what of it that holds for; no loss, repair or need is taken from one position
        AccessUseResult FoundAsRecorded(IReadOnlyList<(string Cell, AccessDoorQuestion Door)> asked) => done with
        {
            Outcome = done.Outcome with { AlsoWithheldBy = [.. done.Outcome.AlsoWithheldBy, new(AccessStep.OnTheWay, NotAssessedReason.Of(NotAssessedCode.NpcDoorPositionOpen, [.. Named(asked[0]), .. AccessDoorPoseWords.Limit(Wherever(done), [.. asked.Select(d => (d.Door.Key, d.Door.AsStored))])]))] },
            Comparisons = [.. done.Comparisons.Where(x => x.Verdict == AccessComparisonVerdict.Open)], Repairs = [], Needed = [],
        };

        // the reasons found in every position stand beside the door's, and, where not every position was judged (limits), those no door's position settles; what one position alone gave (starts, comparisons, the NPCs it covers) is not kept
        AccessUseResult Open((string Cell, AccessDoorQuestion Door) at, int several, IReadOnlyList<AccessUseResult> each, bool limits = false)
        {
            var d = at.Door; var parts = Named(at);
            if ((several > 0 ? AccessDoorPoseWords.Several : d.Why) is var stands and not AccessDoorPoseWords.Unread) parts.Add((AccessDoorPoseWords.Stands, stands));
            if ((several > 0 ? several.ToString(CultureInfo.InvariantCulture) : d.Detail) is { } detail) parts.Add((AccessDoorPoseWords.Detail, detail));
            static IEnumerable<(AccessStep, NotAssessedReason)> Of(AccessUseResult r) => r.Outcome is { Kind: AccessOutcomeKind.NotAssessed, Reason: { } first } o ? o.AlsoWithheldBy.Select(x => (x.Step, x.Reason)).Prepend((o.Step, first)) : [];
            var common = each.Skip(1).Aggregate(Of(each[0]), (s, r) => s.Intersect(Of(r))).Where(x => !limits || HangsOnNoDoor(x.Item2));
            var outcome = NotAssessedOrder.Outcome(ActorClass.Npc, [(AccessStep.OnTheWay, NotAssessedReason.Of(NotAssessedCode.NpcDoorPositionOpen, [.. parts])), .. common]);
            var alike = Shared(each);
            return Bare(done, outcome with { TiedToNobody = done.Outcome.TiedToNobody, UsersNotJudged = done.Outcome.UsersNotJudged }) with
            {
                Assessment = AccessAssessment.Unassessed, Covers = CoverOf(c, []), PreviousState = alike.PreviousState,
            };
        }
    }

}

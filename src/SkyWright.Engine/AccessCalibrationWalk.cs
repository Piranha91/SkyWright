using System.Text.Json;

namespace SkyWright.Engine;

// WHAT AN NPC'S WALK DID IN THE LAB, attempt by attempt, and what may be read from it. The walk and what the game did next are two
// facts: a walk that something stopped is blocked, also where the game then moved the NPC past in one frame and it sat.

/// <summary>How the ordinary walk of one attempt ended: walked to the other side, stopped at the obstacle, or never set off while
/// it was watched. A walk that went on only after the game moved the NPC in one frame is <see cref="Blocked"/>. <see cref="SatThrough"/>:
/// the walk got no farther than a solid at the seat, and the sit began there and carried the NPC through it with no move by the game.</summary>
public enum AccessAttemptWalk { Walked, Blocked, NoDeparture, SatThrough }

/// <summary>One move the game made with an NPC in a single frame: when (s after the NPC was switched on), how far and in how many
/// ms, how much of it was sideways, where it began and ended along the way (u from the obstacle's near side), whether that was past
/// the obstacle or inside it, and whether it came at the start of the walk instead of after the NPC was held.</summary>
public sealed record AccessGameStep(float At, float Length, float Milliseconds, float Sideways, float From, float To, bool Past, bool AtStart);

/// <summary>One attempt as the lab recorded it: its game, round and guest (the NPC), what its walk did, the measured numbers (null
/// where the attempt has none: an NPC that never set off reached nothing), the frame numbers its recording skips while the NPC was
/// held and in the whole watch (null where the lab did not count them), the game's moves, and when the NPC sat (null: not in the watch).</summary>
public sealed record AccessAttempt(string Game, string Round, int Guest, AccessAttemptWalk Walk, float? ApproachSpeed, float? ContactToMove, float? FarthestFromFace,
                                   int? SkippedWhileHeld, int? SkippedInWatch, IReadOnlyList<AccessGameStep> Moves, float? SatAt)
{
    /// <summary>When the sit began, in s after the NPC was switched on ("sitBeganAt" in the file); null where none was read.</summary>
    public float? SitBeganAt { get; init; }
    /// <summary>How far from the chair's centre as built the NPC stood when its sit began, in u ("sitFrom" in the file); null where none was
    /// read. It is never the distance to an entry of the seat, which stands somewhere else.</summary>
    public float? SitFrom { get; init; }
    /// <summary>How fast the NPC walked over the stretch with no walking ground, in u/s ("gapSpeed" in the file); null where it did not or none was read.</summary>
    public float? GapSpeed { get; init; }
    /// <summary>The world side the NPC entered the seat from, as the lab scored it ("side" in the file: north, east, south or west); null
    /// where no side was scored.</summary>
    public string? Side { get; init; }
}

/// <summary>The row and lane whose attempts a count is over, so that no attempt is written twice.</summary>
public sealed record AccessAttemptsIn(string Row, string Lane);

/// <summary>Whether the NPC's ordinary walk gets through: open (not measured for this use), clear, or blocked. Blocked holds also
/// where the game then moved the NPC past the obstacle and it sat.</summary>
public enum AccessWalkAnswer { Open, Clear, Blocked }

/// <summary>The walk's answer for one use, why it is open (null when it is not), and the counts whose trials had this use's own
/// conditions or value (empty where the answer rests on an end instead of a trial at the value itself).</summary>
public sealed record AccessWalkReading(AccessWalkAnswer Walk, string? Open, IReadOnlyList<AccessCount> Counts);

/// <summary>What the lab recorded after the walk in one count, for the sentence that tells it: how many attempts, how many the game
/// moved past the obstacle after a hold, how many it moved over the whole stretch at the start, how many NPCs sat, and in how many
/// games. It never changes the walk's answer.</summary>
public sealed record AccessAfterWalk(AccessCount Count, int Attempts, int MovedPastAfterHold, int MovedAtStart, int Sat, int Games)
{
    /// <summary>How many attempts the game moved after a hold with every move landing inside the solid and none past it.</summary>
    public int LandedInside { get; init; }
}

public sealed partial class AccessCalibration
{
    /// <summary>The rows that say whether an NPC's ordinary walk gets through, each with the yes/no answer that means blocked (null: a
    /// row read at a width or height). The rows of what the game does next are not among them.</summary>
    static readonly IReadOnlyDictionary<string, string?> WalkRows = new Dictionary<string, string?>(StringComparer.Ordinal)
    {
        [AccessBehaviours.NpcWallOnWalkingGround] = "yes", [AccessBehaviours.NpcWalkingGroundUnlinkedEdges] = "no", [AccessBehaviours.NpcWalkingGroundFarGap] = "no", [AccessBehaviours.NpcWallFreeEnds] = "no", [AccessBehaviours.NpcHeadRoom] = null,
        [AccessBehaviours.NpcWalkingGroundStrip] = null, [AccessBehaviours.NpcWalkingGroundMissingTriangles] = null, [AccessBehaviours.NpcWalkingGroundGap] = null,
        [AccessBehaviours.NpcCorridorGap] = null, [AccessBehaviours.NpcNarrowing] = null,
    };

    /// <summary>The rows that say whether an NPC uses a seat: their attempts are counted by who sat, and they never answer for the walk.</summary>
    static readonly IReadOnlySet<string> SeatRows = new HashSet<string>(StringComparer.Ordinal) { AccessBehaviours.NpcSeatUse, AccessBehaviours.NpcSeatUseFrontBlocker, AccessBehaviours.SeatEntryOffWalkingGround, AccessBehaviours.SeatEntrySideSense };

    /// <summary>The one answer to "does this stop the NPC's walk" for a use: a yes/no row is read by the conditions the claim holds, a
    /// row of widths or heights at the claim's value, pace and body. A walk that got on only because the game moved the NPC in one
    /// frame is blocked; what followed is read apart (<see cref="AfterWalk"/>). A row that does not ask about the walk is refused.</summary>
    public AccessWalkReading WalkFor(string id, AccessScopeClaim claim)
    {
        var e = Entry(id);
        if (!WalkRows.TryGetValue(id, out var blocked)) throw new ArgumentException($"'{id}' does not say whether an NPC's walk gets through");
        if (blocked is not null)
        {
            var holds = claim.Holds ?? new HashSet<string>();
            var (answer, open) = AnswerFor(id, claim);
            if (TwoStarts(e, holds) is not null) return new(AccessWalkAnswer.Open, open, []);
            return new(answer is null ? AccessWalkAnswer.Open : answer == blocked ? AccessWalkAnswer.Blocked : AccessWalkAnswer.Clear, open,
                       e.Counts.Where(k => k.Conditions.Count > 0 && Meets(k, claim)).ToList());
        }
        if (claim.Value is not { } value || !float.IsFinite(value)) return new(AccessWalkAnswer.Open, NotSettled(e, Entries, claim.Holds) ?? Plain($"'{id}' is open for this use, because the use states no value of it."), []);
        var v = ForScope(id, claim);
        bool higher = e.Favours == AccessFavours.Higher;
        // beyond the generous end in the hard direction every attempt failed; at the strict end, or on its easy side, every one passed
        bool stops = v.Band.Generous is { } g && (SamePoint(value, g) ? !v.Band.GenerousInclusive : higher ? value > g : value < g);
        bool passes = v.Band.Strict is { } s && (SamePoint(value, s) ? v.Band.StrictInclusive : higher ? value < s : value > s);
        // trials of a layout, a start or a body this use does not state are not its own
        var at = TwoStarts(e, claim.Holds) is not null || e.AppliesTo is not null && OutsideScope(id, e.Row, e.AppliesTo, claim) is not null ? [] : e.Counts.Where(k => k.At.Count == 1 && SamePoint(k.At[0], value) && k.Scope?.Pace == claim.Pace
                                     && (k.Actor is null || claim.Actor is { } a && k.Actor.Matches(a))).ToList();
        if (stops != passes) return new(stops ? AccessWalkAnswer.Blocked : AccessWalkAnswer.Clear, null, at);
        return new(AccessWalkAnswer.Open, v.StrictHeldOpen ?? v.GenerousHeldOpen
                   ?? Plain($"'{id}' at {Num(value)} {e.Unit} is open for this use: "
                            + (v.Band.Strict is null ? "its trials settled no value at which every NPC got past." : v.Band.Generous is null ? "its trials settled no value at which every NPC was stopped."
                               : "it lies between the values its trials settled.")), at);
    }

    /// <summary>What followed the walk in the counts behind an answer, one entry for each count whose attempts are listed. It is
    /// evidence for the sentence that tells it and no answer: the walk stays blocked where the game moved the NPC past.</summary>
    public IReadOnlyList<AccessAfterWalk> AfterWalk(AccessWalkReading walk) =>
        walk.Counts.Where(k => k.Attempts.Count > 0).Select(k => new AccessAfterWalk(k, k.Attempts.Count, k.Attempts.Count(MovedPastAfterHold), k.Attempts.Count(a => a.Moves.Any(m => m.AtStart)),
                                                                                    k.Attempts.Count(a => a.SatAt is not null), GamesOf([k]))
            { LandedInside = k.Attempts.Count(a => a.Moves.Any(m => !m.AtStart) && !MovedPastAfterHold(a)) }).ToList();

    /// <summary>Whether a count settles its own case by the lab's rule: scored, not held open, at least four attempts over at least
    /// two games, every one with the same outcome.</summary>
    static bool OneOutcome(AccessCount k) =>
        MaySettle(k) && (k.Numerator == 0 || k.Numerator == k.Denominator) && k.Denominator >= 4 && GamesOf([k]) >= 2;

    static int GamesOf(IEnumerable<AccessCount> counts) => counts.SelectMany(k => k.Games).Select(g => g.Game).Distinct(StringComparer.Ordinal).Count();

    /// <summary>The answer of a yes/no row read by cases: that of the counts whose every condition the use states. Trials of other
    /// conditions say nothing for it, and counts that disagree or fall short of the lab's rule leave it open.</summary>
    static (string? Answer, string? Open) AnswerOfCase(AccessCalibrationEntry e, AccessScopeClaim claim)
    {
        var holds = claim.Holds ?? new HashSet<string>();
        var stated = e.Counts.Where(k => k.Conditions.Count > 0).ToList();
        var here = stated.Where(k => Meets(k, claim)).ToList();
        if (here.Count == 0 && holds.Contains(AccessScopeConditions.SolidClosesTheWay))
            return (null, $"'{e.Id}' is open for this use: no trial had a solid of its layer and depth across the whole way with this NPC's body.");
        if (here.Count == 0)
        {
            int most = stated.Max(k => k.Conditions.Count(holds.Contains));
            var missing = stated.Where(k => k.Conditions.Count(holds.Contains) == most).Select(k => k.Conditions.First(c => !holds.Contains(c))).Distinct(StringComparer.Ordinal).ToList();
            return (null, missing.Count == 1
                ? $"The answer to '{e.Id}' holds only under the condition of its trials '{missing[0]}'; that was not stated for this use, so it is open here."
                : $"The answer to '{e.Id}' holds only for what its trials measured, and none of these was stated for this use, so it is open here: {string.Join("; ", missing)}.");
        }
        if (here.Any(k => k.Numerator != 0) && here.Any(k => k.Numerator != k.Denominator))
            return (null, $"'{e.Id}' is open for this use: the trials under the conditions it states did not all end the same way.");
        if (!here.All(OneOutcome))
            return (null, $"'{e.Id}' is open for this use: it rests on {here.Sum(k => k.Denominator)} attempts in {Words(GamesOf(here))} {(GamesOf(here) == 1 ? "game" : "games")}, "
                          + "and the lab's rule asks for at least four attempts across at least two games.");
        return (here[0].Numerator > 0 ? "yes" : "no", null);
    }

    /// <summary>How near two depths of a solid are the same depth, in u: a placed object's depth is read off its own corners.</summary>
    const float SolidDepthTolerance = 1;

    /// <summary>Whether a claim states everything a count's trials had: every condition, and for a solid across the way its layer, its depth
    /// and the NPC's body.</summary>
    static bool Meets(AccessCount k, AccessScopeClaim claim) =>
        k.Conditions.All(c => claim.Holds?.Contains(c) == true)
        && (k.SolidLayer is null || claim.Layer == k.SolidLayer && claim.SolidDepth is { } d && k.Depth is { } at && MathF.Abs(d - at) <= SolidDepthTolerance
                                    && claim.Actor is { } a && k.Actor is { } b && b.Matches(a));

    /// <summary>Whether a row read by cases has a case an NPC could meet at some solid: what its trials had of the NPC (its body and how it
    /// walks) holds for one of these. A row that is not read by cases may always answer. It spares looking at a room's solids one
    /// by one where no answer can come of it.</summary>
    public bool MayAnswerForASolid(string id, IReadOnlySet<string> holds, IReadOnlyList<AccessActorScope> bodies)
    {
        var e = Entry(id);
        return e.Status != "cases" || e.Counts.Any(k => k.Conditions.Count > 0
            && k.Conditions.Where(c => c is AccessScopeConditions.StandardBodyWalking or AccessScopeConditions.HeadRoomBodyWalking).All(holds.Contains)
            && (k.Actor is null || bodies.Any(k.Actor.Matches)));
    }

    /// <summary>Whether a row has a case that names the NPC's body beside the solid's layer and depth.</summary>
    public bool NamesBodiesForASolid(string id) => Entry(id).Counts.Any(k => k.SolidLayer is not null);

    static readonly Dictionary<string, AccessAttemptWalk> Walks = new() { ["walked"] = AccessAttemptWalk.Walked, ["blocked"] = AccessAttemptWalk.Blocked, ["no departure"] = AccessAttemptWalk.NoDeparture, ["sat through"] = AccessAttemptWalk.SatThrough };

    /// <summary>A count's conditions, lane, depth and attempts, or the other row that lists its attempts.</summary>
    static (IReadOnlyList<string> Conditions, string? Lane, float? Depth, IReadOnlyList<AccessAttempt> Attempts, AccessAttemptsIn? In) CaseFields(
        JsonElement c, string id, string status, string what, int numerator, int denominator, IReadOnlyList<AccessGameTrials> games, string source)
    {
        var conditions = new List<string>();
        if (c.TryGetProperty("conditions", out var cs) && cs.ValueKind != JsonValueKind.Null)
        {
            if (status != "cases") throw Refuse(source, $"{what} states conditions of its own, which only a row read by cases has");
            if (cs.ValueKind != JsonValueKind.Array || cs.GetArrayLength() == 0 || cs.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String || !AccessScopeConditions.All.Contains(x.GetString()!)))
                throw Refuse(source, $"{what} states a condition of its trials that is not a known one");
            conditions.AddRange(cs.EnumerateArray().Select(x => x.GetString()!).Distinct(StringComparer.Ordinal));
        }
        string lane = Str(c, "lane", source, optional: true);
        float? depth = Number(c, "depth", what, source);
        if (depth is <= 0) throw Refuse(source, $"{what} gives its depth as something other than a positive number of u");
        if (depth is not null && conditions.Any(AccessScopeConditions.SolidAtTheSeat.Contains))
            throw Refuse(source, $"{what} gives a depth across the way for a solid that stands at the seat itself");
        AccessAttemptsIn? other = null;
        if (c.TryGetProperty("attemptsIn", out var ai) && ai.ValueKind != JsonValueKind.Null)
            other = new AccessAttemptsIn(Str(ai, "row", source), Str(ai, "lane", source));
        var attempts = new List<AccessAttempt>();
        if (c.TryGetProperty("attempts", out var ats) && ats.ValueKind != JsonValueKind.Null)
        {
            if (ats.ValueKind != JsonValueKind.Array || ats.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.Object)) throw Refuse(source, $"the attempts of {what} are not a list");
            if (other is not null || lane.Length == 0) throw Refuse(source, $"{what} lists its attempts without naming their lane, or beside another row that lists them");
            foreach (var a in ats.EnumerateArray()) attempts.Add(Attempt(a, id, what, source));
            // a row counts what its own question asks, and a walk that needed the game's move is blocked whichever way it is counted
            bool seat = SeatRows.Contains(id);
            if (!WalkRows.TryGetValue(id.Split('@')[0], out var blocked) && !seat) throw Refuse(source, $"{what} lists attempts, and its row asks neither whether the walk gets through nor whether the NPC sits");
            if (seat && attempts.Any(a => a.Walk == AccessAttemptWalk.Blocked))
                throw Refuse(source, $"{what} lists an attempt whose walk was blocked, which belongs to the rows of the walk and is never counted as a seat used");
            if (!seat && attempts.Any(a => a.Walk == AccessAttemptWalk.SatThrough))
                throw Refuse(source, $"{what} lists an attempt whose sit went through a solid, which says nothing of whether the walk gets through");
            if (seat && attempts.Count == denominator && attempts.Count(a => a.SatAt is not null) is var sat && sat != numerator)
                throw Refuse(source, $"{what} counts {numerator} of {denominator}, and in its attempts {sat} of {denominator} sat");
            int through = attempts.Count(a => a.Walk == AccessAttemptWalk.Walked);
            if (!seat && attempts.Count == denominator && numerator != (blocked == "yes" ? denominator - through : through))
                throw Refuse(source, $"{what} counts {numerator} of {denominator}, and in its attempts {through} of {denominator} walked through");
            if (attempts.Count != denominator || games.Any(g => attempts.Count(a => a.Game == g.Game) != g.Trials))
                throw Refuse(source, $"the attempts listed in {what} are not the {denominator} trials of its games");
            if (attempts.GroupBy(a => (a.Game, a.Round, a.Guest)).Any(g => g.Count() > 1)) throw Refuse(source, $"{what} lists one attempt twice");
        }
        return (conditions, lane.Length > 0 ? lane : null, depth, attempts, other);
    }

    static AccessAttempt Attempt(JsonElement a, string id, string what, string source)
    {
        int? Counted(string name) => a.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? Whole(name) : null;
        int Whole(string name) => a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) && n >= 0 ? n
            : throw Refuse(source, $"an attempt of {what} does not give its {name} as a whole number");
        float Need(JsonElement o, string name) => Number(o, name, $"an attempt of {what}", source) ?? throw Refuse(source, $"an attempt of {what} has a move by the game without its {name}");
        var walk = EnumField(a, "walk", id, source, Walks) ?? throw Refuse(source, $"an attempt of {what} does not say what its walk did");
        var moves = new List<AccessGameStep>();
        if (a.TryGetProperty("moves", out var ms) && ms.ValueKind != JsonValueKind.Null)
        {
            if (ms.ValueKind != JsonValueKind.Array || ms.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.Object)) throw Refuse(source, $"the game's moves in an attempt of {what} are not a list");
            foreach (var m in ms.EnumerateArray())
            {
                string lands = Str(m, "lands", source), after = Str(m, "after", source);
                if (lands is not ("past" or "inside") || after is not ("hold" or "start"))
                    throw Refuse(source, $"a move by the game in an attempt of {what} does not say whether it landed past or inside the obstacle, and after a hold or at the start");
                moves.Add(new AccessGameStep(Need(m, "at"), Need(m, "length"), Need(m, "ms"), Need(m, "sideways"), Need(m, "from"), Need(m, "to"), lands == "past", after == "start"));
            }
        }
        if (walk != AccessAttemptWalk.Blocked && moves.Count > 0)
            throw Refuse(source, $"an attempt of {what} records a move by the game and does not say the walk was blocked");
        return new AccessAttempt(Str(a, "game", source), Str(a, "round", source), Whole("guest"), walk, Number(a, "approachSpeed", what, source), Number(a, "contactToMove", what, source),
                                 Number(a, "farthestFromFace", what, source), Counted("skippedWhileHeld"), Counted("skippedInWatch"), moves, Number(a, "satAt", what, source))
               { SitBeganAt = Number(a, "sitBeganAt", what, source), SitFrom = Number(a, "sitFrom", what, source), GapSpeed = Number(a, "gapSpeed", what, source), Side = SideOf(a, what, source) };
    }

    static AccessNotSettled? NotSettledOf(JsonElement el, string id, string source)
    {
        if (!el.TryGetProperty("notSettled", out var n) || n.ValueKind == JsonValueKind.Null) return null;
        string Say(string part) => n.ValueKind == JsonValueKind.Object && n.TryGetProperty(part, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { } s
            && s.StartsWith("Not settled: ", StringComparison.Ordinal) && s.IndexOf('.') == s.Length - 1 ? s
            : throw Refuse(source, $"'{id}' does not say in one sentence what is not settled for the reason '{part}'");
        return new(Say("start"), Say("inRoom"), Say("startsDisabled"), Say("layout"));
    }

    static string? SideOf(JsonElement a, string what, string source) =>
        Str(a, "side", source, optional: true) is not { Length: > 0 } s ? null
        : s is "north" or "east" or "south" or "west" ? s : throw Refuse(source, $"an attempt of {what} names the side '{s}', which is not north, east, south or west");

    static float? Number(JsonElement o, string name, string what, string source) =>
        !o.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null ? null
        : v.ValueKind == JsonValueKind.Number && float.IsFinite(v.GetSingle()) ? v.GetSingle() : throw Refuse(source, $"{what} gives its {name} as something other than a number");

    /// <summary>A row read by cases gives no answer of its own: each count states its trials' conditions, or says why it settles
    /// nothing, and at least one case is settled (a row with none is open).</summary>
    static void CheckCases(string id, IReadOnlyList<AccessCount> counts, AccessRowScope? appliesTo, string source)
    {
        if (appliesTo is not null) throw Refuse(source, $"'{id}' is read by cases and states one scope for all its trials");
        if (counts.FirstOrDefault(k => k.Conditions.Count == 0 && k.HeldOpen is null) is { } bare)
            throw Refuse(source, $"the count '{bare.Class}' of '{id}' states neither the conditions of its trials nor why it settles nothing");
        if (!counts.Any(k => k.Conditions.Count > 0 && OneOutcome(k)))
            throw Refuse(source, $"'{id}' is read by cases, and no case of it holds at least four attempts across at least two games with one outcome");
    }

    /// <summary>A count over another row's attempts holds the same games, and what it counts is what those attempts say: on a layer's
    /// row of what blocks a body the walks that were blocked, on a layer's row of what carries one the walks that got through, on any
    /// other row the NPCs the game got on after a hold.</summary>
    static void CheckAttemptsIn(IReadOnlyDictionary<string, AccessCalibrationEntry> entries, string source)
    {
        foreach (var e in entries.Values)
            foreach (var k in e.Counts.Where(k => k.AttemptsIn is not null))
            {
                var there = entries.GetValueOrDefault(k.AttemptsIn!.Row)?.Counts.Where(x => x.Lane == k.AttemptsIn.Lane && x.Attempts.Count > 0).ToList();
                if (there is not { Count: 1 } || there[0].Denominator != k.Denominator || !there[0].Games.OrderBy(g => g.Game, StringComparer.Ordinal).SequenceEqual(k.Games.OrderBy(g => g.Game, StringComparer.Ordinal))
                    || there[0].Attempts.Count(a => e.Effect switch { AccessLayerEffect.BlocksBody => a.Walk == AccessAttemptWalk.Blocked, AccessLayerEffect.Supports => a.Walk == AccessAttemptWalk.Walked, _ => GotOnAfterHold(a) }) != k.Numerator)
                    throw Refuse(source, $"the count '{k.Class}' of '{e.Id}' does not agree with the attempts it names, lane {k.AttemptsIn.Lane} of '{k.AttemptsIn.Row}'");
            }
    }

    static bool MovedPastAfterHold(AccessAttempt a) => a.Moves.Any(m => m.Past && !m.AtStart);

    /// <summary>Whether the game's move after a hold got the NPC on: past the obstacle, or into a solid from where it went on and then sat.</summary>
    static bool GotOnAfterHold(AccessAttempt a) => MovedPastAfterHold(a) || a.SatAt is { } sat && a.Moves.Any(m => !m.AtStart && m.At < sat);
}

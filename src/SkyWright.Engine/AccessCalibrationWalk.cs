using System.Text.Json;

namespace SkyWright.Engine;

// WHAT AN NPC'S WALK DID IN THE LAB, attempt by attempt, and what may be read from it. The walk and what the game did next are two
// facts: a walk that something stopped is blocked, also where the game then moved the NPC past in one frame and it sat.

/// <summary>How the ordinary walk of one attempt ended: walked to the other side, stopped at the obstacle, or never set off while
/// it was watched. A walk that went on only after the game moved the NPC in one frame is <see cref="Blocked"/>.</summary>
public enum AccessAttemptWalk { Walked, Blocked, NoDeparture }

/// <summary>One move the game made with an NPC in a single frame: when (s after the NPC was switched on), how far and in how many
/// ms, how much of it was sideways, where it began and ended along the way (u from the obstacle's near side), whether that was past
/// the obstacle or inside it, and whether it came at the start of the walk instead of after the NPC was held.</summary>
public sealed record AccessGameStep(float At, float Length, float Milliseconds, float Sideways, float From, float To, bool Past, bool AtStart);

/// <summary>One attempt as the lab recorded it: its game, round and guest (the NPC), what its walk did, the measured numbers (null
/// where the attempt has none: an NPC that never set off reached nothing), the frame numbers its recording skips while the NPC was
/// held and in the whole watch, the game's moves, and when the NPC sat (null: not in the watch).</summary>
public sealed record AccessAttempt(string Game, string Round, int Guest, AccessAttemptWalk Walk, float? ApproachSpeed, float? ContactToMove, float? FarthestFromFace,
                                   int SkippedWhileHeld, int SkippedInWatch, IReadOnlyList<AccessGameStep> Moves, float? SatAt);

/// <summary>The row and lane whose attempts a count is over, so that no attempt is written twice.</summary>
public sealed record AccessAttemptsIn(string Row, string Lane);

public sealed partial class AccessCalibration
{
    /// <summary>Whether a count settles its own case by the lab's rule: scored, not held open, at least four attempts over at least
    /// two games, every one with the same outcome.</summary>
    static bool OneOutcome(AccessCount k) =>
        MaySettle(k) && (k.Numerator == 0 || k.Numerator == k.Denominator) && k.Denominator >= 4 && GamesOf([k]) >= 2;

    static int GamesOf(IEnumerable<AccessCount> counts) => counts.SelectMany(k => k.Games).Select(g => g.Game).Distinct(StringComparer.Ordinal).Count();

    /// <summary>The answer of a yes/no row read by cases: that of the counts whose every condition the use states. Trials of other
    /// conditions say nothing for it, and counts that disagree or fall short of the lab's rule leave it open.</summary>
    static (string? Answer, string? Open) AnswerOfCase(AccessCalibrationEntry e, IReadOnlySet<string> holds)
    {
        var stated = e.Counts.Where(k => k.Conditions.Count > 0).ToList();
        var here = stated.Where(k => k.Conditions.All(holds.Contains)).ToList();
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

    static readonly Dictionary<string, AccessAttemptWalk> Walks = new() { ["walked"] = AccessAttemptWalk.Walked, ["blocked"] = AccessAttemptWalk.Blocked, ["no departure"] = AccessAttemptWalk.NoDeparture };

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
        AccessAttemptsIn? other = null;
        if (c.TryGetProperty("attemptsIn", out var ai) && ai.ValueKind != JsonValueKind.Null)
            other = new AccessAttemptsIn(Str(ai, "row", source), Str(ai, "lane", source));
        var attempts = new List<AccessAttempt>();
        if (c.TryGetProperty("attempts", out var ats) && ats.ValueKind != JsonValueKind.Null)
        {
            if (ats.ValueKind != JsonValueKind.Array || ats.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.Object)) throw Refuse(source, $"the attempts of {what} are not a list");
            if (other is not null || lane.Length == 0) throw Refuse(source, $"{what} lists its attempts without naming their lane, or beside another row that lists them");
            foreach (var a in ats.EnumerateArray()) attempts.Add(Attempt(a, id, what, source));
            if (attempts.Count != denominator || games.Any(g => attempts.Count(a => a.Game == g.Game) != g.Trials))
                throw Refuse(source, $"the attempts listed in {what} are not the {denominator} trials of its games");
            if (attempts.GroupBy(a => (a.Game, a.Round, a.Guest)).Any(g => g.Count() > 1)) throw Refuse(source, $"{what} lists one attempt twice");
        }
        return (conditions, lane.Length > 0 ? lane : null, depth, attempts, other);
    }

    static AccessAttempt Attempt(JsonElement a, string id, string what, string source)
    {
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
        return new AccessAttempt(Str(a, "game", source), Str(a, "round", source), Whole("guest"), walk, Number(a, "approachSpeed", what, source), Number(a, "contactToMove", what, source),
                                 Number(a, "farthestFromFace", what, source), Whole("skippedWhileHeld"), Whole("skippedInWatch"), moves, Number(a, "satAt", what, source));
    }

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

    /// <summary>A count over another row's attempts holds the same games, and what it counts, being moved past the obstacle by the
    /// game after a hold, is what those attempts say.</summary>
    static void CheckAttemptsIn(IReadOnlyDictionary<string, AccessCalibrationEntry> entries, string source)
    {
        foreach (var e in entries.Values)
            foreach (var k in e.Counts.Where(k => k.AttemptsIn is not null))
            {
                var there = entries.GetValueOrDefault(k.AttemptsIn!.Row)?.Counts.Where(x => x.Lane == k.AttemptsIn.Lane && x.Attempts.Count > 0).ToList();
                if (there is not { Count: 1 } || there[0].Denominator != k.Denominator || !there[0].Games.OrderBy(g => g.Game, StringComparer.Ordinal).SequenceEqual(k.Games.OrderBy(g => g.Game, StringComparer.Ordinal))
                    || there[0].Attempts.Count(MovedPastAfterHold) != k.Numerator)
                    throw Refuse(source, $"the count '{k.Class}' of '{e.Id}' does not agree with the attempts it names, lane {k.AttemptsIn.Lane} of '{k.AttemptsIn.Row}'");
            }
    }

    static bool MovedPastAfterHold(AccessAttempt a) => a.Moves.Any(m => m.Past && !m.AtStart);
}

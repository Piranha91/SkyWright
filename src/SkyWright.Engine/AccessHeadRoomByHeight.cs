using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

/// <summary>A default height of a playable adult race: the race, its sex, and the plugin whose version of the race wins.</summary>
public sealed record AccessDefaultHeight(FormKey Race, string RaceName, AccessNpcSex Sex, float Height, string Plugin)
{
    public override string ToString() => FormattableString.Invariant($"{Race} {RaceName} {Sex} {Height:R} {Plugin}");
}

/// <summary>The least and the greatest default height of a setup's playable adults, by its winning races. Where the setup has no such race, or one of those heights is no height, <paramref name="Unread"/> says so as a clause and neither end is known.
/// A use is judged for the taller of the greatest and the tallest NPC the records tie to it.</summary>
public sealed record AccessPlayableHeights(AccessDefaultHeight? Least, AccessDefaultHeight? Greatest, string? Unread)
{
    /// <summary>The one selection of them, from each race's winning version.</summary>
    public static AccessPlayableHeights Of(IEnumerable<(FormKey Race, string? EditorId, string Plugin, bool Playable, bool Child, bool Deleted, float Male, float Female)> races)
    {
        var all = races.Where(r => r is { Playable: true, Child: false, Deleted: false }).OrderBy(r => r.Race.ToString(), StringComparer.Ordinal)
            .SelectMany(r => new[] { (AccessNpcSex.Male, r.Male), (AccessNpcSex.Female, r.Female) }.Select(x => new AccessDefaultHeight(r.Race, r.EditorId ?? r.Race.ToString(), x.Item1, x.Item2, r.Plugin))).ToList();
        if (all.Count == 0) return new(null, null, "the load order has no playable adult race");
        if (all.FirstOrDefault(x => !(x.Height > 0 && float.IsFinite(x.Height))) is { } bad) return new(null, null, $"the default height of the playable race {bad.RaceName} from {bad.Plugin} could not be read");
        return new(all.MinBy(x => x.Height), all.MaxBy(x => x.Height), null);
    }

    /// <summary>All of it as one line, for the key of a saved room.</summary>
    public string Key => Unread is { } u ? $"not read: {u}" : $"least {Least}; greatest {Greatest}";
}

/// <summary>What the calibration infers for bodies that were not measured, from the measured ends of the head-room row and kept apart from them: the undersides walked under up to a height, and the one every body of a range is stopped
/// under. A scale is an end of a range when it lies within <see cref="Steps"/> float steps of it, as the products of the plugins' numbers do.</summary>
public sealed record AccessHeightInference(IReadOnlyList<(float Underside, float UpTo)> Passes, float StopUnderside, float StopFrom, float StopUpTo)
{
    const int Steps = 4;
    internal static bool AtEnd(float scale, float end) => float.IsFinite(scale) && scale > 0 && Math.Abs((long)BitConverter.SingleToInt32Bits(scale) - BitConverter.SingleToInt32Bits(end)) <= Steps;
    /// <summary>The scale of the tallest body anything here speaks for.</summary>
    internal float TallestMeasured => Passes.Max(p => p.UpTo);
    internal static bool UpToEnd(float scale, float end) => scale <= end || AtEnd(scale, end);

    /// <summary>Whether a body of this scale lies in the range every measured body of which was stopped under <see cref="StopUnderside"/>. No answer rests on it yet: a stop needs a passage shown to be one.</summary>
    public bool InStopRange(float scale) => (scale >= StopFrom || AtEnd(scale, StopFrom)) && UpToEnd(scale, StopUpTo);

    /// <summary>Two different scales in words, with as many digits as tell them apart.</summary>
    internal static (string, string) Apart(float x, float y)
    {
        var c = System.Globalization.CultureInfo.InvariantCulture;
        for (string f = "0.###"; f.Length < 12; f += "#") if (x.ToString(f, c) != y.ToString(f, c)) return (x.ToString(f, c), y.ToString(f, c));
        return (x.ToString("R", c), y.ToString("R", c));
    }
}

/// <summary>Whom a use's head room was judged for and on what: the body that needs most, the height above its footing from which it walks under, and whether this very body was the one measured or the height is inferred from a measured
/// one, <paramref name="InferredFrom"/> (null where the body was measured). It never says the answer itself was measured: whether the way has the trials' conditions (level ground, one flat solid across it) is not established.</summary>
public sealed record AccessHeadRoomBasis(string Body, float Scale, float WalksUnderFrom, bool BodyMeasured, string? InferredFrom);

/// <summary>What the head room asks of one body of a use: the name a reason gives it, and the band for it.</summary>
sealed record AccessHeadRoomNeed(AccessOpenFor Name, float Scale, AccessVerdictBand Verdict, string? InferredFrom);

public sealed partial class AccessCalibration
{
    /// <summary>What is inferred by height for bodies the head-room row does not name (null: the file infers nothing).</summary>
    public AccessHeightInference? HeadRoomByHeight { get; private init; }

    /// <summary>The underside from which a body of this scale is inferred to walk under, and the measured body it is inferred from: one at least as tall, whose own settled end at this pace is no higher. Null: nothing measured speaks for it.</summary>
    internal (float Underside, AccessActorScope From)? WalksUnderFrom(float scale, AccessPace? pace)
    {
        const string id = AccessBehaviours.NpcHeadRoom;
        foreach (var p in (HeadRoomByHeight?.Passes ?? []).OrderBy(p => p.Underside))
            if (scale > 0 && AccessHeightInference.UpToEnd(scale, p.UpTo)
                && Entry(id).AppliesTo?.Actors.FirstOrDefault(a => AccessHeightInference.UpToEnd(p.UpTo, a.LoadScale) && ForScope(id, new AccessScopeClaim(a, Pace: pace)).Band.Strict is { } s && s <= p.Underside) is { } from)
                return (p.Underside, from);
        return null;
    }

    static AccessHeightInference? ByHeight(System.Text.Json.JsonElement root, string purpose, string source)
    {
        // a shipped file states its inferences: without them the check would fall back to the measured bodies alone and not say so
        if (!root.TryGetProperty("inferences", out var list)) return purpose == "shipped" ? throw Refuse(source, "it does not list what is inferred by height") : null;
        AccessCalibrationException Bad() => Refuse(source, "its inferences are not the one this version knows, the head room by height");
        if (list.ValueKind != System.Text.Json.JsonValueKind.Array || list.GetArrayLength() != 1 || list[0] is not { ValueKind: System.Text.Json.JsonValueKind.Object } one) throw Bad();
        float Num(System.Text.Json.JsonElement o, string name) => o.ValueKind == System.Text.Json.JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Number && v.TryGetSingle(out var f) && f > 0 && float.IsFinite(f) ? f : throw Bad();
        if (Str(one, "id", source) != "npc.head-room.by-height" || Str(one, "from", source) != AccessBehaviours.NpcHeadRoom || Str(one, "status", source) != "inferred") throw Bad();
        if (!one.TryGetProperty("passes", out var passes) || passes.ValueKind != System.Text.Json.JsonValueKind.Array || !one.TryGetProperty("stop", out var stop)) throw Bad();
        return new([.. passes.EnumerateArray().Select(p => (Num(p, "underside"), Num(p, "upTo")))], Num(stop, "underside"), Num(stop, "from"), Num(stop, "upTo"));
    }
}

static class AccessHeadRoomByHeight
{
    /// <summary>The head room of a use by the tallest body it is judged for: the tallest playable adult's default or a taller NPC of <paramref name="actors"/>. A body the row measured keeps its own ends; for another the end it walks under from is
    /// inferred by height, and the end it is stopped at stays open. An NPC whose height was not read may be the tallest, so it leaves the use open; an empty list is judged for the default alone.
    /// The members of a faction that owns the target ask for room and are no evidence of a stop: nothing says that one of them comes. What is not known of them leaves open whether there is room for the tallest, and what stops the use's own NPCs still does.</summary>
    public static AccessHeadRoomScope Of(AccessCalibration cal, IReadOnlyList<AccessUseActor>? actors, AccessPlayableHeights heights)
    {
        const string id = AccessBehaviours.NpcHeadRoom;
        var open = new AccessVerdictBand(new AccessBand(null, false, null, false), null, null);
        if (actors is null) return new(open, null, NotAssessedCode.NpcHeightUnread);
        static bool Unread(AccessUseActor a) => a.Members is null && a.Each.Any(b => b.Walking is null);
        var gaps = actors.Where(a => a.Members?.Gap is not null).ToList(); string? gap = gaps.FirstOrDefault()?.Members!.Gap;
        var pace = cal.Entry(id).UnderLabRule ? AccessPace.Walk : (AccessPace?)null;
        var measured = cal.Entry(id).AppliesTo?.Actors ?? [];
        if (actors.FirstOrDefault(a => a.ListNotRead is not null || Unread(a)) is { } first)
        {
            bool list = first.ListNotRead is not null;
            return new(open, first, list ? NotAssessedCode.NpcListUnread : NotAssessedCode.NpcHeightUnread)
            { OpenFor = [.. actors.Where(a => list ? a.ListNotRead is not null : a.ListNotRead is null && (Unread(a) || gaps.Contains(a))).Select(a => list ? new AccessOpenFor(a.Name) : AccessOpenFor.Owner(a)).Distinct()], Tallest = Default(), FactionGap = gap };
        }
        AccessHeadRoomNeed Need(AccessOpenFor name, AccessActorScope body)
        {
            // the matcher takes each number of a body within a small tolerance; one shorter or taller than the body measured by more than float error was not measured, so neither what that one walked under nor what stopped it is lent to it
            var own = measured.Any(m => m.Matches(body) && AccessHeightInference.AtEnd(body.LoadScale, m.LoadScale)) ? cal.ForScope(id, new AccessScopeClaim(body, Pace: pace)) : null;
            if (body.Body is not (AccessNpcBodyKind.Adult or AccessNpcBodyKind.Child)) return new(name, body.LoadScale, own ?? open, null);
            // the lower of what this body and a taller one were measured to walk under, so that a shorter NPC never asks for more room than a taller one; what stopped this body still stops it
            return cal.WalksUnderFrom(body.LoadScale, pace) is { } by && !(own?.Band.Strict <= by.Underside)
                ? new(name, body.LoadScale, new(new AccessBand(own?.Band.Generous, own?.Band.GenerousInclusive ?? false, by.Underside, true), null, null), AccessCalibration.Describe(by.From)) : new(name, body.LoadScale, own ?? open, null);
        }
        var of = actors.Where(a => a.Members is null).SelectMany(a => a.Possible is { } p ? p.Bodies.Select(b => Need(AccessNpcBody.OfList(p, [b]), b.Body.Walking!)) : [Need(new(a.Name), a.Walking!)]).ToList();
        // the default adult's own stop says nothing of a shorter NPC, and a use no NPC is tied to is stopped for no one
        var stops = of.Count == 0 ? open.Band : of.Select(n => n.Verdict).Aggregate(AccessNpcBody.Both).Band;
        if (gaps.Count > 0)
            return new(new(stops with { Strict = null, StrictInclusive = false }, null, null), stops.Generous is null ? gaps[0] : null, stops.Generous is null ? NotAssessedCode.NpcHeightUnread : null)
            { OpenCode = stops.Generous is null ? null : NotAssessedCode.NpcHeightUnread, OpenFor = [.. gaps.Select(AccessOpenFor.Owner).Distinct()], Needs = of, Tallest = Default(), FactionGap = gap };
        List<AccessHeadRoomNeed> Owners(bool one) => actors.Where(a => a.Members is not null && a.Faction != one).SelectMany(a => a.Members!.Bodies.Select(b => Need(new(b.Name) { Holder = one ? a.Name : null }, b.Walking!))).ToList();
        AccessHeadRoomNeed? most = Default();
        AccessHeadRoomNeed? Default() => heights.Greatest is not { } tallest ? null : Need(new($"an NPC as tall as the tallest playable adult ({tallest.RaceName} from {tallest.Plugin})"),
                        new AccessActorScope(AccessNpcBodyKind.Adult, tallest.Height, 1, 1, AccessUnderside.Flat, AccessGait.Walk) { Race = tallest.Race, RaceName = tallest.RaceName, Sex = tallest.Sex });
        // the one owner is named as what decides only where that NPC asks for more than the default adult does
        of = [.. of, .. Owners(one: false)]; var single = Owners(one: true);
        List<AccessHeadRoomNeed> all = most is null ? [.. of, .. single] : [.. of, most, .. single]; of = [.. of, .. single];
        var notKnown = all.Where(n => n.Verdict.Band.Strict is null).ToList();
        if (most is null || notKnown.Count > 0)
        {
            // no height is known from which all of them walk under; one that stops every NPC of the use still does
            var why = most is null ? NotAssessedCode.NpcDefaultHeightMissing : NotAssessedCode.NpcHeadRoomUnmeasured;
            return new(new(stops with { Strict = null, StrictInclusive = false }, null, null), null, stops.Generous is null ? why : null)
            { OpenCode = why, DefaultsMissing = heights.Unread, Needs = of, Tallest = most, TallestMeasured = cal.HeadRoomByHeight!.TallestMeasured, OpenFor = [.. notKnown.Select(n => n.Name).Distinct()] };
        }
        var walks = all.Select(n => n.Verdict).Aggregate(AccessNpcBody.Both).Band;
        var decides = all.OrderByDescending(n => n.Verdict.Band.Strict).ThenByDescending(n => n.Scale).ThenBy(n => n.InferredFrom is null).First();
        return new(new(new AccessBand(stops.Generous, stops.GenerousInclusive, walks.Strict, walks.StrictInclusive), null, null), null, null)
        { OpenCode = NotAssessedCode.NpcHeadRoomUnmeasured, Needs = of, Tallest = most, Basis = new(decides.Name.Name, decides.Scale, walks.Strict!.Value, decides.InferredFrom is null, decides.InferredFrom) };
    }
}

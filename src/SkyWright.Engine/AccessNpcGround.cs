using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Core;

namespace SkyWright.Engine;

// THE NPC GROUND OF ONE CELL (plan 2.5.1, 2.4): the order's navmesh sampled on the walkable raster of RouteConnectivity, with
// every present solid cut in, per pass. Every limit is read from the calibration by row id; the raster spacing is the plan's.

/// <summary>The limits one pass applies to an NPC's body, each from its calibration row (plan 2.4). <see cref="Radius"/> is the
/// strict path-line model radius (0 in the generous pass: only a full-width cut stops it). An object blocks the body where it
/// stands higher than <see cref="StepUp"/> above the feet or floats higher than <see cref="FloatWall"/>, and its underside is
/// below <see cref="Top"/>. Whether a height at an end itself is got over is the row's to say: <see cref="StepsUp"/> and
/// <see cref="Floats"/> ask it, and nothing compares with the two numbers itself. An open end gives the strict pass the end that blocks most and the generous pass the one that
/// blocks least.</summary>
public sealed record AccessNpcBody(AccessPass Pass, float Radius, float StepUp, float FloatWall, float Top, bool WalksUnderAtTop = true)
{
    /// <summary>An NPC's standing height is this many units times its race's height, its own height setting and its placed
    /// scale (plan 13.38 (2)).</summary>
    public const float StandingUnit = AccessActorUnits.Standing;

    /// <summary>The rows <see cref="StepUp"/> and <see cref="FloatWall"/> come from, with which of their ends are themselves inside.</summary>
    public AccessBand StepRow { get; init; } = new(null, false, null, false);
    public AccessBand FloatRow { get; init; } = new(null, false, null, false);

    /// <summary>Whether the body gets up onto a top (or over to ground) this high above its feet.</summary>
    public bool StepsUp(float over) => over <= 0 || Takes(StepRow, over);

    /// <summary>Whether something whose underside is this high above the feet hangs too high to be stepped over.</summary>
    public bool Floats(float over) => over > 0 && !Takes(FloatRow, over);

    /// <summary>The strict body takes what every attempt passed; the generous body all but what every attempt failed (a value a row states as both is no such value).</summary>
    bool Takes(AccessBand row, float over) =>
        row.Passes(over, AccessFavours.Higher) || Pass == AccessPass.Generous && !row.Refuses(over, AccessFavours.Higher);

    /// <summary>The body of one pass for NPCs the head-room row's ends <paramref name="headRoom"/> speak for (from
    /// <see cref="HeadRoomSpeaksFor"/>; null: they speak for no NPC the use is for, so its head room is open).</summary>
    public static AccessNpcBody Of(AccessCalibration cal, AccessPass pass, AccessBand? headRoom = null) => Of(cal, pass, new AccessNpcWalker(headRoom));

    /// <summary>The body of one pass for the NPCs <paramref name="who"/> states.</summary>
    public static AccessNpcBody Of(AccessCalibration cal, AccessPass pass, AccessNpcWalker who)
    {
        bool strict = pass == AccessPass.Strict; var headRoom = who.HeadRoom;
        var step = cal.ForVerdict(AccessBehaviours.NpcStepUp).Band;
        var flt = cal.ForVerdict(AccessBehaviours.NpcFloatWall).Band;
        float stepUp = (strict ? step.Strict : step.Generous) ?? (strict ? 0 : float.PositiveInfinity);
        float floatWall = (strict ? flt.Strict : flt.Generous) ?? (strict ? 0 : float.PositiveInfinity);
        // plan 13.39 (2), corrected by the first overhead-ladder game (coordinator, December 22): the body's top comes only
        // from the measured row npc.head-room, whose ends are heights above the feet in units, not fractions of the NPC's
        // height (an NPC at scale 1.3 walked under what stopped the standard one). Where the pass's end is open, or the ends do
        // not speak for this NPC, the strict body has no top (every solid over the way stops it) and the generous body ignores
        // anything whose underside floats above the step it gets up
        // with the head room left aside only the height between the two ends is: what the row says stops these NPCs still stops both bodies
        bool certain = strict && !who.HeadRoomAside;
        float? end = certain ? headRoom?.Strict : headRoom?.Generous;
        bool known = end is not null;
        float top = known ? end!.Value : certain ? float.PositiveInfinity : stepUp;
        bool under = !known || (certain ? headRoom!.StrictInclusive : headRoom!.GenerousInclusive);
        // the opening a body needs comes from the two ends of npc.corridor-gap (the narrowest width walked through every time, the
        // widest refused every time), read for this walk: its trials met the opening on its centre line, which no walk over a
        // raster can state, so for a room the row is open and the generous body needs no width. The strict body never takes an
        // opening narrower than the one the trials passed at their best, whatever the walk states
        var gap = cal.ForScope(AccessBehaviours.NpcCorridorGap, new AccessScopeClaim(who.StandardBody ? Standard : null, Holds: who.Holds,
                                                                                    Pace: cal.Entry(AccessBehaviours.NpcCorridorGap).UnderLabRule ? AccessPace.Walk : null)).Band;
        float radius = !strict ? who.Point ? 0 : (gap.Generous ?? 0) / 2
            : MathF.Max(cal.ModelValue(AccessBehaviours.NpcPathLineModelRadius, StrictPathLineRule) ?? 0, (gap.Strict ?? cal.Entry(AccessBehaviours.NpcCorridorGap).Band.Strict ?? 0) / 2);
        return new AccessNpcBody(pass, radius, stepUp, floatWall, top, under) { StepRow = step, FloatRow = flt };
    }

    /// <summary>The standard adult body of the lab's trials, a man of NordRace, walking.</summary>
    public static readonly AccessActorScope Standard = new(AccessNpcBodyKind.Adult, 1.03f, 1f, 1f, AccessUnderside.Flat, AccessGait.Walk)
    { Race = FormKey.Factory("013746:Skyrim.esm"), RaceName = "NordRace", Sex = AccessNpcSex.Male };

    /// <summary>What the head-room row says for a use whose verdict speaks for <paramref name="actors"/> (plan 13.55 (1), 13.71
    /// (4)). THE ONE PLACE THE ROW'S SCOPE IS TESTED: each NPC's body is claimed through the calibration's
    /// <see cref="AccessCalibration.ForScope"/>, with its race's height, its own height setting and its placed scale apart (never
    /// one product), an NPC at a walk under a flat underside. The flat underside is the claim's own form: a solid is always judged
    /// at its lowest point over the body's width along the crossing (the runs in the body's column), and a body that clears a
    /// flat slab at a height clears any shape everywhere at or above it (plan 13.90 (1)). The ends apply only when every listed
    /// NPC's height was read and every one is in the row's scope. Otherwise the band is open, with the first NPC they do not speak
    /// for and the reason's code: its height could not be read, or its body is not the one measured (the band then carries the
    /// calibration's sentence). No list (the reader gave none) is a height not read; an empty list (only visitors no record
    /// names) is a use no NPC is tied to, judged for no one.</summary>
    /// <param name="heights">The default heights of the setup's playable adults: the use is then judged by the taller of them and its NPCs (<see cref="AccessHeadRoomByHeight"/>). Null: the view reads no races, and only measured bodies are spoken for.</param>
    public static AccessHeadRoomScope HeadRoomSpeaksFor(AccessCalibration cal, IReadOnlyList<AccessUseActor>? actors, AccessPlayableHeights? heights = null)
    {
        if (heights is not null && cal.HeadRoomByHeight is not null) return AccessHeadRoomByHeight.Of(cal, actors, heights);
        const string id = AccessBehaviours.NpcHeadRoom;
        var open = new AccessVerdictBand(new AccessBand(null, false, null, false), null, null);
        if (actors is null) return new(open, null, NotAssessedCode.NpcHeightUnread);
        // plan 13.90 (3): no NPC is tied to the use in the records read, so head room is judged for no one
        if (actors.Count == 0) return new(open, null, NotAssessedCode.NpcNoneTiedToUse);
        // plan 13.90 (2): the claim is for an NPC at a walk; an end whose trials were at another pace (or whose pace was not
        // recorded) is open for it. A row the lab's rule does not govern (a test file's) has no trials to carry a pace
        var pace = cal.Entry(id).UnderLabRule ? AccessPace.Walk : (AccessPace?)null;
        AccessVerdictBand? band = null, owners = null;
        // every NPC of the use is judged for itself; the reason names each one it stays open for
        var outside = new List<(AccessUseActor Who, NotAssessedCode Code, AccessVerdictBand Band, AccessOpenFor Name)>(); var ofList = new Dictionary<string, List<AccessPossibleBody>>(StringComparer.Ordinal);
        var ofOwners = new HashSet<AccessUseActor>(ReferenceEqualityComparer.Instance);
        foreach (var a in actors)
        {
            if (a.ListNotRead is not null) { outside.Add((a, NotAssessedCode.NpcListUnread, open, new(a.Name))); continue; }
            // the members of a faction that owns the target ask for room, and are no evidence of a stop
            if (a.Members is { Gap: null } its)
            {
                foreach (var m in its.Bodies)
                    if (cal.Entry(id).AppliesTo is { Actors.Count: > 0 } row && !row.Actors.Any(x => x.Matches(m.Walking!))) { ofOwners.Add(m); outside.Add((m, NotAssessedCode.NpcHeadRoomUnmeasured, open, new(m.Name) { Holder = a.Faction ? null : a.Name })); }
                    else owners = cal.ForScope(id, new AccessScopeClaim(m.Walking!, Pace: pace)) is var needs && owners is null ? needs : Both(owners!, needs);
                continue;
            }
            if (a.Members is not null) { ofOwners.Add(a); outside.Add((a, NotAssessedCode.NpcHeightUnread, open, AccessOpenFor.Owner(a))); continue; }
            // where a list picks the NPC, every body it can pick is asked about: the way is settled only where all of them settle it alike
            var unmeasured = new List<AccessPossibleBody>(); AccessVerdictBand? first = null; bool unread = false;
            foreach (var one in a.Possible?.Bodies ?? [new AccessPossibleBody(a, [0])])
            {
                if (one.Body.Walking is not { } body) { unread = true; break; }
                // each NPC's body reads only its own counts (the row lists several exact bodies, plan 13.85)
                var mine = cal.ForScope(id, new AccessScopeClaim(body, Pace: pace));
                if (cal.Entry(id).AppliesTo is { Actors.Count: > 0 } scope && !scope.Actors.Any(m => m.Matches(body))) { unmeasured.Add(one); first ??= mine; continue; }
                band = band is null ? mine : Both(band, mine);
            }
            if (unread) outside.Add((a, NotAssessedCode.NpcHeightUnread, open, new(a.Name) { Faction = a.Faction }));
            else if (unmeasured.Count > 0 && a.Possible is { } listed && !ofList.TryAdd(listed.List, unmeasured)) ofList[listed.List].AddRange(unmeasured);
            else if (unmeasured.Count > 0) outside.Add((a, NotAssessedCode.NpcHeadRoomUnmeasured, first!, a.Possible is { } p ? new(p.List, 0, p.Npcs) : new(a.Name)));
        }
        // lists known to be empty put nobody there
        if (outside.Count == 0 && owners is not null)
        {
            var needs = band is null ? owners.Band : Both(band, owners).Band;
            return new(new(new AccessBand(band?.Band.Generous, band?.Band.GenerousInclusive ?? false, needs.Strict, needs.StrictInclusive), band?.GenerousHeldOpen, band?.StrictHeldOpen ?? owners.StrictHeldOpen), null, null);
        }
        if (outside.Count == 0) return band is null ? new(open, null, NotAssessedCode.NpcNoneTiedToUse) : new(band, null, null);
        var at = outside[0];
        // only the owners are open: what stops the use's own NPCs still does
        if (band?.Band.Generous is not null && outside.All(o => ofOwners.Contains(o.Who)))
            return new(band with { Band = band.Band with { Strict = null, StrictInclusive = false } }, null, null)
            { OpenCode = at.Code, FactionGap = actors.FirstOrDefault(a => a.Members?.Gap is not null)?.Members!.Gap, OpenFor = [.. outside.Where(o => o.Code == at.Code).Select(o => o.Name).Distinct()] };
        return new(at.Band, at.Who, at.Code) { FactionGap = actors.FirstOrDefault(a => a.Members?.Gap is not null)?.Members!.Gap, OpenFor = [.. outside.Where(o => o.Code == at.Code).Select(o => o.Who.Possible is { } p && o.Name.All > 0 ? OfList(p, ofList[p.List]) : o.Name).Distinct()] };
    }

    // a list placed twice, at two scales, is one list: an NPC of it is open where either placement leaves it open
    /// <summary>How many of a list's NPCs have a body that is not spoken for, and which bodies those are.</summary>
    internal static AccessOpenFor OfList(AccessPossibleNpcs p, IReadOnlyList<AccessPossibleBody> not)
    {
        int n = not.SelectMany(b => b.Of).Distinct().Count(); var kinds = not.Select(b => b.Body.Name).Distinct(StringComparer.Ordinal).ToList();
        return new($"{n:N0} of the {p.Npcs:N0} possible NPCs that {p.List} can place ({string.Join(", ", kinds.Take(4))}{(kinds.Count > 4 ? $" and {kinds.Count - 4:N0} more" : "")})", n, p.Npcs);
    }

    /// <summary>The ends that hold for both of two NPCs' bodies: the highest strict end, the lowest generous end, and an end open
    /// for one is open for both.</summary>
    internal static AccessVerdictBand Both(AccessVerdictBand x, AccessVerdictBand y)
    {
        var (a, b) = (x.Band, y.Band);
        (float?, bool) strict = a.Strict is null || b.Strict is null ? (null, false)
            : a.Strict > b.Strict || a.Strict == b.Strict && !a.StrictInclusive ? (a.Strict, a.StrictInclusive) : (b.Strict, b.StrictInclusive);
        (float?, bool) generous = a.Generous is null || b.Generous is null ? (null, false)
            : a.Generous < b.Generous || a.Generous == b.Generous && a.GenerousInclusive ? (a.Generous, a.GenerousInclusive) : (b.Generous, b.GenerousInclusive);
        return new AccessVerdictBand(new AccessBand(generous.Item1, generous.Item2, strict.Item1, strict.Item2),
                                     x.GenerousHeldOpen ?? y.GenerousHeldOpen, x.StrictHeldOpen ?? y.StrictHeldOpen);
    }

    /// <summary>The one rule the path-line model radius may be used by (its row's scope).</summary>
    public const string StrictPathLineRule = "strict path-line test";

    /// <summary>Whether the body walks under an underside <paramref name="over"/> units above its feet: at or above its top
    /// when the row's end was walked under, above it when the end was refused.</summary>
    public bool WalksUnder(float over) => WalksUnderAtTop ? over >= Top : over > Top;

    /// <summary>Whether an object spanning <paramref name="underside"/>..<paramref name="top"/> stops this body standing at
    /// <paramref name="feet"/>.</summary>
    public bool Stops(float underside, float top, float feet) => Stops(underside, top, feet, underside);

    /// <summary>The same for an object that spans <paramref name="underside"/>..<paramref name="top"/> in the body's own space and
    /// whose joined shape round it goes down to <paramref name="lowest"/>: from there it is told whether it floats.</summary>
    public bool Stops(float underside, float top, float feet, float lowest) =>
        top > feet && !WalksUnder(underside - feet) && (!StepsUp(top - feet) || Floats(lowest - feet));
}

/// <summary>The NPCs one walk is for, as the calibration's rows ask about them: the head-room band that speaks for them (null: open),
/// and whether every one of them is the standard adult body, or one of the bodies of the head-room trials, sent by its package.
/// The other conditions of the lab's trials (a wall that is one box with no collision layer, the one chair) are never stated:
/// a room's objects are not the trials'.</summary>
public sealed record AccessNpcWalker(AccessBand? HeadRoom, bool StandardBody = false, bool MeasuredBody = false)
{
    /// <summary>The bodies the walk is for, each once, where a row of solids across the way names bodies (else none: walks no row tells
    /// apart are one walk); null where one of them was not read.</summary>
    public IReadOnlyList<AccessActorScope>? Bodies { get; init; } = [];

    /// <summary>Not a body but a point, to tell a narrow opening from a closed one: the generous pass needs no width.</summary>
    internal bool Point { get; init; }

    /// <summary>A walk asked only what else stands in the way where the head room these NPCs need was not measured: no body of it is stopped by
    /// what hangs over it. Nothing is cleared or lost by such a walk; it names what is not settled besides the head room.</summary>
    internal bool HeadRoomAside { get; init; }

    public static readonly AccessNpcWalker Unknown = new((AccessBand?)null);

    /// <summary>The conditions of the trials this walk meets, by the calibration's own names (<see cref="AccessScopeConditions"/>).</summary>
    public IReadOnlySet<string> Holds => _holds ??= new[] { (StandardBody, AccessScopeConditions.StandardBodyWalking), (MeasuredBody, AccessScopeConditions.HeadRoomBodyWalking) }
        .Where(x => x.Item1).Select(x => x.Item2).ToHashSet(StringComparer.Ordinal);
    IReadOnlySet<string>? _holds;

    public static AccessNpcWalker Of(AccessCalibration cal, IReadOnlyList<AccessUseActor>? actors, AccessHeadRoomScope head)
    {
        // the members of a faction that owns the target are not whom the walk is for, whether all of them are known or not
        actors = actors?.Where(a => a.Members is null).SelectMany(a => a.Each).ToList();
        bool All(Func<AccessActorScope, bool> is_) => actors is { Count: > 0 } && actors.All(a => a.Tie == AccessActorTie.Named && a.Walking is { } body && is_(body));
        var measured = cal.Entry(AccessBehaviours.NpcHeadRoom).AppliesTo?.Actors ?? [];
        return new(head.Code is null ? head.Band.Band : null, All(b => AccessNpcBody.Standard.Matches(b)), All(b => measured.Any(m => m.Matches(b))))
        {
            Bodies = !cal.NamesBodiesForASolid(AccessBehaviours.NpcWallOnWalkingGround) ? [] : actors is null || actors.Any(a => a.Walking is null) ? null
                : [.. actors.Select(a => a.Walking!).DistinctBy(b => b.Key).OrderBy(b => b.Key, StringComparer.Ordinal)],
        };
    }

    public bool Equals(AccessNpcWalker? o) => o is not null && Equals(HeadRoom, o.HeadRoom) && StandardBody == o.StandardBody && MeasuredBody == o.MeasuredBody && Point == o.Point && HeadRoomAside == o.HeadRoomAside
        && (Bodies is null ? o.Bodies is null : o.Bodies is not null && Bodies.Select(b => b.Key).SequenceEqual(o.Bodies.Select(b => b.Key)));
    public override int GetHashCode() => HashCode.Combine(HeadRoom, StandardBody, MeasuredBody, Point, HeadRoomAside, Bodies?.Count ?? -1);
}

/// <summary>What the head-room row says for one use (<see cref="AccessNpcBody.HeadRoomSpeaksFor"/>): the band its ends give,
/// and where they do not speak for every NPC the use is for, the first such NPC (null: none, or no NPC listed) and the code of
/// the reason.</summary>
public sealed record AccessHeadRoomScope(AccessVerdictBand Band, AccessUseActor? Outside, NotAssessedCode? Code)
{
    /// <summary>The names of every NPC of the use the row does not speak for, for the reason of <see cref="Code"/>.</summary>
    public IReadOnlyList<AccessOpenFor> OpenFor { get; init; } = [];

    /// <summary>For a use judged by height: what each body of its NPCs needs, the tallest playable adult beside them, and which of them decides.</summary>
    internal IReadOnlyList<AccessHeadRoomNeed> Needs { get; init; } = [];
    internal AccessHeadRoomNeed? Tallest { get; init; }
    /// <summary>What keeps the members of a faction that owns the target from all being known, as a clause (null: nothing, or they were not read at all).</summary>
    internal string? FactionGap { get; init; }
    public AccessHeadRoomBasis? Basis { get; init; }

    /// <summary>For a use judged by height: the reason an underside between its two ends is given. It stands beside <see cref="Code"/>, which is null where at least one end is known.</summary>
    internal NotAssessedCode? OpenCode { get; init; }
    /// <summary>The scale of the tallest body measured, and the tallest one of those the use is judged for that is taller still (null: none is): no trial says what room it needs.</summary>
    internal float TallestMeasured { get; init; }
    internal AccessHeadRoomNeed? TallerThanMeasured => (Tallest is null ? Needs : Needs.Append(Tallest)).Where(n => n.Verdict.Band.Strict is null && !AccessHeightInference.UpToEnd(n.Scale, TallestMeasured)).MaxBy(n => n.Scale);
    /// <summary>Why the setup's default heights are not known, as a clause.</summary>
    internal string? DefaultsMissing { get; init; }

    /// <summary>Whom an underside this high leaves open, by name: the use's own NPCs no height is known for, or where every one of its own walks under it, or none is tied to it, the tallest playable adult. Empty where its own NPCs are open
    /// between the two ends that are known for them, and where the use is not judged by height.</summary>
    internal IReadOnlyList<AccessOpenFor> OpenAt(float height)
    {
        if (OpenCode is null) return [];
        // open for owners alone, whatever the height
        if (FactionGap is not null || Needs.Count == 0 && OpenFor.Count > 0) return OpenFor;
        if (Needs.Where(n => n.Verdict.Band.Strict is null).Select(n => n.Name).Distinct().ToList() is { Count: > 0 } own) return own;
        return Tallest is null || Needs.Any(n => !(n.Verdict.Band.StrictInclusive ? height >= n.Verdict.Band.Strict : height > n.Verdict.Band.Strict)) ? [] : [Tallest.Name];
    }
}

/// <summary>One NPC a head-room row does not speak for, or one levelled list that can place such NPCs: then how many of its possible NPCs (<paramref name="Open"/> of <paramref name="All"/>); 0 of 0 for an NPC.</summary>
public sealed record AccessOpenFor(string Name, int Open = 0, int All = 0)
{
    /// <summary>As <see cref="AccessUseActor.Faction"/>.</summary>
    public bool Faction { get; init; }
    /// <summary>Whether it is the one NPC that owns the target, who starts elsewhere and asks for room alone.</summary>
    public bool OneOwner { get; init; }
    /// <summary>The name alone of the one NPC that owns the target, whose own body is what is open here: no walk to the target is that NPC's, so no way is said to be. Null: an NPC of the use, or a faction's member.</summary>
    public string? Holder { get; init; }
    /// <summary>The owners of the target, a faction or one NPC, as <paramref name="a"/> stands for them.</summary>
    internal static AccessOpenFor Owner(AccessUseActor a) => new(a.Name) { Faction = a.Faction, OneOwner = a.Members is not null && !a.Faction };
}

/// <summary>One object's share of a run: its lowest and highest clipped point in the body's space.</summary>
public readonly record struct AccessRunPart(int Owner, float Underside, float Top);

/// <summary>One run of joined collision in the space a body takes (plan 13.38 (1), 13.39 (1)): its underside and top, whether it
/// stops the body by the body's rule, the objects it names when it does, and each object's part.</summary>
public sealed record AccessBodyRun(float Underside, float Top, bool Stops, IReadOnlyList<int> Named, IReadOnlyList<AccessRunPart> Parts)
{
    /// <summary>The faces of the joined shape, clipped to the body's space, where they were asked for: two shapes of one object that do not touch are two runs.</summary>
    internal IReadOnlyList<AccessRunPiece> Pieces { get; init; } = [];

    /// <summary>Whether its clearance was taken from the higher end of a move and not the lower: it is walked under from the one and not from the other.</summary>
    internal bool FromHigherEnd { get; init; }
}

/// <summary>A face of a joined shape in the body's space, and the object it is of.</summary>
readonly record struct AccessRunPiece(int Owner, Vector3[] Poly);

/// <summary>The search work of one pass on one ground (plan 13.51, 13.54 (1)): reaches asked for and walked, the distinct
/// sets of start samples walked, the directed moves tested and how many of them repeat a test made in an earlier walk under the
/// same rules, and the seconds spent walking.</summary>
public sealed class AccessNpcPassWork
{
    /// <summary>The move tested as the strip crossings out of a sample, and as its gap crossings (each counted as one move).</summary>
    public const int StripMoves = -1, GapMoves = -2;

    public int Requests { get; internal set; }
    public int Reaches { get; internal set; }
    public int MovesTested { get; internal set; }
    public int MovesRepeated { get; internal set; }
    public long SamplesExpanded { get; internal set; }
    /// <summary>How often the body's space at a place or along a step was searched for solids.</summary>
    public long BodyTests { get; internal set; }
    public double Seconds { get; internal set; }
    public HashSet<string> StartSets { get; } = new(StringComparer.Ordinal);
    readonly HashSet<(string, int, int)> _tested = new();

    /// <summary>A move tested for the room table, which tests each once.</summary>
    internal void Tested() => MovesTested++;

    internal void Tested(string rules, int from, int to)
    {
        MovesTested++;
        if (!_tested.Add((rules, from, to))) MovesRepeated++;
    }
}

/// <summary>The outgoing moves of the samples of one scene under one calibration, each sample's worked out once, on demand, and
/// kept for every ground of that scene (brief S2 turn 10 item (2), plan 13.54 (1)): a reach then walks saved moves. The rejected
/// moves (the step, the links, the body, gap and narrow-strip tests) are worked out with them and leave no move. The scene fixes
/// the navmesh, the solids and each door's state (a load door is passed, never a wall in the way); the calibration fixes the
/// layer effects and the gap row. A store belongs to one scene and one calibration.</summary>
public sealed class AccessNpcMoveStore(AccessScene scene, AccessCalibration calibration)
{
    public AccessScene Scene { get; } = scene;
    public AccessCalibration Calibration { get; } = calibration;
    internal readonly Dictionary<AccessNpcMoveRules, int[]?[]> Moves = new();
    /// <summary>The room tables of this scene, one per body and rules (<see cref="AccessNpcRoomTable"/>).</summary>
    internal readonly Dictionary<AccessNpcMoveRules, AccessNpcRoomTable> Tables = new();
    /// <summary>For each sample, whether a body gets along the line to each of its neighbours, in their order (0: not asked yet, 1: it does, -1: something stops it). What stops a body on a line
    /// hangs on the body, on what the calibration answers for solids and on whether unread shapes stop it, and not on the links, strips or gaps the walk may take: every table of the
    /// same body asks here.</summary>
    internal readonly Dictionary<(AccessNpcBody Body, bool Unread, string Solids), sbyte[]?[]> Beside = new();
    internal long BesideBytes => Beside.Values.Sum(v => v.Length * 8L + v.Sum(x => x is null ? 0 : 24L + x.Length));
}

/// <summary>Everything besides the scene and the calibration that changes what a move may do, the key of the saved moves: the
/// body of the pass (the actor's movement profile: the pass, the path-line radius, the step, the floating-wall end and the
/// head-room top, from the calibration's ends and the actor's standing height), whether unread shapes stop it, the links it
/// may cross (the permissions: stored links only, or any link), and whether it crosses strips of thin walking ground and gaps.</summary>
/// <paramref name="Solids"/>: what the calibration's yes/no rows answer for this walk (a wall, each layer).
internal readonly record struct AccessNpcMoveRules(AccessNpcBody Body, bool Unread, AccessPass Links, bool Strips, bool Gaps, string Solids);

/// <summary>One sample of walking ground: its raster square, its point on the navmesh and the triangle it lies in.</summary>
public readonly record struct AccessGroundSample(int I, int J, Vector3 P, NavGraph.TriRef Tri);

/// <summary>The walking ground of one scene and the solids on it, read once; each pass's passability and reach is computed from
/// it on demand. A reached place keeps which starts reached it (plan 13.3).</summary>
public sealed partial class AccessNpcGround
{
    /// <summary>The walkable raster of plan 2.5.1 (RouteConnectivity's 16 u).</summary>
    public const float Step = 16f;

    public AccessScene Scene { get; }
    public IReadOnlyList<AccessGroundSample> Samples => _samples;
    /// <summary>How many times every sample's footing was tested for a pass (one table per pass and unread rule).</summary>
    internal int PassableBuilt { get; private set; }
    readonly List<AccessGroundSample> _samples;
    readonly Dictionary<(int, int), List<int>> _at;
    readonly float _minX, _minY, _maxX, _maxY;
    readonly Dictionary<NavGraph.TriRef, NavGraph.Node> _stored, _all;
    readonly Dictionary<int, (Vector3 Min, Vector3 Max, string[] Layers)> _owners;
    readonly AccessCalibration _cal;
    readonly Dictionary<AccessPass, AccessNpcBody> _body = new();
    readonly Dictionary<(AccessPass, bool), Footing> _passable = new();
    readonly HashSet<int> _portals;
    readonly AccessNpcMoveStore _moves;

    /// <summary>Whether reaches walk the saved moves (true) or test every move again in each walk (false: the reference the
    /// saved moves are proved equal to).</summary>
    public bool SavedMoves { get; init; } = true;

    /// <summary>Whether uses are answered from the room table (true): each start's samples found once, reaches looked up by
    /// piece, samples found through the raster and never by going over all of them. False: the path the table is proved equal
    /// to, which walks from every start and goes over the room's samples for each question.</summary>
    public bool Table { get; init; } = true;
    bool Tabled => Table && SavedMoves;

    /// <summary>How often a question went over every sample of the room.</summary>
    internal int SampleScans { get; private set; }
    IEnumerable<int> SamplesBeside(int owner, AccessPass pass)
    {
        if (!Tabled) return EverySample();
        if (Bounds(owner) is not { } box) return [];
        float r = Body(pass).Radius + 1;
        int i0 = (int)MathF.Floor((box.Min.X - r - _minX) / Step) - 1, i1 = (int)MathF.Floor((box.Max.X + r - _minX) / Step) + 1;
        int j0 = (int)MathF.Floor((box.Min.Y - r - _minY) / Step) - 1, j1 = (int)MathF.Floor((box.Max.Y + r - _minY) / Step) + 1;
        return (long)(i1 - i0 + 1) * (j1 - j0 + 1) > _at.Count ? _at.Where(a => a.Key.Item1 >= i0 && a.Key.Item1 <= i1 && a.Key.Item2 >= j0 && a.Key.Item2 <= j1).SelectMany(a => a.Value)
            : Enumerable.Range(i0, i1 - i0 + 1).SelectMany(i => Enumerable.Range(j0, j1 - j0 + 1).SelectMany(j => _at.TryGetValue((i, j), out var l) ? l : []));
    }
    IEnumerable<int> EverySample() { SampleScans++; return Enumerable.Range(0, _samples.Count); }

    /// <summary>The head-room row's band for the NPCs this ground's bodies are for (null: open, it speaks for none of them).</summary>
    public AccessBand? HeadRoomBand => Walker.HeadRoom;
    /// <summary>This room walked by a point instead of the generous body.</summary>
    public AccessNpcGround Slim => _slim ??= _bare is not null ? _bare.Slim : Body(AccessPass.Generous).Radius == 0 ? this : new AccessNpcGround(this, Walker with { Point = true });
    AccessNpcGround? _slim;

    /// <summary>The NPCs this ground's bodies are for.</summary>
    public AccessNpcWalker Walker { get; }

    public AccessNpcGround(AccessScene scene, AccessCalibration cal, AccessBand? headRoom = null, AccessNpcMoveStore? moves = null)
        : this(scene, cal, new AccessNpcWalker(headRoom), moves) { }

    public AccessNpcGround(AccessScene scene, AccessCalibration cal, AccessNpcWalker walker, AccessNpcMoveStore? moves = null)
    {
        if (moves is not null && (!ReferenceEquals(moves.Scene, scene) || !ReferenceEquals(moves.Calibration, cal)))
            throw new ArgumentException("The saved NPC moves belong to another room or calibration; this is a fault in SkyWright, please report it.", nameof(moves));
        Scene = scene; _cal = cal; Walker = walker;
        _moves = moves ?? new AccessNpcMoveStore(scene, cal);
        _samples = new(); _at = new(); _owners = new();
        var navs = scene.Navmeshes.Where(n => !n.Geometry.Deleted).ToDictionary(n => n.Geometry.FormKey, n => n.Geometry);
        _stored = NavGraph.Build(navs, NavGraph.LinkPolicy.Default).Nodes;
        _all = NavGraph.Build(navs, NavGraph.LinkPolicy.AllLinks).Nodes;
        _minX = _stored.Count == 0 ? 0 : _stored.Values.Min(n => MathF.Min(n.A.X, MathF.Min(n.B.X, n.C.X)));
        _minY = _stored.Count == 0 ? 0 : _stored.Values.Min(n => MathF.Min(n.A.Y, MathF.Min(n.B.Y, n.C.Y)));
        _maxX = _stored.Count == 0 ? 0 : _stored.Values.Max(n => MathF.Max(n.A.X, MathF.Max(n.B.X, n.C.X)));
        _maxY = _stored.Count == 0 ? 0 : _stored.Values.Max(n => MathF.Max(n.A.Y, MathF.Max(n.B.Y, n.C.Y)));
        foreach (var (tri, n) in _stored.OrderBy(x => x.Key.Mesh.ToString(), StringComparer.Ordinal).ThenBy(x => x.Key.Index))
        {
            float lx = MathF.Min(n.A.X, MathF.Min(n.B.X, n.C.X)), hx = MathF.Max(n.A.X, MathF.Max(n.B.X, n.C.X));
            float ly = MathF.Min(n.A.Y, MathF.Min(n.B.Y, n.C.Y)), hy = MathF.Max(n.A.Y, MathF.Max(n.B.Y, n.C.Y));
            for (int i = (int)MathF.Floor((lx - _minX) / Step); _minX + (i + 0.5f) * Step <= hx; i++)
                for (int j = (int)MathF.Floor((ly - _minY) / Step); _minY + (j + 0.5f) * Step <= hy; j++)
                {
                    float x = _minX + (i + 0.5f) * Step, y = _minY + (j + 0.5f) * Step;
                    if (!Inside(n, x, y)) continue;
                    float z = RouteConnectivity.HeightAt(V(n.A), V(n.B), V(n.C), x, y) ?? n.Centroid.Z;
                    var list = _at.TryGetValue((i, j), out var l) ? l : _at[(i, j)] = new();
                    // a point on the edge two triangles of one navmesh record share is one sample. Where two records hold the same place each keeps a
                    // sample of its own, so that a walk goes on only by the links of the record it is on, whichever is read first (plan 13.232)
                    if (list.Any(k => _samples[k].Tri.Mesh == tri.Mesh && MathF.Abs(_samples[k].P.Z - z) < 0.5f)) continue;
                    list.Add(_samples.Count);
                    _samples.Add(new AccessGroundSample(i, j, new Vector3(x, y, z), tri));
                }
        }
        ReadOwners();
        // a load door is where an NPC goes through, not a wall in its way
        _portals = scene.LoadDoors.Select(d => d.Ref).ToHashSet();
        _plan = new AccessPlanTriangles(_stored.Values.Select(n => (n.A, n.B, n.C)));
    }

    /// <summary>The same walking ground for other NPCs: the samples, the navmesh, the thin strips and the
    /// solids' owners are the room's and are shared; only what depends on the body is worked out again.</summary>
    public AccessNpcGround(AccessNpcGround room, AccessNpcWalker walker)
    {
        Scene = room.Scene; _cal = room._cal; Walker = walker; _moves = room._moves;
        _samples = room._samples; _at = room._at; _owners = room._owners; _stored = room._stored; _all = room._all;
        (_minX, _minY, _maxX, _maxY) = (room._minX, room._minY, room._maxX, room._maxY);
        _portals = room._portals; _plan = room._plan;
        room.Strips();
        (_adj, _comp, _comps, _byTri) = (room._adj, room._comp, room._comps, room._byTri);
        SavedMoves = room.SavedMoves; Table = room.Table;
    }

    /// <summary>The same walking ground with some solids standing otherwise (a door in another position): the samples, the navmesh and the thin strips are the room's. Whether a body may stand on a sample, gets
    /// along the line to a neighbour, and which solids cross that line, is asked of <paramref name="room"/> too, but for the samples near a solid that is not the same in both: those are tested here.</summary>
    public AccessNpcGround(AccessNpcGround room, AccessScene scene, AccessNpcMoveStore moves)
    {
        if (!ReferenceEquals(moves.Scene, scene) || !ReferenceEquals(moves.Calibration, room._cal))
            throw new ArgumentException("The saved NPC moves belong to another room or calibration; this is a fault in SkyWright, please report it.", nameof(moves));
        if (!ReferenceEquals(scene.Navmeshes, room.Scene.Navmeshes) || scene.Refs.Count != room.Scene.Refs.Count)
            throw new ArgumentException("The walking ground of one room was asked for another; this is a fault in SkyWright, please report it.", nameof(scene));
        Scene = scene; _cal = room._cal; Walker = room.Walker; _moves = moves; _owners = new();
        _samples = room._samples; _at = room._at; _stored = room._stored; _all = room._all;
        (_minX, _minY, _maxX, _maxY) = (room._minX, room._minY, room._maxX, room._maxY);
        _portals = room._portals; _plan = room._plan;
        room.Strips();
        (_adj, _comp, _comps, _byTri) = (room._adj, room._comp, room._comps, room._byTri);
        ReadOwners();
        _asStored = room;
    }

    void ReadOwners()
    {
        foreach (var t in ContactFaces)
        {
            var lo = Vector3.Min(t.A, Vector3.Min(t.B, t.C)); var hi = Vector3.Max(t.A, Vector3.Max(t.B, t.C));
            _owners[t.Owner] = _owners.TryGetValue(t.Owner, out var o)
                ? (Vector3.Min(o.Min, lo), Vector3.Max(o.Max, hi), o.Layers.Contains(t.Layer) ? o.Layers : [.. o.Layers, t.Layer])
                : (lo, hi, [t.Layer]);
        }
    }

    // ---- the room as another ground has it ----
    readonly AccessNpcGround? _asStored;
    List<(Vector2 Min, Vector2 Max)>? _solidsMoved, _solidsOtherwise;
    sbyte[]? _alikeSolids, _alikeAnswers;

    /// <summary>How far beyond a solid that is not the same a sample is tested again: the step to a neighbour and the widest body, and a unit.</summary>
    static float RoundMoved(float widest) => Step + widest + 1;

    /// <summary>Where the solids stand that are not triangle for triangle the same in both grounds: as they are here and as they are there.</summary>
    List<(Vector2 Min, Vector2 Max)> SolidsMoved()
    {
        var here = ContactFaces.ToLookup(t => t.Owner); var there = _asStored!.ContactFaces.ToLookup(t => t.Owner);
        bool Changed(int o) => !here[o].SequenceEqual(there[o])
            || (Scene.OpenNpcLayers is not null || _asStored.Scene.OpenNpcLayers is not null)
            && here[o].Any(t => Scene.ContactOpen(o, t.Layer) != _asStored.Scene.ContactOpen(o, t.Layer));
        return Around(_owners.Keys.Union(_asStored._owners.Keys).Where(Changed));
    }

    List<(Vector2 Min, Vector2 Max)> Around(IEnumerable<int> owners)
    {
        float r = RoundMoved(Round);
        return [.. owners.SelectMany(o => new[] { Bounds(o), _asStored!.Bounds(o) }).OfType<(Vector3 Min, Vector3 Max)>().Select(b => (new Vector2(b.Min.X - r, b.Min.Y - r), new Vector2(b.Max.X + r, b.Max.Y + r)))];
    }

    bool Clear(int k, List<(Vector2 Min, Vector2 Max)> of, ref sbyte[]? known)
    {
        known ??= new sbyte[_samples.Count];
        if (known[k] != 0) return known[k] > 0;
        var p = _samples[k].P;
        bool far = !of.Any(b => p.X >= b.Min.X && p.X <= b.Max.X && p.Y >= b.Min.Y && p.Y <= b.Max.Y);
        known[k] = far ? (sbyte)1 : (sbyte)-1;
        return far;
    }

    /// <summary>Whether the solids round a sample are the same in the ground this one was made from.</summary>
    bool SameSolids(int k) => _asStored is not null && Clear(k, _solidsMoved ??= SolidsMoved(), ref _alikeSolids);

    /// <summary>The same, and each of those solids stops an NPC in one where it does in the other, so that a body's test there gives one answer in both.</summary>
    bool SameAnswers(int k)
    {
        if (_asStored is not { } room || !SameSolids(k)) return false;
        return Clear(k, SolidsOtherwise(room), ref _alikeAnswers);
    }

    List<(Vector2 Min, Vector2 Max)> SolidsOtherwise(AccessNpcGround room)
    {
        if (_solidsOtherwise is null)
        {
            bool all = AnyWall != room.AnyWall || WallsStop != room.WallsStop || Body(AccessPass.Strict) != room.Body(AccessPass.Strict) || Body(AccessPass.Generous) != room.Body(AccessPass.Generous)
                || !Scene.Unread.Select(u => u.Ref).SequenceEqual(room.Scene.Unread.Select(u => u.Ref));
            _solidsOtherwise = all ? [(new Vector2(float.MinValue), new Vector2(float.MaxValue))] : AnyWall ? [] : Around(_owners.Keys.Intersect(room._owners.Keys).Where(o => WallFor(o) != room.WallFor(o)));
        }
        return _solidsOtherwise;
    }

    /// <summary>Whether a body no wider than the widest meets the same at a place in both grounds.</summary>
    bool SamePlace(Vector3 p)
    {
        if (_asStored is not { } room || _solidsOtherwise is null) return false;
        return !_solidsMoved!.Concat(_solidsOtherwise).Any(b => p.X >= b.Min.X && p.X <= b.Max.X && p.Y >= b.Min.Y && p.Y <= b.Max.Y);
    }

    /// <summary>Whether what lies along a straight line of the raster is the same in both grounds.</summary>
    bool SameLine(Vector3 a, Vector3 b)
    {
        if (_asStored is not { } room) return false;
        _solidsMoved ??= SolidsMoved();
        return !_solidsMoved.Concat(SolidsOtherwise(room)).Any(x => MathF.Min(a.X, b.X) <= x.Max.X && MathF.Max(a.X, b.X) >= x.Min.X && MathF.Min(a.Y, b.Y) <= x.Max.Y && MathF.Max(a.Y, b.Y) >= x.Min.Y);
    }

    /// <summary>Whether every move out of a node of the room table is the same in both grounds: the steps to the neighbours; the crossings of a break in the navmesh, which go straight on along the raster however far;
    /// and the thin strips it borders, with all a body steps out to from them.</summary>
    bool SameMoves(int node)
    {
        if (_asStored is not { } room) return false;
        if (node >= _samples.Count) return SameStrip(node - _samples.Count, room);
        if (!SameAnswers(node)) return false;
        var p = _samples[node].P;
        foreach (var b in _solidsMoved!) if (OnRay(b)) return false;
        foreach (var b in _solidsOtherwise!) if (OnRay(b)) return false;
        foreach (int id in StripsAt(node)) if (!SameStrip(id, room)) return false;
        return true;
        bool OnRay((Vector2 Min, Vector2 Max) b) => p.X >= b.Min.X && p.X <= b.Max.X || p.Y >= b.Min.Y && p.Y <= b.Max.Y;
    }

    bool SameStrip(int id, AccessNpcGround room)
    {
        if (_sameStrips.TryGetValue(id, out bool known)) return known;
        _solidsMoved ??= SolidsMoved(); var otherwise = SolidsOtherwise(room);
        var (tris, edges) = _comps![id];
        Vector2 lo = new(float.MaxValue), hi = new(float.MinValue);
        foreach (var t in tris.Concat(edges.Select(e => e.Item2)))
            foreach (var v in new[] { _stored[t].A, _stored[t].B, _stored[t].C }) { lo = Vector2.Min(lo, new(v.X, v.Y)); hi = Vector2.Max(hi, new(v.X, v.Y)); }
        return _sameStrips[id] = !_solidsMoved.Concat(otherwise).Any(b => lo.X <= b.Max.X && hi.X >= b.Min.X && lo.Y <= b.Max.Y && hi.Y >= b.Min.Y);
    }
    readonly Dictionary<int, bool> _sameStrips = new();

    /// <summary>The moves out of a node by this ground's own table, for a ground made from it.</summary>
    int[] MovesFrom(int node, AccessNpcMoveRules rules)
    {
        rules = rules with { Solids = Solids };
        Strips();
        var table = _moves.Tables.TryGetValue(rules, out var t) ? t : _moves.Tables[rules] = new AccessNpcRoomTable(_samples.Count, _comps!.Count);
        return table.MovesFrom(node, n => OutOf(n, rules, Passable(rules.Body.Pass, rules.Unread)));
    }

    /// <summary>The same room, for the same NPCs, with unsettled boxes standing in it (<paramref name="scene"/>: <see cref="AccessScene.WithBoxesStanding"/> of <paramref name="room"/>'s). A box changes only what the strict
    /// body meets beside it: every question asked away from the boxes, and every question of the generous body, is answered by the room without them, where it is worked out once.</summary>
    internal static AccessNpcGround WithBoxes(AccessNpcGround room, AccessScene scene, AccessNpcMoveStore moves) => new(scene, room, moves);

    AccessNpcGround(AccessScene scene, AccessNpcGround room, AccessNpcMoveStore moves) : this(room, room.Walker)
    {
        if (!ReferenceEquals(moves.Scene, scene)) throw new ArgumentException("The saved NPC moves belong to another room; this is a fault in SkyWright, please report it.", nameof(moves));
        Scene = scene; _moves = moves; _bare = room; _lines = room._lines; _owners = new(room._owners);
        foreach (var t in scene.Collision.Triangles.Skip(room.Scene.Collision.Count))
        {
            var lo = Vector3.Min(t.A, Vector3.Min(t.B, t.C)); var hi = Vector3.Max(t.A, Vector3.Max(t.B, t.C));
            _owners[t.Owner] = _owners.TryGetValue(t.Owner, out var o) ? (Vector3.Min(o.Min, lo), Vector3.Max(o.Max, hi), o.Layers.Contains(t.Layer) ? o.Layers : [.. o.Layers, t.Layer]) : (lo, hi, [t.Layer]);
        }
    }
    readonly AccessNpcGround? _bare;
    (Vector2 Min, Vector2 Max)[]? _boxPlans;

    /// <summary>The room without the boxes where it answers for this one: all of the generous body's questions, and the strict body's where no box lies, in plan, within its reach of the line from
    /// <paramref name="a"/> to <paramref name="b"/>. Null: it is worked out here.</summary>
    AccessNpcGround? Bare(AccessPass pass, Vector3 a, Vector3 b, float radius = 0)
    {
        if (_bare is null || pass == AccessPass.Generous) return _bare;
        float by = MathF.Max(radius, Round) + 4; var lo = Vector3.Min(a, b); var hi = Vector3.Max(a, b);
        return BoxNear(lo, hi, by) ? null : _bare;
    }
    /// <summary>Whether an unsettled box stands, in plan, within a distance of a stretch.</summary>
    bool BoxNear(Vector3 a, Vector3 b, float by)
    {
        if (Scene.BoxesStanding.Count == 0) return false;
        _boxPlans ??= [.. Scene.BoxesStanding.Select(o => _owners[o]).Select(o => (new Vector2(o.Min.X, o.Min.Y), new Vector2(o.Max.X, o.Max.Y)))];
        var lo = Vector3.Min(a, b); var hi = Vector3.Max(a, b);
        foreach (var x in _boxPlans) if (x.Min.X <= hi.X + by && x.Max.X >= lo.X - by && x.Min.Y <= hi.Y + by && x.Max.Y >= lo.Y - by) return true;
        return false;
    }

    static Vec3 V(Vector3 v) => new(v.X, v.Y, v.Z);

    static bool Inside(NavGraph.Node n, float x, float y) => InPlan(n.A, n.B, n.C, x, y);

    /// <summary>Whether a point lies in a triangle in plan, its edges included.</summary>
    internal static bool InPlan(Vector3 a3, Vector3 b3, Vector3 c3, float x, float y)
    {
        static float Cross(Vector3 a, Vector3 b, float x, float y) => (b.X - a.X) * (y - a.Y) - (b.Y - a.Y) * (x - a.X);
        float d1 = Cross(a3, b3, x, y), d2 = Cross(b3, c3, x, y), d3 = Cross(c3, a3, x, y);
        const float e = 1e-3f;
        bool neg = d1 < -e || d2 < -e || d3 < -e, pos = d1 > e || d2 > e || d3 > e;
        return !(neg && pos);
    }

    /// <summary>Whether the calibration settles for some solid of this room that it stops these NPCs
    /// (npc.wall-on-walking-ground, asked of each solid: <see cref="WallFor"/>). A solid it is open for stands aside in the generous
    /// pass (plan 2.4: unknowns resolve for access) and stays in the strict one.</summary>
    public bool WallsStop => _wallsStop ??= AnyWall || _owners.Keys.Any(o => WallFor(o) == AccessWalkAnswer.Blocked);
    bool? _wallsStop;

    /// <summary>Whether the row answers for every solid alike, whatever it is (a file whose row states no layout).</summary>
    bool AnyWall => _anyWall ??= _cal.WalkFor(AccessBehaviours.NpcWallOnWalkingGround, new AccessScopeClaim(Holds: Walker.Holds)).Walk == AccessWalkAnswer.Blocked;
    bool? _anyWall;
    readonly Dictionary<int, AccessWalkAnswer> _wallFor = new();

    /// <summary>What the calibration says of one solid across these NPCs' way: asked with the solid's own collision layer and depth,
    /// whether it is one box as the trials' boxes were, and whether it stands across the whole of the only way.</summary>
    public AccessWalkAnswer WallFor(int owner)
    {
        const string row = AccessBehaviours.NpcWallOnWalkingGround;
        if (Scene.OpenNpcLayers is not null && _owners.TryGetValue(owner, out var parts)
            && parts.Layers.All(l => Scene.ContactOpen(owner, l))) return AccessWalkAnswer.Open;
        if (AnyWall) return AccessWalkAnswer.Blocked;
        if (_wallFor.TryGetValue(owner, out var known)) return known;
        if (_portals.Contains(owner) || !_owners.TryGetValue(owner, out var o) || o.Layers.Length != 1 || Walker.Bodies is not { } bodies
            || !_cal.MayAnswerForASolid(row, Walker.Holds, bodies)) return _wallFor[owner] = AccessWalkAnswer.Open;
        AccessWalkAnswer Ask(float depth)
        {
            var holds = new HashSet<string>(Walker.Holds, StringComparer.Ordinal) { AccessScopeConditions.SolidClosesTheWay };
            if (TrialBox(owner, depth) is { } box) holds.Add(box);
            var said = (bodies.Count == 0 ? [null] : bodies.Select(b => (AccessActorScope?)b))
                .Select(b => _cal.WalkFor(row, new AccessScopeClaim(b, o.Layers[0], holds) { SolidDepth = depth }).Walk).Distinct().ToList();
            return said.Count == 1 ? said[0] : AccessWalkAnswer.Open;
        }
        // the geometry of the way is looked at only where an answer hangs on it
        var foot = FootprintOf(owner);
        if (foot is not { } f || Ask(f.Across) == AccessWalkAnswer.Open && Ask(f.Along) == AccessWalkAnswer.Open) return _wallFor[owner] = AccessWalkAnswer.Open;
        return _wallFor[owner] = DepthAcrossWay(owner) is { } depth ? Ask(depth) : AccessWalkAnswer.Open;
    }

    /// <summary>The layout of the wall trials a solid of this depth is, where it is one box standing on the floor as theirs were: with
    /// no collision layer or on the static one, as high as an NPC walks or, for the two low ones, exactly theirs.</summary>
    string? TrialBox(int owner, float depth)
    {
        var (min, max, layers) = _owners[owner];
        if (!IsBox(owner)) return null;
        bool bare = layers[0] == "box marker", tall = max.Z - min.Z >= 2 * AccessNpcBody.StandingUnit;
        bool Is(float a, float b) => MathF.Abs(a - b) <= 0.5f;
        return tall && bare && Is(depth, 32) ? AccessScopeConditions.FullWidthBoxNoLayer : tall && bare && Is(depth, 256) ? AccessScopeConditions.FullWidthBoxNoLayer256Deep
            : tall && layers[0] == "SKYL_STATIC" && Is(depth, 32) ? AccessScopeConditions.FullWidthBoxStaticLayer
            : bare && Is(depth, 128) && Is(max.Z - min.Z, 48) ? AccessScopeConditions.LowBox48High128Deep : bare && Is(depth, 100) && Is(max.Z - min.Z, 20) ? AccessScopeConditions.LowBox20High100Deep : null;
    }

    bool IsBox(int owner)
    {
        var tris = TrianglesOf(owner);
        if (tris.Count != 12 || FootprintOf(owner) is not { } f) return false;
        var (min, max, _) = _owners[owner];
        return tris.SelectMany(t => new[] { t.A, t.B, t.C }).All(v => (MathF.Abs(v.Z - min.Z) < 0.1f || MathF.Abs(v.Z - max.Z) < 0.1f) && f.Corner(new(v.X, v.Y)));
    }

    /// <summary>A solid's footprint: the smallest rectangle round it in plan, over the directions of its own edges.</summary>
    internal readonly record struct Footprint(Vector2 Middle, Vector2 LongWay, float Along, float Across)
    {
        Vector2 In(Vector2 p) => new(Vector2.Dot(p - Middle, LongWay), Vector2.Dot(p - Middle, new(-LongWay.Y, LongWay.X)));
        public bool Holds(Vector2 p) { var q = In(p); return MathF.Abs(q.X) <= Along / 2 && MathF.Abs(q.Y) <= Across / 2; }
        public bool Corner(Vector2 p) { var q = In(p); return MathF.Abs(MathF.Abs(q.X) - Along / 2) < 0.1f && MathF.Abs(MathF.Abs(q.Y) - Across / 2) < 0.1f; }
    }
    readonly Dictionary<int, Footprint?> _footprints = new();

    internal Footprint? FootprintOf(int owner)
    {
        if (_footprints.TryGetValue(owner, out var known)) return known;
        var pts = Hull(TrianglesOf(owner).SelectMany(t => new[] { t.A, t.B, t.C }).Select(v => new Vector2(v.X, v.Y)));
        Footprint? best = null; float area = float.MaxValue;
        for (int i = 0; i < pts.Count; i++)
        {
            var d = pts[(i + 1) % pts.Count] - pts[i]; if (d.LengthSquared() < 1e-6f) continue;
            var u = Vector2.Normalize(d); var v = new Vector2(-u.Y, u.X);
            float lo = pts.Min(p => Vector2.Dot(p, u)), hi = pts.Max(p => Vector2.Dot(p, u)), lo2 = pts.Min(p => Vector2.Dot(p, v)), hi2 = pts.Max(p => Vector2.Dot(p, v));
            if ((hi - lo) * (hi2 - lo2) >= area - 1e-3f) continue;
            area = (hi - lo) * (hi2 - lo2);
            var mid = u * (lo + hi) / 2 + v * (lo2 + hi2) / 2;
            best = hi - lo >= hi2 - lo2 ? new(mid, u, hi - lo, hi2 - lo2) : new(mid, v, hi2 - lo2, hi - lo);
        }
        return _footprints[owner] = best;
    }

    /// <summary>The corners of the smallest convex outline round some points, in order.</summary>
    static List<Vector2> Hull(IEnumerable<Vector2> points)
    {
        var p = points.Distinct().OrderBy(v => v.X).ThenBy(v => v.Y).ToList();
        if (p.Count < 3) return p;
        List<Vector2> Half(IEnumerable<Vector2> of)
        {
            var h = new List<Vector2>();
            foreach (var c in of)
            {
                while (h.Count > 1 && (h[^1].X - h[^2].X) * (c.Y - h[^2].Y) - (h[^1].Y - h[^2].Y) * (c.X - h[^2].X) <= 0) h.RemoveAt(h.Count - 1);
                h.Add(c);
            }
            h.RemoveAt(h.Count - 1);
            return h;
        }
        return [.. Half(p), .. Half(Enumerable.Reverse(p))];
    }

    /// <summary>Whether a solid's own collision crosses the step between two samples, from just over the floor to an NPC's height.</summary>
    bool Crosses(int owner, int from, int to) => Array.IndexOf(Crossing(from, to), owner) >= 0;

    int[] Crossing(int from, int to)
    {
        var (a, b) = (_samples[from].P, _samples[to].P);
        float feet = MathF.Max(a.Z, b.Z);
        StepsRead++;
        return [.. Scene.Collision.Sheet(new(a.X, a.Y), new(b.X, b.Y), 1e-3f, feet + 1, feet + AccessNpcBody.StandingUnit).Where(h => !Scene.ExcludesNpc(Scene.Collision.Triangles[h.Triangle])).Select(h => h.Owner).Distinct()];
    }

    /// <summary>The steps out of a sample the links and the step allow, each with every solid that crosses it: read from the collision once,
    /// whichever solid is asked about.</summary>
    (int To, int[] Crossed)[] StepsFrom(int k) => (_stepsFrom ??= new (int, int[])[]?[_samples.Count])[k] ??= SameSolids(k) ? _asStored!.StepsFrom(k) :
        [.. Neighbours(k).Where(n => Body(AccessPass.Generous).StepsUp(MathF.Abs(_samples[n].P.Z - _samples[k].P.Z)) && MayStep(k, n, AccessPass.Generous)).Select(n => (n, Crossing(k, n)))];
    (int To, int[] Crossed)[]?[]? _stepsFrom;

    /// <summary>How many steps were read from the collision to tell which solids cross them.</summary>
    internal int StepsRead { get; private set; }

    IEnumerable<int> StepsPast(int k, int owner, bool standing = false)
    {
        foreach (var (to, crossed) in StepsFrom(k)) if (Array.IndexOf(crossed, owner) < 0 || standing && !Stands(owner, k, to)) yield return to;
    }

    /// <summary>Whether a solid has a part in the body's width on a step that comes down to where the generous body steps up, that height itself with it, or lower: read of this
    /// solid alone, from the feet there, what the strict body steps up on left out. How high a body steps is measured to the top of what it climbs and says nothing of what it walks under:
    /// it only chooses between the words for a thing that stands in the way and for one that hangs over it, the same for every body, and stops no one.</summary>
    bool Stands(int owner, int from, int to) => LowPart(owner, from, to) <= Body(AccessPass.Generous).StepUp;

    /// <summary>How far over the feet the lowest part of a solid is in the body's width on a step, what the strict body steps up on left out; null where it has none.</summary>
    float? LowPart(int owner, int from, int to)
    {
        float? low = null;
        var (p, q) = (_samples[from].P, _samples[to].P); Vector2 a = new(p.X, p.Y), b = new(q.X, q.Y);
        float feet = MathF.Max(p.Z, q.Z), wide = MathF.Max(Body(AccessPass.Strict).Radius, 1e-3f);
        var along = Vector2.DistanceSquared(a, b) < 1e-8f ? Vector2.UnitX : Vector2.Normalize(b - a);
        var off = new Vector2(-along.Y, along.X) * wide; if (a == b) { a -= along * wide; b += along * wide; }
        foreach (var h in Scene.Collision.Sheet(a, b, wide, feet + 1, feet + AccessNpcBody.StandingUnit))
        {
            var t = Scene.Collision.Triangles[h.Triangle];
            if (t.Owner == owner && !Scene.ExcludesNpc(t) && ClipToPlan([t.A, t.B, t.C], [a - off, b - off, b + off, a + off]) is { Length: > 0 } part
                && !Body(AccessPass.Strict).StepsUp(part.Max(v => v.Z) - feet) && part.Min(v => v.Z) - feet is var over && !(low <= over)) low = over;
        }
        return low;
    }

    /// <summary>For a solid across every way from <paramref name="inside"/> to <paramref name="to"/> (<see cref="CutsOff"/>): how high its lowest part hangs over the steps on those ways that it crosses and does not
    /// stand in. A step on such a way starts where this solid alone lets a walk from inside come to, and from its far end the way goes on without coming back there: an opening of the same solid into a dead end is on none. Null where it hangs over none.</summary>
    public float? HangsOver(int owner, IReadOnlySet<int> inside, IReadOnlyCollection<int> to)
    {
        var before = PastSolid(owner, inside, false);
        var goal = to.ToHashSet(); var leads = new Dictionary<int, bool>(); float? low = null;
        for (int k = 0; k < before.Length; k++)
            if (before[k] && Named())
                foreach (var (n, crossed) in StepsFrom(k))
                    if (!before[n] && Array.IndexOf(crossed, owner) >= 0 && LowPart(owner, k, n) is { } over && over > Body(AccessPass.Generous).StepUp && !(low <= over) && GoesOn(n)) low = over;
        return low;

        bool GoesOn(int n)
        {
            if (leads.TryGetValue(n, out var known)) return known;
            var seen = new HashSet<int> { n }; var q = new Queue<int>(seen); bool on = false;
            while (!on && Named() && q.TryDequeue(out var at))
                if (goal.Contains(at)) on = true;
                else foreach (var next in StepsPast(at, owner, true)) if (!before[next] && seen.Add(next)) q.Enqueue(next);
            return leads[n] = on;
        }
        bool Named() => InterruptNaming?.Invoke() == true ? throw new NpcBudgetStop() : true;
    }

    /// <summary>For each step the strict walk is stopped at on a way from <paramref name="inside"/> to <paramref name="goal"/>, in order, the solids that stop it, asked
    /// of the walk's own test (<see cref="StoppersOn"/>), those that cross the middle of the step first. The way is one over the navmesh's links and steps with the fewest
    /// places and steps the strict body is stopped at; of equal ones the one with the fewest steps. It is a way this check took, not a proof that these
    /// solids are all, or the fewest, that would have to go. What crosses it without stopping the walk (a low step, a layer NPCs pass) is not in it, nor what
    /// only stands beside it. A step where a solid stops the generous body too is no way. Empty where no way leads there. A way past what plugins other than the room's own put there is
    /// looked for first, with the room's own solids standing: where a mod's object fills the one opening of a wall, the shortest way else goes straight through the wall. Only where there is
    /// none may the room's own solids be in the way too.</summary>
    public IReadOnlyList<IReadOnlyList<int>> StoppersTowards(IReadOnlySet<int> inside, IReadOnlyCollection<int> goal, int? except)
    {
        var asked = new Dictionary<(int From, int To, AccessPass Pass), int[]>();   // a step's solids are the same for both searches
        return StoppersTowards(inside, goal, except, asked, ownStand: true) is { Count: > 0 } past ? past : StoppersTowards(inside, goal, except, asked, ownStand: false);
    }

    /// <summary>Whether the record of a reference that is in force is the one of the plugin that made the room. Whether another plugin whose record is in force moved the object is not read.</summary>
    public bool RoomsOwn(int w) => Scene.Refs[w].Key.ModKey == Scene.Cell.ModKey && Scene.Refs[w].Plugin.Equals(Scene.Cell.ModKey.FileName.String, StringComparison.OrdinalIgnoreCase);

    /// <summary>Told of every step a search for the solids on a way asks the walk's own test about, for a test that counts them.</summary>
    internal Action<int, int, AccessPass>? StepAsked { get; set; }

    IReadOnlyList<IReadOnlyList<int>> StoppersTowards(IReadOnlySet<int> inside, IReadOnlyCollection<int> goal, int? except, Dictionary<(int From, int To, AccessPass Pass), int[]> asked, bool ownStand)
    {
        WaysWalked++;
        var fits = Passable(AccessPass.Strict, unread: false);
        int[] Stops(int a, int b, AccessPass pass)
        {
            if (asked.TryGetValue((a, b, pass), out var known)) return known;
            StepAsked?.Invoke(a, b, pass);
            return asked[(a, b, pass)] = [.. StoppersOn(_samples[a].P, _samples[b].P, pass, except, unread: false)];
        }
        var from = new Dictionary<int, int>(); var ends = goal.ToHashSet();
        var next = new PriorityQueue<(int At, int From), (int Stopped, int Steps, int Sample)>();
        foreach (var k in inside) next.Enqueue((k, -1), (0, 0, k));
        while (next.TryDequeue(out var here, out var cost))
        {
            if (!from.TryAdd(here.At, here.From)) continue;
            if (InterruptNaming?.Invoke() == true) throw new NpcBudgetStop();
            if (ends.Contains(here.At))
            {
                var way = new List<int>();
                for (int k = here.At; k >= 0; k = from[k]) way.Add(k);
                way.Reverse();
                var stops = new List<IReadOnlyList<int>>();
                for (int i = 1; i < way.Count; i++)
                    if (Stops(way[i - 1], way[i], AccessPass.Strict).ToList() is { Count: > 0 } met)
                    {
                        var across = Crossing(way[i - 1], way[i]);
                        stops.Add([.. met.OrderBy(o => across.Contains(o) ? 0 : 1)]);
                    }
                return stops;
            }
            foreach (var (n, crossed) in StepsFrom(here.At))
            {
                if (from.ContainsKey(n) || crossed.Length > 0 && Stops(here.At, n, AccessPass.Generous).Any()) continue;
                bool stopped = !fits[n] || crossed.Length > 0 && Stops(here.At, n, AccessPass.Strict).Any();
                if (ownStand && Stops(here.At, n, AccessPass.Strict).Any(RoomsOwn)) continue;
                next.Enqueue((n, here.At), (cost.Stopped + (stopped ? 1 : 0), cost.Steps + 1, n));
            }
        }
        return [];
    }

    readonly Dictionary<int, float?> _depthAcross = new();
    /// <summary>How deep a solid is along the way it closes; null where it closes none: the walking ground on its two sides is still
    /// joined round it, whatever else stands there.</summary>
    public float? DepthAcrossWay(int owner)
    {
        if (_depthAcross.TryGetValue(owner, out var known)) return known;
        if (FootprintOf(owner) is not { } foot || Bounds(owner) is not { } box) return _depthAcross[owner] = null;
        // the ground just outside the solid from which a step runs into it
        var beside = Near(new Vector3(foot.Middle, box.Min.Z), foot.Along / 2 + foot.Across / 2 + 2 * Step, MathF.Max(box.Max.Z - box.Min.Z, 4 * Step))
            .Where(k => !foot.Holds(new(_samples[k].P.X, _samples[k].P.Y)) && Neighbours(k).Any(n => Crosses(owner, k, n))).ToHashSet();
        var sides = new List<List<int>>();
        while (beside.Count > 0)
        {
            var side = new List<int> { beside.First() }; beside.Remove(side[0]);
            var seen = new HashSet<int>(side); var q = new Queue<int>(side);
            while (q.Count > 0 && beside.Count > 0)
            {
                if (InterruptNaming?.Invoke() == true) throw new NpcBudgetStop();   // the time is up in the walk round a solid
                foreach (var n in StepsPast(q.Dequeue(), owner))
                    if (seen.Add(n)) { q.Enqueue(n); if (beside.Remove(n)) side.Add(n); }
            }
            sides.Add(side);
        }
        if (sides.Count < 2) return _depthAcross[owner] = null;
        Vector2 Mean(List<int> s) => s.Aggregate(Vector2.Zero, (m, k) => m + new Vector2(_samples[k].P.X, _samples[k].P.Y)) / s.Count;
        var two = sides.OrderByDescending(s => s.Count).Take(2).Select(Mean).ToList();
        var over = two[1] - two[0];
        return _depthAcross[owner] = MathF.Abs(Vector2.Dot(over, foot.LongWay)) > MathF.Abs(Vector2.Dot(over, new(-foot.LongWay.Y, foot.LongWay.X))) ? foot.Along : foot.Across;
    }

    /// <summary>Whether a solid can keep <paramref name="inside"/> from <paramref name="to"/> at all: not where one of them is come to already, nor where there is none.</summary>
    public static bool MayCutOff(IReadOnlySet<int> inside, IReadOnlyCollection<int> to) => to.Count > 0 && !to.Any(inside.Contains);

    /// <summary>Whether a solid alone keeps every sample of <paramref name="inside"/> from every one of <paramref name="to"/>. <paramref name="standing"/>: by what of it
    /// stands in the way, let past wherever it only hangs over it (<see cref="Stands"/>).</summary>
    public bool CutsOff(int owner, IReadOnlySet<int> inside, IReadOnlyCollection<int> to, bool standing = false)
    {
        if (!MayCutOff(inside, to)) return false;
        var past = PastSolid(owner, inside, standing);
        return !to.Any(k => past[k]);
    }

    /// <summary>The samples got to from <paramref name="inside"/> with this solid alone in the way: the uses of a room whose NPCs reach the same
    /// ground ask it of the same solids, so it is walked once for each. Kept under this room's own copy of what is in
    /// <paramref name="inside"/>, never under the caller's set, which the caller may fill again with other samples.</summary>
    System.Collections.BitArray PastSolid(int owner, IReadOnlySet<int> inside, bool standing)
    {
        int from = StartedFrom(inside);
        if (_pastSolid.TryGetValue((owner, from, standing), out var known)) return known;
        WaysWalked++;
        var seen = new System.Collections.BitArray(_startedFrom[from].Has); var q = new Queue<int>(inside);
        while (q.Count > 0)
        {
            if (InterruptNaming?.Invoke() == true) throw new NpcBudgetStop();   // the time is up in the walk past a solid
            foreach (var n in StepsPast(q.Dequeue(), owner, standing))
                if (!seen[n]) { seen[n] = true; q.Enqueue(n); }
        }
        return _pastSolid[(owner, from, standing)] = seen;
    }
    readonly Dictionary<(int Owner, int From, bool Standing), System.Collections.BitArray> _pastSolid = new();

    /// <summary>The number of the kept copy that holds exactly the samples of <paramref name="inside"/>, compared sample by sample.</summary>
    int StartedFrom(IReadOnlySet<int> inside)
    {
        for (int i = 0; i < _startedFrom.Count; i++)
        {
            var (count, has) = _startedFrom[i];
            if (count == inside.Count && inside.All(k => has[k])) return i;
        }
        var copy = new System.Collections.BitArray(_samples.Count);
        foreach (var k in inside) copy[k] = true;
        _startedFrom.Add((inside.Count, copy));
        return _startedFrom.Count - 1;
    }
    readonly List<(int Count, System.Collections.BitArray Has)> _startedFrom = new();

    /// <summary>The solids that cross one way from <paramref name="inside"/> to <paramref name="to"/>, a way crossed by as few steps with a solid on them as any; empty where no way leads there.
    /// The steps are those <see cref="CutsOff"/> walks (<see cref="StepsFrom"/>). A solid that is not among them leaves this very way open, so it cannot be one that cuts the two off:
    /// only of these is it worth asking.</summary>
    public IReadOnlySet<int> OnOneWay(IReadOnlySet<int> inside, IReadOnlyCollection<int> to)
    {
        if (AskEverySolid) return Scene.Refs.Select(r => r.Index).ToHashSet();
        var (by, order) = WaysFrom(inside);
        var on = new HashSet<int>();
        int at = to.Where(k => by[k] >= 0).DefaultIfEmpty(-1).MinBy(k => k < 0 ? 0 : order[k]);
        for (; at >= 0 && by[at] != at; at = by[at]) on.UnionWith(StepsFrom(by[at]).First(x => x.To == at).Crossed);
        return on;
    }

    /// <summary>For a test: every solid counts as on the way, so each at the edge of the walk is asked, which is what the answers of <see cref="OnOneWay"/> are compared with.</summary>
    internal bool AskEverySolid { get; set; }

    /// <summary>For each sample come to from <paramref name="inside"/>, whatever solids stand in the way, the one before it (a sample of <paramref name="inside"/>: itself; -1: not come to) and
    /// when it was come to: those behind fewer steps with a solid on them first. Kept as <see cref="PastSolid"/> is.</summary>
    (int[] By, int[] Order) WaysFrom(IReadOnlySet<int> inside)
    {
        int from = StartedFrom(inside);
        if (_waysFrom.TryGetValue(from, out var known)) return known;
        int[] by = new int[_samples.Count], order = new int[_samples.Count]; Array.Fill(by, -1);
        int count = 0; var q = new Queue<int>(); var behind = new List<(int To, int From)>();
        void Come(int k, int before) { if (by[k] >= 0) return; by[k] = before; order[k] = count++; q.Enqueue(k); }
        foreach (var k in inside) Come(k, k);
        while (q.Count > 0)
        {
            while (q.TryDequeue(out var k))
            {
                if (InterruptNaming?.Invoke() == true) throw new NpcBudgetStop();   // the time is up in the walk for a way
                foreach (var (to, crossed) in StepsFrom(k)) if (crossed.Length == 0) Come(to, k); else if (by[to] < 0) behind.Add((to, k));
            }
            foreach (var (to, k) in behind) Come(to, k);
            behind.Clear();
        }
        return _waysFrom[from] = (by, order);
    }
    readonly Dictionary<int, (int[] By, int[] Order)> _waysFrom = new();

    /// <summary>From how many places to start the ways are kept, and the bytes they take.</summary>
    internal (int Starts, long Bytes) WaysHeld => (_waysFrom.Count, _waysFrom.Values.Sum(v => (v.By.Length + v.Order.Length) * 4L));

    /// <summary>How many walks past one solid were made.</summary>
    internal int WaysWalked { get; private set; }

    /// <summary>What the calibration answers for a collision layer and this walk: a row whose answer holds only under the
    /// conditions of its trials is open for a walk that does not state them.</summary>
    internal LayerAnswer LayerFor(AccessWorldTriangle t) => Scene.ContactOpen(t.Owner, t.Layer) ? LayerAnswer.Open : LayerFor(t.Layer);

    LayerAnswer LayerFor(string layer)
    {
        if (_layerFor.TryGetValue(layer, out var a)) return a;
        var row = _cal.Entries.Values.FirstOrDefault(e => e.Layer == layer && e.Actor == AccessActorField.Npc && e.Effect == AccessLayerEffect.BlocksBody);
        return _layerFor[layer] = row is null ? LayerAnswer.Open : _cal.AnswerFor(row.Id, Walker.Holds).Answer switch { "yes" => LayerAnswer.Yes, "no" => LayerAnswer.No, _ => LayerAnswer.Open };
    }
    readonly Dictionary<string, LayerAnswer> _layerFor = new(StringComparer.Ordinal);

    /// <summary>The yes/no answers the moves of this walk rest on, and both passes' bodies (an object's joined shape is read over the
    /// wider of the two): part of what saved moves are kept under.</summary>
    // boxes standing are no answer of the calibration: a room laid over another asks under the same key
    string Solids => _solids ??= _bare is not null ? _bare.Solids : (Scene.OpenNpcLayers is null ? "" : "open=" + string.Join(",", Scene.OpenNpcLayers.Order(StringComparer.Ordinal)) + "|") + Body(AccessPass.Strict) + "|" + Body(AccessPass.Generous) + "|" + (AnyWall ? "every" : string.Join("+", _owners.Keys.Where(o => WallFor(o) == AccessWalkAnswer.Blocked).Order())) + "|" + string.Join(",", _owners.Values.SelectMany(o => o.Layers).Distinct().Order(StringComparer.Ordinal).Select(l => l + "=" + LayerFor(l)));
    string? _solids;

    /// <summary>Whether no solid stops this pass, whatever its layer: the body's space is then not searched at all.</summary>
    bool NoSolidStops(AccessPass pass) => pass == AccessPass.Generous && !WallsStop;

    internal bool IsLoadDoor(int owner) => _portals.Contains(owner);
    internal Vector2 RasterOrigin => new(_minX, _minY);

    Dictionary<NavGraph.TriRef, string>? _links;
    /// <summary>The navmesh triangle at a point with every triangle it is linked to, written by their corners ("": no triangle
    /// within half a unit of the point's height).</summary>
    internal string LinksAt(Vector3 p)
    {
        _links ??= new();
        var best = TrianglesUnder(p).Select(t => (T: t, D: MathF.Abs((RouteConnectivity.HeightAt(V(_stored[t].A), V(_stored[t].B), V(_stored[t].C), p.X, p.Y) ?? _stored[t].Centroid.Z) - p.Z)))
                                    .Where(x => x.D < 0.5f).OrderBy(x => x.D).ThenBy(x => Corners(x.T), StringComparer.Ordinal).FirstOrDefault();
        if (best.T == default) return "";
        return _links.TryGetValue(best.T, out var s) ? s : _links[best.T] = Corners(best.T) + "|" + Beside(_stored) + "|" + Beside(_all);
        string Beside(Dictionary<NavGraph.TriRef, NavGraph.Node> of) => string.Join(";", of[best.T].Links.Select(l => Corners(l.To)).Distinct().Order(StringComparer.Ordinal));
        string Corners(NavGraph.TriRef t) => _all.TryGetValue(t, out var n)
            ? string.Join(" ", new[] { n.A, n.B, n.C }.Select(v => FormattableString.Invariant($"{MathF.Round(v.X, 1)},{MathF.Round(v.Y, 1)},{MathF.Round(v.Z, 1)}")).Order(StringComparer.Ordinal)) : "?";
    }

    /// <summary>Whether a point lies over an undeleted navmesh triangle that is between two heights there.</summary>
    public bool OnNavmesh(Vector2 p, float low, float high) => _plan.Contains(p, low, high);

    /// <summary>Whether a place on a line lies over navmesh a body steps on to from the line, by the same test a landing is judged by.</summary>
    bool OnNavmesh(Vector3 p, AccessNpcBody body) => _plan.Contains(new Vector2(p.X, p.Y), z => body.StepsUp(MathF.Abs(z - p.Z)));

    /// <summary>The height of a triangle at a point it holds in plan; of an upright one, which has none there, its middle.</summary>
    internal static float HeightOver(Vector3 a, Vector3 b, Vector3 c, float x, float y) => RouteConnectivity.HeightAt(V(a), V(b), V(c), x, y) ?? (a.Z + b.Z + c.Z) / 3;
    readonly AccessPlanTriangles _plan;

    /// <summary>How often the body's space was searched for solids, and how often the ways out of a strip of thin walking ground
    /// were worked out (the cost the tests hold to what the calibration and the ground need).</summary>
    internal int SpaceSearches { get; private set; }
    internal int StripExitsBuilt { get; private set; }

    /// <summary>How many units of walking ground a solid stands across (the width a NpcWallUnmeasured reason states): its
    /// footprint's centre line along its longer side, sampled every unit, counted where a navmesh triangle lies at its own height:
    /// from a step under its foot to its top. Null, never 0, where nothing was looked at: its collision has no outline in plan, or is too small for a place a unit apart; 0 where it was
    /// measured and no navmesh lies under that line: it then reaches the way with a side alone.</summary>
    public int? WalkingGroundSpan(int owner)
    {
        if (FootprintOf(owner) is not { } f) return null;
        int covered = 0, looked = 0;
        // a search window: the navmesh the object may stand over, from a step under it
        float low = _owners[owner].Min.Z - Body(AccessPass.Generous).StepUp, high = _owners[owner].Max.Z;
        for (float t = -f.Along / 2 + 0.5f; t < f.Along / 2; t += 1, looked++) if (OnNavmesh(f.Middle + f.LongWay * t, low, high)) covered++;
        return looked == 0 ? null : covered;
    }

    public AccessNpcBody Body(AccessPass pass) => _body.TryGetValue(pass, out var b) ? b : _body[pass] = AccessNpcBody.Of(_cal, pass, Walker);

    /// <summary>Whether any collision body of a reference stops this pass. A hit must be asked
    /// about its own triangle below so that another body cannot supply the answer.</summary>
    public bool LayerStops(int owner, AccessPass pass) => _owners.TryGetValue(owner, out var o)
        && o.Layers.Any(layer => LayerStops(owner, layer, pass));

    bool LayerStops(AccessWorldTriangle t, AccessPass pass) => !Scene.ExcludesNpc(t) && LayerStops(t.Owner, t.Layer, pass);

    bool LayerStops(int owner, string layer, AccessPass pass)
    {
        if (_portals.Contains(owner)) return false;
        if (Scene.BoxesStanding.Contains(owner) || Scene.ContactOpen(owner, layer)) return pass == AccessPass.Strict;
        if (pass == AccessPass.Generous)
        {
            if (WallFor(owner) != AccessWalkAnswer.Blocked) return false;
            // A scoped wall trial was asked for this solid and its single eligible layer.
            if (!AnyWall) return true;
        }
        var a = LayerFor(layer);
        return a == LayerAnswer.Yes || a == LayerAnswer.Open && pass == AccessPass.Strict;
    }

    bool Met(AccessWorldTriangle t) => AnyWall || !WallsStop ? LayerFor(t) == LayerAnswer.Yes : LayerStops(t, AccessPass.Generous);

    /// <summary>The underside and top of a reference's collision, and the middle of its plan (what a reason may state of the
    /// object; whether it stops a body is decided by the runs in the body's space, never by these bounds).</summary>
    /// <summary>The world box of a reference's collision (null: it has none in this scene).</summary>
    internal (Vector3 Min, Vector3 Max)? Bounds(int owner) => _owners.TryGetValue(owner, out var o) ? (o.Min, o.Max) : null;

    public (float Underside, float Top, Vector2 Middle) Extent(int owner) =>
        (_owners[owner].Min.Z, _owners[owner].Max.Z, new Vector2(_owners[owner].Min.X + _owners[owner].Max.X, _owners[owner].Min.Y + _owners[owner].Max.Y) / 2);

    // ---- what stands in the body's space (plan 13.38 (1) as sharpened by 13.39 (1)) ----------------------------------------

    /// <summary>The only tolerance two triangles are joined by: numerical, so a real gap is never bridged.</summary>
    public const float JoinTolerance = 0.01f;

    readonly Dictionary<(Vector3, AccessPass, int, float), IReadOnlyList<AccessBodyRun>> _runsAt = new();

    /// <summary>The runs of joined collision in the body's column at <paramref name="p"/> (feet at p.Z): the triangles that meet
    /// the column of this pass's radius (<paramref name="radius"/> when given) between the feet and the body's top, each clipped
    /// to the column's square, joined where they share a vertex or where their clipped footprints touch in plan while their
    /// height ranges overlap or touch. <paramref name="except"/> is left out before the runs are built.</summary>
    public IReadOnlyList<AccessBodyRun> RunsAt(Vector3 p, AccessPass pass, int? except = null, float? radius = null)
    {
        if (NoSolidStops(pass)) return [];
        float r = MathF.Max(radius ?? Body(pass).Radius, 1e-3f);
        if (r <= Round && SamePlace(p)) return _asStored!.RunsAt(p, pass, except, radius);
        if (Bare(pass, p, p, r) is { } bare) return bare.RunsAt(p, pass, except, radius);
        var key = (p, pass, except ?? -1, r);
        if (_runsAt.TryGetValue(key, out var hit)) return hit;
        // an object left out that has no part in the body's space there changes nothing
        if (Tabled && except is { } gone && RunsAt(p, pass, null, radius) is var whole && !whole.Any(x => x.Parts.Any(o => o.Owner == gone))) return _runsAt[key] = whole;
        SpaceSearches++; _work[pass].BodyTests++;
        float round = MathF.Max(r, Round);
        var hits = Scene.Collision.Column(p.X, p.Y, round, p.Z, MathF.Max(High(p.Z, Body(AccessPass.Strict)), High(p.Z, Body(AccessPass.Generous))));
        Vector2[] Square(float w) => [new(p.X - w, p.Y - w), new(p.X + w, p.Y - w), new(p.X + w, p.Y + w), new(p.X - w, p.Y + w)];
        var (all, own) = (Square(round), round > r ? Square(r) : null);
        var runs = Runs(hits, all, own, p.Z, pass, except, [p]);
        return _runsAt[key] = FromLowBoxes(runs, hits, z => Scene.Collision.Column(p.X, p.Y, round, p.Z, z), all, own, p.Z, pass, except, [p]);
    }

    /// <summary>The runs of joined collision a body of this pass meets moving from <paramref name="a"/> to <paramref name="b"/>:
    /// the triangles in the vertical sheet over the line between them (a full-width cut), from the lower end's feet to the
    /// body's top, each clipped to the line's thin strip and joined as <see cref="RunsAt"/> joins them. The strict body also takes its
    /// full width with it: what stands beside the line, between its two ends, stops it as it would at an end. That only ever adds a stop
    /// for the strict body, so whatever it can do the generous body still can.</summary>
    public IReadOnlyList<AccessBodyRun> RunsAlong(Vector3 a, Vector3 b, AccessPass pass, int? except = null) =>
        RunsOver(a, b, pass, except, pass == AccessPass.Strict ? Body(pass).Radius : 0, walked: true);

    /// <summary>The runs on the bare line from <paramref name="a"/> to <paramref name="b"/>, for measuring how far off a solid is: no body is taken
    /// along it, so what stands beside the line is not met.</summary>
    public IReadOnlyList<AccessBodyRun> RunsOnLine(Vector3 a, Vector3 b, AccessPass pass, int? except = null) => RunsOver(a, b, pass, except, 0);

    IReadOnlyList<AccessBodyRun> RunsOver(Vector3 a, Vector3 b, AccessPass pass, int? except, float side, bool pieces = false, bool walked = false, bool added = false)
    {
        if (NoSolidStops(pass)) return [];
        const float w = 1e-3f;
        float feet = MathF.Min(a.Z, b.Z);
        Vector2 a2 = new(a.X, a.Y), b2 = new(b.X, b.Y);
        SpaceSearches++; _work[pass].BodyTests++;
        float wide = MathF.Max(side, w);
        // the whole height of what stands there where its faces are asked for: a body's own height would drop a face, or not, by how the object is cut into triangles
        float ceiling = pieces ? float.MaxValue : MathF.Max(High(feet, Body(AccessPass.Strict)), High(feet, Body(AccessPass.Generous)));
        // a strict body going up or down needs its head room from the higher end too: the same search reaches that much higher, and the walk from the lower end is judged on what it met before
        float upper = MathF.Max(a.Z, b.Z), over = feet + Body(pass).Top;
        bool rises = walked && pass == AccessPass.Strict && upper > feet && float.IsFinite(over);
        var hits = Scene.Collision.Sheet(a2, b2, wide, feet, rises ? MathF.Max(ceiling, High(upper, Body(pass))) : ceiling);
        var above = rises && hits.Any(h => Highest(h) >= over) ? hits : null;
        if (above is not null) hits = [.. hits.Where(h => Highest(h) <= ceiling || AccessCollisionIndex.SheetMeets(a2, b2, wide, feet, ceiling, Scene.Collision.Triangles[h.Triangle]))];
        float Highest(AccessHit h) { var t = Scene.Collision.Triangles[h.Triangle]; return MathF.Max(t.A.Z, MathF.Max(t.B.Z, t.C.Z)); }
        var d = b2 - a2;
        Vector2[] strip;
        if (d.LengthSquared() < 1e-8f) strip = [new(a.X - w, a.Y - w), new(a.X + w, a.Y - w), new(a.X + w, a.Y + w), new(a.X - w, a.Y + w)];
        else
        {
            var u = Vector2.Normalize(d) * w; var n = new Vector2(-u.Y, u.X);
            strip = [a2 - u - n, b2 + u - n, b2 + u + n, a2 - u + n];
        }
        Vector3[] stands = [a with { Z = feet }, b with { Z = feet }];
        var runs = Runs(hits, strip, null, feet, pass, except, stands, pieces, added);
        if (runs.Any(r => r.Stops)) return runs;
        var space = strip;
        if (wide != w && d.LengthSquared() >= 1e-8f)
        {
            var off = Vector2.Normalize(new Vector2(-d.Y, d.X)) * wide;
            space = [a2 - off, b2 - off, b2 + off, a2 + off];
            runs = [.. runs, .. Runs(hits, space, null, feet, pass, except, stands, added: added).Where(r => r.Stops)];
        }
        if (!pieces) runs = FromLowBoxes(runs, hits, z => Scene.Collision.Sheet(a2, b2, wide, feet, z), space, null, feet, pass, except, stands);
        if (above is null || runs.Any(r => r.Stops)) return runs;
        return [.. runs, .. Runs(above, space, null, upper, pass, except, [a with { Z = upper }, b with { Z = upper }], added: added).Where(r => r.Stops && Body(pass).WalksUnder(r.Underside - feet)).Select(r => r with { FromHigherEnd = true })];
    }

    /// <summary>Beside <paramref name="runs"/>, where nothing in them stops the strict body and it passes over an unsettled box it does not meet: what hangs too low over that box's top. If the box is solid the body
    /// stands on it, so its head room is read from there as well as from the walking ground, and the smaller counts. A settled solid that is stepped over is read from the walking ground alone.</summary>
    IReadOnlyList<AccessBodyRun> FromLowBoxes(IReadOnlyList<AccessBodyRun> runs, List<AccessHit> hits, Func<float, List<AccessHit>> upTo, Vector2[] round, Vector2[]? own, float feet, AccessPass pass, int? except, Vector3[] stands)
    {
        if (pass != AccessPass.Strict || Scene.BoxesStanding.Count == 0 || runs.Any(r => r.Stops)) return runs;
        var body = Body(pass); float top = feet; var low = new SortedSet<int>();
        foreach (var h in hits)
        {
            var t = Scene.Collision.Triangles[h.Triangle];
            if (!Scene.BoxesStanding.Contains(t.Owner) || ClipToPlan([t.A, t.B, t.C], own ?? round) is not { Length: > 0 } at || at.Max(v => v.Z) <= feet || body.WalksUnder(at.Min(v => v.Z) - feet)) continue;
            low.Add(t.Owner); top = MathF.Max(top, at.Max(v => v.Z));
        }
        if (low.Count == 0 || float.IsPositiveInfinity(body.Top)) return runs;
        // only what is walked under from the ground can be too low from the box, and that, a solid or another box, reaches the body's top or over it
        var higher = upTo(High(top, body));
        if (!higher.Any(h => Scene.Collision.Triangles[h.Triangle] is var t && MathF.Max(t.A.Z, MathF.Max(t.B.Z, t.C.Z)) >= feet + body.Top)) return runs;
        return [.. runs, .. Runs(higher, round, own, top, pass, except, [.. stands.Select(s => s with { Z = top })]).Where(r => r.Stops && body.WalksUnder(r.Underside - feet)).Select(r => r with { Named = [.. r.Named.Union(low).Order()] })];
    }

    /// <summary>Whether an unsettled box stops the strict body at a place, or on a line, where nothing else does. A box only ever adds a stop, so where the room without boxes has one already this is not asked, and where it has none
    /// only what the boxes bring is worked out.</summary>
    bool BoxesStopAt(Vector3 p)
    {
        float r = MathF.Max(Body(AccessPass.Strict).Radius, 1e-3f), round = MathF.Max(r, Round);
        var hits = Scene.Collision.Column(p.X, p.Y, round, p.Z, MathF.Max(High(p.Z, Body(AccessPass.Strict)), High(p.Z, Body(AccessPass.Generous))));
        Vector2[] Square(float w) => [new(p.X - w, p.Y - w), new(p.X + w, p.Y - w), new(p.X + w, p.Y + w), new(p.X - w, p.Y + w)];
        var (all, own) = (Square(round), round > r ? Square(r) : null);
        return FromLowBoxes(Runs(hits, all, own, p.Z, AccessPass.Strict, null, [p], added: true), hits, z => Scene.Collision.Column(p.X, p.Y, round, p.Z, z), all, own, p.Z, AccessPass.Strict, null, [p]).Any(x => x.Stops)
            || BoxHolds(p) is not null;
    }
    bool BoxesStopAlong(Vector3 a, Vector3 b) => RunsOver(a, b, AccessPass.Strict, null, Body(AccessPass.Strict).Radius, walked: true, added: true).Any(r => r.Stops);
    int? BoxHolds(Vector3 p) => Scene.UnsettledBoxes.Where(b => b.Holds(p + new Vector3(0, 0, AccessNpcBody.StandingUnit / 2))).Select(b => (int?)b.Ref).FirstOrDefault();

    /// <summary>How far round a place an object's joined shape is read to tell whether it stands on the floor or floats: the widest
    /// body's radius, the same for both passes, so the two never differ on it.</summary>
    float Round => MathF.Max(Body(AccessPass.Strict).Radius, Body(AccessPass.Generous).Radius);

    static float High(float feet, AccessNpcBody b) => float.IsPositiveInfinity(b.Top) ? feet + 1e5f : feet + b.Top;

    readonly record struct Part(int Tri, int Owner, Vector3[] Poly, float Lo, float Hi, Vector2 Min, Vector2 Max);

    /// <summary>The runs a body of this pass meets among <paramref name="hits"/>. Triangles are joined over <paramref name="round"/>,
    /// the same region for both passes, and a joined shape is a run of the body where a part of it lies in the body's own space
    /// (<paramref name="own"/>; null: the whole region). What the body has to step up on and what it walks under is what lies in its
    /// own space; whether the shape floats is read from all of it in the region, so an object standing on the floor beside the body
    /// is a step for both bodies.
    ///
    /// THE RULE A LOSS RESTS ON: whatever the strict body can do, the generous body can do. The strict body's space holds the
    /// generous body's, its ends are no wider, and both read one and the same lowest point; where the strict body joins solids of
    /// a layer the calibration holds open (which the generous body does not meet), the shapes without those solids are judged as
    /// well, so such a solid can only close a way for it, never open one.</summary>
    IReadOnlyList<AccessBodyRun> Runs(List<AccessHit> hits, Vector2[] round, Vector2[]? own, float feet, AccessPass pass, int? except, Vector3[] stands, bool pieces = false, bool added = false)
    {
        var parts = new List<Part>(); bool open = false;
        // the faces of unsettled boxes, by box: only the strict body has any
        Dictionary<int, List<Part>>? boxes = null; Dictionary<int, (float Lo, float Hi)>? met = null;
        bool boxed = pass == AccessPass.Strict && Scene.BoxesStanding.Count > 0;
        if (added && !hits.Any(h => Scene.BoxesStanding.Contains(h.Owner))) return [];
        // An unsettled box in the body's space stops the strict body, one it could step on as well, so that a way credited to that body meets no such box. Not met is one that no solid of any shape is met by: with its top
        // so little above the feet that the body steps on it and that it is no floating wall either, whatever is under it (AccessNpcBody.Stops; the strict ends of npc.step-up and npc.float-wall). That shows that this check's
        // answer does not rest on the box. It does not show that an NPC steps there.
        if (boxed)
            foreach (var h in hits)
            {
                if (!Scene.BoxesStanding.Contains(h.Owner)) continue;
                var t = Scene.Collision.Triangles[h.Triangle];
                if (ClipToPlan([t.A, t.B, t.C], own ?? round) is not { Length: > 0 } at) continue;
                float under = at.Min(v => v.Z), top = at.Max(v => v.Z); var body = Body(pass);
                if (top > feet && !body.WalksUnder(under - feet) && (!body.StepsUp(top - feet) || body.Floats(top - feet)))
                {
                    var had = (met ??= []).TryGetValue(t.Owner, out var x) ? x : (Lo: float.MaxValue, Hi: float.MinValue);
                    met[t.Owner] = (MathF.Min(had.Lo, under), MathF.Max(had.Hi, top));
                }
            }
        List<AccessBodyRun> OfBoxes() => [.. met!.OrderBy(b => b.Key).Select(b => new AccessBodyRun(b.Value.Lo, b.Value.Hi, true, [b.Key], [new(b.Key, b.Value.Lo, b.Value.Hi)]))];
        if (added && met is not null) return OfBoxes();
        foreach (var h in hits)
        {
            var t = Scene.Collision.Triangles[h.Triangle];
            // a target is left out of what stops a body on its way to it, but not where the target is itself an unsettled box: solid, it would shut out whoever goes to its middle
            if (t.Owner == except && !Scene.BoxesStanding.Contains(t.Owner) || !LayerStops(t, pass)) continue;
            var poly = ClipToPlan([t.A, t.B, t.C], round);
            if (poly.Length == 0) continue;
            var lo = new Vector2(poly.Min(v => v.X), poly.Min(v => v.Y)); var hi = new Vector2(poly.Max(v => v.X), poly.Max(v => v.Y));
            var part = new Part(h.Triangle, t.Owner, poly, poly.Min(v => v.Z), poly.Max(v => v.Z), lo, hi);
            if (Scene.BoxesStanding.Contains(t.Owner)) { ((boxes ??= []).TryGetValue(t.Owner, out var its) ? its : boxes[t.Owner] = []).Add(part); continue; }
            parts.Add(part);
            open |= pass == AccessPass.Strict && !Met(t);
        }
        // only what the boxes add is asked for: what the solids do without them is known
        var runs = added ? [] : Joined(parts, own, feet, pass, stands, pieces);
        if (met is not null) runs.AddRange(OfBoxes());
        // a box that is not met may still join two solids into one shape that stops the body, as a low sill does under an arch: judged with those boxes and, above, without them. Joining more never lets a body past
        // that joining fewer stops, but for a floating shape, which stops it without them. (A run holds nothing above the body's top, so this bears on an arch at exactly the head room a body walks under.)
        if (boxes?.Where(b => met?.ContainsKey(b.Key) != true).SelectMany(b => b.Value).ToList() is { Count: > 0 } low)
            foreach (var r in Joined([.. parts, .. low], own, feet, pass, stands, pieces))
                if (r.Stops && r.Parts.Any(q => boxes.ContainsKey(q.Owner))) runs.Add(r with { Named = [.. r.Named.Union(r.Parts.Select(q => q.Owner).Where(boxes.ContainsKey)).Order()] });
        if (!open || added) return runs;
        foreach (var r in Joined(parts.Where(p => Met(Scene.Collision.Triangles[p.Tri])).ToList(), own, feet, pass, stands, pieces))
            if (r.Stops && !runs.Any(x => x.Stops && r.Parts.All(q => x.Parts.Any(y => y.Owner == q.Owner)))) runs.Add(r);
        return runs;
    }

    /// <summary>The unsettled boxes beside a place among <paramref name="reached"/> whose top, at any size it may have, a body of the generous pass could step on to from there: standing on it, an NPC
    /// might get where this walk, which keeps to the navmesh, does not. Beside is within the widest body and one step of the raster. A walk that got nowhere is beside every box of its room.
    /// Whether the box would lead anywhere is not asked, nor whether it could be climbed from another object.</summary>
    public IReadOnlyList<int> BoxesToStepOn(IReadOnlySet<int> reached)
    {
        if (reached.Count == 0) return Scene.UnsettledBoxes.Select(b => b.Ref).ToList();
        float w = Round + Step; var body = Body(AccessPass.Generous);
        return Scene.UnsettledBoxes.Where(Beside).Select(b => b.Ref).ToList();

        bool Beside(AccessUnsettledBox b)
        {
            var tops = b.Sizes.SelectMany(s => s).Where(t => Vector3.Cross(t.B - t.A, t.C - t.A).Z > 1e-3f).ToList();
            if (tops.Count == 0) return false;
            var all = tops.SelectMany(t => new[] { t.A, t.B, t.C }).ToList();
            float x0 = all.Min(v => v.X) - w, x1 = all.Max(v => v.X) + w, y0 = all.Min(v => v.Y) - w, y1 = all.Max(v => v.Y) + w;
            foreach (int k in reached)
            {
                var p = _samples[k].P;
                if (p.X < x0 || p.X > x1 || p.Y < y0 || p.Y > y1) continue;
                foreach (var t in tops)
                    if (ClipToPlan([t.A, t.B, t.C], [new(p.X - w, p.Y - w), new(p.X + w, p.Y - w), new(p.X + w, p.Y + w), new(p.X - w, p.Y + w)]) is { Length: > 0 } part
                        && body.StepsUp(MathF.Abs(Math.Clamp(p.Z, part.Min(v => v.Z), part.Max(v => v.Z)) - p.Z))) return true;
            }
            return false;
        }
    }

    List<AccessBodyRun> Joined(List<Part> parts, Vector2[]? own, float feet, AccessPass pass, Vector3[] stands, bool pieces = false)
    {
        var body = Body(pass);
        var up = Enumerable.Range(0, parts.Count).ToArray();
        int Find(int x) { while (up[x] != x) x = up[x] = up[up[x]]; return x; }
        for (int i = 0; i < parts.Count; i++)
            for (int j = i + 1; j < parts.Count; j++)
                if (Find(i) != Find(j) && Joins(parts[i], parts[j])) up[Find(i)] = Find(j);
        var runs = new List<AccessBodyRun>();
        float high = pieces ? float.MaxValue : High(feet, body);
        foreach (var g in Enumerable.Range(0, parts.Count).GroupBy(Find).OrderBy(g => g.Min()))
        {
            var shape = g.Select(k => parts[k]).ToList();
            var ps = new List<Part>();
            foreach (var x in shape)
            {
                if (x.Lo > high) continue;
                if (own is null) { ps.Add(x); continue; }
                var poly = ClipToPlan(x.Poly, own);
                if (poly.Length > 0) ps.Add(x with { Poly = poly, Lo = poly.Min(v => v.Z), Hi = poly.Max(v => v.Z) });
            }
            ps.RemoveAll(x => x.Lo > high);
            if (ps.Count == 0) continue;
            float under = ps.Min(x => x.Lo), top = ps.Max(x => x.Hi), lowest = shape.Min(x => x.Lo);
            // over a top too deep to see its sides from, the generous body reads whether it is over a solid that goes down past
            // its feet: whether an NPC climbs such a top is not known, so no loss is claimed from it
            if (pass == AccessPass.Generous && body.Floats(lowest - feet) && stands.Any(p => Within(shape, p))) lowest = feet;
            // a door in all its positions at once grounds nothing: what it holds up hangs, and is no step, where the door stands otherwise
            bool never = Scene.InEveryPosition.Count > 0 && shape.Any(x => Scene.InEveryPosition.Contains(x.Owner));
            bool stops = body.Stops(under, top, feet, lowest) || never && top > feet && !body.WalksUnder(under - feet);
            bool floating = never || body.Floats(lowest - feet);
            // the objects named: for a floating run every object of it; else those with a part whose own top is above the step
            var named = !stops ? [] : ps.Where(x => floating || !body.StepsUp(x.Hi - feet)).Select(x => x.Owner).Distinct().Order().ToList();
            runs.Add(new AccessBodyRun(under, top, stops, named,
                ps.GroupBy(x => x.Owner).Select(o => new AccessRunPart(o.Key, o.Min(x => x.Lo), o.Max(x => x.Hi))).OrderBy(x => x.Owner).ToList()) { Pieces = pieces ? ps.Select(x => new AccessRunPiece(x.Owner, x.Poly)).ToList() : [] });
        }
        return runs;
    }

    /// <summary>Whether a point lies inside a closed solid of the shape: straight up from it the shape's faces are crossed an odd
    /// number of times (faces that meet at one height are one crossing).</summary>
    bool Within(List<Part> shape, Vector3 p)
    {
        var heights = new List<float>();
        foreach (var x in shape)
        {
            var t = Scene.Collision.Triangles[x.Tri];
            if (InPlan(t.A, t.B, t.C, p.X, p.Y) && RouteConnectivity.HeightAt(V(t.A), V(t.B), V(t.C), p.X, p.Y) is { } z && z > p.Z + JoinTolerance
                && !heights.Any(h => MathF.Abs(h - z) <= JoinTolerance)) heights.Add(z);
        }
        return heights.Count % 2 == 1;
    }

    /// <summary>Two clipped triangles are one run when the triangles share a vertex, or their clipped footprints touch in plan
    /// while their height ranges overlap or touch (plan 13.39 (1)), each within <see cref="JoinTolerance"/>.</summary>
    bool Joins(in Part p, in Part q)
    {
        var a = Scene.Collision.Triangles[p.Tri]; var b = Scene.Collision.Triangles[q.Tri];
        foreach (var u in new[] { a.A, a.B, a.C })
            if (Vector3.Distance(u, b.A) <= JoinTolerance || Vector3.Distance(u, b.B) <= JoinTolerance || Vector3.Distance(u, b.C) <= JoinTolerance) return true;
        if (MathF.Max(p.Lo, q.Lo) > MathF.Min(p.Hi, q.Hi) + JoinTolerance) return false;
        if (p.Min.X > q.Max.X + JoinTolerance || q.Min.X > p.Max.X + JoinTolerance || p.Min.Y > q.Max.Y + JoinTolerance || q.Min.Y > p.Max.Y + JoinTolerance) return false;
        return PlanGap(p.Poly, q.Poly) <= JoinTolerance;
    }

    /// <summary>The least plan distance between two convex polygons (zero where they overlap).</summary>
    static float PlanGap(Vector3[] p, Vector3[] q)
    {
        if (InsideConvex(p, q[0]) || InsideConvex(q, p[0])) return 0;
        float best = float.MaxValue;
        for (int i = 0; i < p.Length; i++)
            for (int j = 0; j < q.Length; j++)
                best = MathF.Min(best, AccessCollisionIndex.SegmentSegmentDistanceSq(p[i] with { Z = 0 }, p[(i + 1) % p.Length] with { Z = 0 },
                                                                                      q[j] with { Z = 0 }, q[(j + 1) % q.Length] with { Z = 0 }));
        return MathF.Sqrt(best);
    }

    static bool InsideConvex(Vector3[] poly, Vector3 v)
    {
        if (poly.Length < 3) return false;
        float area = 0;
        for (int i = 0; i < poly.Length; i++) { var a = poly[i]; var b = poly[(i + 1) % poly.Length]; area += a.X * b.Y - b.X * a.Y; }
        if (MathF.Abs(area) <= 1e-6f) return false;
        bool pos = false, neg = false;
        for (int i = 0; i < poly.Length; i++)
        {
            var a = poly[i]; var b = poly[(i + 1) % poly.Length];
            float s = (b.X - a.X) * (v.Y - a.Y) - (b.Y - a.Y) * (v.X - a.X);
            if (s > 1e-6f) pos = true; else if (s < -1e-6f) neg = true;
        }
        return !(pos && neg);
    }

    /// <summary>A polygon clipped in plan to a convex region given counter-clockwise (heights carried along).</summary>
    static Vector3[] ClipToPlan(Vector3[] poly, Vector2[] region)
    {
        var cur = poly.ToList();
        for (int e = 0; e < region.Length && cur.Count > 0; e++)
        {
            var r0 = region[e]; var r1 = region[(e + 1) % region.Length];
            float Side(Vector3 v) => (r1.X - r0.X) * (v.Y - r0.Y) - (r1.Y - r0.Y) * (v.X - r0.X);
            var next = new List<Vector3>();
            for (int i = 0; i < cur.Count; i++)
            {
                var a = cur[i]; var b = cur[(i + 1) % cur.Count];
                float sa = Side(a), sb = Side(b);
                if (sa >= 0) next.Add(a);
                if ((sa >= 0) != (sb >= 0)) next.Add(a + (b - a) * (sa / (sa - sb)));
            }
            cur = next;
        }
        return cur.ToArray();
    }

    /// <summary>The references that stop a body of this pass at <paramref name="p"/> (feet at p.Z): those named by a run in the
    /// body's column that stops it (<see cref="RunsAt"/>), and in the strict pass the unread shapes whose bounds it meets.</summary>
    public IEnumerable<int> StoppersAt(Vector3 p, AccessPass pass, int? except = null, bool unread = true, float? radius = null)
    {
        foreach (var o in RunsAt(p, pass, except, radius).Where(r => r.Stops).SelectMany(r => r.Named).Distinct()) yield return o;
        // a body wholly inside an unsettled box meets none of its faces
        if (pass == AccessPass.Strict && Scene.BoxesStanding.Count > 0)
            foreach (var b in Scene.UnsettledBoxes) if (b.Holds(p + new Vector3(0, 0, AccessNpcBody.StandingUnit / 2))) yield return b.Ref;
        if (pass == AccessPass.Strict && unread)
            foreach (var u in UnreadAt(p, Body(pass).Radius)) yield return u;
    }

    /// <summary>The references a strict body at <paramref name="p"/> has standing in its own space: of each run that stops it otherwise than for want
    /// of head room, the parts the generous body does not walk under. With no head room measured the strict body has no upper end, so what hangs
    /// thousands of units over the place stops it too; that is a question of head room, and never what a start is inside of. An object
    /// that only hangs over the place itself is standing there all the same where it reaches down into the body on a line to one of
    /// <paramref name="to"/>: a closed box over the start shows only its lid there (<see cref="HeadRoomAtStart"/>).</summary>
    public IEnumerable<int> StandingAt(Vector3 p, IReadOnlyList<Vector3> to, int? except = null)
    {
        var generous = Body(AccessPass.Generous);
        var here = RunsAt(p, AccessPass.Strict, except).Where(r => r.Stops).ToList();
        foreach (var r in here.Where(r => !HeadRoomOnly(r, p.Z)))
        {
            var low = r.Parts.Where(q => r.Named.Contains(q.Owner) && !generous.WalksUnder(q.Underside - p.Z)).Select(q => q.Owner).Distinct().ToList();
            foreach (var o in low.Count > 0 ? low : r.Named) yield return o;
        }
        var over = here.Where(r => HeadRoomOnly(r, p.Z)).SelectMany(r => r.Named).ToHashSet();
        if (over.Count == 0) yield break;
        foreach (var (r, feet) in to.SelectMany(n => StrictRunsOn(p, n, except)))
            if (r.Stops && !HeadRoomOnly(r, feet))
                foreach (var q in r.Parts) if (over.Contains(q.Owner) && !generous.WalksUnder(q.Underside - feet)) yield return q.Owner;
    }

    // ---- head room (plan 13.39 (2)) -------------------------------------------------------------------------------------------

    /// <summary>Whether a run that stops the strict body stops it only for want of head room: the generous body walks under it.
    /// A run that stops the generous body too is a wall, a step or a floating object, never head room.</summary>
    public bool HeadRoomOnly(AccessBodyRun run, float feet) => run.Stops && Body(AccessPass.Generous).WalksUnder(run.Underside - feet);

    /// <summary>Of <paramref name="runs"/> (each with the feet it was measured from), the lowest that stops the strict body only
    /// for want of head room, with the object of it whose part is lowest and its underside's height above the feet; null when
    /// none stops the body or one stops it otherwise.</summary>
    (int Owner, float Height)? HeadRoom(IEnumerable<(AccessBodyRun Run, float Feet)> runs)
    {
        (int Owner, float Height)? best = null;
        foreach (var (r, feet) in runs)
        {
            if (!r.Stops) continue;
            if (!HeadRoomOnly(r, feet)) return null;
            float h = r.Underside - feet;
            int o = r.Parts.Where(p => r.Named.Contains(p.Owner)).OrderBy(p => p.Underside).ThenBy(p => p.Owner).First().Owner;
            if (best is null || h < best.Value.Height) best = (o, h);
        }
        return best;
    }

    /// <summary>The runs a strict body meets moving from <paramref name="a"/> to <paramref name="b"/> (as <see cref="StoppersOn"/>
    /// reads them), each with the feet it was measured from.</summary>
    IEnumerable<(AccessBodyRun, float)> StrictRunsOn(Vector3 a, Vector3 b, int? except) =>
        RunsAlong(a, b, AccessPass.Strict, except).Select(r => (r, r.FromHigherEnd ? MathF.Max(a.Z, b.Z) : MathF.Min(a.Z, b.Z)))
            .Concat(RunsAt(a, AccessPass.Strict, except).Select(r => (r, a.Z))).Concat(RunsAt(b, AccessPass.Strict, except).Select(r => (r, b.Z)));

    /// <summary>At a start <paramref name="p"/> whose lines to <paramref name="to"/> a strict start needs: the lowest solid that
    /// stops the strict body there only for want of head room (null: something else stops it, or nothing). Plan 13.62 (2): a
    /// start under an object hung above the floor (a trophy on a wall) is a question of that object's head room even where a
    /// line to a nearer sample meets something else that stands there (the wall it hangs on, joined to it): when every solid in
    /// the body's own column at the start stops it only for want of head room, a line stopped otherwise counts against the head
    /// room only where one of those same objects reaches down into the body there (a closed box over the start, seen from
    /// inside as its lid, is an obstruction; a trophy whose own part stays high over the line is not).</summary>
    public (int Owner, float Height)? HeadRoomAtStart(Vector3 p, IEnumerable<Vector3> to, int? except, bool getsOut)
    {
        var here = RunsAt(p, AccessPass.Strict, except).Select(r => (r, p.Z)).ToList();
        var each = to.Select(n => StrictRunsOn(p, n, except).ToList()).ToList();
        var lines = each.SelectMany(x => x).ToList();
        if (HeadRoom(here.Concat(lines)) is { } both) return both;
        // a start needs one line, not all of them: where one is stopped by nothing but want of head room, a wall beside another is no obstruction,
        // though it is one object with the ceiling (a room's wall and ceiling are one mesh). Of such lines, the one with the most head room
        // (only where the body gets out by it: inside a hollow object a line to another place inside shows its lid alone)
        if (getsOut && WalksOff(p, to, except) && each.Select(HeadRoom).Where(x => x is not null).OrderByDescending(x => x!.Value.Height).FirstOrDefault() is { } most) return most;
        if (!here.Any(x => x.r.Stops) || HeadRoom(here) is not { } hung) return null;
        var over = here.Where(x => x.r.Stops).SelectMany(x => x.r.Named).ToHashSet();
        var generous = Body(AccessPass.Generous);
        return lines.Any(x => x.Item1.Stops && !HeadRoomOnly(x.Item1, x.Item2)
                              && x.Item1.Parts.Any(q => over.Contains(q.Owner) && !generous.WalksUnder(q.Underside - x.Item2))) ? null : hung;
    }

    /// <summary>Whether an NPC at <paramref name="p"/> can walk clear of the place it stands on (its own width and a raster square away) with
    /// nothing but head room in question all the way, and without crossing what it is under: inside a crate it cannot, however low the
    /// crate's sides are, while in a room whose wall and ceiling are one object it can.</summary>
    bool WalksOff(Vector3 p, IEnumerable<Vector3> to, int? except)
    {
        var over = RunsAt(p, AccessPass.Strict, except).Where(r => r.Stops).SelectMany(r => r.Named).ToHashSet();
        bool Open(Vector3 a, Vector3 b) => !Scene.Collision.Sheet(new(a.X, a.Y), new(b.X, b.Y), 1e-3f, MathF.Max(a.Z, b.Z) + 1, MathF.Max(a.Z, b.Z) + AccessNpcBody.StandingUnit)
                                                 .Any(h => over.Contains(h.Owner) && !Scene.ExcludesNpc(Scene.Collision.Triangles[h.Triangle]) && Low(h.Triangle, MathF.Max(a.Z, b.Z)))
                                           && !StrictRunsOn(a, b, except).Any(x => x.Item1.Stops && !HeadRoomOnly(x.Item1, x.Item2));
        // a side of it, not its lid: a face that comes down to within a step of the feet
        bool Low(int t, float feet) { var x = Scene.Collision.Triangles[t]; return MathF.Min(x.A.Z, MathF.Min(x.B.Z, x.C.Z)) <= feet + Step; }
        float off = 2 * Body(AccessPass.Strict).Radius + Step;
        var seen = to.Where(n => Open(p, n)).SelectMany(n => Near(n, 1, 1)).ToHashSet(); var q = new Queue<int>(seen);
        while (q.TryDequeue(out var k))
        {
            var s = _samples[k].P;
            if (Vector2.Distance(new(s.X, s.Y), new(p.X, p.Y)) >= off) return true;
            foreach (var n in Neighbours(k))
                if (!seen.Contains(n) && MayStep(k, n, AccessPass.Generous) && MathF.Abs(_samples[n].P.Z - s.Z) <= Step && Open(s, _samples[n].P)) { seen.Add(n); q.Enqueue(n); }
        }
        return false;
    }

    /// <summary>What cuts the lines from a start to the samples round it, where no line is clear: a line on which nothing but want of head
    /// room stops the strict body is a question of head room (the lowest such solid, with its height); where every line has a solid
    /// standing in it, the one on the line to the nearest sample. Null where some line is clear.</summary>
    public (int Owner, float? HeadRoom)? CutsStart(Vector3 p, IEnumerable<Vector3> to, int? except = null)
    {
        (int Owner, float? HeadRoom)? room = null, solid = null;
        foreach (var n in to.OrderBy(n => Vector3.DistanceSquared(n, p)))
        {
            var runs = StrictRunsOn(p, n, except).Where(x => x.Item1.Stops).ToList();
            if (runs.Count == 0)
            {
                if (UnreadAt(n, Body(AccessPass.Strict).Radius).FirstOrDefault(-1) is var u && u < 0) return null;
                solid ??= (u, null);
            }
            else if (HeadRoom(runs) is { } h) { if (room is null || h.Height < room.Value.HeadRoom) room = (h.Owner, h.Height); }
            else solid ??= (runs.First(x => !HeadRoomOnly(x.Item1, x.Item2)).Item1.Named[0], null);
        }
        return room ?? solid;
    }

    /// <summary>Where a strict reach (<paramref name="inside"/>) ends on a way to <paramref name="goal"/>: of the steps out of it the links and the step
    /// allow, those stopped only for want of head room, one solid with its height above the navmesh and how it was chosen (null: none), in the order of <see cref="HeadRoomChoice"/>.
    /// <paramref name="overUse"/>: what hangs over the last stretch at the goal, as high as it hangs there.</summary>
    public (int Owner, float Height, HeadRoomChoice By)? HeadRoomAtEdge(IReadOnlySet<int> inside, IReadOnlySet<int> goal, Func<IEnumerable<(int Owner, float Height)>> overUse, int? except)
    {
        var stops = new List<(EdgeStep Step, (int Owner, float Height) At)>();
        var body = Body(AccessPass.Strict);
        foreach (var e in EdgeOf(inside, AccessPass.Strict))
        {
            (int Owner, float Height)? Lowest(int? x) => UnreadAt(_samples[e.To].P, body.Radius).Any() ? null : HeadRoom(StrictRunsOn(_samples[e.From].P, _samples[e.To].P, x));
            if (Tabled && !e.Room.Known) e.Room = (Lowest(null), true);
            if ((Tabled && (except is null || !Meets(e, AccessPass.Strict).Contains(except.Value)) ? e.Room.Lowest : Lowest(except)) is { } h) stops.Add((e, h));
        }
        if (stops.Count == 0) return null;
        stops = [.. stops.OrderBy(s => s.At.Height).ThenBy(s => s.At.Owner)];
        var moves = SavedMoves ? _wideMoves : new Dictionary<int, int[]>();
        var on = LeadingOn(inside, goal, stops.Select(s => s.Step), moves);
        bool Taken(int from, int to) => WideMoves(from, moves).Contains(to);
        var tried = new HashSet<int>();
        foreach (var (e, at) in stops) if (Taken(e.From, e.To) && on.Contains(e.To) && NeedsOnlyHeadRoom(e, goal, on, tried, moves, except)) return (at.Owner, at.Height, HeadRoomChoice.OnlyHeadRoom);
        if (goal.Any(inside.Contains))
            return overUse().Where(o => stops.Any(s => s.At.Owner == o.Owner)).OrderBy(o => o.Height).ThenBy(o => o.Owner).Select(o => ((int, float, HeadRoomChoice)?)(o.Owner, o.Height, HeadRoomChoice.LastStretch)).FirstOrDefault();
        if (OnRoute(stops.Select(s => (s.Step.From, s.Step.To, s.At)), Taken, on) is { } route) return (route.Owner, route.Height, HeadRoomChoice.LeadsOn);
        // no step is shown to lead on. One the generous walk does not take says nothing of where it leads, so the lowest solid is named and no route is claimed
        return (stops[0].At.Owner, stops[0].At.Height, HeadRoomChoice.NoRouteShown);
    }

    /// <summary>How the solid a head-room reason names was chosen, those of <see cref="HeadRoomAtEdge"/> in the order it asks: what may be said of the way past that solid differs.</summary>
    public enum HeadRoomChoice
    {
        /// <summary>The lowest from which a way to the goal needs nothing but head room.</summary>
        OnlyHeadRoom,
        /// <summary>The walk is at the goal's ground already: the lowest over the last stretch.</summary>
        LastStretch,
        /// <summary>The lowest whose own step the generous walk takes and that leads on to the goal, whatever else is on that way.</summary>
        LeadsOn,
        /// <summary>The lowest of all: no way from there to the goal was found, and none is claimed.</summary>
        NoRouteShown,
        /// <summary>It hangs over the place an NPC starts at or comes in at, and no way from there to the goal is shown.</summary>
        AtStart,
        /// <summary>It hangs over such a place, and the way on from there is shown, or the place is the goal itself.</summary>
        StartOnWay,
        /// <summary>It crosses every way from where the walk ends to the goal and stands in none of them, whatever else is on those ways.</summary>
        OverEveryWay,
    }

    /// <summary>The first of <paramref name="stops"/> (lowest first) whose own step the generous walk takes and whose far end leads on to the goal (null: none). Two steps
    /// can end on one place, and only the one that is taken makes a route of it.</summary>
    internal static (int Owner, float Height)? OnRoute(IEnumerable<(int From, int To, (int Owner, float Height) At)> stops, Func<int, int, bool> taken, IReadOnlySet<int> on) =>
        stops.Where(s => on.Contains(s.To) && taken(s.From, s.To)).Select(s => ((int, float)?)s.At).FirstOrDefault();

    /// <summary>The final sweep from a stand already reached. A height explains it only where the
    /// entire sweep was read and every stop on that sweep is overhead.</summary>
    internal (int Owner, float Height)? HeadRoomIntoSeat(Vector3 stand, Vector3 end, int seat)
    {
        float radius = Body(AccessPass.Strict).Radius;
        if (UnreadAt(stand, radius).Any() || UnreadAlong(stand, end, radius).Any() || UnreadAt(end, radius).Any()) return null;
        return HeadRoom(StrictRunsOn(stand, end, seat));
    }

    /// <summary>The solids that stop the strict body from <paramref name="a"/> to <paramref name="b"/> only for want of head room, each with its height above the feet there.</summary>
    public IEnumerable<(int Owner, float Height)> HeadRoomOn(Vector3 a, Vector3 b, int? except) =>
        StrictRunsOn(a, b, except).Where(x => HeadRoomOnly(x.Item1, x.Item2)).SelectMany(x => x.Item1.Parts.Where(p => x.Item1.Named.Contains(p.Owner)).Select(p => (p.Owner, p.Underside - x.Item2)));

    /// <summary>Whether a way from this step to <paramref name="goal"/> meets nothing that stops the strict body but head room. <paramref name="on"/> are the places
    /// that lead to the goal at all, <paramref name="tried"/> those already found to have no such way.</summary>
    bool NeedsOnlyHeadRoom(EdgeStep first, IReadOnlySet<int> goal, HashSet<int> on, HashSet<int> tried, Dictionary<int, int[]> moves, int? except)
    {
        var body = Body(AccessPass.Strict);
        bool Open(int a, int b) => b < _samples.Count && Neighbours(a).Contains(b) && body.StepsUp(MathF.Abs(_samples[a].P.Z - _samples[b].P.Z)) && MayStep(a, b, AccessPass.Strict)
            && !UnreadAt(_samples[b].P, body.Radius).Any() && !UnreadAlong(_samples[a].P, _samples[b].P, body.Radius).Any()
            && StrictRunsOn(_samples[a].P, _samples[b].P, except).All(x => !x.Item1.Stops || HeadRoomOnly(x.Item1, x.Item2));
        if (tried.Contains(first.To) || !Open(first.From, first.To)) return false;
        tried.Add(first.To); var q = new Queue<int>([first.To]);
        while (q.TryDequeue(out var k))
        {
            if (goal.Contains(k)) return true;
            foreach (var n in WideMoves(k, moves)) if (on.Contains(n) && !tried.Contains(n) && Open(k, n)) { tried.Add(n); q.Enqueue(n); }
        }
        return false;
    }

    /// <summary>The places past <paramref name="steps"/> that lead on to <paramref name="goal"/> by the generous walk's own moves (its footing, step, links, strips and
    /// gaps), without coming back into <paramref name="inside"/>.</summary>
    HashSet<int> LeadingOn(IReadOnlySet<int> inside, IReadOnlySet<int> goal, IEnumerable<EdgeStep> steps, Dictionary<int, int[]> moves)
    {
        var into = new Dictionary<int, List<int>>();
        var seen = steps.Where(e => WideMoves(e.From, moves).Contains(e.To)).Select(e => e.To).ToHashSet(); var q = new Queue<int>(seen);
        while (q.TryDequeue(out var k))
            foreach (var n in WideMoves(k, moves))
            {
                if (inside.Contains(n)) continue;
                (into.TryGetValue(n, out var from) ? from : into[n] = new()).Add(k);
                if (seen.Add(n)) q.Enqueue(n);
            }
        var on = goal.Where(k => !inside.Contains(k) && seen.Contains(k)).ToHashSet(); var back = new Queue<int>(on);
        while (back.TryDequeue(out var n))
            if (into.TryGetValue(n, out var from)) foreach (var k in from) if (on.Add(k)) back.Enqueue(k);
        return on;
    }

    /// <summary>Where the generous walk goes in one move from a place, as <paramref name="moves"/> holds it (the uses of a room ask the same places; where no moves
    /// are saved, one search's own).</summary>
    int[] WideMoves(int k, Dictionary<int, int[]> moves)
    {
        if (InterruptNaming?.Invoke() == true) throw new NpcBudgetStop();
        if (moves.TryGetValue(k, out var known)) return known;
        const AccessPass pass = AccessPass.Generous;
        var ok = Passable(pass, true); var rules = new AccessNpcMoveRules(Body(pass), true, pass, true, true, Solids);
        return moves[k] = Tabled ? OutOf(k, rules, ok) : MovesOf(k, rules, ok);
    }
    readonly Dictionary<int, int[]> _wideMoves = new();
    /// <summary>How many places' moves <see cref="HeadRoomAtEdge"/> keeps, and roughly how many bytes they take.</summary>
    internal (int Places, long Bytes) WideMovesHeld => (_wideMoves.Count, _wideMoves.Values.Sum(v => 56L + v.Length * 4L));

    /// <summary>Unread shapes whose known bounds the strict body meets anywhere on the leg from <paramref name="a"/> to <paramref name="b"/>: the
    /// legs from a start to the samples of its triangle are long, and a thin shape can stand between two ends that are both clear of it.</summary>
    IEnumerable<int> UnreadAlong(Vector3 a, Vector3 b, float radius)
    {
        foreach (var (unread, min, max) in UnreadBounds)
        {
            if (max.Z <= MathF.Min(a.Z, b.Z)) continue;
            float from = 0, to = 1;
            if (Within(a.X, b.X, min.X - radius, max.X + radius) && Within(a.Y, b.Y, min.Y - radius, max.Y + radius)) yield return unread;
            // the part of the leg between two sides of the bounds
            bool Within(float p, float q, float low, float high)
            {
                if (p == q) return p >= low && p <= high;
                float s = (low - p) / (q - p), e = (high - p) / (q - p);
                from = MathF.Max(from, MathF.Min(s, e)); to = MathF.Min(to, MathF.Max(s, e));
                return from <= to;
            }
        }
    }

    /// <summary>Unread shapes whose known bounds the strict body at <paramref name="p"/> meets (plan 2.4: the strict pass blocks
    /// an unread shape's whole bounds).</summary>
    public IEnumerable<int> UnreadAt(Vector3 p, float radius)
    {
        foreach (var (unread, min, max) in UnreadBounds)
        {
            if (max.Z <= p.Z || p.X < min.X - radius || p.X > max.X + radius || p.Y < min.Y - radius || p.Y > max.Y + radius) continue;
            yield return unread;
        }
    }

    /// <summary>Where the known bounds of each object without a readable model lie in the room.</summary>
    IReadOnlyList<(int Ref, Vector3 Min, Vector3 Max)> UnreadBounds => _unreadBounds ??= Scene.Unread.Where(u => u.KnownBounds is not null).Select(u =>
    {
        var at = Scene.Refs[u.Ref]; var w = SpatialOverlap.ToWorld(u.KnownBounds!.Value, at.Position, at.Rotation, at.Scale);
        return (u.Ref, new Vector3(w.Min.X, w.Min.Y, w.Min.Z), new Vector3(w.Max.X, w.Max.Y, w.Max.Z));
    }).ToList();
    IReadOnlyList<(int Ref, Vector3 Min, Vector3 Max)>? _unreadBounds;

    /// <summary>The references a body of this pass meets moving from <paramref name="a"/> to <paramref name="b"/>: those named
    /// by a stopping run of the cut along the move (<see cref="RunsAlong"/>), plus, in the strict pass, the body's column at both
    /// ends.</summary>
    public IEnumerable<int> StoppersOn(Vector3 a, Vector3 b, AccessPass pass, int? except = null, bool unread = true)
    {
        var seen = new HashSet<int>();
        foreach (var o in StoppersBetween(a, b, pass, except, unread)) if (seen.Add(o)) yield return o;
        if (pass == AccessPass.Strict)
            foreach (var o in StoppersAt(a, pass, except, unread).Concat(StoppersAt(b, pass, except, unread))) if (seen.Add(o)) yield return o;
    }

    /// <summary>What a body of this pass meets on the leg between two places it stands at: the one owner of that question, for the room table and for every walk.</summary>
    IEnumerable<int> StoppersBetween(Vector3 a, Vector3 b, AccessPass pass, int? except, bool unread) =>
        RunsAlong(a, b, pass, except).Where(r => r.Stops).SelectMany(r => r.Named).Concat(unread && pass == AccessPass.Strict ? UnreadAlong(a, b, Body(pass).Radius) : []);

    /// <summary>Whether a body may stand on each sample, each tested when it is first asked for.</summary>
    sealed class Footing(int samples, Func<int, bool> stands)
    {
        readonly sbyte[] _known = new sbyte[samples];
        public bool this[int k] => (_known[k] != 0 ? _known[k] : _known[k] = stands(k) ? (sbyte)1 : (sbyte)-1) > 0;
    }

    Footing Passable(AccessPass pass, bool unread)
    {
        if (_passable.TryGetValue((pass, unread), out var p)) return p;
        PassableBuilt++;
        p = new Footing(_samples.Count, k => SameAnswers(k) ? _asStored!.Passable(pass, unread)[k] : Bare(pass, _samples[k].P, _samples[k].P) is { } bare ? bare.Passable(pass, unread)[k]
            : _bare is not null ? _bare.Passable(pass, unread)[k] && !BoxesStopAt(_samples[k].P) : !StoppersAt(_samples[k].P, pass, null, unread).Any());
        if (!Tabled) for (int k = 0; k < _samples.Count; k++) _ = p[k];
        return _passable[(pass, unread)] = p;
    }

    /// <summary>The one direction rule: whether a body may move from triangle <paramref name="from"/> to <paramref name="to"/>
    /// under <paramref name="pass"/>'s links. Strict: only along a link <paramref name="from"/> stores to <paramref name="to"/>; a
    /// one-way link (a ledge down) is never taken backwards, so a reverse move earns no strict credit. Generous: joined either
    /// way, since the generous pass asks only whether the move is physically possible (a shared edge with no stored link already
    /// counts there); the lab's flat walk across a missing link refutes an automatic loss and gives no strict credit.</summary>
    public bool MayMove(NavGraph.TriRef from, NavGraph.TriRef to, AccessPass pass) =>
        Joined(from, to, pass) || pass == AccessPass.Generous && Joined(to, from, pass);

    /// <summary>A step may start or end on the diagonal of two linked triangles. The raster keeps
    /// one owner of the sample, so follow the actual directed links through that endpoint as well.
    /// The generous pass can additionally cross a corner on a triangle joined both ways in plan.</summary>
    bool MayStep(int from, int to, AccessPass pass)
    {
        var (a, b) = (_samples[from], _samples[to]);
        if (MayMove(a.Tri, b.Tri, pass)) return true;
        if ((AtEdge(a) || AtEdge(b)) && AlongGround(a.Tri, a.P, b.P, Body(pass), step: true).Contains(b.Tri)) return true;
        if (pass == AccessPass.Strict) return false;

        bool AtEdge(AccessGroundSample sample)
        {
            var n = _stored[sample.Tri];
            return Side(n.A, n.B, sample.P) == 0 || Side(n.B, n.C, sample.P) == 0 || Side(n.C, n.A, sample.P) == 0;
        }
        if (!Adjacent().TryGetValue(a.Tri, out var beside) || !_adj!.TryGetValue(b.Tri, out var far)) return false;
        foreach (var m in beside)
            if (far.Contains(m))
                for (int i = 0; i <= 4; i++) { var p = Vector3.Lerp(a.P, b.P, i / 4f); if (Inside(_stored[m], p.X, p.Y)) return true; }
        return false;
    }

    /// <summary>Whether two triangles are joined for this pass (plan 2.4): the same triangle, or a link the record stores (the
    /// strict pass); any link, ledge links included, or a shared edge with no stored link (the generous pass).</summary>
    public bool Joined(NavGraph.TriRef a, NavGraph.TriRef b, AccessPass pass)
    {
        if (a == b) return true;
        if (_stored.TryGetValue(a, out var na) && na.Links.Any(l => l.To == b)) return true;
        if (pass == AccessPass.Strict) return false;
        if (_all.TryGetValue(a, out var aa) && aa.Links.Any(l => l.To == b)) return true;
        if (!_stored.TryGetValue(b, out var nb) || na is null) return false;
        int shared = 0;
        foreach (var p in new[] { na.A, na.B, na.C })
            if (Vector3.DistanceSquared(p, nb.A) < 1e-4f || Vector3.DistanceSquared(p, nb.B) < 1e-4f || Vector3.DistanceSquared(p, nb.C) < 1e-4f) shared++;
        return shared >= 2;
    }

    // ---- thin walking ground (plan 2.4 continuous motion): the generous pass must keep a strip the raster misses possible ----

    /// <summary>A navmesh triangle too narrow for the raster to cross faithfully: its largest inscribed circle is narrower than
    /// a raster square's diagonal, so the 4-neighbour raster may miss it or find it disconnected.</summary>
    static bool Thin(NavGraph.Node n)
    {
        float a = Vector2.Distance(new(n.B.X, n.B.Y), new(n.C.X, n.C.Y)), b = Vector2.Distance(new(n.A.X, n.A.Y), new(n.C.X, n.C.Y)), c = Vector2.Distance(new(n.A.X, n.A.Y), new(n.B.X, n.B.Y));
        float area = MathF.Abs((n.B.X - n.A.X) * (n.C.Y - n.A.Y) - (n.C.X - n.A.X) * (n.B.Y - n.A.Y)) / 2;
        float per = a + b + c;
        return per <= 0 || 2 * (2 * area / per) < Step * MathF.Sqrt(2);
    }

    Dictionary<NavGraph.TriRef, HashSet<NavGraph.TriRef>>? _adj;
    Dictionary<NavGraph.TriRef, int>? _comp;
    List<(List<NavGraph.TriRef> Tris, List<(NavGraph.TriRef Thin, NavGraph.TriRef Other)> Edges)>? _comps;
    Dictionary<NavGraph.TriRef, List<int>>? _byTri;

    /// <summary>Triangles joined for the generous pass: by a link of any type or by a shared edge.</summary>
    Dictionary<NavGraph.TriRef, HashSet<NavGraph.TriRef>> Adjacent()
    {
        if (_adj is not null) return _adj;
        var adj = _stored.Keys.ToDictionary(k => k, _ => new HashSet<NavGraph.TriRef>());
        foreach (var (k, n) in _all) foreach (var l in n.Links) if (adj.ContainsKey(l.To) && adj.ContainsKey(k)) { adj[k].Add(l.To); adj[l.To].Add(k); }
        var edges = new Dictionary<(Vector3, Vector3), List<NavGraph.TriRef>>();
        static Vector3 R(Vector3 v) => new(MathF.Round(v.X, 2), MathF.Round(v.Y, 2), MathF.Round(v.Z, 2));
        static (Vector3, Vector3) E(Vector3 p, Vector3 q) { p = R(p); q = R(q); return p.X < q.X || (p.X == q.X && (p.Y < q.Y || (p.Y == q.Y && p.Z <= q.Z))) ? (p, q) : (q, p); }
        foreach (var (k, n) in _stored)
            foreach (var e in new[] { E(n.A, n.B), E(n.B, n.C), E(n.C, n.A) })
                (edges.TryGetValue(e, out var l) ? l : edges[e] = new()).Add(k);
        foreach (var l in edges.Values) foreach (var x in l) foreach (var y in l) if (x != y) adj[x].Add(y);
        return _adj = adj;
    }

    /// <summary>The thin triangles grouped into strips (joined generously), each with the edges where it meets another triangle.</summary>
    void Strips()
    {
        if (_comps is not null) return;
        var adj = Adjacent();
        _comp = new(); _comps = new();
        _byTri = new();
        for (int k = 0; k < _samples.Count; k++) (_byTri.TryGetValue(_samples[k].Tri, out var l) ? l : _byTri[_samples[k].Tri] = new()).Add(k);
        foreach (var t in _stored.Keys.OrderBy(x => x.Mesh.ToString(), StringComparer.Ordinal).ThenBy(x => x.Index))
        {
            if (_comp.ContainsKey(t) || !Thin(_stored[t])) continue;
            int id = _comps.Count; var tris = new List<NavGraph.TriRef>(); var q = new Queue<NavGraph.TriRef>();
            _comp[t] = id; q.Enqueue(t);
            while (q.Count > 0)
            {
                var x = q.Dequeue(); tris.Add(x);
                foreach (var y in adj[x]) if (!_comp.ContainsKey(y) && Thin(_stored[y])) { _comp[y] = id; q.Enqueue(y); }
            }
            var edges = new List<(NavGraph.TriRef, NavGraph.TriRef)>();
            foreach (var x in tris) foreach (var y in adj[x]) if (!_comp.TryGetValue(y, out var c) || c != id) edges.Add((x, y));
            _comps.Add((tris, edges));
        }
    }

    /// <summary>The strips a sample can step into: its own triangle's strip, and the strips its triangle borders.</summary>
    IEnumerable<int> StripsAt(int k)
    {
        Strips();
        var t = _samples[k].Tri;
        int own = _comp!.TryGetValue(t, out var mine) ? mine : -1;   // -1: the sample's own triangle is in no strip
        if (own >= 0) yield return own;
        foreach (var y in _adj![t]) if (_comp.TryGetValue(y, out var c) && c != own) yield return c;
    }

    /// <summary>The samples a generous body reaches from sample <paramref name="k"/> across a strip of thin walking ground: into
    /// the strip at a triangle beside or under the sample, through it while no solid stands at a strip triangle's centre, and out
    /// to the samples of each triangle the strip meets, each leg clear of solids.</summary>
    IEnumerable<(int Sample, int Strip)> Bridged(int k, AccessPass pass, bool unread, Footing ok)
    {
        foreach (var id in StripsAt(k))
        {
            var exits = ExitsOf(id, pass, unread, ok);
            if (exits.Count == 0 || !Enters(k, id, pass, unread)) continue;
            foreach (var n in exits) if (n != k) yield return (n, id);
        }
    }

    /// <summary>Whether a body steps from sample <paramref name="k"/> into strip <paramref name="id"/>: to the centre of a triangle
    /// of the strip under the sample or beside its own triangle (joined triangles know each other, so those are read off the
    /// sample's triangle and not looked for along the strip).</summary>
    bool Enters(int k, int id, AccessPass pass, bool unread)
    {
        var s = _samples[k];
        foreach (var t in _adj![s.Tri].Append(s.Tri))
            if (_comp!.TryGetValue(t, out var c) && c == id && _stored[t].Centroid is var to
                && Body(pass).StepsUp(MathF.Abs(to.Z - s.P.Z)) && !StoppersOn(s.P, to, pass, null, unread).Any()) return true;
        return false;
    }

    readonly Dictionary<(int Strip, AccessPass Pass, bool Unread), IReadOnlyList<int>> _exits = new();

    /// <summary>The samples a body of this pass steps out to from strip <paramref name="id"/>, in the strip's own order; none when
    /// a solid stands at the centre of one of its triangles. They depend on the strip alone, so they are worked out once for all
    /// the samples beside it.</summary>
    IReadOnlyList<int> ExitsOf(int id, AccessPass pass, bool unread, Footing ok)
    {
        if (_exits.TryGetValue((id, pass, unread), out var hit)) return hit;
        StripExitsBuilt++;
        var (tris, edges) = _comps![id];
        var res = new List<int>(); var seen = new HashSet<int>();
        if (!tris.Any(t => StoppersAt(_stored[t].Centroid, pass, null, unread).Any()))
            foreach (var (thin, other) in edges.Concat(tris.Select(t => (t, t))))
            {
                if (!_byTri!.TryGetValue(other, out var there)) continue;
                var from = _stored[thin].Centroid;
                foreach (var n in there)
                    if (ok[n] && !seen.Contains(n) && Body(pass).StepsUp(MathF.Abs(_samples[n].P.Z - from.Z)) && !StoppersOn(from, _samples[n].P, pass, null, unread).Any())
                    { seen.Add(n); res.Add(n); }
            }
        return _exits[(id, pass, unread)] = res;
    }

    /// <summary>The narrowest width, in units, a body passes through strip <paramref name="strip"/> from the triangles of
    /// <paramref name="fromTris"/> to those of <paramref name="toTris"/>: twice the largest clearance (distance to the edge of
    /// the walking ground) that can be kept all the way, found on a quarter-unit grid inside the strip. Null, never a number, where the
    /// search does not get through or finds no edge to measure from.</summary>
    public float? StripWidth(int strip, IReadOnlySet<NavGraph.TriRef> fromTris, IReadOnlySet<NavGraph.TriRef> toTris)
    {
        Strips();
        const float g = 0.25f;
        var (tris, _) = _comps![strip];
        // the walking ground's own edge: every triangle side beyond which none of the triangles the strip is joined to goes on (by one navmesh record or
        // a stored link). A copy in a record nothing links to, or a floor over or under it, is no way on and makes no side an inner one
        var joined = new HashSet<NavGraph.TriRef>(tris); var ahead = new Queue<NavGraph.TriRef>(joined);
        while (ahead.TryDequeue(out var t))
            foreach (var o in _adj![t].Concat(_stored[t].Links.Select(l => l.To)))
                if (_stored.TryGetValue(o, out var on) && (o.Mesh == t.Mesh || _stored[t].Links.Any(l => l.To == o) || on.Links.Any(l => l.To == t)) && joined.Add(o)) ahead.Enqueue(o);
        var sides = new Dictionary<(Vector3, Vector3), int>();
        static Vector3 R(Vector3 v) => new(MathF.Round(v.X, 2), MathF.Round(v.Y, 2), MathF.Round(v.Z, 2));
        static bool First(Vector3 a, Vector3 b) => a.X != b.X ? a.X < b.X : a.Y != b.Y ? a.Y < b.Y : a.Z <= b.Z;
        foreach (var n in joined.Select(t => _stored[t]))
            foreach (var (one, two, r) in new[] { (R(n.A), R(n.B), n.C), (R(n.B), R(n.C), n.A), (R(n.C), R(n.A), n.B) })
            {
                var (a, b) = First(one, two) ? (one, two) : (two, one);
                // which side of the edge its triangle lies on: two triangles on one side of it are one over the other, not a way on
                sides[(a, b)] = sides.GetValueOrDefault((a, b)) | ((b.X - a.X) * (r.Y - a.Y) - (b.Y - a.Y) * (r.X - a.X) >= 0 ? 1 : 2);
            }
        var lo = new Vector2(tris.Min(t => MathF.Min(_stored[t].A.X, MathF.Min(_stored[t].B.X, _stored[t].C.X))), tris.Min(t => MathF.Min(_stored[t].A.Y, MathF.Min(_stored[t].B.Y, _stored[t].C.Y))));
        var hi = new Vector2(tris.Max(t => MathF.Max(_stored[t].A.X, MathF.Max(_stored[t].B.X, _stored[t].C.X))), tris.Max(t => MathF.Max(_stored[t].A.Y, MathF.Max(_stored[t].B.Y, _stored[t].C.Y))));
        var border = sides.Where(c => c.Value != 3).Select(c => c.Key)
                          .Where(e => MathF.Max(e.Item1.X, e.Item2.X) >= lo.X - 4 * Step && MathF.Min(e.Item1.X, e.Item2.X) <= hi.X + 4 * Step
                                   && MathF.Max(e.Item1.Y, e.Item2.Y) >= lo.Y - 4 * Step && MathF.Min(e.Item1.Y, e.Item2.Y) <= hi.Y + 4 * Step).ToList();
        static float SegDist(Vector2 p, Vector2 a, Vector2 b)
        {
            var d = b - a; float l = d.LengthSquared();
            float t = l <= 0 ? 0 : Math.Clamp(Vector2.Dot(p - a, d) / l, 0, 1);
            return Vector2.Distance(p, a + d * t);
        }
        // an edge ends the ground only where it is at the way's own height, within the step an NPC takes: not one of a floor over or under it
        float up = Body(AccessPass.Generous).StepUp;   // a search window, not a reach
        float EdgeAt(Vector2 p, float z, Vector3 a, Vector3 b)
        {
            Vector2 from = new(a.X, a.Y), d = new Vector2(b.X, b.Y) - from; float l = d.LengthSquared();
            // the part of the edge within that height, in shares of its length, and the point of that part nearest to the way
            float lo = 0, hi = 1, rise = b.Z - a.Z;
            if (MathF.Abs(rise) < 1e-3f) { if (MathF.Abs(a.Z - z) > up) return float.PositiveInfinity; }
            else
            {
                float s = (z - up - a.Z) / rise, t = (z + up - a.Z) / rise;
                lo = MathF.Max(0, MathF.Min(s, t)); hi = MathF.Min(1, MathF.Max(s, t));
                if (lo > hi) return float.PositiveInfinity;
            }
            return Vector2.Distance(p, from + d * (l <= 0 ? 0 : Math.Clamp(Vector2.Dot(p - from, d) / l, lo, hi)));
        }
        // the rise from a place to the next, a spacing on: more than the steepest ground a body stands on has
        const float climb = 2;
        // whether the triangle holds the place, or comes within one spacing of it, at the place's own height
        bool At(Vector2 p, float z, NavGraph.TriRef on, NavGraph.TriRef t)
        {
            if (t != on && Over(on, t)) return false;
            var n = _stored[t];
            if (Inside(n, p.X, p.Y)) return MathF.Abs(HeightIn(t, p.X, p.Y) - z) <= climb;
            foreach (var (a, b) in new[] { (n.A, n.B), (n.B, n.C), (n.C, n.A) })
            {
                Vector2 from = new(a.X, a.Y), d = new Vector2(b.X, b.Y) - from; float l = d.LengthSquared(), share = l <= 0 ? 0 : Math.Clamp(Vector2.Dot(p - from, d) / l, 0, 1);
                if (Vector2.Distance(p, from + d * share) <= g && MathF.Abs(a.Z + (b.Z - a.Z) * share - z) <= climb) return true;
            }
            return false;
        }
        // whether two triangles cover some of the same ground in plan, at whatever heights: no line parts them with less than a hundredth of a unit of overlap,
        // so ones that share only a side or a corner do not. One folded back over the other is no way on from it, however little they lie apart near the
        // fold. Triangles of two navmeshes count only where they share a side: linked navmeshes often overlap without one, and that is a real way on
        bool Over(NavGraph.TriRef one, NavGraph.TriRef two)
        {
            const float slack = 0.01f;
            if (one.Mesh != two.Mesh && Corners(one).Intersect(Corners(two)).Count() < 2) return false;
            Vector2[] a = Plan(one), b = Plan(two);
            return !Apart(a, b) && !Apart(b, a);
            IEnumerable<Vector3> Corners(NavGraph.TriRef t) => [R(_stored[t].A), R(_stored[t].B), R(_stored[t].C)];
            Vector2[] Plan(NavGraph.TriRef t) { var n = _stored[t]; return [new(n.A.X, n.A.Y), new(n.B.X, n.B.Y), new(n.C.X, n.C.Y)]; }
            // one of the first one's sides, or a line square to it, has the two triangles on its two sides
            bool Apart(Vector2[] x, Vector2[] y)
            {
                for (int k = 0; k < 3; k++)
                {
                    var d = x[(k + 1) % 3] - x[k];
                    if (d.LengthSquared() < 1e-6f) continue;
                    var across = Vector2.Normalize(new Vector2(-d.Y, d.X));
                    if (MathF.Min(x.Max(v => Vector2.Dot(v, across)), y.Max(v => Vector2.Dot(v, across))) - MathF.Max(x.Min(v => Vector2.Dot(v, across)), y.Min(v => Vector2.Dot(v, across))) <= slack) return true;
                }
                return false;
            }
        }
        // a place is a square of the grid ON one triangle: where the way passes over itself the same square is two places
        var clear = new Dictionary<(NavGraph.TriRef T, int I, int J), (float Room, float Z)>();
        var start = new List<(NavGraph.TriRef T, int I, int J)>(); var goal = new HashSet<(NavGraph.TriRef T, int I, int J)>();
        foreach (var t in tris)
        {
            var n = _stored[t];
            for (int i = (int)MathF.Floor(MathF.Min(n.A.X, MathF.Min(n.B.X, n.C.X)) / g); i * g <= MathF.Max(n.A.X, MathF.Max(n.B.X, n.C.X)); i++)
                for (int j = (int)MathF.Floor(MathF.Min(n.A.Y, MathF.Min(n.B.Y, n.C.Y)) / g); j * g <= MathF.Max(n.A.Y, MathF.Max(n.B.Y, n.C.Y)); j++)
                {
                    if (!Inside(n, i * g, j * g)) continue;
                    var p = new Vector2(i * g, j * g);
                    float z = HeightIn(t, p.X, p.Y);
                    clear[(t, i, j)] = (border.Select(e => EdgeAt(p, z, e.Item1, e.Item2)).DefaultIfEmpty(float.PositiveInfinity).Min(), z);
                    // it lies at the mouth only where its own triangle, or one joined to it, is the ground come from or gone to
                    if (_adj![t].Append(t).Any(x => fromTris.Contains(x) && At(p, z, t, x))) start.Add((t, i, j));
                    if (_adj![t].Append(t).Any(x => toTris.Contains(x) && At(p, z, t, x))) goal.Add((t, i, j));
                }
        }
        // the triangles a way goes on to from a triangle: those joined to it or round one of its corners, and past any too small to hold a place
        var holds = clear.Keys.Select(k => k.T).ToHashSet();
        var corners = tris.SelectMany(t => new[] { _stored[t].A, _stored[t].B, _stored[t].C }.Select(v => (At: R(v), T: t))).ToLookup(x => x.At, x => x.T);
        var onTo = new Dictionary<NavGraph.TriRef, List<NavGraph.TriRef>>();
        List<NavGraph.TriRef> OnTo(NavGraph.TriRef t)
        {
            if (onTo.TryGetValue(t, out var known)) return known;
            var met = new HashSet<NavGraph.TriRef> { t }; var ways = new Queue<NavGraph.TriRef>(); ways.Enqueue(t);
            while (ways.TryDequeue(out var x))
                foreach (var y in _adj![x].Where(y => _comp!.TryGetValue(y, out int c) && c == strip)
                                          .Concat(new[] { _stored[x].A, _stored[x].B, _stored[x].C }.SelectMany(v => corners[R(v)])))
                    if (met.Add(y) && !holds.Contains(y)) ways.Enqueue(y);
            return onTo[t] = met.Where(y => holds.Contains(y) && (y == t || !Over(t, y))).ToList();
        }
        // the widest path (the largest clearance kept all the way) from the start points to the goal points
        var best = new Dictionary<(NavGraph.TriRef T, int I, int J), float>();
        var q = new PriorityQueue<(NavGraph.TriRef T, int I, int J), float>();
        foreach (var p in start) { best[p] = clear[p].Room; q.Enqueue(p, -clear[p].Room); }
        while (q.TryDequeue(out var p, out var negW))
        {
            float w = -negW;
            if (w < best[p]) continue;
            // the longest move is to the next place aslant, g times the root of 2. If it goes over an edge, one of its two ends is within half of that of the
            // edge. So only where every place keeps more room than that has the search surely gone over none; with less it is not a width
            if (goal.Contains(p)) return float.IsFinite(w) && w > g / MathF.Sqrt(2) ? 2 * w : null;
            foreach (var t in OnTo(p.T))
                for (int di = -1; di <= 1; di++) for (int dj = -1; dj <= 1; dj++)
                {
                    var m = (t, p.I + di, p.J + dj);
                    if (m == p || !clear.TryGetValue(m, out var c) || MathF.Abs(c.Z - clear[p].Z) > climb) continue;
                    float nw = MathF.Min(w, c.Room);
                    if (nw > best.GetValueOrDefault(m, -1)) { best[m] = nw; q.Enqueue(m, -nw); }
                }
        }
        return null;
    }

    /// <summary>One object without a readable model on each way that gets there but for such objects, the shortest way's first; each next way is
    /// looked for with the objects already found walked as walls. One object: every way found passes it. Several: no one of them is on all.</summary>
    public IReadOnlyList<int> UnreadOnTheWays(IReadOnlySet<int> inside, IReadOnlyList<(IReadOnlySet<int> Ground, Vector3 Stand)> ends, int? except)
    {
        var found = new List<int>(); var shut = new HashSet<int>();
        while (UnreadOnTheWay(inside, ends, except, shut) is { } u && shut.Add(u)) found.Add(u);
        return found;
    }

    /// <summary>The first object whose model could not be read that the strict body meets on its way from <paramref name="inside"/> to the ground of
    /// one of <paramref name="ends"/> and from there to where it stands at that same end, walked as if no such object were there; null where even that
    /// walk does not get there, or meets none. A leg to an end that a read solid stops is no way. An object of <paramref name="shut"/> is walked as a wall.</summary>
    int? UnreadOnTheWay(IReadOnlySet<int> inside, IReadOnlyList<(IReadOnlySet<int> Ground, Vector3 Stand)> ends, int? except, IReadOnlySet<int> shut)
    {
        if (inside.Count == 0 || UnreadBounds.Count == 0) return null;
        const AccessPass pass = AccessPass.Strict;
        // the last leg from a sample to its own end: what it meets, or closed where no leg of its own is free of read solids
        int Last(int k)
        {
            var legs = ends.Where(e => e.Ground.Contains(k) && !StoppersOn(_samples[k].P, e.Stand, pass, except, unread: false).Any()).Select(e => Met(_samples[k].P, e.Stand, shut)).ToList();
            return legs.Contains(NoneMet) ? NoneMet : legs.FirstOrDefault(o => o >= 0, ShutMet);
        }
        var ground = ends.SelectMany(e => e.Ground).ToHashSet();
        var on = WalkOnPastUnread(inside, shut);
        for (int i = 0; i < on.Order.Count; i++)
        {
            int k = on.Order[i];
            if (ground.Contains(k) && Last(k) is var last && last != ShutMet) return on.Met[k] >= 0 ? on.Met[k] : last >= 0 ? last : null;
            Expand(on, i);
        }
        return null;
    }

    const int NoneMet = -1, ShutMet = -2;

    /// <summary>The object without a readable model whose bounds the strict body meets on a leg; <see cref="ShutMet"/> where it meets one of <paramref name="shut"/>.</summary>
    int Met(Vector3 a, Vector3 b, IReadOnlySet<int> shut)
    {
        int first = NoneMet;
        foreach (var o in UnreadAlong(a, b, Body(AccessPass.Strict).Radius)) { if (shut.Contains(o)) return ShutMet; if (first < 0) first = o; }
        return first;
    }

    /// <summary>The strict body's walk on from one reach with the objects without a readable model left out, those of <paramref name="shut"/> walked as walls: the samples
    /// in the order they are come to, and the first such object met on the way to each. It asks nothing of a target, so every use with the same reach and the same
    /// walls reads the one walk, each only as far as its own ground.</summary>
    sealed class WalkOn(IReadOnlySet<int> inside, IReadOnlySet<int> shut)
    {
        public readonly IReadOnlySet<int> Shut = shut;
        public readonly int Inside = inside.Count;
        public readonly List<int> Order = [.. inside.Order()];
        public readonly Dictionary<int, int> Met = inside.ToDictionary(k => k, _ => NoneMet);
        public int Expanded;
        public bool Is(IReadOnlySet<int> i, IReadOnlySet<int> s) => s.SetEquals(Shut) && (ReferenceEquals(i, inside) || i.Count == Inside && inside.All(i.Contains));
    }

    readonly List<WalkOn> _walksOn = [];

    WalkOn WalkOnPastUnread(IReadOnlySet<int> inside, IReadOnlySet<int> shut)
    {
        if (Tabled && _walksOn.FirstOrDefault(w => w.Is(inside, shut)) is { } known) return known;
        var walk = new WalkOn(inside, shut.ToHashSet());
        if (Tabled) _walksOn.Add(walk);
        return walk;
    }

    /// <summary>Takes the moves out of the walk's sample <paramref name="i"/>, once. From a sample of the reach itself only a step that meets such an object can lead
    /// out of it: the reach holds every other one.</summary>
    void Expand(WalkOn walk, int i)
    {
        if (i < walk.Expanded) return;
        const AccessPass pass = AccessPass.Strict;
        int k = walk.Order[i];
        var rules = new AccessNpcMoveRules(Body(pass), false, pass, false, !Tabled || GapCrossed(0, pass), Solids);
        var ok = Passable(pass, false);
        bool New(int n) => !walk.Met.ContainsKey(n) && Met(_samples[k].P, _samples[n].P, walk.Shut) is var m && m != ShutMet && (i >= walk.Inside || m != NoneMet);
        foreach (var n in Tabled ? OutOf(k, rules, ok, New) : MovesOf(k, rules, ok))
            if (!walk.Met.ContainsKey(n) && Met(_samples[k].P, _samples[n].P, walk.Shut) is var here && here != ShutMet)
            {
                walk.Met[n] = walk.Met[k] >= 0 ? walk.Met[k] : here;
                walk.Order.Add(n);
            }
        walk.Expanded = i + 1;
    }

    /// <summary>The solids standing on the edge of <paramref name="inside"/> (a reach of this pass): those on a neighbouring sample
    /// the links and the step allow, or across the step to it, the one met most often first.</summary>
    public IEnumerable<int> FrontierSolids(IReadOnlySet<int> inside, AccessPass pass, int? except)
    {
        FrontiersRead++;
        var count = new Dictionary<int, int>();
        foreach (var e in EdgeOf(inside, pass))
        {
            IEnumerable<int> met;
            if (Tabled && (except is null || !Meets(e, pass).Contains(except.Value))) met = e.Stoppers ??= Stoppers(null);
            else met = Stoppers(except);
            foreach (var o in met) count[o] = count.GetValueOrDefault(o) + 1;
            int[] Stoppers(int? x) => [.. StoppersAt(_samples[e.To].P, pass, x, unread: false).Concat(StoppersOn(_samples[e.From].P, _samples[e.To].P, pass, x, unread: false)).Distinct()];
        }
        return count.OrderByDescending(c => c.Value).ThenBy(c => c.Key).Select(c => c.Key);
    }

    /// <summary>How many times the solids on the edge of a reach were gathered.</summary>
    internal int FrontiersRead { get; private set; }

    /// <summary>How many solids had their depth across the way measured (each is measured once and kept).</summary>
    internal int DepthsRead => _depthAcross.Count;

    /// <summary>One step out of a reach that the links and the step allow, with what stands on it (worked out when first asked
    /// for, with nothing left out).</summary>
    sealed class EdgeStep(int from, int to)
    {
        public int From => from;
        public int To => to;
        public HashSet<int>? Parts;
        public int[]? Stoppers;
        public ((int Owner, float Height)? Lowest, bool Known) Room;
    }

    readonly Dictionary<(IReadOnlySet<int>, AccessPass), List<EdgeStep>> _edges = new(EdgeKey.Same);
    sealed class EdgeKey : IEqualityComparer<(IReadOnlySet<int> Reach, AccessPass Pass)>
    {
        public static readonly EdgeKey Same = new();
        public bool Equals((IReadOnlySet<int> Reach, AccessPass Pass) x, (IReadOnlySet<int> Reach, AccessPass Pass) y) => ReferenceEquals(x.Reach, y.Reach) && x.Pass == y.Pass;
        public int GetHashCode((IReadOnlySet<int> Reach, AccessPass Pass) x) => HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(x.Reach), x.Pass);
    }

    /// <summary>The steps from a sample of <paramref name="inside"/> to a neighbouring one outside it that the pass's links and step
    /// allow (once per reach for the room table's reaches, which the uses of a room share).</summary>
    List<EdgeStep> EdgeOf(IReadOnlySet<int> inside, AccessPass pass)
    {
        if (Tabled && _edges.TryGetValue((inside, pass), out var hit)) return hit;
        var edge = new List<EdgeStep>();
        foreach (var k in inside)
            foreach (var n in Neighbours(k))
                if (!inside.Contains(n) && Body(pass).StepsUp(MathF.Abs(_samples[n].P.Z - _samples[k].P.Z)) && MayStep(k, n, pass)) edge.Add(new(k, n));
        return Tabled ? _edges[(inside, pass)] = edge : edge;
    }

    /// <summary>Every reference with a part in the body's space on a step: leaving out any other changes nothing there.</summary>
    HashSet<int> Meets(EdgeStep e, AccessPass pass)
    {
        if (e.Parts is { } known) return known;
        var (a, b) = (_samples[e.From].P, _samples[e.To].P);
        return e.Parts = RunsAlong(a, b, pass).Concat(RunsAt(a, pass)).Concat(RunsAt(b, pass)).SelectMany(r => r.Parts).Select(p => p.Owner).ToHashSet();
    }

    /// <summary>The plugin whose navmesh holds a triangle.</summary>
    public string PluginOf(NavGraph.TriRef tri) => Scene.Navmeshes.First(n => n.Geometry.FormKey == tri.Mesh).Plugin;

    /// <summary>A step between neighbouring samples that the generous pass's links allow and the strict pass's do not, from a
    /// sample in <paramref name="inside"/> to one outside it: where a removed stored link stops the strict pass.</summary>
    public (int From, int To)? UnlinkedStep(IReadOnlySet<int> inside, AccessPass pass)
    {
        var ok = Passable(pass, true);
        foreach (var k in inside.Order())
            foreach (var n in Neighbours(k))
                if (!inside.Contains(n) && ok[n] && !MayMove(_samples[k].Tri, _samples[n].Tri, AccessPass.Strict)
                    && MayMove(_samples[k].Tri, _samples[n].Tri, AccessPass.Generous))
                    return (k, n);
        return null;
    }

    /// <summary>What limits a walk from <paramref name="before"/> to <paramref name="goal"/> that gets there only across strips of thin navmesh
    /// (<paramref name="strips"/>) or only across gaps: along one way the narrowest strip, or the widest gap, and of several ways the one that asks
    /// least of a body. A crossing that leads to other ground and not on to the goal is on no way and is not in it. Null where no such way is found; its <c>Width</c> null where a strip of the way could not be measured.</summary>
    public (float? Width, bool Way)? LimitTo(IReadOnlySet<int> before, IReadOnlySet<int> goal, AccessPass pass, bool strips) =>
        Limit(before, goal, pass, strips, pits: false) is { } l ? (l.Width, true) : null;

    /// <summary>What lies under a break in the navmesh along the units of it with no floor within the step of the way: how many units, how far under the way the next
    /// floor is where there is one (nearest and furthest), on how many units none was found at any depth, and the first object whose
    /// model could not be read and whose stated bounds take in one of those units, at any depth (then nothing is said of the floor).</summary>
    public sealed record PitFloor(int Width, int After, int Missing, float? Nearest, float? Furthest, int NoneAtAll, int? Unread)
    {
        /// <summary>The units where what there is to stand on within the body's step is higher than a floor is looked for (<see cref="FloorField.UpReach"/>):
        /// the top of something that stands there. <c>Low</c> and <c>High</c>: the lowest and highest such top above the way.</summary>
        public int Raised { get; init; }
        public float Low { get; init; } = float.PositiveInfinity;
        public float High { get; init; }
        /// <summary>The units where a solid that is no step for any body stands across the way, whatever is under it, the objects (<c>By</c>), and their lowest and highest top.</summary>
        public int Tall { get; init; }
        public float TallLow { get; init; } = float.PositiveInfinity;
        public float TallHigh { get; init; }
        public IReadOnlyList<int> By { get; init; } = [];
        /// <summary>The step the body of that reading takes, and whether that height itself is one.</summary>
        public float StepLimit { get; init; }
        public bool StepLimitIn { get; init; }
    }

    /// <summary>What a body stands on at a place of its way, the one reading for every rule that asks: the floor there, or, where none is read, the
    /// highest top the body steps up to (<see cref="AccessNpcBody.StepsUp"/> alone says how high; the floor field's own reach only says what is a floor). Null where there is neither.</summary>
    (float Z, bool Raised)? Standing(float x, float y, float z, AccessNpcBody body)
    {
        if (Scene.NpcFloors.Read(x, y, z) is { Found: true } r && body.StepsUp(MathF.Abs(r.FloorZ - z))) return (r.FloorZ, false);
        if (float.IsInfinity(body.StepUp)) return null;   // a step of no measured end is no reason to take a roof for a floor
        var tops = Scene.NpcFloors.SurfacesAt(x, y).Where(s => s.Up && body.StepsUp(MathF.Abs(s.Z - z))).ToList();
        return tops.Count == 0 ? null : (tops[^1].Z, tops[^1].Z - z > Scene.NpcFloors.UpReach);
    }

    /// <summary>The joined shapes that stand in the straight line between two places and are no step for a body of the pass. They are read from the strict body's runs,
    /// which meet every solid, also where the calibration leaves open whether a wall stops the generous one. Whether a shape stands there or hangs is read here alone, over
    /// the whole line: at one place on it the middle of a block shows only its top, and one object may have a part that stands and one that hangs.</summary>
    List<AccessBodyRun> InTheWay(int from, int to, AccessPass pass)
    {
        float feet = MathF.Min(_samples[from].P.Z, _samples[to].P.Z);
        return RunsOver(_samples[from].P, _samples[to].P, AccessPass.Strict, null, 0, pieces: true)
            .Where(r => r.Stops && !Body(AccessPass.Strict).Floats(r.Underside - feet) && !Body(pass).StepsUp(r.Top - feet)).ToList();
    }

    int SolidsInTheWay(int from, int to, AccessPass pass)
    {
        SolidsCounted++;
        return InTheWay(from, to, pass).SelectMany(r => r.Named).Distinct().Count();
    }

    /// <summary>For how many crossings the solids standing in them were counted.</summary>
    internal int SolidsCounted { get; private set; }

    /// <summary>The tops, in the unit round <paramref name="u"/> of the line from <paramref name="a"/> to <paramref name="b"/>, of what stands there and is no step: of the solids
    /// in the column at <paramref name="p"/>, each from its underside to its top whatever triangles its faces are cut into, those that do not hang. An upright sheet has no
    /// column; it stands in the one unit it lies in.</summary>
    IEnumerable<(int Owner, float Z)> TallAt(List<AccessBodyRun> stands, Vector3 a, Vector3 b, float u, Vector3 p, AccessPass pass)
    {
        bool No(float z) => !Body(pass).StepsUp(z - p.Z);
        var owners = stands.SelectMany(r => r.Named).Distinct().ToDictionary(o => Scene.Refs[o].Key);
        foreach (var solid in SolidsAt(p.X, p.Y).Where(s => !Body(AccessPass.Strict).Floats(s.Bottom - p.Z)))
            foreach (var (of, top) in solid.Tops)
                if (No(top) && of is { } key && owners.TryGetValue(key, out int o)) yield return (o, top);
        var along = Vector2.Normalize(new(b.X - a.X, b.Y - a.Y));
        float T(Vector3 v) => Vector2.Dot(new(v.X - a.X, v.Y - a.Y), along);
        foreach (var sheet in stands.SelectMany(r => r.Pieces.GroupBy(x => x.Owner)).Where(g => g.All(x => x.Poly.Max(T) - x.Poly.Min(T) <= 0.01f)))
            if (sheet.Where(x => x.Poly.Min(T) >= u - 0.5f && x.Poly.Min(T) < u + 0.5f).Select(x => x.Poly.Max(v => v.Z)).DefaultIfEmpty(p.Z).Max() is var z && No(z)) yield return (sheet.Key, z);
    }

    /// <summary>The solids at a place, from the lowest: where one lies on or in another the two are one. A top with no underside of its object below it goes all the way down.</summary>
    List<(float Bottom, float Top, List<(Mutagen.Bethesda.Plugins.FormKey? Of, float Z)> Tops)> SolidsAt(float x, float y)
    {
        var each = new List<(float Bottom, float Top, Mutagen.Bethesda.Plugins.FormKey? Of)>();
        foreach (var of in Scene.NpcFloors.SurfacesAt(x, y).GroupBy(s => s.Reference))
        {
            float? under = null;
            foreach (var s in of.OrderBy(s => s.Z).ThenBy(s => s.Up))
                if (!s.Up) under ??= s.Z;
                else { each.Add((under ?? float.NegativeInfinity, s.Z, of.Key)); under = null; }
        }
        var solids = new List<(float Bottom, float Top, List<(Mutagen.Bethesda.Plugins.FormKey? Of, float Z)> Tops)>();
        foreach (var e in each.OrderBy(e => e.Bottom).ThenBy(e => e.Top))
            if (solids.Count > 0 && e.Bottom <= solids[^1].Top + JoinTolerance) { solids[^1].Tops.Add((e.Of, e.Top)); solids[^1] = solids[^1] with { Top = MathF.Max(solids[^1].Top, e.Top) }; }
            else solids.Add((e.Bottom, e.Top, [(e.Of, e.Top)]));
        return solids;
    }

    /// <summary>The breaks on one crossing, in the order a walk meets them: each stretch of the line with no navmesh within the step of it, with the units
    /// of navmesh since the one before (<c>After</c>). A piece of navmesh between two places of the raster parts one break from the next; whether an
    /// NPC could come down on it is not measured. The line is read at every unit, so a length is right to the unit.</summary>
    List<PitFloor> UnderBreak(int from, int to, float step, AccessPass pass)
    {
        var stands = InTheWay(from, to, pass);
        float up = Body(pass).StepUp;
        var over = up == step ? Body(pass) : Body(AccessPass.Strict);   // the body whose step the crossing was found with
        var breaks = new List<PitFloor>(); int since = 0; bool open = false;
        Vector3 a = _samples[from].P, b = _samples[to].P; float len = Vector2.Distance(new(a.X, a.Y), new(b.X, b.Y));
        for (float u = 0.5f; u < len; u += 1)
        {
            var p = Vector3.Lerp(a, b, u / len);
            if (OnNavmesh(p, over)) { open = false; since++; continue; }
            if (!open) { breaks.Add(new(0, breaks.Count == 0 ? 0 : since, 0, null, null, 0, null)); open = true; since = 0; }
            var (width, after, missing, near, far, none, unread) = breaks[^1];
            breaks[^1] = breaks[^1] with { Width = width + 1 };
            if (stands.Count > 0 && TallAt(stands, a, b, u, p, pass).ToList() is { Count: > 0 } tall)
            {
                float top = tall.Max(x => x.Z) - p.Z;
                breaks[^1] = breaks[^1] with { Tall = breaks[^1].Tall + 1, TallLow = MathF.Min(breaks[^1].TallLow, top), TallHigh = MathF.Max(breaks[^1].TallHigh, top), By = [.. breaks[^1].By.Union(tall.Select(x => x.Owner).Order())],
                    StepLimit = up, StepLimitIn = Body(pass).StepsUp(up) };
                continue;
            }
            if (Standing(p.X, p.Y, p.Z, Body(pass)) is { } on)
            {
                if (on.Raised) breaks[^1] = breaks[^1] with { Raised = breaks[^1].Raised + 1, Low = MathF.Min(breaks[^1].Low, on.Z - p.Z), High = MathF.Max(breaks[^1].High, on.Z - p.Z) };
                continue;
            }
            missing++;
            unread ??= UnreadBounds.Where(x => p.X >= x.Min.X && p.X <= x.Max.X && p.Y >= x.Min.Y && p.Y <= x.Max.Y && x.Min.Z <= p.Z + up).Select(x => (int?)x.Ref).FirstOrDefault();
            var under = Scene.NpcFloors.SurfacesAt(p.X, p.Y).Where(s => s.Up && s.Z < p.Z).Select(s => p.Z - s.Z).DefaultIfEmpty(float.PositiveInfinity).Min();
            if (float.IsInfinity(under)) none++; else { near = MathF.Min(near ?? under, under); far = MathF.Max(far ?? under, under); }
            breaks[^1] = breaks[^1] with { Missing = missing, Nearest = near, Furthest = far, NoneAtAll = none, Unread = unread };
        }
        return breaks;
    }

    /// <summary>The same for a walk no crossing over a whole floor takes to the goal: the break on the way whose floor is missing along the most
    /// units, of several ways the one with the least of it. Null where there is no such way, or none of its breaks lacks floor.</summary>
    public IReadOnlyList<PitFloor>? PitTo(IReadOnlySet<int> before, IReadOnlySet<int> goal, AccessPass pass) =>
        Limit(before, goal, pass, strips: false, pits: true) is { Missing: > 0, At: { } at } ? UnderBreak(at.From, at.To, at.Step, pass) : null;

    /// <summary>The breaks of the crossing <see cref="LimitTo"/> finds over a whole floor.</summary>
    public IReadOnlyList<PitFloor>? BreaksTo(IReadOnlySet<int> before, IReadOnlySet<int> goal, AccessPass pass) =>
        Limit(before, goal, pass, strips: false, pits: false) is { At: { } at } ? UnderBreak(at.From, at.To, at.Step, pass) : null;

    (float? Width, float Missing, (int From, int To, float Width, float Step)? At)? Limit(IReadOnlySet<int> before, IReadOnlySet<int> goal, AccessPass pass, bool strips, bool pits)
    {
        // only a place of the goal ends the search with a way: with none in it nothing is searched. From a walk that holds any place the time is asked about once,
        // also where the search would have met no new ground and not have asked; time that would run out during the search stops nothing here, as there is none
        if (goal.Count == 0)
        {
            if (before.Count > 0 && Interrupt?.Invoke() == true) throw new NpcBudgetStop();
            return null;
        }
        var ok = Passable(pass, true);
        var got = new HashSet<int>(before);
        // the crossing that asks least first: the narrowest gap, the widest strip (its width counted down from none at all)
        // of two that ask the same, the one with fewer solids standing in it: a line that only grazes the room's wall is not the way. They are counted when two do ask the same
        var next = new PriorityQueue<(int Land, (int From, int To, float Width, float Step)? At), (float Missing, float Asks, Lazy<int> Solids, int Sample)>(
            Comparer<(float Missing, float Asks, Lazy<int> Solids, int Sample)>.Create((a, b) => a.Missing.CompareTo(b.Missing) is not 0 and var m ? m : a.Asks.CompareTo(b.Asks) is not 0 and var l ? l
                : !ReferenceEquals(a.Solids, b.Solids) && a.Solids.Value.CompareTo(b.Solids.Value) is not 0 and var c ? c : a.Sample.CompareTo(b.Sample)));
        var none = new Lazy<int>(0);
        void From(IReadOnlyCollection<int> ground, float missing, float asks, Lazy<int> solids, (int From, int To, float Width, float Step)? at)
        {
            // a strip that could not be measured is taken last: a way without one says what limits it
            // a floor missing further asks more than any length
            void To(int n, float? width, float gone = 0, int k = -1, float step = 0)
            {
                // the limit is one crossing with its own numbers and place, never the numbers of two
                float own = width is not { } w ? float.PositiveInfinity : strips ? -w : w;
                if (gone > missing || gone == missing && own > asks) next.Enqueue((n, (k, n, width ?? 0, step)), (gone, own, strips ? none : new(() => SolidsInTheWay(k, n, pass)), n));
                else next.Enqueue((n, at), (missing, asks, solids, n));
            }
            if (!strips)
            {
                foreach (var k in ground) foreach (var (n, width, gone, step) in Crossings(k, pass, true, any: pits, pits, n => !got.Contains(n))) To(n, width, gone, k, step);
                return;
            }
            foreach (var strip in ground.SelectMany(k => StripsAt(k).Select(id => (K: k, Id: id))).GroupBy(x => x.Id, x => x.K).OrderBy(x => x.Key))
            {
                var beyond = ExitsOf(strip.Key, pass, true, ok).Where(n => !got.Contains(n)).ToHashSet();
                if (beyond.Count == 0) continue;
                var into = strip.Where(k => Enters(k, strip.Key, pass, true)).Select(k => _samples[k].Tri).ToHashSet();
                while (into.Count > 0 && beyond.Count > 0)
                {
                    // each piece of ground beyond it by itself: it may be wide to one and narrow to another
                    int n = beyond.Min(); var piece = Reach([n], pass, strips: false, gaps: false);
                    var there = beyond.Where(x => x == n || piece.Contains(x)).ToList();
                    beyond.ExceptWith(there);
                    To(n, StripWidth(strip.Key, into, there.Select(x => _samples[x].Tri).ToHashSet()));
                }
            }
        }
        From(before, 0, float.NegativeInfinity, none, null);
        while (next.TryDequeue(out var come, out var limit))
        {
            int land = come.Land;
            if (got.Contains(land)) continue;
            var fresh = Reach([land], pass, strips: strips ? false : null, gaps: false).Append(land).Where(got.Add).ToList();
            if (fresh.Any(goal.Contains)) return (float.IsInfinity(limit.Asks) ? null : MathF.Abs(limit.Asks), limit.Missing, come.At);
            From(fresh, limit.Missing, limit.Asks, limit.Solids, come.At);
        }
        return null;
    }

    IEnumerable<int> Neighbours(int k)
    {
        var s = _samples[k];
        foreach (var (di, dj) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
            if (_at.TryGetValue((s.I + di, s.J + dj), out var l)) foreach (var n in l) yield return n;
    }

    /// <summary>Every sample a body of this pass reaches from <paramref name="from"/>, moving between neighbouring samples on
    /// joined triangles without being stopped, and for the generous pass across strips of thin walking ground. With
    /// <paramref name="unread"/> false the strict pass ignores unread shapes; <paramref name="links"/> joins triangles as
    /// another pass does, <paramref name="strips"/> turns strip crossing on or off and <paramref name="gaps"/> gap crossing
    /// (all three used only to name what stopped a pass).</summary>
    public IReadOnlySet<int> Reach(IEnumerable<int> from, AccessPass pass, bool unread = true, AccessPass? links = null, bool? strips = null, bool gaps = true)
    {
        bool cross = strips ?? pass == AccessPass.Generous;
        var w = _work[pass];
        w.Requests++;
        Requested?.Invoke(pass);
        if (Tabled) return Looked(from as IReadOnlyList<int> ?? from.ToList(), pass, unread, links ?? pass, cross, gaps);
        var starts = from.Distinct().Order().ToList();
        // the uses of a room share their starts: each reach is walked once per ground
        string set = string.Join(",", starts);
        string key = $"{pass}|{unread}|{links}|{cross}|{gaps}|{set}";
        if (_reach.TryGetValue(key, out var hit)) return hit;
        w.Reaches++;
        w.StartSets.Add(set);
        // a reach with no start reaches nothing and costs nothing: no sample's footing is tested for it
        if (starts.Count == 0) return _reach[key] = new HashSet<int>();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var walked = Walk(starts, pass, unread, links, cross, gaps);
        w.Seconds += clock.Elapsed.TotalSeconds;
        return _reach[key] = walked;
    }

    readonly Dictionary<(object Starts, AccessNpcMoveRules Rules), AccessNpcReach> _looked = new();
    readonly HashSet<(string Starts, AccessNpcMoveRules Rules)> _lookedSets = new();

    /// <summary>A reach from the room table: the pieces the starts' own pieces lead to. A start whose own sample no body stands on
    /// is dropped, as a walk drops it.</summary>
    AccessNpcReach Looked(IReadOnlyList<int> from, AccessPass pass, bool unread, AccessPass links, bool cross, bool gaps)
    {
        if (_bare is not null && pass == AccessPass.Generous) return _bare.Looked(from, pass, unread, links, cross, gaps);
        var rules = new AccessNpcMoveRules(Body(pass), unread, links, cross, gaps, Solids);
        // the starts of a room are the same lists use after use (each found once)
        if (_looked.TryGetValue((from, rules), out var hit)) return hit;
        var w = _work[pass];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Strips();
        var table = _moves.Tables.TryGetValue(rules, out var t) ? t : _moves.Tables[rules] = new AccessNpcRoomTable(_samples.Count, _comps!.Count);
        AccessNpcReach reach;
        if (from.Count == 0) reach = table.From([], _ => []);
        else
        {
            var ok = Passable(pass, unread);
            reach = table.From(from.Where(k => ok[k]), node => OutOf(node, rules, ok));
        }
        // the same samples asked for again as another list are the same reach
        var set = string.Join(",", from.Distinct().Order());
        w.StartSets.Add(set);
        if (_lookedSets.Add((set, rules))) w.Reaches++;
        w.Seconds += clock.Elapsed.TotalSeconds;
        return _looked[(from, rules)] = reach;
    }

    /// <summary>The moves out of a node of the room table: a sample's steps to its neighbours, into the strips of thin walking
    /// ground it enters and across gaps; a strip's ways out. The samples led to are those <see cref="MovesOf"/> gives, of the neighbours only those <paramref name="wanted"/> (null: all).</summary>
    int[] OutOf(int node, AccessNpcMoveRules rules, Footing ok, Func<int, bool>? wanted = null)
    {
        var pass = rules.Body.Pass;
        // no box stands in the generous body's way, whoever asks: its moves are those of the room without them
        if (_bare is not null && pass == AccessPass.Generous) { _bare.Strips(); return _bare.OutOf(node, rules, _bare.Passable(pass, rules.Unread), wanted); }
        if (wanted is null && SameMoves(node)) return _asStored!.MovesFrom(node, rules);
        if (node >= _samples.Count) return [.. ExitsOf(node - _samples.Count, pass, rules.Unread, ok)];
        // a place no box is near, nor any place it leads to over a gap, keeps the moves it has in the room without boxes
        if (_bare is not null && wanted is null && !rules.Strips && Bare(pass, _samples[node].P - new Vector3(Step, Step, 0), _samples[node].P + new Vector3(Step, Step, 0)) is not null
            && (!rules.Gaps || _bare.GapsKept(node, pass, rules.Unread).All(n => Bare(pass, _samples[node].P, _samples[n].P) is not null)))
        {
            var its = _bare._moves.Tables.TryGetValue(rules, out var table) ? table : _bare._moves.Tables[rules] = new AccessNpcRoomTable(_samples.Count, _comps!.Count);
            return its.Out(node, k => _bare.OutOf(k, rules, _bare.Passable(pass, rules.Unread)));
        }
        Check(pass);
        var work = _work[pass];
        var s = _samples[node];
        var to = new List<int>(6);
        var key = (rules.Body, rules.Unread, rules.Solids);
        var beside = _moves.Beside.TryGetValue(key, out var known) ? known : _moves.Beside[key] = new sbyte[]?[_samples.Count];
        int[] neighbours = [.. Neighbours(node)];
        sbyte[]? bare = null;
        if (_bare is not null)
        {
            var its = _bare._moves.Beside.TryGetValue(key, out var b) ? b : _bare._moves.Beside[key] = new sbyte[]?[_samples.Count];
            bare = its[node] ??= new sbyte[neighbours.Length];
        }
        bool Along(int at, Vector3 a, Vector3 b)
        {
            if (bare is null) return !StoppersBetween(a, b, pass, null, rules.Unread).Any();
            if (bare[at] == 0) bare[at] = _bare!.StoppersBetween(a, b, pass, null, rules.Unread).Any() ? (sbyte)-1 : (sbyte)1;
            return bare[at] > 0 && !BoxesStopAlong(a, b);
        }
        // the answers of a line that is the same in both grounds are one list, whichever of them asks first
        var clear = beside[node] ??= SameAnswers(node) ? _asStored!.LinesFrom(node, rules.Body, rules.Unread, neighbours.Length) : new sbyte[neighbours.Length];
        for (int at = 0; at < neighbours.Length; at++)
        {
            int n = neighbours[at];
            if (wanted?.Invoke(n) == false || !ok[n]) continue;
            work.Tested();
            var t = _samples[n];
            // both ends are footing already: what is left to test is the line between them
            if (rules.Body.StepsUp(MathF.Abs(t.P.Z - s.P.Z)) && MayStep(node, n, rules.Links)
                && (clear[at] != 0 ? clear[at] : clear[at] = Along(at, s.P, t.P) ? (sbyte)1 : (sbyte)-1) > 0) to.Add(n);
        }
        if (rules.Strips)
        {
            work.Tested();
            foreach (var id in StripsAt(node)) if (ExitsOf(id, pass, rules.Unread, ok).Count > 0 && Enters(node, id, pass, rules.Unread)) to.Add(_samples.Count + id);
        }
        if (rules.Gaps)
        {
            work.Tested();
            foreach (var n in GapsKept(node, pass, rules.Unread)) if (!to.Contains(n)) to.Add(n);
        }
        return to.ToArray();
    }

    /// <summary>Whether a body stands on a sample, and the samples it goes on to from there.</summary>
    internal (bool Stands, int[] To) StepOf(int k, AccessPass pass, bool unread)
    {
        var ok = Passable(pass, unread);
        return (ok[k], [.. OutOf(k, new AccessNpcMoveRules(Body(pass), unread, pass, pass == AccessPass.Generous, true, Solids), ok).Order()]);
    }

    sbyte[] LinesFrom(int node, AccessNpcBody body, bool unread, int neighbours)
    {
        var key = (body, unread, Solids);
        return (_moves.Beside.TryGetValue(key, out var known) ? known : _moves.Beside[key] = new sbyte[]?[_samples.Count])[node] ??= new sbyte[neighbours];
    }

    readonly Dictionary<(int, AccessPass, bool), int[]> _gapsKept = new();
    /// <summary>The places a gap leads to from a sample. A box standing in the room makes no new crossing (it is never floor) and shuts only one the strict body meets it on: of those of the room without boxes, the ones it leaves.</summary>
    IEnumerable<int> GapsKept(int node, AccessPass pass, bool unread)
    {
        if (_bare is not null) return _bare.GapsKept(node, pass, unread).Where(n => Bare(pass, _samples[node].P, _samples[n].P) is not null || Passable(pass, unread)[n] && !StoppersOn(_samples[node].P, _samples[n].P, pass, null, unread).Any());
        if (Scene.UnsettledBoxes.Count == 0) return Gaps(node, pass, unread).Select(x => x.To);
        return _gapsKept.TryGetValue((node, pass, unread), out var had) ? had : _gapsKept[(node, pass, unread)] = [.. Gaps(node, pass, unread).Select(x => x.To)];
    }

    /// <summary>The ground any of several reaches of this ground holds.</summary>
    public IReadOnlySet<int> Union(IReadOnlyCollection<IReadOnlySet<int>> reaches) =>
        reaches.Count == 1 ? reaches.First() : AccessNpcReach.Union(reaches) ?? (IReadOnlySet<int>)reaches.SelectMany(r => r).ToHashSet();

    /// <summary>Roughly how many bytes the room's samples, tables and body tests take (their entries by their sizes; the
    /// scene's own collision and navmesh are not counted).</summary>
    public long HeldBytes => _samples.Count * 40L + _runsAt.Values.Sum(v => 96L + v.Count * 160L) + _moves.Tables.Values.Sum(t => t.HeldBytes) + _moves.BesideBytes + _walksOn.Sum(w => w.Order.Count * 32L) + _reach.Values.Sum(v => v.Count * 16L) + WideMovesHeld.Bytes + WaysHeld.Bytes;

    /// <summary>The pieces, samples grouped and moves kept of the default rules of a pass in this ground's room table.</summary>
    public (int Pieces, int Samples, long Moves) TableSize(AccessPass pass) =>
        _moves.Tables.TryGetValue(new AccessNpcMoveRules(Body(pass), true, pass, pass == AccessPass.Generous, true, Solids), out var t) ? (t.Pieces, t.SamplesGrouped, t.Moves) : default;

    /// <summary>Of the samples of <paramref name="reach"/> (a whole reach of this pass, so no move leaves it), those from which a
    /// body of the pass gets to one of <paramref name="goal"/>, each move taken in its own direction (plan 13.111 ruling 2).</summary>
    public IReadOnlySet<int> LeadingTo(IReadOnlySet<int> reach, IEnumerable<int> goal, AccessPass pass)
    {
        if (reach is AccessNpcReach looked) return looked.Table.LeadingTo(looked, goal);
        var ok = Passable(pass, true);
        var rules = new AccessNpcMoveRules(Body(pass), true, pass, pass == AccessPass.Generous, true, Solids);
        var saved = _moves.Moves.TryGetValue(rules, out var m) ? m : _moves.Moves[rules] = new int[]?[_samples.Count];
        var into = new Dictionary<int, List<int>>();
        foreach (var k in reach)
        {
            Check(pass);
            foreach (var n in SavedMoves ? saved[k] ??= MovesOf(k, rules, ok) : MovesOf(k, rules, ok))
                (into.TryGetValue(n, out var l) ? l : into[n] = new()).Add(k);
        }
        var seen = goal.Where(reach.Contains).ToHashSet();
        var q = new Queue<int>(seen);
        while (q.Count > 0)
            if (into.TryGetValue(q.Dequeue(), out var from)) foreach (var k in from) if (seen.Add(k)) q.Enqueue(k);
        return seen;
    }

    /// <summary>The search work of each pass on this ground (plan 13.51, 13.54 (1)).</summary>
    public IReadOnlyDictionary<AccessPass, AccessNpcPassWork> Work => _work;
    readonly Dictionary<AccessPass, AccessNpcPassWork> _work = new() { [AccessPass.Strict] = new(), [AccessPass.Generous] = new() };

    /// <summary>Called with the pass each time a reach is asked for (the check counts the uses a reach serves).</summary>
    public Action<AccessPass>? Requested { get; set; }

    /// <summary>Asked at every sample a reach takes from its queue: true stops the reach (the run's budget is reached).</summary>
    public Func<bool>? Interrupt { get; set; }

    /// <summary>Asked at every place a search for what is in the way takes: true stops it. Its own, so that the run's log goes on saying what it is doing.</summary>
    public Func<bool>? InterruptNaming { get; set; }

    void Check(AccessPass pass)
    {
        _work[pass].SamplesExpanded++;
        if (Interrupt?.Invoke() == true) throw new NpcBudgetStop();
    }

    /// <summary>Whether a gap in the walking ground of <paramref name="width"/> units over an intact floor is crossed in this
    /// pass (npc.walking-ground-gap): while the row is open the strict pass crosses none and the generous pass any.</summary>
    bool GapCrossed(float width, AccessPass pass)
    {
        var b = _cal.ForVerdict(AccessBehaviours.NpcWalkingGroundGap).Band;
        var (end, inclusive) = pass == AccessPass.Strict ? (b.Strict, b.StrictInclusive) : (b.Generous, b.GenerousInclusive);
        if (end is not { } e) return pass == AccessPass.Generous;
        return inclusive ? width <= e : width < e;
    }

    /// <summary>The gaps a body of this pass steps across from sample <paramref name="k"/>: from a sample at the edge of the
    /// walking ground, straight on along the raster in the direction the walking ground ends, over an intact floor (a floor
    /// within the step of the walking ground at every unit not on navmesh) to the first sample beyond, with no solid on the
    /// way. Each comes with the gap's width: the units of that line not over navmesh within the step of it. Navmesh further over
    /// or under the line is another floor's: it neither narrows the gap nor stands for a floor there.</summary>
    public IEnumerable<(int To, float Width)> Gaps(int k, AccessPass pass, bool unread, bool any = false) =>
        Crossings(k, pass, unread, any, pits: false).Select(x => (x.To, x.Width));

    /// <summary>The same, and with <paramref name="pits"/> also those over a missing floor, each with the units of it that have none (used only
    /// to name what stops a walk: no body crosses there). <c>Step</c> is the height within which navmesh, floor and landing were looked for.
    /// Only the crossings to places <paramref name="wanted"/> (null: all): a place that is not wanted ends the line as ever, and the line to it is not measured.</summary>
    IEnumerable<(int To, float Width, float Missing, float Step)> Crossings(int k, AccessPass pass, bool unread, bool any, bool pits, Func<int, bool>? wanted = null)
    {
        var s = _samples[k];
        var ok = Passable(pass, unread);
        // a wider step takes other ground for "beside it" and "the first beyond": the generous body also takes every crossing the
        // strict body's step finds, so it never misses one of them
        var seen = new HashSet<int>();
        // <c>body</c> says what is come down on; <c>step</c> tells which body the crossing was found with
        foreach (var (body, step) in new[] { Body(pass), Body(AccessPass.Strict) }.DistinctBy(b => b.StepUp).Select(b => (b, b.StepUp)))
        foreach (var (di, dj) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
        {
            // the next place beside it ends the search only where the navmesh leads on to it: a cut can lie between the two
            if (_at.TryGetValue((s.I + di, s.J + dj), out var next) && next.Any(n => body.StepsUp(MathF.Abs(_samples[n].P.Z - s.P.Z)) && MayStep(k, n, pass))) continue;
            for (int m = 1; ; m++)
            {
                var cell = (s.I + di * m, s.J + dj * m);
                float cx = _minX + (cell.Item1 + 0.5f) * Step, cy = _minY + (cell.Item2 + 0.5f) * Step;
                // every navmesh record that holds the place beyond is come down on: each leads on by its own links
                var land = _at.TryGetValue(cell, out var there) ? there.Where(n => body.StepsUp(MathF.Abs(_samples[n].P.Z - s.P.Z))).ToList() : [];
                foreach (int n in land)
                {
                    if (wanted?.Invoke(n) == false || !ok[n]) continue;
                    var t = _samples[n];
                    var (width, missing) = Under(k, n, pass, body, pits);
                    if ((pits || missing == 0) && width > 0 && (any || GapCrossed(width, pass)) && !StoppersOn(s.P, t.P, pass, null, unread).Any() && seen.Add(n)) yield return (n, width, missing, step);
                }
                if (land.Count > 0) break;
                // nothing beyond the raster's last square, or no floor under the gap: no crossing this way
                if (cx < _minX - Step || cy < _minY - Step || cx > _maxX + Step || cy > _maxY + Step) break;
                if (!pits && Standing(cx, cy, s.P.Z, Body(pass)) is null) break;
            }
        }
    }

    /// <summary>The units of the straight line between two samples that are not over navmesh within the step of <paramref name="body"/>, and those of them with nothing under them to stand on; without <paramref name="pits"/> it is read up to
    /// the first of these. Each line is read once: the search for what limits a walk comes back to it for every use, and a ground made from another takes it from there where no solid that is not the same stands by it.</summary>
    (float Width, float Missing) Under(int k, int n, AccessPass pass, AccessNpcBody body, bool pits)
    {
        if (_under.TryGetValue((k, n, pass, body.StepUp, pits), out var known)) return known;
        Vector3 a = _samples[k].P, b = _samples[n].P;
        if (SameLine(a, b)) return _under[(k, n, pass, body.StepUp, pits)] = _asStored!.Under(k, n, pass, body, pits);
        float width = 0, missing = 0, len = Vector2.Distance(new(a.X, a.Y), new(b.X, b.Y));
        for (float u = 0.5f; u < len; u += 1)
        {
            var p = Vector3.Lerp(a, b, u / len);
            if (OnNavmesh(p, body)) continue;
            width += 1;
            if (Standing(p.X, p.Y, p.Z, Body(pass)) is null) { missing += 1; if (!pits) break; }
        }
        return _under[(k, n, pass, body.StepUp, pits)] = (width, missing);
    }
    readonly Dictionary<(int From, int To, AccessPass Pass, float Step, bool Pits), (float Width, float Missing)> _under = new();

    /// <summary>Every crossing out of a sample, over a missing floor too.</summary>
    internal IReadOnlyList<(int To, float Width, float Missing, float Step)> OverBreaks(int k, AccessPass pass) => [.. Crossings(k, pass, true, any: true, pits: true)];

    /// <summary>Whether a straight gap of any width leads on from a sample: the calibration's band of widths speaks for it.</summary>
    bool StraightGap(int k, AccessPass pass) => Gaps(k, pass, true, any: true).Any();

    /// <summary>Whether a body of this pass that covers <paramref name="reach"/> would come to a place of <paramref name="use"/> only over floor
    /// with no navmesh: no navmesh joins the two, whatever stands on it, no straight crossing of a measured width leads out of the reach,
    /// and the open floor, with no solid on the way, does. The rest of the navmesh it comes to on the way is walked as usual.</summary>
    public bool FloorWithoutNavmesh(IReadOnlySet<int> reach, IReadOnlySet<int> use, AccessPass pass)
    {
        var adj = Adjacent();
        var tris = reach.Select(k => _samples[k].Tri).ToHashSet();
        var next = new Queue<NavGraph.TriRef>(tris);
        while (next.Count > 0) if (adj.TryGetValue(next.Dequeue(), out var beside)) foreach (var n in beside) if (tris.Add(n)) next.Enqueue(n);
        if (use.Any(k => tris.Contains(_samples[k].Tri))) return false;
        if (_cal.ForVerdict(AccessBehaviours.NpcWalkingGroundGap).Band.Generous is not null && reach.Any(k => StraightGap(k, pass))) return false;
        var ok = Passable(pass, true);
        var got = new HashSet<int>(reach); var open = new HashSet<(int, int, int)>();
        var q = new Queue<(int I, int J, Vector3 P)>(reach.Select(k => (_samples[k].I, _samples[k].J, _samples[k].P)));
        while (q.Count > 0)
        {
            Check(pass);
            var (i, j, p) = q.Dequeue();
            foreach (var (di, dj) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
            {
                var cell = (i + di, j + dj);
                float x = _minX + (cell.Item1 + 0.5f) * Step, y = _minY + (cell.Item2 + 0.5f) * Step;
                if (x < _minX - Step || y < _minY - Step || x > _maxX + Step || y > _maxY + Step) continue;
                var here = _at.TryGetValue(cell, out var there) ? there.Where(n => Body(pass).StepsUp(MathF.Abs(_samples[n].P.Z - p.Z))).ToList() : [];
                foreach (int land in here)
                {
                    if (got.Contains(land) || !ok[land] || !FloorAlong(p, _samples[land].P, Body(pass)) || StoppersOn(p, _samples[land].P, pass, null, true).Any()) continue;
                    foreach (var n in Reach([land], pass)) if (got.Add(n)) { if (use.Contains(n)) return true; q.Enqueue((_samples[n].I, _samples[n].J, _samples[n].P)); }
                }
                if (here.Count > 0) continue;
                if (Standing(x, y, p.Z, Body(pass)) is not { } floor) continue;
                var to = new Vector3(x, y, floor.Z);
                // a place counts as come to only over a way nothing stands in: from another side the way there may be clear
                var known = (cell.Item1, cell.Item2, (int)MathF.Round(to.Z / 8));
                if (open.Contains(known) || !FloorAlong(p, to, Body(pass)) || StoppersOn(p, to, pass, null, true).Any()) continue;
                open.Add(known);
                q.Enqueue((cell.Item1, cell.Item2, to));
            }
        }
        return false;
    }

    /// <summary>Whether every unit of a straight line has navmesh or a floor within the step of it: a pit narrower than the raster lies between two of its places.</summary>
    bool FloorAlong(Vector3 a, Vector3 b, AccessNpcBody body)
    {
        float len = Vector2.Distance(new(a.X, a.Y), new(b.X, b.Y));
        for (float u = 0.5f; u < len; u += 1)
        {
            var p = Vector3.Lerp(a, b, u / len);
            if (Standing(p.X, p.Y, p.Z, body) is null && !OnNavmesh(p, body)) return false;
        }
        return true;
    }

    readonly Dictionary<string, HashSet<int>> _reach = new(StringComparer.Ordinal);

    HashSet<int> Walk(IReadOnlyList<int> from, AccessPass pass, bool unread, AccessPass? links, bool cross, bool gaps)
    {
        if (!SavedMoves) return WalkTestingEachMove(from, pass, unread, links, cross, gaps);
        var ok = Passable(pass, unread);
        var rules = new AccessNpcMoveRules(Body(pass), unread, links ?? pass, cross, gaps, Solids);
        var saved = _moves.Moves.TryGetValue(rules, out var m) ? m : _moves.Moves[rules] = new int[]?[_samples.Count];
        var seen = new HashSet<int>(); var q = new Queue<int>();
        foreach (var f in from) if (ok[f] && seen.Add(f)) q.Enqueue(f);
        while (q.Count > 0)
        {
            int k = q.Dequeue();
            Check(pass);
            foreach (var n in saved[k] ??= MovesOf(k, rules, ok))
                if (seen.Add(n)) q.Enqueue(n);
        }
        return seen;
    }

    /// <summary>The samples a body moves to from sample <paramref name="k"/> in one step under <paramref name="rules"/>: each
    /// neighbouring sample it may stand on within the step, on a joined triangle, with nothing stopping it on the way; then the
    /// samples across a strip of thin walking ground and across a gap, when the rules cross them. Every test is counted.</summary>
    int[] MovesOf(int k, AccessNpcMoveRules rules, Footing ok)
    {
        var pass = rules.Body.Pass;
        var work = _work[pass];
        string counted = $"{rules.Unread}|{rules.Links}|{rules.Strips}|{rules.Gaps}";
        var s = _samples[k];
        var to = new List<int>();
        foreach (var n in Neighbours(k))
        {
            if (!ok[n]) continue;
            work.Tested(counted, k, n);
            var t = _samples[n];
            if (!rules.Body.StepsUp(MathF.Abs(t.P.Z - s.P.Z))) continue;
            if (!MayStep(k, n, rules.Links)) continue;
            if (StoppersOn(s.P, t.P, pass, null, rules.Unread).Any()) continue;
            to.Add(n);
        }
        if (rules.Strips)
        {
            work.Tested(counted, k, AccessNpcPassWork.StripMoves);
            foreach (var (n, _) in Bridged(k, pass, rules.Unread, ok)) to.Add(n);
        }
        if (rules.Gaps)
        {
            work.Tested(counted, k, AccessNpcPassWork.GapMoves);
            foreach (var (n, _) in Gaps(k, pass, rules.Unread)) to.Add(n);
        }
        return to.Distinct().ToArray();
    }

    HashSet<int> WalkTestingEachMove(IReadOnlyList<int> from, AccessPass pass, bool unread, AccessPass? links, bool cross, bool gaps)
    {
        var ok = Passable(pass, unread);
        var body = Body(pass);
        var work = _work[pass];
        string rules = $"{unread}|{links}|{cross}|{gaps}";
        var seen = new HashSet<int>(); var q = new Queue<int>();
        foreach (var f in from) if (ok[f] && seen.Add(f)) q.Enqueue(f);
        while (q.Count > 0)
        {
            int k = q.Dequeue(); var s = _samples[k];
            Check(pass);
            foreach (var n in Neighbours(k))
            {
                if (seen.Contains(n) || !ok[n]) continue;
                work.Tested(rules, k, n);
                var t = _samples[n];
                if (!body.StepsUp(MathF.Abs(t.P.Z - s.P.Z))) continue;
                if (!MayStep(k, n, links ?? pass)) continue;
                if (StoppersOn(s.P, t.P, pass, null, unread).Any()) continue;
                seen.Add(n); q.Enqueue(n);
            }
            if (cross)
            {
                work.Tested(rules, k, AccessNpcPassWork.StripMoves);
                foreach (var (n, _) in Bridged(k, pass, unread, ok))
                    if (seen.Add(n)) q.Enqueue(n);
            }
            if (gaps)
            {
                work.Tested(rules, k, AccessNpcPassWork.GapMoves);
                foreach (var (n, _) in Gaps(k, pass, unread))
                    if (seen.Add(n)) q.Enqueue(n);
            }
        }
        return seen;
    }

    /// <summary>The samples a start at <paramref name="p"/> stands on in one pass (plan 13.17 (2): starts are local): those
    /// of the navmesh triangles under it (<see cref="StartPlaces"/>) with a clear line from <paramref name="p"/>. Off every triangle
    /// the strict pass has no start; the generous pass takes the samples within one raster square, again by a clear line.</summary>
    /// <summary>Whether a stored navmesh triangle lies under <paramref name="p"/> near its height (walking ground underfoot),
    /// whether or not the raster put a sample in it (turn 7 ruling 4: a strip narrower than a raster square is still navmesh).</summary>
    public bool GroundUnder(Vector3 p) => Underfoot(p).Tris.Count > 0;

    /// <summary>The navmesh over or under <paramref name="p"/> at any height, nearest to its height first: how far over it lies (under it where negative)
    /// and whose record it is. Two where one lies as far over the place as another under it; none where no triangle holds the point in plan.</summary>
    public IReadOnlyList<(float Over, string Plugin)> NavmeshOverOrUnder(Vector3 p)
    {
        var holds = _stored.Keys.Where(t => Inside(_stored[t], p.X, p.Y)).Select(t => (T: t, Over: HeightIn(t, p.X, p.Y) - p.Z))
            .OrderBy(x => MathF.Abs(x.Over)).ThenBy(x => x.T.Mesh.ToString(), StringComparer.Ordinal).ThenBy(x => x.T.Index).ToList();
        if (holds.Count == 0) return [];
        var near = holds[0]; int other = holds.FindIndex(x => MathF.Abs(x.Over + near.Over) < 0.01f && x.Over * near.Over < 0);
        return other < 0 ? [(near.Over, PluginOf(near.T))] : [(near.Over, PluginOf(near.T)), (holds[other].Over, PluginOf(holds[other].T))];
    }

    /// <summary>The navmesh triangles a body at <paramref name="p"/> stands on, one list for every question about a start there (plan 13.232): every
    /// stored triangle that holds the point in plan at the height of the one nearest to it, within four raster squares. Two records that hold the
    /// same triangle are both in it; neither is picked by the order they are read in, and nothing links them. Where one floor lies as far above the
    /// point as another below it, both are in it and <c>Apart</c> is the distance between them: which of the two a body there stands on is not known.</summary>
    (IReadOnlyList<NavGraph.TriRef> Tris, float Height, float? Apart) Underfoot(Vector3 p)
    {
        var under = (Tabled ? TrianglesUnder(p) : _stored.Keys.Where(t => Inside(_stored[t], p.X, p.Y))).Select(t => (T: t, Z: HeightIn(t, p.X, p.Y))).Where(x => MathF.Abs(x.Z - p.Z) <= Step * 4).ToList();
        if (under.Count == 0) return ([], 0, null);
        float at = under.OrderBy(x => MathF.Abs(x.Z - p.Z)).ThenBy(x => x.Z).First().Z;
        float over = 2 * p.Z - at;   // the height as far on the other side of the point
        bool tie = over - at >= SameHeight && under.Any(x => MathF.Abs(x.Z - over) < 0.01f);
        return ([.. under.Where(x => MathF.Abs(x.Z - at) < SameHeight || tie && MathF.Abs(x.Z - over) < SameHeight).Select(x => x.T).OrderBy(t => t.Mesh.ToString(), StringComparer.Ordinal).ThenBy(t => t.Index)], at, tie ? over - at : null);
    }

    /// <summary>How far apart the two floors are that <paramref name="p"/> lies halfway between; null where one floor is the nearest.</summary>
    public float? FloorsApart(Vector3 p) => Underfoot(p).Apart;

    /// <summary>Two heights nearer than this are one floor.</summary>
    const float SameHeight = 0.5f;

    float HeightIn(NavGraph.TriRef t, float x, float y) { var n = _stored[t]; return RouteConnectivity.HeightAt(V(n.A), V(n.B), V(n.C), x, y) ?? n.Centroid.Z; }

    /// <summary>The samples a start at <paramref name="p"/> is judged by: those of every triangle underfoot, near its height, in the raster's order.</summary>
    public IReadOnlyList<int> StartPlaces(Vector3 p) =>
        [.. Underfoot(p).Tris.SelectMany(SamplesOf).Where(k => MathF.Abs(_samples[k].P.Z - p.Z) <= Step * 4).Order()];

    /// <summary>How wide the navmesh is where <paramref name="p"/> stands: the shortest straight line across it through that point, from edge to edge
    /// over whatever triangles it is made of, measured in plan at every degree; <see cref="float.PositiveInfinity"/> where no line ends within
    /// <paramref name="most"/> units. Where the ground goes on in more than one way (a ramp that starts over a floor) the farthest counts, whatever order
    /// the triangles are listed in: a width is given only where no way on is wider.</summary>
    public float WidthAt(Vector3 p, float most)
    {
        if (Underfoot(p) is not { Tris.Count: > 0 } foot) return 0;
        var near = _stored.Values.Where(n => MathF.Min(n.A.X, MathF.Min(n.B.X, n.C.X)) <= p.X + most && MathF.Max(n.A.X, MathF.Max(n.B.X, n.C.X)) >= p.X - most
                                          && MathF.Min(n.A.Y, MathF.Min(n.B.Y, n.C.Y)) <= p.Y + most && MathF.Max(n.A.Y, MathF.Max(n.B.Y, n.C.Y)) >= p.Y - most).ToList();
        float width = float.PositiveInfinity;
        for (int degree = 0; degree < 180; degree++)
        {
            var (uy, ux) = MathF.SinCos(degree * MathF.PI / 180);
            float across = Out(1) + Out(-1);
            if (across <= most) width = MathF.Min(width, across);
            float Out(int way)
            {
                // the farthest point of the line over navmesh got to from underfoot, from triangle to triangle where they meet or overlap within a step
                const float touch = 0.05f;
                var cuts = near.Select(n => (N: n, Cut: Along(n, ux * way, uy * way))).Where(x => x.Cut is { To: >= -touch }).Select(x => (x.N, x.Cut!.Value.From, x.Cut.Value.To)).ToList();
                var next = new Queue<(NavGraph.Node N, float From, float To)>(cuts.Where(c => c.From <= touch && MathF.Abs(HeightOn(c.N, 0) - foot.Height) < SameHeight));
                cuts.RemoveAll(next.Contains);
                float far = 0;
                while (next.TryDequeue(out var c))
                {
                    far = MathF.Max(far, c.To);
                    foreach (var o in cuts.Where(o => Meet(c, o)).ToList()) { cuts.Remove(o); next.Enqueue(o); }
                }
                return far;
                bool Meet((NavGraph.Node N, float From, float To) a, (NavGraph.Node N, float From, float To) b)
                {
                    float from = MathF.Max(a.From, b.From), to = MathF.Min(a.To, b.To);
                    return from <= to + touch && (Level(from) || Level(to));
                    bool Level(float d) => MathF.Abs(HeightOn(a.N, d) - HeightOn(b.N, d)) <= Step;
                }
                float HeightOn(NavGraph.Node n, float d) => RouteConnectivity.HeightAt(V(n.A), V(n.B), V(n.C), p.X + ux * way * d, p.Y + uy * way * d) ?? n.Centroid.Z;
            }
        }
        return width;

        (float From, float To)? Along(NavGraph.Node n, float ux, float uy)
        {
            float from = float.NegativeInfinity, to = float.PositiveInfinity;
            float turn = (n.B.X - n.A.X) * (n.C.Y - n.A.Y) - (n.B.Y - n.A.Y) * (n.C.X - n.A.X) >= 0 ? 1 : -1;
            foreach (var (a, b) in new[] { (n.A, n.B), (n.B, n.C), (n.C, n.A) })
            {
                float at = turn * ((b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X)), per = turn * ((b.X - a.X) * uy - (b.Y - a.Y) * ux);
                if (MathF.Abs(per) < 1e-6f) { if (at < -1e-2f) return null; continue; }
                if (per > 0) from = MathF.Max(from, -at / per); else to = MathF.Min(to, -at / per);
            }
            return from <= to ? (from, to) : null;
        }
    }

    /// <summary>Samples from which the walk can end on continuous ground at this particular entry. The
    /// raster supplies possible starts of the last step. No sample has to coincide with the stand or edge.
    /// Body room and the swept move into the furniture are checked separately for the same approach.</summary>
    internal IReadOnlyList<int> GroundToEntry(Vector3 stand, Vector3 edge, AccessPass pass)
    {
        var key = (stand, edge, pass);
        if (Tabled && _entryGround.TryGetValue(key, out var saved)) return saved;
        var body = Body(pass);
        var result = new List<int>();
        // Include the samples round the stand's grid square, even when a small triangle holding it has
        // no sample of its own. Distance alone can never admit a sample on a disconnected island.
        foreach (int k in Near(stand, Step * MathF.Sqrt(2), body.StepUp))
        {
            var sample = _samples[k];
            if (!body.StepsUp(MathF.Abs(sample.P.Z - stand.Z))) continue;
            if (AlongGround(sample.Tri, sample.P, stand, body).Any(t => AlongGround(t, stand, edge, body).Any()))
                result.Add(k);
        }
        return Tabled ? _entryGround[key] = result : result;
    }

    readonly Dictionary<(Vector3 Stand, Vector3 Edge, AccessPass Pass), IReadOnlyList<int>> _entryGround = new();

    /// <summary>The triangles on which the line can finish, following each stored link in its own
    /// direction at the edge it actually crosses. A hole, a different storey or a link elsewhere on
    /// the same pair of triangles cannot fill a missing part of the line.</summary>
    IEnumerable<NavGraph.TriRef> AlongGround(NavGraph.TriRef start, Vector3 from, Vector3 to, AccessNpcBody body, bool step = false)
    {
        var pending = new Queue<(NavGraph.TriRef Tri, double At)>();
        var seen = new HashSet<NavGraph.TriRef>();
        pending.Enqueue((start, 0));
        while (pending.TryDequeue(out var next))
        {
            var (tri, at) = next;
            if (seen.Contains(tri) || !_stored.TryGetValue(tri, out var n)) continue;
            double turn = Side(n.A, n.B, n.C);
            if (turn == 0) continue;
            double lo = 0, hi = 1;
            if (!Clip(n.A, n.B) || !Clip(n.B, n.C) || !Clip(n.C, n.A) || lo > at + 1e-8 || hi < at - 1e-8) continue;
            seen.Add(tri);
            if (hi >= 1)
            {
                if (MathF.Abs(HeightIn(tri, to.X, to.Y) - to.Z) >= SameHeight) continue;
                yield return tri;
                // The sample at the end may be stored on the triangle across the edge.
            }
            // A raster step can change triangles at either endpoint, but still crosses only
            // one ordinary edge in between. A strip of unsampled ground has its own rules.
            // A continuous final approach checks every link along both of its segments.
            if (step && at > 0 && hi < 1) continue;
            var p = Vector3.Lerp(from, to, (float)hi);
            float here = HeightIn(tri, p.X, p.Y);
            foreach (var (other, left, right) in n.Links)
            {
                if (seen.Contains(other) || !_stored.ContainsKey(other)) continue;
                // At a vertex several links may touch the line. Keep each possibility, including a
                // triangle the line only touches at that vertex. A walk never takes a link backwards.
                double a = Side(left, right, from), b = Side(left, right, to);
                if (a != b && Math.Abs(a / (a - b) - hi) > 1e-8 || a == b && a != 0) continue;
                if (!body.StepsUp(MathF.Abs(HeightIn(other, p.X, p.Y) - here))) continue;
                pending.Enqueue((other, hi));
            }

            // Intersect the line parameter with the inward half-plane of each edge. Subtract and
            // multiply in double precision so the shared edge has the same parameter from either face.
            bool Clip(Vector3 a, Vector3 b)
            {
                double f = Side(a, b, from) * Math.Sign(turn), t = Side(a, b, to) * Math.Sign(turn);
                if (f < 0 && t < 0) return false;
                if (f < 0) lo = Math.Max(lo, f / (f - t));
                if (t < 0) hi = Math.Min(hi, f / (f - t));
                return lo <= hi + 1e-8;
            }
        }
    }

    static double Side(Vector3 a, Vector3 b, Vector3 p) =>
        ((double)b.X - a.X) * ((double)p.Y - a.Y) - ((double)b.Y - a.Y) * ((double)p.X - a.X);

    /// <summary>The raster samples of one stored triangle.</summary>
    public IEnumerable<int> SamplesOf(NavGraph.TriRef t)
    {
        if (!Tabled) return EverySample().Where(k => _samples[k].Tri == t);
        Strips();
        return _byTri!.TryGetValue(t, out var l) ? l : [];
    }

    /// <summary>Whether the triangles underfoot hold samples at all, near the height of <paramref name="p"/> or not.</summary>
    public bool AnyPlaceUnderfoot(Vector3 p) => Underfoot(p).Tris.Any(t => SamplesOf(t).Any());

    readonly Dictionary<(Vector3, AccessPass, int), IReadOnlyList<int>> _starts = new();
    readonly Dictionary<(FormKey, Vector3, AccessPass, int), IReadOnlyList<int>> _beforeDoor = new();

    /// <summary>How many places' samples were found (each once, whatever the number of uses that ask).</summary>
    internal int StartsFound { get; private set; }

    public IReadOnlyList<int> StartAt(Vector3 p, AccessPass pass, int? except = null) => StartOf(p, pass, except);

    readonly Dictionary<Vector3, bool> _stands = new();
    /// <summary>Whether the generous body stands on any of the samples found for a start at <paramref name="p"/>; asked once per place.</summary>
    public bool StandsAt(Vector3 p, IReadOnlyList<int> samples) =>
        _stands.TryGetValue(p, out var known) ? known : _stands[p] = samples.Any(k => !StoppersAt(_samples[k].P, AccessPass.Generous).Any());

    IReadOnlyList<int> StartOf(Vector3 p, AccessPass pass, int? except)
    {
        if (Tabled && _starts.TryGetValue((p, pass, except ?? -1), out var known)) return known;
        StartsFound++;
        var under = StartPlaces(p);
        IReadOnlyList<int> found;
        if (pass == AccessPass.Strict && FloorsApart(p) is not null) found = [];
        else if (under.Count > 0) found = under.Where(k => Clear(p, _samples[k].P, pass, except)).ToList();
        else if (pass == AccessPass.Strict) found = [];
        else found = Near(p, Step, Step * 4).Where(k => Clear(p, _samples[k].P, pass, except)).ToList();
        return Tabled ? _starts[(p, pass, except ?? -1)] = found : found;
    }

    Dictionary<(int, int), List<NavGraph.TriRef>>? _trisNear;
    /// <summary>The stored triangles that hold a point in plan, through a grid of the triangles' bounds.</summary>
    IEnumerable<NavGraph.TriRef> TrianglesUnder(Vector3 p)
    {
        const float cell = 128;
        static int C(float v) => (int)MathF.Floor(v / cell);
        if (_trisNear is null)
        {
            _trisNear = new();
            foreach (var (t, n) in _stored)
            {
                // Inside takes a point a little beyond an edge: one raster square covers what its tolerance can reach
                float lx = MathF.Min(n.A.X, MathF.Min(n.B.X, n.C.X)) - Step, hx = MathF.Max(n.A.X, MathF.Max(n.B.X, n.C.X)) + Step;
                float ly = MathF.Min(n.A.Y, MathF.Min(n.B.Y, n.C.Y)) - Step, hy = MathF.Max(n.A.Y, MathF.Max(n.B.Y, n.C.Y)) + Step;
                for (int x = C(lx); x <= C(hx); x++) for (int y = C(ly); y <= C(hy); y++) (_trisNear.TryGetValue((x, y), out var l) ? l : _trisNear[(x, y)] = new()).Add(t);
            }
        }
        return _trisNear.TryGetValue((C(p.X), C(p.Y)), out var near) ? near.Where(t => Inside(_stored[t], p.X, p.Y)) : [];
    }

    /// <summary>The samples of walking ground within <paramref name="band"/> of <paramref name="p"/> in plan and within
    /// <paramref name="window"/> of its height, in the raster's order.</summary>
    public List<int> Near(Vector3 p, float band, float window)
    {
        if (Tabled && float.IsPositiveInfinity(band)) return AtHeight(p.Z, window);
        bool Is(int k) => Vector2.Distance(new(_samples[k].P.X, _samples[k].P.Y), new(p.X, p.Y)) <= band && MathF.Abs(_samples[k].P.Z - p.Z) <= window;
        if (!Tabled || !(band < 64 * Step)) return EverySample().Where(Is).ToList();
        int i0 = (int)MathF.Floor((p.X - band - _minX) / Step) - 1, i1 = (int)MathF.Floor((p.X + band - _minX) / Step) + 1;
        int j0 = (int)MathF.Floor((p.Y - band - _minY) / Step) - 1, j1 = (int)MathF.Floor((p.Y + band - _minY) / Step) + 1;
        var found = new List<int>();
        for (int i = i0; i <= i1; i++) for (int j = j0; j <= j1; j++) if (_at.TryGetValue((i, j), out var l)) foreach (var k in l) if (Is(k)) found.Add(k);
        found.Sort();
        return found;
    }

    (float Z, int K)[]? _byHeight;
    /// <summary>The samples within <paramref name="window"/> of a height, anywhere in the room, in the raster's order.</summary>
    List<int> AtHeight(float z, float window)
    {
        var all = _byHeight ??= [.. _samples.Select((s, k) => (s.P.Z, k)).Order()];
        int lo = 0, hi = all.Length;
        // a hundredth of a unit wider than the window: the exact test below decides
        while (lo < hi) { int m = (lo + hi) / 2; if (all[m].Z < z - window - 0.01f) lo = m + 1; else hi = m; }
        var found = new List<int>();
        for (; lo < all.Length && all[lo].Z <= z + window + 0.01f; lo++) if (MathF.Abs(all[lo].Z - z) <= window) found.Add(all[lo].K);
        found.Sort();
        return found;
    }

    readonly Dictionary<Vector3, List<int>> _nearest = new();
    /// <summary>The walking ground nearest to <paramref name="p"/>: the samples no more than one raster square farther from it
    /// than the nearest one (each place looked for once).</summary>
    public List<int> Nearest(Vector3 p)
    {
        if (_samples.Count == 0) return [];
        if (Tabled && _nearest.TryGetValue(p, out var known)) return known;
        float far = _samples.Min(s => Vector3.Distance(s.P, p)) + Step;
        return _nearest[p] = EverySample().Where(k => Vector3.Distance(_samples[k].P, p) <= far).ToList();
    }

    readonly Dictionary<(Vector3, AccessPass), List<int>> _nearestStanding = new();
    /// <summary>The walking ground nearest to <paramref name="p"/> that a body of this pass stands on, the same way. Ground under
    /// what stands on the place itself is not it: a tall closed box shows only its lid there, and the generous body walks under that.</summary>
    public List<int> NearestStanding(Vector3 p, AccessPass pass)
    {
        if (Tabled && _nearestStanding.TryGetValue((p, pass), out var known)) return known;
        return _nearestStanding[(p, pass)] = NearestOf(ByDistance(p), StandsBeside(p, pass), float.PositiveInfinity);
    }

    /// <summary>Of places in the order of their distance, those <paramref name="stands"/> holds for that lie no more than one raster square farther than the nearest
    /// such one; no place farther than <paramref name="within"/> is asked for.</summary>
    public static List<int> NearestOf(IEnumerable<(int K, float D)> byDistance, Func<int, bool> stands, float within)
    {
        var found = new List<int>(); float far = within;
        foreach (var (k, d) in byDistance)
        {
            if (d > far) break;
            if (!stands(k)) continue;
            if (found.Count == 0) far = MathF.Min(far, d + Step);
            found.Add(k);
        }
        found.Sort();
        return found;
    }

    IEnumerable<(int K, float D)> ByDistance(Vector3 p) =>
        Enumerable.Range(0, _samples.Count).Select(k => (K: k, D: Vector3.Distance(_samples[k].P, p))).OrderBy(x => x.D).ThenBy(x => x.K);

    /// <summary>Whether a body of this pass stands on a sample, and not under what stands on <paramref name="p"/> itself.</summary>
    Func<int, bool> StandsBeside(Vector3 p, AccessPass pass)
    {
        var stands = Passable(pass, unread: true);
        var covers = CoversAt(p);
        return k => stands[k] && !(covers.Count > 0 && StoppersAt(_samples[k].P, AccessPass.Strict).Any(covers.Contains));
    }

    readonly Dictionary<Vector3, HashSet<int>> _coversAt = new();
    /// <summary>What stands on <paramref name="p"/> itself: one answer for both bodies, each place looked for once.</summary>
    HashSet<int> CoversAt(Vector3 p)
    {
        if (Tabled && _coversAt.TryGetValue(p, out var known)) return known;
        PlacesLookedAbove++;
        return _coversAt[p] = StandingAt(p, [.. StartPlaces(p).Select(k => _samples[k].P)]).ToHashSet();
    }

    /// <summary>How often what stands on a place itself was looked for, to leave the ground under it out (<see cref="StandsBeside"/>).</summary>
    public int PlacesLookedAbove { get; private set; }

    /// <summary>How many places <see cref="AssumedLanding"/> asked the strict body's footing for (not every body test: what stands on the place itself is looked for apart).</summary>
    public int LandingPlacesTried { get; private set; }

    readonly Dictionary<Vector3, List<int>> _landingStrict = new();
    /// <summary>The one piece of walking ground an NPC is taken to come to from <paramref name="p"/>, a place it does not stand on itself: the ground
    /// nearest to it that the generous body stands on, for both bodies. <c>Agreed</c>: the strict body stands on some of it too. Where it does
    /// not, its own nearest ground is another place, so which of the two the NPC comes to is not known. It is assumed either way, never measured:
    /// a walk from it may keep a way open and proves none.</summary>
    public (IReadOnlyList<int> Ground, bool Agreed) AssumedLanding(Vector3 p, AccessPass pass)
    {
        var ground = NearestStanding(p, AccessPass.Generous);
        if (ground.Count == 0) return ([], true);
        if (!Tabled || !_landingStrict.TryGetValue(p, out var strict))
        {
            // the strict body's own nearest ground matters only where it is this ground, so no place farther out than this ground is tried:
            // a nearer one still decides, and what was found is kept as this landing's answer, never as the strict body's nearest ground
            float far = ground.Max(k => Vector3.Distance(_samples[k].P, p));
            var stands = StandsBeside(p, AccessPass.Strict);
            _landingStrict[p] = strict = ground.Intersect(NearestOf(ByDistance(p), k => { LandingPlacesTried++; return stands(k); }, far)).ToList();
        }
        return (pass == AccessPass.Strict ? strict : ground, strict.Count > 0);
    }

    /// <summary>Whether <paramref name="reach"/> holds walking ground within <paramref name="band"/> of <paramref name="p"/> in plan and
    /// within <paramref name="window"/> of its height. With no bound in plan the pieces answer it by their heights.</summary>
    public bool Reaches(IReadOnlySet<int> reach, Vector3 p, float band, float window) =>
        Tabled && float.IsPositiveInfinity(band) && reach is AccessNpcReach r ? r.AtHeight(p.Z, window, _samples) : Near(p, band, window).Any(reach.Contains);

    /// <summary>The walking surface at the exact entry or stand. When surfaces overlap in plan,
    /// stay on the marker's storey and prefer the height closest to the selected floor.</summary>
    internal float? EntryHeight(Vector3 p, float marker, float window) =>
        (Tabled ? TrianglesUnder(p) : _stored.Keys.Where(t => Inside(_stored[t], p.X, p.Y)))
        .Select(t => HeightIn(t, p.X, p.Y)).Where(z => MathF.Abs(z - marker) <= window)
        .OrderBy(z => MathF.Abs(z - p.Z)).ThenBy(z => z).Select(z => (float?)z).FirstOrDefault();

    /// <summary>The height of the walking ground nearest <paramref name="p"/> in plan of that within <paramref name="window"/> of the height <paramref name="at"/>
    /// and no farther than <paramref name="within"/> in plan (null: there is none).</summary>
    public float? NearestHeight(Vector2 p, float at, float window, float within)
    {
        float D(int k) => Vector2.Distance(new(_samples[k].P.X, _samples[k].P.Y), p);
        var there = (Tabled ? AtHeight(at, window) : EverySample().Where(k => MathF.Abs(_samples[k].P.Z - at) <= window)).Where(k => D(k) <= within).ToList();
        return there.Count == 0 ? null : _samples[there.MinBy(D)].P.Z;
    }

    /// <summary>How far <paramref name="p"/> is in plan from the navmesh itself, of each triangle the part within <paramref name="window"/> of the
    /// height <paramref name="at"/> (0: over it; null: there is none). The looked-at spots are up to half a square's diagonal farther.</summary>
    public float? PlanDistance(Vector2 p, float at, float window)
    {
        float? best = null;
        foreach (var n in _stored.Values)
        {
            // a slope is cut to the heights asked about before its nearest place is looked for: its nearest place can lie outside them and a place farther along it not
            var part = Cut(Cut([n.A, n.B, n.C], 1, at - window), -1, -(at + window));
            if (part.Count == 0) continue;
            float d = float.MaxValue; bool left = true, right = true;
            for (int i = 0; i < part.Count; i++)
            {
                Vector2 from = new(part[i].X, part[i].Y), along = new Vector2(part[(i + 1) % part.Count].X, part[(i + 1) % part.Count].Y) - from, to = p - from;
                float l = along.LengthSquared(), t = l <= 1e-12f ? 0 : Math.Clamp(Vector2.Dot(to, along) / l, 0, 1), side = along.X * to.Y - along.Y * to.X;
                d = MathF.Min(d, Vector2.Distance(to, along * t));
                left &= side >= 0; right &= side <= 0;
            }
            // on the inner side of every edge the point is over it; on the line of all of them at once it is not
            if (left != right) d = 0;
            if (!(d >= best)) best = d;
        }
        return best;

        // the part of a polygon where way * z is not under least
        static List<Vector3> Cut(List<Vector3> of, float way, float least)
        {
            var kept = new List<Vector3>();
            for (int i = 0; i < of.Count; i++)
            {
                Vector3 a = of[i], b = of[(i + 1) % of.Count]; float ha = way * a.Z - least, hb = way * b.Z - least;
                if (ha >= 0) kept.Add(a);
                if (ha >= 0 != hb >= 0) kept.Add(Vector3.Lerp(a, b, ha / (ha - hb)));
            }
            return kept;
        }
    }

    /// <summary>The height of the walking ground nearest a point in plan (0: the room has none).</summary>
    public float NearestHeight(Vector2 p)
    {
        if (_samples.Count == 0) return 0;
        float D(int k) => Vector2.DistanceSquared(new(_samples[k].P.X, _samples[k].P.Y), p);
        if (Tabled)
        {
            int ci = (int)MathF.Floor((p.X - _minX) / Step), cj = (int)MathF.Floor((p.Y - _minY) / Step), best = -1; float bd = float.MaxValue;
            for (int ring = 0; ring <= 64; ring++)
            {
                // no sample of this ring or a later one is nearer than the ring's inner side (a hundredth of a unit allowed for rounding)
                float inner = MathF.Max(0, (ring - 0.5f) * Step - 0.01f);
                if (best >= 0 && inner * inner > bd) return _samples[best].P.Z;
                for (int i = ci - ring; i <= ci + ring; i++)
                    for (int j = cj - ring; j <= cj + ring; j += i == ci - ring || i == ci + ring || ring == 0 ? 1 : 2 * ring)
                        if (_at.TryGetValue((i, j), out var l)) foreach (var k in l) if (D(k) is var d && (d < bd || d == bd && k < best)) { bd = d; best = k; }
            }
        }
        return _samples[EverySample().MinBy(D)].P.Z;
    }

    ILookup<int, AccessWorldTriangle>? _byOwner;
    internal IEnumerable<AccessWorldTriangle> ContactFaces => Scene.ExcludedForNpcs is null
        ? Scene.Collision.Triangles : Scene.Collision.Triangles.Where(t => !Scene.ExcludesNpc(t));

    /// <summary>A reference's collision triangles available to an NPC, in the scene's order.</summary>
    public IReadOnlyList<AccessWorldTriangle> TrianglesOf(int owner) =>
        Tabled ? [.. (_byOwner ??= ContactFaces.ToLookup(t => t.Owner))[owner]] : ContactFaces.Where(t => t.Owner == owner).ToList();

    /// <summary>The samples in the triangles the navmesh's door table puts before <paramref name="door"/> that have a clear line
    /// to <paramref name="at"/>, the place an actor comes through the door on this side (plan 13.17 (2)).</summary>
    public IReadOnlyList<int> BeforeDoor(FormKey door, Vector3 at, AccessPass pass, int? except = null)
    {
        var key = (door, at, pass, except ?? -1);
        if (Tabled && _beforeDoor.TryGetValue(key, out var known)) return known;
        var found = BeforeDoor(door).Where(k => Clear(at, _samples[k].P, pass, except)).ToList();
        return Tabled ? _beforeDoor[key] = found : found;
    }

    /// <summary>Whether the navmesh's door table names a triangle before <paramref name="door"/> in this room.</summary>
    public bool HasDoorTriangle(FormKey door) => Scene.Navmeshes.Any(n => (n.Geometry.DoorTriangles ?? []).Any(d => d.Door == door));

    /// <summary>The samples of the triangles the navmesh's door table puts before <paramref name="door"/>: where an NPC comes
    /// through it on this side when the far side does not say (no record of the far room could be read).</summary>
    public IReadOnlyList<int> BeforeDoor(FormKey door)
    {
        var tris = Scene.Navmeshes.SelectMany(n => (n.Geometry.DoorTriangles ?? []).Where(d => d.Door == door)
                                                  .Select(d => new NavGraph.TriRef(n.Geometry.FormKey, d.TriangleBeforeDoor))).ToHashSet();
        return Tabled ? tris.SelectMany(SamplesOf).Order().ToList() : EverySample().Where(k => tris.Contains(_samples[k].Tri)).ToList();
    }

    /// <summary>The samples at the places of <paramref name="samples"/> in every navmesh record that holds them: where a walk ends is a place, while
    /// where it goes on to is its own record's links to say.</summary>
    public IReadOnlyList<int> SamePlaces(IReadOnlyList<int> samples) =>
        [.. samples.SelectMany(k => _at[(_samples[k].I, _samples[k].J)].Where(n => MathF.Abs(_samples[n].P.Z - _samples[k].P.Z) < SameHeight)).Distinct().Order()];

    internal bool Clear(Vector3 a, Vector3 b, AccessPass pass, int? except = null) => !StoppersOn(a, b, pass, except).Any();
}

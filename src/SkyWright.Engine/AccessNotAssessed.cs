using System.Globalization;
using System.Text.RegularExpressions;

namespace SkyWright.Engine;

// NOT-ASSESSED REASONS of the access checks (plan 2.7, 11.1, 11.2): a fixed list of codes, each with a template of two parts
// in the modder's words: what this scan established in this load order, with its numbers and names, and the one outcome still
// open with what it depends on. The code is for counting only; the two parts are what a modder reads. A sentence is written
// from its code and named values and is never parsed back: readers keep the code and the values as fields.

/// <summary>Every reason a use can be left not assessed. Adding a reason means adding its template to
/// <see cref="NotAssessedReason.Templates"/> and its measured values to <see cref="NotAssessedReason.MeasuredValues"/>; the
/// contract tests fail on a code without them.</summary>
public enum NotAssessedCode
{
    ShapeUnread,
    ShapeUnboundedInCell,
    /// <summary>The search for the ways into a place stopped after its own continuation (plan 11.2).</summary>
    SearchLimit,
    /// <summary>The check stopped at the run's budget before it finished measuring this use (coordinator, turn 10): the use is
    /// open, never out of reach.</summary>
    RunBudgetReached,
    /// <summary>The use was measured as not settled, and naming why failed.</summary>
    ReasonNotNamed,
    /// <summary>The blame search for one use stopped after its own continuation without a repair (plan 2.8, 11.2).</summary>
    BlameSearchLimit,
    /// <summary>The blame search for one use found only repairs that are not proved, and stopped at its bound on larger combinations.</summary>
    RepairSearchLimit,
    NpcGapUnmeasured,
    RemovedLinkOnly,
    /// <summary>No navmesh joins where the NPC starts to the target's place, and no solid is the reason: the floor between them goes on.</summary>
    NpcNavmeshMissing,
    NpcWallUnmeasured,
    /// <summary>An object that alone stands across the whole of the only way, on whole navmesh: the lab tried no such object of its depth
    /// and make with these NPCs' bodies.</summary>
    NpcWayClosedUnmeasured,
    /// <summary>An object that now stands across a short way over whole navmesh that was open before, with another way left: whether NPCs take
    /// that one was not measured (in the lab they did not walk round a plain box).</summary>
    NpcWayRoundUnmeasured,
    /// <summary>The look for the short ways to a use the walk gets to ended in an error of this check: whether an object stands on one is
    /// not known for that use alone.</summary>
    NpcShortWayUnread,
    /// <summary>There are more short ways to a use the walk gets to than this check looks at: whether an object stands on one is not known.</summary>
    NpcShortWaysTooMany,
    /// <summary>An object on the navmesh as high as the NPC step row leaves open (turn 6 ruling 4).</summary>
    NpcStepUnmeasured,
    /// <summary>An object no higher than the step NPCs were seen to take, whose top is too deep to step across: whether an NPC climbs
    /// onto such a top was not tried.</summary>
    NpcDeepTopUnmeasured,
    /// <summary>A seat that names no side a sitter comes in from, in its record or its model.</summary>
    SeatNamesNoEntrySide,
    /// <summary>A use by the room's NPCs in a room no NPC is placed in and none comes into, and no record names one for.</summary>
    NpcNoStart,
    /// <summary>A new solid object stands on the way on navmesh that is whole, and another way round it remains (plan 13.168, B3):
    /// whether the game leads an NPC the other way is not settled.</summary>
    NpcOtherWayUnmeasured,
    /// <summary>A named NPC who starts in another room and whom no way found through the rooms and doors read brings into the target's
    /// room, before or now: nothing is measured of a walk to the target.</summary>
    NpcRouteNotFound,
    /// <summary>A named NPC placed in a room and switched off there when the room loads: it has no start to measure a walk from, before or
    /// now, and a quest or a script may switch it on later.</summary>
    NpcNotThereAtLoad,
    /// <summary>A named NPC whose placed record says it starts dead: it walks nowhere, unless a script raises it.</summary>
    NpcStartsDead,
    /// <summary>A use named for an actor whose records say it is a creature or a mannequin: the check judges people only.</summary>
    NpcNotAPerson,
    /// <summary>A use named for an actor whose records do not say whether it is a person.</summary>
    NpcKindUnread,
    /// <summary>A named actor that is a person now and was none, or none known, in the earlier setup: no person's walk there to set the loss against.</summary>
    NpcNoPersonBefore,
    /// <summary>Whether a named NPC is there when its room loads rests on an enable chain that could not be read to its end: what it is, is known.</summary>
    NpcPresenceUnread,
    /// <summary>An object floating as low over the navmesh as the NPC floating-wall row leaves open (turn 6 ruling 4).</summary>
    NpcFloatWallUnmeasured,
    /// <summary>A solid over the way stops the strict body and the generous body walks under it (plan 13.39 (2)): how much head
    /// room the game's NPCs need is the row npc.head-room, open or not settled at that height.</summary>
    NpcHeadRoomUnmeasured,
    /// <summary>A solid over the way the generous body walks under, where the NPC's standing height could not be read, so the
    /// head-room row cannot be applied to it (plan 13.39 (2)).</summary>
    NpcHeightUnread,
    /// <summary>A solid over the way the generous body walks under, on the way to a use no NPC is tied to in the records read
    /// (only visitors whom no record names): head room was judged for no one (plan 13.90 (3)).</summary>
    NpcNoneTiedToUse,
    /// <summary>The same where a levelled list picks the NPC and what the list can place was not all read.</summary>
    NpcListUnread,
    /// <summary>The same where the default heights of the load order's playable adults, which every use is judged for at least, are not known.</summary>
    NpcDefaultHeightMissing,
    /// <summary>A use by a room's NPCs where every living actor it speaks for (those in the room when it loads, its owner, whom a package or quest alias names for it; not who comes through a door, whom a link leads there, or who starts dead) is an animal or a monster: this check judges people only. It says nothing of who uses the object: where the records settle that, the outcome is <see cref="AccessOutcomeKind.OnlyCreatures"/>.</summary>
    NpcOnlyCreatures,
    /// <summary>A use by a room's NPCs where the only actor the records tie to it comes from a levelled list that holds no NPC: there is nobody to judge it for.</summary>
    NpcListEmpty,
    NpcNarrowingUnmeasured,
    /// <summary>Of the two bodies an NPC's lies between, the wider one's walk ends on the way and the narrower one's goes on, and no measured kind of obstacle explains it.</summary>
    NpcWalkEndsBetweenBodies,
    NpcNarrowWalkingGroundUnmeasured,
    NpcSeatUseUnmeasured,
    EntryBandUnmeasured,
    LastStretchUnmeasured,
    NavcutUnresolved,
    ClosedDoorOnNpcRoute,
    ReservationUnmeasured,
    PlayerStepUnmeasured,
    PlayerBodyUnmeasured,
    /// <summary>A running jump on the player's way is credited only with positive evidence of its run-up (plan 13.36, 13.52);
    /// here the run-up before it was not measured, so the way is open.</summary>
    RunUpUnmeasured,
    PlayerGapWalkUnmeasured,
    SlopeUnmeasured,
    JumpLimitsUnmeasured,
    DropUnmeasured,
    PickLengthUnmeasured,
    PickLineStopUnmeasured,
    SmallerOpeningsUnresolved,
    LayerUnmeasured,
    LandingUnmeasured,
    /// <summary>The player's way passes a door locked without needing a key (plan 10R.8): the strict pass holds it shut until
    /// the lab measures whether the player gets through.</summary>
    LockedDoorUnmeasured,
    SetupNotIdentified,
    ClimbingModNotCalibrated,
    NoProvenRoot,
    EntranceUnresolved,
    DoorFollowDepth,
    OriginNotFollowed,
    /// <summary>A named actor starts where there is no walking ground (plan 13.23 (2)): whether the game moves it to walking
    /// ground or leaves it standing is not known from the files, so the use is not assessed.</summary>
    NpcStartOffWalkingGround,
    /// <summary>A named actor starts on intact walking ground inside an object (plan 13.28 (2)).</summary>
    NpcStartObstructed,
    /// <summary>Nothing overlaps the body where an NPC starts, and every line from there to the navmesh under it is cut by a solid.</summary>
    NpcStartShutOff,
    /// <summary>A named actor starts on navmesh measured there to be narrower than its body, with nothing over it (turn 7 ruling 4, plan 13.232).</summary>
    NpcStartOnNarrowNavmesh,
    /// <summary>A named actor starts on navmesh that is not narrow there, with nothing over it, and no place this check walks from falls on the
    /// triangle underfoot (plan 13.232): it says nothing of the navmesh's width.</summary>
    NpcStartNoPlace,
    /// <summary>A named actor starts, or a door lets out, as far above one floor of navmesh as below another (plan 13.232, third note): which of the
    /// two the game puts the NPC on is not known, so neither is chosen.</summary>
    NpcStartBetweenFloors,
    /// <summary>A door on a named actor's way brings it out where there is no navmesh (plan 13.28 (3), 13.30 (4)): what the game
    /// does with it there is measured by the lab with 13.23 (2), so the way is open.</summary>
    NpcDoorArrivalOffNavmesh,
    /// <summary>The place an NPC walks to (an idle marker, a reference a package names) stands where there is no navmesh: how
    /// far from its navmesh the game lets an NPC go to use it is not measured (brief S2 turn 12 item 2).</summary>
    NpcUsePointOffWalkingGround,
    /// <summary>The navmesh's own triangle before a load door holds no place an NPC stands on (Codex 18:22 (b)): no other place
    /// is taken for it, so whether an NPC reaches the door is open.</summary>
    NpcDoorTriangleNoPlace,
    /// <summary>An NPC who comes in through a load door reaches a target from which the navmesh's links lead no way back to that
    /// door (Codex 18:21): whether the game walks an NPC back against a one-way link is not measured.</summary>
    NpcWayBackOneWay,
    /// <summary>A named actor's way continues through a door outdoors (plan 13.23 (1)); the outdoor legs of plan 13.9 are not
    /// built yet, so the way is open, never skipped.</summary>
    OutdoorLegUnmeasured,
    /// <summary>A named actor's way continues through a door into a room whose scene could not be read (plan 13.23 (1)).</summary>
    DoorSceneUnread,
    /// <summary>A door on the way is there only if its enable chain says so, and the chain could not be read to its end (a
    /// parent the load order does not place, or a loop): whether the door exists when the room loads is not known.</summary>
    DoorPresenceUnresolved,
    /// <summary>A room larger than the area the scan measures one room in (plan 13.50 (3)): it is refused whole and nothing in
    /// it is judged.</summary>
    SceneTooLarge,
    /// <summary>A way the check follows passes through a room the run was not asked to measure (not among
    /// <see cref="AccessCheckInput.Cells"/>), so it was not read (brief S2 turn 10 item (3)): the way is open, never a loss.</summary>
    RoomNotScanned,
    NavmeshBorderMismatch,
    UndoNotPerformed,
    /// <summary>Undoing the change would leave objects that hang on it without their switch (their enable parent).</summary>
    UndoLeavesObjects,
    /// <summary>A room the use's verdict rests on holds an object of which the records do not decide whether it is there when the room loads: the chain of enable parents it hangs on cannot be read to its end.</summary>
    ObjectPresenceUnread,
    /// <summary>A door that starts open stands on what the use rests on, and where it stands after a load is not settled (<see cref="AccessDoorPoseWords"/>).</summary>
    NpcDoorPositionOpen,
    /// <summary>The use's verdict is not shown to be the same with an invisible box solid as with it absent, and no measured rule says which it is.</summary>
    NpcBoxUnsettled,
    /// <summary>A loss that stands whatever an invisible box is, of which what gives the use back is not shown to be the same with the box solid as with it absent.</summary>
    RepairBoxUnsettled,
    BaselineNotMeasured,
    OutdoorTarget,
    EntrySideSenseUnmeasured,
    /// <summary>The entry a seat's markers allow is blocked in its last stretch and another side of the seat is physically
    /// open (plan 11.6, 11.7): the open side removes the claim of total enclosure and proves nothing else, so the sit stays
    /// open until the calibration row seat.side-opening settles it.</summary>
    SeatOpenSideUnmeasured,
    /// <summary>A reason read from an earlier saved file that does not hold the values this version states (plan 11.1): what
    /// the earlier scan recorded, and what it saved no value for. It never stands for a result the earlier scan did not save.</summary>
    EarlierScanWithoutValues,
    /// <summary>Internal: the stage-S0 stubs' own state, never shown to a modder (<see cref="NotAssessedReason.IsVisible"/>).</summary>
    NotImplemented,
}

/// <summary>One not-assessed reason: its code and the named values its template needs. <see cref="Established"/> and
/// <see cref="StillOpen"/> are the only place the words are made; <see cref="Sentence"/> is the two together.</summary>
public sealed record NotAssessedReason
{
    public NotAssessedCode Code { get; }
    public IReadOnlyDictionary<string, string> Parts { get; }

    /// <summary>The form of <see cref="OtherForms"/> the reason reads in; null for the code's own template.</summary>
    readonly (string Established, string StillOpen)? form;

    /// <summary>Read from a file that does not say, in a way this version can read, how the object of a head-room reason lies to a way to the target: the reason claims no way (<see cref="Earlier"/>).</summary>
    readonly bool earlier;

    /// <summary>Whether what the reason says is read from the records, the target's own markers and the navmesh alone, so that no door makes it false wherever it stands. Set where the reason is made, by what is read for it there; it is neither
    /// saved nor part of what makes two reasons one. A reason that is not marked may hang on a door.</summary>
    internal bool WhereverDoorsStand { get; private init; }
    internal NotAssessedReason HoldsWhereverDoorsStand() => this with { WhereverDoorsStand = true };

    NotAssessedReason(NotAssessedCode code, IReadOnlyDictionary<string, string> parts, (string, string)? form, bool earlier = false)
    { Code = code; Parts = parts; this.form = form; this.earlier = earlier; }

    /// <summary>Make a reason. Each placeholder of the code's template must be given exactly, and nothing else; a value that
    /// is a measured number (<see cref="Numeric"/>) must be a number.</summary>
    public static NotAssessedReason Of(NotAssessedCode code, params (string Name, string Value)[] parts)
    {
        if (!Templates.ContainsKey(code)) throw new ArgumentException($"the not-assessed reason {(int)code} does not exist");
        var dict = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (n, v) in parts)
        {
            if (string.IsNullOrWhiteSpace(v)) throw new ArgumentException($"the not-assessed reason {code} was given an empty {n}");
            if (!dict.TryAdd(n, v)) throw new ArgumentException($"the not-assessed reason {code} was given {n} twice");
            if (Numeric.Contains(n) && !double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
                throw new ArgumentException($"the not-assessed reason {code} needs a number for {n}, and was given '{v}'");
        }
        // how far the NPC gets is said after any reason
        bool far = dict.Remove(ReachedPart, out var reached);
        // how a head-room reason's object was chosen is saved with it and printed nowhere
        string? chosen = null, owner = null;
        // A seat can have two front entries. Preserve the record index of the one measured.
        string? marker = null;
        if (code == NotAssessedCode.EntryBandUnmeasured && dict.Remove("marker", out marker)
            && !int.TryParse(marker, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            throw new ArgumentException("An entry marker must have a non-negative index.");
        var want = Placeholders(code);
        if (HeadRoomCodes.Contains(code))
        {
            dict.Remove(ChosenPart, out chosen); dict.Remove(OwnerPart, out owner); want.Remove(ChosenPart);
            if (dict.TryGetValue("height", out var high) && Height(high) is null)
                throw new ArgumentException($"the not-assessed reason {code} needs a number for height, and was given '{high}'");
            if (!SaysHowItLies(chosen, dict.ContainsKey))
                throw new ArgumentException($"the not-assessed reason {code} does not say how its object was chosen, or was given parts that say otherwise ({chosen ?? "nothing"}: {string.Join(", ", dict.Keys)})");
        }
        // what the records say of a door is saved with the reason and chooses its words
        var door = AccessDoorWords.Take(code, dict);
        // whether it was asked of the place the object is used at, and not of a start
        var used = AccessUsePointWords.Take(code, dict);
        // why a door's position is not settled
        var stands = AccessDoorPoseWords.Take(code, dict);
        if (MeasuredStillOpen.ContainsKey(code) && dict.ContainsKey("passed") && dict.ContainsKey("refused")) { want.Add("passed"); want.Add("refused"); }
        if ((MeasuredStillOpen.ContainsKey(code) || SaidByTheLab.Contains(code)) && dict.ContainsKey(HeldPart)) want.Add(HeldPart);
        if (code == NotAssessedCode.NpcWallUnmeasured && dict.ContainsKey(AtUsePart)) want.Add(AtUsePart);
        (string, string)? form = null;
        if (!want.SetEquals(dict.Keys))
        {
            // another form of the code, chosen by exactly the values it was given
            string[] beside = [HeldPart, "passed", "refused", AtUsePart];
            bool withDetails = (HeadRoomForm.Any(dict.ContainsKey) || dict.ContainsKey("animation") || dict.ContainsKey("floor") || dict.ContainsKey(AtUsePart) || code == NotAssessedCode.EntryBandUnmeasured) && want.Overlaps(beside);
            form = OtherForms.GetValueOrDefault(code, []).Select(f => ((string, string)?)f).FirstOrDefault(f => PlaceholdersOf(f!.Value).SetEquals(withDetails ? dict.Keys.Except(beside) : dict.Keys));
            if (form is null)
                throw new ArgumentException($"the not-assessed reason {code} needs {string.Join(", ", want.Order())}, and was given {string.Join(", ", dict.Keys)}");
        }
        if (door is not null)
        {
            form = AccessDoorWords.Words(code, form ?? Templates[code], door) ?? form;
            foreach (var (n, v) in door) dict.Add(n, v);
        }
        if (stands is { } st)
        {
            form = AccessDoorPoseWords.Words(st.Why, st.Detail);
            dict.Add(AccessDoorPoseWords.Stands, st.Why); if (st.Detail is { } said) dict.Add(AccessDoorPoseWords.Detail, said);
        }
        if (used is not null)
        {
            form = AccessUsePointWords.Words(code, form ?? Templates[code], dict, used);
            dict.Add(AtUsePart, used);
        }
        if (marker is not null)
        {
            var (fact, limit) = form ?? Templates[code];
            form = (fact.Replace("{side} entry", "{side} entry at marker {marker}", StringComparison.Ordinal), limit);
            dict.Add("marker", marker);
        }
        if (far) dict.Add(ReachedPart, reached!);
        if (chosen is not null) dict.Add(ChosenPart, chosen);
        if (owner is not null) dict.Add(OwnerPart, owner);
        return new NotAssessedReason(code, dict, form);
    }

    /// <summary>The part, allowed beside every code, that says how far an NPC followed from another room gets before what the reason names stops it.</summary>
    public const string ReachedPart = "reached";

    /// <summary>The part of a head-room reason that says by which rule its object was chosen (<see cref="AccessNpcGround.HeadRoomChoice"/>): what may be said of the way past it depends on that.
    /// A file saved before the rule was kept lacks it.</summary>
    public const string ChosenPart = "chosen";
    /// <summary>Which way another storey's navmesh lies from the height a seat is used from.</summary>
    public const string Lower = "lower", Higher = "higher";
    /// <summary>The part of a head-room reason that names the faction the target belongs to, for a reader of the file.</summary>
    public const string OwnerPart = "owner";
    /// <summary>The reasons that name an object an NPC may be too tall for.</summary>
    public static readonly IReadOnlySet<NotAssessedCode> HeadRoomCodes = new HashSet<NotAssessedCode>
        { NotAssessedCode.NpcHeadRoomUnmeasured, NotAssessedCode.NpcHeightUnread, NotAssessedCode.NpcNoneTiedToUse, NotAssessedCode.NpcListUnread, NotAssessedCode.NpcDefaultHeightMissing };

    /// <summary>The parts that say how the object of a head-room reason lies to a way to the target.</summary>
    static readonly string[] HowItLies = ["approach", "edge", "starter", "door", "link", "only"];

    /// <summary>Whether <paramref name="chosen"/> is a rule this version knows and the parts that say how the object lies to a way are those that go with it, no fewer and no more.</summary>
    static bool SaysHowItLies(string? chosen, Func<string, bool> has)
    {
        string lies = string.Join(" ", HowItLies.Where(has));
        return chosen switch
        {
            nameof(AccessNpcGround.HeadRoomChoice.OnlyHeadRoom) or nameof(AccessNpcGround.HeadRoomChoice.LastStretch) or nameof(AccessNpcGround.HeadRoomChoice.StartOnWay) or nameof(AccessNpcGround.HeadRoomChoice.OverEveryWay) => lies == "",
            nameof(AccessNpcGround.HeadRoomChoice.LeadsOn) => lies == "approach",
            nameof(AccessNpcGround.HeadRoomChoice.NoRouteShown) => lies == "edge",
            nameof(AccessNpcGround.HeadRoomChoice.AtStart) => lies is "starter link" or "door link" or "door only",
            _ => false,
        };
    }

    /// <summary>The part an <see cref="NotAssessedCode.EarlierScanWithoutValues"/> made of a saved head-room reason without a height carries: the code the file gave it. Where the file holds a part of
    /// that name already, or a longer one with underscores, those stay and this one's name is longer than any of them by an underscore.</summary>
    const string WasPart = "was";

    /// <summary>The longest of <paramref name="names"/> that is <see cref="WasPart"/> with any number of underscores after it.</summary>
    static string? LastWas(IEnumerable<string> names) => names.Where(n => n.StartsWith(WasPart, StringComparison.Ordinal) && n.AsSpan(WasPart.Length).TrimEnd('_').IsEmpty).MaxBy(n => n.Length);

    /// <summary>A height as a sentence says it; null where the text is no number, or one too large to be said.</summary>
    static float? Height(string? text) => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var h) && float.IsFinite(h) ? h : null;

    /// <summary>The head-room code a reason carries in <see cref="WasPart"/>, with the parts the first file held; null where it carries none.</summary>
    static (NotAssessedCode Code, Dictionary<string, string> Parts)? Was(IEnumerable<KeyValuePair<string, string>> parts)
    {
        var held = parts.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        // the longest name of that kind is the one this version wrote, whatever shorter ones the first file held or left out
        if (LastWas(held.Keys) is not { } name || !held.Remove(name, out var value) || !Enum.TryParse<NotAssessedCode>(value, out var code) || !HeadRoomCodes.Contains(code)) return null;
        return (code, held);
    }

    /// <summary>A LEGACY RECOGNISER, for files written before <see cref="OwnerPart"/> was saved (commit 57574e8d): the whole of the actor as the check then wrote a faction that owns the target, "the faction", its editor
    /// id or key, and its key in brackets. Anything before, after or between is no such text. A newer file is read by its owner part and never by this.</summary>
    static readonly Regex LegacyFaction = new(@"^the faction (?<name>[^\s()]+|(?i:[0-9A-F]{6}):(?:(?!\.es[mpl]).)+\.es[mpl]) \((?<key>(?i:[0-9A-F]{6}):(?:(?!\.es[mpl]).)+\.es[mpl])\)\z", RegexOptions.CultureInvariant);

    /// <summary>A head-room reason from a file that does not say how its object lies to a way to the target, or says it in a way this version cannot read: what that scan measured, and that it is not
    /// recorded whether a way passes under the object. Every part the file held is kept as it stands, so that a file written from this one says no more than the first did; the words are decided anew
    /// at every reading. Without a height it is an <see cref="NotAssessedCode.EarlierScanWithoutValues"/>.
    /// Only for results saved without <see cref="ChosenPart"/>, which <see cref="Of"/> no longer lets a check make. It goes, with its fixture, when the head-room rule raises the number of the saved
    /// format: older files are then refused as another version.</summary>
    static NotAssessedReason Earlier(NotAssessedCode code, IReadOnlyDictionary<string, string> parts)
    {
        bool Has(string name) => parts.TryGetValue(name, out var v) && !string.IsNullOrWhiteSpace(v);
        string actor = parts.GetValueOrDefault("actor") ?? "", owner = Has(OwnerPart) ? parts[OwnerPart] : "";
        bool nobody = code == NotAssessedCode.NpcNoneTiedToUse, ownerAlone = owner.Length > 0 ? owner == actor : code == NotAssessedCode.NpcHeightUnread && LegacyFaction.IsMatch(actor);
        // a text that speaks of a faction and is not the one the check wrote: whose height was not read cannot be told from it
        bool unclear = !nobody && !ownerAlone && owner.Length == 0 && actor.Contains("the faction ", StringComparison.OrdinalIgnoreCase);
        bool walk = !nobody && !ownerAlone && !unclear;
        string its = Has("target") ? " {target}" : " The target";   // begins a sentence
        string beside = owner.Length > 0 && !ownerAlone ? its + " [belongs|belong] to {owner}, and that scan did not list its members." : "";
        var kept = new SortedDictionary<string, string>(parts.ToDictionary(p => p.Key, p => p.Value), StringComparer.Ordinal);
        if (Height(parts.GetValueOrDefault("height")) is null)
        {
            kept[LastWas(kept.Keys) is { } last ? last + "_" : WasPart] = code.ToString();
            return new NotAssessedReason(NotAssessedCode.EarlierScanWithoutValues, kept,
                ("The earlier scan recorded that it did not settle the head room under {object} for " + (walk ? "the walk of {actor} to {target}" : "a walk to {target}") + (ownerAlone ? ", which [belongs|belong] to {actor}." : ".") + beside,
                 "It saved no clearance for it, nor how it lies to a route, so it cannot show whether a route to {target} passes under {object} or whether NPCs fit there."), earlier: true);
        }
        string whose = ownerAlone ? its + " [belongs|belong] to {actor}, and that scan did not list its members."
            : unclear ? " Which NPCs use {target} is not clear from what that scan saved."
            : nobody ? " No NPC is tied to {target} in the records it read."
            : code == NotAssessedCode.NpcHeightUnread ? " It could not read the height of {actor} from the load order."
            : code == NotAssessedCode.NpcListUnread ? " Who {actor} is comes from a levelled list." + (Has("why") ? " {why}." : "") : "";
        return new NotAssessedReason(code, kept,
            ((walk ? "For the walk of {actor} to {target}" : "For a walk to {target}") + ", the earlier scan measured {height} units between the navmesh and {object} from {mod}." + whose + beside,
             "It did not record whether a route to {target} passes under {object}."), earlier: true);
    }

    /// <summary>The same reason with how far a followed NPC gets (<see cref="ReachedPart"/>) in place of what it said of that.</summary>
    internal NotAssessedReason WithReached(string reached) => With([.. Parts.Where(p => p.Key != ReachedPart).Select(p => (p.Key, p.Value)), (ReachedPart, reached)]);

    /// <summary>A reason of the same code made from <paramref name="parts"/>. One read from an earlier file goes on claiming no way: made afresh, its parts would be asked again.</summary>
    internal NotAssessedReason With((string Name, string Value)[] parts)
    {
        if (!earlier) return Of(Code, parts);
        var held = parts.ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
        return Code == NotAssessedCode.EarlierScanWithoutValues && Was(held) is { } was ? Earlier(was.Code, was.Parts) : Earlier(Code, held);
    }

    /// <summary>What this scan established, with its numbers and names.</summary>
    public string Established => earlier ? (Parts.TryGetValue(ReachedPart, out var got) ? got + " " : "") + Fill(form!.Value.Established) : Fill((form ?? Templates[Code]).Established) + (Parts.TryGetValue(ReachedPart, out var reached) ? " " + reached : "");
    /// <summary>The one outcome still open and what it depends on.</summary>
    public string StillOpen => earlier ? Fill(form!.Value.StillOpen) : SaidByTheLab.Contains(Code) && Parts.TryGetValue(HeldPart, out var said) ? said : Fill(form is { } f ? f.StillOpen : Parts.ContainsKey("passed") ? MeasuredStillOpen[Code] : Templates[Code].StillOpen);
    /// <summary>Both parts as one <see cref="AccessSentence"/>.</summary>
    public AccessSentence Words => new(Established, StillOpen);
    /// <summary>The sentence a modder reads: the two parts together.</summary>
    public string Sentence => Words.Text;

    /// <summary>The reasons about missing or unlinked navmesh: what is open is the one sentence the calibration row gives, printed as it is.</summary>
    public static readonly IReadOnlySet<NotAssessedCode> SaidByTheLab = new HashSet<NotAssessedCode>
        { NotAssessedCode.NpcGapUnmeasured, NotAssessedCode.RemovedLinkOnly, NotAssessedCode.NpcNavmeshMissing };

    /// <summary>A template's two wordings in square brackets: for one target and for several, "these 2 objects".</summary>
    static readonly Regex OneOrSeveral = new(@"\[([^|\]]+)\|([^\]]+)\]", RegexOptions.CultureInvariant);

    string Fill(string template)
    {
        bool several = Parts.TryGetValue("target", out var target) && target.StartsWith("these ", StringComparison.Ordinal);
        string said = Values(OneOrSeveral.Replace(template, several ? "$2" : "$1"));
        if (several) said = said.Replace($". {target}", $". {char.ToUpperInvariant(target![0])}{target[1..]}", StringComparison.Ordinal);
        // a name keeps its own spelling at the start of a sentence; words of this file's own begin with a capital
        return said.StartsWith("these ", StringComparison.Ordinal) || said.StartsWith("an NPC ", StringComparison.Ordinal) || said.StartsWith("each NPC ", StringComparison.Ordinal) || said.StartsWith("the faction ", StringComparison.Ordinal)
            ? char.ToUpperInvariant(said[0]) + said[1..] : said;
    }

    // head room is saved as it was measured and rounded only in the sentence: 129 u reads apart from the lab's 128 u
    string Values(string template) => Placeholder.Replace(template, m => m.Groups[1].Value == "height" && Code is NotAssessedCode.NpcHeadRoomUnmeasured or NotAssessedCode.NpcHeightUnread or NotAssessedCode.NpcNoneTiedToUse or NotAssessedCode.NpcListUnread or NotAssessedCode.NpcDefaultHeightMissing
        && Height(Parts["height"]) is { } h ? MathF.Round(h).ToString(CultureInfo.InvariantCulture)
        // an NPC with no name of its own is still an NPC to the reader: said by the plugin that adds it, while the part keeps its key
        : earlier && !(Parts.TryGetValue(m.Groups[1].Value, out var held) && !string.IsNullOrWhiteSpace(held)) ? EarlierDefaults.GetValueOrDefault(m.Groups[1].Value, "it")
        : m.Groups[1].Value == "starter" && Mutagen.Bethesda.Plugins.FormKey.TryFactory(Parts["starter"], out var unnamed) ? $"an NPC from {unnamed.ModKey.FileName}" : Parts[m.Groups[1].Value]);

    public bool Equals(NotAssessedReason? other) => other is not null && other.Code == Code && other.Parts.Count == Parts.Count
                                                    // one that claims a way to the target and one that claims none are two
                                                    && other.earlier == earlier && other.form == form
                                                    // one object at one height is one reason, whichever rule chose it for a walk
                                                    && Parts.All(p => other.Parts.TryGetValue(p.Key, out var v) && (v == p.Value || p.Key == ChosenPart));
    public override int GetHashCode() => HashCode.Combine(Code, Sentence);

    /// <summary>What is said of a solid met on a way that also stands where the use is entered.</summary>
    public const string AlsoAtUse = "It is also in the way right where the use is entered. ";

    /// <summary>The one reason two walks give for the same thing, or null where they are two: equal, or the same solid with the same measurements named once as met on a way and once right at the
    /// use, which keeps both. The solid is told apart by its reference, which <c>object</c> holds beside the name, never by the sentence; another measurement of it is another reason.</summary>
    internal static NotAssessedReason? One(NotAssessedReason a, NotAssessedReason b)
    {
        if (a.Equals(b)) return a.WhereverDoorsStand ? b : a;
        if (a.Code != NotAssessedCode.NpcWallUnmeasured || b.Code != a.Code) return null;
        static HashSet<KeyValuePair<string, string>> Measured(NotAssessedReason r) => r.Parts.Where(p => p.Key is not ("met" or AtUsePart)).ToHashSet();
        if (!Measured(a).SetEquals(Measured(b)) || (a.Parts.GetValueOrDefault("met") ?? b.Parts.GetValueOrDefault("met")) is not { } met) return null;
        if (!a.Parts.ContainsKey(AtUsePart) && !b.Parts.ContainsKey(AtUsePart)) return null;
        return Of(a.Code, [.. Measured(a).Select(p => (p.Key, p.Value)), ("met", met.StartsWith(AlsoAtUse, StringComparison.Ordinal) ? met : AlsoAtUse + met), (AtUsePart, AtUse)]);
    }
    public override string ToString() => $"{Code}: {Sentence}";

    static readonly Regex Placeholder = new(@"\{([a-z]+)\}", RegexOptions.CultureInvariant);

    /// <summary>The values a reason of the code is made from: those its sentence prints, and for a head-room reason also how its object was chosen.</summary>
    public static HashSet<string> Placeholders(NotAssessedCode code) => [.. PlaceholdersOf(Templates[code]), .. HeadRoomCodes.Contains(code) ? new[] { ChosenPart } : []];

    static HashSet<string> PlaceholdersOf((string Established, string StillOpen) t) =>
        Placeholder.Matches(t.Established + " " + t.StillOpen).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

    const string OffStart = "Whether {actor} then walks to {target} depends on where the game puts an actor that starts off the navmesh.",
                 OffArrival = "Whether an NPC then gets to {target} depends on where the game puts it.";

    const string Unsized = "The model of {object} from {mod} ({file}) in {place} could not be read ({why}), and {size}, so how far it reaches is not known.";

    /// <summary>The parts of a head-room reason whose height was not measured on a way shown to lead to the target: they say where it was measured and what is not known of the way on.
    /// Without one of them the height is on such a way.</summary>
    static readonly string[] HeadRoomLink = ["approach", "edge", "link", "only"];
    /// <summary>With them, the part that says a faction owns the target: a faction has no body, so what is not known is which NPC comes to use it.</summary>
    static readonly string[] HeadRoomForm = [.. HeadRoomLink, "members"];
    /// <summary>The part that names the one NPC that owns the target and starts elsewhere, where that NPC's height was not read.</summary>
    public const string HolderPart = "holder";
    const string BelongsToOne = " {target} [belongs|belong] to {holder}.";
    /// <summary>Whose the target is and what is not known of them, for a faction and for one NPC alike.</summary>
    static string Belongs(string whom) => $" {{target}} [belongs|belong] to {{{whom}}}, and {{members}}.";
    public static readonly (string, string) MembersNotListed = ("members", "SkyWright didn't read any of its members");
    /// <summary>Before what keeps the members from being known: the height is enough for the tallest playable adult.</summary>
    public const string EnoughForAdults = "that is enough room for any playable adult of default height, but ";
    /// <summary>The object hangs over a step that leads on to the target, but every way past it also needs something besides head room.</summary>
    public static readonly (string, string) OnOneApproach = ("approach", "one possible approach");
    /// <summary>The object hangs where the walk ended, and no way from there to the target was found.</summary>
    public static readonly (string, string) AtTheEdge = ("edge", "at the edge of the area this check's walk reached");
    /// <summary>The only start is the target door's own arrival.</summary>
    public static readonly (string Name, string Value) OnlyItsOwnDoor = ("only", "it measured no walk there");
    /// <summary>Why no way is shown to lead from a start to the target.</summary>
    public const string LinkSideUnknown = "it is not known which side an NPC approaches from",
        LinkLyingSideUnknown = "the approach for lying down depends on how the game reads the entry flags",
        LinkNoSide = "the record and the model of that furniture name no side an NPC approaches from",
        LinkOffNavmesh = "no navmesh was found where that object stands", LinkNoRoom = "no place was found there where an NPC's body fits",
        LinkOutdoors = "the way goes on outdoors, where this check does not follow an NPC", LinkNoStart = "no place was found from which an NPC could set out there", LinkEnds = "every walk this check made from there ended before it";

    /// <summary>The forms of a head-room reason whose way to the target is not shown. <paramref name="also"/> is what else was established, <paramref name="open"/> what is open.</summary>
    static (string, string)[] Unlinked(string also, string open, bool withLinked = false)
    {
        const string height = "The lowest part of {object} from {mod} over an NPC's width is {height} units above the navmesh ", unshown = "This check could not show that the way from there leads to {target}, because {link}.";
        (string, string)[] linked = withLinked ? [(height + "on the way to {target}." + also, open)] : [];
        return [.. linked, (height + "on {approach} to {target}. Something besides head room on that approach is not settled either, so an NPC that gets under {object} may still not get to {target}." + also, open),
                (height + "{edge}. This check could not trace a way from there to {target}." + also, open),
                (height + "where {starter} is placed. " + unshown + also, open),
                (height + "where {door} brings an NPC in. " + unshown + also, open),
                (height + "where {door} brings an NPC in. This check knows of no other start for {target}, so {only}." + also, open)];
    }

    const string WayRoundOpen = "Whether NPCs take the other way was not measured here; in the lab, an NPC whose straight way was closed by a plain box stopped at it and did not walk round it.";

    /// <summary>Further forms of a code, each in the two parts of plan 11.1, for a case the code's own template does not fit;
    /// a reason reads in the form whose placeholders are exactly the values it was given (plan 13.34 (4)).
    /// <see cref="NotAssessedCode.LayerUnmeasured"/> for a surface the player would stand on (no {effect}: what is open is
    /// support); <see cref="NotAssessedCode.PlayerBodyUnmeasured"/> where no opening can be named (what is open is the room the
    /// player's body needs).</summary>
    public static readonly IReadOnlyDictionary<NotAssessedCode, (string Established, string StillOpen)[]> OtherForms = new AccessOnceTable<NotAssessedCode, (string, string)[]>
    {
        [NotAssessedCode.NpcHeadRoomUnmeasured] =
        [
            .. Unlinked("", "Whether {actor}, walking there, can get under {object} depends on how much head room the game's NPCs need; nothing is said here for an NPC that runs there."),
            // the one NPC that owns the target and starts elsewhere needs more room than was shown, alone or beside NPCs of the use: the way is not that NPC's
            .. Unlinked(BelongsToOne, "Whether {holder} can get under {object} if {holder} comes to use {target} depends on how much head room the game's NPCs need; nothing is said here for an NPC that runs there.", withLinked: true),
            .. Unlinked(BelongsToOne, "Whether {actor}, walking there, can get under {object} depends on how much head room the game's NPCs need, and the same goes for {holder} if {holder} comes to use {target}; nothing is said here for an NPC that runs there.", withLinked: true),
            // an NPC, or the tallest playable adult, taller than every body measured
            .. Unlinked(" The head room that {actor} would need is not known, because no walk was measured in the game for a body that tall: the tallest measured was {tallest} times the usual height, and this one is {scale} times.",
            "So whether such an NPC walks under {object} is open.", withLinked: true),
            // an NPC whose body the lab did not measure (AccessSentences.HeadRoomBodyUnmeasured): the nearest it did, that height on another
            // body, or a kind of body never measured
            ("{object} from {mod} is {height} units above the navmesh on {actor}'s way to {target}.",
             "Whether {actor} walks under it is not known, because no NPC of that height was measured in the lab; the nearest in height there were {nearest} (1 is the usual height, race and own height together)."),
            ("{object} from {mod} is {height} units above the navmesh on {actor}'s way to {target}.",
             "Whether {actor} walks under it is not known, because that height, {scale}, was measured in the lab only on an NPC of another race height or own height setting."),
            ("{object} from {mod} is {height} units above the navmesh on {actor}'s way to {target}.",
             "Whether {actor} walks under it is not known, because no {body} was measured in the lab."),
        ],
        [NotAssessedCode.NpcHeightUnread] = [.. Unlinked(" The height of {actor} could not be read from the load order.",
            "Whether {actor}, walking there, can get under {object} depends on how tall {actor} is; nothing is said here for an NPC that runs there."),
            // the target belongs to a faction, alone or beside NPCs whose height was not read
            .. Unlinked(Belongs("actor"),
            "Whether an NPC who comes to use {target} can get under {object} depends on which NPC that is and how much head room it needs; nothing is said here for an NPC that runs there.", withLinked: true),
            .. Unlinked(" The height of {actor} could not be read from the load order." + Belongs("faction"),
            "Whether {actor}, walking there, can get under {object} depends on how tall {actor} is, and for any other NPC who comes to use {target} on which NPC that is; nothing is said here for an NPC that runs there.", withLinked: true),
            // the target belongs to one NPC who starts elsewhere, alone or beside NPCs whose height was not read
            .. Unlinked(Belongs(HolderPart),
            "Whether {holder} can get under {object} if {holder} comes to use {target} depends on how tall {holder} is; nothing is said here for an NPC that runs there.", withLinked: true),
            .. Unlinked(" The height of {actor} could not be read from the load order." + Belongs(HolderPart),
            "Whether {actor}, walking there, can get under {object} depends on how tall {actor} is, and the same goes for {holder} if {holder} comes to use {target}; nothing is said here for an NPC that runs there.", withLinked: true)],
        [NotAssessedCode.NpcNoneTiedToUse] = Unlinked(" This check starts from no NPC for {target}.",
            "Head room was judged for no one, so whether an NPC walks under {object} depends on which NPCs come to use {target}."),
        [NotAssessedCode.NpcDefaultHeightMissing] = Unlinked(" How tall an adult NPC may be is not known, because {unread}.",
            "Whether NPCs walk under {object} depends on that height."),
        [NotAssessedCode.NpcListUnread] = Unlinked(" Who {actor} is comes from a levelled list. {why}.",
            "Whether {actor}, walking there, can get under {object} depends on which NPC the game picks and how tall that one is; nothing is said here for an NPC that runs there."),
        // the records send a person to the object who is not among those the use speaks for: a link or a path leads there
        [NotAssessedCode.NpcOnlyCreatures] = [(
            "{target} [was|were] not judged: the records identify {user} as a user, but the living actors this check starts from (those in the room when it loads, and any owner or actor a package or quest names for [it|them]) are all {kinds}.",
            "No person's way to [it|them] was checked.")],
        // furniture whose only near navmesh is more than a step over or under its markers
        [NotAssessedCode.NpcUsePointOffWalkingGround] = [(
            "There is no navmesh near the furniture marker of {target}, in {place}, at the marker's own height: seen from above, the nearest navmesh is {height} units {way}.",
            "Whether an NPC uses [it|them] from there depends on how far from its navmesh the game lets an NPC go to use [it|them]."), (
            "There is no navmesh near any of the {markers} furniture markers of {target}, in {place}, at the markers' own height: at one of them, seen from above, the nearest navmesh is {height} units {way}.",
            "Whether an NPC uses [it|them] from there depends on how far from its navmesh the game lets an NPC go to use [it|them]."), (
            "There is no navmesh near {count} of the {markers} furniture markers of {target}, in {place}, at the markers' own height: at one of them, seen from above, the nearest navmesh is {height} units {way}.",
            "Whether an NPC uses [it|them] from there depends on how far from its navmesh the game lets an NPC go to use [it|them].")],
        // navmesh lies over or under the place, too far off for an NPC to stand on it there
        [NotAssessedCode.NpcStartOffWalkingGround] = [(
            "{actor} starts at {start}, at a spot with no navmesh {searched} above or below it.",
            OffStart), (
            "The navmesh nearest to where {actor} starts, at {start}, is {distance} units {side} that spot, in {mod}.",
            OffStart), (
            "The navmesh nearest to where {actor} starts, at {start}, lies {distance} units above that spot, in {above}, and as far below it, in {below}.",
            OffStart)],
        [NotAssessedCode.NpcDoorArrivalOffNavmesh] = [(
            "{object} in {place} brings an NPC out at a spot with no navmesh {searched} above or below it.",
            OffArrival), (
            "The navmesh nearest to where {object} brings an NPC out in {place} is {distance} units {side} the arrival, in {mod}.",
            OffArrival), (
            "The navmesh nearest to where {object} brings an NPC out in {place} lies {distance} units above the arrival, in {above}, and as far below it, in {below}.",
            OffArrival)],
        // the bounds lie across the entry of a seat; or there are several ways, each past another such object
        [NotAssessedCode.ShapeUnread] = [(
            "The model of {object} from {mod} ({file}) could not be read ({why}); its bounds lie across the {side} entry of {target}.",
            "Whether an NPC can sit down there depends on the shape of that object."), (
            "Every way to {target} found in this load order passes an object whose model could not be read: {objects}.",
            "Whether one of those ways is open depends on the shapes of those objects.")],
        [NotAssessedCode.NpcNarrowWalkingGroundUnmeasured] = [(
            "The way to {target} crosses thin triangles of the navmesh at {place}, which this check can miss: it looks at one spot every 16 units. How wide the navmesh is there could not be measured: it is too narrow for this check, or it folds or crosses over itself there.",
            "Whether NPCs cross there depends on the game's pathfinding."), (
            // wide enough for a body: the check's own spots are what stops its walk
            "The way to {target} crosses thin triangles of the navmesh at {place}, which this check can miss: it looks at one spot every 16 units. Together they are {across} units wide there, which is room enough for an NPC's body.",
            "Whether NPCs get to {target} that way is not known, because this check could not follow it all the way.")],
        // the start or the target differs from before, or the way was cut before: no earlier way is claimed, and what differs is said
        [NotAssessedCode.NpcWayRoundUnmeasured] = [(
            "{object} stands on a short way over the navmesh to {target}, and another way there is still open; {change}.",
            WayRoundOpen), (
            // an earlier load order in which the use was there only past such an object
            "{then}, {object} stood on a short way over the navmesh to {target}, and another way there was open.",
            "Whether NPCs took the other way then was not measured here; in the lab, an NPC whose straight way was closed by a plain box stopped at it and did not walk round it.")],
        // the floor was read at every unit of the break; a result saved before that was done for the break's own floor has no such part and says nothing of it
        [NotAssessedCode.NpcGapUnmeasured] = [(
            "The navmesh on the way to {target} now has a break at {place}, {width} units long where this check crosses it, and the floor {floor}.",
            "Whether NPCs walk across a break that long depends on the game's pathfinding."), (
            "The navmesh on the way to {target} now has a break at {place}, {width} units long where this check crosses it, and {pit}.",
            OpenPit), (
            "The navmesh on the way to {target} now has a break at {place}, {width} units long where this check crosses it, and {raised}.",
            "Whether NPCs walk across a break that long, over something that high, depends on the game's pathfinding."), (
            "The navmesh on the way to {target} now has a break at {place}, {width} units long where this check crosses it, and {high}.",
            OpenTall), (
            "The navmesh on the way to {target} now has {count} breaks at {place}, one after the other where this check crosses them, {width} units in all. {breaks}.",
            "{open}"), (
            "The navmesh on the way to {target} now has a break at {place}, {width} units long where this check crosses it. The model of {object} from {mod} ({file}) could not be read ({why}); the size its record states takes in part of that break.",
            "Whether there is a floor for NPCs to cross on depends on the shape of that object.")],
        // an object that keeps the walk from its room with no navmesh under it, or with none that could be looked for: not said to stand on any
        [NotAssessedCode.NpcWallUnmeasured] = [(
            "{object} from {mod} reaches into the room this check keeps free for an NPC on the way to {target}; no navmesh was found under the line down its middle.",
            OpenBeside), (
            "{object} from {mod} reaches into the room this check keeps free for an NPC on the way to {target}; how much of the navmesh it stands on could not be measured, because {why}.",
            OpenBeside), (
            "{object} from {mod} stands across {width} units of the navmesh on the way to {target}, and there is navmesh under it. {met}.",
            OpenPast), (
            "{object} from {mod} reaches into the room this check keeps free for an NPC on the way to {target}; no navmesh was found under the line down its middle. {met}.",
            OpenBeside), (
            "{object} from {mod} reaches into the room this check keeps free for an NPC on the way to {target}; how much of the navmesh it stands on could not be measured, because {why}. {met}.",
            OpenBeside)],
        // the same of the load order the use is compared with, which may have the target in another room
        [NotAssessedCode.RoomNotScanned] = [(
            "{setup} has {target} in {place}, which this scan did not read because it is not among the rooms the scan was asked to measure.",
            "Whether {target} [was|were] within reach before depends on what stands in {place} there.")],
        [NotAssessedCode.NpcPresenceUnread] = [(
            "{setup} has {actor} in {start}, but whether {actor} is there when the room loads is not known: that rests on an enable chain that could not be read to its end.",
            "Whether {actor} could get to {target} before depends on that, so its way being cut now is not shown to be a loss.")],
        [NotAssessedCode.NpcNoStart] = [(
            "{setup} has {target} in {place}, where nobody this check judges is placed or comes in through a load door.",
            "Whether anyone could get to {target} before is not known, because that depends on how an NPC gets into {place}, for instance by a script.")],
        [NotAssessedCode.NpcKindUnread] = [(
            "{setup} has {target} in {place}, and which NPCs use [it|them] there could not be read.",
            "Whether anyone could get to {target} before is not known, because that depends on who they are and where they start.")],
        [NotAssessedCode.NpcNavmeshMissing] = [(
            "The navmesh of {place} does not join up on the way to {target}, and how long the break is could not be measured: {why}.",
            "Whether NPCs walk over floor with no navmesh depends on the game's pathfinding.")],
        [NotAssessedCode.ShapeUnboundedInCell] = [(Unsized,
            "NPCs cannot get to {target} now. Whether they got there {then} is not known, because that object could not be read.")],
        [NotAssessedCode.LayerUnmeasured] = [(
            "{object}, on the collision layer {layer}, is the only surface to stand on along the way to {target}.",
            "Whether the player can stand on it depends on what the game lets a player stand on for that kind of collision.")],
        [NotAssessedCode.PlayerBodyUnmeasured] = [(
            "Every way to {target} found in this load order needs room for the player's body.",
            "Whether the player fits along it depends on the size of the player's body in the game.")],
        // A marker for lying down also occurs on other objects. Its animation identifies the action alone.
        [NotAssessedCode.EntrySideSenseUnmeasured] = [(
            "For {target}, {flags}.",
            "The check could not tell which sides an NPC can approach from."), (
            "In {setup}, {flags} for {target}.",
            "The check could not tell which sides an NPC could approach from in that setup."), (
            "For {target}, {entry} and the model names {sides}.",
            "Whether an NPC approaches from there depends on whether the game uses the model's flags and which way it reads them."), (
            "For {target}, {mixed} ({sides}).",
            "Which approaches an NPC can use depends on how the game combines the record and model flags."), (
            "For {target}, the entry flags for {animation} list {sides}.",
            "Whether an NPC can approach from there depends on how the game reads those flags.")],
        [NotAssessedCode.SeatNamesNoEntrySide] = [(
            "For {target}, {entry}.",
            "Whether an NPC can use [it|them] depends on where the game lets the NPC approach in that case.")],
        [NotAssessedCode.EntryBandUnmeasured] = [(
            "For {target}, {entry} and the model gives a {side} entry. The nearest navmesh is {distance} units from that entry.",
            "Whether an NPC can use that approach depends on how the game reads the model's flags and how far the NPC can walk off the navmesh."), (
            "For {target}, {entry} and the model gives a {side} entry. The navmesh runs up to it.",
            "Whether an NPC can use that approach depends on how the game reads the model's flags and whether the NPC can leave the navmesh there."), (
            "For {target}, the nearest navmesh is {distance} units from the {side} entry for {animation}.",
            "Whether an NPC walks that far off its navmesh to lie down depends on the game's pathfinding."), (
            // no distance is given: the navmesh is right there
            "The navmesh runs up to the {side} entry of {target}.",
            "Whether an NPC leaves it there to sit down depends on the game's pathfinding."), (
            "For {target}, the navmesh runs up to the {side} entry for {animation}.",
            "Whether an NPC leaves it there to lie down depends on the game's pathfinding.")],
    };

    /// <summary>The floor of a <see cref="NotAssessedCode.NpcGapUnmeasured"/> whose floor was read at every unit of the break.</summary>
    public const string FloorAllAlong = "is still there all along it";
    public const string OpenBreaks = "Whether NPCs walk across those breaks depends on the game's pathfinding.";
    public const string OpenRaised = "Whether NPCs walk across those breaks, over something that high, depends on the game's pathfinding.";
    const string OpenPast = "Whether NPCs find a way past it depends on how the game steers them round an object their navmesh does not avoid.";

    /// <summary>What is known of a solid named because it stops the walk where the walk first ends on one way toward the use: no walk was made without it.</summary>
    public const string OneWayTried = "This check met it on one way there. It looked at that way with every object in place, so something else could still block it if this one were moved";
    /// <summary>The same of a solid whose record in force is that of the plugin that made the room.</summary>
    public const string OneWayTriedOwn = "It is the room's own: its record is that of the plugin that made the room. " + OneWayTried;

    /// <summary>The same of a solid an earlier scan named: which way it was met on was not saved.</summary>
    public const string EarlierTried = "An earlier scan named it where the walk stopped, and looked at no way with it moved, so something else could still block the way if this one were moved";
    /// <summary>The part that says a solid stands right where the use is entered, or between that place and the ground NPCs get to: kept in the saved result, in no sentence.</summary>
    public const string AtUsePart = "at", AtUse = "the use";

    public const string OpenBeside = "Whether NPCs pass beside it depends on how close to an object the game lets them walk.";
    /// <summary>Why it is not measured what navmesh an object stands on.</summary>
    public const string WhyNoOutline = "its collision has no outline on the ground", WhyTooSmall = "it is smaller than the 1 unit between the places this check looks at";
    public const string OpenTall = "Whether NPCs get past what stands there depends on the game's pathfinding.";
    public const string OpenPit = "Whether NPCs get across depends on what carries them there: this check follows an NPC over a break only where it has read a floor at walking height.";
    public const string OpenShape = "Whether there is a floor for NPCs to cross on depends on the shape of each object that could not be read.";

    /// <summary>Several breaks one after the other on the line this check crosses them on, each with its own length and what lies under it.</summary>
    public static string BreaksSaid(IReadOnlyList<AccessNpcGround.PitFloor> all, Func<int, string> unread, Func<int, string> name)
    {
        static string Units(int n) => n == 1 ? "1 unit" : FormattableString.Invariant($"{n} units");
        return string.Join(". ", all.Select((b, i) => (i == 0 ? "The first is " : $"After {Units(b.After)} of navmesh the next is ") + $"{Units(b.Width)} long, and "
            + (b.Unread is { } r ? $"the model of {unread(r)}; the size its record states takes in part of that break" : PitPart(b, name) is { } part ? part.Item2 : "the floor " + FloorAllAlong)));
    }

    /// <summary>What was found under a break without floor within a step of the way: how far down the next floor is, or that there is none.</summary>
    /// <summary>Beside it, what stands in the break with the height of its top. The part's name chooses the form, so what is still open: a floor that is missing, else a solid higher
    /// than the step, else a top within it. Null where the floor is there all along.</summary>
    public static (string, string)? PitPart(AccessNpcGround.PitFloor b, Func<int, string> name)
    {
        static string Heights(float a, float z) => MathF.Round(a) == MathF.Round(z) ? FormattableString.Invariant($"{MathF.Round(a)}") : FormattableString.Invariant($"{MathF.Round(a)} to {MathF.Round(z)}");
        string Along(int n) => n >= b.Width ? "all of it" : FormattableString.Invariant($"{n} of them");
        var said = new List<string>();
        if (b.Missing > 0) said.Add(Pit(b));
        if (b.Tall > 0)
            said.Add($"along {Along(b.Tall)} {name(b.By[0])}{(b.By.Count == 1 ? " is" : FormattableString.Invariant($" and {b.By.Count - 1} more {(b.By.Count == 2 ? "object" : "objects")} are"))} in the way, with a top {Heights(b.TallLow, b.TallHigh)} units above walking height, where this check takes steps of {(b.StepLimitIn ? "up to" : "less than")} {MathF.Round(b.StepLimit)}");
        if (b.Raised > 0) said.Add($"along {Along(b.Raised)} there is something solid with its top {Heights(b.Low, b.High)} units above walking height");
        if (said.Count == 0) return null;
        if (b.Missing == 0 && b.Tall + b.Raised < b.Width) said.Add("a floor was read along the rest");
        return (b.Missing > 0 ? "pit" : b.Tall > 0 ? "high" : "raised", string.Join("; ", said));
    }

    static string Pit(AccessNpcGround.PitFloor pit)
    {
        string along = pit.Missing >= pit.Width ? "all of it" : FormattableString.Invariant($"{pit.Missing} of them");
        if (pit.Nearest is not { } near) return $"no floor was found along {along}, at any depth";
        string deep = MathF.Round(near) == MathF.Round(pit.Furthest!.Value) ? FormattableString.Invariant($"{MathF.Round(near)}") : FormattableString.Invariant($"{MathF.Round(near)} to {MathF.Round(pit.Furthest.Value)}");
        return $"no floor at walking height was found along {along}; " + (pit.NoneAtAll == 0 ? $"the floor there is {deep} units lower"
            : FormattableString.Invariant($"along {pit.Missing - pit.NoneAtAll} of those there is one {deep} units lower, and along {pit.NoneAtAll} none at any depth"));
    }

    /// <summary>Why no break is measured where the navmesh does not join up.</summary>
    public const string WhyNoStraightWay = "no straight way across the break without something in it was found";

    /// <summary>Why the check cannot place a horizontal approach to this action. A disabled marker, a missing
    /// position and an explicit empty field have different remedies. None proves an NPC was stopped.</summary>
    internal static string? NoEntry(AccessSeatFacts seat)
    {
        if (!seat.ModelRead) return "no model was available to locate an entry";
        if (seat.Markers.Count == 0) return null;
        string Fact(AccessSeatMarker m)
        {
            if (m.Model is null) return "the model has no position for the entry marker in the record";
            if (!m.Enabled) return "the record switches off the entry marker";
            if (m.Record == AccessEntrySides.None)
                return m.Model == AccessEntrySides.None ? "the record explicitly lists no sides and the model names none"
                    : $"the record explicitly lists no sides, while the model names {m.Model}";
            if (m.Record is null && m.Model == AccessEntrySides.None)
                return m.InRecord ? "the record leaves out the entry field and the model names no sides"
                    : "the model names no sides and the record has no matching marker";
            if (m.Allowed == AccessEntrySides.None)
                return m.Record is { } sides ? $"the record rules out every side it names ({sides})"
                    : $"the record rules out every side the model names ({m.Model})";
            if (!seat.Entries.Any(e => e.Index == m.Index)) return "the entry describes a different action";
            return m.Allowed == AccessEntrySides.Up ? "the only entry the flags allow is Up"
                : $"the check has no approach for the entry flags ({m.Allowed})";
        }
        if (seat.Markers.Count == 1) return Fact(seat.Markers[0]);
        return string.Join(". ", seat.Markers.GroupBy(Fact).Select(group =>
            $"at marker{(group.Count() == 1 ? "" : "s")} {string.Join(", ", group.Select(m => m.Index))}, {group.Key}"))
            .Replace(". at marker", ". At marker", StringComparison.Ordinal);
    }

    /// <summary>Only describe the record as missing an entry field where the marker itself exists.</summary>
    internal static string? ModelEntry(AccessSeatMarker m) =>
        m.From != AccessSidesFrom.Model ? null : m.InRecord ? "the record leaves out the entry field" : "the record has no matching marker";

    internal static NotAssessedReason EntrySides(string target, AccessSeatFacts seat)
    {
        var entries = seat.Entries.Select(e => seat.Markers.Single(m => m.Index == e.Index)).ToList();
        string sides = string.Join(", ", entries.Select(e => e.Allowed.ToString()).Distinct());
        var sources = entries.Select(ModelEntry).Distinct().ToList();
        if (sources is [string source])
            return Of(NotAssessedCode.EntrySideSenseUnmeasured, ("target", target), ("sides", sides), ("entry", source));
        if (sources.Any(s => s is not null))
            return Of(NotAssessedCode.EntrySideSenseUnmeasured, ("target", target), ("sides", sides), ("mixed", "the model supplies some or all of the entry flags"));
        return Of(NotAssessedCode.EntrySideSenseUnmeasured, [("target", target), ("sides", sides), .. ForLyingDown(seat.Action)]);
    }

    internal static (string, string)[] ForLyingDown(string action) =>
        action == AccessActions.Lay ? [("animation", "lying down")] : [];

    /// <summary>The placeholders whose value is a measured number (units, a count, degrees).</summary>
    public static readonly IReadOnlySet<string> Numeric = new HashSet<string>(StringComparer.Ordinal)
        { "width", "across", "height", "depth", "distance", "rooms", "doors", "count", "angle", "tried", "changes", "level", "passed", "refused", "seconds" };

    /// <summary>For the reasons about a measured quantity, the second part used when the calibration row holds a measured
    /// bracket (plan 11.1): what the lab saw at each end, {passed} and {refused}, and that the value lies between them. A
    /// reason given both values reads this form; without them it reads the "depends on" form of <see cref="Templates"/>.</summary>
    public static readonly IReadOnlyDictionary<NotAssessedCode, string> MeasuredStillOpen = new AccessOnceTable<NotAssessedCode, string>
    {
        [NotAssessedCode.PlayerBodyUnmeasured] = "In the lab the player passed an opening of {passed} units and was refused at {refused}; {width} lies between them.",
        [NotAssessedCode.PlayerStepUnmeasured] = "In the lab the player walked up a step of {passed} units and was stopped by one of {refused}; {height} lies between them.",
        [NotAssessedCode.SlopeUnmeasured] = "In the lab the player walked up a slope of {passed} degrees and slid back on one of {refused}; {angle} lies between them.",
        [NotAssessedCode.JumpLimitsUnmeasured] = "In the lab the player jumped up {passed} units and fell short of {refused}; {height} lies between them.",
        [NotAssessedCode.DropUnmeasured] = "In the lab the player took no damage from a drop of {passed} units and took damage from one of {refused}; {height} lies between them.",
        [NotAssessedCode.PickLengthUnmeasured] = "In the lab the player could use an object from {passed} units away and not from {refused}; {distance} lies between them.",
        [NotAssessedCode.PlayerGapWalkUnmeasured] = "In the lab the player walked across a gap of {passed} units and fell into one of {refused}; {width} lies between them.",
        [NotAssessedCode.NpcGapUnmeasured] = "In the lab NPCs walked across a navmesh break of {passed} units and stopped at one of {refused}; {width} lies between them.",
        [NotAssessedCode.NpcStepUnmeasured] = "In the lab NPCs walked up a step of {passed} units and were stopped by one of {refused}; {height} lies between them.",
        [NotAssessedCode.NpcFloatWallUnmeasured] = "In the lab NPCs got past an object floating {passed} units over their navmesh and not one floating {refused} units over it; {height} lies between them.",
        [NotAssessedCode.NpcHeadRoomUnmeasured] = "In the lab NPCs at a walk got under an object {passed} units above their feet and not under one {refused} units above them (no NPC was measured running there); {height} lies between them.",
        [NotAssessedCode.NpcNarrowingUnmeasured] = "In the lab NPCs got through a gap of {passed} units and not through one of {refused}; {width} lies between them.",
        [NotAssessedCode.NpcNarrowWalkingGroundUnmeasured] = "In the lab NPCs followed a navmesh strip {passed} units wide and not one {refused} units wide; {width} lies between them.",
        [NotAssessedCode.EntryBandUnmeasured] = "In the lab NPCs walked {passed} units off their navmesh to sit down and not {refused}; {distance} lies between them.",
    };

    /// <summary>The part a reason about a measured quantity carries when the calibration holds an end of its row open because
    /// the lab's rule has not settled it (plan 13.19 (3), turn 6 ruling 1): the calibration's own sentences for those ends,
    /// strict first, word for word. It is a field for the app to word (stage S4), not part of the reason's two sentences.</summary>
    public const string HeldPart = "held";

    /// <summary>The <see cref="HeldPart"/> of a reason about <paramref name="row"/>, as <see cref="Of"/> takes it: empty when no
    /// end of the row is held open.</summary>
    public static (string Name, string Value)[] HeldOpen(AccessVerdictBand row)
    {
        // one sentence that holds both ends open (a row whose scope leaves this use out) is said once
        var said = new[] { row.StrictHeldOpen, row.GenerousHeldOpen }.OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        return said.Count == 0 ? [] : [(HeldPart, string.Join(" ", said))];
    }

    /// <summary>The two bracket values of a calibration row, as <see cref="Of"/> takes them: {passed} is the band's strict end
    /// (the value the lab saw succeed) and {refused} its generous end (the value the lab saw fail). Empty while either end is
    /// open, so the reason keeps its "depends on" form.</summary>
    public static (string Name, string Value)[] Bracket(AccessCalibrationEntry? row) =>
        row is { Type: AccessEntryType.Threshold, Band: { Strict: { } passed, Generous: { } refused } }
            ? [("passed", Num(passed)), ("refused", Num(refused))] : [];

    static string Num(float v) => v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Whether a modder may ever read the code. <see cref="NotAssessedCode.NotImplemented"/> is the stage-S0 stubs'
    /// internal state, never a reason on a row the app or a report shows (<see cref="AccessOutcome.Problem"/> refuses it).</summary>
    public static bool IsVisible(NotAssessedCode code) => code != NotAssessedCode.NotImplemented;

    /// <summary>How a reason from an earlier saved file reads when it lacks values this version states (plan 11.1): what was
    /// recorded, the value it saved none of, and what that value would show. Each is filled from the parts the earlier file did
    /// save; a part it lacks reads as a plain noun. A missing value never reads as a result.</summary>
    static readonly IReadOnlyDictionary<NotAssessedCode, (string Recorded, string Missing, string Question)> EarlierReadings = new AccessOnceTable<NotAssessedCode, (string, string, string)>
    {
        [NotAssessedCode.ShapeUnread] = ("an unread collision shape of {object} on the only way to {target}", "file path", "which file could not be read or why"),
        [NotAssessedCode.ShapeUnboundedInCell] = ("an unread collision shape of {object} in {place}", "file path", "which file could not be read or how far the shape reaches"),
        [NotAssessedCode.SearchLimit] = ("that its search for the ways into {place} stopped at a limit", "count of the rooms and doors followed", "how far the search reached"),
        [NotAssessedCode.ReasonNotNamed] = ("that the way to {target} in {place} is not settled", "reason", "what keeps {target} from being settled"),
        [NotAssessedCode.RunBudgetReached] = ("that it stopped at its budget in {place} before measuring the way to {target}", "budget", "how long the scan ran"),
        [NotAssessedCode.BlameSearchLimit] = ("that its search for what keeps {target} out of reach stopped at a limit", "count of the combinations tried", "how far the search reached"),
        [NotAssessedCode.RepairSearchLimit] = ("that its search for a proved repair for {target} stopped at a limit", "count of the combinations tried", "how far the search reached"),
        [NotAssessedCode.NpcGapUnmeasured] = ("a break in the navmesh on the way to {target}", "width", "whether NPCs can cross it"),
        [NotAssessedCode.RemovedLinkOnly] = ("a removed navmesh link on the way to {target}", "place or mod", "where the link was or which mod removed it"),
        [NotAssessedCode.NpcNavmeshMissing] = ("a stretch with no navmesh on the way to {target}", "calibration", "what the lab saw NPCs do there"),
        [NotAssessedCode.NpcWallUnmeasured] = ("{object} in the way to {target}", "width", "how much of the navmesh it covers"),
        [NotAssessedCode.NpcShortWaysTooMany] = ("the short ways to {target}", "count of the ways looked at", "how many were looked at"),
        [NotAssessedCode.NpcShortWayUnread] = ("the short ways to {target}", "error", "what went wrong in the look for them"),
        [NotAssessedCode.NpcWayRoundUnmeasured] = ("{object} standing on a short way to {target}", "mod", "which mod put it there"),
        [NotAssessedCode.NpcWayClosedUnmeasured] = ("{object} standing across the whole of the only way to {target}", "depth", "how deep it is along the way"),
        [NotAssessedCode.NpcStepUnmeasured] = ("{object} standing on the navmesh on the way to {target}", "height", "whether NPCs step up it"),
        [NotAssessedCode.NpcDeepTopUnmeasured] = ("{object} standing on the navmesh on the way to {target}", "height", "whether NPCs climb onto its top"),
        [NotAssessedCode.SeatNamesNoEntrySide] = ("{target}", "entry side", "from which side an NPC approaches"),
        [NotAssessedCode.NpcRouteNotFound] = ("that no way from {start} to {place} was found for {actor}", "starting place", "where {actor} starts"),
        [NotAssessedCode.NpcNotThereAtLoad] = ("that {actor} is not there when the room loads", "starting place", "where {actor} starts"),
        [NotAssessedCode.NpcStartsDead] = ("that {actor} is dead when the room loads", "starting place", "where {actor} starts"),
        [NotAssessedCode.NpcNotAPerson] = ("that {actor} is {what}", "actor", "whom the use is named for"),
        [NotAssessedCode.NpcKindUnread] = ("what {actor} is", "actor", "whether the use is a person's"),
        [NotAssessedCode.NpcNoPersonBefore] = ("that {actor} is {what} in {setup}", "actor", "whether a person got to {target} before"),
        [NotAssessedCode.NpcPresenceUnread] = ("that {actor} rests on an enable chain", "end of the chain", "whether {actor} is there when the room loads"),
        [NotAssessedCode.NpcNoStart] = ("{target} in {place}", "NPC starts", "how an NPC gets into the room"),
        [NotAssessedCode.NpcOtherWayUnmeasured] = ("{object} standing on the way to {target}", "place", "whether NPCs take another way round"),
        [NotAssessedCode.NpcFloatWallUnmeasured] = ("{object} floating over the navmesh on the way to {target}", "height", "whether NPCs get past it"),
        [NotAssessedCode.NpcOnlyCreatures] = ("that the NPCs {target} would be judged for are all {kinds}", "NPCs", "whom the use is for"),
        [NotAssessedCode.NpcListEmpty] = ("that {list}, named for {target}, holds no NPC", "NPCs", "whom the use is for"),
        [NotAssessedCode.NpcWalkEndsBetweenBodies] = ("that the way to {target} is open for a narrower body than for a wider one", "name of the place", "whether NPCs get through"),
        [NotAssessedCode.NpcNarrowingUnmeasured] = ("{object} narrowing the way to {target}", "width of the gap beside it", "whether NPCs get through"),
        [NotAssessedCode.NpcNarrowWalkingGroundUnmeasured] = ("thin triangles of the navmesh on the way to {target}", "width", "whether NPCs can follow it"),
        [NotAssessedCode.NpcSeatUseUnmeasured] = ("a seat, {target}, that NPCs reach", "seat kind", "which kind of seat it is"),
        [NotAssessedCode.EntryBandUnmeasured] = ("navmesh some way from the entry of {target}", "distance", "how far an NPC would have to walk off its navmesh"),
        [NotAssessedCode.LastStretchUnmeasured] = ("{object} in front of {target}", "clearance", "whether a sitter has room to sit down"),
        [NotAssessedCode.NavcutUnresolved] = ("a navcut box, {object}, on the way to {target}", "size", "how much of the way it covers"),
        [NotAssessedCode.ClosedDoorOnNpcRoute] = ("the closed door {object} on the way to {target}", "name of the NPC", "whose way it closes"),
        [NotAssessedCode.ReservationUnmeasured] = ("{target} claimed by {actor}", "route for that NPC", "whether that NPC can still reach it"),
        [NotAssessedCode.PlayerStepUnmeasured] = ("a step by {object} on the way to {target}", "height", "whether the player can step up it"),
        [NotAssessedCode.PlayerBodyUnmeasured] = ("an opening by {object} on the way to {target}", "width", "whether the player fits through it"),
        [NotAssessedCode.RunUpUnmeasured] = ("a running jump at {place} on the way to {target}", "run-up", "whether the player has room to run up to it"),
        [NotAssessedCode.DoorPresenceUnresolved] = ("that the door {object} on the way to {target} rests on an enable chain", "end of the chain", "whether the door is there"),
        [NotAssessedCode.SceneTooLarge] = ("that {place} was too large to measure", "size of the room", "how large the room is"),
        [NotAssessedCode.PlayerGapWalkUnmeasured] = ("a gap in the floor on the way to {target}", "width", "whether the player can walk across it"),
        [NotAssessedCode.SlopeUnmeasured] = ("the slope of {object} on the way to {target}", "angle", "whether the player can walk up it"),
        [NotAssessedCode.JumpLimitsUnmeasured] = ("a jump on the way from {place} to {target}", "height", "whether the player can make it"),
        [NotAssessedCode.DropUnmeasured] = ("a drop by {object} on the way to {target}", "height", "whether the player arrives safely"),
        [NotAssessedCode.PickLengthUnmeasured] = ("the nearest place to stand by {target}", "distance", "whether the player can reach it from there"),
        [NotAssessedCode.PickLineStopUnmeasured] = ("{object} between {target} and where the player can stand", "mod", "which mod placed it"),
        [NotAssessedCode.SmallerOpeningsUnresolved] = ("narrow openings between the player and {target}", "width", "whether the player can aim through them"),
        [NotAssessedCode.LayerUnmeasured] = ("{object} on the collision layer {layer} on the way to {target}", "effect of that layer", "what that layer stops"),
        [NotAssessedCode.LandingUnmeasured] = ("several floors where the load door {object} arrives", "count or heights", "where the player lands"),
        [NotAssessedCode.LockedDoorUnmeasured] = ("a locked door, {object}, on the way to {target}", "lock level", "whether the player can pick it"),
        [NotAssessedCode.SetupNotIdentified] = ("that the ways to {target} need a jump", "list of movement mods", "how far the player can jump in that load order"),
        [NotAssessedCode.ClimbingModNotCalibrated] = ("that the load order holds {mod}, which adds climbing or vaulting", "name of the use", "which use depended on climbing"),
        [NotAssessedCode.NoProvenRoot] = ("that no way into {place} begins where the player can start", "starting place", "where the ways it followed began"),
        [NotAssessedCode.EntranceUnresolved] = ("that the door {object} leads somewhere no matching door was found", "destination", "where the door leads"),
        [NotAssessedCode.DoorFollowDepth] = ("that its search into {place} stopped at the most doors it follows", "count of doors", "how far the search reached"),
        [NotAssessedCode.OriginNotFollowed] = ("that {actor} is placed outside the rooms followed to {target}", "place", "where {actor} is placed"),
        [NotAssessedCode.NpcStartOffWalkingGround] = ("that {actor} starts off the navmesh", "starting place", "where {actor} starts"),
        [NotAssessedCode.NpcStartObstructed] = ("that {actor} starts inside {object}", "starting place", "where {actor} starts"),
        [NotAssessedCode.NpcStartShutOff] = ("that {object} stands between the place where {actor} starts and the navmesh round it", "starting place", "where {actor} starts"),
        [NotAssessedCode.NpcDoorArrivalOffNavmesh] = ("that {object} brings an NPC out off the navmesh", "name of the place", "where the door brings an NPC out"),
        [NotAssessedCode.NpcUsePointOffWalkingGround] = ("that {target} stands off the navmesh", "name of the place", "where {target} stands"),
        [NotAssessedCode.NpcStartBetweenFloors] = ("that {actor} starts halfway between two floors of navmesh at {start}", "distance between them", "which floor {actor} stands on"),
        [NotAssessedCode.NpcWayBackOneWay] = ("that the navmesh links from {object} lead no way back to {target}", "name of the place", "whether an NPC walks back to {target}"),
        [NotAssessedCode.NpcDoorTriangleNoPlace] = ("that the navmesh before {target} gives no place to stand", "name of the place", "where an NPC stands to use {target}"),
        [NotAssessedCode.NpcStartOnNarrowNavmesh] = ("that it found no place on the navmesh at {start} to follow the walk of {actor} from", "width measured there", "how wide the navmesh is there"),
        [NotAssessedCode.OutdoorLegUnmeasured] = ("that the way from {place} continues outdoors through {object}", "name of the door", "which door leads outdoors"),
        [NotAssessedCode.DoorSceneUnread] = ("that the door {object} leads into {place}, which could not be read", "name of the place", "where the door leads"),
        [NotAssessedCode.RoomNotScanned] = ("that the way to {target} passes through {place}, which it did not read", "name of the place", "which room the way passes through"),
        [NotAssessedCode.NavmeshBorderMismatch] = ("a gap at the border of the navmesh of {mod}", "distance", "how far apart the two navmeshes end"),
        [NotAssessedCode.UndoNotPerformed] = ("that undoing {unit} failed", "name of the use", "which use it would have brought back"),
        [NotAssessedCode.UndoLeavesObjects] = ("that undoing {unit} would {left}", "name of the use", "which use it might have brought back"),
        [NotAssessedCode.NpcDoorPositionOpen] = ("that the open position of {object} was not settled", "reason for that", "where the door stands"),
        [NotAssessedCode.NpcBoxUnsettled] = ("that an invisible box in {place} bears on {target}", "name of the box", "which box it was"),
        [NotAssessedCode.RepairBoxUnsettled] = ("that an invisible box in {place} bears on which change would give NPCs {target} back", "name of the box", "which box it was"),
        [NotAssessedCode.ObjectPresenceUnread] = ("that the switch of {object} could not be read", "name of the switch", "which switch it was"),
        [NotAssessedCode.BaselineNotMeasured] = ("that a setup listed under {mod} could not be built: {why}", "description of that setup", "whether {target} was within reach before"),
        [NotAssessedCode.OutdoorTarget] = ("a use outdoors", "name or place", "which use it was"),
        [NotAssessedCode.EntrySideSenseUnmeasured] = ("the entry sides of {target}", "list of sides", "which sides an NPC can approach from"),
        [NotAssessedCode.SeatOpenSideUnmeasured] = ("{object} in front of {target}", "side left open", "where the space round the seat is still open"),
    };

    static readonly IReadOnlyDictionary<string, string> EarlierDefaults = new Dictionary<string, string>
    {
        ["object"] = "an object", ["target"] = "the target", ["start"] = "its start", ["place"] = "a place", ["mod"] = "a mod", ["actor"] = "an NPC", ["unit"] = "a change", ["layer"] = "its layer",
        ["why"] = "the cause was not saved",
    };

    /// <summary>The question behind each part an earlier version saved with <see cref="NotAssessedCode.NotImplemented"/>, in a modder's words.</summary>
    static readonly IReadOnlyDictionary<string, string> EarlierQuestions = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["that names what stops a named actor's strict walk before the target's room"] = "what stops the NPC's walk before the room the target is in",
        ["that judges a load door no NPC starts away from"] = "whether a load door is within reach when no NPC starts away from it",
        ["that names what narrows an NPC's way where only the strict pass is stopped"] = "what leaves too little room on the NPC's way",
        ["that names what stops the strict pass at a use's start"] = "what stops the NPC at the place its walk starts",
        ["that names why the strict walk stopped"] = "why the NPC's walk stopped",
        ["that names why an earlier setup's strict pass stopped"] = "why the NPC's walk stopped in the setup it was compared with",
        ["that names why the strict pass stopped with these changes undone"] = "why the NPC's walk still stopped with these changes undone",
        ["that decides a use already out of reach before the selected mods (setup (ii))"] = "whether these mods changed a use that was already out of reach before them",
        ["that decides a use with no earlier version that is out of reach now (plan 10R.5 (c) to (e))"] = "what puts a use with no earlier version out of reach",
        ["that measures a use whose target the combined setup does not place"] = "whether an NPC can use a target that is not placed with all the mods on",
        ["that measures an NPC's use of furniture with no seat"] = "whether an NPC can use furniture with no seat",
        ["that measures an NPC's walk to an idle marker, a door or a named reference"] = "whether an NPC can walk to an idle marker, a door or a named object",
    };

    /// <summary>The code a saved count of reasons is read under: a use saved in the internal state is read as <see cref="NotAssessedCode.EarlierScanWithoutValues"/> (<see cref="FromSaved"/>), so it is counted there.</summary>
    public static NotAssessedCode CountedAs(string code) =>
        Enum.TryParse<NotAssessedCode>(code, out var c) && Enum.IsDefined(c) && c != NotAssessedCode.NotImplemented ? c : NotAssessedCode.EarlierScanWithoutValues;

    /// <summary>The reason an earlier saved file holds, read honestly: the current reason when its code and parts fit this
    /// version, otherwise <see cref="NotAssessedCode.EarlierScanWithoutValues"/> built from what it did save.</summary>
    public static NotAssessedReason FromSaved(string code, IReadOnlyDictionary<string, string> parts)
    {
        if (Enum.TryParse<NotAssessedCode>(code, out var c) && Enum.IsDefined(c) && c != NotAssessedCode.EarlierScanWithoutValues)
        {
            // the internal state of a step an earlier version lacked. Its part says which question that scan could not answer; it is no measured cause
            if (c == NotAssessedCode.NotImplemented)
                return EarlierQuestions.TryGetValue(parts.GetValueOrDefault("part") ?? "", out var asked)
                    ? Of(NotAssessedCode.EarlierScanWithoutValues, ("recorded", "that it could not answer " + asked), ("missing", "measured cause"), ("question", "whether this use was lost"))
                    : Of(NotAssessedCode.EarlierScanWithoutValues, ("recorded", "that it did not settle this use"), ("missing", "reason for that"), ("question", "what on the way was open"));
            // the facts of a door are this version's own: one no record can hold is damage, and nothing an earlier version meant
            if (AccessDoorWords.Damage(c, parts) is { } damage) throw new System.Text.Json.JsonException($"A saved reason holds a fact of a door that no scan writes: {damage}.");
            // so is where a reason is about: read on, a value nobody writes would turn a use point into an NPC's start that an earlier scan had recorded
            if (AccessUsePointWords.Damage(c, parts) is { } place) throw new System.Text.Json.JsonException($"A saved reason holds a place that no scan writes: {place}.");
            if (AccessDoorPoseWords.Damage(c, parts) is { } position) throw new System.Text.Json.JsonException($"A saved reason holds a door's position that no scan writes: {position}.");
            // the 0 an earlier version saved here stood for an object with no navmesh under the line down its middle, and as well for one it had measured nothing of
            bool zero = c == NotAssessedCode.NpcWallUnmeasured && parts.GetValueOrDefault("width") == "0";
            // a solid saved before the result told on what ground it is named
            bool untold = c == NotAssessedCode.NpcWallUnmeasured && !parts.ContainsKey("met") && !parts.ContainsKey(AtUsePart);
            try { if (!zero) return Of(c, [.. parts.Select(p => (p.Key, p.Value)), .. untold ? new[] { ("met", EarlierTried) } : []]); }
            catch (ArgumentException) { }
            if (HeadRoomCodes.Contains(c)) return Earlier(c, parts);
            if (EarlierReadings.TryGetValue(c, out var e))
            {
                string Fill(string t) => Placeholder.Replace(t, m => parts.TryGetValue(m.Groups[1].Value, out var v) && !string.IsNullOrWhiteSpace(v) ? v
                                                                   : EarlierDefaults.GetValueOrDefault(m.Groups[1].Value, "it"));
                return Of(NotAssessedCode.EarlierScanWithoutValues, ("recorded", Fill(e.Recorded)), ("missing", (zero ? "established " : "") + Fill(e.Missing)), ("question", Fill(e.Question)));
            }
        }
        if (c == NotAssessedCode.EarlierScanWithoutValues && Was(parts) is { } was) return Earlier(was.Code, was.Parts);
        if (c == NotAssessedCode.EarlierScanWithoutValues)
            try { return Of(c, parts.Select(p => (p.Key, p.Value)).ToArray()); } catch (ArgumentException) { }
        return Of(NotAssessedCode.EarlierScanWithoutValues, ("recorded", "a reason of a kind this version of SkyWright does not read"),
                  ("missing", "detail this version can read"), ("question", "what that scan found"));
    }

    /// <summary>The whys of <see cref="NotAssessedCode.NpcStartNoPlace"/>, as the check found them.</summary>
    public const string WhyNoPlaceOnTriangle = "none of the places SkyWright follows a walk from, 16 units apart, falls on the navmesh triangle there",
        WhyPlacesOffHeight = "every place on the navmesh triangle there that SkyWright follows a walk from lies more than 64 units higher or lower";

    /// <summary>The why of <see cref="NotAssessedCode.ShapeUnread"/> when the record names a model that no file in the load
    /// order provides.</summary>
    public const string WhyNoFile = "no file at that path is in this load order";

    /// <summary>For every code, the measured values its first part must state: the numbers and names this scan established
    /// (plan 11.1). The contract test holds each to its template.</summary>
    public static readonly IReadOnlyDictionary<NotAssessedCode, string[]> MeasuredValues = new AccessOnceTable<NotAssessedCode, string[]>
    {
        [NotAssessedCode.ShapeUnread] = ["object", "file", "why", "target"],
        [NotAssessedCode.ShapeUnboundedInCell] = ["object", "mod", "file", "why", "size", "place"],
        [NotAssessedCode.SearchLimit] = ["place", "rooms", "doors"],
        [NotAssessedCode.BlameSearchLimit] = ["place", "tried", "changes", "target"],
        [NotAssessedCode.ReasonNotNamed] = ["place", "target", "why"],
        [NotAssessedCode.RepairSearchLimit] = ["place", "tried", "changes", "target"],
        [NotAssessedCode.RunBudgetReached] = ["seconds", "place"],
        [NotAssessedCode.NpcGapUnmeasured] = ["target", "width", "place"],
        [NotAssessedCode.RemovedLinkOnly] = ["mod", "place", "target"],
        [NotAssessedCode.NpcNavmeshMissing] = ["target", "place"],
        [NotAssessedCode.NpcWallUnmeasured] = ["object", "mod", "width", "target"],
        [NotAssessedCode.NpcWayRoundUnmeasured] = ["object", "mod", "target"],
        [NotAssessedCode.NpcShortWayUnread] = ["target", "why"],
        [NotAssessedCode.NpcShortWaysTooMany] = ["target", "ways"],
        [NotAssessedCode.NpcWayClosedUnmeasured] = ["object", "mod", "depth", "target"],
        [NotAssessedCode.NpcStepUnmeasured] = ["object", "mod", "height", "target"],
        [NotAssessedCode.NpcDeepTopUnmeasured] = ["object", "mod", "height", "target"],
        [NotAssessedCode.SeatNamesNoEntrySide] = ["target"],
        [NotAssessedCode.NpcRouteNotFound] = ["actor", "start", "place"],
        [NotAssessedCode.NpcNotThereAtLoad] = ["actor", "start", "target"],
        [NotAssessedCode.NpcStartsDead] = ["actor", "start", "target"],
        [NotAssessedCode.NpcNotAPerson] = ["actor", "what", "target"],
        [NotAssessedCode.NpcKindUnread] = ["actor", "why", "target"],
        [NotAssessedCode.NpcNoPersonBefore] = ["actor", "setup", "what", "target"],
        [NotAssessedCode.NpcPresenceUnread] = ["actor"],
        [NotAssessedCode.NpcNoStart] = ["target", "place"],
        [NotAssessedCode.NpcOtherWayUnmeasured] = ["object", "mod", "target"],
        [NotAssessedCode.NpcFloatWallUnmeasured] = ["object", "mod", "height", "target"],
        [NotAssessedCode.NpcHeadRoomUnmeasured] = ["object", "mod", "height", "actor"],
        [NotAssessedCode.NpcHeightUnread] = ["object", "mod", "height", "actor"],
        [NotAssessedCode.NpcNoneTiedToUse] = ["object", "mod", "height", "target"],
        [NotAssessedCode.NpcDefaultHeightMissing] = ["object", "mod", "height", "target", "unread"],
        [NotAssessedCode.NpcListUnread] = ["object", "mod", "height", "actor", "why"],
        [NotAssessedCode.NpcOnlyCreatures] = ["kinds", "target"],
        [NotAssessedCode.NpcListEmpty] = ["list", "target"],
        [NotAssessedCode.NpcWalkEndsBetweenBodies] = ["target", "place", "beside"],
        [NotAssessedCode.NpcNarrowingUnmeasured] = ["object", "mod", "width", "target"],
        [NotAssessedCode.NpcNarrowWalkingGroundUnmeasured] = ["target", "width", "place"],
        [NotAssessedCode.NpcSeatUseUnmeasured] = ["target", "kind"],
        [NotAssessedCode.EntryBandUnmeasured] = ["side", "target", "distance"],
        [NotAssessedCode.LastStretchUnmeasured] = ["object", "mod", "width", "side", "target"],
        [NotAssessedCode.NavcutUnresolved] = ["object", "mod", "width", "target"],
        [NotAssessedCode.ClosedDoorOnNpcRoute] = ["actor", "target", "object"],
        [NotAssessedCode.ReservationUnmeasured] = ["target", "actor"],
        [NotAssessedCode.PlayerStepUnmeasured] = ["target", "height", "object"],
        [NotAssessedCode.PlayerBodyUnmeasured] = ["target", "width", "object"],
        [NotAssessedCode.RunUpUnmeasured] = ["place", "target"],
        [NotAssessedCode.DoorPresenceUnresolved] = ["object", "target"],
        [NotAssessedCode.SceneTooLarge] = ["place", "width"],
        [NotAssessedCode.PlayerGapWalkUnmeasured] = ["place", "target", "width"],
        [NotAssessedCode.SlopeUnmeasured] = ["target", "object", "angle"],
        [NotAssessedCode.JumpLimitsUnmeasured] = ["place", "target", "height"],
        [NotAssessedCode.DropUnmeasured] = ["target", "height", "object"],
        [NotAssessedCode.PickLengthUnmeasured] = ["target", "distance"],
        [NotAssessedCode.PickLineStopUnmeasured] = ["object", "mod", "target"],
        [NotAssessedCode.SmallerOpeningsUnresolved] = ["target", "width"],
        [NotAssessedCode.LayerUnmeasured] = ["object", "layer", "target"],
        [NotAssessedCode.LandingUnmeasured] = ["object", "count", "height"],
        [NotAssessedCode.LockedDoorUnmeasured] = ["target", "object", "level"],
        [NotAssessedCode.SetupNotIdentified] = ["target", "mods"],
        [NotAssessedCode.ClimbingModNotCalibrated] = ["mod", "target"],
        [NotAssessedCode.NoProvenRoot] = ["place", "start"],
        [NotAssessedCode.EntranceUnresolved] = ["object", "destination"],
        [NotAssessedCode.DoorFollowDepth] = ["place", "doors"],
        [NotAssessedCode.OriginNotFollowed] = ["actor", "start", "target"],
        [NotAssessedCode.NpcStartOffWalkingGround] = ["actor", "start"],
        [NotAssessedCode.NpcStartObstructed] = ["actor", "object", "mod", "start"],
        [NotAssessedCode.NpcStartShutOff] = ["actor", "object", "mod", "start"],
        [NotAssessedCode.NpcStartOnNarrowNavmesh] = ["actor", "start", "across"],
        [NotAssessedCode.NpcStartNoPlace] = ["actor", "start", "why"],
        [NotAssessedCode.NpcDoorArrivalOffNavmesh] = ["object", "place"],
        [NotAssessedCode.NpcUsePointOffWalkingGround] = ["target", "place"],
        [NotAssessedCode.NpcDoorTriangleNoPlace] = ["target", "place"],
        [NotAssessedCode.NpcStartBetweenFloors] = ["actor", "start", "apart"],
        [NotAssessedCode.NpcWayBackOneWay] = ["object", "target", "place"],
        [NotAssessedCode.OutdoorLegUnmeasured] = ["place", "object"],
        [NotAssessedCode.DoorSceneUnread] = ["object", "place"],
        [NotAssessedCode.RoomNotScanned] = ["place"],
        [NotAssessedCode.NavmeshBorderMismatch] = ["mod", "place", "distance"],
        [NotAssessedCode.UndoNotPerformed] = ["unit", "target", "why"],
        [NotAssessedCode.UndoLeavesObjects] = ["unit", "mod", "left", "target"],
        [NotAssessedCode.NpcDoorPositionOpen] = ["object", "mod", "place"],
        [NotAssessedCode.NpcBoxUnsettled] = ["boxes", "place", "target"],
        [NotAssessedCode.RepairBoxUnsettled] = ["boxes", "place", "target"],
        [NotAssessedCode.ObjectPresenceUnread] = ["object", "mod", "place", "switch", "setup", "target"],
        [NotAssessedCode.BaselineNotMeasured] = ["setup", "why"],
        [NotAssessedCode.OutdoorTarget] = ["target", "place"],
        [NotAssessedCode.EntrySideSenseUnmeasured] = ["target", "sides"],
        [NotAssessedCode.SeatOpenSideUnmeasured] = ["object", "mod", "side", "target"],
        [NotAssessedCode.EarlierScanWithoutValues] = ["recorded"],
        [NotAssessedCode.NotImplemented] = ["part"],
    };

    /// <summary>The template of every code, as (established, still open). Placeholders: {object} a placed object's name,
    /// {target} the target's name, {place} a room or area, {mod} a mod or plugin, {mods} a list of mods, {file} a model path,
    /// {why} a clause, {height}, {width}, {distance} in units, {angle} in degrees, {rooms}, {doors}, {count}, {tried},
    /// {changes} counts, {level} a lock level, {layer} a collision layer's name, {effect} what a layer might stop, {actor} an
    /// NPC's name, {unit} a record a modder can change, {side} or {sides} sides of a seat, {kind} a seat's kind, {start} a
    /// starting place, {destination} where a door leads, {part} a step of the check.</summary>
    public static readonly IReadOnlyDictionary<NotAssessedCode, (string Established, string StillOpen)> Templates = new AccessOnceTable<NotAssessedCode, (string, string)>
    {
        [NotAssessedCode.ShapeUnread] = (
            "The collision shape of {object} ({file}) could not be read ({why}), and the only way to {target} found in this load order passes it.",
            "Whether that way is open depends on that shape."),
        [NotAssessedCode.ShapeUnboundedInCell] = (
            Unsized, "Because of that the check cannot say that the way to {target} is free."),
        [NotAssessedCode.SearchLimit] = (
            "The ways into {place} were followed through {rooms} rooms and {doors} doors, the second time in a larger search of {place} on its own.",
            "Whether {target} can still be reached from further away than that depends on the rooms and doors beyond them."),
        [NotAssessedCode.ReasonNotNamed] = (
            "The way to {target} in {place} is not settled, and the reason could not be named: {why}.",
            "Whether an NPC gets to {target} is not known; the next scan checks it again."),
        [NotAssessedCode.RunBudgetReached] = (
            "The scan stopped at its budget of {seconds} seconds in {place} before it finished measuring the way to {target}.",
            "Whether {target} can be reached depends on the measurement the scan did not finish."),
        [NotAssessedCode.BlameSearchLimit] = (
            "In {place}, {tried} combinations of the {changes} changes on the way to {target} were undone and measured, the last of them in a larger search of {place} on its own, and none of them brought {target} back.",
            "Which change keeps {target} out of reach depends on larger combinations of those changes."),
        [NotAssessedCode.RepairSearchLimit] = (
            "In {place}, putting back some of the {changes} changes on the way to {target} is likely to open a way, and none of the {tried} larger combinations tried after that was proved to open one.",
            "Whether another combination does is not known, because there are more combinations of changes than this check tries."),
        [NotAssessedCode.NpcGapUnmeasured] = (
            "The navmesh on the way to {target} now has a break at {place}, {width} units long where this check crosses it.",
            "Whether NPCs walk across a break that long depends on the game's pathfinding."),
        [NotAssessedCode.RemovedLinkOnly] = (
            "{mod} removed the stored link between two navmesh triangles at {place} on the way to {target}; the two triangles still touch and the floor under them is still there.",
            "Whether NPCs going about their own routines still cross there depends on whether the game's pathfinding needs that link; in the lab a removed link alone did not stop an NPC sent across by command."),
        [NotAssessedCode.NpcNavmeshMissing] = (
            "The navmesh of {place} does not join up on the way to {target}, and there is open floor between its pieces.",
            "Whether NPCs walk over floor with no navmesh depends on the game's pathfinding."),
        [NotAssessedCode.NpcWallUnmeasured] = (
            "{object} from {mod} stands across {width} units of the navmesh on the way to {target}, and there is navmesh under it.",
            "Whether NPCs find a way past it depends on how the game steers them round an object their navmesh does not avoid."),
        [NotAssessedCode.NpcWayClosedUnmeasured] = (
            "{object} from {mod}, about {depth} units deep, stands across the whole of the only way to {target}, and there is navmesh under it.",
            "Whether it stops {actor} depends on how the game moves a body of that race and sex at an object that deep; the lab has tried no object of that depth and kind across the whole way with such a body."),
        [NotAssessedCode.NpcShortWaysTooMany] = (
            "NPCs get to {target} over the navmesh, and there are more than {ways} short ways there, too many for this check to look at each.",
            "Whether an object stands on an NPC's short way to it depends on the ways that were not looked at."),
        [NotAssessedCode.NpcShortWayUnread] = (
            "NPCs get to {target} over the navmesh, but the look at the short ways there ended in an error of this check ({why}).",
            "Whether an object stands on an NPC's short way to it depends on what that look would have found."),
        [NotAssessedCode.NpcWayRoundUnmeasured] = (
            "{object} from {mod} now stands on a short way over the navmesh to {target} that was open before, and another way there is still open.",
            WayRoundOpen),
        [NotAssessedCode.NpcStepUnmeasured] = (
            "{object} from {mod} stands {height} units high on the navmesh on the way to {target}.",
            "Whether NPCs step up onto it depends on the highest step the game lets an NPC walk up."),
        [NotAssessedCode.NpcDeepTopUnmeasured] = (
            "{object} from {mod} stands {height} units high on the navmesh on the way to {target}, and its top is too deep to step across.",
            "Whether an NPC climbs it is not known, because the steps NPCs walked over in the lab were all shallow."),
        [NotAssessedCode.SeatNamesNoEntrySide] = (
            "Neither the record nor the model of {target} names a side an NPC approaches from.",
            "Whether NPCs reach [it|them] depends on where the game sends an NPC to use such an object."),
        [NotAssessedCode.NpcRouteNotFound] = (
            "{actor} starts in {start}, and no way from there into {place} was found through the rooms and doors read, with or without these mods.",
            "Whether {actor} gets to {target} depends on how the game brings {actor} into the room; the last stretch, from the door to {target}, was not measured for {actor}."),
        [NotAssessedCode.NpcNotThereAtLoad] = (
            "{actor} is placed in {start} and is switched off there when the room loads, so there is no walk to {target} to measure yet.",
            "Whether {actor} gets to {target} depends on what switches {actor} on later, such as a quest or a script, and where {actor} stands then."),
        [NotAssessedCode.NpcStartsDead] = (
            "{actor} is placed dead in {start}, so there is no walk to {target} to measure.",
            "Whether {actor} ever goes to {target} depends on whether a quest or a script brings {actor} back to life, and where {actor} stands then."),
        [NotAssessedCode.NpcNotAPerson] = (
            "The records name {actor}, {what}, for {target}, and this check judges people only.",
            "Whether {actor} gets to {target} was not looked at, because how it walks is not a person's walk."),
        [NotAssessedCode.NpcKindUnread] = (
            "The records name {actor} for {target}. {why}.",
            "Whether {actor} gets to {target} was not looked at, because this check judges people only."),
        [NotAssessedCode.NpcNoPersonBefore] = (
            "The records name {actor}, a person now, for {target}. {setup} has it as {what}, and this check judges people only.",
            "Whether {actor} could get to {target} before was not measured, so its way being cut now is not shown to be a loss."),
        [NotAssessedCode.NpcPresenceUnread] = (
            "{actor} is placed in {start}, but whether {actor} is there when the room loads is not known: that rests on an enable chain that could not be read to its end.",
            "Whether {actor} gets to {target} depends on whether the game puts {actor} there."),
        [NotAssessedCode.NpcNoStart] = (
            "No NPC is placed in {place} or comes into it through a load door, and no record names an NPC for {target}.",
            "Whether an NPC ever gets to {target} is not known, because that depends on how one gets into {place}, for instance by a script."),
        [NotAssessedCode.NpcOtherWayUnmeasured] = (
            "{object} from {mod} now stands on the way to {target}, and another way round it remains.",
            "Whether an NPC takes the other way is not known, because that depends on whether the game leads NPCs round an object standing on navmesh that is still whole."),
        [NotAssessedCode.NpcFloatWallUnmeasured] = (
            "{object} from {mod} floats {height} units over the navmesh on the way to {target}.",
            "Whether NPCs get past it depends on how the game treats an object floating that low over the navmesh."),
        [NotAssessedCode.NpcHeadRoomUnmeasured] = (
            "The lowest part of {object} from {mod} over an NPC's width is {height} units above the navmesh on {actor}'s way to {target}.",
            "Whether an NPC walking there gets under it depends on how much head room the game's NPCs need; nothing is said here for an NPC that runs there."),
        [NotAssessedCode.NpcHeightUnread] = (
            "The lowest part of {object} from {mod} over an NPC's width is {height} units above the navmesh on {actor}'s way to {target}, and the height of {actor} could not be read from the load order.",
            "Whether {actor}, walking there, gets under it depends on how tall {actor} is; nothing is said here for an NPC that runs there."),
        [NotAssessedCode.NpcNoneTiedToUse] = (
            "The lowest part of {object} from {mod} over an NPC's width is {height} units above the navmesh on the way to {target}, and this check starts from no NPC for {target}.",
            "Head room was judged for no one, so whether an NPC walks under it depends on which NPCs come to use {target}."),
        [NotAssessedCode.NpcDefaultHeightMissing] = (
            "The lowest part of {object} from {mod} over an NPC's width is {height} units above the navmesh on the way to {target}. How tall an adult NPC may be is not known, because {unread}.",
            "Whether NPCs walk under {object} depends on that height."),
        [NotAssessedCode.NpcListUnread] = (
            "The lowest part of {object} from {mod} over an NPC's width is {height} units above the navmesh on {actor}'s way to {target}, and who {actor} is comes from a levelled list. {why}.",
            "Whether {actor}, walking there, gets under it depends on which NPC the game picks and how tall that one is; nothing is said here for an NPC that runs there."),
        [NotAssessedCode.NpcOnlyCreatures] = (
            "{target} [was|were] not judged: the living actors this check starts from (those in the room when it loads, and any owner or actor a package or quest names for [it|them]) are all {kinds}, and this check judges people only.",
            "Whether a person comes to use [it|them], and can get to [it|them], was not established."),
        [NotAssessedCode.NpcListEmpty] = (
            "The records name {list} for {target}; the list holds no NPC.",
            "Whether anybody comes to {target} is not known, because there is no body to judge."),
        [NotAssessedCode.NpcWalkEndsBetweenBodies] = (
            "On the way to {target}, in {place}, the wider of the two bodies this check walks with is stopped and the narrower one gets through; {beside}.",
            "Whether NPCs get through there depends on how much room the game gives an NPC's body, which lies between the two."),
        [NotAssessedCode.NpcNarrowingUnmeasured] = (
            "{object} from {mod} leaves a {width}-unit gap beside it on the way to {target}.",
            "Whether NPCs get through a gap that narrow depends on the game's pathfinding and the size of the NPC."),
        [NotAssessedCode.NpcNarrowWalkingGroundUnmeasured] = (
            "The way to {target} crosses thin triangles of the navmesh at {place}, which this check can miss: it looks at one spot every 16 units. The navmesh is {width} units wide there.",
            "Whether NPCs cross there depends on the game's pathfinding."),
        [NotAssessedCode.NpcSeatUseUnmeasured] = (
            "NPCs reach the front of {target}, [a seat|seats] of the kind {kind}, and nothing stands in the way of sitting down.",
            "Whether NPCs sit on a seat of this kind at all depends on its sitting animation and markers in the game; in the lab NPCs sat on ordinary chairs."),
        [NotAssessedCode.EntryBandUnmeasured] = (
            "The nearest navmesh to the {side} entry of {target} is {distance} units from [it|them].",
            "Whether an NPC walks that far off its navmesh to sit down depends on the game's pathfinding."),
        [NotAssessedCode.LastStretchUnmeasured] = (
            "{object} from {mod} leaves only a {width}-unit opening on the {side} of {target}.",
            "Whether a sitter can use an opening that narrow depends on how the game places the sitter; " + AccessSentences.LabFrontBox + "; " + AccessSentences.LabEnclosure + "."),
        [NotAssessedCode.NavcutUnresolved] = (
            "{object} from {mod} is a navcut box {width} units across on the navmesh to {target}.",
            "Whether NPCs going about their own routines are turned away by it or only stopped by its body depends on how the game treats a navcut box."),
        [NotAssessedCode.ClosedDoorOnNpcRoute] = (
            "The only way found in this load order from where {actor} starts to {target} passes the closed door {object}.",
            "Whether {actor} opens that door on the way depends on how the game's pathfinding treats closed doors."),
        [NotAssessedCode.ReservationUnmeasured] = (
            "{target} [is|are] claimed by {actor}, who can no longer reach [it|them] in this load order.",
            "Whether the game keeps {target} closed to the player while [it is|they are] claimed depends on how the game holds a claimed seat."),
        [NotAssessedCode.PlayerStepUnmeasured] = (
            "The way to {target} climbs a {height}-unit step by {object}.",
            "Whether the player can step up that high depends on the highest step the game lets the player walk up."),
        [NotAssessedCode.RunUpUnmeasured] = (
            "The way to {target} needs a running jump at {place}, and the run-up before that jump was not measured.",
            "Whether the player makes the jump depends on the room there is to run up to it."),
        [NotAssessedCode.DoorPresenceUnresolved] = (
            "The door {object} on the way to {target} is there only if its enable chain says so, and that chain could not be read to its end.",
            "Whether {target} can be reached through that door depends on whether the game places it."),
        [NotAssessedCode.SceneTooLarge] = (
            "{place} is more than {width} units across, larger than the area this scan measures one room in, so nothing in it was judged.",
            "Whether the uses in {place} can be reached depends on the measurement of that room the scan did not make."),
        [NotAssessedCode.PlayerBodyUnmeasured] = (
            "The way to {target} passes a {width}-unit opening by {object}.",
            "Whether the player fits through an opening that narrow depends on the size of the player's body in the game."),
        [NotAssessedCode.PlayerGapWalkUnmeasured] = (
            "The floor of {place} on the way to {target} has a {width}-unit gap, and the space above it is too low to jump.",
            "Whether the player can walk across a gap that wide depends on how the game moves the player over a break in the floor."),
        [NotAssessedCode.SlopeUnmeasured] = (
            "The way to {target} climbs the slope of {object}, {angle} degrees steep.",
            "Whether the player can walk up a slope that steep depends on the steepest slope the game lets the player walk up."),
        [NotAssessedCode.JumpLimitsUnmeasured] = (
            "The only way found in this load order from {place} to {target} climbs {height} units, too high to walk up, so it needs a jump.",
            "Whether the player makes that jump depends on how high and how far the game lets the player jump with this load order's movement setup."),
        [NotAssessedCode.DropUnmeasured] = (
            "The way to {target} drops {height} units by {object}.",
            "Whether the player arrives safely depends on the game's fall damage and the player's health."),
        [NotAssessedCode.PickLengthUnmeasured] = (
            "The nearest place the player can stand to {target} is {distance} units from it.",
            "Whether the player can use {target} from that far depends on how far the game lets the player reach."),
        [NotAssessedCode.PickLineStopUnmeasured] = (
            "{object} from {mod} stands between {target} and every place the player can stand near [it|them].",
            "Whether it stops the player aiming at {target} depends on which objects the game's aim line stops at."),
        [NotAssessedCode.SmallerOpeningsUnresolved] = (
            "Every straight line from where the player can stand to {target} passes openings narrower than {width} units, and no line through them was proved clear or blocked.",
            "Whether the player can aim at {target} through one of them depends on the exact shapes round those openings."),
        [NotAssessedCode.LayerUnmeasured] = (
            "{object}, on the collision layer {layer}, stands on the way to {target}.",
            "Whether it stops {effect} depends on what the game lets that layer stop."),
        [NotAssessedCode.LandingUnmeasured] = (
            "The load door {object} puts the player near {count} floors at its arrival point, {height} units apart.",
            "Where the player lands depends on which floor the game places the player on."),
        [NotAssessedCode.LockedDoorUnmeasured] = (
            "The way to {target} passes {object}, locked at level {level} and needing no key.",
            "Whether the player gets through depends on whether the game lets the player pick a lock of that level."),
        [NotAssessedCode.SetupNotIdentified] = (
            "The ways to {target} need a jump, and the movement mods found in this load order ({mods}) match no movement setup SkyWright knows.",
            "Whether the player makes those jumps depends on how far those mods let the player jump."),
        [NotAssessedCode.ClimbingModNotCalibrated] = (
            "This load order holds {mod}, which adds climbing or vaulting, and every way to {target} found without climbing is closed.",
            "Whether the player climbs or vaults there depends on what {mod} allows."),
        [NotAssessedCode.NoProvenRoot] = (
            "The ways into {place} found in this load order were followed back to {start}, and none of them begins where the player is known to be able to start.",
            "Whether the player gets into {place} depends on whether {start} can be reached in the game."),
        [NotAssessedCode.EntranceUnresolved] = (
            "The door {object} leads to {destination}, and no matching door or arrival point was found there in this load order.",
            "Whether the way through it reaches {target} depends on where the game puts someone who uses it."),
        [NotAssessedCode.DoorFollowDepth] = (
            "The way into {place} was followed through {doors} doors, the most this scan follows.",
            "Whether {target} can be reached from further away depends on the doors beyond those."),
        [NotAssessedCode.OriginNotFollowed] = (
            "{actor} is placed {start}, and the way from there to {target} was not followed, because this check does not read outdoor ground.",
            "Whether {actor} gets to {target} depends on that way."),
        [NotAssessedCode.NpcStartOffWalkingGround] = (
            "{actor} starts at {start}, at a spot with no navmesh near its height; that scan did not record whether any lies farther above or below.",
            "Whether {actor} then walks to {target} depends on where the game puts an actor that starts off the navmesh."),
        [NotAssessedCode.NpcStartObstructed] = (
            "{actor} starts at {start} with its body reaching into {object} from {mod}, on navmesh that is still there.",
            "Whether {actor} then walks to {target} depends on where the game puts an actor that starts inside an object."),
        [NotAssessedCode.NpcStartShutOff] = (
            "{actor} starts at {start} with room for its body, and {object} from {mod} stands between that place and the navmesh round it.",
            "Whether {actor} gets out and walks to {target} depends on how the game moves an NPC from a place that tight."),
        [NotAssessedCode.NpcDoorArrivalOffNavmesh] = (
            "{object} in {place} brings an NPC out at a spot with no navmesh near its height; that scan did not record whether any lies farther above or below.",
            "Whether an NPC then gets to {target} depends on where the game puts it."),
        [NotAssessedCode.NpcStartBetweenFloors] = (
            "{actor} starts at {start} halfway between two floors of navmesh that lie {apart} units apart.",
            "Whether {actor} then walks to {target} depends on which of the two floors the game puts it on."),
        [NotAssessedCode.NpcWayBackOneWay] = (
            "In {place}, an NPC who comes in through {target} walks to {object}, but the navmesh has no way back from there to {target}.",
            "Whether the NPC still gets back to {target} depends on whether the game walks it against a navmesh link that leads one way."),
        [NotAssessedCode.NpcDoorTriangleNoPlace] = (
            "The navmesh triangle in front of {target}, in {place}, is too small to hold a place where an NPC stands.",
            "Whether an NPC reaches {target} depends on where the game lets it stand to use the door."),
        [NotAssessedCode.NpcUsePointOffWalkingGround] = (
            "{target} [stands at a spot|stand at spots] with no navmesh near [its|their] height, in {place}.",
            "Whether an NPC uses [it|them] from the navmesh nearby depends on how far from its navmesh the game lets an NPC go to use [it|them]."),
        [NotAssessedCode.NpcStartOnNarrowNavmesh] = (
            "{actor} starts at {start} where the navmesh is only {across} units across, and nothing stands over it.",
            "Whether {actor} then walks to {target} depends on how the game moves an actor from navmesh that narrow."),
        [NotAssessedCode.NpcStartNoPlace] = (
            "{actor} starts at {start} on navmesh, and nothing stands over it, but {why}.",
            "Whether {actor} then walks to {target} depends on how the game moves an actor from there onto the navmesh beside it."),
        [NotAssessedCode.OutdoorLegUnmeasured] = (
            "The way from {place} to {target} continues outdoors through {object}.",
            "Whether {target} can be reached that way depends on the walk outdoors to another door."),
        [NotAssessedCode.RoomNotScanned] = (
            "The way to {target} passes through {place}, which this scan did not read because it is not among the rooms the scan was asked to measure.",
            "Whether {target} can be reached that way depends on what stands in {place}."),
        [NotAssessedCode.DoorSceneUnread] = (
            "The door {object} on the way to {target} leads into {place}, whose navmesh and objects could not be read.",
            "Whether {target} can be reached through {place} depends on what stands there."),
        [NotAssessedCode.NavmeshBorderMismatch] = (
            "The navmesh of {mod} at {place} ends {distance} units from the navmesh beside it.",
            "Whether NPCs cross that border depends on how the game joins the two."),
        [NotAssessedCode.UndoNotPerformed] = (
            "{unit} changes the way to {target}, and undoing it in a copy of this load order failed: {why}.",
            "Whether undoing {unit} would bring {target} back depends on that change."),
        [NotAssessedCode.UndoLeavesObjects] = (
            "For {target}, not tried: undoing {unit} ({mod}) would {left}.",
            "Whether that would bring {target} back depends on what the game does with an object whose switch is gone or hangs on itself, which this scan does not know."),
        [NotAssessedCode.NpcDoorPositionOpen] = AccessDoorPoseWords.Words(AccessDoorPoseWords.Unread, null),
        [NotAssessedCode.NpcBoxUnsettled] = (
            "Whether an NPC can use {target} depends on {boxes} in {place}.",
            "{why}."),
        [NotAssessedCode.RepairBoxUnsettled] = (
            "Which change would let NPCs use {target} again depends on {boxes} in {place}.",
            "{why}."),
        [NotAssessedCode.ObjectPresenceUnread] = (
            "The way to {target} rests on {place}, where {setup} {object} ({mod}) is switched on and off by {switch}.",
            "Whether {object} is there when that room loads is not known, so whether {target} can be used is not known either."),
        [NotAssessedCode.BaselineNotMeasured] = (
            "{setup} could not be built: {why}.",
            "Whether {target} [was|were] within reach before depends on that load order."),
        [NotAssessedCode.OutdoorTarget] = (
            "{target} [stands|stand] outdoors in {place}, and outdoors this scan follows only the approach to load doors.",
            "Whether {target} can be reached depends on the open ground round [it|them]."),
        [NotAssessedCode.EntrySideSenseUnmeasured] = (
            // The same entry flags can mark a chair, a forge or a cooking pot.
            "{target} [has|have] entry flags for the sides an NPC approaches from ({sides}).",
            "Whether those are the sides the game uses depends on which side of [the|each] object the game reads each flag as."),
        [NotAssessedCode.SeatOpenSideUnmeasured] = (
            "{object} from {mod} stands in front of {target}, across the [entry its|entries their] markers allow; the space on [its|their] {side} is still open.",
            "Whether a sitter still sits down there depends on how the game places the sitter; " + AccessSentences.LabFrontBox + "."),
        [NotAssessedCode.EarlierScanWithoutValues] = (
            "The earlier scan recorded {recorded}.",
            "It saved no {missing}, so it cannot show {question}."),
        [NotAssessedCode.NotImplemented] = (
            "This version of SkyWright does not contain the access step {part}.",
            "Whether uses are lost there depends on that step."),
    };
}

/// <summary>THE ORDER OF NOT-ASSESSED REASONS when several withhold one verdict, stated once (Codex's S0 review item 4, the S0
/// gate's item 5). The outcome's reason is the one at the earliest step where the verdict stops (in the class's step order);
/// at the same step, a reason that names a specific object, place, record or actor comes before a general calibration row;
/// then <see cref="Fixed"/> decides: reasons about what could not be read or followed first, then the calibration rows, in
/// the order a use's steps meet them. Every other reason goes into <see cref="AccessOutcome.AlsoWithheldBy"/> in the same
/// order. Equal reasons are kept once.</summary>
public static class NotAssessedOrder
{
    public static readonly IReadOnlyList<NotAssessedCode> Fixed =
    [
        NotAssessedCode.ObjectPresenceUnread, NotAssessedCode.ShapeUnboundedInCell, NotAssessedCode.ShapeUnread, NotAssessedCode.NpcBoxUnsettled, NotAssessedCode.RepairBoxUnsettled, NotAssessedCode.EntranceUnresolved, NotAssessedCode.NavmeshBorderMismatch,
        NotAssessedCode.BaselineNotMeasured, NotAssessedCode.UndoNotPerformed, NotAssessedCode.UndoLeavesObjects, NotAssessedCode.SearchLimit, NotAssessedCode.RunBudgetReached, NotAssessedCode.ReasonNotNamed, NotAssessedCode.BlameSearchLimit, NotAssessedCode.RepairSearchLimit, NotAssessedCode.DoorFollowDepth,
        NotAssessedCode.SceneTooLarge, NotAssessedCode.DoorSceneUnread, NotAssessedCode.RoomNotScanned, NotAssessedCode.DoorPresenceUnresolved, NotAssessedCode.OutdoorLegUnmeasured, NotAssessedCode.OriginNotFollowed, NotAssessedCode.NpcStartOffWalkingGround, NotAssessedCode.NpcStartObstructed, NotAssessedCode.NpcStartShutOff, NotAssessedCode.NpcStartOnNarrowNavmesh, NotAssessedCode.NpcStartNoPlace, NotAssessedCode.NpcStartBetweenFloors, NotAssessedCode.NpcDoorArrivalOffNavmesh, NotAssessedCode.NpcDoorTriangleNoPlace, NotAssessedCode.NpcWayBackOneWay, NotAssessedCode.NpcUsePointOffWalkingGround, NotAssessedCode.NoProvenRoot, NotAssessedCode.LandingUnmeasured, NotAssessedCode.LockedDoorUnmeasured, NotAssessedCode.SetupNotIdentified,
        NotAssessedCode.ClimbingModNotCalibrated, NotAssessedCode.OutdoorTarget, NotAssessedCode.LayerUnmeasured,
        NotAssessedCode.NpcGapUnmeasured, NotAssessedCode.RemovedLinkOnly, NotAssessedCode.NpcNavmeshMissing, NotAssessedCode.NpcWalkEndsBetweenBodies, NotAssessedCode.NpcWayClosedUnmeasured, NotAssessedCode.NpcWayRoundUnmeasured, NotAssessedCode.NpcShortWayUnread, NotAssessedCode.NpcShortWaysTooMany, NotAssessedCode.NpcWallUnmeasured, NotAssessedCode.NpcStepUnmeasured, NotAssessedCode.NpcDeepTopUnmeasured, NotAssessedCode.NpcOtherWayUnmeasured, NotAssessedCode.NpcFloatWallUnmeasured, NotAssessedCode.NpcHeadRoomUnmeasured, NotAssessedCode.NpcHeightUnread, NotAssessedCode.NpcNoneTiedToUse, NotAssessedCode.NpcListUnread, NotAssessedCode.NpcDefaultHeightMissing, NotAssessedCode.NpcNarrowingUnmeasured,
        NotAssessedCode.NpcNarrowWalkingGroundUnmeasured, NotAssessedCode.NpcDoorPositionOpen, NotAssessedCode.NavcutUnresolved, NotAssessedCode.ClosedDoorOnNpcRoute, NotAssessedCode.EntryBandUnmeasured, NotAssessedCode.EntrySideSenseUnmeasured, NotAssessedCode.SeatNamesNoEntrySide, NotAssessedCode.NpcNoStart, NotAssessedCode.NpcOnlyCreatures, NotAssessedCode.NpcListEmpty, NotAssessedCode.NpcPresenceUnread, NotAssessedCode.NpcRouteNotFound, NotAssessedCode.NpcNotThereAtLoad, NotAssessedCode.NpcStartsDead, NotAssessedCode.NpcNotAPerson, NotAssessedCode.NpcKindUnread, NotAssessedCode.NpcNoPersonBefore,
        NotAssessedCode.LastStretchUnmeasured, NotAssessedCode.SeatOpenSideUnmeasured, NotAssessedCode.NpcSeatUseUnmeasured, NotAssessedCode.PlayerStepUnmeasured, NotAssessedCode.PlayerBodyUnmeasured, NotAssessedCode.RunUpUnmeasured,
        NotAssessedCode.PlayerGapWalkUnmeasured, NotAssessedCode.SlopeUnmeasured, NotAssessedCode.JumpLimitsUnmeasured, NotAssessedCode.DropUnmeasured, NotAssessedCode.PickLengthUnmeasured,
        NotAssessedCode.PickLineStopUnmeasured, NotAssessedCode.SmallerOpeningsUnresolved, NotAssessedCode.ReservationUnmeasured, NotAssessedCode.EarlierScanWithoutValues, NotAssessedCode.NotImplemented,
    ];

    /// <summary>Whether a reason names a specific object, place, record or actor (rather than only a general calibration row).</summary>
    public static bool NamesSpecific(NotAssessedReason r) =>
        r.Parts.ContainsKey("object") || r.Parts.ContainsKey("place") || r.Parts.ContainsKey("unit") || r.Parts.ContainsKey("actor");

    /// <summary>The reasons in order. Every step is validated for the actor first; then the reports are ordered by the actor's
    /// own step order, specific before general, then the fixed order. A reason at two steps is kept at both, with its step,
    /// so the first failing step does not depend on the order the reports came in; only the same reason at the same step is
    /// one report. The first is the outcome's reason, the rest its <see cref="AccessOutcome.AlsoWithheldBy"/>.</summary>
    public static IReadOnlyList<AccessWithheld> Sort(ActorClass c, IEnumerable<(AccessStep Step, NotAssessedReason Reason)> withheld)
    {
        var all = withheld.ToList();
        var steps = AccessSteps.Of(c).ToList();
        foreach (var w in all)
        {
            if (!steps.Contains(w.Step)) throw new ArgumentException($"the step {w.Step} is not a step of a {c} use");
            if (w.Reason is null) throw new ArgumentException($"a report at the step {w.Step} names no reason");
        }
        // two walks may name the same thing: it is one report
        for (int i = 0; i < all.Count; i++)
            for (int j = all.Count - 1; j > i; j--)
                if (all[i].Step == all[j].Step && NotAssessedReason.One(all[i].Reason, all[j].Reason) is { } one) { all[i] = (all[i].Step, one); all.RemoveAt(j); }
        // what the reasons were found with is said after them
        return all.OrderBy(w => AccessDoorPoseWords.IsLimit(w.Reason) ? 1 : 0).ThenBy(w => steps.IndexOf(w.Step))
                  .ThenBy(w => NamesSpecific(w.Reason) ? 0 : 1)
                  .ThenBy(w => Rank(w.Reason.Code))
                  .ThenBy(w => w.Reason.Sentence, StringComparer.Ordinal)
                  .Select(w => new AccessWithheld(w.Step, w.Reason))
                  .Distinct()
                  .ToList();
    }

    /// <summary>The not-assessed outcome several reasons make: the first report's step and reason, the others with their own
    /// steps.</summary>
    public static AccessOutcome Outcome(ActorClass c, IEnumerable<(AccessStep Step, NotAssessedReason Reason)> withheld)
    {
        var sorted = Sort(c, withheld);
        if (sorted.Count == 0) throw new ArgumentException("a not-assessed outcome needs at least one reason");
        return new AccessOutcome(AccessOutcomeKind.NotAssessed, sorted[0].Step, sorted[0].Reason) { AlsoWithheldBy = sorted.Skip(1).ToList() };
    }

    static int Rank(NotAssessedCode code)
    {
        for (int i = 0; i < Fixed.Count; i++) if (Fixed[i] == code) return i;
        throw new ArgumentException($"the not-assessed code {code} has no place in the fixed order");
    }
}

/// <summary>One reason a verdict is withheld, at the step where it stops it.</summary>
public sealed record AccessWithheld(AccessStep Step, NotAssessedReason Reason)
{
    public override string ToString() => $"{Step}: {Reason}";
}

/// <summary>A sentence a modder reads about a result that is not settled (plan 11.1): what this scan established, with its
/// numbers and names, then the one outcome still open and what it depends on. Both parts are required.</summary>
public sealed record AccessSentence(string Established, string StillOpen)
{
    public string Text => Established + " " + StillOpen;
    public override string ToString() => Text;
}

/// <summary>The wording rule of plan 11.1 and 11.2 for every sentence a modder can see in the access contracts, stated once:
/// both parts present and ending in a full stop, none of the bare phrases that say only that something was not settled, and
/// no instruction to the modder to scan or run anything.</summary>
public static class AccessWording
{
    /// <summary>Phrases that fail alone (plan 11.1); a visible sentence never contains them.</summary>
    public static readonly IReadOnlyList<string> BarePhrases = ["not assessed", "has not been measured", "not tested", "unknown", "cannot tell"];

    static readonly Regex Instruction = new(
        @"\b(re-?scan\w*|re-?run\w*|scan (again|both|this cell|it|each)|run (again|it|skywright)|please|try (again|to|scanning|running))\b|(^|[.;:]\s+|,\s*then\s+)(scan|run|check|open|load|review|try)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The first fault of a visible sentence, or null.</summary>
    public static string? Problem(AccessSentence s)
    {
        if (string.IsNullOrWhiteSpace(s.Established)) return "the sentence says nothing about what was established";
        if (string.IsNullOrWhiteSpace(s.StillOpen)) return "the sentence says nothing about what is still open";
        foreach (var part in new[] { s.Established, s.StillOpen })
        {
            if (!part.TrimEnd().EndsWith('.')) return $"the part \"{part}\" does not end with a full stop";
            if (BarePhrases.FirstOrDefault(p => part.Contains(p, StringComparison.OrdinalIgnoreCase)) is { } bare) return $"the part \"{part}\" says \"{bare}\"";
            if (Instruction.Match(part) is { Success: true } m) return $"the part \"{part}\" tells the modder to act (\"{m.Value.Trim()}\")";
        }
        return null;
    }
}

/// <summary>How open one side of a seat is, measured round the seat's own shape.</summary>
public enum SeatSideOpening { Open, Narrowed, Closed }

/// <summary>The enclosure part of the seat decision of plan 11.6 and 11.7, as the lab measured it: the entry flags do not
/// decide it, the four physical sides do. It needs an observation of each of the four sides (front, back, left, right), the
/// sides the seat's markers do not allow included, and refuses anything else. Every side closed is a loss (the lab's
/// enclosure). A side physically open only removes the claim of total enclosure (<see cref="Verdict.NotEnclosed"/>): it proves
/// no way to that side, no prompt for the player and no sit, so it never earns a step, an accessible verdict or a use that
/// works again; those come from the remaining steps passing in their own right. A narrowed side and none open is
/// <see cref="Verdict.InBetween"/> (<see cref="NotAssessedCode.LastStretchUnmeasured"/>).</summary>
public static class AccessSeatSides
{
    public enum Verdict { NotEnclosed, Lost, InBetween }

    /// <summary>The four physical sides of a seat, by the word a sentence uses for each.</summary>
    public static readonly IReadOnlyList<string> Sides = ["front", "back", "left", "right"];

    public static Verdict Of(IReadOnlyDictionary<string, SeatSideOpening> sides)
    {
        ArgumentNullException.ThrowIfNull(sides);
        if (sides.Keys.FirstOrDefault(k => !Sides.Contains(k)) is { } odd)
            throw new ArgumentException($"A seat has no side called \"{odd}\"; its sides are front, back, left and right.");
        var missing = Sides.Where(k => !sides.ContainsKey(k)).ToList();
        if (missing.Count > 0)
            throw new ArgumentException($"An enclosure is declared only from an observation of all four sides of a seat, and its {Join(missing)} {(missing.Count == 1 ? "was" : "were")} not observed.");
        if (sides.Values.Any(v => !Enum.IsDefined(v))) throw new ArgumentException("A seat side has an opening that does not exist.");
        return sides.Values.Any(v => v == SeatSideOpening.Open) ? Verdict.NotEnclosed
             : sides.Values.All(v => v == SeatSideOpening.Closed) ? Verdict.Lost : Verdict.InBetween;
    }

    static string Join(IReadOnlyList<string> words) => words.Count == 1 ? words[0] : string.Join(", ", words.Take(words.Count - 1)) + " and " + words[^1];
}

/// <summary>The other sentences a modder reads about access results, each in the two parts of plan 11.1 (what this scan
/// established, then what is open or what the lab saw), made only here.</summary>
public static class AccessSentences
{
    /// <summary>Why it is not known whether an invisible box stops an NPC, said after a sentence that has named the box.</summary>
    public static string BoxUnknown(AccessUnsettledBox b) => b.Why switch
    {
        AccessBoxUnknown.BaseNotFound => "Its base object is in no plugin of this load order, and n",
        AccessBoxUnknown.BaseDeleted => "The record of its base object is deleted, and n",
        AccessBoxUnknown.BaseHasModel => "Its base object has a model as well, and n",
        AccessBoxUnknown.BaseModelUnread => "The model its base object names could not be read, and n",
        AccessBoxUnknown.Shape => b.Word == "sphere" ? "N" : "Only the box round this shape is known here, and n",
        AccessBoxUnknown.LayerUnread => $"No plugin of this load order explains its collision layer (number {b.LayerIndex?.ToString(CultureInfo.InvariantCulture)}), and n",
        AccessBoxUnknown.Scale => $"It is placed at {b.Scale.ToString("0.##", CultureInfo.InvariantCulture)} times its size, and n",
        _ => $"It is {(b.Layer is { } l ? $"on the collision layer {l}" : "on no collision layer")}, and n",
    } + "othing measured shows whether it stops NPCs or carries them";

    /// <summary>The pace an NPC access result speaks for, said once per result (plan 13.111 ruling 4).</summary>
    public const string NpcPace = "These results are for NPCs at a walk; nothing is said here for an NPC that runs.";
    /// <summary>Whom head room was asked for where a faction owns the object, said once per result.</summary>
    public const string FactionMembers = "For an object a faction owns, head room was checked against the faction members the plugins name, including any NPC a quest can add; a script or a distribution file (such as SPID's) can add others, which SkyWright does not read.";

    /// <summary>Beside a loss measured for the room's own NPCs: whose members the use could not be judged for, and what keeps them from being known.</summary>
    public static string OwnersNotAllKnown(string target, string faction, string gap) => $"{target} belongs to {faction}, and {gap}.";

    /// <summary>Beside a result for an object the player owns: the player is no NPC, and nothing is measured for the player here. <paramref name="headRoom"/>: the result says what room was measured over a way.</summary>
    public static AccessSentence PlayerOwns(string target, bool headRoom) => new($"The player owns {target}.",
        headRoom ? "This check judges NPCs only; head room was checked for the tallest playable adult of default height." : "This check judges NPCs only.");

    /// <summary>What is said beside an outcome for something this check starts from no NPC for: whom the records send there, as far as they were read. No way was measured for a person among them, whatever the outcome is.</summary>
    public static string WhomTheRecordsSend(AccessObjectUsers? users, string target)
    {
        if (users is { Kind: AccessUsersKind.NotNamed }) return NoNpcTied(target).Text;
        if (users is { Kind: AccessUsersKind.People, People: var people })
            return people.Select(p => p.Actor).Distinct(StringComparer.Ordinal).Count() is var n && n <= 1
                ? $"The records identify a person as a user of {target}, and no way to it was checked for that person."
                : $"The records identify {n.ToString(System.Globalization.CultureInfo.InvariantCulture)} people as users of {target}, and no way to it was checked for any of them.";
        return $"Whether a person comes to {target} is not known: " + (users is { NotRead: { Count: > 0 } gaps } ? $"for it, or a marker that leads to it, {string.Join("; ", gaps.Select(Gap))}." : "whom the records send there was not read.");
        static string Gap(AccessUsersGap g) => g switch
        {
            AccessUsersGap.NamedOtherwise => "another record names it in a way that was not followed to an NPC, such as a quest, a condition or a script",
            AccessUsersGap.LinkNotTargeted => "an actor is linked to it, and none of that actor's packages goes to that link",
            AccessUsersGap.LinkFromObject => "another object is linked to it, and what that link is for was not read",
            AccessUsersGap.HolderNotKnown => "a package leads to it, and which actors have that package is not known",
            AccessUsersGap.KindNotRead => "someone who owns it or is sent there could not be told to be a person, an animal or a monster",
            AccessUsersGap.FactionOwner => "a faction owns it, and which of its members come there is not said",
            _ => "it has an owner of its own",
        };
    }

    /// <summary>Beside a clear way: the users by the records who start in the object's own room and did not get there, one sentence for each way they fell short. A starting point that a levelled list may fill is no certain NPC; that no way was found is no
    /// claim that one is blocked, and a way that only the pass which resolves every unknown in favour of access found is said as that. A starting point is named by its reference.</summary>
    public static IEnumerable<string> UsersNotReaching(IReadOnlyList<AccessUserNotReaching> them, string target) =>
        them.GroupBy(p => (Listed: p.Fill == AccessStartFill.LevelledList, How: p.Gap switch
            {
                AccessStartGap.NoPlace => $"no usable starting point was found there, so no way to {target} was measured from it",
                AccessStartGap.NoPlaceForSure => $"the check found a usable starting point there only when it treated uncertain places as open, so no way to {target} was confirmed from it",
                AccessStartGap.NoWayFound => $"no way to {target} was found from there",
                AccessStartGap.NotAtTheObject => $"the way found from there ends near {target}, with the last step not confirmed",
                AccessStartGap.InOneDoorPosition => $"the check found a way to {target} from there with the doors in one position, but could not confirm one for every position the doors might be in after loading",
                AccessStartGap.HangsOnDoor => $"the check could not confirm a way to {target} from there for every position the doors might be in after loading",
                _ => $"the check found a way to {target} from there only when it treated uncertain passages as open",
            })).Select(g =>
        {
            int n = g.Count(); var names = g.Select(p => p.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(); string many = n.ToString(System.Globalization.CultureInfo.InvariantCulture); bool named = names.Count == n && n <= 3;
            string where = string.Join(" and ", g.Select(p => AccessNames.Reference(p.Actor) ?? p.Actor).Order(StringComparer.Ordinal));
            string who = g.Key.Listed ? $"The records send whoever a levelled list may place at {where} in this room to {target}, and"
                : n == 1 ? $"The records identify {names[0]} as a user of {target}. {names[0]} starts in this room, and"
                : $"The records identify {(named ? $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}" : $"{many} NPCs who start in this room")} as users of {target}. {(named ? "They start in this room, and" : "For each of them,")}";
            return $"{who} {g.Key.How}.";
        });

    /// <summary>What is said beside an outcome for something whose users were read and are none.</summary>
    public static AccessSentence NoNpcTied(string target) => new(
        $"No NPC is tied to {target} in the records read.",
        $"Whether any NPC comes to {target} is not known, because no record of this load order says who does.");

    /// <summary>The reason head room is open for an NPC whose body the lab did not measure, naming the measured bodies nearest to it as
    /// <see cref="AccessCalibration.HeadRoomFor"/> gives them; null when that body was measured, whose reason is the row's own.</summary>
    public static NotAssessedReason? HeadRoomBodyUnmeasured(string thing, string mod, string height, string target, string actor, AccessActorScope body, AccessHeadRoomReading reading, AccessNpcGround.HeadRoomChoice chosen)
    {
        // these sentences put the object on the way to the target, which is shown for these three choices alone
        if (chosen is not (AccessNpcGround.HeadRoomChoice.OnlyHeadRoom or AccessNpcGround.HeadRoomChoice.LastStretch or AccessNpcGround.HeadRoomChoice.StartOnWay))
            throw new ArgumentException($"no way to the target is shown for a head-room object chosen by {chosen}, and this reason says there is one");
        if (reading.BodyMeasured) return null;
        static string Scale(AccessActorScope a) => a.LoadScale.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        static string? One(string which, IReadOnlyList<AccessActorScope> some) => some.Count == 0 ? null : $"a {which} one of {Scale(some[0])}";
        // the calibration lists the same bodies on both sides when the height was measured on another body
        (string, string) why = reading.NearestShorter.Count + reading.NearestTaller.Count == 0
                ? ("body", body.Body switch { AccessNpcBodyKind.Child => "child", AccessNpcBodyKind.Creature => "creature", _ => body.Gait switch { AccessGait.Run => "running NPC", AccessGait.Fight => "fighting NPC", _ => "NPC under a surface of that shape" } })
            : reading.NearestShorter.Count > 0 && reading.NearestTaller.Count > 0 && Scale(reading.NearestShorter[0]) == Scale(reading.NearestTaller[0]) ? ("scale", Scale(reading.NearestShorter[0]))
            : ("nearest", string.Join(" and ", new[] { One("shorter", reading.NearestShorter), One("taller", reading.NearestTaller) }.OfType<string>()));
        return NotAssessedReason.Of(NotAssessedCode.NpcHeadRoomUnmeasured, ("object", thing), ("mod", mod), ("height", height), ("target", target), ("actor", actor), (NotAssessedReason.ChosenPart, chosen.ToString()), why);
    }

    /// <summary>What the lab saw at its one front-only chair with a box in front (layout F, games useF1 and useF2b), stated
    /// once for every sentence that cites it: the lab's own box, not a fixture's.</summary>
    public const string LabFrontBox =
        "at the one chair tested in the lab, which allows entry from the front only, with a 100 by 34 unit box in front of it " +
        "the player was offered no use from in front, aimed from the west side and sat down, and the NPC began its entry about 104 units in front " +
        "and moved through the box as it sat down";

    /// <summary>What the lab saw at the same chair shape allowing both side entries, with the same box (layout S, games useS1
    /// and useS2b).</summary>
    public const string LabSideEntries =
        "with both side entries allowed and the same box, the player sat down from the west and the NPC came in from the east";

    /// <summary>What the lab saw with the chair enclosed on every side.</summary>
    public const string LabEnclosure =
        "inside a 370 by 370 unit box enclosing it the player was offered no use on four approaches and the NPC had not sat down after 30 seconds";

    /// <summary>What a result covers whose only starts are doors NPCs come in by.</summary>
    public static AccessSentence CoversFromDoors(string doors, string target) => new(
        $"This covers the walk to {target} from where NPCs come in through {doors}, and no more.",
        "Whether a certain NPC comes in there depends on that NPC's own way to the door.");

    /// <summary>A start that reaches the target with an unsettled door in one of its positions and is not proved in all of them: neither counted nor denied.</summary>
    public static AccessSentence StartsPastDoor(string starts, string target, string door, string mod, int others) => new(
        $"The check proved a way to {target} from {starts} with {door} from {mod}{(others == 0 ? "" : others == 1 ? " and 1 other door" : $" and {others} other doors")} in one position, but not in every position.",
        $"Where {(others == 0 ? "the door stands" : "these doors stand")} after a load is not settled, so that way is not counted.");

    /// <summary>Beside a clear way with a start no way was confirmed from, where the doors were judged as first taken and all in every position at once: that is not every combination, and no door is known to matter.</summary>
    public static string DoorsNotInEveryCombination(int doors, string target) => doors == 1
        ? $"The check read 1 door whose position after loading is not settled. It tested it in one position, and in a layout with every position occupied at once. Another position might allow a route to {target} from the starting points not shown to reach it."
        : $"The check read {doors} doors whose position after loading is not settled. It tested them in one position each, and in a layout with every position occupied at once. Other combinations might allow a route to {target} from the starting points not shown to reach it.";

    /// <summary>For a loss whose repairs are not the same in every position of an unsettled door: a repair that one position alone gave is not listed.</summary>
    public static AccessSentence RepairPastDoor(string door, string mod, int others) => new(
        $"Which changes would open the way depends on {door} from {mod}{(others == 0 ? "" : others == 1 ? " and 1 other door" : $" and {others} other doors")}: a change found to open it with {(others == 0 ? "the door" : "them")} in one position was not found to open it in every position.",
        $"Where {(others == 0 ? "the door stands" : "these doors stand")} after a load is not settled, so that change is not listed as a repair.");

    public static string ListHoldsNoNpc(string list, string target) => $"The records name {list} for {target}; the list holds no NPC, so there is no body to judge there.";

    /// <summary>What a result for the NPCs in a room leaves out: an NPC a record ties to the target who starts elsewhere. Where the same action on the target has a row for that NPC, the row is named, with why it is
    /// not assessed where it is not; else whose walk was not followed, or that no placement of the NPC was read. <paramref name="room"/>: for the one NPC that owns the target, whether the head room asked for takes that NPC's height into
    /// account; null where the NPC asks for no room here, so that the result says nothing about that NPC at all. <paramref name="atLoad"/>: what the records say of the NPC when the room loads; only one they show there starts there, and of any other the line says where the plugins place it.
    /// <paramref name="outdoors"/>: the plugins place the NPC outdoors, for which no answer about the room's load is read.</summary>
    public static AccessSentence DoesNotCover(string name, string target, string? startsIn, bool owner, string? namedBy, IReadOnlyList<(string? Package, AccessOutcome Outcome)> own, AccessNamedElsewhere? walked = null, bool? room = null, AccessAtLoad? atLoad = null, bool outdoors = false)
    {
        string tie = owner && namedBy is not null ? $"owns {target} and is named for it by {namedBy}" : owner ? $"owns {target}" : $"is named for {target}{(namedBy is null ? "" : $" by {namedBy}")}";
        string starts = $"{name} {tie}{(startsIn is null ? $"; no placement of {name} was read." : $" and {(outdoors ? "is placed outdoors" : $"{(atLoad == AccessAtLoad.On ? "starts" : "is placed")} in {startsIn}")}.")}";
        // every row of that NPC is reported: one through each package, and one of them may be assessed where another is not, or was not measured because the mods change when the target is there
        string One(AccessOutcome o) => o is { Kind: AccessOutcomeKind.NotAssessed, Reason: not null } ? $"is not assessed there: {AccessDoorPoseWords.WhyNot(o)}"
            : o.Kind == AccessOutcomeKind.StateChanged ? AccessStanding.TargetChanged(name, target) : "is assessed there.";
        return own.Count == 1 ? new(starts, $"{name} has a row of its own; it {One(own[0].Outcome)}")
            : own.Count > 1 ? new(starts, $"{name} has {own.Count} rows of its own. {string.Join(" ", own.Select(r => $"Through {r.Package ?? "no package"} it {One(r.Outcome)}"))}")
            : walked?.Outcome is { } o ? new(starts, (namedBy is null ? $"No package or quest alias read in this scan sends {name} there for this action. " : "")
                + (walked.HasAWay ? $"The way from there is clear for {name}; that {name} takes it is not said." : o == AccessOutcomeKind.StateChanged ? $"The way from there {AccessStanding.TargetChanged(name, target)}" : o == AccessOutcomeKind.NotAssessed ? $"The way from there is not assessed: {walked.WhyNot}" : $"The way from there was measured and is blocked for {name}."))
            : new(starts, (startsIn is null ? $"This result says nothing about {(room is null ? "" : "a walk of ")}{name}" : $"The walk of {name} from there was not followed, so this result says nothing about {(room is null ? name : "that walk")}")
                + (room == true ? $"; the head room it asks for takes the height of {name} into account." : "."));
    }

    /// <summary>The note of plan 11.7 on a use whose remaining steps pass in their own right: an object stands in front of the
    /// seat and a side is physically open. It names the open space and claims nothing else: no way to that side, no prompt and
    /// no sit. A use whose only support is this open space is not accessible; it carries
    /// <see cref="NotAssessedCode.SeatOpenSideUnmeasured"/> instead.</summary>
    public static AccessSentence SeatFrontBlockedSideOpen(string obj, string target, string side) => new(
        $"{obj} stands in front of {target}; the space on its {side} is still open.",
        $"That open space shows only that the seat is not enclosed, not which side a sitter uses: {LabFrontBox}; {LabSideEntries}.");

    /// <summary>The same note where only the bounds of an object whose model could not be read lie across the front: they say where it may be, and
    /// nothing of an object standing there.</summary>
    public static AccessSentence SeatFrontUnreadSideOpen(string obj, string target, string side) => new(
        $"The model of {obj} could not be read; its bounds lie across the front of {target}. The space on its {side} is still open.",
        $"That open space shows only that the seat is not enclosed, not which side a sitter uses: {LabFrontBox}; {LabSideEntries}.");

    /// <summary>Plan 11.6 as measured: every side of the seat physically enclosed, whatever its entry flags say. A loss, with
    /// the one layout the lab measured.</summary>
    public static AccessSentence SeatEverySideClosed(string target, string closedBy) => new(
        $"{target} is enclosed on every side by {closedBy}.",
        "At the one chair tested in the lab, enclosed by a 370 by 370 unit box, four approaches gave the player no prompt and the NPC had not sat down after 30 seconds.");

    /// <summary>Plan 10R.6: a proved "needed" for a plugin change in a world where a mesh file that differs between the two
    /// load orders could not be put back to the previous arm's file. The unit is needed among plugin changes only; what is open
    /// is whether it would still be needed with the earlier file. Refuses a mesh file as the needed unit and anything but mesh
    /// files as the ones kept.</summary>
    public static AccessSentence NeededAmongPluginChanges(RepairUnit unit, IReadOnlyList<RepairUnit> meshesKept)
    {
        if (unit.Kind == RepairUnitKind.MeshFile) throw new ArgumentException("needed among plugin changes is said of a plugin change, not of a mesh file");
        if (meshesKept.Count == 0) throw new ArgumentException("needed among plugin changes needs the mesh files that could not be put back");
        if (meshesKept.Any(m => m.Kind != RepairUnitKind.MeshFile)) throw new ArgumentException("only mesh files are kept in a needed-among-plugin-changes world");
        string name = unit.Label ?? throw new ArgumentException("needed among plugin changes names the plugin change by its label");
        bool one = meshesKept.Count == 1;
        var labels = meshesKept.Select(m => m.Label).ToList();
        string files = one ? labels[0] : string.Join(", ", labels.Take(labels.Count - 1)) + " and " + labels[^1];
        return new(
            $"{name} is needed among plugin changes: with every other plugin change undone and this one kept, the use stays out of reach.",
            $"{files} {(one ? "differs" : "differ")} between the two load orders and could not be put back to the earlier {(one ? "file" : "files")}, " +
            $"so whether {name} is still needed with the earlier {(one ? "file" : "files")} depends on {(one ? "that file's" : "those files'")} shape.");
    }

    /// <summary>Plan 2.10: an older saved result of another kind, reopened beside the access checks.</summary>
    public static readonly AccessSentence OlderDistanceOnly = new(
        "This result was saved by a check that measured distances between objects only.",
        "Whether those objects keep a player or an NPC from a use depends on the access checks, which this saved result does not hold.");
}

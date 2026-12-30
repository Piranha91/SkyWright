using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

// WHO QUALIFIES, AND WHICH CELLS ARE MEASURED (plan 2026-12-21 interaction access, sections 2.2 and 2.3; stage S1 items 3 to 5).
// The types a population and a cell decision are saved in, and the cell rule itself (pure: two views' units in, the differing
// units out). Which references a view holds and which plugin's record wins is the order walk's
// (_geometry-harness/_shared/AccessOrderRead.cs); these records are what it hands on.

/// <summary>Why a use is in the population (plan 2.2, the evidence class kept on each NPC use).</summary>
public enum AccessEvidenceClass
{
    /// <summary>A package or a quest alias names the target.</summary>
    NamedByPackageOrAlias,
    /// <summary>Furniture in a cell where actors are placed.</summary>
    FurnitureInCellWithActors,
    /// <summary>Furniture NPCs could use (no actor is placed in the cell, nothing names it).</summary>
    FurnitureNpcsCouldUse,
    /// <summary>An idle marker or a load door NPCs walk to.</summary>
    NpcWalkTarget,
    /// <summary>A player use (doors, activators, containers, flora and trees, loose items, furniture).</summary>
    PlayerUse,
}

/// <summary>What a target is, for the use's action.</summary>
public enum AccessTargetKind { Furniture, IdleMarker, LoadDoor, NamedReference, Door, Activator, Container, Flora, Tree, Item }

/// <summary>The action word of a use's identity (AccessIdentity.Use).</summary>
public static class AccessActions
{
    public const string Use = "use", Sit = "sit", Lean = "lean", Lay = "lay", Open = "open", Idle = "idle", Reach = "reach",
                        Activate = "activate", Harvest = "harvest", Take = "take";

    /// <summary>Whether a use is an NPC's walk to a load door: the one thing NPCs open that this check follows.</summary>
    public static bool IsLoadDoor(AccessUse use) => use.Kind == AccessCheckKind.NpcAccess && use.Action == Open;

    /// <summary>The action for a target kind; furniture by the animation of its first allowed entry (use when unknown).</summary>
    public static string For(AccessTargetKind kind, string? animation = null) => kind switch
    {
        AccessTargetKind.Furniture => animation?.ToLowerInvariant() switch { "lean" => Lean, "lay" or "sleep" => Lay, "sit" => Sit, _ => Use },
        AccessTargetKind.IdleMarker => Idle,
        AccessTargetKind.LoadDoor or AccessTargetKind.Door or AccessTargetKind.Container => Open,
        AccessTargetKind.NamedReference => Reach,
        AccessTargetKind.Activator => Activate,
        AccessTargetKind.Flora or AccessTargetKind.Tree => Harvest,
        AccessTargetKind.Item => Take,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}

/// <summary>Whom the records send to an object itself, whoever else is in its room: nobody they name; somebody, but not all of them could be read; a person among them; or animals and monsters only, every one read.</summary>
public enum AccessUsersKind { NotNamed, NotRead, People, CreaturesOnly }

/// <summary>Which record sends an actor: the object's owner, a package of the actor's own, one a quest alias gives, or one of its default package list.</summary>
public enum AccessUserTie { Owner, Package, AliasPackage, DefaultPackageList }

/// <summary>What that record leads to: the object itself, the actor's link to it, or a marker from which links lead on to it.</summary>
public enum AccessUserWay { Object, Link, Path }

/// <summary>An animal or monster the records send to an object: its placed reference (its NPC record where none is placed), its name, by which record and by what way.</summary>
public sealed record AccessObjectUser(string Actor, string Name, AccessUserTie Tie, AccessUserWay Way);

/// <summary>A person the records send to an object: the placed reference (the NPC record where none is placed), its name, by which record and by what way, and what the records say of whether it is there at load. That it is a user
/// says neither that it is there nor that a way was measured for it.</summary>
/// <param name="AtLoad">Whether it is there when its place loads, as its own flag and the switches it hangs on give it; null: no plugin places it.</param>
/// <param name="StartsDisabled">Its own flag, which counts for nothing where it hangs on a switch.</param>
/// <param name="Switch">The enable parent, or null; <paramref name="SwitchAtLoad"/>: whether that is on (<c>NotDecided</c>: not read).</param>
/// <param name="Elsewhere">Its room, or its cell outdoors, where that is not the object's; null: the same room, or not placed.</param>
public sealed record AccessPersonUser(string Actor, string Name, AccessUserTie Tie, AccessUserWay Way, AccessAtLoad? AtLoad = null, bool StartsDisabled = false, string? Switch = null, AccessAtLoad? SwitchAtLoad = null, string? Elsewhere = null);

/// <summary>What of an object's users was not read, for the object or for a marker that leads on to it: a record that names it in no package target, an actor's link that no package of its own goes to, another object's link, a
/// package whose holder is not known, an actor whose kind was not read, a faction that owns it, or the owner of a marker on the way.</summary>
public enum AccessUsersGap { NamedOtherwise, LinkNotTargeted, LinkFromObject, HolderNotKnown, KindNotRead, FactionOwner, PathOwner }

/// <summary>Whom the records send to an object (<see cref="AccessUsersKind"/>), with the animals and monsters among them, the persons, and what was not read. That no record names a user does not say that nobody uses it: an owner of its room and a script
/// that picks a user while the game runs are not read.</summary>
public sealed record AccessObjectUsers(AccessUsersKind Kind, IReadOnlyList<AccessObjectUser> Creatures)
{
    /// <summary>Whether an actor among them is sent by its default package list alone.</summary>
    public bool ByDefaultListAlone => Creatures.GroupBy(c => c.Actor, StringComparer.Ordinal).Any(g => g.All(c => c.Tie == AccessUserTie.DefaultPackageList));
    public IReadOnlyList<AccessPersonUser> People { get; init; } = [];
    public IReadOnlyList<AccessUsersGap> NotRead { get; init; } = [];
    public bool Equals(AccessObjectUsers? o) => o is not null && Kind == o.Kind && Creatures.SequenceEqual(o.Creatures) && People.SequenceEqual(o.People) && NotRead.SequenceEqual(o.NotRead);
    public override int GetHashCode() => HashCode.Combine(Kind, Creatures.Count, People.Count, NotRead.Count);
}

/// <summary>One use in the population: its identity (actor or class and, for a package or alias, its origin), what the target
/// is, why it is in (a plain sentence), its evidence class, and for a package owner the cell its actor is placed in.</summary>
public sealed record AccessCandidateUse(AccessUse Use, string Cell, AccessTargetKind TargetKind, string Inclusion, AccessEvidenceClass Evidence,
                                        string? ActorPlace = null)
{
    /// <summary>The record and model used to name the action, before any walks are attempted.</summary>
    public AccessSeatRead? Furniture { get; init; }

    /// <summary>Whether the records place the NPC of a named use outdoors, where this check reads no ground; false for one in a room and for one no plugin places.</summary>
    public bool ActorOutdoors { get; init; }

    /// <summary>For a use named by a package, the package's form key: the row identity's key (plan 13.7), where the use's
    /// origin is the package's name a modder reads. Two packages may share an editor id; never their form keys.</summary>
    public FormKey? Package { get; init; }

    /// <summary>For a named use, the readable name of what names it (the package's editor id, or the quest alias and package),
    /// shown to the modder; never part of the identity (plan 13.18).</summary>
    public string? OriginName { get; init; }

    /// <summary>For a NPC use by the room's NPCs (<see cref="AccessActors.NpcsInRoom"/>): the actors the records tie to it, so
    /// a verdict can say whom it speaks for (plan 13.70 (3), (4)). Null for the player's uses and for a use named for one actor
    /// (that use speaks for its actor), and when the reader that listed the use did not read them.</summary>
    public AccessSpeaksFor? SpeaksFor { get; init; }

    /// <summary>For a use by the room's NPCs: whom the records send to the object itself. Null: the reader did not ask.</summary>
    public AccessObjectUsers? Users { get; init; }

    /// <summary>The NPCs the records tie to this use, whom its verdict speaks for (plan 13.70 (3), 13.71 (4)): for a named use
    /// its actor; for a use by the room's NPCs the NPCs placed in the room and any NPC a record names for the use. Visitors who
    /// come through a door and whom no record names are never listed. Null: the reader gave no list, so no NPC's height is
    /// known for the use.</summary>
    public IReadOnlyList<AccessUseActor>? Actors { get; init; }

    /// <summary>Creatures placed in the use's room, not among the actors an NPC use speaks for and not judged (plan 13.70 (4)).</summary>
    public int CreaturesNotJudged { get; init; }

    /// <summary>Mannequins placed in the use's room, not among the actors an NPC use speaks for and not judged (plan 13.70 (4)).</summary>
    public int MannequinsNotJudged { get; init; }

    /// <summary>Bodies placed in the use's room by a record that says they start dead: they use nothing, so they are not judged.</summary>
    public int DeadNotJudged { get; init; }
}

/// <summary>How the records tie an NPC to a use (plan 13.70 (3)): placed in the use's room, or named for the use by a record
/// (its owner, a package's target, a quest alias).</summary>
public enum AccessActorTie { Placed, Named }

/// <summary>One NPC a use's verdict speaks for (plan 13.71 (4)): its placed reference, its name, its race's height, its own
/// height setting and its placed reference's scale, each on its own and never multiplied into one figure (a calibration row
/// matches a measured body part by part), how the records tie it to the use, and its body kind. A height the reader could
/// not read is null, and <see cref="NotReadWhy"/> says why in one sentence.</summary>
public sealed record AccessUseActor(FormKey Actor, string Name, float? RaceHeight, float? OwnHeight, float PlacedScale, AccessActorTie Tie)
{
    public AccessNpcBodyKind Body { get; init; } = AccessNpcBodyKind.Adult;
    public string? NotReadWhy { get; init; }
    /// <summary>Whether the records say it is an NPC who is there: false for one a levelled list picks when the game loads, the members of a
    /// faction and one whose presence was not read. Such an actor stays in the assessment and is never counted as a known NPC.</summary>
    public bool KnownNpc { get; init; } = true;
    /// <summary>Whether it stands for the members of a faction that owns the target: no NPC itself, and none of the room's.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] public bool Faction { get; init; }
    /// <summary>For the one NPC that owns the target, wherever it starts: what it asks of the way to the target as its owner, by the records of this setup. Null: it owns nothing here, or it is the player.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public AccessFactionMembers? AsOwner { get; init; }
    /// <summary>For <see cref="Faction"/>: the members' bodies. Null: the reader does not list them.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public AccessFactionMembers? Members { get; init; }
    /// <summary>Whether the actor is there when its room loads rests on an enable chain that could not be read to its end. What it is, is a question of
    /// its own (<see cref="KnownNpc"/>).</summary>
    public bool PresenceUnread { get; init; }
    /// <summary>The NPCs a levelled list can put here: the game picks one of them when the room loads, so the actor has no body of its own and every one of theirs is asked about. Null: no list picks it.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public AccessPossibleNpcs? Possible { get; init; }
    /// <summary>Why the NPCs a levelled list can put here were not all read (one sentence); null where they were, or where no list picks it.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? ListNotRead { get; init; }
    /// <summary>Every body that can stand here: its own, or each of <see cref="Possible"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public IEnumerable<AccessUseActor> Each => Possible is { } p ? p.Bodies.Select(b => b.Body) : [this];
    /// <summary>Whether it owns the target, the packages and quest aliases that name it for the target, and the room its placed record stands in. Null: none, or not read.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] public bool Owner { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? NamedBy { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? StartsIn { get; init; }
    /// <summary>The outdoor cell its placed record stands in (form key); null for one in a room, and for one no plugin places.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? OutdoorCell { get; init; }
    /// <summary>Whether its placed record says it starts dead: a dead body walks nowhere, so no way of its own is measured.</summary>
    public bool StartsDead { get; init; }
    /// <summary>For an actor a record names for a use whose own records say it is no person: a creature or a mannequin. Nothing of it is judged.</summary>
    public AccessSpokenForKind? NotAPerson { get; init; }
    /// <summary>Its race's record and that record's name, and its sex (null: not read). Equal heights do not make two bodies the same.</summary>
    public FormKey? Race { get; init; }
    public string? RaceName { get; init; }
    public AccessNpcSex? Sex { get; init; }

    /// <summary>Its body at a walk under a flat underside, every part apart, as the calibration's rows are asked about it; null where
    /// its heights were not read.</summary>
    public AccessActorScope? Walking => RaceHeight is { } race && OwnHeight is { } own
        ? new AccessActorScope(Body, race, own, PlacedScale, AccessUnderside.Flat, AccessGait.Walk) { Race = Race, RaceName = RaceName, Sex = Sex } : null;
}

/// <summary>The player's own record and reference, told by their exact keys and nothing else. The player owns things by record; no NPC check gives the player a body, a walk or a gap: the tallest playable adult stands for the room the player's races need.</summary>
public static class AccessPlayer
{
    public static readonly FormKey Record = FormKey.Factory("000007:Skyrim.esm"), Reference = FormKey.Factory("000014:Skyrim.esm");
    public static bool Is(FormKey? key) => key is { } k && (k == Record || k == Reference);
    /// <summary>The same for a key as a result saves it; text that is no key is not the player.</summary>
    public static bool Is(string? key) => FormKey.TryFactory(key, out var k) && Is(k);
}

/// <summary>The bodies of the NPCs in a faction that owns a target, each different one once and named by one NPC that has it: those the plugins put into it, and those a quest alias can. <paramref name="Gap"/>: what keeps them from all being
/// known, as a clause that names it; null where the plugins' records leave nothing open. No body and no gap is a faction known to have nobody in it. They ask for room over the way and are no evidence that one of them comes, sets out or is stopped.</summary>
public sealed record AccessFactionMembers(IReadOnlyList<AccessUseActor> Bodies, string? Gap)
{
    public bool Equals(AccessFactionMembers? o) => o is not null && Gap == o.Gap && Bodies.SequenceEqual(o.Bodies);
    public override int GetHashCode() => HashCode.Combine(Bodies.Count, Gap);
    /// <summary>What a use reads of them, without whose bodies they are: two setups with the same key ask for the same room.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string BodiesKey => Gap + "|" + string.Join(";", Bodies.Select(b => FormattableString.Invariant($"{b.Race} {b.Sex} {b.RaceHeight:R} {b.OwnHeight:R} {b.PlacedScale:R} {b.Body}")).Order(StringComparer.Ordinal));
}

/// <summary>One body of <see cref="AccessPossibleNpcs"/>, and which of the list's NPCs have it (their places in the list's order; one NPC has several where it takes its body from a list too).</summary>
public sealed record AccessPossibleBody(AccessUseActor Body, IReadOnlyList<int> Of)
{
    public bool Equals(AccessPossibleBody? o) => o is not null && Body == o.Body && Of.SequenceEqual(o.Of);
    public override int GetHashCode() => HashCode.Combine(Body, Of.Count);
}

/// <summary>One NPC of <see cref="AccessPossibleNpcs"/> (its place in the list's order) that can have the body of an animal or monster, or of a mannequin (<paramref name="Kind"/>), which is not judged. It
/// can have a person's body as well, where it takes its body from a list too.</summary>
public sealed record AccessPossibleLeftOut(string Name, AccessSpokenForKind Kind, int Of);

/// <summary>The NPCs a levelled list can put where one actor is placed: how many there are, each different body of a person among them, and which of them can have a body that is not judged. Which of them the
/// game picks is decided when the room loads, and nothing here says which.</summary>
public sealed record AccessPossibleNpcs(string List, int Npcs, IReadOnlyList<AccessPossibleBody> Bodies, IReadOnlyList<AccessPossibleLeftOut> LeftOut)
{
    public bool Equals(AccessPossibleNpcs? o) => o is not null && List == o.List && Npcs == o.Npcs && Bodies.SequenceEqual(o.Bodies) && LeftOut.SequenceEqual(o.LeftOut);
    public override int GetHashCode() => HashCode.Combine(List, Npcs, Bodies.Count, LeftOut.Count);

    /// <summary>What a use says of the actors levelled lists pick: once for all of one list whose bodies are the same, with the placed actors it is said of where there are several. At another scale the bodies are others.</summary>
    public static IReadOnlyList<string> Said(IEnumerable<AccessUseActor> actors, string target)
    {
        var res = new List<string>();
        foreach (var list in actors.Where(a => a.Possible is not null).GroupBy(a => a.Possible!.List, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var placed = list.OrderBy(a => a.Actor.ToString(), StringComparer.Ordinal).ToList(); bool scales = placed.Select(a => a.PlacedScale).Distinct().Count() > 1;
            string One(AccessUseActor a) => $"{a.Name} placed as {a.Actor}{(scales ? $" at scale {a.PlacedScale.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}" : "")}";
            foreach (var same in placed.GroupBy(a => (a.PlacedScale, a.Possible! with { Bodies = [.. a.Possible.Bodies.Select(b => b with { Body = b.Body with { Actor = FormKey.Null, Tie = AccessActorTie.Placed } })] })))
            {
                var these = same.ToList(); var starts = these.Select(a => a.StartsIn).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
                res.Add(these[0].Possible!.Said(target) + (placed.Count == 1 ? "" : these.Count == 1 ? $" This is said of {One(these[0])}{(starts.Count == 0 ? "" : $", who starts in {starts[0]}")}."
                    : $" This is said of {these.Count:N0} placed actors: {And([.. these.Select(One)])}.{(starts.Count == 0 ? "" : $" They start in {And(starts)}.")}"));
            }
        }
        return res;
    }

    internal static string And(IReadOnlyList<string> s) => s.Count < 2 ? string.Concat(s) : $"{string.Join(", ", s.Take(s.Count - 1))} and {s[^1]}";

    /// <summary>What a use says of them: whom the records list and which bodies were compared, and that neither a certain one's being there nor its walk is established.</summary>
    public string Said(string target)
    {
        if (Npcs == 0) return AccessSentences.ListHoldsNoNpc(List, target);
        bool one = Npcs == 1; string can = one ? "it can have" : "they can have";
        string bodies = LeftOut.Count > 0 ? (Bodies.Count == 1 ? $"the one person's body {can} was" : $"each of the {Bodies.Count:N0} different people's bodies {can} was")
            : Bodies.Count == 1 ? (one ? "its body was" : "the one body they share was") : one ? $"each of the {Bodies.Count:N0} different bodies it can have was" : $"each of their {Bodies.Count:N0} different bodies was";
        // an NPC whose every body is of one kind is of that kind; one that takes its body from a list can have this one or another
        var person = Bodies.SelectMany(b => b.Of).ToHashSet(); var kinds = LeftOut.ToLookup(x => x.Of, x => x.Kind);
        string apart = Apart(AccessSpokenForKind.Creature, "is an animal or monster", "are animals or monsters", "an animal or monster") + Apart(AccessSpokenForKind.Mannequin, "is a mannequin", "are mannequins", "a mannequin");
        string open = one && Bodies.Count + LeftOut.Count > 1 ? $" The game picks one from a levelled list, so which body it has when the cell loads, and whether it then walks to {target}, is not established."
            : $" Which of them is there when the cell loads, and whether that one walks to {target}, is not established.";
        return $"The records name {List} for {target}. It lists {Npcs:N0} possible NPC{(one ? "" : "s")}, and {bodies} compared with the bodies the lab measured.{apart}{open}";

        string Apart(AccessSpokenForKind kind, string isOne, string areMany, string body)
        {
            var of = LeftOut.Where(x => x.Kind == kind).ToList();
            var sure = of.Where(x => !person.Contains(x.Of) && kinds[x.Of].Count() == 1).ToList();
            return Line(sure, sure.Count == 1 ? isOne : areMany)
                 + Line([.. of.Where(x => !person.Contains(x.Of) && kinds[x.Of].Count() > 1)], $"can have the body of {body}")
                 + Line([.. of.Where(x => person.Contains(x.Of))], $"can also have the body of {body}");
        }
        string Line(List<AccessPossibleLeftOut> which, string what) => which.Count == 0 ? "" : $" {(one ? "It" : $"{which.Count:N0} of them")} {what}, which this check does not judge: "
            + $"{string.Join(", ", which.Take(3).Select(x => x.Name))}{(which.Count > 3 ? $" and {which.Count - 3:N0} more" : "")}.";
    }
}

/// <summary>How an actor a use speaks for is taken (plan 13.70 (4)): an NPC the verdict speaks for; a creature or a mannequin,
/// listed apart and not judged; one whose placed record says it starts dead, the same; or an actor whose kind or presence the records do
/// not let the reader tell.</summary>
public enum AccessSpokenForKind { Npc, Creature, Mannequin, NotRead, StartsDead, Possible }

/// <summary>One actor the records tie to a use by the room's NPCs: the placed actor's form key, its name (the NPC record's
/// editor id and form key), how the records tie it to the use (placed in the room, owner of the target, a package or a quest
/// alias, several joined by "; "), its kind, why it is not read (one sentence; null when read) and its heights.</summary>
public sealed record AccessSpokenFor(string Actor, string Name, string Tie, AccessSpokenForKind Kind, string? NotReadWhy, AccessActorHeight? Height)
{
    /// <summary>Its body: a child when its race's record says so, else an adult; a creature's is a creature's.</summary>
    public AccessNpcBodyKind Body { get; init; } = AccessNpcBodyKind.Adult;
    /// <summary>Whether it is placed in the use's room (else a record names it for the use).</summary>
    public AccessActorTie TiedBy { get; init; } = AccessActorTie.Placed;

    /// <summary>For <see cref="AccessSpokenForKind.Possible"/>: the NPCs a levelled list can put there; <see cref="ListNotRead"/>: why they were not all read.</summary>
    public AccessPossibleNpcs? Possible { get; init; }
    public string? ListNotRead { get; init; }
    /// <summary>For <see cref="AccessSpokenForKind.Creature"/>: whether the levelled list that picks it can put a mannequin there instead.</summary>
    public bool OrMannequin { get; init; }
    /// <summary>As <see cref="AccessUseActor.Owner"/>, <see cref="AccessUseActor.NamedBy"/> and <see cref="AccessUseActor.StartsIn"/>.</summary>
    public bool Owner { get; init; }
    public string? NamedBy { get; init; }
    public string? StartsIn { get; init; }
    /// <summary>As <see cref="AccessUseActor.OutdoorCell"/>.</summary>
    public string? OutdoorCell { get; init; }
    /// <summary>As <see cref="AccessUseActor.Faction"/>.</summary>
    public bool Faction { get; init; }
    /// <summary>As <see cref="AccessUseActor.Members"/>.</summary>
    public AccessFactionMembers? Members { get; init; }
    /// <summary>As <see cref="AccessUseActor.AsOwner"/>.</summary>
    public AccessFactionMembers? AsOwner { get; init; }

    /// <summary>The actor as the NPC check takes it (plan 13.71 (4)). Where the records do not say who or whether, its heights
    /// are left unread with the reason, so no measured end is claimed for it.</summary>
    public AccessUseActor ForCheck() =>
        new(FormKey.TryFactory(Actor, out var k) ? k : FormKey.Null, Name, Kind == AccessSpokenForKind.NotRead ? null : Height?.RaceHeight,
            Kind == AccessSpokenForKind.NotRead ? null : Height?.OwnHeight, Height?.PlacedScale ?? 1, TiedBy)
        {
            Possible = Possible, ListNotRead = ListNotRead, Owner = Owner, NamedBy = NamedBy, StartsIn = StartsIn, OutdoorCell = OutdoorCell, Faction = Faction, Members = Members, AsOwner = AsOwner,
            Body = Body, NotReadWhy = Possible is not null ? null : NotReadWhy ?? Height?.NotReadWhy, KnownNpc = Kind is AccessSpokenForKind.Npc or AccessSpokenForKind.StartsDead, StartsDead = Kind == AccessSpokenForKind.StartsDead,
            NotAPerson = Kind is AccessSpokenForKind.Creature or AccessSpokenForKind.Mannequin ? Kind : null,
            Race = Kind == AccessSpokenForKind.NotRead ? null : Height?.Race, RaceName = Kind == AccessSpokenForKind.NotRead ? null : Height?.RaceName,
            Sex = Kind == AccessSpokenForKind.NotRead ? null : Height?.Sex,
        };
}

/// <summary>Whom a use by the room's NPCs speaks for: every actor the records tie to it, in form key order. NPCs who arrive
/// through doors and whom no record names are not among them, and nothing is said about them.</summary>
public sealed record AccessSpeaksFor(IReadOnlyList<AccessSpokenFor> Actors)
{
    /// <summary>The NPCs the verdict speaks for.</summary>
    public IEnumerable<AccessSpokenFor> Npcs => Actors.Where(a => a.Kind == AccessSpokenForKind.Npc);
    /// <summary>Creatures, mannequins and bodies that start dead: listed, not judged.</summary>
    public IEnumerable<AccessSpokenFor> NotJudged => Actors.Where(a => a.Kind is AccessSpokenForKind.Creature or AccessSpokenForKind.Mannequin or AccessSpokenForKind.StartsDead);
    /// <summary>Actors whose kind, presence or tie the records do not let the reader tell.</summary>
    public IEnumerable<AccessSpokenFor> NotRead => Actors.Where(a => a.Kind == AccessSpokenForKind.NotRead && a.Members is not { Gap: null });

    /// <summary>The levelled lists that pick an actor of the use, each with how many NPCs it can place and the placed actors that take theirs from it.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string ListsText => string.Join("; ", Actors.Where(a => a.Possible is not null).GroupBy(a => (a.Possible!.List, a.Possible.Npcs)).OrderBy(g => g.Key.List, StringComparer.Ordinal)
        .Select(g => $"{g.Key.List}, {g.Key.Npcs:N0} possible NPC{(g.Key.Npcs == 1 ? "" : "s")}, for {AccessPossibleNpcs.And([.. g.Select(a => $"{a.Name} placed as {a.Actor}")])}"));

    /// <summary>One sentence a modder reads: whom the verdict speaks for, what is listed apart, what is not read.</summary>
    public string Text
    {
        get
        {
            var npcs = Npcs.ToList(); var apart = NotJudged.ToList(); var unread = NotRead.ToList();
            var s = new System.Text.StringBuilder(npcs.Count == 0 ? "For no NPC the records tie to it"
                : $"For the {(npcs.Count == 1 ? "NPC" : $"{npcs.Count} NPCs")} the records tie to it: {string.Join(", ", npcs.Select(a => $"{a.Name} ({a.Tie})"))}");
            if (apart.Count > 0) s.Append($"; not judged: {string.Join(", ", apart.Select(a => $"{a.Name} ({(a.Kind switch { AccessSpokenForKind.Creature => a.OrMannequin ? "a creature or a mannequin" : "a creature", AccessSpokenForKind.StartsDead => "dead when the room loads", _ => "a mannequin" })})"))}");
            foreach (var p in Actors.Where(a => a.Possible is not null)) s.Append(p.Possible!.Npcs == 0 ? $"; nobody from {p.Possible.List}, which names no NPC ({p.Tie})" : $"; one of {p.Possible.Npcs:N0} possible NPCs that {p.Possible.List} can place ({p.Tie})");
            if (unread.Count > 0) s.Append($"; not read: {string.Join(" ", unread.Select(a => a.NotReadWhy))}");
            return s.Append(". NPCs who come through a door and whom no record names are not claimed.").ToString();
        }
    }

    // value equality over the list, so two readings of the same use compare equal
    public bool Equals(AccessSpeaksFor? other) => other is not null && Actors.SequenceEqual(other.Actors);
    public override int GetHashCode() => Actors.Aggregate(Actors.Count, (h, a) => HashCode.Combine(h, a));
}

/// <summary>Why a candidate is out (plan 2.2 "Out, with reason").</summary>
public enum AccessExclusionReason
{
    /// <summary>The base is an editor marker (the record's Is-Marker flag, DetectorModel.ClassifyHost).</summary>
    EditorMarker,
    /// <summary>The target is not there when the area loads in the combined order (initially disabled, or an enable chain).</summary>
    NotThereAtLoad,
    /// <summary>The combined order disables or re-parents the target: its own outcome, not a loss.</summary>
    StateChangedByMod,
    /// <summary>The target is outdoors (this version measures interior cells).</summary>
    OutdoorTarget,
    /// <summary>The baseline does not hold the target at load, or has no start in the cell.</summary>
    BaselineDoesNotQualify,
    /// <summary>No plugin of the order defines the target's base.</summary>
    NoBaseRecord,
    /// <summary>A package or alias names a reference no plugin of the order places.</summary>
    NamedTargetNotPlaced,
}

public sealed record AccessExcludedCandidate(AccessCheckKind Kind, string Target, string Cell, AccessExclusionReason Reason, string Detail);

/// <summary>Where a use's things come from in each order: the plugin whose record wins (and the model file with its provider)
/// in the baseline and in the combined order (plan 2.3 "Saved per use"). A null plugin: the order does not hold it.</summary>
public sealed record AccessOrigin(string Thing, string? Baseline, string? Combined);

/// <summary>A use's baseline: the plugins it is (the target's last placer and its masters, or every base-game plugin for a
/// base-game target), whether it qualifies structurally (the target present at load and a start in the cell), and the
/// saved origins. The strict-pass part of qualification (plan 2.3) is stage S2's.</summary>
public sealed record AccessBaseline(string Placer, IReadOnlyList<string> Plugins, bool TargetPresent, bool StartExists,
                                    IReadOnlyList<AccessOrigin> Origins)
{
    public bool QualifiesStructurally => TargetPresent && StartExists;
}

/// <summary>A unit two orders can differ in (plan 2.2 "Cells").</summary>
public enum AccessUnitKind
{
    WalkingGround, Solid, Floor, BaseRecord,
    /// <summary>A model file, by the content of the bytes each arm reads for its path (plan 10R.6: "&lt;mod&gt;'s replacement of &lt;file&gt;").</summary>
    Mesh,
    /// <summary>A placed actor, by its placement (the start of every use named for it).</summary>
    Actor,
    /// <summary>An input of a use outside its target's record: who names the target, where its door leads (plan 10R.3).</summary>
    UseInput,
}

/// <summary>One unit the baseline and combined views of a cell disagree on: its kind, its key (a navmesh, a reference, a base)
/// and what each view holds (a token naming the winning plugin and content; null: the view does not hold it).</summary>
public sealed record AccessDifferingUnit(AccessUnitKind Kind, string Key, string? Baseline, string? Combined);

/// <summary>The mesh rule of plan 2.3: both orders read the load order's winning file, and a file read in full is "as read" in
/// both; the one exception is a file whose provider also ships a plugin that is in the combined order and not in the
/// baseline, which is an unknown shape in the baseline. A provider that ships no plugin (a mesh replacer) never makes the
/// shape unknown (plan section 8's limit).</summary>
public static class AccessMeshRule
{
    /// <summary>The plugins the provider ships that the combined order loads and the baseline does not (empty: the file is
    /// as read in the baseline).</summary>
    public static IReadOnlyList<string> PluginsOutsideBaseline(IEnumerable<string> providerPlugins, Func<string, bool> inCombined, Func<string, bool> inBaseline) =>
        providerPlugins.Where(p => inCombined(p) && !inBaseline(p)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();

    public static bool UnknownInBaseline(IEnumerable<string> providerPlugins, Func<string, bool> inCombined, Func<string, bool> inBaseline) =>
        PluginsOutsideBaseline(providerPlugins, inCombined, inBaseline).Count > 0;
}

/// <summary>The cell rule: a cell is measured for a baseline when its baseline view and its combined view differ in walking
/// ground, in a present solid, in a floor, or in a base record of something present.</summary>
public static class AccessCellRule
{
    /// <summary>Every differing unit, by kind then key (ordinal). Each view maps (kind, key) to its token.</summary>
    public static IReadOnlyList<AccessDifferingUnit> Differing(IReadOnlyDictionary<(AccessUnitKind Kind, string Key), string> baseline,
                                                               IReadOnlyDictionary<(AccessUnitKind Kind, string Key), string> combined)
    {
        var res = new List<AccessDifferingUnit>();
        foreach (var k in baseline.Keys.Union(combined.Keys))
        {
            baseline.TryGetValue(k, out var b); combined.TryGetValue(k, out var c);
            if (!string.Equals(b, c, StringComparison.Ordinal)) res.Add(new AccessDifferingUnit(k.Kind, k.Key, b, c));
        }
        return res.OrderBy(u => u.Kind).ThenBy(u => u.Key, StringComparer.Ordinal).ToList();
    }

    public static bool Measured(IReadOnlyList<AccessDifferingUnit> differing) => differing.Count > 0;
}

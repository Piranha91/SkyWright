using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

// WHICH INTERACTIONS THE NPC ACCESS CHECK ANSWERS (rescue plan 2026-12-30, section 3 A). One interaction is one object with the
// people who would walk to it: each person the records send there who stands in the room, everyone they send from elsewhere
// together, or, where they name nobody, any adult who comes in. What is left out is left out here, with its reason, and is never
// counted as "not assessed".

/// <summary>Why an object is no NPC interaction. None of these is a gap in what was read.</summary>
public enum NpcExclusion
{
    /// <summary>The records send animals or monsters to it and no person.</summary>
    CreaturesOnly,
    /// <summary>Only a quest refers to it: no package sends an NPC there (a trigger for the player, a quest's marker).</summary>
    NobodySent,
    /// <summary>Everyone the records send starts dead.</summary>
    StartsDead,
    /// <summary>It is not there when the room loads.</summary>
    NotThereAtLoad,
}

/// <summary>Who walks: a person who stands in the room, people the records send from elsewhere, or any adult who comes in.</summary>
public enum NpcWalkerKind { InRoom, FromElsewhere, Anyone }

/// <summary>One interaction to answer. <paramref name="Actor"/>: the placed person for <see cref="NpcWalkerKind.InRoom"/>, else null.</summary>
public sealed record NpcInteraction(string Cell, FormKey Target, AccessTargetKind Kind, string Action, NpcWalkerKind Walker, FormKey? Actor)
{
    /// <summary>The people the records send, by name (none for <see cref="NpcWalkerKind.Anyone"/>).</summary>
    public IReadOnlyList<string> People { get; init; } = [];
    /// <summary>The bodies the way must have room for, beside the tallest playable adult.</summary>
    public IReadOnlyList<AccessUseActor> Bodies { get; init; } = [];
    /// <summary>What of the object's users was not read; the interaction stays in scope.</summary>
    public IReadOnlyList<AccessUsersGap> UsersNotRead { get; init; } = [];
    /// <summary>Whether its being there rests on a switch that could not be read to its end.</summary>
    public bool PresenceUnread { get; init; }
    public AccessSeatRead? Furniture { get; init; }

    public string Key => $"{Cell}|{Target}|{Action}|{Actor?.ToString() ?? Walker.ToString()}";
    public bool IsSeat => Action is AccessActions.Sit or AccessActions.Lay;
}

public sealed record NpcLeftOut(string Cell, FormKey Target, AccessTargetKind Kind, string Action, NpcExclusion Why);

/// <summary>What the records say of an object beyond its uses. <paramref name="AtLoad"/>: whether it is there when the room loads. <paramref name="ForCreatures"/>: whether
/// it is furniture that states no user and that the records send creatures to, and no person, wherever it is placed. <paramref name="PlaceMarker"/>: whether it marks a place to stand.</summary>
public sealed record NpcObjectFacts(Func<FormKey, AccessAtLoad?> AtLoad, Func<FormKey, bool> ForCreatures, Func<FormKey, bool> PlaceMarker);

/// <summary>The interactions of one room, from the uses the load order's reader lists.</summary>
public static class NpcInteractions
{
    public static (IReadOnlyList<NpcInteraction> Asked, IReadOnlyList<NpcLeftOut> Out) Of(string cell, IEnumerable<AccessCandidateUse> uses, NpcObjectFacts facts)
    {
        var asked = new List<NpcInteraction>(); var outs = new List<NpcLeftOut>();
        foreach (var target in uses.Where(u => u.Use.Kind == AccessCheckKind.NpcAccess).GroupBy(u => (u.Use.Target, u.Use.Action)))
        {
            // the room's own row carries whom the records send to the object; the rows named for one actor carry that actor's body
            var room = target.First(u => AccessActors.IsToken(u.Use.ActorOrClass));
            var named = target.Where(u => !AccessActors.IsToken(u.Use.ActorOrClass)).SelectMany(u => u.Actors ?? []).Concat(room.Actors ?? [])
                              .GroupBy(a => a.Actor).ToDictionary(g => g.Key, g => g.First());
            var key = FormKey.Factory(target.Key.Target);
            var users = room.Users;
            void Out(NpcExclusion why) => outs.Add(new(cell, key, room.TargetKind, target.Key.Action, why));
            var there = facts.AtLoad(key);
            if (there is AccessAtLoad.Off or AccessAtLoad.Deleted) { Out(NpcExclusion.NotThereAtLoad); continue; }
            if (users?.Kind == AccessUsersKind.CreaturesOnly) { Out(NpcExclusion.CreaturesOnly); continue; }
            var people = (users?.People ?? []).Where(p => !AccessPlayer.Is(p.Actor)).GroupBy(p => p.Actor, StringComparer.Ordinal).Select(g => g.First()).ToList();
            var alive = people.Where(p => !(FormKey.TryFactory(p.Actor, out var k) && named.TryGetValue(k, out var a) && a.StartsDead)).ToList();
            if (people.Count > 0 && alive.Count == 0) { Out(NpcExclusion.StartsDead); continue; }
            if (people.Count == 0 && room.TargetKind == AccessTargetKind.Furniture && facts.ForCreatures(key)) { Out(NpcExclusion.CreaturesOnly); continue; }
            // a quest that refers to a note, a chest or a trigger sends nobody to it; one that refers to a marked place may
            if (people.Count == 0 && room.TargetKind == AccessTargetKind.NamedReference && !facts.PlaceMarker(key) && !(users?.NotRead ?? []).Any(PackageSends)) { Out(NpcExclusion.NobodySent); continue; }

            NpcInteraction New(NpcWalkerKind walker, FormKey? actor, IReadOnlyList<AccessPersonUser> who) => new(cell, key, room.TargetKind, target.Key.Action, walker, actor)
            {
                People = [.. who.Select(p => p.Name).Distinct(StringComparer.Ordinal)], Bodies = [.. who.Select(p => FormKey.TryFactory(p.Actor, out var k) ? named.GetValueOrDefault(k) : null).OfType<AccessUseActor>()],
                UsersNotRead = users?.NotRead ?? [], PresenceUnread = there == AccessAtLoad.NotDecided, Furniture = room.Furniture,
            };
            // someone who is not there when the room loads comes in later, as a visitor does
            var here = alive.Where(p => p.Elsewhere is null && p.AtLoad == AccessAtLoad.On).ToList();
            foreach (var p in here) asked.Add(New(NpcWalkerKind.InRoom, FormKey.Factory(p.Actor), [p]));
            var others = alive.Except(here).ToList();
            if (others.Count > 0) asked.Add(New(NpcWalkerKind.FromElsewhere, null, others));
            if (alive.Count == 0) asked.Add(New(NpcWalkerKind.Anyone, null, []));
        }
        return (asked, outs);
    }

    /// <summary>Whether what was not read of an object's users is a package that goes to it: somebody walks there, and who is not known.</summary>
    static bool PackageSends(AccessUsersGap gap) => gap is AccessUsersGap.HolderNotKnown or AccessUsersGap.LinkNotTargeted or AccessUsersGap.KindNotRead;
}

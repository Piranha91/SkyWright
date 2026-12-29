using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

namespace HarnessShared;

// WHO IS IN A FACTION THAT OWNS AN OBJECT, by the winning records of a setup: an NPC whose own faction entries, or its template's where the record takes them from there, name the
// faction at a rank that counts, and an NPC a quest alias can put into it. Scripts and files outside the plugins can add others; they are not read.
public sealed partial class AccessOrderRead
{
    /// <summary>For one setup: per faction, every NPC record one of whose sources names it, with the rank each source gives (null: none) and why the sources are not all known; the placed NPCs whose sources are not
    /// all known, who may be in any faction; and the aliases that give the faction.</summary>
    sealed record FactionIndex(Dictionary<FormKey, List<(FormKey Npc, List<sbyte?> Ranks, FormKey? List, string? Why)>> By, List<(FormKey Npc, string Why)> Unknown,
                               Dictionary<FormKey, List<(string Alias, FormKey? Forced, FormKey? Unique)>> Aliases, ILookup<FormKey, PlacedRef> Placed);
    readonly Dictionary<string, FactionIndex> _factionIndex = new(StringComparer.Ordinal);
    readonly Dictionary<(string Set, FormKey Faction, int Rank), AccessFactionMembers> _factionMembers = new();

    string FactionName(FormKey f) => $"the faction {_factions.GetValueOrDefault(f) ?? f.ToString()} ({f})";

    /// <summary>The aliases of each quest's winning record: an alias only an earlier version holds gives nothing and sends nobody, and neither does a deleted quest.</summary>
    IEnumerable<(int P, string? Quest, string Name, FormKey? Forced, FormKey? Unique, IReadOnlyList<FormKey> Packages, IReadOnlyList<FormKey> Factions)> WinningAliases(PluginSet? set)
    {
        foreach (var ((quest, _), versions) in _aliases)
            if (Last(versions, x => x.P, set, out var a) && Last(_questVersions.GetValueOrDefault(quest), x => x.P, set, out var q) && !q.Deleted && q.P == a.P) yield return a;
    }

    FactionIndex FactionsOf(PluginSet set)
    {
        if (_factionIndex.TryGetValue(set.Key, out var had)) return had;
        var ix = new FactionIndex([], [], [], PlacedActors(set).Values.Where(r => r.Base is not null).OrderBy(r => r.FormKey.ToString(), StringComparer.Ordinal).ToLookup(r => r.Base!.Value));
        foreach (var (npc, versions) in _npcTraits)
        {
            if (!Last(versions, x => x.P, set, out var n) || n.N.Deleted) continue;
            var (from, list, why, missing) = FactionSources(npc, set);
            foreach (var f in from.SelectMany(s => s.Factions).Select(x => x.Faction).Distinct())
                Note(ix.By, f, (npc, from.Select(s => s.Factions.Where(x => x.Faction == f).Select(x => (sbyte?)x.Rank).Max()).ToList(), list, why));
            if (missing && ix.Placed.Contains(npc)) ix.Unknown.Add((npc, why!));
        }
        foreach (var a in WinningAliases(set))
            foreach (var f in a.Factions.Distinct()) Note(ix.Aliases, f, ($"the quest alias {a.Name} of {a.Quest ?? "a quest without an editor ID"}", a.Forced, a.Unique));
        return _factionIndex[set.Key] = ix;
    }

    /// <summary>The NPC records that state an NPC's factions: its own, or where its template flags say so its template's, followed to the NPC that states them, or to every NPC of a levelled list on the way (the first one is
    /// <c>List</c>). Why, as a clause, where the way is not read to its end: a record on it is not there (<c>Missing</c>: it could name any faction), or the way leads back to itself, which leaves open only the factions the
    /// records on it name. Then <c>From</c> holds every NPC record met. A list reached by two ways is no way back.</summary>
    (List<NpcTraits> From, FormKey? List, string? Why, bool Missing) FactionSources(FormKey npc, PluginSet set)
    {
        List<NpcTraits> from = [], met = []; HashSet<FormKey> path = [], done = []; FormKey? list = null; string? gone = null, loop = null; string takes = $"the NPC {NpcName(npc, set)} takes its factions from ";
        void Go(FormKey k, FormKey? by, bool byList)
        {
            if (path.Contains(k)) { loop ??= takes + (list is { } l0 ? $"the levelled list {ListName(l0, set)}, which leads back to itself" : "templates that lead back to each other"); return; }
            if (!done.Add(k)) return;
            path.Add(k);
            if (Last(_leveledNpcs.GetValueOrDefault(k), x => x.P, set, out var l))
            {
                list ??= k;
                if (l.Deleted) gone ??= $"{takes}the levelled list {ListName(k, set)}, which {Names[l.P]} deletes";
                else foreach (var e in l.Entries) if (e is { } x) Go(x, k, true); else gone ??= $"{takes}the levelled list {ListName(k, set)}, which has an entry that names no NPC";
            }
            else if (!Last(_npcTraits.GetValueOrDefault(k), x => x.P, set, out var n) || n.N.Deleted)
                gone ??= byList ? $"{takes}the levelled list {ListName(by!.Value, set)}, which names {k}, and no plugin of this load order defines that" : $"{takes}the template {k}, which no plugin of this load order defines";
            else
            {
                met.Add(n.N);
                if (!n.N.TemplateFactions) from.Add(n.N);
                else if (n.N.Template is { } t) Go(t, k, false);
                else gone ??= $"{takes}a template, and {(k == npc ? "it" : NpcName(k, set))} names none";
            }
            path.Remove(k);
        }
        Go(npc, null, false);
        return (gone ?? loop) is { } why ? (met, list, why, gone is not null) : (from, list, null, false);
    }

    /// <summary>An NPC no plugin places, read by its own record.</summary>
    static PlacedRef Unplaced(FormKey npc) => new(npc, "PlacedNpc", null, default, default, 1, npc, false, false, false);

    /// <summary>Adds the bodies that can stand at <paramref name="r"/> to those of an owner, each different one once and named with <paramref name="tie"/>; the clause that says why they are not known (null: they are). An animal, a mannequin
    /// or a body that starts dead comes to use nothing.</summary>
    string? BodiesOf(PlacedRef r, string tie, string gapTie, PluginSet set, HashSet<string> seen, List<AccessUseActor> bodies)
    {
        var a = Spoken(r, "", AccessActorTie.Named, set);
        if (a.Kind is AccessSpokenForKind.Creature or AccessSpokenForKind.Mannequin or AccessSpokenForKind.StartsDead) return null;
        if (a.Kind == AccessSpokenForKind.NotRead || a.Possible is null && a.Height?.NotReadWhy is not null)
        {
            string why = a.ListNotRead ?? (a.Kind == AccessSpokenForKind.NotRead ? a.NotReadWhy : null) ?? a.Height!.NotReadWhy!;
            foreach (var end in new[] { KindOpen, ", so its height is not read." }) if (why.EndsWith(end, StringComparison.Ordinal)) why = why[..^end.Length];
            return $"SkyWright couldn't read the height of {a.Name}{gapTie}: {why.TrimEnd('.')}";
        }
        foreach (var b in a.ForCheck().Each)
            if (seen.Add(FormattableString.Invariant($"{b.Race} {b.Sex} {b.RaceHeight:R} {b.OwnHeight:R} {b.PlacedScale:R} {b.Body}")))
                bodies.Add(new AccessUseActor(r.FormKey, a.Name + tie, b.RaceHeight, b.OwnHeight, b.PlacedScale, AccessActorTie.Named) { Body = b.Body, Race = b.Race, RaceName = b.RaceName, Sex = b.Sex });
        return null;
    }

    /// <summary>What the one NPC that owns an object asks of the way to it from where <paramref name="r"/> places that NPC; null for the player.</summary>
    AccessFactionMembers? OwnerBody(PlacedRef r, string target, PluginSet set)
    {
        if (AccessPlayer.Is(r.Base) || AccessPlayer.Is(r.FormKey)) return null;
        var bodies = new List<AccessUseActor>(); var gap = BodiesOf(r, $", who owns {target}", "", set, [], bodies);
        return new(bodies, gap);
    }

    /// <summary>The same as a key, over every placement of the owner: two orders with the same key ask for the same room.</summary>
    string OwnerKey(FormKey owner, ILookup<FormKey, PlacedRef> placed) => string.Join(" / ", (placed.Contains(owner) ? placed[owner] : [Unplaced(owner)]).Select(r => OwnerBody(r, "", Combined)?.BodiesKey).Distinct().Order(StringComparer.Ordinal));

    /// <summary>The bodies of the members of <paramref name="faction"/> with at least the rank an owned object asks for, each different one once, or the first thing that keeps them from all being known. A member a plugin places is
    /// read as it is placed, wherever that is; one none places, at its record's own height. Animals, mannequins and bodies that start dead own nothing they come to use.</summary>
    AccessFactionMembers FactionMembers(FormKey faction, int? rank, PluginSet set)
    {
        lock (_factionMembers)
        {
            int asked = Math.Max(0, rank ?? 0);
            if (_factionMembers.TryGetValue((set.Key, faction, asked), out var had)) return had;
            var ix = FactionsOf(set); string the = FactionName(faction); string? gap = null; var bodies = new List<AccessUseActor>(); var seen = new HashSet<string>(StringComparer.Ordinal);
            void Unknown(string why) => gap ??= $"SkyWright couldn't identify every eligible member of {the} because {why}";
            void Add(PlacedRef r, string tie) { if (BodiesOf(r, tie, tie, set, seen, bodies) is { } why) gap ??= why; }
            void AddNpc(FormKey npc, string tie)
            {
                if (ix.Placed.Contains(npc)) foreach (var r in ix.Placed[npc]) Add(r, tie);
                else Add(Unplaced(npc), tie);
            }
            // a faction nobody defines, or the winning plugin deletes, is not one known to be empty: what the game makes of such an owner is not read off the records
            if (!Last(_factionVersions.GetValueOrDefault(faction), x => x.P, set, out var own)) Unknown("no plugin of this setup defines that faction");
            else if (own.Deleted) Unknown($"{Names[own.P]} deletes that faction");
            foreach (var (npc, ranks, list, why) in ix.By.GetValueOrDefault(faction, []).OrderBy(x => x.Npc.ToString(), StringComparer.Ordinal))
                if (ranks.Any(r => r >= asked) && !AccessPlayer.Is(npc))
                {
                    if (why is not null) Unknown(why);
                    else if (ranks.All(r => r >= asked)) AddNpc(npc, $" of {the}");
                    else Unknown($"the NPC {NpcName(npc, set)} takes its factions from the levelled list {ListName(list!.Value, set)}, and only some of the NPCs on it belong to that faction");
                }
            foreach (var (_, why) in ix.Unknown.OrderBy(x => x.Npc.ToString(), StringComparer.Ordinal)) Unknown(why);
            foreach (var (alias, forced, unique) in ix.Aliases.GetValueOrDefault(faction, []).OrderBy(x => x.Alias, StringComparer.Ordinal))
            {
                if (AccessPlayer.Is(forced) || forced is null && AccessPlayer.Is(unique)) continue;
                string tie = $", whom {alias} can put into {the}";
                if (forced is { } f && PlacedActors(set).TryGetValue(f, out var r)) Add(r, tie);
                else if (forced is null && unique is { } u && Last(_npcTraits.GetValueOrDefault(u), x => x.P, set, out var n) && !n.N.Deleted) AddNpc(u, tie);
                else Unknown($"{alias} gives it to an NPC the plugins do not name");
            }
            return _factionMembers[(set.Key, faction, asked)] = new(bodies, gap);
        }
    }
}

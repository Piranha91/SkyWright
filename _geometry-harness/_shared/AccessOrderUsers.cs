using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

namespace HarnessShared;

// WHOM THE RECORDS SEND TO ONE OBJECT: its own owner, the actors a package of whom targets it, and the placed actors whose link leads to it where a package of theirs targets a linked reference of that keyword.
// A path runs on from marker to marker by links without a keyword (a patrol), and whoever else the records send to a marker on it counts as well. Who stands in the room says nothing of the object and is never
// asked here. A record that names the object, or a marker on the path, in a way this does not follow to an actor leaves the users not read.
public sealed partial class AccessOrderRead
{
    /// <summary>For the combined order: who links to each reference, which NPCs hold each package and how, which alias gives each package to whom, and where each NPC is placed.</summary>
    sealed class UserIndex(ILookup<FormKey, PlacedRef> placed)
    {
        public readonly ILookup<FormKey, PlacedRef> Placed = placed;
        public readonly Dictionary<FormKey, List<(FormKey From, FormKey? Keyword)>> Into = [];
        public readonly Dictionary<FormKey, List<(FormKey Npc, AccessUserTie Tie, bool Always)>> Holders = [];
        public readonly Dictionary<FormKey, List<(FormKey? Forced, FormKey? Unique)>> Aliases = [];
        public readonly Dictionary<FormKey, List<FormKey>> AliasPackages = [];
        /// <summary>The packages one of whose targets is the reference itself.</summary>
        public readonly Dictionary<FormKey, HashSet<FormKey>> TargetedBy = [];
        /// <summary>By package, and by placed actor with how: the linked references targeted, each by its keyword (null key: the one without).</summary>
        public readonly Dictionary<FormKey, HashSet<FormKey>> Targets = [];
        public readonly Dictionary<FormKey, List<(AccessUserTie Tie, HashSet<FormKey> Links)>> GoesTo = [];
    }
    UserIndex? _userIndex;

    UserIndex Users()
    {
        if (_userIndex is { } had) return had;
        var set = Combined;
        var ix = new UserIndex(PlacedActors(set).Values.Where(r => r.Base is not null).OrderBy(r => r.FormKey.ToString(), StringComparer.Ordinal).ToLookup(r => r.Base!.Value));
        foreach (var (from, versions) in _links)
            foreach (var l in versions[^1].Links.Distinct()) Note(ix.Into, l.Reference, (from, l.Keyword));
        foreach (var pack in _packageData.Keys)
            foreach (var d in TargetsOf(pack))
                if (d.Reference is { } r) { if (!ix.TargetedBy.TryGetValue(r, out var by)) ix.TargetedBy[r] = by = []; by.Add(pack); }
        foreach (var npc in _npcTraits.Keys)
            foreach (var tie in (AccessUserTie[])[AccessUserTie.Package, AccessUserTie.DefaultPackageList])
            {
                var each = PackagesOf(npc, tie); var sure = InEach(each);
                foreach (var pack in each.SelectMany(x => x).Distinct()) Note(ix.Holders, pack, (npc, tie, sure.Contains(pack)));
            }
        foreach (var a in WinningAliases(set))
            foreach (var pack in a.Packages.Distinct())
            {
                Note(ix.Aliases, pack, (a.Forced, a.Unique));
                if ((a.Forced ?? a.Unique) is { } to) Note(ix.AliasPackages, to, pack);
            }
        return _userIndex = ix;
    }

    /// <summary>The packages an NPC holds itself, or those of the default package list its record names, each followed through its template by the flag that says so (Mutagen's AIPackages and DefPackList). A template
    /// that is a levelled list gives one set for each NPC it can place. A way that cannot be followed (an entry that names nothing, a record that is deleted or that no plugin defines, a template the flag asks for
    /// and the record does not name, a circle) gives a set of its own that holds nothing, so that <see cref="InEach"/> finds nothing sure.</summary>
    List<HashSet<FormKey>> PackagesOf(FormKey npc, AccessUserTie tie)
    {
        var res = new List<HashSet<FormKey>>(); var path = new HashSet<FormKey>(); var done = new HashSet<FormKey>();
        Follow(npc);
        return res;

        void Follow(FormKey? at)
        {
            if (at is not { } k || path.Contains(k)) { res.Add([]); return; }
            if (!done.Add(k)) return;                                             // two lists name it: read once
            path.Add(k);
            if (_leveledNpcs.TryGetValue(k, out var list))
            {
                if (list[^1].Deleted || list[^1].Entries.Count == 0) res.Add([]); else foreach (var x in list[^1].Entries) Follow(x);
            }
            else if (!_npcFrom.TryGetValue(k, out var versions) || _npcTraits[k][^1].N.Deleted) res.Add([]);
            else if (versions[^1].From is var from && (tie == AccessUserTie.Package ? from.PackagesFromTemplate : from.ListFromTemplate)) Follow(_npcTraits[k][^1].N.Template);
            else if (tie == AccessUserTie.Package) res.Add([.. _npcPackages[k][^1].Packages]);
            else res.Add(from.List is { } l && _formLists.TryGetValue(l, out var items) ? items[^1].Items.Where(_packageData.ContainsKey).ToHashSet() : []);
            path.Remove(k);
        }
    }

    /// <summary>What every one of the sets holds: with a levelled list, what is so whichever NPC the game places.</summary>
    static HashSet<FormKey> InEach(IEnumerable<HashSet<FormKey>> sets)
    {
        HashSet<FormKey>? res = null;
        foreach (var s in sets) if (res is null) res = [.. s]; else res.IntersectWith(s);
        return res ?? [];
    }

    /// <summary>What a package targets: the value it writes at an index, its template's only at an index it does not write.</summary>
    List<PackageDatum> TargetsOf(FormKey pack)
    {
        var at = new Dictionary<sbyte, PackageDatum>(); var met = new HashSet<FormKey>();
        for (FormKey? k = pack; k is { } x && met.Add(x) && _packageData.TryGetValue(x, out var versions); k = versions[^1].Template)
            foreach (var d in versions[^1].Data) at.TryAdd(d.Index, d);
        return [.. at.Values.Where(d => d.Linked || d.Reference is not null)];
    }

    /// <summary>The linked references a package targets, each by its keyword (<see cref="FormKey.Null"/>: the one without).</summary>
    HashSet<FormKey> LinkTargets(UserIndex ix, FormKey pack) =>
        ix.Targets.TryGetValue(pack, out var had) ? had : ix.Targets[pack] = TargetsOf(pack).Where(d => d.Linked).Select(d => d.Keyword ?? FormKey.Null).ToHashSet();

    /// <summary>Which packages of a placed actor target a linked reference of this keyword, by how it comes to hold them.</summary>
    IEnumerable<AccessUserTie> TiesBy(UserIndex ix, PlacedRef actor, FormKey? keyword)
    {
        if (!ix.GoesTo.TryGetValue(actor.FormKey, out var goes))
        {
            HashSet<FormKey> All(IEnumerable<FormKey> packs) => packs.SelectMany(p => LinkTargets(ix, p)).ToHashSet();
            var alias = (ix.AliasPackages.GetValueOrDefault(actor.FormKey) ?? []).Concat(actor.Base is { } u ? ix.AliasPackages.GetValueOrDefault(u) ?? [] : []);
            ix.GoesTo[actor.FormKey] = goes = [(AccessUserTie.AliasPackage, All(alias))];
            if (actor.Base is { } b) foreach (var tie in (AccessUserTie[])[AccessUserTie.Package, AccessUserTie.DefaultPackageList]) goes.Add((tie, InEach(PackagesOf(b, tie).Select(All))));
        }
        return goes.Where(g => g.Links.Contains(keyword ?? FormKey.Null)).Select(g => g.Tie);
    }

    /// <summary>What an actor is for this question: a person, an animal or monster, or not read: a mannequin, a list that can place more than one kind, traits that could not be followed, or a race that is neither
    /// positively a person's nor positively an animal's (<see cref="IsAnimals"/>).</summary>
    AccessSpokenForKind BodyOf(PlacedRef r)
    {
        var set = Combined; var (n, _, _, _, list) = TraitsOf(r, set);
        if (list is not { } from) return KindOf(r, set).Kind is var kind && kind == AccessSpokenForKind.Creature && !IsAnimals(n!) ? AccessSpokenForKind.NotRead : kind;
        var met = new List<NpcTraits>();
        if (PossibleFrom(r, from, AccessActorTie.Named, set, met).Npcs is not { Npcs: > 0 } possible) return AccessSpokenForKind.NotRead;
        return possible.Bodies.Count > 0 ? AccessSpokenForKind.Npc : possible.LeftOut.All(x => x.Kind == AccessSpokenForKind.Creature) && met.All(IsAnimals) ? AccessSpokenForKind.Creature : AccessSpokenForKind.NotRead;
    }

    HashSet<string>? _playableBody;

    /// <summary>Whether the winning records say that an NPC of these traits is an animal, a monster or a machine: its race carries a keyword that says so and none that says person, and the skeleton and the behaviour graph of
    /// the NPC's own sex are named and are no playable race's. This says only that it is no person; nothing here says what such a body can or cannot use. A race that names other files than the playable ones is no animal's
    /// by that: a person's race can bring its own copies.</summary>
    bool IsAnimals(NpcTraits n)
    {
        var set = Combined;
        if (!Last(_races.GetValueOrDefault(n.Race), x => x.P, set, out var race) || race.Deleted) return false;
        var says = race.Keywords.Select(k => MeaningOf(k, set)).ToHashSet();
        if (!says.Contains(RaceKeyword.Animal) || says.Contains(RaceKeyword.Person)) return false;
        _playableBody ??= [.. _races.Where(r => r.Value[^1] is { Playable: true, Deleted: false }).Select(r => _raceBodies[r.Key][^1].Body).SelectMany(b => new[] { b.Male.Graph, b.Male.Skeleton, b.Female.Graph, b.Female.Skeleton }).OfType<string>()];
        var both = _raceBodies[n.Race][^1].Body; var body = n.Female ? both.Female : both.Male;
        return _playableBody.Count > 0 && body is { Graph: { } graph, Skeleton: { } skeleton } && !_playableBody.Contains(graph) && !_playableBody.Contains(skeleton);
    }

    /// <summary>The rooms with an object whose users differ here from those in <paramref name="other"/> in anything a result saves of them (their kind, who they are and whether they are there at load, by which record and what way, what was
    /// not read), though nothing in the room itself differs. An object that no link, package, owner or other record names has no user in either.
    /// The comparison of two setups leaves this out of what differs in the room itself: a change of whom the records send changes no way there, so the NPC check judges the room again and the player check does not.</summary>
    public IReadOnlySet<FormKey> RoomsWhereUsersDiffer(AccessOrderRead other)
    {
        static IEnumerable<FormKey> Sent(AccessOrderRead o) { var ix = o.Users(); return ix.Into.Keys.Concat(ix.TargetedBy.Keys).Concat(o._namedBy.Keys).Concat(o._owners.Keys.Select(k => k.Item2)); }
        var res = new HashSet<FormKey>();
        foreach (var key in Sent(this).Concat(Sent(other)).ToHashSet())
            if (LastOf(key) is { Interior: true } l && !res.Contains(l.Cell) && !UsersOf(key).Equals(other.UsersOf(key))) res.Add(l.Cell);
        return res;
    }

    /// <summary>Whom the records of the whole order send to <paramref name="target"/> (<see cref="AccessObjectUsers"/>).</summary>
    public AccessObjectUsers UsersOf(FormKey target)
    {
        var set = Combined; var ix = Users();
        var people = new HashSet<AccessPersonUser>(); var unread = new SortedSet<AccessUsersGap>(); var creatures = new HashSet<AccessObjectUser>(); var home = LastOf(target)?.Cell;
        var seen = new HashSet<FormKey> { target }; var next = new Queue<FormKey>([target]);
        while (next.TryDequeue(out var at))
        {
            var way = at == target ? AccessUserWay.Object : AccessUserWay.Path;
            if (LastOf(at) is { } last && _owners.TryGetValue((last.P, at), out var owned))
                // who owns a marker on the way is not sent on from it, and says nothing certain of the object
                if (at == target && _npcTraits.ContainsKey(owned.By)) User(Unplaced(owned.By), false, AccessUserTie.Owner, way); else unread.Add(at == target ? AccessUsersGap.FactionOwner : AccessUsersGap.PathOwner);
            var targeting = ix.TargetedBy.GetValueOrDefault(at) ?? [];
            foreach (var (p, by, package) in _namedBy.GetValueOrDefault(at) ?? [])
                if (_naming[by][^1] == p && !(package && targeting.Contains(by))) unread.Add(AccessUsersGap.NamedOtherwise);   // the winning version names it, and in no target: in a condition, a place to stay near, a script's property
            foreach (var pack in targeting) Runs(pack, way);
            foreach (var (from, keyword) in ix.Into.GetValueOrDefault(at) ?? [])
                if (PlacedActors(set).TryGetValue(from, out var actor))
                {
                    var ties = TiesBy(ix, actor, keyword).ToList();
                    if (ties.Count == 0) unread.Add(AccessUsersGap.LinkNotTargeted);      // no package of this actor targets that link
                    foreach (var tie in ties) User(actor, true, tie, at == target ? AccessUserWay.Link : AccessUserWay.Path);
                }
                else if (keyword is not null) unread.Add(AccessUsersGap.LinkFromObject);
                else if (seen.Add(from)) if (OnPath(_links[from][^1].Base)) next.Enqueue(from); else unread.Add(AccessUsersGap.LinkFromObject);
        }
        var kind = people.Count > 0 ? AccessUsersKind.People : unread.Count > 0 ? AccessUsersKind.NotRead : creatures.Count > 0 ? AccessUsersKind.CreaturesOnly : AccessUsersKind.NotNamed;
        return new(kind, [.. creatures.OrderBy(c => c.Actor, StringComparer.Ordinal).ThenBy(c => c.Tie).ThenBy(c => c.Way)])
            { People = [.. people.OrderBy(c => c.Actor, StringComparer.Ordinal).ThenBy(c => c.Tie).ThenBy(c => c.Way)], NotRead = [.. unread] };

        // an actor is sent from one marker or seat to the next
        bool OnPath(FormKey? b) => b is { } k && _bases.TryGetValue(k, out var v) && v[^1].B is var rec && (rec.MarkerFlag || rec.RecordType is "IdleMarker" or "Furniture");
        void User(PlacedRef r, bool placed, AccessUserTie tie, AccessUserWay way)
        {
            switch (BodyOf(r))
            {
                case AccessSpokenForKind.Npc:
                    // one named by its NPC record is each of the references that place it
                    var name = r.Base is { } its ? NpcName(its, set) : r.FormKey.ToString(); var at = placed ? [r] : ix.Placed[r.Base!.Value].ToList();
                    if (at.Count == 0) people.Add(new(r.Base!.Value.ToString(), name, tie, way));
                    foreach (var x in at)
                    {
                        AccessAtLoad Load(FormKey k) => PresenceOf(k) is var e && !e.Resolved ? AccessAtLoad.NotDecided : e.Enabled ? AccessAtLoad.On : AccessAtLoad.Off;
                        var own = EnableFactsOf(x.FormKey); var stands = LastOf(x.FormKey);
                        people.Add(new(x.FormKey.ToString(), name, tie, way, Load(x.FormKey), own?.InitiallyDisabled == true, own?.Parent?.ToString(), own?.Parent is { } on ? Load(on) : null,
                                       stands is not { } l || l.Cell == home ? null : l.Interior ? l.Cell.ToString() : $"outdoors ({l.Cell})"));
                    }
                    break;
                case AccessSpokenForKind.Creature: creatures.Add(new(placed ? r.FormKey.ToString() : r.Base!.Value.ToString(), r.Base is { } b ? NpcName(b, set) : r.FormKey.ToString(), tie, way)); break;
                default: unread.Add(AccessUsersGap.KindNotRead); break;
            }
        }
        void Runs(FormKey pack, AccessUserWay way)
        {
            bool any = false;
            foreach (var (npc, tie, always) in ix.Holders.GetValueOrDefault(pack) ?? [])
            {
                if (!always) { any = true; unread.Add(AccessUsersGap.HolderNotKnown); continue; }   // only some of the NPCs a levelled list can place hold it
                foreach (var r in ix.Placed[npc]) { any = true; User(r, true, tie, way); }
                if (!ix.Placed.Contains(npc)) { any = true; User(Unplaced(npc), false, tie, way); }
            }
            foreach (var (forced, unique) in ix.Aliases.GetValueOrDefault(pack) ?? [])
            {
                any = true;
                if (forced is { } f && PlacedActors(set).TryGetValue(f, out var r)) User(r, true, AccessUserTie.AliasPackage, way);
                else if (forced is null && unique is { } u) User(Unplaced(u), false, AccessUserTie.AliasPackage, way);
                else unread.Add(AccessUsersGap.HolderNotKnown);
            }
            // a scene or another record that runs it, or nobody known to: whom it sends is not read
            if (!any || (_namedBy.GetValueOrDefault(pack) ?? []).Any(n => _naming[n.By][^1] == n.P)) unread.Add(AccessUsersGap.HolderNotKnown);
        }
    }
}

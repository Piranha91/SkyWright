using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access;

// Whom the records send to an object itself. A link sends an actor only where a package of that actor targets a linked reference of the link's keyword; a person or an unread record anywhere on the way there
// keeps the object from being called an animal's; and who else stands in the room is never asked.
public class AccessObjectUsersTests
{
    /// <summary>A hall with a marker, and creatures that no package sends anywhere until a test gives them one.</summary>
    sealed class Order : IDisposable
    {
        public readonly AccessFixture F = new("Us"); public readonly FixtureRoom Hall; public readonly FixtureRef Target; public readonly FormKey MarkerBase, Skeevers; int _x = 40; FixtureOrder? _written;
        public FixturePlugin M => F.Master;
        public Order()
        {
            Hall = F.Room("Hall"); M.Navmesh(Hall, NavShape.Grid(0, 0, 512, 512, 0)); MarkerBase = F.IdleMarker(); Target = Marker();
            var person = RaceOf(F.AdultRace()); person.Flags |= Race.Flag.Playable; Body(person, "person", "person");
            var race = new Race(M.NewKey(), AccessFixture.Rel) { EditorID = "SkeeverRace", Height = new GenderedItem<float>(1, 1) }; M.Mod.Races.Add(race); Skeevers = race.FormKey; Body(race, "skeever", "skeever"); Says(race, "ActorTypeAnimal");
        }
        public Race RaceOf(FormKey k) => M.Mod.Races.Single(r => r.FormKey == k);
        /// <summary>A race that moves by the graph and the skeleton of these names (null: the record names none), or one sex of it.</summary>
        public static void Body(Race race, string? graph, string? skeleton, bool? female = null)
        {
            var g = graph is null ? null : new ModelBehavior { File = $@"Actors\{graph}.hkx" }; var k = skeleton is null ? null : new SimpleModel { File = $@"Actors\{skeleton}.nif" };
            race.BehaviorGraph = new GenderedItem<ModelBehavior?>(female == true ? race.BehaviorGraph.Male : g, female == false ? race.BehaviorGraph.Female : g?.DeepCopy());
            race.SkeletalModel = new GenderedItem<SimpleModel?>(female == true ? race.SkeletalModel?.Male : k, female == false ? race.SkeletalModel?.Female : k?.DeepCopy());
        }
        public void Says(Race race, params string[] keywords)
        { race.Keywords = [.. keywords.Select(n => new FormLink<IKeywordGetter>(M.Mod.Keywords.SingleOrDefault(k => k.EditorID == n)?.FormKey ?? Keyword(n)))]; }
        public FixtureRef Marker(FormKey? of = null) => M.Place(Hall, of ?? MarkerBase, new Vector3(_x += 30, 256, 0), persistent: true);
        public Npc Person(string name) { var k = F.Npc(name).Npc; return Of(k); }
        public Npc Of(FormKey k) => M.Mod.Npcs.Single(n => n.FormKey == k);
        public Npc Creature(string name) { var n = Person(name); n.Race.SetTo(Skeevers); return n; }
        public PlacedNpc Put(Npc n) { var r = M.Actor(Hall, n.FormKey, new Vector3(_x += 30, 60, 0)); return M.Cell(Hall).Persistent.Concat(M.Cell(Hall).Temporary).OfType<PlacedNpc>().Single(x => x.FormKey == r.Key); }
        public PlacedObject Obj(FixtureRef r) => M.Cell(Hall).Persistent.Concat(M.Cell(Hall).Temporary).OfType<PlacedObject>().Single(x => x.FormKey == r.Key);
        public FormKey Keyword(string name) { var k = new Keyword(M.NewKey(), AccessFixture.Rel) { EditorID = name }; M.Mod.Keywords.Add(k); return k.FormKey; }
        /// <summary>A package whose value at each index is the actor's linked reference of that keyword (null: the link without one).</summary>
        public Package ToLinks(string name, Package? template, params (sbyte Index, FormKey? Keyword)[] targets)
        {
            var p = new Package(M.NewKey(), AccessFixture.Rel) { EditorID = name, ScheduleHour = -1 };
            foreach (var (i, keyword) in targets) { var t = new PackageTargetLinkedReference(); if (keyword is { } k) t.Keyword.SetTo(k); p.Data[i] = new PackageDataTarget { Name = "T" + i, Target = t }; }
            if (template is not null) p.PackageTemplate.SetTo(template.FormKey);
            M.Mod.Packages.Add(p); return p;
        }
        public Package Patrol(string name = "Patrol") => ToLinks(name, null, (0, null));
        public static void Holds(Npc n, Package p) => n.Packages.Add(new FormLink<IPackageGetter>(p.FormKey));
        public FormKey ListOf(string name, params Package[] packs) { var l = new FormList(M.NewKey(), AccessFixture.Rel) { EditorID = name }; foreach (var p in packs) l.Items.Add(new FormLink<ISkyrimMajorRecordGetter>(p.FormKey)); M.Mod.FormLists.Add(l); return l.FormKey; }
        public FormKey Levelled(params Npc[] of)
        {
            var l = new LeveledNpc(M.NewKey(), AccessFixture.Rel) { EditorID = "Pack", Entries = [] };
            foreach (var n in of) { var d = new LeveledNpcEntryData { Level = 1, Count = 1 }; d.Reference.SetTo(n.FormKey); l.Entries.Add(new LeveledNpcEntry { Data = d }); }
            M.Mod.LeveledNpcs.Add(l); return l.FormKey;
        }
        public static void Link(IPlaced from, FormKey to, FormKey? keyword = null)
        {
            var l = new LinkedReferences(); l.Reference.SetTo(to); if (keyword is { } k) l.KeywordOrReference.SetTo(k);
            if (from is PlacedNpc n) n.LinkedReferences.Add(l); else ((PlacedObject)from).LinkedReferences.Add(l);
        }
        /// <summary>The fixture's files are written at the first question; a later one may ask of another object or with another plugin.</summary>
        public AccessObjectUsers Users(FixtureRef? of = null, params FixturePlugin[] more) => Read(more).UsersOf((of ?? Target).Key);
        public AccessOrderRead Read(params FixturePlugin[] more)
        {
            _written ??= F.Write(); var paths = _written.Of([M, .. more]); var mods = paths.Select(p => SkyrimMod.CreateFromBinaryOverlay(p, AccessFixture.Rel)).ToList();
            try { return AccessOrderRead.Walk(mods.Cast<ISkyrimModGetter>().ToList(), paths.Select(p => Path.GetFileName(p)!).ToList()); }
            finally { foreach (var m in mods) m.Dispose(); }
        }
        /// <summary>Change the master's file as it was written.</summary>
        public void Patch(Action<byte[]> change) { string path = _written!.Of(M)[0]; var bytes = File.ReadAllBytes(path); change(bytes); File.WriteAllBytes(path, bytes); }
        public void Dispose() => _written?.Dispose();
    }

    static void CreaturesOnly(AccessObjectUsers u, params (AccessUserTie, AccessUserWay)[] ties)
    {
        Assert.Equal(AccessUsersKind.CreaturesOnly, u.Kind);
        Assert.Equal(ties, u.Creatures.Select(c => (c.Tie, c.Way)));
    }

    [Fact]
    public void NobodyIsNamedByStandingInTheRoom()
    {
        using var o = new Order(); o.Put(o.Creature("Skeever")); o.Put(o.Person("Farmer"));
        Assert.Equal(AccessUsersKind.NotNamed, o.Users().Kind);
    }

    [Fact]
    public void ALinkWithoutAKeywordSendsAnActorWhosePackageTargetsIt()
    {
        using var o = new Order(); var c = o.Creature("Skeever"); Order.Holds(c, o.Patrol()); Order.Link(o.Put(c), o.Target.Key); o.Put(o.Person("Farmer"));
        var u = o.Users(); CreaturesOnly(u, (AccessUserTie.Package, AccessUserWay.Link)); Assert.False(u.ByDefaultListAlone);
    }

    // both values of a package count: the second one names the keyword
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AKeyedLinkSendsOnlyAnActorWhosePackageTargetsThatKeyword(bool targets)
    {
        using var o = new Order(); var wait = o.Keyword("LinkWaitPoint"); var c = o.Creature("Skeever");
        Order.Holds(c, targets ? o.ToLinks("Master", null, (0, null), (1, wait)) : o.Patrol()); Order.Link(o.Put(c), o.Target.Key, wait);
        if (targets) CreaturesOnly(o.Users(), (AccessUserTie.Package, AccessUserWay.Link)); else Assert.Equal(AccessUsersKind.NotRead, o.Users().Kind);
    }

    // a person's LinkCustom01 link to a book, with no package that targets it: no user, and not read either
    [Fact]
    public void APersonsLinkNoPackageTargetsIsNoTieOfUse()
    {
        using var o = new Order(); Order.Link(o.Put(o.Person("Scholar")), o.Target.Key, o.Keyword("LinkCustom01"));
        Assert.Equal(AccessUsersKind.NotRead, o.Users().Kind);
    }

    [Fact]
    public void APersonOnTheSameObjectKeepsItAPersons()
    {
        using var o = new Order(); var patrol = o.Patrol(); var c = o.Creature("Skeever"); var p = o.Person("Farmer"); Order.Holds(c, patrol); Order.Holds(p, patrol);
        Order.Link(o.Put(c), o.Target.Key); Order.Link(o.Put(p), o.Target.Key);
        Assert.Equal(AccessUsersKind.People, o.Users().Kind);
    }

    // the value a package writes replaces its template's at the same index, and the template's stands where the package writes none
    [Theory]
    [InlineData(true, AccessUsersKind.NotRead)]
    [InlineData(false, AccessUsersKind.CreaturesOnly)]
    public void ATemplatesTargetStandsOnlyWhereThePackageWritesNone(bool writes, AccessUsersKind kind)
    {
        using var o = new Order(); var custom = o.Keyword("LinkCustom01"); var c = o.Creature("Sentinel"); var parent = o.ToLinks("Parent", null, (0, custom));
        Order.Holds(c, writes ? o.ToLinks("Child", parent, (0, o.Keyword("LinkDefPatrol"))) : o.ToLinks("Child", parent)); Order.Link(o.Put(c), o.Target.Key, custom);
        Assert.Equal(kind, o.Users().Kind);
    }

    // one way read through to a person is enough: what is not read beside it could only add to the users
    [Fact]
    public void APersonReadThroughStandsBesideWhatIsNotRead()
    {
        using var o = new Order(); var custom = o.Keyword("LinkCustom01"); var p = o.Person("Farmer"); Order.Holds(p, o.Patrol()); Order.Link(o.Put(p), o.Target.Key); Order.Link(o.Put(o.Person("Scholar")), o.Target.Key, custom);
        Assert.Equal(AccessUsersKind.People, o.Users().Kind);
    }

    // a levelled list that can place a person who is sent there and one who is not: the person is possible, so the users are not read, and nobody is said to be absent
    [Fact]
    public void APersonOnlySomeOfAListsNpcsWouldBeIsNotLeftOut()
    {
        using var o = new Order(); var patrol = o.Patrol(); var c = o.Creature("Skeever"); Order.Holds(c, patrol); Order.Link(o.Put(c), o.Target.Key);
        var one = o.Person("One"); Order.Holds(one, patrol); var p = o.Person("Guard"); p.Template.SetTo(o.Levelled(one, o.Person("Two"))); p.Configuration.TemplateFlags = NpcConfiguration.TemplateFlag.AIPackages;
        Order.Link(o.Put(p), o.Target.Key);
        Assert.Equal(AccessUsersKind.NotRead, o.Users().Kind);
    }

    // two flags: one hands on the packages, the other the default package list
    [Theory]
    [InlineData(NpcConfiguration.TemplateFlag.DefPackList, AccessUsersKind.CreaturesOnly)]
    [InlineData(NpcConfiguration.TemplateFlag.AIPackages, AccessUsersKind.NotRead)]
    public void TheDefaultPackageListComesFromTheTemplateByItsOwnFlag(NpcConfiguration.TemplateFlag flag, AccessUsersKind kind)
    {
        using var o = new Order(); var t = o.Creature("Template"); t.DefaultPackageList.SetTo(o.ListOf("Master", o.Patrol()));
        var c = o.Creature("Skeever"); c.Template.SetTo(t.FormKey); c.Configuration.TemplateFlags = flag; Order.Link(o.Put(c), o.Target.Key);
        var u = o.Users(); Assert.Equal(kind, u.Kind);
        if (kind == AccessUsersKind.CreaturesOnly) { CreaturesOnly(u, (AccessUserTie.DefaultPackageList, AccessUserWay.Link)); Assert.True(u.ByDefaultListAlone); }
    }

    // the list the record names is read, package by package: the draugr's has one that targets the link and one that does not
    [Theory]
    [InlineData(true, AccessUsersKind.CreaturesOnly)]
    [InlineData(false, AccessUsersKind.NotRead)]
    public void TheListTheRecordNamesIsReadPackageByPackage(bool patrols, AccessUsersKind kind)
    {
        using var o = new Order(); var sandbox = o.ToLinks("Sandbox", null); var draugr = o.Patrol("DraugrPatrol"); o.ListOf("MasterList", o.Patrol());
        var c = o.Creature("Draugr"); c.DefaultPackageList.SetTo(patrols ? o.ListOf("DraugrList", sandbox, draugr) : o.ListOf("DraugrList", sandbox)); Order.Link(o.Put(c), o.Target.Key);
        Assert.Equal(kind, o.Users().Kind);
    }

    // whichever NPC the levelled list places must be sent there, by one list or another
    [Theory]
    [InlineData(true, AccessUsersKind.CreaturesOnly)]
    [InlineData(false, AccessUsersKind.NotRead)]
    public void WithALevelledListEveryNpcItCanPlaceMustBeSent(bool each, AccessUsersKind kind)
    {
        using var o = new Order(); var one = o.Creature("One"); one.DefaultPackageList.SetTo(o.ListOf("MasterList", o.Patrol("A")));
        var two = o.Creature("Two"); two.DefaultPackageList.SetTo(o.ListOf("OtherList", each ? o.Patrol("B") : o.ToLinks("Sandbox", null)));
        var c = o.Creature("Skeever"); c.Template.SetTo(o.Levelled(one, two)); c.Configuration.TemplateFlags = NpcConfiguration.TemplateFlag.DefPackList; Order.Link(o.Put(c), o.Target.Key);
        Assert.Equal(kind, o.Users().Kind);
    }

    // a way to the actor's packages that cannot be followed is never taken for one that sends it there
    [Theory]
    [InlineData("none", AccessUsersKind.CreaturesOnly)]
    [InlineData("an entry that names nothing", AccessUsersKind.NotRead)]
    [InlineData("a deleted NPC", AccessUsersKind.NotRead)]
    [InlineData("an NPC no plugin defines", AccessUsersKind.NotRead)]
    [InlineData("a deleted list", AccessUsersKind.NotRead)]
    [InlineData("an empty list", AccessUsersKind.NotRead)]
    [InlineData("a circle", AccessUsersKind.NotRead)]
    public void AWayThroughALevelledListThatCannotBeFollowedLeavesTheUsersUnread(string gap, AccessUsersKind kind)
    {
        using var o = new Order(); var one = o.Creature("One"); one.DefaultPackageList.SetTo(o.ListOf("MasterList", o.Patrol()));
        var list = o.Levelled(one); var l = o.M.Mod.LeveledNpcs.Single(x => x.FormKey == list);
        void Entry(FormKey k) { var d = new LeveledNpcEntryData { Level = 1, Count = 1 }; d.Reference.SetTo(k); l.Entries!.Add(new LeveledNpcEntry { Data = d }); }
        switch (gap)
        {
            case "an entry that names nothing": Entry(FormKey.Null); break;
            case "a deleted NPC": var gone = o.Creature("Gone"); gone.DefaultPackageList.SetTo(one.DefaultPackageList.FormKey); gone.IsDeleted = true; Entry(gone.FormKey); break;
            case "an NPC no plugin defines": Entry(o.M.NewKey()); break;
            case "a deleted list": l.IsDeleted = true; break;
            case "an empty list": var empty = o.Levelled(); Entry(empty); break;
            case "a circle": Entry(list); break;
        }
        var c = o.Creature("Skeever"); c.Template.SetTo(list); c.Configuration.TemplateFlags = NpcConfiguration.TemplateFlag.DefPackList; Order.Link(o.Put(c), o.Target.Key);
        Assert.Equal(kind, o.Users().Kind);
    }

    // the flag asks for a template and the record names none: what the record holds itself is not what it uses
    [Theory]
    [InlineData(NpcConfiguration.TemplateFlag.DefPackList)]
    [InlineData(NpcConfiguration.TemplateFlag.AIPackages)]
    public void AMissingTemplateIsNotReplacedByTheRecordsOwn(NpcConfiguration.TemplateFlag flag)
    {
        using var o = new Order(); var patrol = o.Patrol(); var c = o.Creature("Skeever"); c.Configuration.TemplateFlags = flag;
        if (flag == NpcConfiguration.TemplateFlag.AIPackages) Order.Holds(c, patrol); else c.DefaultPackageList.SetTo(o.ListOf("Master", patrol));
        Order.Link(o.Put(c), o.Target.Key);
        Assert.Equal(AccessUsersKind.NotRead, o.Users().Kind);
    }

    [Fact]
    public void ADeletedPackageSendsNobody()
    {
        using var o = new Order(); var p = o.Patrol(); var c = o.Creature("Skeever"); Order.Holds(c, p); Order.Link(o.Put(c), o.Target.Key);
        CreaturesOnly(o.Users(), (AccessUserTie.Package, AccessUserWay.Link));
        // the flag alone, in the file: the record still holds its data
        o.Patch(bytes =>
        {
            var id = BitConverter.GetBytes(p.FormKey.ID); int at = Enumerable.Range(0, bytes.Length - 16).Single(i => bytes.AsSpan(i, 4).SequenceEqual("PACK"u8) && bytes.AsSpan(i + 12, 3).SequenceEqual(id.AsSpan(0, 3)));
            bytes[at + 8] |= 0x20;
        });
        Assert.Equal(AccessUsersKind.NotRead, o.Users().Kind);
    }

    [Fact]
    public void APersonSentByTheDefaultPackageListAloneIsAPerson()
    {
        using var o = new Order(); var patrol = o.Patrol(); var c = o.Creature("Skeever"); Order.Holds(c, patrol); Order.Link(o.Put(c), o.Target.Key);
        var p = o.Person("Guard"); p.DefaultPackageList.SetTo(o.ListOf("Master", patrol)); Order.Link(o.Put(p), o.Target.Key);
        Assert.Equal(AccessUsersKind.People, o.Users().Kind);
    }

    /// <summary>A creature linked to a first marker, which links on to the target.</summary>
    static (FixtureRef First, PlacedNpc Actor) Chain(Order o, FormKey? firstBase = null, FormKey? onward = null)
    {
        var first = o.Marker(firstBase); Order.Link(o.Obj(first), o.Target.Key, onward);
        var c = o.Creature("Skeever"); Order.Holds(c, o.Patrol()); var a = o.Put(c); Order.Link(a, first.Key); return (first, a);
    }

    [Theory]
    [InlineData("marker", AccessUsersKind.CreaturesOnly)]
    [InlineData("static", AccessUsersKind.NotRead)]
    [InlineData("keyed", AccessUsersKind.NotRead)]
    public void APathRunsOverMarkersByLinksWithoutAKeyword(string by, AccessUsersKind kind)
    {
        using var o = new Order();
        Chain(o, by == "static" ? o.F.BoxStatic(new Vector3(10, 10, 10)) : o.F.EditorMarkerStatic(), by == "keyed" ? o.Keyword("LinkCustom01") : null);
        var u = o.Users(); Assert.Equal(kind, u.Kind); if (kind == AccessUsersKind.CreaturesOnly) CreaturesOnly(u, (AccessUserTie.Package, AccessUserWay.Path));
    }

    [Fact]
    public void APersonsPackageNamingAMarkerOnThePathCounts()
    {
        using var o = new Order(); var (first, _) = Chain(o); o.Put(o.Of(o.F.Npc("Farmer", first).Npc));
        Assert.Equal(AccessUsersKind.People, o.Users().Kind);
    }

    // two links of one actor to one marker, one with a keyword no package of its targets: the other is still seen, and the first keeps the users unread. The two markers link to each other
    [Theory]
    [InlineData(false, AccessUsersKind.CreaturesOnly)]
    [InlineData(true, AccessUsersKind.NotRead)]
    public void TwoLinksToOneMarkerAreBothRead(bool keyedToo, AccessUsersKind kind)
    {
        using var o = new Order(); var (first, a) = Chain(o); Order.Link(o.Obj(o.Target), first.Key);
        if (keyedToo) { a.LinkedReferences.Clear(); Order.Link(a, first.Key, o.Keyword("LinkCustom02")); Order.Link(a, first.Key); }
        var u = o.Users(first); Assert.Equal(kind, u.Kind); Assert.Equal([(AccessUserTie.Package, AccessUserWay.Link)], u.Creatures.Select(c => (c.Tie, c.Way)));
        Assert.Equal(kind, o.Users().Kind);
    }

    // a script property that names what the actor's link names too is a second record of it
    [Theory]
    [InlineData(false, AccessUsersKind.CreaturesOnly)]
    [InlineData(true, AccessUsersKind.NotRead)]
    public void AScriptPropertyThatNamesALinksTargetIsNotTakenForTheLink(bool property, AccessUsersKind kind)
    {
        using var o = new Order(); var c = o.Creature("Skeever"); Order.Holds(c, o.Patrol()); var a = o.Put(c); Order.Link(a, o.Target.Key);
        if (property)
        {
            var v = new ScriptObjectProperty { Name = "Bed" }; v.Object.SetTo(o.Target.Key); var s = new ScriptEntry { Name = "SomeScript" }; s.Properties.Add(v);
            a.VirtualMachineAdapter = new VirtualMachineAdapter(); a.VirtualMachineAdapter.Scripts.Add(s);
        }
        Assert.Equal(kind, o.Users().Kind);
    }

    // Mzulft's Wounded01FloorMarker: a package a quest alias gives names it, and the alias is a person
    [Fact]
    public void AnAliasPackageThatNamesItSendsTheAliassActor()
    {
        using var o = new Order(); var (npc, packs) = o.F.Npc("Holder", o.Target); o.Of(npc).Packages.Clear();
        var a = new QuestAlias { ID = 0, Name = "Wounded" }; a.ForcedReference.SetTo(o.Put(o.Person("Soldier")).FormKey); a.PackageData.Add(new FormLink<IPackageGetter>(packs[0]));
        var q = new Quest(o.M.NewKey(), AccessFixture.Rel) { EditorID = "Mission" }; q.Aliases.Add(a); o.M.Mod.Quests.Add(q);
        Assert.Equal(AccessUsersKind.People, o.Users().Kind);
    }

    // an animal or monster only by a keyword that says so, and never with a person's keyword or a playable race's body beside it. Miraak's race has a playable body and a keyword of its own; a mod's race of persons can
    // bring copies of the playable files under names of its own and carry no keyword at all
    [Theory]
    [InlineData("skeever", "skeever", "ActorTypeAnimal", AccessUsersKind.CreaturesOnly)]
    [InlineData("skeever", "skeever", "ActorTypeCreature", AccessUsersKind.CreaturesOnly)]
    [InlineData("skeever", "skeever", "ActorTypeDwarven", AccessUsersKind.CreaturesOnly)]
    [InlineData("person", "person", "ActorTypeMiraak", AccessUsersKind.NotRead)]
    [InlineData("personcopy", "personcopy", "", AccessUsersKind.NotRead)]
    [InlineData("skeever", "skeever", "ActorTypeUndead ActorTypeDaedra", AccessUsersKind.NotRead)]
    [InlineData("person", "skeever", "ActorTypeCreature", AccessUsersKind.NotRead)]
    [InlineData("skeever", "person", "ActorTypeCreature", AccessUsersKind.NotRead)]
    [InlineData(null, "skeever", "ActorTypeCreature", AccessUsersKind.NotRead)]
    [InlineData("skeever", null, "ActorTypeCreature", AccessUsersKind.NotRead)]
    [InlineData("skeever", "skeever", "ActorTypeCreature ActorTypeNPC", AccessUsersKind.People)]
    public void AnAnimalIsOneByItsRacesKeywordAndNoPlayableBody(string? graph, string? skeleton, string keywords, AccessUsersKind kind)
    {
        foreach (bool listed in new[] { false, true })
        {
            using var o = new Order(); var race = o.RaceOf(o.Skeevers); Order.Body(race, graph, skeleton); o.Says(race, keywords.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            var c = o.Creature("Beast"); Order.Holds(c, o.Patrol()); if (listed) { c.Template.SetTo(o.Levelled(o.Creature("Twin"))); c.Configuration.TemplateFlags = NpcConfiguration.TemplateFlag.Traits; }
            Order.Link(o.Put(c), o.Target.Key);
            Assert.Equal((listed, kind), (listed, o.Users().Kind));
        }
    }

    // the files compared are those of the actor's own sex
    [Theory]
    [InlineData(false, false, AccessUsersKind.NotRead)]
    [InlineData(false, true, AccessUsersKind.CreaturesOnly)]
    [InlineData(true, true, AccessUsersKind.NotRead)]
    [InlineData(true, false, AccessUsersKind.CreaturesOnly)]
    public void TheBodyIsThatOfTheActorsOwnSex(bool personsSex, bool female, AccessUsersKind kind)
    {
        using var o = new Order(); Order.Body(o.RaceOf(o.Skeevers), "person", "person", personsSex); var c = o.Creature("Beast"); if (female) c.Configuration.Flags |= NpcConfiguration.Flag.Female;
        Order.Holds(c, o.Patrol()); Order.Link(o.Put(c), o.Target.Key);
        Assert.Equal(kind, o.Users().Kind);
    }

    // to stay near its linked reference is no use of it either
    [Theory]
    [InlineData(true, AccessUsersKind.CreaturesOnly)]
    [InlineData(false, AccessUsersKind.NotRead)]
    public void ALinkIsATieOnlyWhereAPackageTargetsItAndNotWhereItStaysNearIt(bool target, AccessUsersKind kind)
    {
        using var o = new Order(); var c = o.Creature("Skeever"); var p = o.ToLinks("Act", null, target ? [((sbyte)0, null)] : []); Order.Holds(c, p); Order.Link(o.Put(c), o.Target.Key);
        p.Data[1] = new PackageDataLocation { Name = "Near", Location = new LocationTargetRadius { Target = new LocationFallback { Type = LocationTargetRadius.LocationType.LinkedReference }, Radius = 64 } };
        Assert.Equal(kind, o.Users().Kind);
    }

    // a package that names the object in a condition, or to stay near it, sends nobody to it; a target its child replaces is not the child's, and one the child leaves alone is. Nobody is found to hold the template itself, so only the person read through settles the inherited case
    [Theory]
    [InlineData("target", AccessUsersKind.CreaturesOnly)]
    [InlineData("condition", AccessUsersKind.NotRead)]
    [InlineData("near it", AccessUsersKind.NotRead)]
    [InlineData("inherited", AccessUsersKind.People)]
    [InlineData("replaced", AccessUsersKind.NotRead)]
    public void OnlyATargetOfThePackageIsATie(string how, AccessUsersKind kind)
    {
        using var o = new Order(); var c = how == "inherited" ? o.Person("Farmer") : o.Creature("Skeever"); var p = o.ToLinks("Act", null); var elsewhere = o.Marker(); o.Put(c);
        PackageDataTarget At(FixtureRef r) { var t = new PackageTargetSpecificReference(); t.Reference.SetTo(r.Key); return new PackageDataTarget { Name = "Target", Target = t }; }
        p.Data[0] = At(how is "target" or "inherited" or "replaced" ? o.Target : elsewhere); Order.Holds(c, p);
        if (how == "condition") { var d = new GetDisabledConditionData { RunOnType = Condition.RunOnType.Reference }; d.Reference.SetTo(o.Target.Key); p.Conditions.Add(new ConditionFloat { Data = d, ComparisonValue = 0 }); }
        if (how == "near it") { var l = new LocationTarget(); l.Link.SetTo(o.Target.Key); p.Data[1] = new PackageDataLocation { Name = "Near", Location = new LocationTargetRadius { Target = l, Radius = 64 } }; }
        if (how is "inherited" or "replaced") { var child = o.ToLinks("Child", p); if (how == "replaced") child.Data[0] = At(elsewhere); c.Packages.Clear(); Order.Holds(c, child); }
        Assert.Equal(kind, o.Users().Kind);
    }

    // nothing in the room itself changes, and whether its object is an animal's does
    [Theory]
    [InlineData("a person's link", true)]
    [InlineData("the creature's link", true)]
    [InlineData("the template of its package", true)]
    [InlineData("the race", true)]
    [InlineData("an owner", true)]
    public void ARoomIsJudgedAgainWhereWhomTheRecordsSendToItsObjectChanges(string what, bool differs)
    {
        using var o = new Order(); var c = o.Creature("Skeever"); var template = o.ToLinks("Template", null, (0, null)); Order.Holds(c, o.ToLinks("Act", template)); var actor = o.Put(c); Order.Link(actor, o.Target.Key);
        var p = o.Person("Farmer"); Order.Holds(p, o.Patrol()); var farmer = o.Put(p); var second = o.Put(c);
        var mod = o.F.Plugin("Mod", o.M); void Placed(PlacedNpc of, Action<PlacedNpc> change) { var x = (PlacedNpc)of.DeepCopy(); change(x); mod.Cell(o.Hall).Persistent.Add(x); }
        switch (what)
        {
            case "a person's link": Placed(farmer, x => Order.Link(x, o.Target.Key)); break;
            case "the creature's link": Placed(actor, x => x.LinkedReferences.Clear()); break;
            case "the template of its package": var t = template.DeepCopy(); t.Data.Clear(); mod.Mod.Packages.Add(t); break;
            case "the race": var r = o.RaceOf(o.Skeevers).DeepCopy(); r.Keywords!.Clear(); mod.Mod.Races.Add(r); break;
            case "an owner": var held = (PlacedObject)o.Obj(o.Target).DeepCopy(); held.Owner.SetTo(p.FormKey); mod.Cell(o.Hall).Persistent.Add(held); break;
            default: throw new ArgumentOutOfRangeException(nameof(what));
        }
        AccessOrderRead before = o.Read(), after = o.Read(mod);
        Assert.Equal(AccessUsersKind.CreaturesOnly, before.UsersOf(o.Target.Key).Kind); Assert.Equal(!differs, after.UsersOf(o.Target.Key).Kind == AccessUsersKind.CreaturesOnly);
        Assert.Equal(differs ? [o.Hall.Cell] : [], after.RoomsWhereUsersDiffer(before)); Assert.Equal(differs ? [o.Hall.Cell] : [], before.RoomsWhereUsersDiffer(after));
    }

    // the kind of its users, which of them they are, or the way they are sent: each is saved with the object's uses, and the sentence about it rests on it
    [Theory]
    [InlineData("a package for the person linked to it", AccessUsersKind.NotRead, AccessUsersKind.People, true)]
    [InlineData("a second person", AccessUsersKind.People, AccessUsersKind.People, true)]
    [InlineData("the person starts disabled", AccessUsersKind.People, AccessUsersKind.People, true)]
    [InlineData("a condition that names it", AccessUsersKind.NotNamed, AccessUsersKind.NotRead, true)]
    [InlineData("a second creature", AccessUsersKind.CreaturesOnly, AccessUsersKind.CreaturesOnly, true)]
    [InlineData("the creature's name", AccessUsersKind.CreaturesOnly, AccessUsersKind.CreaturesOnly, false)]
    [InlineData("the creature by another marker", AccessUsersKind.CreaturesOnly, AccessUsersKind.CreaturesOnly, true)]
    [InlineData("the switch the person hangs on", AccessUsersKind.People, AccessUsersKind.People, true)]
    [InlineData("a person not sent to it is moved", AccessUsersKind.CreaturesOnly, AccessUsersKind.CreaturesOnly, false)]
    public void ARoomIsJudgedAgainWhereAnythingSavedOfTheUsersOfItsObjectDiffers(string what, AccessUsersKind was, AccessUsersKind now, bool differs)
    {
        using var o = new Order(); var c = o.Creature("Skeever"); Order.Holds(c, o.Patrol()); var p = o.Person("Farmer"); var walk = o.Patrol("Walk"); if (what != "a package for the person linked to it") Order.Holds(p, walk);
        PlacedNpc actor = o.Put(c), other = o.Put(c), farmer = o.Put(p), guest = o.Put(p); var elsewhere = o.F.Room("Other"); var via = o.M.Place(elsewhere, o.MarkerBase, new Vector3(30, 60, 0), persistent: true);
        Order.Link(o.M.Cell(elsewhere).Persistent.Concat(o.M.Cell(elsewhere).Temporary).OfType<PlacedObject>().Single(x => x.FormKey == via.Key), o.Target.Key);
        if (was == AccessUsersKind.CreaturesOnly) Order.Link(actor, o.Target.Key); else if (was != AccessUsersKind.NotNamed) Order.Link(farmer, o.Target.Key);
        var lever = o.M.Place(elsewhere, o.MarkerBase, new Vector3(90, 60, 0), persistent: true); if (what == "the switch the person hangs on") { farmer.EnableParent = new EnableParent(); farmer.EnableParent.Reference.SetTo(lever.Key); }
        var mod = o.F.Plugin("Mod", o.M); void Placed(PlacedNpc of, Action<PlacedNpc> change) { var x = (PlacedNpc)of.DeepCopy(); change(x); mod.Cell(o.Hall).Persistent.Add(x); }
        switch (what)
        {
            case "a package for the person linked to it": var n = p.DeepCopy(); Order.Holds(n, walk); mod.Mod.Npcs.Add(n); break;
            case "a second person": Placed(guest, x => Order.Link(x, o.Target.Key)); break;
            case "the person starts disabled": Placed(farmer, x => x.SkyrimMajorRecordFlags |= SkyrimMajorRecord.SkyrimMajorRecordFlag.InitiallyDisabled); break;
            case "a condition that names it": var t = walk.DeepCopy(); var d = new GetDisabledConditionData { RunOnType = Condition.RunOnType.Reference }; d.Reference.SetTo(o.Target.Key); t.Conditions.Add(new ConditionFloat { Data = d, ComparisonValue = 0 }); mod.Mod.Packages.Add(t); break;
            case "a second creature": Placed(other, x => Order.Link(x, o.Target.Key)); break;
            case "the creature's name": var named = c.DeepCopy(); named.Name = "Rat"; mod.Mod.Npcs.Add(named); break;
            case "the creature by another marker": Placed(actor, x => { x.LinkedReferences.Clear(); Order.Link(x, via.Key); }); break;
            case "the switch the person hangs on": var l = (PlacedObject)o.M.Cell(elsewhere).Persistent.Concat(o.M.Cell(elsewhere).Temporary).Single(x => x.FormKey == lever.Key).DeepCopy(); l.SkyrimMajorRecordFlags |= SkyrimMajorRecord.SkyrimMajorRecordFlag.InitiallyDisabled; mod.Cell(elsewhere).Persistent.Add(l); break;
            case "a person not sent to it is moved": Placed(guest, x => x.Placement!.Position = new(100, 100, 0)); break;
            default: throw new ArgumentOutOfRangeException(nameof(what));
        }
        AccessOrderRead before = o.Read(), after = o.Read(mod);
        Assert.Equal((was, now), (before.UsersOf(o.Target.Key).Kind, after.UsersOf(o.Target.Key).Kind));
        // the marker that leads on to it stands in another room, which is that one's own matter
        Assert.Equal((differs, differs), (after.RoomsWhereUsersDiffer(before).Contains(o.Hall.Cell), before.RoomsWhereUsersDiffer(after).Contains(o.Hall.Cell)));
    }

    // a switch is an object of its own room, and what hangs on it says nothing of who uses it: a mod that hangs a person on it changes that person's object, in the hall, and not the switch's room
    [Fact]
    public void ASwitchThatAPersonIsHungOnIsNoReasonToJudgeItsOwnRoomAgain()
    {
        using var o = new Order(); var p = o.Person("Farmer"); Order.Holds(p, o.Patrol()); var farmer = o.Put(p); Order.Link(farmer, o.Target.Key);
        var room = o.F.Room("Other"); var lever = o.M.Place(room, o.MarkerBase, new Vector3(90, 60, 0), persistent: true);
        var mod = o.F.Plugin("Mod", o.M); var hung = (PlacedNpc)farmer.DeepCopy(); hung.EnableParent = new EnableParent(); hung.EnableParent.Reference.SetTo(lever.Key); mod.Cell(o.Hall).Persistent.Add(hung);
        AccessOrderRead before = o.Read(), after = o.Read(mod);
        Assert.Equal((AccessUsersKind.NotNamed, AccessUsersKind.NotNamed), (before.UsersOf(lever.Key).Kind, after.UsersOf(lever.Key).Kind));
        Assert.Equal([o.Hall.Cell], after.RoomsWhereUsersDiffer(before)); Assert.Equal([o.Hall.Cell], before.RoomsWhereUsersDiffer(after));
    }

    // a mod's quest names the object, and nobody is sent to it in either order: its users were none and are not read now, so its own room, and no other, is judged again
    [Fact]
    public void AQuestThatComesToNameAnObjectIsAReasonToJudgeItsRoomAgain()
    {
        using var o = new Order(); var mod = o.F.Plugin("Mod", o.M); var q = new Quest(mod.NewKey(), AccessFixture.Rel) { EditorID = "Quest" }; var alias = new QuestAlias { ID = 1, Name = "Chair" }; alias.ForcedReference.SetTo(o.Target.Key); q.Aliases.Add(alias); mod.Mod.Quests.Add(q);
        AccessOrderRead before = o.Read(), after = o.Read(mod);
        Assert.Equal((AccessUsersKind.NotNamed, AccessUsersKind.NotRead), (before.UsersOf(o.Target.Key).Kind, after.UsersOf(o.Target.Key).Kind));
        Assert.Equal([o.Hall.Cell], after.RoomsWhereUsersDiffer(before)); Assert.Equal([o.Hall.Cell], before.RoomsWhereUsersDiffer(after));
    }

    // a load door is the other end of another door, and a switch has things hung on it: nobody is sent to either by that; a quest that names it as well leaves its users not read
    [Theory] [InlineData("other door", false, AccessUsersKind.NotNamed)] [InlineData("other door", true, AccessUsersKind.NotRead)] [InlineData("hung on it", false, AccessUsersKind.NotNamed)] [InlineData("hung on it", true, AccessUsersKind.NotRead)]
    public void TheOtherDoorAndWhatHangsOnAnObjectNameNoUserOfIt(string by, bool quest, AccessUsersKind kind)
    {
        using var o = new Order(); var room = o.F.Room("Other"); var other = o.M.Place(room, o.MarkerBase, new Vector3(90, 60, 0), persistent: true);
        var it = o.M.Cell(room).Persistent.Concat(o.M.Cell(room).Temporary).OfType<PlacedObject>().Single(x => x.FormKey == other.Key);
        if (by == "other door") { it.TeleportDestination = new TeleportDestination(); it.TeleportDestination.Door.SetTo(o.Target.Key); } else { it.EnableParent = new EnableParent(); it.EnableParent.Reference.SetTo(o.Target.Key); }
        if (quest) { var q = new Quest(o.M.NewKey(), AccessFixture.Rel) { EditorID = "Quest" }; var alias = new QuestAlias { ID = 1, Name = "Door" }; alias.ForcedReference.SetTo(o.Target.Key); q.Aliases.Add(alias); o.M.Mod.Quests.Add(q); }
        Assert.Equal(kind, o.Users().Kind);
    }

    // that a person is a user, whether that person is there at load, and where, are three things
    [Theory]
    [InlineData("here", AccessAtLoad.On, false, null)]
    [InlineData("starts disabled", AccessAtLoad.Off, true, null)]
    [InlineData("switch off", AccessAtLoad.Off, false, AccessAtLoad.Off)]
    [InlineData("opposite of a switch that is off", AccessAtLoad.On, false, AccessAtLoad.Off)]
    [InlineData("switch not placed", AccessAtLoad.NotDecided, false, AccessAtLoad.NotDecided)]
    [InlineData("another room", AccessAtLoad.On, false, null)]
    [InlineData("nowhere", null, false, null)]
    public void WhatTheRecordsSayOfAPersonsPresenceIsSavedApart(string how, AccessAtLoad? load, bool disabled, AccessAtLoad? switched)
    {
        using var o = new Order(); var p = o.Person("Farmer"); var other = o.F.Room("Other"); string? on = null, room = null, who;
        if (how == "nowhere") { var act = new Package(o.M.NewKey(), AccessFixture.Rel) { EditorID = "Act", ScheduleHour = -1 }; var t = new PackageTargetSpecificReference(); t.Reference.SetTo(o.Target.Key); act.Data[0] = new PackageDataTarget { Name = "T", Target = t }; o.M.Mod.Packages.Add(act); Order.Holds(p, act); who = p.FormKey.ToString(); }
        else
        {
            Order.Holds(p, o.Patrol()); PlacedNpc r;
            if (how == "another room") { var k = o.M.Actor(other, p.FormKey, new Vector3(60, 60, 0)).Key; r = o.M.Cell(other).Persistent.Concat(o.M.Cell(other).Temporary).OfType<PlacedNpc>().Single(x => x.FormKey == k); room = other.Cell.ToString(); }
            else r = o.Put(p);
            Order.Link(r, o.Target.Key); who = r.FormKey.ToString();
            if (disabled) r.SkyrimMajorRecordFlags |= SkyrimMajorRecord.SkyrimMajorRecordFlag.InitiallyDisabled;
            if (how.Contains("switch", StringComparison.Ordinal))
            {
                var lever = o.Marker(); o.Obj(lever).SkyrimMajorRecordFlags |= SkyrimMajorRecord.SkyrimMajorRecordFlag.InitiallyDisabled;
                var at = how == "switch not placed" ? FormKey.Factory("0ABCDE:" + o.M.FileName) : lever.Key; on = at.ToString();
                r.EnableParent = new EnableParent { Flags = how.StartsWith("opposite", StringComparison.Ordinal) ? EnableParent.Flag.SetEnableStateToOppositeOfParent : 0 }; r.EnableParent.Reference.SetTo(at);
            }
        }
        var u = o.Users(); bool nowhere = how == "nowhere"; Assert.Equal(AccessUsersKind.People, u.Kind);
        Assert.Equal(new AccessPersonUser(who, $"{p.EditorID} ({p.FormKey})", AccessUserTie.Package, nowhere ? AccessUserWay.Object : AccessUserWay.Link, load, disabled, on, switched, room), Assert.Single(u.People));
        Assert.Equal(u, AccessJson.Read<AccessObjectUsers>(AccessJson.Write(u)));
    }

    // a later plugin renames the keyword: the races that carry it are no longer persons by it
    [Fact]
    public void ThePersonsKeywordIsTheWinningRecordsOne()
    {
        using var o = new Order(); var p = o.Person("Farmer"); Order.Holds(p, o.Patrol()); Order.Link(o.Put(p), o.Target.Key);
        var patch = o.F.Plugin("Patch.esp", o.M); var k = o.M.Mod.Keywords.Single(x => x.EditorID == "ActorTypeNPC").DeepCopy(); k.EditorID = "SomethingElse"; patch.Mod.Keywords.Add(k);
        Assert.Equal(AccessUsersKind.People, o.Users().Kind);
        Assert.Equal(AccessUsersKind.NotRead, o.Users(null, patch).Kind);
    }

    [Fact]
    public void AnOwnerIsAUser()
    {
        using var o = new Order(); o.Obj(o.Target).Owner.SetTo(o.Creature("Skeever").FormKey);
        CreaturesOnly(o.Users(), (AccessUserTie.Owner, AccessUserWay.Object));
    }

    // an animal is sent to it as well, and owns nothing: whoever else owns it decides
    [Theory]
    [InlineData("a person", AccessUsersKind.People)]
    [InlineData("a faction with a person in it", AccessUsersKind.NotRead)]
    [InlineData("a faction of animals", AccessUsersKind.NotRead)]
    public void AnOwnerWhoIsOrMayBeAPersonKeepsItFromBeingAnAnimals(string owner, AccessUsersKind kind)
    {
        using var o = new Order(); var c = o.Creature("Skeever"); Order.Holds(c, o.Patrol()); Order.Link(o.Put(c), o.Target.Key); var p = o.Person("Farmer");
        var f = new Faction(o.M.NewKey(), AccessFixture.Rel) { EditorID = "Owners" }; o.M.Mod.Factions.Add(f);
        foreach (var n in owner == "a faction of animals" ? new[] { c } : [p, c]) { var r = new RankPlacement { Rank = 0 }; r.Faction.SetTo(f.FormKey); n.Factions.Add(r); }
        o.Obj(o.Target).Owner.SetTo(owner == "a person" ? p.FormKey : f.FormKey);
        Assert.Equal(kind, o.Users().Kind);
    }

    [Fact]
    public void APackageNobodyIsFoundToHoldLeavesTheUsersUnread()
    {
        using var o = new Order(); o.Of(o.F.Npc("Holder", o.Target).Npc).Packages.Clear();
        Assert.Equal(AccessUsersKind.NotRead, o.Users().Kind);
    }

    // a later plugin's version of the actor without the link decides
    [Fact]
    public void ALaterVersionOfTheActorWithoutTheLinkDecides()
    {
        using var o = new Order(); var c = o.Creature("Skeever"); Order.Holds(c, o.Patrol()); var a = o.Put(c); Order.Link(a, o.Target.Key);
        var patch = o.F.Plugin("Patch.esp", o.M); var changed = a.DeepCopy(); changed.LinkedReferences.Clear(); patch.Cell(o.Hall).Persistent.Add(changed);
        Assert.Equal(AccessUsersKind.NotNamed, o.Users(null, patch).Kind);
    }

    // and so does a later version of a package without the target
    [Fact]
    public void ALaterVersionOfAPackageWithoutTheTargetDecides()
    {
        using var o = new Order(); var (npc, packs) = o.F.Npc("Skeever", o.Target); o.Of(npc).Race.SetTo(o.Skeevers); o.Put(o.Of(npc));
        var patch = o.F.Plugin("Patch.esp", o.M); var p = o.M.Mod.Packages.Single(x => x.FormKey == packs[0]).DeepCopy(); p.Data.Clear(); patch.Mod.Packages.Add(p);
        CreaturesOnly(o.Users(), (AccessUserTie.Package, AccessUserWay.Object));
        Assert.Equal(AccessUsersKind.NotNamed, o.Users(null, patch).Kind);
    }

    // the same marker, creature and links in another room, moved and turned: the answer is the records', not the place's
    [Fact]
    public void TheSameTiesInAnotherRoomGiveTheSameAnswer()
    {
        using var o = new Order(); var yard = o.F.Room("Yard"); o.M.Navmesh(yard, NavShape.Grid(0, 0, 512, 512, 0)); var c = o.Creature("Skeever"); Order.Holds(c, o.Patrol());
        FixtureRef Laid(FixtureRoom room, Vector3 shift, float yaw)
        {
            var end = o.M.Place(room, o.MarkerBase, new Vector3(100, 200, 0) + shift, yaw, persistent: true); var first = o.M.Place(room, o.MarkerBase, new Vector3(100, 100, 0) + shift, yaw, persistent: true);
            var actor = o.M.Actor(room, c.FormKey, new Vector3(60, 60, 0) + shift, yaw); var cell = o.M.Cell(room); var all = cell.Persistent.Concat(cell.Temporary).ToList();
            Order.Link(all.Single(x => x.FormKey == actor.Key), first.Key); Order.Link(all.Single(x => x.FormKey == first.Key), end.Key); return end;
        }
        var here = Laid(o.Hall, Vector3.Zero, 0); var there = Laid(yard, new Vector3(150, -30, 40), 2.1f);
        CreaturesOnly(o.Users(here), (AccessUserTie.Package, AccessUserWay.Path)); CreaturesOnly(o.Users(there), (AccessUserTie.Package, AccessUserWay.Path));
    }

    // a mod links a person to a creature's marker, and another takes the link away again
    [Fact]
    public void APersonsTieAddedChangesTheAnswerAndRemovedBringsItBack()
    {
        using var o = new Order(); var patrol = o.Patrol(); var c = o.Creature("Skeever"); var p = o.Person("Guard"); Order.Holds(c, patrol); Order.Holds(p, patrol); Order.Link(o.Put(c), o.Target.Key); var guard = o.Put(p);
        var adds = o.F.Plugin("Adds.esp", o.M); var linked = guard.DeepCopy(); Order.Link(linked, o.Target.Key); adds.Cell(o.Hall).Persistent.Add(linked);
        var removes = o.F.Plugin("Removes.esp", o.M); removes.Cell(o.Hall).Persistent.Add(guard.DeepCopy());
        var before = o.Users(); CreaturesOnly(before, (AccessUserTie.Package, AccessUserWay.Link));
        Assert.Equal(AccessUsersKind.People, o.Users(null, adds).Kind);
        Assert.Equal(before, o.Users(null, adds, removes));
    }

    [Theory]
    [InlineData(false, false, true)]    // creatures are sent to one of the kind, nobody to the other, and the record asks for no kind of actor
    [InlineData(true, false, false)]    // a person is sent to another of the kind
    [InlineData(false, true, false)]    // the record asks for a person, whoever is sent
    public void Furniture_is_of_creatures_only_where_no_person_is_sent_to_any_of_its_kind(bool person, bool asksForPeople, bool expected)
    {
        using var o = new Order(); var kind = o.F.Chair("Port"); if (asksForPeople) o.M.Mod.Furniture.Single(f => f.FormKey == kind).InteractionKeyword.SetTo(FormKey.Factory("013794:Skyrim.esm"));
        var named = o.Marker(kind); var unnamed = o.Marker(kind); var other = o.Marker(kind); var patrol = o.Patrol();
        var rat = o.Creature("Rat"); Order.Holds(rat, patrol); Order.Link(o.Put(rat), named.Key);
        if (person) { var guard = o.Person("Guard"); Order.Holds(guard, patrol); Order.Link(o.Put(guard), other.Key); }
        var read = o.Read();
        Assert.Equal(AccessUsersKind.NotNamed, read.UsersOf(unnamed.Key).Kind);
        Assert.Equal(expected, read.FurnitureOfCreatures(unnamed.Key));
    }
}

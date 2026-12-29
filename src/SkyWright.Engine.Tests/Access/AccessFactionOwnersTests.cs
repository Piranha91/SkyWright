using System.Numerics;
using System.Text.Json.Nodes;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access;

// The head room of an object a faction owns: judged for the taller of the tallest default adult (1.0 here, which 131 units are enough for) and the faction's tallest member
// by the winning records (136 units for one up to 1.339 times the usual height). What keeps the members from being read is told apart from a faction with nobody in it.
public class AccessFactionOwnersTests
{
    static readonly AccessCalibration Shipped = AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath);
    static readonly FormKey NordRace = AccessNpcBody.Standard.Race!.Value;

    /// <summary>A hall with an owned chair, a yard where the members stand, and one playable adult race of the usual height.</summary>
    sealed class Order : IDisposable
    {
        public readonly AccessFixture F = new("Fo"); public readonly FixtureRoom Hall, Yard; public readonly FixtureRef Chair; public readonly FormKey People, Guild; int _x = 50;
        readonly List<ISkyrimModGetter> _mods = []; FixtureOrder? _written; readonly Keyword _human;
        public FixturePlugin M => F.Master;
        public string TheGuild => $"the faction Guild ({Guild})";
        public Order(int? rank = null)
        {
            Hall = F.Room("Hall"); Yard = F.Room("Yard"); M.Navmesh(Hall, NavShape.Grid(0, 0, 512, 512, 0)); M.Navmesh(Yard, NavShape.Grid(0, 0, 512, 512, 0));
            Chair = NewChair(256);
            _human = new Keyword(M.NewKey(), AccessFixture.Rel) { EditorID = "ActorTypeNPC" }; M.Mod.Keywords.Add(_human);
            People = NewRace(M.NewKey(), "PeopleRace", 1); Guild = Faction("Guild"); Owns(Guild, Chair, rank);
        }
        public FormKey NewRace(FormKey key, string name, float height)
        {
            var race = new Race(key, AccessFixture.Rel) { EditorID = name, Height = new GenderedItem<float>(height, height), Flags = Race.Flag.Playable, Keywords = [new FormLink<IKeywordGetter>(_human.FormKey)] };
            M.Mod.Races.Add(race); return key;
        }
        public FixtureRef NewChair(float x) => M.Place(Hall, F.Chair(), new Vector3(x, 256, 0));
        public FormKey Faction(string name) { var f = new Faction(M.NewKey(), AccessFixture.Rel) { EditorID = name }; M.Mod.Factions.Add(f); return f.FormKey; }
        public void Owns(FormKey owner, FixtureRef chair, int? rank = null)
        { var o = M.Cell(Hall).Temporary.Concat(M.Cell(Hall).Persistent).OfType<PlacedObject>().Single(x => x.FormKey == chair.Key); o.Owner.SetTo(owner); o.FactionRank = rank; }
        /// <summary>An NPC of this height with these faction entries, placed in the yard unless asked otherwise.</summary>
        public Npc Npc(string name, float height, FormKey? faction = null, sbyte rank = 0, bool placed = true)
        {
            var key = F.Npc(name).Npc; var n = M.Mod.Npcs.Single(x => x.FormKey == key); n.Race.SetTo(People); n.Height = height;
            if (faction is { } f) n.Factions.Add(new RankPlacement { Faction = new FormLink<IFactionGetter>(f), Rank = rank });
            if (placed) Put(n); return n;
        }
        public PlacedNpc Put(Npc n, bool hall = false)
        { var room = hall ? Hall : Yard; var r = M.Actor(room, n.FormKey, new Vector3(_x += 40, 100, 0)); return M.Cell(room).Persistent.Concat(M.Cell(room).Temporary).OfType<PlacedNpc>().Single(x => x.FormKey == r.Key); }
        public void From(Npc n, FormKey template) { n.Template = new FormLinkNullable<INpcSpawnGetter>(template); n.Configuration.TemplateFlags = NpcConfiguration.TemplateFlag.Factions; }
        public FormKey List(string name, params Npc[] of)
        {
            var l = new LeveledNpc(M.NewKey(), AccessFixture.Rel) { EditorID = name, Entries = [] };
            foreach (var n in of) l.Entries.Add(new LeveledNpcEntry { Data = new LeveledNpcEntryData { Level = 1, Count = 1, Reference = new FormLink<INpcSpawnGetter>(n.FormKey) } });
            M.Mod.LeveledNpcs.Add(l); return l.FormKey;
        }
        public void Alias(string name, FormKey faction, FormKey? unique)
        {
            var a = new QuestAlias { ID = 1, Name = name }; a.Factions.Add(new FormLink<IFactionGetter>(faction)); if (unique is { } u) a.UniqueActor.SetTo(u);
            var q = new Quest(M.NewKey(), AccessFixture.Rel) { EditorID = "FoQuest" }; q.Aliases.Add(a); M.Mod.Quests.Add(q);
        }
        public AccessOrderRead Read(params FixturePlugin[] order)
        {
            _written ??= F.Write(); if (order.Length == 0) order = [M];
            var mods = order.Select(p => (ISkyrimModGetter)SkyrimMod.CreateFromBinaryOverlay(_written.Paths[p.Key], AccessFixture.Rel)).ToList(); _mods.AddRange(mods);
            return AccessOrderRead.Walk(mods, order.Select(p => p.FileName).ToList());
        }
        public (AccessHeadRoomScope Head, IReadOnlyList<AccessUseActor> Actors) Judge(FixtureRef? chair = null, AccessOrderRead? read = null)
        {
            read ??= Read(); var v = read.ViewOf(Hall.Cell, read.Combined); string at = (chair ?? Chair).Key.ToString();
            var actors = read.Population(v, read.NamedTargets()).Uses.Single(u => u.Use.Target == at && u.Use.ActorOrClass == AccessActors.NpcsInRoom).Actors!;
            return (AccessNpcBody.HeadRoomSpeaksFor(Shipped, actors, read.PlayableHeights(read.Combined)), actors);
        }
        public void Dispose() { foreach (var m in _mods) (m as IDisposable)?.Dispose(); _written?.Dispose(); }
    }

    /// <summary>The height the way must have for everybody the use is judged for, or why it is not known.</summary>
    static (float?, NotAssessedCode?) Of((AccessHeadRoomScope Head, IReadOnlyList<AccessUseActor>) j) => j.Head.Band.Band.Strict is { } s ? (s, null) : (null, j.Head.Code ?? j.Head.OpenCode);

    /// <summary>The members are not all known: the exact words of the gap, as they are kept with the actor that stands for the faction.</summary>
    static void Unread((AccessHeadRoomScope Head, IReadOnlyList<AccessUseActor> Actors) j, string gap)
    {
        Assert.Equal(gap, JsonNode.Parse(AccessJson.Write(j.Actors.Single(a => a.Faction)))!["members"]?["gap"]?.ToString());
        Assert.Equal((null, NotAssessedCode.NpcHeightUnread), Of(j)); Assert.True(Assert.Single(j.Head.OpenFor).Faction);
    }

    [Fact]
    public void A_member_taller_than_every_default_adult_decides_wherever_that_member_stands()
    {
        using var o = new Order(); o.Npc("Small", 1, o.Guild); o.Put(o.Npc("Big", 1, o.Guild, placed: false)).Scale = 1.2f;
        var j = o.Judge(); Assert.Equal((136f, null), Of(j)); Assert.Matches(@"^\w*Big \(.*\) of the faction Guild \(", j.Head.Basis!.Body); Assert.Equal(1.2f, j.Head.Basis.Scale, 4);
        // one actor stands for the faction: nobody of it is an NPC of the room
        Assert.True(Assert.Single(j.Actors).Faction);
    }

    [Fact]
    public void A_faction_known_to_have_nobody_in_it_is_judged_for_the_default_adult()
    {
        using var o = new Order(); o.Npc("Stranger", 1.3f, o.Faction("Others"));
        Assert.Equal((131f, null), Of(o.Judge()));
    }

    [Fact]
    public void A_member_no_plugin_places_is_asked_about_at_its_records_own_height()
    {
        using var o = new Order(); o.Npc("Later", 1.2f, o.Guild, placed: false);
        Assert.Equal((136f, null), Of(o.Judge()));
    }

    /// <summary>The flag "use the template's factions": the template's entries count, and the record's own do not.</summary>
    [Theory]
    [InlineData(true, 136f)]
    [InlineData(false, 131f)]
    public void The_factions_of_a_template_count_where_the_record_takes_them_from_it(bool templateIsIn, float needs)
    {
        using var o = new Order();
        var pattern = o.Npc("Pattern", 1, templateIsIn ? o.Guild : null, placed: false); o.From(o.Npc("Big", 1.2f, templateIsIn ? null : o.Guild), pattern.FormKey);
        Assert.Equal((needs, null), Of(o.Judge()));
    }

    /// <summary>A rank below 0 is no membership, and an object that asks for a rank belongs to those who have it.</summary>
    [Theory]
    [InlineData(-1, null, 131f)]
    [InlineData(0, null, 136f)]
    [InlineData(1, 2, 131f)]
    [InlineData(2, 2, 136f)]
    public void A_rank_that_excludes_leaves_the_NPC_out(int rank, int? asked, float needs)
    {
        using var o = new Order(asked); o.Npc("Big", 1.2f, o.Guild, (sbyte)rank);
        Assert.Equal((needs, null), Of(o.Judge()));
    }

    [Fact]
    public void A_member_taller_than_every_measured_body_leaves_the_head_room_not_measured_and_is_named()
    {
        using var o = new Order(); o.Npc("Small", 1, o.Guild); o.Npc("Giant", 1.4f, o.Guild);
        var j = o.Judge(); Assert.Equal((null, NotAssessedCode.NpcHeadRoomUnmeasured), Of(j)); Assert.Matches(@"^\w*Giant \(", Assert.Single(j.Head.OpenFor).Name);
    }

    /// <summary>What stops the room's own NPC goes on stopping that NPC, and nothing more: an owner's body asks for room and is never shown to be stopped, whether it is too tall to have been measured or not.</summary>
    [Theory]
    [InlineData(1.4f, null)]
    [InlineData(1f, 131f)]
    public void An_owners_body_asks_for_more_room_and_never_says_who_is_stopped(float member, float? needs)
    {
        using var o = new Order(); o.NewRace(NordRace, "NordRace", 1.03f); o.Npc("Member", member, o.Guild);
        var local = o.Npc("Local", 1, placed: false); local.Race.SetTo(NordRace); o.Put(local, hall: true); var free = o.NewChair(400); var read = o.Read();
        var alone = o.Judge(free, read); Assert.Equal((131f, 128f), (alone.Head.Band.Band.Strict, alone.Head.Band.Band.Generous));
        var owned = o.Judge(o.Chair, read); Assert.Equal((needs, 128f), (owned.Head.Band.Band.Strict, owned.Head.Band.Band.Generous));
        if (needs is null) Assert.Matches(@"^\w*Member \(", Assert.Single(owned.Head.OpenFor).Name);
        // the walk is for the room's own NPC
        AccessNpcWalker Walks((AccessHeadRoomScope Head, IReadOnlyList<AccessUseActor> Actors) j) => AccessNpcWalker.Of(Shipped, j.Actors, j.Head) with { HeadRoom = null };
        Assert.Equal(Walks(alone), Walks(owned));
    }

    /// <summary>What is not known about the owners leaves open whether there is room for the tallest of them, and nothing else: the room's own NPC is stopped, and walks, as beside an object nobody owns.
    /// An NPC of the room whose height is not read goes on leaving everything open.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void What_is_not_known_of_the_owners_takes_nothing_from_the_rooms_own_NPC(bool localRead)
    {
        using var o = new Order(); o.NewRace(NordRace, "NordRace", 1.03f); o.Alias("Innkeeper", o.Guild, null);
        var local = o.Npc("Local", 1, placed: false); if (localRead) local.Race.SetTo(NordRace); else local.Height = 0; o.Put(local, hall: true); var free = o.NewChair(400); var read = o.Read();
        var alone = o.Judge(free, read); var owned = o.Judge(o.Chair, read); Assert.Equal(localRead ? 128f : null, alone.Head.Band.Band.Generous);
        Assert.Equal((null, alone.Head.Band.Band.Generous), (owned.Head.Band.Band.Strict, owned.Head.Band.Band.Generous));
        Assert.Equal(localRead ? null : NotAssessedCode.NpcHeightUnread, owned.Head.Code); Assert.Equal(NotAssessedCode.NpcHeightUnread, owned.Head.Code ?? owned.Head.OpenCode);
        // the room the room's own NPC needs is as well known as before; what the use needs is not, for the owners
        if (localRead) { var needs = alone.Head.Needs.Select(n => (n.Name.Name, n.Scale, n.Verdict.Band)).ToList(); Assert.Equal(131f, Assert.Single(needs).Band.Strict); Assert.Equal(needs, owned.Head.Needs.Select(n => (n.Name.Name, n.Scale, n.Verdict.Band))); } Assert.Null(owned.Head.Basis);
        Assert.Contains(o.TheGuild, owned.Head.OpenFor.Select(n => n.Name)); Assert.Contains("the quest alias Innkeeper of FoQuest", owned.Head.FactionGap, StringComparison.Ordinal);
        AccessNpcWalker Walks((AccessHeadRoomScope Head, IReadOnlyList<AccessUseActor> Actors) j) => AccessNpcWalker.Of(Shipped, j.Actors, j.Head) with { HeadRoom = null };
        Assert.Equal(Walks(alone), Walks(owned)); Assert.Equal(alone.Head.Band.Band.Generous, AccessNpcWalker.Of(Shipped, owned.Actors, owned.Head).HeadRoom?.Generous);
    }

    /// <summary>A member whose own body was measured to be stopped at a height stops nobody there: nothing says that the member comes.</summary>
    [Fact]
    public void Members_alone_are_no_evidence_of_a_stop()
    {
        using var o = new Order(); o.NewRace(NordRace, "NordRace", 1.03f); o.Npc("Nord", 1, o.Guild).Race.SetTo(NordRace);
        var j = o.Judge(); Assert.Equal((131f, null), (j.Head.Band.Band.Strict, j.Head.Band.Band.Generous));
        var walks = AccessNpcWalker.Of(Shipped, j.Actors, j.Head); Assert.Equal((false, false, 0), (walks.StandardBody, walks.MeasuredBody, walks.Bodies!.Count));
    }

    [Fact]
    public void Two_objects_of_two_factions_are_each_judged_for_their_own_members()
    {
        using var o = new Order(); var small = o.Faction("SmallGuild"); var other = o.NewChair(400); o.Owns(small, other);
        o.Npc("Big", 1.2f, o.Guild); o.Npc("Small", 0.9f, small); var read = o.Read();
        Assert.Equal((136f, null), Of(o.Judge(o.Chair, read))); Assert.Equal((131f, null), Of(o.Judge(other, read)));
    }

    /// <summary>An NPC that takes its factions from a levelled list is a member where every NPC of the list is, and none where none is; where some are, the members are not all known, whether or not a plugin
    /// places it. A faction the list never names is as well known as before.</summary>
    [Theory]
    [InlineData(2, true, 136f)]
    [InlineData(0, true, 131f)]
    [InlineData(1, true, null)]
    [InlineData(1, false, null)]
    public void A_levelled_list_answers_only_where_all_its_NPCs_answer_alike(int membersOnIt, bool placed, float? needs)
    {
        using var o = new Order(); var apart = o.Faction("Apart"); var other = o.NewChair(400); o.Owns(apart, other);
        Npc a = o.Npc("A", 1, membersOnIt > 0 ? o.Guild : null, placed: false), b = o.Npc("B", 1, membersOnIt > 1 ? o.Guild : null, placed: false);
        var big = o.Npc("Big", 1.2f, placed: placed); var list = o.List("Picks", a, b); o.From(big, list); var read = o.Read(); var j = o.Judge(read: read);
        Assert.Equal((131f, null), Of(o.Judge(other, read)));
        if (needs is null) Unread(j, $"SkyWright couldn't identify every eligible member of {o.TheGuild} because the NPC {big.EditorID} ({big.FormKey}) takes its factions from the levelled list Picks ({list}), and only some of the NPCs on it belong to that faction");
        else Assert.Equal((needs, null), Of(j));
    }

    [Fact]
    public void A_template_that_is_missing_leaves_the_members_not_all_known_and_not_empty()
    {
        using var o = new Order(); var gone = new FormKey(o.M.Key, 0xDEAD); var big = o.Npc("Big", 1.2f); o.From(big, gone);
        Unread(o.Judge(), $"SkyWright couldn't identify every eligible member of {o.TheGuild} because the NPC {big.EditorID} ({big.FormKey}) takes its factions from the template {gone}, which no plugin of this load order defines");
    }

    [Fact]
    public void A_known_member_whose_height_is_not_read_is_named()
    {
        using var o = new Order(); o.Npc("Small", 1, o.Guild); var odd = o.Npc("Odd", 0, o.Guild);
        Unread(o.Judge(), $"SkyWright couldn't read the height of {odd.EditorID} ({odd.FormKey}) of {o.TheGuild}: The NPC {odd.EditorID} ({odd.FormKey}) from {o.M.FileName} has the height 0, not a height");
    }

    /// <summary>A quest alias can put an NPC into the faction: one the records name asks for its room as a possible member, and is called no more than that; one found when the quest runs is not known.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_alias_that_gives_the_faction_adds_a_possible_member_or_leaves_them_not_all_known(bool named)
    {
        using var o = new Order(); var big = o.Npc("Big", 1.2f); o.Alias("Innkeeper", o.Guild, named ? big.FormKey : null);
        var j = o.Judge();
        if (!named) { Unread(j, $"SkyWright couldn't identify every eligible member of {o.TheGuild} because the quest alias Innkeeper of FoQuest gives it to an NPC the plugins do not name"); return; }
        Assert.Equal((136f, null), Of(j));
        Assert.Equal($"{big.EditorID} ({big.FormKey}), whom the quest alias Innkeeper of FoQuest can put into {o.TheGuild}", j.Head.Basis!.Body);
    }

    /// <summary>A later plugin that takes the member out decides for the order that has it, and the room of the owned chair is compared again.</summary>
    [Fact]
    public void Each_order_reads_the_members_from_its_own_winning_records()
    {
        using var o = new Order(); var big = o.Npc("Big", 1.2f, o.Guild);
        var later = o.F.Plugin("Later"); var edited = (Npc)big.DeepCopy(); edited.Factions.Clear(); later.Mod.Npcs.Add(edited);
        AccessOrderRead before = o.Read(o.M), after = o.Read(o.M, later);
        Assert.Equal((136f, null), Of(o.Judge(read: before))); Assert.Equal((131f, null), Of(o.Judge(read: after)));
        Assert.Contains(o.Hall.Cell, after.RoomsWhereBodiesDiffer(before));
    }

    /// <summary>With no playable race to take the usual adult from, a faction nobody is in leaves the head room open for that reason: it is no clearance.</summary>
    [Fact]
    public void Nobody_in_the_faction_and_no_playable_race_leaves_the_height_open()
    {
        using var o = new Order(); foreach (var r in o.M.Mod.Races) r.Flags &= ~Race.Flag.Playable;
        Assert.Equal((null, NotAssessedCode.NpcDefaultHeightMissing), Of(o.Judge()));
    }

    static void Everywhere(Order o, Action<AccessOrderRead> check) { var later = o.F.Plugin("Later"); AccessOrderRead alone = o.Read(o.M), all = o.Read(o.M, later); check(alone); check(all); }

    /// <summary>What an earlier plugin's quest gave counts only while the winning quest record gives it: a quest that drops the alias, has none, or is deleted puts nobody into the faction. The setup without the later plugin has it.</summary>
    [Theory]
    [InlineData("another alias")]
    [InlineData("no aliases")]
    [InlineData("deleted")]
    public void The_winning_quest_decides_which_aliases_give_the_faction(string how)
    {
        using var o = new Order(); var big = o.Npc("Big", 1.2f); o.Alias("Innkeeper", o.Guild, big.FormKey); var later = o.F.Plugin("Later");
        var q = (Quest)o.M.Mod.Quests.Single().DeepCopy(); if (how != "deleted") q.Aliases.Clear(); else q.IsDeleted = true; if (how == "another alias") q.Aliases.Add(new QuestAlias { ID = 2, Name = "Other" }); later.Mod.Quests.Add(q);
        AccessOrderRead before = o.Read(o.M), after = o.Read(o.M, later); Assert.Equal((136f, null), Of(o.Judge(read: before))); Assert.Equal((131f, null), Of(o.Judge(read: after)));
    }

    /// <summary>The same record decides whom an alias's package sends to a chair: both setups are read by themselves, and the earlier one out of the reading of both.</summary>
    [Theory]
    [InlineData("another alias")]
    [InlineData("no aliases")]
    [InlineData("deleted")]
    public void The_winning_quest_decides_whom_an_alias_sends_to_an_object(string how)
    {
        using var o = new Order(); var ann = o.Npc("Ann", 1); o.Alias("Innkeeper", o.Guild, ann.FormKey); o.M.Mod.Quests.Single().Aliases[0].PackageData.Add(new FormLink<IPackageGetter>(o.F.Npc("Carrier", o.Chair).Packages[0]));
        var later = o.F.Plugin("Later"); var q = (Quest)o.M.Mod.Quests.Single().DeepCopy();
        if (how != "deleted") q.Aliases.Clear(); else q.IsDeleted = true; if (how == "another alias") q.Aliases.Add(new QuestAlias { ID = 2, Name = "Other" }); later.Mod.Quests.Add(q);
        AccessOrderRead before = o.Read(o.M), after = o.Read(o.M, later);
        Assert.Contains(o.Chair.Key, before.NamedTargets()); Assert.Contains(o.Chair.Key, after.NamedTargets(new AccessOrderRead.PluginSet("without Later", new HashSet<int> { 0 })));
        Assert.DoesNotContain(o.Chair.Key, after.NamedTargets());
    }

    static Npc PlayerRecord(Order o, FormKey key, float height)
    { var n = new Npc(key, AccessFixture.Rel) { EditorID = "Player", Height = height, Race = new FormLink<IRaceGetter>(o.People), Configuration = new NpcConfiguration() }; o.M.Mod.Npcs.Add(n); return n; }

    /// <summary>The player in a faction, by the record or by a quest's alias, adds no body and no gap: the others are judged as without the player. The same numbers in another plugin are not the player.</summary>
    [Theory]
    [InlineData("a member")] [InlineData("the record in an alias")] [InlineData("the reference in an alias")] [InlineData("another plugin's record")] [InlineData("another plugin's reference")]
    public void The_player_in_a_faction_adds_no_body_and_no_gap(string how)
    {
        using var plain = new Order(); plain.Npc("Big", 1.2f, plain.Guild); var without = plain.Judge();
        using var o = new Order(); o.Npc("Big", 1.2f, o.Guild); bool other = how.StartsWith("another", StringComparison.Ordinal); var plugin = other ? o.M.Mod.ModKey : new ModKey("Skyrim", ModType.Master);
        var player = PlayerRecord(o, new FormKey(plugin, 7), 1.3f);
        if (how is "a member" or "another plugin's record") player.Factions.Add(new RankPlacement { Faction = new FormLink<IFactionGetter>(o.Guild) });
        else { o.Alias("Joins", o.Guild, how == "the record in an alias" ? player.FormKey : null); if (how != "the record in an alias") o.M.Mod.Quests.Single().Aliases[0].ForcedReference.SetTo(new FormKey(plugin, 0x14)); }
        var j = o.Judge();
        if (how == "another plugin's reference") { Unread(j, $"SkyWright couldn't identify every eligible member of {o.TheGuild} because the quest alias Joins of FoQuest gives it to an NPC the plugins do not name"); return; }
        Assert.Equal((136f, null), Of(j)); Assert.Equal(other ? 1.3f : 1.2f, j.Head.Basis!.Scale, 4); Assert.Equal(other ? 2 : 1, j.Actors.Single(a => a.Faction).Members!.Bodies.Count);
        if (!other) Assert.Equal((Of(without), without.Head.Basis!.Scale), (Of(j), j.Head.Basis.Scale));
    }

    /// <summary>The room of an object is judged again when its one owner has another body, though no plugin places that NPC.</summary>
    [Fact]
    public void An_unplaced_owner_with_another_height_is_a_change_for_the_objects_room()
    {
        using var o = new Order(); var ann = o.Npc("Ann", 1, placed: false); o.Owns(ann.FormKey, o.Chair);
        var later = o.F.Plugin("Later"); var tall = (Npc)ann.DeepCopy(); tall.Height = 1.2f; later.Mod.Npcs.Add(tall); var same = o.F.Plugin("Same"); same.Mod.Npcs.Add((Npc)ann.DeepCopy());
        AccessOrderRead before = o.Read(o.M); Assert.Contains(o.Hall.Cell, o.Read(o.M, later).RoomsWhereBodiesDiffer(before)); Assert.Empty(o.Read(o.M, same).RoomsWhereBodiesDiffer(before));
    }

    [Fact]
    public void A_faction_the_winning_record_deletes_is_not_one_known_to_be_empty()
    {
        using var o = new Order(); var later = o.F.Plugin("Later"); var f = (Faction)o.M.Mod.Factions.Single(x => x.FormKey == o.Guild).DeepCopy(); f.IsDeleted = true; later.Mod.Factions.Add(f);
        AccessOrderRead before = o.Read(o.M), after = o.Read(o.M, later); Assert.Equal((131f, null), Of(o.Judge(read: before)));
        Unread(o.Judge(read: after), $"SkyWright couldn't identify every eligible member of {o.TheGuild} because {later.FileName} deletes that faction");
    }

    /// <summary>A faction only the later plugin defines: with it, known to have nobody in it; without it, the owner is not read. One reading of both plugins says the same of the setup without the later one.</summary>
    [Fact]
    public void A_faction_only_one_setup_defines_is_known_in_that_setup_only()
    {
        using var o = new Order(); var key = new FormKey(o.M.Key, 0xABC); o.Owns(key, o.Chair); var later = o.F.Plugin("Later"); later.Mod.Factions.Add(new Faction(key, AccessFixture.Rel) { EditorID = "Late" });
        AccessOrderRead before = o.Read(o.M), after = o.Read(o.M, later); Assert.Equal((131f, null), Of(o.Judge(read: after))); Assert.Equal((null, NotAssessedCode.NpcHeightUnread), Of(o.Judge(read: before)));
        Assert.Contains(o.Hall.Cell, after.RoomsWhereBodiesDiffer(before));
        var v = after.ViewOf(o.Hall.Cell, new AccessOrderRead.PluginSet("without Later", new HashSet<int> { 0 }));
        var gap = after.SpeaksFor(v, v.Of(o.Chair.Key)!, null).Actors.Single().ForCheck().Members?.Gap; Assert.Equal($"SkyWright couldn't identify every eligible member of the faction Late ({key}) because no plugin of this setup defines that faction", gap);
    }

    /// <summary>A levelled list that leads back to itself on the way down leaves the factions its records name not all known, also beside a branch that ends; a faction no record on it names is as well known as before.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_loop_through_a_levelled_list_keeps_its_own_reason(bool besideAGoodBranch)
    {
        using var o = new Order(); var apart = o.Faction("Apart"); var other = o.NewChair(400); o.Owns(apart, other);
        var round = o.Npc("Round", 1.2f, o.Guild, placed: false); var good = o.Npc("Good", 1, o.Guild, placed: false); var list = besideAGoodBranch ? o.List("Picks", good, round) : o.List("Picks", round);
        o.From(round, list); o.Put(round);
        Everywhere(o, read =>
        {
            Unread(o.Judge(read: read), $"SkyWright couldn't identify every eligible member of {o.TheGuild} because the NPC {round.EditorID} ({round.FormKey}) takes its factions from the levelled list Picks ({list}), which leads back to itself");
            Assert.Equal((131f, null), Of(o.Judge(other, read)));
        });
    }

    /// <summary>One list reached by two ways is no loop.</summary>
    [Fact]
    public void A_list_two_others_name_is_no_loop()
    {
        using var o = new Order(); var a = o.Npc("A", 1, o.Guild, placed: false); var shared = o.List("Shared", a);
        FormKey By(string name) { var n = o.Npc(name, 1, placed: false); o.From(n, shared); return n.FormKey; }
        By("Left"); By("Right"); var both = o.List("Both", [.. o.M.Mod.Npcs.Where(n => n.Template.FormKeyNullable == shared)]); o.From(o.Npc("Big", 1.2f), both);
        Everywhere(o, read => Assert.Equal((136f, null), Of(o.Judge(read: read))));
    }
}

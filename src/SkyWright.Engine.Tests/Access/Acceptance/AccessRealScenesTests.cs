using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.Engine.Tests.Access.Contracts;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Stage S3 part a: the real scene source (HarnessShared.AccessRealScenes) reads a fixture's plugins from disk the way
// npcaccessprobe --check reads a load order: the arms from an arm-orders record, (i) and (ii) synthesised by AccessArmSynthesis,
// each arm opened whole and walked by AccessOrderRead, with load-door arrivals indexed once. The NPC check must give the same
// result through it as through the fixtures' own source (FixtureSceneSource), which builds each arm from the fixture's plugin
// lists directly.

public partial class AccessRealScenesTests
{
    // the answers as saved, without the search counters: how many reaches serve the uses depends on the order the source lists
    // them in, not on what either source reads
    static string Answers(AccessCheckResult r) => WithoutTimes(AccessJson.Write(r with { SearchWork = AccessSearchWork.None }));

    /// <summary>The saved answers, refused when they still hold a run time: two runs never take the same seconds.</summary>
    static string WithoutTimes(string saved)
    {
        Assert.DoesNotMatch("\"\\w*[sS]econds\": (?!0[,\\s])", saved);
        return saved;
    }

    /// <summary>Opens an arm's plugins from the fixture's folder on disk; each model is read by the fixture's mesh reader for
    /// the arm's plugins.</summary>
    sealed class FixtureOpener(Scene s, bool shapesThrow = false) : IAccessArmOpener
    {
        public readonly List<string> Opened = new();
        /// <summary>This opener cannot read a setup's plugins again with a change left out.</summary>
        public bool NoSecondReading;
        public AccessOpenedArm Open(string label, IReadOnlyList<string> plugins, IReadOnlyList<string> mods, string? candidatePath)
        {
            Opened.Add(label);
            var byName = s.Order.Paths.ToDictionary(p => p.Key.FileName.String, p => p.Value, StringComparer.OrdinalIgnoreCase);
            var paths = plugins.Select(p => byName[p]).ToList();
            var opened = paths.Select(p => (ISkyrimModGetter)SkyrimMod.CreateFromBinaryOverlay(p, AccessFixture.Rel)).ToList();
            var read = AccessOrderRead.Walk(opened, plugins.ToList());
            var reader = s.ReaderFor(plugins.Concat(mods).ToHashSet(StringComparer.OrdinalIgnoreCase));
            AccessShapeRead Shape(string path) => shapesThrow ? throw new IOException("the archive holding the model is damaged")
                : reader(path) is { } f
                ? new AccessShapeRead(path, f.Provider, AccessSceneBuilder.FactsSha256(f), f, null)
                : new AccessShapeRead(path, null, null, null, "no file of this path is in the load order");
            return new AccessOpenedArm(read, opened, paths, Shape, p => p, new Closer(opened))
            {
                Undone = NoSecondReading ? null : skip => read.Undone(skip, p => AccessOrderRead.Extract(opened[p], plugins[p], null)),
            };
        }
    }

    sealed class Closer(IEnumerable<ISkyrimModGetter> mods) : IDisposable
    {
        public void Dispose() { foreach (var m in mods) (m as IDisposable)?.Dispose(); }
    }

    /// <summary>What the check is given of these plugins, read as the check reads a load order.</summary>
    internal static AccessCheckInput RealInput(Scene s, IReadOnlyList<FixturePlugin> order) => Inputs(s, order).Real;

    static (AccessCheckInput Fixture, AccessCheckInput Real, AccessRealScenes Source, FixtureOpener Opener) Inputs(Scene s, IReadOnlyList<FixturePlugin> order,
                                                                                                                  IReadOnlySet<string>? judge = null, bool shapesThrow = false)
    {
        var fixture = s.Input(Cal.Test, order);
        var selected = s.Selected(order);
        var orders = new AccessArmOrders(AccessArmOrders.CurrentSchema, AccessArmOrders.InPlace, new AccessArmRef(AccessArms.WithoutSelection, "previous.json"),
                                         new AccessArmRef(AccessArms.Combined, "candidate.json"),
                                         selected.Select(p => new AccessArmSelectionMod(p.FileName, [p.FileName], []))
                                                 .Concat(s.LooseMods.Select(m => new AccessArmSelectionMod(m, [], [m]))).ToList());
        var opener = new FixtureOpener(s, shapesThrow);
        var (table, _) = PrimitiveSolidity.ReadFile(Path.Combine(AccessTestCalibrationGuardTests.BuildData(), "primitive-solidity.json"));
        var source = new AccessRealScenes(orders, order.Where(p => !selected.Contains(p)).Select(p => p.FileName).ToList(), [],
                                          order.Select(p => p.FileName).ToList(), s.LooseMods, opener, table, judge);
        s.Opened.Add(source);
        return (fixture, fixture with { Scenes = source, Arms = source.Selection }, source, opener);
    }

    [Fact]
    public void A_stranded_hall_gives_the_same_npc_result_through_the_real_source()
    {
        var (s, _, _, strip) = StrandedHall.Build();
        using var _s = s;
        var (fixture, real, _, _) = Inputs(s, [s.F.Master, strip]);
        var want = Answers(NpcAccessCheck.Run(fixture));
        Assert.Equal(want, Answers(NpcAccessCheck.Run(real)));
        Assert.Contains("\"Lost\"", want);
    }

    /// <summary>The run's own rule for a use whose object a selected mod took away or brought decides the uses of the combined
    /// setup, and of no other.</summary>
    [Fact]
    public void The_runs_rule_for_a_changed_presence_decides_the_combined_setups_uses_alone()
    {
        var (s, hall, chairs, strip) = StrandedHall.Build();
        using var _s = s;
        var (_, _, source, _) = Inputs(s, [s.F.Master, strip]);
        string gone = chairs[0].Key.ToString(), cell = hall.Cell.ToString();
        source.StateChange = _ => v => v.Ref.FormKey.ToString() == gone ? "Strip" : null;
        HashSet<string> Listed(string arm) => source.Build(arm, []).View!.Uses(cell).Select(u => u.Use.Target).ToHashSet();
        var combined = Listed(AccessArms.Combined);
        Assert.DoesNotContain(gone, combined);
        Assert.Contains(chairs[1].Key.ToString(), combined);
        Assert.Contains(gone, Listed(AccessArms.WithoutSelection));
    }

    [Fact]
    public void A_moved_chair_and_a_named_sitter_give_the_same_npc_result_through_the_real_source()
    {
        // Strip also moves chair01, so its previous state is (i) Strip; an NPC placed in the hall is named to sit in chair02
        var (s, hall, chairs, strip) = StrandedHall.Build();
        using var _s = s;
        strip.Move(chairs[0], new Vector3(1100, 890, 0));
        var (npc, _) = s.F.Npc("Sitter", chairs[1]);
        s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0));
        var (fixture, real, source, opener) = Inputs(s, [s.F.Master, strip]);
        var want = Answers(NpcAccessCheck.Run(fixture));
        Assert.Equal(want, Answers(NpcAccessCheck.Run(real)));
        Assert.Contains(source.Log, l => l.Arm.StartsWith("i:", StringComparison.Ordinal) && l.How.StartsWith("opened", StringComparison.Ordinal));
        Assert.Equal(opener.Opened.Distinct().Count(), opener.Opened.Count);
    }

    /// <summary>An actor whose record names no race is one whose kind was not read, in the hand-filled source as in the real one: it is counted
    /// as not read and never as an NPC, and no height or race is made up for it.</summary>
    [Fact]
    public void A_sitter_without_a_race_is_one_not_read_and_no_npc_in_both_sources()
    {
        var (s, hall, chairs, strip) = StrandedHall.Build();
        using var _s = s;
        var (npc, _) = s.F.Npc("Sitter", chairs[1]);
        s.F.Master.Mod.Npcs.Single(n => n.FormKey == npc).Race.Clear();
        var sitter = s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0));
        var (fixture, real, source, _) = Inputs(s, [s.F.Master, strip]);
        string cell = hall.Cell.ToString();
        var answers = new List<string>();
        foreach (var input in new[] { fixture, real })
        {
            var view = input.Scenes!.Build(AccessArms.Combined, []).View!;
            var listed = view.Uses(cell).Where(u => u.Use.Kind == AccessCheckKind.NpcAccess).ToList();
            Assert.Contains(listed, u => u.Use.ActorOrClass == sitter.Key.ToString());
            foreach (var u in listed)
            {
                var a = Assert.Single(u.Actors!);
                Assert.False(a.KnownNpc); Assert.Null(a.Race); Assert.Null(a.RaceHeight); Assert.Null(a.OwnHeight); Assert.NotNull(a.NotReadWhy);
            }
            var result = NpcAccessCheck.Run(input);
            Assert.All(result.Uses, u => Assert.Equal((0, 1), (u.SpeaksFor, u.SpeaksForNotRead)));
            answers.Add(Answers(result));
        }
        Assert.Equal(answers[0], answers[1]);
    }

    /// <summary>A chair in the stranded hall is named for one actor, and a person in the same hall for the next chair. What the actor is, by its own
    /// records, decides what is said of it in both sources: a creature and a mannequin are not judged, a dead body starts nowhere, a kind
    /// that was not read says which record is missing, and the person is judged whatever stands beside.</summary>
    [Theory]
    [InlineData("creature", "NpcNotAPerson", "a creature, for ", 0, 0, 1, 0, 0)]
    [InlineData("mannequin", "NpcNotAPerson", "a mannequin, for ", 0, 0, 0, 1, 0)]
    [InlineData("dead", "NpcStartsDead", "is placed dead in", 0, 0, 0, 0, 1)]
    [InlineData("no race", null, "names no race", 0, 1, 0, 0, 0)]
    [InlineData("race not read", null, "No plugin of this load order defines the race", 0, 1, 0, 0, 0)]
    [InlineData("person", null, null, 1, 0, 0, 0, 0)]
    public void A_use_named_for_an_actor_says_what_that_actor_is_in_both_sources(string who, string? code, string? says, int npcs, int unread, int creatures, int mannequins, int dead)
    {
        var (s, hall, chairs, strip) = StrandedHall.Build();
        using var _s = s;
        var m = s.F.Master;
        // the same actor is sent to a place that is no seat too: a use of that kind is only a walk to it
        var spot = m.Place(hall, s.F.StaticOf("Spot", new FixtureMesh([new FixtureBox(new(-8, -8, 0), new(8, 8, 16), AccessFixture.Static)], [])), new Vector3(300, 400, 0));
        var (one, _) = s.F.Npc("One", chairs[1], spot); var (two, _) = s.F.Npc("Two", chairs[2]);
        var record = m.Mod.Npcs.Single(n => n.FormKey == one);
        if (who is "creature" or "mannequin")
        {
            var race = new Race(m.NewKey(), AccessFixture.Rel) { EditorID = who == "creature" ? "BearRace" : "ManakinRace", Height = new Mutagen.Bethesda.Plugins.Records.GenderedItem<float>(1, 1) };
            m.Mod.Races.Add(race); record.Race.SetTo(race.FormKey);
        }
        if (who == "no race") record.Race.Clear();
        if (who == "race not read") record.Race.SetTo(new FormKey(m.Key, 0xABC));
        var actor = m.Actor(hall, one, new Vector3(200, 256, 0), startsDead: who == "dead"); var person = m.Actor(hall, two, new Vector3(200, 400, 0));
        
        var (fixture, real, source, _) = Inputs(s, [m, strip]);
        var rows = new List<string>();
        foreach (var input in new[] { fixture, real })
        {
            var result = NpcAccessCheck.Run(input);
            var u = result.Uses.Single(x => x.Use.ActorOrClass == actor.Key.ToString() && x.Use.Target == chairs[1].Key.ToString());
            var walk = result.Uses.Single(x => x.Use.ActorOrClass == actor.Key.ToString() && x.Use.Target == spot.Key.ToString());
            Assert.Equal((AccessActions.Reach, npcs, unread, creatures, mannequins, dead), (walk.Use.Action, walk.SpeaksFor, walk.SpeaksForNotRead, walk.CreaturesNotJudged, walk.MannequinsNotJudged, walk.DeadNotJudged));
            if (code is not null) Assert.Equal((AccessOutcomeKind.NotAssessed, code, 0), (walk.Outcome.Kind, walk.Outcome.Reason?.Code.ToString(), walk.Repairs.Count));
            string all = AccessJson.Write(u);
            Assert.True((npcs, unread, creatures, mannequins, dead) == (u.SpeaksFor, u.SpeaksForNotRead, u.CreaturesNotJudged, u.MannequinsNotJudged, u.DeadNotJudged), all);
            // none of these is shown to be a person, so nothing is said of a walk it lost and nothing is offered to mend
            if (who != "person") Assert.All(new[] { u, walk }, x => Assert.True(x.Outcome.Kind == AccessOutcomeKind.NotAssessed && x.Repairs.Count == 0 && x.Search is null, all));
            if (code is not null)
            {
                Assert.True((AccessOutcomeKind.NotAssessed, code) == (u.Outcome.Kind, u.Outcome.Reason?.Code.ToString()), all);
                Assert.Contains(says!, u.Outcome.Reason!.Sentence);
                Assert.True(u.Repairs.Count == 0 && u.Search is null && u.Outcome.AlsoWithheldBy.Count == 0, all);
            }
            else if (says is not null)
                Assert.Contains(says, Assert.Single(input.Scenes!.Build(AccessArms.Combined, []).View!.Uses(hall.Cell.ToString()).Single(x => x.Use == u.Use).Actors!).NotReadWhy);
            else Assert.Equal(AccessOutcomeKind.Lost, u.Outcome.Kind);
            var beside = result.Uses.Single(x => x.Use.ActorOrClass == person.Key.ToString());
            Assert.Equal((AccessOutcomeKind.Lost, 1, 0), (beside.Outcome.Kind, beside.SpeaksFor, beside.CreaturesNotJudged));
            rows.Add(Answers(result));
        }
        Assert.Equal(rows[0], rows[1]);
    }

    /// <summary>What a named actor is may differ between the setups of one comparison: the same placed actor with the same package is a person only
    /// with the mod, or only before it, and the mod also cuts the hall in two. A creature's or a dead body's way in one setup is never
    /// set against a person's in the other.</summary>
    [Theory]
    [InlineData("creature", "person", "NotAssessed NpcNoPersonBefore")]
    [InlineData("dead", "person", "NotAssessed NpcNoPersonBefore")]
    [InlineData("person", "creature", "NotAssessed NpcNotAPerson")]
    [InlineData("person", "dead", "NotAssessed NpcStartsDead")]
    [InlineData("person", "person", "Lost ")]
    public void An_actor_that_is_a_person_in_one_setup_alone_has_no_walk_in_the_other(string before, string after, string expected)
    {
        var (s, hall, chairs, strip) = StrandedHall.Build();
        using var _s = s;
        var m = s.F.Master;
        var (npc, _) = s.F.Npc("One", chairs[1]);
        var record = m.Mod.Npcs.Single(n => n.FormKey == npc);
        var bear = new Race(m.NewKey(), AccessFixture.Rel) { EditorID = "BearRace", Height = new Mutagen.Bethesda.Plugins.Records.GenderedItem<float>(1, 1) };
        m.Mod.Races.Add(bear);
        var actor = m.Actor(hall, npc, new Vector3(200, 256, 0), startsDead: before == "dead");
        var changed = record.DeepCopy();
        if (before == "creature") record.Race.SetTo(bear.FormKey);
        if (after == "creature") changed.Race.SetTo(bear.FormKey);
        if ((before == "creature") != (after == "creature")) strip.Mod.Npcs.Add(changed);
        if ((before == "dead") != (after == "dead")) strip.Rescale(actor, 1, startsDead: after == "dead");
        var (fixture, real, _, _) = Inputs(s, [m, strip]);
        var rows = new List<string>();
        foreach (var input in new[] { fixture, real })
        {
            var result = NpcAccessCheck.Run(input);
            var u = result.Uses.Single(x => x.Use.ActorOrClass == actor.Key.ToString());
            string all = AccessJson.Write(u);
            Assert.True(expected == $"{u.Outcome.Kind} {u.Outcome.Reason?.Code}", all);
            Assert.True(u.Repairs.Count > 0 == (expected == "Lost "), all);
            if (before != "person")
            {
                Assert.Contains(before == "dead" ? "has it as dead when the room loads" : "has it as a creature", u.Outcome.Reason!.Sentence);
                Assert.Contains("was not measured", u.Outcome.Reason.Sentence);
                Assert.DoesNotContain(u.Comparisons, x => x.Verdict == AccessComparisonVerdict.Loss);
            }
            rows.Add(Answers(result));
        }
        Assert.Equal(rows[0], rows[1]);
    }

    /// <summary>A person whose presence rests on an enable chain that could not be read to its end is still a person: what is not known is whether
    /// they are there, in the setup it was asked of, and that is what is said, whether or not that setup names them for the target. The mod also
    /// cuts the hall in two, and that is no proven loss for someone who may not have been there.</summary>
    [Theory]
    [InlineData(true, true, "before these mods")]
    [InlineData(true, false, "before these mods")]
    [InlineData(false, true, "now")]
    [InlineData(null, true, "")]
    public void A_person_whose_presence_is_not_read_is_not_called_one_whose_kind_is_not_read(bool? before, bool namedBefore, string when)
    {
        var (s, hall, chairs, strip) = StrandedHall.Build();
        using var _s = s;
        var m = s.F.Master;
        var (npc, _) = s.F.Npc("One", chairs[1]);
        var actor = m.Actor(hall, npc, new Vector3(200, 256, 0));
        strip.Rescale(actor, 1);
        if (!namedBefore)
        {
            var record = m.Mod.Npcs.Single(n => n.FormKey == npc);
            strip.Mod.Npcs.Add(record.DeepCopy()); record.Packages.Clear();
        }
        if (before is { } first)
        {
            var to = new EnableParent(); to.Reference.SetTo(new FormKey(m.Key, 0xDEAD));
            Placed(first ? m : strip).EnableParent = to;
        }
        var (fixture, real, _, _) = Inputs(s, [m, strip]);
        PlacedNpc Placed(FixturePlugin p) => p.Cell(hall).Temporary.Concat(p.Cell(hall).Persistent).OfType<PlacedNpc>().Single(r => r.FormKey == actor.Key);
        string room = hall.Cell.ToString();
        Assert.Equal(namedBefore, real.Scenes!.Build(AccessArms.WithoutSelection, []).View!.Uses(room).Any(u => u.Use.ActorOrClass == actor.Key.ToString()));
        var rows = new List<string>();
        foreach (var input in new[] { fixture, real })
        {
            var result = NpcAccessCheck.Run(input);
            var u = result.Uses.Single(x => x.Use.ActorOrClass == actor.Key.ToString());
            string all = AccessJson.Write(u);
            Assert.True((before is null ? "Lost " : "NotAssessed ObjectPresenceUnread") == $"{u.Outcome.Kind} {u.Outcome.Reason?.Code}", all);
            // the test scene and the reader name a person each in its own way
            rows.Add(all.Replace($"{actor.Key} ({actor.Key})", actor.Key.ToString()));
            if (before is null) continue;
            // one reason: who, the room they start in, the exact switch, in which setup, and why it matters to this use
            Assert.Empty(u.Outcome.AlsoWithheldBy);
            var parts = u.Outcome.Reason!.Parts;
            Assert.Contains(actor.Key.ToString(), parts["object"]); Assert.Contains(hall.EditorId!, parts["place"]); Assert.StartsWith("00DEAD:", parts["switch"]);
            Assert.Equal(when == "now" ? "in this load order" : "in the setup this load order is compared with", parts["setup"]);
            Assert.Contains("is there when that room loads is not known", u.Outcome.Reason.Sentence);
            Assert.DoesNotContain("kind", u.Outcome.Reason.Sentence);
            Assert.Empty(u.Repairs);
        }
        Assert.Equal(rows[0], rows[1]);
    }

    /// <summary>The room's own row counts an NPC whose enable chain cannot be read to its end as not read and never as an NPC the use speaks for,
    /// in the hand-filled source as in the real one; the same NPC with a chain that is read is counted as one. </summary>
    [Theory]
    [InlineData(true, "1 not read 0")]
    [InlineData(false, "0 not read 1")]
    public void The_rooms_own_row_counts_an_npc_whose_presence_is_not_read_as_not_read(bool read, string counts)
    {
        var (s, hall, chairs, strip) = StrandedHall.Build();
        using var _s = s;
        var m = s.F.Master;
        var human = new Keyword(m.NewKey(), AccessFixture.Rel) { EditorID = "ActorTypeNPC" }; m.Mod.Keywords.Add(human);
        var race = new Race(m.NewKey(), AccessFixture.Rel) { EditorID = "SomeRace", Height = new Mutagen.Bethesda.Plugins.Records.GenderedItem<float>(1, 1), Keywords = [new FormLink<IKeywordGetter>(human.FormKey)] };
        m.Mod.Races.Add(race);
        var (npc, _) = s.F.Npc("Sitter", chairs[1]);
        m.Mod.Npcs.Single(n => n.FormKey == npc).Race.SetTo(race.FormKey);
        var actor = m.Actor(hall, npc, new Vector3(200, 256, 0));
        if (!read)
        {
            var to = new EnableParent(); to.Reference.SetTo(new FormKey(m.Key, 0xDEAD));
            m.Cell(hall).Temporary.Concat(m.Cell(hall).Persistent).OfType<PlacedNpc>().Single(r => r.FormKey == actor.Key).EnableParent = to;
        }
        var (fixture, real, _, _) = Inputs(s, [m, strip]);
        string Row(AccessCheckInput input)
        {
            var rows = NpcAccessCheck.Run(input).Uses.Where(u => u.Use.ActorOrClass == AccessActors.NpcsInRoom && u.Cell == hall.Cell.ToString()).ToList();
            Assert.NotEmpty(rows);
            return string.Join(" / ", rows.Select(u => $"{u.SpeaksFor} not read {u.SpeaksForNotRead}").Distinct());
        }
        Assert.Equal("real " + counts, "real " + Row(real));
        Assert.Equal("fixture " + counts, "fixture " + Row(fixture));
    }

    /// <summary>A use listed in the combined setup is measured in the earlier one too: there it speaks for the NPCs as the earlier
    /// setup has them (their race's height, their own height, their scale), whether the room's NPCs use it or it is named for one.</summary>
    [Fact]
    public void Each_setup_gives_a_use_its_own_npcs_bodies()
    {
        var (s, hall, chairs, strip) = StrandedHall.Build();
        using var _s = s;
        var m = s.F.Master.Mod;
        var human = new Keyword(s.F.Master.NewKey(), AccessFixture.Rel) { EditorID = "ActorTypeNPC" };
        Race Of(string name, float height)
        {
            var race = new Race(s.F.Master.NewKey(), AccessFixture.Rel) { EditorID = name, Height = new Mutagen.Bethesda.Plugins.Records.GenderedItem<float>(height, height), Keywords = [new FormLink<IKeywordGetter>(human.FormKey)] };
            m.Races.Add(race); return race;
        }
        m.Keywords.Add(human);
        Race small = Of("SmallRace", 0.95f), tall = Of("TallRace", 1.08f);
        var (npc, _) = s.F.Npc("Sitter", chairs[1]);
        m.Npcs.Single(n => n.FormKey == npc).Race.SetTo(small.FormKey); m.Npcs.Single(n => n.FormKey == npc).Height = 1;
        var sitter = s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0));
        var grow = s.F.Plugin("Grow");
        var edited = (Npc)m.Npcs.Single(n => n.FormKey == npc).DeepCopy(); edited.Height = 1.1f; edited.Race.SetTo(tall.FormKey); grow.Mod.Npcs.Add(edited);
        grow.Rescale(sitter, 1.2f);
        var (_, _, source, _) = Inputs(s, [s.F.Master, grow, strip]);
        var comb = source.Build(AccessArms.Combined, []).View!; var prev = source.Build(AccessArms.WithoutSelection, []).View!;
        var uses = comb.Uses(hall.Cell.ToString()).Where(u => u.Use.Kind == AccessCheckKind.NpcAccess).ToList();
        static string Say(IEnumerable<AccessUseActor>? l) => l is null ? "not known" : string.Join("; ", l.Select(a => FormattableString.Invariant($"{a.Actor} race {a.RaceHeight} own {a.OwnHeight} scale {a.PlacedScale}")));
        // the use's own list is the combined setup's, and the combined view says the same of every use
        Assert.Contains(uses, u => u.Use.ActorOrClass == AccessActors.NpcsInRoom); Assert.Contains(uses, u => u.Use.ActorOrClass == sitter.Key.ToString());
        foreach (var u in uses)
        {
            Assert.Equal(u.Actors, comb.ActorsOf(u));
            Assert.Equal($"{sitter.Key} race 1.08 own 1.1 scale 1.2", Say(u.Actors));
            Assert.Equal($"{sitter.Key} race 0.95 own 1 scale 1", Say(prev.ActorsOf(u)));
        }
        // a target the earlier setup does not have has no NPCs there
        Assert.Null(prev.ActorsOf(uses[0] with { Use = uses[0].Use with { Target = "000ABC:NotInstalled.esm" } }));
    }

    /// <summary>A reference no editor ID is known for is named by its key once, not as "key (key)".</summary>
    [Fact]
    public void A_reference_without_an_editor_ID_is_named_by_its_key_once()
    {
        var (s, _, chairs, strip) = StrandedHall.Build();
        using var _s = s;
        var view = Inputs(s, [s.F.Master, strip]).Source.Build(AccessArms.Combined, []).View!;
        Assert.Equal("000ABC:NotInstalled.esm", view.Name(FormKey.Factory("000ABC:NotInstalled.esm")));
        var named = view.Name(chairs[0].Key);
        Assert.EndsWith($" ({chairs[0].Key})", named, StringComparison.Ordinal);
        Assert.NotEqual($"{chairs[0].Key} ({chairs[0].Key})", named);
    }

    [Fact]
    public void Judging_one_room_lists_only_its_uses_and_still_reads_the_others()
    {
        var (s, hall, _, strip) = StrandedHall.Build();
        using var _s = s;
        var (_, real, source, _) = Inputs(s, [s.F.Master, strip], new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "NoSuchRoom" });
        var r = NpcAccessCheck.Run(real);
        Assert.Empty(r.Uses);
        var view = source.Build(AccessArms.Combined, []).View!;
        Assert.NotNull(view.Scene(hall.Cell.ToString()));
        Assert.Empty(view.Uses(hall.Cell.ToString()));
    }

    [Fact]
    public void A_room_whose_geometry_cannot_be_built_stays_a_cell_with_no_scene_and_says_why()
    {
        // plan 13.32 (2): records read, geometry not: the room stays in the arm's cells with a null scene
        var (s, hall, _, strip) = StrandedHall.Build();
        using var _s = s;
        var (_, _, source, _) = Inputs(s, [s.F.Master, strip], shapesThrow: true);
        var view = (AccessReadArmView)source.Build(AccessArms.Combined, []).View!;
        string cell = hall.Cell.ToString();
        Assert.Contains(cell, view.Cells);
        Assert.Null(view.Scene(cell));
        Assert.Contains("the archive holding the model is damaged", view.SceneFailures[cell]);
    }

    /// <summary>A plugin's override of an exterior reference of the fixture's one exterior cell (the fixture's own helpers
    /// override references in rooms only): the same base, place and teleport as the master's, with the flags given.</summary>
    static PlacedObject OverrideOutside(Scene s, FixturePlugin plugin, FixtureRef r, Vector3 arrival, FormKey into = default, bool disabled = false, FixtureRef? parent = null)
    {
        var o = new PlacedObject(r.Key, AccessFixture.Rel) { Placement = new Placement { Position = new(r.Position.X, r.Position.Y, r.Position.Z), Rotation = new(0, 0, r.Yaw) } };
        o.Base.SetTo(r.Base);
        if (r.Base == s.F.DoorBase)
        {
            var td = new TeleportDestination { Position = new(arrival.X, arrival.Y, arrival.Z), Rotation = new(0, 0, 0) };
            td.Door.SetTo(into);
            o.TeleportDestination = td;
        }
        if (disabled) o.SkyrimMajorRecordFlags |= SkyrimMajorRecord.SkyrimMajorRecordFlag.InitiallyDisabled;
        if (parent is not null) { o.EnableParent = new EnableParent(); o.EnableParent.Reference.SetTo(parent.Key); }
        var ws = plugin.Mod.Worldspaces.Records.FirstOrDefault(w => w.FormKey == s.F.WorldKey);
        if (ws is null)
        {
            ws = new Worldspace(s.F.WorldKey, AccessFixture.Rel) { EditorID = "AxWorld" };
            var cell = new Mutagen.Bethesda.Skyrim.Cell(s.F.ExteriorCellKey, AccessFixture.Rel) { EditorID = "AxOutside", Grid = new CellGrid { Point = new(0, 0) } };
            var sub = new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock };
            var blk = new WorldspaceBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock };
            sub.Items.Add(cell); blk.Items.Add(sub); ws.SubCells.Add(blk); plugin.Mod.Worldspaces.Add(ws);
        }
        ws.SubCells[0].Items[0].Items[0].Persistent.Add(o);
        return o;
    }

    /// <summary>A hall with one load door to the outside: the master's outside door brings an actor into the hall at
    /// (256, 256, 0); a marker outside serves as an enable parent.</summary>
    static (Scene S, FixtureRoom Hall, FixtureRef Outside, FixtureRef Parent, Vector3 Arrival, FormKey Inside) HallWithOutsideDoor()
    {
        var s = new Scene("Ar1");
        var hall = s.F.Room("Hall");
        var arrival = new Vector3(256, 256, 0);
        var (inside, outside) = s.F.Master.LoadDoorOutside(hall, new Vector3(256, 0, 0), 0, arrival, new Vector3(4096, 4096, 0), 0, new Vector3(4096, 3968, 0));
        var parent = s.F.Master.SolidOutside(new Vector3(3500, 3500, 0), new Vector3(16, 16, 16));
        return (s, hall, outside, parent, arrival, inside.Key);
    }

    static IReadOnlyList<AccessArrival> ArrivalsInto(AccessRealScenes source, string arm, FixtureRoom hall, FixtureRef outside, FormKey inside)
    {
        var view = (AccessReadArmView)source.Build(arm, []).View!;
        // the outside door's winning record still teleports into the hall in every arm, so an empty list is its presence alone
        Assert.Equal(inside, view.Read.RefOf(outside.Key)?.R.Teleport?.Door);
        return view.Arrivals(hall.Cell.ToString()).Where(a => a.FromCell is null).ToList();
    }

    [Fact]
    public void An_outdoor_door_disabled_through_its_enable_parent_reads_the_same_as_one_disabled_directly()
    {
        // review of a14cd001: an exterior arrival's presence is its enable chain in the arm's own winning order, not the
        // record's own flag; each arm (the previous one and the candidate) decides it for itself
        var (s, hall, outside, parent, arrival, inside) = HallWithOutsideDoor();
        using var _s = s;
        var direct = s.F.Plugin("Direct");
        OverrideOutside(s, direct, outside, arrival, inside, disabled: true);
        var viaParent = s.F.Plugin("ViaParent");
        OverrideOutside(s, viaParent, parent, default, disabled: true);
        OverrideOutside(s, viaParent, outside, arrival, inside, parent: parent);
        var parentOn = s.F.Plugin("ParentOn");
        OverrideOutside(s, parentOn, outside, arrival, inside, parent: parent);

        var (_, _, srcDirect, _) = Inputs(s, [s.F.Master, direct]);
        var (_, _, srcParent, _) = Inputs(s, [s.F.Master, viaParent]);
        var (_, _, srcOn, _) = Inputs(s, [s.F.Master, parentOn]);

        // the previous arm (the master alone) has the door in every case
        foreach (var src in new[] { srcDirect, srcParent, srcOn })
            Assert.Equal(arrival, Assert.Single(ArrivalsInto(src, AccessArms.WithoutSelection, hall, outside, inside)).Point);
        Assert.Empty(ArrivalsInto(srcDirect, AccessArms.Combined, hall, outside, inside));
        Assert.Empty(ArrivalsInto(srcParent, AccessArms.Combined, hall, outside, inside));
        // an enable parent that is itself there keeps the door: the chain decides, not the presence of a parent
        Assert.Equal(arrival, Assert.Single(ArrivalsInto(srcOn, AccessArms.Combined, hall, outside, inside)).Point);
    }

    /// <summary>The door's enable chain ends in a parent no plugin of the order places: the door may be there, so its arrival is
    /// listed and marked, whichever way the parent's state would decide it, from outdoors and from another room alike.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_door_whose_enable_chain_ends_in_an_unread_record_is_a_possible_arrival(bool indoors, bool opposite)
    {
        var (s, hall, outside, parent, arrival, inside) = HallWithOutsideDoor();
        using var _s = s;
        var den = s.F.Room("Den");
        var (there, here) = s.F.Master.LoadDoors(den, new(64, 0, 0), 0, new(64, 64, 0), hall, new(128, 0, 0), 0, new(128, 64, 0));
        var gate = s.F.Plugin("Gate");
        // a parent no plugin of the order places
        var nowhere = new FixtureRef(new FormKey(s.F.Master.Mod.ModKey, 0x000ABC), parent.Base, null, default, 0);
        if (indoors) gate.Disable(there, nowhere, opposite, (here, new(128, 64, 0), 0));
        else
        {
            var o = OverrideOutside(s, gate, outside, arrival, inside, parent: nowhere);
            if (opposite) o.EnableParent!.Flags = EnableParent.Flag.SetEnableStateToOppositeOfParent;
        }
        var (_, _, source, _) = Inputs(s, [s.F.Master, gate]);
        string Said(string arm) => string.Join("; ", source.Build(arm, []).View!.Arrivals(hall.Cell.ToString())
            .Select(a => $"{(a.FromCell is null ? "outdoors" : "Den")} {(a.PresenceUnresolved ? "may be there" : "there")}").Order(StringComparer.Ordinal));
        Assert.Equal("Den there; outdoors there", Said(AccessArms.WithoutSelection));
        Assert.Equal(indoors ? "Den may be there; outdoors there" : "Den there; outdoors may be there", Said(AccessArms.Combined));
        // the door graph that decides which rooms are in question keeps the door too
        var read = ((AccessReadArmView)source.Build(AccessArms.Combined, []).View!).Read;
        var edges = AccessDoorGraph.Of(read, read.Cells.Select(c => read.ViewOf(c, read.Combined)));
        Assert.Contains(edges, e => e.Door == (indoors ? there : outside).Key.ToString() && e.To == hall.Cell.ToString());
        Assert.Contains(AccessRoomsReading.Digest((AccessReadArmView)source.Build(AccessArms.Combined, []).View!, hall.Cell.ToString()), l => l.EndsWith("whether the door is there not read", StringComparison.Ordinal));
    }

    [Fact]
    public void The_winning_plugin_of_the_arm_decides_an_outdoor_arrival()
    {
        // a later plugin puts the door back without a parent and moves where it brings an actor in: the arm's winner decides both
        var (s, hall, outside, parent, arrival, inside) = HallWithOutsideDoor();
        using var _s = s;
        var viaParent = s.F.Plugin("ViaParent");
        OverrideOutside(s, viaParent, parent, default, disabled: true);
        OverrideOutside(s, viaParent, outside, arrival, inside, parent: parent);
        var back = s.F.Plugin("Back");
        var moved = new Vector3(320, 192, 0);
        OverrideOutside(s, back, outside, moved, inside);

        var (_, _, src, _) = Inputs(s, [s.F.Master, viaParent, back]);
        Assert.Equal(moved, Assert.Single(ArrivalsInto(src, AccessArms.Combined, hall, outside, inside)).Point);
        Assert.Equal(arrival, Assert.Single(ArrivalsInto(src, AccessArms.WithoutSelection, hall, outside, inside)).Point);
        // (i) of ViaParent alone: the master and ViaParent, so the door is out
        var (_, _, src2, _) = Inputs(s, [s.F.Master, viaParent]);
        Assert.Empty(ArrivalsInto(src2, AccessArms.Combined, hall, outside, inside));
    }

    [Fact]
    public void An_arm_view_reads_its_walk_whole_and_refuses_a_narrower_set()
    {
        // exterior references are kept by their last sighting in the walk, so a view over part of a walk would take the
        // whole walk's outdoor doors; each arm is opened as its own order instead
        var (s, hall, outside, parent, arrival, inside) = HallWithOutsideDoor();
        using var _s = s;
        var direct = s.F.Plugin("Direct");
        OverrideOutside(s, direct, outside, arrival, inside, disabled: true);
        var (_, _, src, _) = Inputs(s, [s.F.Master, direct]);
        var read = ((AccessReadArmView)src.Build(AccessArms.Combined, []).View!).Read;
        var narrower = new AccessOrderRead.PluginSet("master alone", new HashSet<int> { 0 });
        var ex = Assert.Throws<ArgumentException>(() => new AccessReadArmView(read, narrower, _ => new AccessShapeRead("", null, null, null, "none"),
                                                                              CollisionLayerTable.Of([]), null, null));
        Assert.Contains("open the arm as its own load order", ex.Message);
    }

    [Fact]
    public void An_undo_set_and_an_unknown_setup_are_answered_as_not_built_with_the_reason()
    {
        var (s, _, _, strip) = StrandedHall.Build();
        using var _s = s;
        var (_, _, source, _) = Inputs(s, [s.F.Master, strip]);
        var unit = RepairUnit.MeshFile(strip.FileName, "clutter\\chair.nif");
        var undone = source.Build(AccessArms.Combined, [unit]);
        Assert.False(undone.Built);
        Assert.Contains("was not told which earlier setup to put", undone.Failure);
        var unknown = source.Build("ii:nosuchmod.esp", []);
        Assert.False(unknown.Built);
        Assert.Contains("selected no mod named", unknown.Failure);
        Assert.Null(unknown.View);
    }
}

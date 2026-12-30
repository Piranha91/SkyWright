using System.Numerics;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.Engine.Tests.Access.Findings;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>A door that stands across the way is worded as a door, from what its winning record says and nothing else.</summary>
public class AccessDoorWordsTests
{
    const string Way = "The door (000D01:Dw.esp) from Dw.esp, a door, stands across the whole of the only way to Chair, and there is navmesh under it.";
    const string Stands = "The door (000D01:Dw.esp) from Dw.esp, a door, stands across 96 units of the navmesh on the way to Chair, and there is navmesh under it.";
    const string AsStored = " Its record has the door start open, but this check read its collision as the model file stores it and did not move the door to its open position.";
    const string Opened = " Whether the door lets Guest through to Chair depends on whether it is opened, which this check does not decide.";
    const string Lock = " This check does not decide whether the lock keeps Guest from reaching Chair.";
    const string NotMeasured = " With the door in its open position, this check did not measure whether the way to Chair is clear for Guest.";

    static readonly (string, string)[] Closed = [("isdoor", "yes"), ("loads", "no"), ("starts", "closed"), ("lock", "none"), ("doorowner", "none")];
    static (string, string)[] But(params (string Name, string Value)[] other) => [.. Closed.Where(p => other.All(o => o.Name != p.Item1)), .. other];
    static (string, string)[] Locked(string level, string key, string levelled = "no", string starts = "closed") => But(("starts", starts), ("lock", "recorded"), ("locklevel", level), ("lockkey", key), ("locklevelled", levelled));

    static NotAssessedReason Made(bool whole, (string, string)[] door, string target = "Chair")
    {
        NotAssessedReason? made = null;
        var thrown = Record.Exception(() => made = NotAssessedReason.Of(whole ? NotAssessedCode.NpcWayClosedUnmeasured : NotAssessedCode.NpcWallUnmeasured,
            [("object", "The door (000D01:Dw.esp)"), ("mod", "Dw.esp"), ("target", target), .. whole ? new[] { ("depth", "8"), ("actor", "Guest") } : [("width", "96")], .. door]));
        Assert.True(thrown is null, "the facts of a door are not taken: " + thrown?.Message);
        return made!;
    }

    [Fact]
    public void A_door_that_starts_closed_with_no_lock_says_so() =>
        Assert.Equal(Way + " Its record has the door start closed and puts no lock on it." + Opened, Made(true, Closed).Sentence);

    [Theory]
    [InlineData("255", "none", "puts a lock on it that needs a key, and names no key")]
    [InlineData("255", "000D09:Dw.esp", "puts a lock on it that needs a key, and names a key")]
    [InlineData("75", "none", "puts a lock of level 75 on it, and names no key")]
    [InlineData("25", "000D09:Dw.esp", "puts a lock of level 25 on it, and names a key")]
    public void A_door_with_a_lock_record_says_what_the_record_says_and_leaves_open_whether_the_lock_stops_the_NPC(string level, string key, string says) =>
        Assert.Equal(Way + $" Its record has the door start closed and {says}." + Lock, Made(true, Locked(level, key)).Sentence);

    [Fact]
    public void A_levelled_lock_is_called_one() =>
        Assert.Contains("puts a levelled lock on it, stored at level 50, and names no key.", Made(true, Locked("50", "none", "yes")).Sentence, StringComparison.Ordinal);

    [Fact]
    public void A_door_that_starts_open_is_not_said_to_be_shut_or_open_there()
    {
        Assert.Equal(Way + AsStored + NotMeasured, Made(true, But(("starts", "open"))).Sentence);
        Assert.Equal(Way + AsStored + " The record puts a lock of level 25 on it, and names no key." + NotMeasured, Made(true, Locked("25", "none", starts: "open")).Sentence);
    }

    [Fact]
    public void A_door_on_one_way_keeps_that_and_says_the_same_of_its_record()
    {
        const string or = " or they find another way, which this check does not decide.";
        Assert.Equal(Stands + " Its record has the door start closed and puts no lock on it. Whether NPCs get past it depends on whether the door is opened" + or, Made(false, Closed).Sentence);
        Assert.Equal(Stands + " Its record has the door start closed and puts a lock of level 75 on it, and names no key. This check does not decide whether the lock stops NPCs, or whether they find another way.", Made(false, Locked("75", "none")).Sentence);
        Assert.Equal(Stands + AsStored + " With the door in its open position, this check did not measure whether NPCs get past it.", Made(false, But(("starts", "open"))).Sentence);
        var met = Made(false, [.. Closed, ("met", NotAssessedReason.OneWayTried)]).Sentence;
        Assert.StartsWith(Stands + " " + NotAssessedReason.OneWayTried + ". Its record has", met, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("starts", "Whether the door starts open or closed could not be read from its record.")]
    [InlineData("lock", "Its record has the door start closed; whether it has a lock could not be read.")]
    [InlineData("doorowner", "Whether the door has an owner could not be read.")]
    public void A_fact_that_could_not_be_read_is_said_and_never_taken_for_none(string fact, string says)
    {
        var said = Made(true, But((fact, "not read"))).Sentence;
        Assert.Contains(says, said, StringComparison.Ordinal);
        if (fact == "lock") Assert.DoesNotContain("no lock", said, StringComparison.Ordinal);
        if (fact == "starts") Assert.DoesNotContain("start closed", said, StringComparison.Ordinal);
    }

    [Fact]
    public void Whether_it_is_a_door_that_could_not_be_read_is_said()
    {
        string plain = Made(true, []).Sentence;
        Assert.Equal(plain, Made(true, [("isdoor", "no")]).Sentence);
        var unread = Made(true, [("isdoor", "not read")]).Sentence;
        Assert.Contains("Whether The door (000D01:Dw.esp) is a door could not be read, because no plugin in this load order defines what it places.", unread, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_a_recorded_owner_is_spoken_of()
    {
        Assert.Equal(Way + " Its record has the door start closed and puts no lock on it. The record also gives the door an owner, which this check did not take into account." + Opened,
                     Made(true, But(("doorowner", "000D07:Dw.esp"))).Sentence);
        Assert.DoesNotContain("owner", Made(true, Closed).Sentence, StringComparison.Ordinal);
    }

    public static TheoryData<string> Forms => ["closed", "locked", "lock not read", "starts open", "starts open and locked", "start not read", "start not read and locked", "owned", "a load door", "not read whether a door", "no door"];

    /// <summary>The sentence of a way that is closed names the NPC it is said for, whatever is known of the door.</summary>
    [Theory, MemberData(nameof(Forms))]
    public void Every_form_still_names_the_NPC_the_reason_is_about(string form)
    {
        var why = Made(true, form switch
        {
            "closed" => Closed, "locked" => Locked("75", "none"), "lock not read" => But(("lock", "not read")), "starts open" => But(("starts", "open")), "starts open and locked" => Locked("75", "none", starts: "open"),
            "start not read" => But(("starts", "not read")), "start not read and locked" => Locked("75", "none", starts: "not read"), "owned" => But(("doorowner", "000D07:Dw.esp")), "a load door" => But(("loads", "yes")),
            "not read whether a door" => [("isdoor", "not read")], _ => [("isdoor", "no")],
        });
        Assert.Contains("Guest", why.StillOpen, StringComparison.Ordinal);
        Assert.Contains("Chair", why.Sentence, StringComparison.Ordinal);
    }

    /// <summary>A saved result of this version that holds a fact no record can hold is damaged: it is reported as every other damaged result is, and never read as a lock, a named key or an owner.</summary>
    [Theory]
    [InlineData("none", null)]
    [InlineData("locklevel", "-1")] [InlineData("locklevel", "999")] [InlineData("locklevel", "a lot")]
    [InlineData("lockkey", "a brass key")] [InlineData("lockkey", "Null")]
    [InlineData("doorowner", "Erikur")] [InlineData("doorowner", "000000:Skyrim.esm")]
    [InlineData("starts", "ajar")] [InlineData("lock", "maybe")] [InlineData("lock", "maybe", false)]   // the last with no level or key beside it, so that only the value is wrong
    public void A_saved_fact_of_a_door_that_no_record_can_hold_is_a_damaged_result(string fact, string? value, bool locked = true)
    {
        var u = new AccessUseResult(ResultBuilder.Npc("000A01"), "000C01:Chairs.esp", new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.OnTheWay,
            Made(true, [.. (locked ? Locked("75", "000D09:Dw.esp") : Closed).Where(p => p.Item1 != "doorowner"), ("doorowner", "000D07:Dw.esp")])), [], [], [], null, "test", []);
        string file = AccessJoinFile.Write(AccessNamedWalkCase.Saved(AccessNamedWalkCase.Of(u)));
        if (value is null) { Assert.Null(AccessJoinFile.Read(file).Refusal); return; }
        string edited = System.Text.RegularExpressions.Regex.Replace(file, $"\"{fact}\":(\\s*)\"[^\"]*\"", $"\"{fact}\":$1\"{value}\"");
        Assert.NotEqual(file, edited);
        var read = AccessJoinFile.Read(edited);
        Assert.True(read.Saved is null, "a result that holds " + fact + " '" + value + "' is read as it stands");
        Assert.Equal(AccessJoinFile.Damaged, read.Refusal);
    }

    /// <summary>What the check records of an object across the only way of a hall, read from the plugins, with the words it had before for everything that is no door.</summary>
    static (NotAssessedReason Why, AccessOutcomeKind Kind, string Name) Hall(string name, Func<Scene, FixtureRoom, FixtureRef> put, Action<Scene, FixtureRoom, AccessCheckInput>? look = null)
    {
        using var s = new Scene(name);
        var hall = s.BuildHall(omitNav: (x, y) => x is > 448 and < 576 && y is not (> 192 and < 320), outsideDoor: false);
        s.Focus(s.Chairs(hall, 1, 960, 960, 440)[0]);
        s.L(s.F.Master.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(200, 256, 0)), "guest");
        var it = put(s, hall); s.L(it, "it");
        var mod = s.F.Plugin("Mod");
        var input = s.Input(Cal.Shipped, [s.F.Master, mod]); look?.Invoke(s, hall, input);
        var u = NpcAccessCheck.Run(input).Uses.Single(x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass));
        return (u.Outcome.Reason!, u.Outcome.Kind, s.Name(it));
    }

    static readonly Vector3 Gap = new(512, 256, 0);

    [Theory]
    [InlineData("closed", "closed", "none", "none")]
    [InlineData("locked", "closed", "recorded", "none")]
    [InlineData("owned", "closed", "none", "owner")]
    public void The_check_records_what_the_winning_record_says_of_the_door_across_the_way(string what, string starts, string lockSays, string owner)
    {
        FormKey? by = null;
        var x = Hall("Dw" + what[..2], (s, hall) =>
        {
            if (what == "owned") by = s.F.Npc("Owner").Npc;
            return s.F.Master.DoorOf(hall, s.F.InteriorDoorBase, Gap, MathF.PI / 2, level: what == "locked" ? LockLevel.RequiresKey : null, owner: by, scale: 2);   // as wide as the one link of navmesh, and more
        });
        Assert.Equal((AccessOutcomeKind.NotAssessed, NotAssessedCode.NpcWayClosedUnmeasured, x.Name), (x.Kind, x.Why.Code, x.Why.Parts["object"]));
        string? P(string n) => x.Why.Parts.GetValueOrDefault(n);
        Assert.Equal(("yes", "no", starts, lockSays, owner == "owner" ? by.ToString() : "none"), (P("isdoor"), P("loads"), P("starts"), P("lock"), P("doorowner")));
        if (what == "locked") Assert.Equal(("255", "none", "no"), (P("locklevel"), P("lockkey"), P("locklevelled")));
        Assert.Contains(", a door, stands across the whole of the only way to", x.Why.Sentence, StringComparison.Ordinal);
    }

    /// <summary>The same door with a record that has it start open, with no lock and no owner. Its model tells no position of its leaf (it has no animation), so the scene holds it as the model stores it and names no other position,
    /// and the use is not assessed for where the door stands: it is neither said to be shut out by a closed door nor called clear because the door starts open.</summary>
    [Fact]
    public void A_door_across_the_way_that_starts_open_leaves_the_use_open_for_where_it_stands()
    {
        AccessDoorQuestion? asked = null; AccessDoorFacts? facts = null;
        var x = Hall("Dwop", (s, hall) => s.F.Master.DoorOf(hall, s.F.InteriorDoorBase, Gap, MathF.PI / 2, startsOpen: true, scale: 2),
            (s, hall, input) => { var room = input.Scenes!.Build(AccessArms.Combined, []).View!.Scene(hall.Cell.ToString())!; asked = Assert.Single(room.DoorsInQuestion); facts = Assert.Single(room.Doors, d => room.Refs[d.Ref].Key == asked.Key); });
        Assert.Equal((AccessOutcomeKind.NotAssessed, NotAssessedCode.NpcDoorPositionOpen, x.Name), (x.Kind, x.Why.Code, x.Why.Parts["object"]));
        Assert.Equal((1, false), (asked!.Poses, asked.Bounded)); Assert.Equal((true, null, null, true, false), (facts!.OpenByDefault, facts.Lock, facts.Owner, facts.OwnerRead, facts.Moved));
        Assert.Contains("starts open by its record", x.Why.Sentence, StringComparison.Ordinal); Assert.DoesNotContain("start closed", x.Why.Sentence, StringComparison.Ordinal);
    }

    /// <summary>A static as deep as the door and with "Door" in its editor id is no door, and keeps the words every object has.</summary>
    [Fact]
    public void An_object_that_is_no_door_keeps_its_words_whatever_its_editor_id_says()
    {
        var x = Hall("DwSt", (s, hall) => s.F.Master.Place(hall, s.F.StaticOf("BarnDoor01", new FixtureMesh([new FixtureBox(new(-96, -4, 0), new(96, 4, 160), AccessFixture.Static)], [])), Gap, MathF.PI / 2));
        Assert.Equal((AccessOutcomeKind.NotAssessed, NotAssessedCode.NpcWayClosedUnmeasured), (x.Kind, x.Why.Code));
        Assert.Contains("BarnDoor01", x.Why.Parts["object"], StringComparison.Ordinal);
        Assert.Contains($"{x.Name} from {x.Why.Parts["mod"]}, about 8 units deep, stands across the whole of the only way to {x.Why.Parts["target"]}, and there is navmesh under it. Whether it stops", x.Why.Sentence, StringComparison.Ordinal);
        Assert.EndsWith("the lab has tried no object of that depth and kind across the whole way with such a body.", x.Why.Sentence, StringComparison.Ordinal);
        Assert.Equal("no", x.Why.Parts.GetValueOrDefault("isdoor"));
    }

    /// <summary>One door across the whole way to one object and on one way to another is said twice, each time with what holds there.</summary>
    [Fact]
    public void A_door_named_for_two_reasons_keeps_two_groups_each_with_its_own_sentence()
    {
        static AccessUseResult Open(string id, bool whole, string target) => new(ResultBuilder.Npc(id), "000C01:Chairs.esp",
            new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.OnTheWay, Made(whole, But(("starts", "open")), target)), [], [], [], null, "test", []);
        var groups = AccessWords.NotSettled([Open("000A01", true, "Bench"), Open("000A02", true, "Stool"), Open("000A03", false, "Chair")], AccessNames.None);
        Assert.Equal([(NotAssessedCode.NpcWayClosedUnmeasured, 2), (NotAssessedCode.NpcWallUnmeasured, 1)], groups.Select(g => (g.Code, g.Uses.Count)));
        Assert.Contains("a door, stands across the whole of the only way to these 2 objects,", groups[0].Words.Text, StringComparison.Ordinal);
        Assert.Contains("a door, stands across 96 units of the navmesh on the way to Chair,", groups[1].Words.Text, StringComparison.Ordinal);
    }

    /// <summary>The walk of an NPC named elsewhere that a door stands across is worded the same, keeps the NPC's name, and reads the same when the saved result is opened again.</summary>
    [Fact]
    public void A_door_on_the_walk_of_an_NPC_named_elsewhere_is_worded_as_a_door_for_that_NPC_and_after_reopening()
    {
        var one = new AccessNamedElsewhere("000F01:Dw.esp", "Anwen", "sit", "000A01:Chairs.esp", null, false, null, AccessOutcomeKind.NotAssessed,
            Made(true, Closed).With([.. Made(true, Closed).Parts.Select(p => (p.Key, p.Key == "actor" ? "Anwen (000F01:Dw.esp)" : p.Value))]));
        var u = new AccessUseResult(ResultBuilder.Npc("000A01"), "000C01:Chairs.esp", new AccessOutcome(AccessOutcomeKind.Accessible, AccessStep.OnTheWay), [], [], [], null, "test", []) { NamedElsewhere = [one] };
        string Said(AccessUseResult x) => string.Join(" ", AccessStanding.Said(x).Select(t => t.Text));
        const string says = "stands across the whole of the only way to Chair, and there is navmesh under it. Its record has the door start closed and puts no lock on it. "
                            + "Whether the door lets Anwen (000F01:Dw.esp) through to Chair depends on whether it is opened, which this check does not decide.";
        Assert.Contains(", a door, " + says, one.Why!.Sentence, StringComparison.Ordinal);
        Assert.Contains(says, Said(u), StringComparison.Ordinal);
        Assert.Equal(Said(u), Said(AccessJson.Read<AccessUseResult>(AccessJson.Write(u))));
    }
}

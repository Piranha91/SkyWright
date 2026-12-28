using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HarnessShared;
using SkyWright.Engine;
using Xunit;
using Code = SkyWright.Engine.NotAssessedCode;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>A head-room reason read from a file that does not say, in a way this version can read, how the object lies to a way to the target: it says what that scan measured and claims no way,
/// and it keeps every part the file held.</summary>
public class AccessHeadRoomEarlierTests
{
    const string Beam = "Beam (000801:B.esp)", Chair = "Chair (000802:A.esp)", Guest = "Guest (000803:A.esp)", Guild = "the faction Guild (000805:A.esp)";
    const string Open = "It did not record whether a route to Chair (000802:A.esp) passes under Beam (000801:B.esp).";
    const string NoHeight = "It saved no clearance for it, nor how it lies to a route, so it cannot show whether a route to Chair (000802:A.esp) passes under Beam (000801:B.esp) or whether NPCs fit there.";
    const string Walk = "For the walk of Guest (000803:A.esp) to Chair (000802:A.esp), the earlier scan measured 130 units between the navmesh and Beam (000801:B.esp) from B.esp.";
    const string AnyWalk = "For a walk to Chair (000802:A.esp), the earlier scan measured 130 units between the navmesh and Beam (000801:B.esp) from B.esp.";

    static Dictionary<string, string> Parts(params (string Name, string Value)[] more)
    {
        var d = new Dictionary<string, string> { ["object"] = Beam, ["mod"] = "B.esp", ["height"] = "129.6", ["target"] = Chair, ["actor"] = Guest };
        foreach (var (n, v) in more) if (v == "") d.Remove(n); else d[n] = v;
        return d;
    }

    /// <summary>The reason as a file holds it, in the words the older version wrote.</summary>
    static string Json(Code code, Dictionary<string, string> parts) => new JsonObject
    {
        ["code"] = code.ToString(), ["parts"] = new JsonObject(parts.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value))),
        ["established"] = "The lowest part of Beam is 130 units above the navmesh on Guest's way to Chair.", ["stillOpen"] = "Whether NPCs walk under it depends on the game.",
    }.ToJsonString();

    static NotAssessedReason Read(Code code, params (string, string)[] more) => AccessJson.Read<NotAssessedReason>(Json(code, Parts(more)));

    static void ClaimsNoWay(NotAssessedReason r)
    {
        foreach (var claim in new[] { "on the way", "'s way to", "on one possible approach", "leads to", " is placed", "height of the faction" }) Assert.DoesNotContain(claim, r.Sentence, StringComparison.Ordinal);
        Assert.Null(AccessWording.Problem(r.Words));
    }

    /// <summary>Each code as an older version saved it: with a height and without the rule that chose the object.</summary>
    [Theory]
    [InlineData(Code.NpcHeadRoomUnmeasured, Guest, Walk)]
    [InlineData(Code.NpcHeightUnread, Guest, Walk + " It could not read the height of Guest (000803:A.esp) from the load order.")]
    [InlineData(Code.NpcHeightUnread, Guild, AnyWalk + " Chair (000802:A.esp) belongs to the faction Guild (000805:A.esp), and that scan did not list its members.")]
    [InlineData(Code.NpcNoneTiedToUse, "", AnyWalk + " No NPC is tied to Chair (000802:A.esp) in the records it read.")]
    [InlineData(Code.NpcListUnread, Guest, Walk + " Who Guest (000803:A.esp) is comes from a levelled list. The list could not be read.")]
    public void An_older_height_is_read_as_measured_and_claims_no_way(Code code, string actor, string established)
    {
        var r = Read(code, ("actor", actor), ("why", code == Code.NpcListUnread ? "The list could not be read" : ""));
        Assert.Equal((code, established, Open), (r.Code, r.Established, r.StillOpen));
        ClaimsNoWay(r);
    }

    /// <summary>The same of an older height that several objects share.</summary>
    [Theory]
    [InlineData("129.6", "For a walk to these 3 objects, the earlier scan measured 130 units between the navmesh and Beam (000801:B.esp) from B.esp. These 3 objects belong to the faction Guild (000805:A.esp), and that scan did not list its members.")]
    [InlineData("", "The earlier scan recorded that it did not settle the head room under Beam (000801:B.esp) for a walk to these 3 objects, which belong to the faction Guild (000805:A.esp).")]
    public void An_older_height_of_several_objects_is_said_in_their_number(string height, string established) =>
        Assert.Equal(established, Read(Code.NpcHeightUnread, ("actor", Guild), ("target", "these 3 objects"), ("height", height)).Established);

    /// <summary>What a file may say of how the object lies to a way that this version cannot use: nothing, a rule it does not know, and a rule its other parts contradict.</summary>
    public static TheoryData<string> Unusable() => new(
        "", "edge=e", "chosen=Sideways", "chosen=Sideways edge=e",
        "chosen=LeadsOn", "chosen=LeadsOn approach=a edge=e", "chosen=NoRouteShown", "chosen=NoRouteShown approach=a", "chosen=OnlyHeadRoom edge=e", "chosen=LastStretch approach=a",
        "chosen=AtStart", "chosen=AtStart starter=s", "chosen=AtStart starter=s only=o", "chosen=AtStart starter=s door=d link=l", "chosen=StartOnWay starter=s link=l");

    static (string, string)[] Said(string parts) => [.. parts.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(p => (p.Split('=')[0], p.Split('=')[1]))];

    /// <summary>Read, written to a new file and read again: no way is claimed at either reading, every part is what the first file held, and that file is as it was.</summary>
    [Theory]
    [MemberData(nameof(Unusable))]
    public void A_way_that_a_file_does_not_show_is_not_claimed_at_any_reading(string said)
    {
        using var dir = new AccessSavedRunTests.StoreDir(); string folder = dir; Directory.CreateDirectory(folder); string input = Path.Combine(folder, "older.json"), output = Path.Combine(folder, "newer.json");
        foreach (var code in NotAssessedReason.HeadRoomCodes)
        {
            var parts = Parts([.. Said(said), ("actor", code == Code.NpcNoneTiedToUse ? "" : Guest), ("why", code == Code.NpcListUnread ? "The list could not be read" : "")]);
            File.WriteAllText(input, Json(code, parts)); var before = File.ReadAllBytes(input);
            var first = AccessJson.Read<NotAssessedReason>(File.ReadAllText(input));
            Assert.Equal(code, first.Code); Assert.Equal(Open, first.StillOpen); ClaimsNoWay(first);
            Assert.Equal(parts.OrderBy(p => p.Key, StringComparer.Ordinal), first.Parts.OrderBy(p => p.Key, StringComparer.Ordinal));
            File.WriteAllText(output, AccessJson.Write(first));
            var again = AccessJson.Read<NotAssessedReason>(File.ReadAllText(output));
            Assert.Equal(first, again); Assert.Equal(first.Sentence, again.Sentence);
            Assert.Equal(parts.OrderBy(p => p.Key, StringComparer.Ordinal), again.Parts.OrderBy(p => p.Key, StringComparer.Ordinal));
            Assert.Contains("the earlier scan measured 130 units", JsonNode.Parse(File.ReadAllText(output))!["established"]!.GetValue<string>(), StringComparison.Ordinal);
            Assert.Equal(before, File.ReadAllBytes(input));
        }
    }

    /// <summary>How far a followed NPC gets, added to a reason from an older file, does not bring the way back, though the parts would then be asked again.</summary>
    [Theory]
    [MemberData(nameof(Unusable))]
    public void How_far_an_NPC_gets_added_to_an_older_height_brings_back_no_way(string said)
    {
        const string reached = "Guest gets no farther than the Hall.";
        var r = Read(Code.NpcHeadRoomUnmeasured, Said(said)).WithReached(reached);
        Assert.Equal((reached + " " + Walk, Open), (r.Established, r.StillOpen)); ClaimsNoWay(r);
        var again = AccessJson.Read<NotAssessedReason>(AccessJson.Write(r)); Assert.Equal(r, again); Assert.Equal(r.Sentence, again.Sentence);
        // said once, the last one said
        Assert.Equal("Guest is home. " + Walk, r.WithReached("Guest is home.").Established);
    }

    [Theory]
    [InlineData("height", "")] [InlineData("height", "tall")] [InlineData("height", "NaN")] [InlineData("height", " ")] [InlineData("height", "1e39")] [InlineData("height", "-1e39")]
    public void An_older_reason_without_a_height_says_that_none_was_saved(string part, string value)
    {
        const string start = "The earlier scan recorded that it did not settle the head room under Beam (000801:B.esp) for ", walk = start + "the walk of Guest (000803:A.esp) to Chair (000802:A.esp).", any = start + "a walk to Chair (000802:A.esp)";
        foreach (var (code, actor, want) in new[]
        {
            (Code.NpcHeadRoomUnmeasured, Guest, walk), (Code.NpcHeightUnread, Guest, walk), (Code.NpcListUnread, Guest, walk), (Code.NpcNoneTiedToUse, "", any + "."),
            (Code.NpcHeightUnread, Guild, any + ", which belongs to the faction Guild (000805:A.esp)."), (Code.NpcHeightUnread, Guest + " or " + Guild, any + "."),
        })
            foreach (string chosen in new[] { "", "OnlyHeadRoom", "Sideways" })
            {
                var r = Read(code, (part, value), ("actor", actor), ("chosen", chosen));
                Assert.Equal((Code.EarlierScanWithoutValues, want, NoHeight), (r.Code, r.Established, r.StillOpen)); ClaimsNoWay(r);
                var again = AccessJson.Read<NotAssessedReason>(AccessJson.Write(r)); Assert.Equal(r, again); Assert.Equal(r.Sentence, again.Sentence);
                Assert.Equal(value == "" ? null : value, again.Parts.GetValueOrDefault("height")); Assert.Equal(chosen == "" ? null : chosen, again.Parts.GetValueOrDefault("chosen"));
            }
    }

    /// <summary>Parts of the kept code's name and longer ones, without the first of them, with one missing between, or holding a code themselves: each stays as the file held it and the answer is the
    /// first file's, read straight back and with how far an NPC gets added.</summary>
    [Theory]
    [InlineData("was_=another")] [InlineData("was=a was__=b")] [InlineData("was=a was___=b")] [InlineData("was_=NpcHeightUnread")] [InlineData("was=NpcNoneTiedToUse was__=NpcHeightUnread")] [InlineData("was__=NpcListUnread")]
    public void Every_part_named_like_the_kept_code_stays_and_the_code_is_the_first_files(string said)
    {
        var held = Said(said); var first = Read(Code.NpcHeadRoomUnmeasured, [("height", ""), .. held]);
        void Same(NotAssessedReason r, string reached)
        {
            Assert.Equal((Code.EarlierScanWithoutValues, reached + first.Established, NoHeight), (r.Code, r.Established, r.StillOpen));
            Assert.All(held, h => Assert.Equal(h.Item2, r.Parts.GetValueOrDefault(h.Item1)));
            Assert.Equal(first.Parts.Count + (reached == "" ? 0 : 1), r.Parts.Count);
            Assert.Equal(1 + held.Count(h => h.Item2 == nameof(Code.NpcHeadRoomUnmeasured)), r.Parts.Count(p => p.Value == nameof(Code.NpcHeadRoomUnmeasured)));
        }
        static NotAssessedReason Again(NotAssessedReason r) => AccessJson.Read<NotAssessedReason>(AccessJson.Write(r));
        Same(first, ""); Same(Again(first), ""); Same(Again(Again(first)), "");
        var on = first.WithReached("Guest is home."); Same(on, "Guest is home. "); Same(Again(on), "Guest is home. "); Same(Again(on).WithReached("Guest is home."), "Guest is home. ");
    }

    /// <summary>A height too large to be said is no measured height, and this version makes no reason of one.</summary>
    [Theory]
    [InlineData("1e39")] [InlineData("-1e39")]
    public void A_height_too_large_to_be_said_is_not_made_into_a_reason(string height) =>
        Assert.Throws<ArgumentException>(() => NotAssessedReason.Of(Code.NpcHeadRoomUnmeasured, [.. Parts(("height", height), ("chosen", "OnlyHeadRoom")).Select(p => (p.Key, p.Value))]));

    /// <summary>A part the file happens to hold under the name this version uses for the code it had is kept beside it, whatever it says, at every writing.</summary>
    [Theory]
    [InlineData("a word")] [InlineData("NpcHeightUnread")]
    public void A_part_of_the_name_kept_for_the_older_code_is_not_lost(string held)
    {
        var r = Read(Code.NpcHeadRoomUnmeasured, ("height", ""), ("was", held), ("was_", "another"));
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal((Code.EarlierScanWithoutValues, held, "another"), (r.Code, r.Parts["was"], r.Parts["was_"]));
            Assert.Equal(1, r.Parts.Count(p => p.Value == nameof(Code.NpcHeadRoomUnmeasured)));
            Assert.Equal("The earlier scan recorded that it did not settle the head room under Beam (000801:B.esp) for the walk of Guest (000803:A.esp) to Chair (000802:A.esp).", r.Established[(i == 0 ? 0 : "Guest is home. ".Length)..]);
            r = AccessJson.Read<NotAssessedReason>(AccessJson.Write(r.WithReached("Guest is home.")));
        }
        // with a height the reason keeps its code, and the part is one like any other
        var high = Read(Code.NpcHeadRoomUnmeasured, ("was", held)); Assert.Equal((Code.NpcHeadRoomUnmeasured, held), (high.Code, AccessJson.Read<NotAssessedReason>(AccessJson.Write(high)).Parts["was"]));
    }

    [Fact]
    public void An_older_reason_without_names_says_an_object_and_the_target()
    {
        var bare = AccessJson.Read<NotAssessedReason>("""{ "code": "NpcHeadRoomUnmeasured", "parts": {} }""");
        Assert.Equal("The earlier scan recorded that it did not settle the head room under an object for the walk of an NPC to the target. It saved no clearance for it, nor how it lies to a route, "
                     + "so it cannot show whether a route to the target passes under an object or whether NPCs fit there.", bare.Sentence);
        var height = AccessJson.Read<NotAssessedReason>("""{ "code": "NpcHeadRoomUnmeasured", "parts": { "height": "129.6" } }""");
        Assert.Equal("For the walk of an NPC to the target, the earlier scan measured 130 units between the navmesh and an object from a mod. It did not record whether a route to the target passes under an object.", height.Sentence);
    }

    /// <summary>Only the whole text the older check wrote for a faction is read as one. Any other text with a faction in it is not clear, and it is given neither a name nor a height.</summary>
    [Theory]
    [InlineData(Code.NpcHeightUnread, "the faction Guild (000805:A.esp)", true)]
    [InlineData(Code.NpcHeightUnread, "the faction 000805:My Guild.esp (000805:My Guild.esp)", true)]
    [InlineData(Code.NpcHeightUnread, "Guest (000803:A.esp) or the faction Guild (000805:A.esp)", false)]
    [InlineData(Code.NpcHeightUnread, "the faction Guild (000805:A.esp) or Guest (000803:A.esp)", false)]
    [InlineData(Code.NpcHeightUnread, "The faction Guild (000805:A.esp)", false)]
    [InlineData(Code.NpcHeightUnread, "the faction Guild (000805:A.esp) and more", false)]
    [InlineData(Code.NpcHeightUnread, "the faction Guild (000805:A.esp)\n", false)]
    [InlineData(Code.NpcHeightUnread, "the faction Guild", false)]
    [InlineData(Code.NpcHeadRoomUnmeasured, "the faction Guild (000805:A.esp)", false)]
    [InlineData(Code.NpcListUnread, "the faction Guild (000805:A.esp)", false)]
    public void Only_the_whole_text_an_older_check_wrote_is_read_as_a_faction(Code code, string actor, bool faction)
    {
        var r = Read(code, ("actor", actor));
        Assert.Equal(AnyWalk + (faction ? $" Chair (000802:A.esp) belongs to {actor}, and that scan did not list its members." : " Which NPCs use Chair (000802:A.esp) is not clear from what that scan saved."), r.Established);
        Assert.Equal(Open, r.StillOpen); Assert.Equal(actor, r.Parts["actor"]); ClaimsNoWay(r);
        if (!faction) { Assert.DoesNotContain("Guest", r.Sentence, StringComparison.Ordinal); Assert.DoesNotContain("Guild", r.Sentence, StringComparison.Ordinal); }
    }

    /// <summary>A file that saves the owner is read by it, and the older text is not asked.</summary>
    [Fact]
    public void A_saved_owner_is_read_by_its_name()
    {
        const string belongs = " Chair (000802:A.esp) belongs to the faction Guild (000805:A.esp), and that scan did not list its members.";
        Assert.Equal(AnyWalk + belongs, Read(Code.NpcHeightUnread, ("actor", Guild), ("owner", Guild), ("members", "this check does not list its members"), ("chosen", "Sideways")).Established);
        Assert.Equal(Walk + " It could not read the height of Guest (000803:A.esp) from the load order." + belongs,
                     Read(Code.NpcHeightUnread, ("owner", Guild), ("faction", Guild), ("members", "this check does not list its members"), ("chosen", "Sideways")).Established);
    }

    [Fact]
    public void Reasons_that_are_equal_have_one_hash_and_a_claimed_way_is_never_equal_to_none()
    {
        var known = Read(Code.NpcHeadRoomUnmeasured, ("chosen", "OnlyHeadRoom")); var other = Read(Code.NpcHeadRoomUnmeasured, ("chosen", "LastStretch"));
        var odd = Read(Code.NpcHeadRoomUnmeasured, ("chosen", "Sideways")); var odder = Read(Code.NpcHeadRoomUnmeasured, ("chosen", "Upwards"));
        Assert.Equal(known, other); Assert.Equal(odd, odder); Assert.NotEqual(known, odd); Assert.NotEqual(odd, known);
        Assert.Equal(2, new HashSet<NotAssessedReason> { known, odd, other, odder }.Count);
        var count = new Dictionary<NotAssessedReason, int> { [known] = 1, [odd] = 2 }; Assert.Equal((1, 2), (count[other], count[odder]));
    }

    [Theory]
    [MemberData(nameof(Unusable))]
    public void This_version_makes_no_height_that_does_not_say_how_its_object_was_chosen(string said) =>
        Assert.Throws<ArgumentException>(() => NotAssessedReason.Of(Code.NpcHeadRoomUnmeasured, [.. Parts(Said(said)).Select(p => (p.Key, p.Value))]));

    /// <summary>A whole result as an older version saved it: the reason of a use, one also withheld, one of a comparison and one of a way not proved are all read so, and written on so.</summary>
    [Fact]
    public void An_older_result_file_claims_no_way_wherever_it_holds_a_height()
    {
        using var s = new Scene("Hea"); var hall = s.BuildHall(); var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        s.L(s.F.Master.Actor(hall, s.F.Npc("Guest", chair).Npc, new System.Numerics.Vector3(200, 256, 0)), "guest");
        var bar = s.F.Plugin("Bar"); s.L(bar.Solid(hall, new System.Numerics.Vector3(600, 256, 130), new System.Numerics.Vector3(32, 512, 16)), "beam");
        var made = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, bar])).Uses.First(u => s.InFocus(u.Use.Target) && u.Comparisons.Count > 0);
        var file = JsonNode.Parse(AccessJson.Write(made))!; var old = Json(Code.NpcHeadRoomUnmeasured, Parts());
        file["outcome"]!["kind"] = nameof(AccessOutcomeKind.NotAssessed); file["outcome"]!["reason"] = JsonNode.Parse(old); file["wayNotProved"] = JsonNode.Parse(old); file["comparisons"]![0]!["open"] = JsonNode.Parse(old);
        file["outcome"]!["alsoWithheldBy"] = new JsonArray(new JsonObject { ["step"] = file["outcome"]!["step"]!.DeepClone(), ["reason"] = JsonNode.Parse(old) });
        var read = AccessJson.Read<AccessUseResult>(file.ToJsonString()); var next = AccessJson.Read<AccessUseResult>(AccessJson.Write(read));
        foreach (var u in new[] { read, next })
            foreach (var r in new[] { u.Outcome.Reason, u.Outcome.AlsoWithheldBy.Single().Reason, u.Comparisons[0].Open, u.WayNotProved })
                Assert.Equal(Walk + " " + Open, r!.Sentence);
    }
}

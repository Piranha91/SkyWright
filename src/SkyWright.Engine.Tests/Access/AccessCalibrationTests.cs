using System.Text;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>The access calibration file and its reader (plan section 4): the shipped file reads, holds every behaviour with the
/// figures of its source records, and the reader refuses what it cannot read with one plain sentence.</summary>
public class AccessCalibrationTests
{
    internal static string Fixture(params string[] parts) => Path.Combine([AppContext.BaseDirectory, "fixtures", .. parts]);
    internal static string ShippedPath => Fixture("shipped", AccessCalibration.FileName);
    internal static string TestPath(string name = "test-measured.json") => Fixture("access-calibration", name);

    [Fact]
    public void The_shipped_file_reads_and_holds_every_behaviour()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        Assert.Equal("shipped", cal.Purpose);
        Assert.Equal(AccessBehaviours.All.Order(), cal.Entries.Keys.Order());
        Assert.Empty(cal.CalibratedSetups);
        Assert.Equal(72, cal.Entry(AccessBehaviours.NpcStepUp).Counts.Sum(c => c.Denominator));
    }

    [Fact]
    public void The_shipped_bands_are_the_source_records_figures()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        Assert.Equal(new AccessBand(76, false, 64, true), cal.Band(AccessBehaviours.NpcStepUp));
        Assert.Equal(new AccessBand(0, false, null, false), cal.Band(AccessBehaviours.NpcNarrowing));
        Assert.Equal(new AccessBand(22, false, 14, true), cal.Band(AccessBehaviours.NpcFloatWall));
        Assert.Equal(new AccessBand(48.4f, false, 43.7f, true), cal.Band(AccessBehaviours.PlayerSlopeTerrain));
        Assert.Null(cal.GenerousEnd(AccessBehaviours.PlayerPickLength));
        Assert.Equal(61.25f, cal.StrictEnd(AccessBehaviours.PlayerPickLength));
        var narrowing = cal.Entry(AccessBehaviours.NpcNarrowing).Counts.Select(c => (c.Numerator, c.Denominator)).ToList();
        Assert.Equal([(10, 10), (0, 5), (3, 11), (7, 11), (5, 11)], narrowing);
        Assert.True(cal.IsSettled(AccessBehaviours.WarpNotAccess));
        foreach (var id in new[] { AccessBehaviours.NpcWalkingGroundGap, AccessBehaviours.PlayerStepUp, AccessBehaviours.PlayerJumpGap, AccessBehaviours.SeatLastStretch })
            Assert.Equal(new AccessBand(null, false, null, false), cal.Band(id));
    }

    [Fact]
    public void A_count_is_never_written_as_words()
    {
        var text = File.ReadAllText(ShippedPath);
        foreach (var vague in new[] { "about half", "most of the time", "usually", "often" })
            Assert.DoesNotContain(vague, text, StringComparison.OrdinalIgnoreCase);
    }

    static string Refused(string json) =>
        Assert.Throws<AccessCalibrationException>(() => AccessCalibration.Parse(Encoding.UTF8.GetBytes(json), @"C:\x\access-calibration.json")).Message;

    /// <summary>The shipped file with one behaviour's JSON changed.</summary>
    static string ShippedWith(string id, Action<System.Text.Json.Nodes.JsonObject> change)
    {
        var doc = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(ShippedPath))!.AsObject();
        var hits = doc["behaviours"]!.AsArray().Select(n => n!.AsObject()).Where(o => (string?)o["id"] == id).ToList();
        Assert.True(hits.Count == 1, $"the behaviour '{id}' occurs {hits.Count} times in the shipped file, not once");
        change(hits[0]);
        return doc.ToJsonString();
    }

    [Fact]
    public void Each_unreadable_file_is_refused_in_one_plain_sentence()
    {
        const string tail = "; restore access-calibration.json from a fresh build of SkyWright.";
        Assert.StartsWith("The access calibration file access-calibration.json could not be read because it is not valid JSON", Refused("{ nope"));
        Assert.EndsWith(tail, Refused("{ nope"));
        Assert.Equal("The access calibration file access-calibration.json could not be read because its schema is not skywright-access-calibration" + tail,
                     Refused("{\"schema\":\"other\"}"));
        Assert.Equal("The access calibration file access-calibration.json could not be read because it has no entry for player.drop-no-damage" + tail,
                     Refused(ShippedWith("player.drop-no-damage", o => o["id"] = "player.drop-no-damage@C1")));
        Assert.Equal("The access calibration file access-calibration.json could not be read because the count 'underside 16 u' of 'npc.float-wall' is not a whole number of trials out of a positive whole number" + tail,
                     Refused(ShippedWith("npc.float-wall", o => o["counts"]![1]!["numerator"] = 9)));
        Assert.Equal("The access calibration file access-calibration.json could not be read because the open behaviour 'player.step-up' states a band end" + tail,
                     Refused(ShippedWith("player.step-up", o => { o["generous"] = 40; o["generousInclusive"] = true; })));
        Assert.Equal("The access calibration file access-calibration.json could not be read because it names an unknown behaviour 'npc.step-up@C1'" + tail,
                     Refused(ShippedWith("npc.step-up", o => o["id"] = "npc.step-up@C1")));
        var missing = Assert.Throws<AccessCalibrationException>(() => AccessCalibration.ReadFile(@"C:\no-such-folder-access\access-calibration.json")).Message;
        Assert.StartsWith("The access calibration file access-calibration.json could not be read because it could not be opened", missing);
        Assert.EndsWith(tail, missing);
    }
}

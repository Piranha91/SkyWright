using System.Text.Json.Nodes;
using SkyWright.Engine;
using Xunit;
using SkyWright.Engine.Tests.Access.Findings;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>What a recheck says of a warning whose changes were proved only together: cleared only where every change of the proved set is shown gone, or the use is measured open again; else what is gone, what still stands and
/// what is not known. Every recheck here goes through the saved files, as the app reads it.</summary>
public class AccessJointWarningTests
{
    static AccessCheckFile File(AccessCheckResult npc) => new(AccessCheckKind.NpcAccess, AccessProgramState.Ran, AccessArms.Combined, "inputs-1") { ResultText = AccessJson.Write(npc) };
    static readonly AccessCheckFile NoPlayer = new(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, "", "") { Why = "The player check was not planned in this run, so its uses are not in this view." };
    internal static AccessJoinSaved Save(AccessCheckResult npc, AccessNames? names) => AccessJoinStep.Make(File(npc), NoPlayer, [], names ?? AccessNames.None);

    /// <summary>The saved recheck of one saved scan against another whose file is first changed by <paramref name="edit"/>.</summary>
    static string Text(AccessCheckResult before, AccessCheckResult after, AccessNames? names = null, IReadOnlyList<string>? fix = null, Action<JsonObject>? edit = null)
    {
        var node = JsonNode.Parse(AccessJson.Write(after))!.AsObject(); edit?.Invoke(node);
        var r = AccessJoinStep.Recheck(AccessJoinFile.Write(Save(before, names)), File(after) with { ResultText = node.ToJsonString() }, NoPlayer, names: names, fixPlugins: fix);
        Assert.Null(r.Refusal); Assert.Null(r.Saved!.Recheck.Refusal);
        return AccessJoinFile.WriteRecheck(r.Saved);
    }

    static AccessRecheckResult Read(string text) => AccessJoinFile.ReadRecheck(text)!.Recheck;
    static (bool, int, int, int, int) Counts(WarningRecheck w) => (w.Cleared, w.UsesWorkAgain, w.UsesStillOut, w.UsesNotMeasured, w.UsesGone);

    // ---- four alcoves: the fix removes boxes A and C, leaves B and D, and a crate that cannot be read stands before chair C -----------------------

    sealed record Alcoves(AccessCheckResult Before, AccessCheckResult After, string Fix, string[] Chairs, string[] Boxes)
    {
        public string Chair => $"an object from {Plugin(Chairs[0])} in a room from {Plugin(Chairs[0])}";
        public string Box(int i) => $"an object from {Plugin(Boxes[i])} (reference 00{Boxes[i][..6]})";
        static string Plugin(string key) => key[(key.IndexOf(':') + 1)..];
        public (AccessRecheckResult All, WarningRecheck Warning, KeyValuePair<string, RowStatus> Row) Of(int chair, Action<JsonObject>? edit = null)
        {
            var r = Read(Text(Before, After, fix: [Fix], edit: edit)); var m = Assert.Single(r.Members, m => m.Identity.Contains($"|{Chairs[chair]}|", StringComparison.OrdinalIgnoreCase));
            return (r, r.Warnings.Single(w => w.FindingId == m.FindingId), r.Rows.Single(x => x.Key == m.Identity));
        }
    }

    static readonly Lazy<Alcoves> Ar9 = new(() =>
    {
        var (s, chairs, boxes, m, plugins, fix) = AccessS2RulingsTests.Alcoves("Arw");
        using var _s = s;
        var before = NpcAccessCheck.Run(s.Input(Cal.Test, [m, .. plugins]));
        var after = NpcAccessCheck.Run(s.Input(Cal.Test, [m, .. plugins, fix], baseResult: before) with { FixPlugins = [fix.FileName] });
        return new(before, after, fix.FileName, [.. chairs.Select(c => c.Key.ToString())], [.. boxes.Select(b => b.Key.ToString())]);
    });

    static string Cap(string s) => char.ToUpperInvariant(s[0]) + s[1..];

    [Fact]
    public void A_warning_is_not_cleared_while_one_of_the_boxes_proved_together_still_stands()
    {
        var a = Ar9.Value; var (_, w, row) = a.Of(2);
        Assert.Equal((false, 0, 0, 1, 0), Counts(w));
        Assert.StartsWith($"{Cap(a.Box(0))} and {a.Box(2)} are no longer there. {Cap(a.Box(1))} is still there, and whether NPCs can now walk to {a.Chair} was not settled. The collision shape of ", w.Words, StringComparison.Ordinal);
        Assert.DoesNotContain("no longer block", w.Words, StringComparison.Ordinal);
        Assert.Equal((CauseStatus.Cleared, UseStatus.NotMeasured), (row.Value.Cause, row.Value.Use));   // box C's own clearance stays
    }

    [Fact]
    public void The_same_pair_proved_again_is_said_to_block_still_and_the_one_alone_to_leave_a_detour()
    {
        var a = Ar9.Value; var (_, w, _) = a.Of(3);
        Assert.Equal($"The way to {a.Chair} is still blocked. Removing {a.Box(1)} and {a.Box(3)} together opens it. Removing {a.Box(3)} alone leaves an untested detour around {a.Box(1)}.", w.Words);
        Assert.Equal((false, 0, 1, 0, 0), Counts(w));
    }

    /// <summary>The line of one change beside such a warning says what became of that change and what it was proved to block with, never how the way now stands; it reads the same from the saved file.</summary>
    [Fact]
    public void The_line_of_one_change_proved_only_with_others_speaks_of_that_change_alone()
    {
        var a = Ar9.Value;
        string c = $"{Cap(a.Box(2))} is no longer there. The earlier scan confirmed that removing {a.Box(0)}, {a.Box(1)} and {a.Box(2)} together opened the way to {a.Chair}. It did not establish whether removing {a.Box(2)} alone would do so.",
               d = $"{Cap(a.Box(3))} is still there. This scan proved that it blocks the way to {a.Chair} together with {a.Box(1)}. Removing {a.Box(3)} alone leaves an untested detour around {a.Box(1)}.";
        foreach (var (chair, said) in new[] { (2, c), (3, d) })
        {
            var (all, w, row) = a.Of(chair); var m = all.Members.Single(m => m.Identity == row.Key);
            Assert.Equal(said, m.Words); Assert.Contains(AccessObjects.Rechecked(all, w.FindingId, AccessNames.None), l => l.StartsWith(said, StringComparison.Ordinal));
        }
    }

    const string Earlier = "The earlier scan confirmed that removing " + TheCrate + " and " + TheBarrel + " together opened the way to " + At + ". It did not establish whether removing " + TheCrate + " alone would do so.";

    /// <summary>A line gives the later scan's proof only where that scan proved the same set again, and calls the way blocked only where it measured it so. Where the warning is cleared, or the later scan has no such interaction, the line is the interaction's own.</summary>
    [Theory]
    [InlineData("another pair proved", "Whether " + TheCrate + " is still there was not looked up. " + Earlier + " This scan still finds the way blocked.")]
    [InlineData("one way blocked, another clear", TheCrate + " is no longer there. " + Earlier)]
    [InlineData("open again", "NPCs can walk to " + At + " again. The object it had placed is no longer there.")]
    [InlineData("both gone", "The later scan did not settle whether NPCs can walk to " + At + ". The earlier change no longer blocks the way there. The way was not settled. The object it had placed is no longer there.")]
    [InlineData("not in the later result", "The later scan holds no result for " + At + ", which does not show that its approach was cleared.")]
    [InlineData("the chair gone", At + " is no longer there to use in the same way: The chair was removed.")]
    public void The_line_of_one_of_a_pair_says_only_what_each_scan_showed(string later, string said)
    {
        var gone = new RowStatus(CauseStatus.Cleared, UseStatus.WorksAgain) { CauseWhy = AccessRecheck.Absent };
        var (after, edit) = later switch
        {
            "another pair proved" => (Npcs().Lost(Chair, R(Crate, Cupboard), Likely(Crate)).Build(), null),
            "one way blocked, another clear" => Answered(Npcs().Add(Chair, new AccessOutcome(AccessOutcomeKind.PreservedWithLostOption, AccessStep.Completion), []), gone, (Crate, "Deleted"), (Barrel, "There")),
            "open again" => Answered(Npcs().Accessible(Chair), gone, (Crate, "Deleted"), (Barrel, "There")),
            "both gone" => Answered(Npcs().NotAssessedAt(Chair, AccessStep.OnTheWay), gone with { Use = UseStatus.NotMeasured, UseWhy = "The way was not settled." }, (Crate, "Deleted"), (Barrel, "Deleted")),
            "the chair gone" => Answered(Npcs(), new(CauseStatus.NotMeasured, UseStatus.NoLongerPresent, "The chair was removed."), (Crate, "There"), (Barrel, "There")),
            _ => (Npcs().Build(), null),
        };
        Assert.Equal(said, Assert.Single(Read(Text(Pair(), after, AccessWordsTests.Names, edit: edit)).Members).Words);
    }

    /// <summary>A change with its own proof keeps its own line.</summary>
    [Theory]
    [InlineData(0, "NPCs can walk to an object from ArwMaster.esm in a room from ArwMaster.esm again.")]
    [InlineData(1, "Still blocked: The approach of NPCs to an object from ArwMaster.esm in a room from ArwMaster.esm is blocked.")]
    public void The_line_of_a_change_proved_alone_is_as_it_was(int chair, string said)
    {
        var a = Ar9.Value; var (all, _, row) = a.Of(chair);
        Assert.Equal(said, all.Members.Single(m => m.Identity == row.Key).Words);
    }

    /// <summary>A saved later result that lost its record of box B, or holds box A's twice in its place, clears nothing for the three together, and does not say that B stands.</summary>
    [Theory]
    [InlineData("removed")]
    [InlineData("box A in its place")]
    public void A_record_missing_for_one_of_the_boxes_clears_nothing_for_the_three(string how)
    {
        var a = Ar9.Value; int changed = 0;
        var (_, w, row) = a.Of(2, file => changed = Edit(file["baseAnswers"]!.AsArray().Select(x => x!["status"]), a.Boxes[1], how == "removed" ? null : a.Boxes[0]));
        Assert.Equal((false, 0, 0, 1, 0), Counts(w));
        Assert.True(changed > 0, "no record of box B was found to change");
        Assert.Contains($"Whether {a.Box(1)} is still there was not looked up.", w.Words, StringComparison.Ordinal);
        Assert.DoesNotContain("is still there,", w.Words, StringComparison.Ordinal);
        Assert.Equal((CauseStatus.Cleared, UseStatus.NotMeasured), (row.Value.Cause, row.Value.Use));
    }

    /// <summary>A recheck saved before the whole set was looked up says so by its format number: it is another version's, never an answer.</summary>
    [Fact]
    public void A_recheck_of_the_earlier_format_is_not_read()
    {
        var a = Ar9.Value; var old = JsonNode.Parse(Text(a.Before, a.After, fix: [a.Fix]))!; old["schemaVersion"] = 3;
        Assert.Null(AccessJoinFile.ReadRecheck(old.ToJsonString()));
        Assert.True(AccessJoinFile.RecheckOfOtherVersion(old.ToJsonString()));
    }

    /// <summary>A result of the model before heights were compared is another configuration's: nothing in it is answered from this one's, neither cleared nor blocked.</summary>
    [Fact]
    public void A_result_of_the_model_before_is_refused_and_clears_nothing()
    {
        var a = Ar9.Value; Assert.Equal(AccessConfigurationIdentity.CurrentModelVersion, a.After.Configuration!.ModelVersion);
        // Change an already saved join. This version's writer refuses the older raw result before it can supply rows.
        string older = AccessJoinFile.Write(Save(a.Before, null)).Replace(AccessConfigurationIdentity.CurrentModelVersion, "access-model-18", StringComparison.Ordinal);
        Assert.NotEmpty(AccessJoinFile.Read(older).Saved!.Join.Warnings);
        var r = AccessJoinStep.Recheck(older, File(a.After), NoPlayer, fixPlugins: [a.Fix]);
        var refused = r.Saved!.Recheck; Assert.NotNull(refused.Refusal);
        Assert.Equal("The two scans used different versions of SkyWright's access checks. A change in the checks could explain a difference in the warnings.", refused.Refusal!.Text);
        Assert.All(refused.Warnings, w => Assert.False(w.Cleared)); Assert.All(refused.Rows.Values, s => Assert.Equal((CauseStatus.NotMeasured, UseStatus.NotMeasured), (s.Cause, s.Use)));
    }

    /// <summary>Takes the record of one object out of each status, or puts a copy of another's in its place; how many were changed.</summary>
    static int Edit(IEnumerable<JsonNode?> statuses, string of, string? by)
    {
        int n = 0;
        foreach (var units in statuses.Select(s => s?["units"]?.AsArray()).OfType<JsonArray>())
        {
            JsonNode? Of(string key) => units.FirstOrDefault(u => ((string)u!["unit"]!).Contains(key, StringComparison.OrdinalIgnoreCase));
            if (Of(of) is not { } one || by is not null && Of(by) is null) continue;
            if (by is not null) units.Add(Of(by)!.DeepClone());
            units.Remove(one); n++;
        }
        return n;
    }

    // ---- hand-built results ------------------------------------------------------------------------------------------------------------------------

    static readonly RepairUnit Crate = Ref("000B02", "BoxA.esp"), Barrel = Ref("000B03", "BoxB.esp"), Cupboard = Ref("000B07", "Cupboard.esp");
    static readonly AccessUse Chair = Npc("000A01");
    const string At = "Noble Chair in Dengeir's Hall", TheCrate = "Crate added by BoxA.esp", TheBarrel = "Barrel added by BoxB.esp";
    static Rep Likely(params RepairUnit[] units) => new(units, Likely: true);
    static AccessCheckResult Pair() => Npcs().Lost(Chair, R(Crate, Barrel), Likely(Crate)).Build();
    static WarningRecheck One(AccessCheckResult after, AccessNames? names = null, Action<JsonObject>? edit = null) => Assert.Single(Read(Text(Pair(), after, names ?? AccessWordsTests.Names, edit: edit)).Warnings);

    /// <summary>The later scan with its own answer to the crate's row, which holds these records of the two changes.</summary>
    static (AccessCheckResult After, Action<JsonObject> Edit) Answered(ResultBuilder later, RowStatus status, params (RepairUnit Unit, string State)[] records) =>
        (later.Build([Assert.Single(Save(Pair(), null).Join.Rows) with { Status = status }]),
         file => file["baseAnswers"]![0]!["status"]!["units"] = new JsonArray([.. records.Select(x => (JsonNode)new JsonObject { ["unit"] = x.Unit.Identity, ["state"] = x.State })]));

    [Fact]
    public void The_pair_proved_again_reads_the_same_in_either_order()
    {
        AccessRecheckResult Of(AccessCheckResult after) => Read(Text(Pair(), after, AccessWordsTests.Names));
        var first = Of(Npcs().Lost(Chair, R(Crate, Barrel), Likely(Crate)).Build()); var second = Of(Npcs().Lost(Chair, Likely(Crate), R(Barrel, Crate)).Build()); var one = Assert.Single(first.Warnings);
        Assert.StartsWith($"The way to {At} is still blocked. Removing {TheCrate} and {TheBarrel} together opens it. Whether removing {TheCrate} alone opens it is not settled: ", one.Words, StringComparison.Ordinal);
        Assert.Equal((false, 0, 1, 0, 0), Counts(one));
        // every part of both, which holds the changes proved together with what is shown of them, in one order
        var together = JsonNode.Parse(AccessJson.Write(one))!["together"]!.AsArray().Single()!;
        Assert.Equal(new[] { Crate.Identity, Barrel.Identity }.Order(StringComparer.Ordinal), together["changes"]!.AsArray().Select(c => (string)c!)); Assert.Equal("StillBlocked", (string)together["state"]!);
        Assert.Equal(AccessJson.Write(first), AccessJson.Write(second));
    }

    [Fact]
    public void A_pair_with_another_change_earns_the_earlier_pair_nothing()
    {
        var w = One(Npcs().Lost(Chair, R(Crate, Cupboard), Likely(Crate)).Build());
        Assert.Equal($"The way to {At} is still blocked. Removing {TheCrate} and Cupboard added by Cupboard.esp together opens it now, which is not the repair the earlier scan proved. Whether {TheBarrel} is still there was not looked up.", w.Words);
        Assert.Equal((false, 0, 1, 0, 0), Counts(w));
    }

    [Theory]
    [InlineData(true, " " + TheBarrel + " is still there.")]
    [InlineData(false, "")]
    public void A_chair_measured_open_again_is_clear_and_what_still_stands_is_said_only_from_its_record(bool looked, string standing)
    {
        var (after, edit) = Answered(Npcs().Accessible(Chair), new(CauseStatus.Cleared, UseStatus.WorksAgain), looked ? [(Crate, "Deleted"), (Barrel, "There")] : []);
        var w = One(after, edit: edit);
        Assert.Equal($"NPCs can reach {At} again.{standing}", w.Words);
        Assert.Equal((true, 1, 0, 0, 0), Counts(w));
    }

    [Fact]
    public void A_chair_with_one_way_blocked_and_another_clear_does_not_clear_the_warning()
    {
        var (after, edit) = Answered(Npcs().Add(Chair, new AccessOutcome(AccessOutcomeKind.PreservedWithLostOption, AccessStep.Completion), []),
                                     new(CauseStatus.Cleared, UseStatus.WorksAgain) { CauseWhy = AccessRecheck.Absent }, (Crate, "Deleted"), (Barrel, "There"));
        var w = One(after, edit: edit);
        Assert.Equal((false, 1, 0, 0, 0), Counts(w));
        Assert.Equal($"One way to {At} is blocked and another is still clear. {TheCrate} is no longer there. {TheBarrel} is still there.", w.Words);
    }

    [Fact]
    public void Two_objects_of_one_name_are_told_apart_by_their_references()
    {
        var names = new AccessNames(new Dictionary<string, AccessNamed>
        {
            ["000C01:Chairs.esp"] = new("Dengeir's Hall", null), [Chair.Target] = new("Noble Chair", null), [Crate.FormKey] = new("Crate", null), [Barrel.FormKey] = new("Crate", null),
        });
        Assert.StartsWith($"The way to {At} is still blocked. Removing Crate added by BoxA.esp (reference 00000B02) and Crate added by BoxB.esp (reference 00000B03) together opens it. ",
                          One(Pair(), names).Words, StringComparison.Ordinal);
    }

    /// <summary>A saved recheck that calls the pair cleared holds the record of each of the two, and one that lost a record is not taken at its word when it is opened again without the earlier scan's file.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_saved_clearance_without_the_record_of_each_change_is_refused_when_it_is_opened_again(bool noWarningNamed)
    {
        var (after, edit) = Answered(Npcs().NotAssessedAt(Chair, AccessStep.OnTheWay), new(CauseStatus.Cleared, UseStatus.NotMeasured, "The way was not settled.") { CauseWhy = AccessRecheck.Absent }, (Crate, "Deleted"), (Barrel, "Deleted"));
        var made = JsonNode.Parse(Text(Pair(), after, AccessWordsTests.Names, edit: edit))!;
        if (noWarningNamed) foreach (var m in made["recheck"]!["members"]!.AsArray()) m!.AsObject().Remove("findingId");
        string whole = made.ToJsonString();
        Assert.Equal((true, 0, 0, 1, 0), Counts(Assert.Single(Read(whole).Warnings))); Assert.Null(AccessJoinCheck.OwnDisagreement(Read(whole)));
        var less = JsonNode.Parse(whole)!; int n = Edit(less["recheck"]!["rows"]!.AsObject().Select(r => r.Value), Barrel.FormKey, null);
        Assert.NotNull(AccessJoinCheck.OwnDisagreement(Read(less.ToJsonString())));
        Assert.Equal(1, n);
    }

    /// <summary>The crate's own answer says it is gone and its record says it is there: neither is taken, so the pair is not cleared, and a saved clearance over such a record is refused.</summary>
    [Theory]
    [InlineData("compared")]
    [InlineData("opened again")]
    public void A_record_that_contradicts_the_changes_own_answer_clears_nothing(string how)
    {
        var status = new RowStatus(CauseStatus.Cleared, UseStatus.NotMeasured, "The way was not settled.") { CauseWhy = AccessRecheck.Absent };
        if (how == "compared")
        {
            var (after, edit) = Answered(Npcs().NotAssessedAt(Chair, AccessStep.OnTheWay), status, (Crate, "There"), (Barrel, "Deleted")); var w = One(after, edit: edit);
            Assert.Equal((false, 0, 0, 1, 0), Counts(w));
            Assert.StartsWith($"{TheBarrel} is no longer there. Whether {TheCrate} is still there could not be established, because the later result says two different things of it. Whether NPCs can now walk to {At} was not settled. ", w.Words, StringComparison.Ordinal);
            return;
        }
        var (whole, records) = Answered(Npcs().NotAssessedAt(Chair, AccessStep.OnTheWay), status, (Crate, "Deleted"), (Barrel, "Deleted"));
        var saved = JsonNode.Parse(Text(Pair(), whole, AccessWordsTests.Names, edit: records))!;
        foreach (var u in saved["recheck"]!["rows"]!.AsObject().SelectMany(r => r.Value!["units"]!.AsArray())) if ((string)u!["unit"]! == Crate.Identity) u["state"] = "There";
        Assert.NotNull(AccessJoinCheck.OwnDisagreement(Read(saved.ToJsonString())));
    }
}

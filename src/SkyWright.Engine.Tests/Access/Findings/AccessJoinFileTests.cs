using System.Text.Json.Nodes;
using SkyWright.Engine;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>The joined result as a saved file, the join as the bundle step and the recheck against an earlier saved file
/// (plan 2.9 "The join", 2.10; brief S3b turn 2 items 2, 3 and 5), on hand-built results.</summary>
public class AccessJoinFileTests
{
    const string OtherVersion = "These results were made by another version of SkyWright, and this version cannot use them. Scan the same mods again.";

    static readonly RepairUnit Wall = Ref("000B01", "Wall.esp"), BoxA = Ref("000B02", "Boxes.esp"), BoxB = Ref("000B03", "Boxes.esp");

    static AccessConfigurationIdentity Config(string calibration = "aaaa") =>
        Cfg(calibration) with { Arms = AccessArmSelection.InPlace(new AccessSelectedMod("Walls", ["Wall.esp"], [])) };

    static AccessCheckResult NpcResult(bool reversed = false, string calibration = "aaaa", bool wallGone = false, IEnumerable<AccessRow>? answers = null)
    {
        var steps = new List<Func<ResultBuilder, ResultBuilder>>
        {
            x => wallGone ? x.Accessible(Npc("000A01")) : x.Lost(Npc("000A01"), new Rep([Wall], Restores: [Blocks(Wall)])),
            x => wallGone ? x.Accessible(Npc("000A02")) : x.Lost(Npc("000A02"), new Rep([Wall], Restores: [Blocks(Wall)])),
            x => x.Lost(Npc("000A03"), new Rep([BoxA, BoxB], Needed: [BoxA, BoxB])),
            x => x.Accessible(Npc("000A04")),
            x => x.NotAssessedAt(Npc("000A05"), AccessStep.WalkingGroundAtUsePoint),
        };
        if (reversed) steps.Reverse();
        var b = new ResultBuilder(AccessCheckKind.NpcAccess, Config(calibration));
        foreach (var s in steps) b = s(b);
        var built = answers is null ? b.Build() : b.Build(answers);
        return built with { Coverage = [new AccessCoverage("npcs", 4, new Dictionary<NotAssessedCode, int> { [NotAssessedCode.NpcGapUnmeasured] = 1 }, new Dictionary<string, int>())] };
    }

    static AccessCheckResult PlayerResult(string calibration = "aaaa") =>
        new ResultBuilder(AccessCheckKind.PlayerAccess, Config(calibration)).Lost(Player("000A01"), new Rep([Wall], Restores: [Blocks(Wall)])).Build();

    static AccessCheckFile NpcFile(AccessCheckResult? r, AccessProgramState state = AccessProgramState.Ran) =>
        new(AccessCheckKind.NpcAccess, state, AccessArms.Combined, "inputs-1")
        { ReceiptId = "receipt-npc", Program = "npcaccessprobe", ProgramSha256 = "11", ResultPath = "evidence/npc/npc-access.json", ResultSha256 = "aa", ResultText = r is null ? null : AccessJson.Write(r) };

    static AccessCheckFile PlayerFile(AccessCheckResult? r, AccessProgramState state = AccessProgramState.Ran) =>
        new(AccessCheckKind.PlayerAccess, state, AccessArms.Combined, "inputs-1")
        { ReceiptId = "receipt-player", Program = "playeraccessprobe", ProgramSha256 = "22", ResultPath = "evidence/player/player-access.json", ResultSha256 = "bb", ResultText = r is null ? null : AccessJson.Write(r) };

    static AccessJoinSaved Both() => AccessJoinStep.Make(NpcFile(NpcResult()), PlayerFile(PlayerResult()), []);

    // ---- item 2: the saved file -----------------------------------------------------------------------------------------

    [Fact]
    public void A_warning_hosted_by_another_checks_proven_row_is_counted_by_its_host_and_not_again()
    {
        OtherCheckRow host = new("functional.route-connectivity", "route-1", Blocks(Wall), null);
        var saved = AccessJoinStep.Make(NpcFile(NpcResult()), PlayerFile(PlayerResult()), [host]);
        var j = saved.Join;
        Assert.Equal("route-1", j.Warnings.Single(w => w.Units.Contains(Wall)).HostedBy);
        Assert.Equal((3, 1), (j.Totals.Warnings, j.Totals.HostedElsewhere));
        Assert.Equal(2, saved.CombinedWarnings);                               // the wall's impacts are under the host row, counted there
        var back = AccessJoinFile.Read(AccessJoinFile.Write(saved)).Saved!;
        Assert.Null(AccessJoinFile.TotalsDisagreement(back));
        Assert.Equal(0, Both().Join.Totals.HostedElsewhere);
        Assert.Equal(3, Both().CombinedWarnings);
    }

    [Fact]
    public void A_refused_join_lists_each_checks_own_findings_under_its_own_label_and_no_combined_count()
    {
        // 13.117 B: the receipts disagree on the inputs; the NPC result holds one loss, the player result another
        var npc = new ResultBuilder(AccessCheckKind.NpcAccess, Config()).Lost(Npc("000A01"), new Rep([Wall], Restores: [Blocks(Wall)])).Build();
        var player = new ResultBuilder(AccessCheckKind.PlayerAccess, Config()).Lost(Player("000A02"), new Rep([BoxA])).Build();
        var saved = AccessJoinStep.Make(NpcFile(npc), PlayerFile(player) with { InputDigest = "inputs-2" }, []);
        var j = saved.Join;
        Assert.False(j.Verified);
        Assert.NotEmpty(j.Refusals);
        Assert.Null(saved.CombinedWarnings);
        Assert.Equal(AccessJoinFile.RefusedLabel, saved.CountLabel);
        Assert.Equal(2, j.CheckViews.Count);
        var (nv, pv) = (j.CheckViews[0], j.CheckViews[1]);
        Assert.All(j.CheckViews, v => Assert.False(v.Verified));
        Assert.Contains("NPC check", nv.View);
        Assert.Contains("player check", pv.View);
        Assert.Equal(Wall.Identity, Assert.Single(Assert.Single(nv.Warnings).Units).Identity);
        Assert.Equal(BoxA.Identity, Assert.Single(Assert.Single(pv.Warnings).Units).Identity);
        Assert.Equal((1, 1), (nv.Totals.LostUses, pv.Totals.LostUses));
        var back = AccessJoinFile.Read(AccessJoinFile.Write(saved));
        Assert.Equal(AccessJoinFile.Write(saved), AccessJoinFile.Write(back.Saved!));
        Assert.Null(AccessJoinFile.TotalsDisagreement(back.Saved!));
    }

    [Fact]
    public void A_measured_loss_with_no_proved_cause_is_in_the_file_and_counted_in_every_state()
    {
        // 13.117 B: the unknown row, joined, in a view of one check, and in a refused join
        var npc = new ResultBuilder(AccessCheckKind.NpcAccess, Config()).Lost(Npc("000A01"), new Rep([Wall], Restores: [Blocks(Wall)])).Lost(Npc("000A09")).Build();
        var states = new[]
        {
            AccessJoinStep.Make(NpcFile(npc), PlayerFile(PlayerResult()), []),
            AccessJoinStep.Make(NpcFile(npc), PlayerFile(null, AccessProgramState.Skipped) with { Why = "skipped" }, []),
            AccessJoinStep.Make(NpcFile(npc), PlayerFile(PlayerResult()) with { InputDigest = "inputs-2" }, []),
        };
        foreach (var saved in states)
        {
            var back = AccessJoinFile.Read(AccessJoinFile.Write(saved)).Saved!;
            var view = back.Join.Refusals.Count > 0 ? back.Join.CheckViews[0] : back.Join;
            var unknown = Assert.Single(view.Rows, r => r.Use.Target == "000A09:Chairs.esp");
            Assert.Equal(AccessIdentity.UnknownCause, unknown.Cause);
            Assert.Equal(2, view.Rows.Where(r => r.Use.Kind == AccessCheckKind.NpcAccess).Select(r => AccessIdentity.Use(r.Use)).Distinct().Count());
            Assert.Equal(view.Rows.Select(r => AccessIdentity.Use(r.Use)).Distinct().Count(), view.Totals.LostUses);
        }
    }

    [Fact]
    public void A_joint_warning_lists_its_choice_of_repairs_as_units()
    {
        var npc = new ResultBuilder(AccessCheckKind.NpcAccess, Config()).Lost(Npc("000A01"), new Rep([BoxA]), new Rep([BoxB])).Build();
        var j = AccessJoinStep.Make(NpcFile(npc), PlayerFile(null, AccessProgramState.Skipped) with { Why = "skipped" }, []).Join;
        var w = Assert.Single(j.Warnings);
        Assert.Equal([[BoxA.Identity], [BoxB.Identity]], w.Alternatives.Select(a => a.Select(u => u.Identity).ToArray()).ToArray());
        Assert.Empty(j.Warnings.Single().Impacts.Single().AlsoNeeds);
    }

    [Fact]
    public void The_saved_join_reads_back_to_the_same_bytes_with_every_part_a_reader_needs()
    {
        var saved = Both();
        var direct = AccessJoin.Join(Receipt(NpcResult()) with { Arms = Config().Arms }, Receipt(PlayerResult()) with { Arms = Config().Arms }, []);
        string text = AccessJoinFile.Write(saved);
        Assert.Contains($"\"schemaVersion\": {AccessJoinFile.SchemaVersion}", text);
        Assert.Contains($"\"kind\": \"{AccessJoinFile.JoinKind}\"", text);
        var back = AccessJoinFile.Read(text);
        Assert.Null(back.Refusal);
        Assert.Equal(text, AccessJoinFile.Write(back.Saved!));

        var j = back.Saved!.Join;
        Assert.True(j.Verified);
        Assert.Equal(direct.Warnings.Select(Dump), j.Warnings.Select(Dump));
        Assert.Equal(direct.Rows.Select(r => r.Identity), j.Rows.Select(r => r.Identity));
        Assert.Equal(3, j.Warnings.Count);                                    // the wall; each box of the pair (13.110 ruling 1)
        Assert.All(j.Warnings.Where(w => w.Units.Any(u => u.Identity != Wall.Identity)), w => Assert.Single(Assert.Single(w.Impacts).AlsoNeeds));
        Assert.Equal((3, 4, 3, 1, 1), (j.Totals.Warnings, j.Totals.LostUses, j.Totals.NpcImpacts, j.Totals.PlayerImpacts, j.Totals.ListedUnderSeveral));
        Assert.Equal(1, j.Totals.NotAssessed[NotAssessedCode.NpcGapUnmeasured]);
        // every assessed use is in the file (13.116 ruling 3): the one not settled listed with its room and reason, the one
        // that keeps access counted, NPC and player apart; nothing assessed is absent
        Assert.Empty(j.NotLost);
        var open = Assert.Single(j.NotSettled);
        Assert.Equal(("000A05:Chairs.esp", "000C01:Chairs.esp"), (open.Use.Target, open.Cell));
        Assert.NotNull(open.Outcome.Reason);
        Assert.Equal((1, 0), (j.Totals.NpcAccessible, j.Totals.PlayerAccessible));
        Assert.Equal(5 + 1, j.Totals.LostUses + j.Totals.NpcAccessible + j.Totals.PlayerAccessible + j.NotSettled.Count + j.NotLost.Count);
        Assert.Equal(j.Totals.NotAssessed.Values.Sum(), j.NotSettled.Count);
        Assert.Equal(["npcs"], j.NpcCoverage.Select(c => c.Population));
        Assert.Empty(j.PlayerCoverage);
        // each impact names its room; a joint warning lists its choice as units, never only as text
        Assert.All(j.Warnings.SelectMany(w => w.Impacts), i => Assert.Equal("000C01:Chairs.esp", i.Cell));
        Assert.Equal(3, back.Saved.CombinedWarnings);
        Assert.Equal(["receipt-npc", "receipt-player"], back.Saved.Receipts.Select(r => r.ReceiptId));
        Assert.Equal(["aa", "bb"], back.Saved.Receipts.Select(r => r.ResultSha256));
        Assert.NotNull(j.NpcConfiguration);
        Assert.False(string.IsNullOrWhiteSpace(back.Saved.OtherChecksRows));
    }

    [Fact]
    public void The_saved_join_is_byte_identical_for_the_same_input_in_any_order_of_arrival()
    {
        OtherCheckRow[] rows = [new("route", "route-2", Blocks(Wall), null), new("route", "route-1", Blocks(Wall), null), new("record.navmesh-override", "o-1", null, "000D09:Strip.esp")];
        string a = AccessJoinFile.Write(AccessJoinStep.Make(NpcFile(NpcResult()), PlayerFile(PlayerResult()), rows));
        string b = AccessJoinFile.Write(AccessJoinStep.Make(NpcFile(NpcResult(reversed: true)), PlayerFile(PlayerResult()), rows.Reverse().ToArray()));
        Assert.Contains($"\"schemaVersion\": {AccessJoinFile.SchemaVersion}", a);
        Assert.Equal(a, b);
    }

    [Fact]
    public void Identities_are_read_exactly_as_written_and_never_sorted_or_rederived()
    {
        var node = JsonNode.Parse(AccessJoinFile.Write(Both()))!;
        var rows = node["join"]!["rows"]!.AsArray();
        Assert.True(rows.Count >= 2);
        string second = (string)rows[1]!["identity"]!;
        var first = rows[0]!.DeepClone();
        rows[0] = rows[1]!.DeepClone();
        rows[1] = first;
        rows[0]!["identity"] = "NPC-ACCESS|sit|written as built|npc-in-room|not re-derived";
        var back = AccessJoinFile.Read(node.ToJsonString());
        Assert.Null(back.Refusal);
        Assert.Equal("NPC-ACCESS|sit|written as built|npc-in-room|not re-derived", back.Saved!.Join.Rows[0].Identity);
        Assert.Equal((string)first["identity"]!, back.Saved.Join.Rows[1].Identity);
        Assert.NotEqual(second, back.Saved.Join.Rows[0].Identity);
    }

    /// <summary>A property written twice is damage, and looking it up stops nothing: in the file itself, in an earlier scan's and in a recheck.</summary>
    [Fact]
    public void A_property_written_twice_is_damage_and_stops_nothing()
    {
        string Twice(string t) => $"{{ \"schemaVersion\": {AccessJoinFile.SchemaVersion}," + t[(t.IndexOf('{') + 1)..];
        AccessJoinRead? twice = null; (AccessRecheckSaved? Saved, string? Refusal)? against = null; bool other = true;
        Assert.Null(Record.Exception(() => twice = AccessJoinFile.Read(Twice(Earlier())))); Assert.Equal((null, AccessJoinFile.Damaged), (twice!.Saved, twice.Refusal));
        Assert.Null(Record.Exception(() => { var a = AccessJoinStep.Recheck(Twice(Earlier()), NpcFile(NpcResult()), PlayerFile(PlayerResult())); against = (a.Saved, a.Refusal); })); Assert.Equal((null, AccessJoinFile.Damaged), against);
        Assert.Null(Record.Exception(() => other = AccessJoinFile.ReadRecheck("{ \"kind\": \"" + AccessJoinFile.RecheckKind + $"\", \"schemaVersion\": {AccessJoinFile.SchemaVersion}, \"schemaVersion\": {AccessJoinFile.SchemaVersion} }}") is not null)); Assert.False(other);
    }

    [Fact]
    public void A_join_or_recheck_from_before_the_per_start_door_reasons_requires_a_fresh_scan()
    {
        var joined = Both();
        var compared = Recheck(NpcResult(wallGone: true), PlayerResult());
        Assert.NotNull(AccessJoinFile.Read(AccessJoinFile.Write(joined)).Saved);
        Assert.NotNull(AccessJoinFile.ReadRecheck(AccessJoinFile.WriteRecheck(compared)));

        string old = AccessJoinFile.Write(joined with { SchemaVersion = 9 });
        Assert.Equal(OtherVersion, AccessJoinFile.Read(old).Refusal);
        Assert.Equal(OtherVersion, AccessJoinStep.Recheck(old, NpcFile(NpcResult()), PlayerFile(PlayerResult())).Refusal);
        Assert.Null(AccessJoinFile.ReadRecheck(AccessJoinFile.WriteRecheck(compared with { SchemaVersion = 9 })));
    }

    [Fact]
    public void An_unreadable_cut_short_or_other_version_file_is_refused_with_one_sentence_saying_what_to_do()
    {
        string text = AccessJoinFile.Write(Both());
        Assert.Contains($"\"schemaVersion\": {AccessJoinFile.SchemaVersion}", text);
        JsonNode With(Action<JsonObject> change) { var n = JsonNode.Parse(text)!.AsObject(); change(n); return n; }
        var cases = new (string Text, string Want)[]
        {
            ("this is not JSON", AccessJoinFile.NotJson),
            (text[..(text.Length / 2)], AccessJoinFile.CutShort),
            ("", AccessJoinFile.CutShort),
            (With(n => n["schemaVersion"] = AccessJoinFile.SchemaVersion - 1).ToJsonString(), OtherVersion), (With(n => n["schemaVersion"] = AccessJoinFile.SchemaVersion + 1).ToJsonString(), OtherVersion),
            (With(n => n.Remove("schemaVersion")).ToJsonString(), AccessJoinFile.NotThisKind), (With(n => n["schemaVersion"] = false).ToJsonString(), AccessJoinFile.NotThisKind),
            (With(n => n["schemaVersion"] = "broken").ToJsonString(), AccessJoinFile.NotThisKind), (With(n => n["schemaVersion"] = 2.5).ToJsonString(), AccessJoinFile.NotThisKind),
            (With(n => n["kind"] = "NPC-ACCESS").ToJsonString(), AccessJoinFile.NotThisKind),
            ("[1, 2]", AccessJoinFile.NotThisKind),
            (With(n => n["join"] = 5).ToJsonString(), AccessJoinFile.Damaged),
        };
        foreach (var (t, want) in cases)
        {
            var r = AccessJoinFile.Read(t);
            Assert.Null(r.Saved);
            Assert.Equal(want, r.Refusal);
            Assert.DoesNotContain('\n', r.Refusal);
        }
        // an earlier scan of another format is refused with the same sentence, and nothing of it is answered
        var before = JsonNode.Parse(Earlier())!; before["schemaVersion"] = AccessJoinFile.SchemaVersion - 1;
        var asked = AccessJoinStep.Recheck(before.ToJsonString(), NpcFile(NpcResult()), PlayerFile(PlayerResult()));
        Assert.Equal((null, OtherVersion), (asked.Saved, asked.Refusal));
        string missing = Path.Combine(Path.GetTempPath(), "skywright-no-such-dir-" + Guid.NewGuid().ToString("N"), "access-join.json");
        var none = AccessJoinFile.ReadFile(missing);
        Assert.Null(none.Saved);
        Assert.StartsWith($"The saved access findings file {missing} could not be opened (", none.Refusal);
    }

    [Fact]
    public void The_totals_check_finds_every_total_that_does_not_equal_the_rows()
    {
        var saved = Both();
        Assert.Null(AccessJoinFile.TotalsDisagreement(saved));
        var t = saved.Join.Totals;
        var bad = new[]
        {
            t with { Warnings = t.Warnings + 1 }, t with { LostUses = t.LostUses - 1 }, t with { NpcImpacts = 0 }, t with { PlayerImpacts = 5 },
            t with { ListedUnderSeveral = 9 }, t with { InsideOneMod = 1 }, t with { NotAssessed = new Dictionary<NotAssessedCode, int>() },
            t with { HostedElsewhere = 1 }, t with { NpcAccessible = -1 }, t with { PlayerImpacts = null }, t with { PlayerAccessible = null },
        };
        foreach (var x in bad)
            Assert.NotNull(AccessJoinFile.TotalsDisagreement(saved with { Join = saved.Join with { Totals = x } }));
        Assert.NotNull(AccessJoinFile.TotalsDisagreement(saved with { CombinedWarnings = 2 }));
    }

    [Fact]
    public void A_common_unit_its_choice_and_a_pair_both_needed_read_the_same_joined_in_one_check_and_reloaded()
    {
        // codex 18:20 (d) and Ag4: the box and the doors, a chair the doors alone repair, and two boxes both needed
        RepairUnit box = Ref("000B11", "Box.esp"), north = Ref("000E01", "Doors.esp"), south = Ref("000E02", "Doors.esp");
        var npc = new ResultBuilder(AccessCheckKind.NpcAccess, Config())
            .Lost(Npc("000A01"), new Rep([box, north]), new Rep([box, south])).Lost(Npc("000A02"), R(north), R(south))
            .Lost(Npc("000A03"), new Rep([BoxA, BoxB], Needed: [BoxA, BoxB])).Build();
        var player = new ResultBuilder(AccessCheckKind.PlayerAccess, Config()).Lost(Player("000A01"), new Rep([box, north]), new Rep([box, south])).Build();
        var cases = new (AccessJoinSaved Saved, AccessCheckResult[] Results)[]
        {
            (AccessJoinStep.Make(NpcFile(npc), PlayerFile(player), []), [npc, player]),
            (AccessJoinStep.Make(NpcFile(npc), PlayerFile(null, AccessProgramState.Absent) with { Why = "The player check left no result." }, []), [npc]),
        };
        foreach (var (saved, results) in cases)
        {
            string text = AccessJoinFile.Write(saved);
            Assert.Contains($"\"schemaVersion\": {AccessJoinFile.SchemaVersion}", text);
            var back = AccessJoinFile.Read(text).Saved!;
            Assert.Equal(text, AccessJoinFile.Write(back));
            Assert.Equal(AccessCauses.Findings(results).Findings.Select(Dump), back.Join.Warnings.Select(Dump));
            Assert.Equal(4, back.Join.Warnings.Count);
            var doors = back.Join.Warnings.Single(w => w.Shape == FindingShape.Alternatives);
            Assert.Equal(results.Length == 2 ? 3 : 2, doors.Impacts.Count);
            var a = back.Join.Warnings.Single(w => w.Units.Any(u => u.Identity == BoxA.Identity));
            var b = back.Join.Warnings.Single(w => w.Units.Any(u => u.Identity == BoxB.Identity));
            Assert.Equal([b.FindingId], Assert.Single(a.Impacts).AlsoNeedsFindings);
            Assert.Equal([a.FindingId], Assert.Single(b.Impacts).AlsoNeedsFindings);
        }
    }

    // ---- item 3: the join as the bundle step ----------------------------------------------------------------------------

    [Theory]
    [InlineData(AccessProgramState.Skipped)] [InlineData(AccessProgramState.Stopped)] [InlineData(AccessProgramState.Stale)]
    [InlineData(AccessProgramState.Absent)] [InlineData(AccessProgramState.Failed)]
    public void A_check_that_did_not_run_cleanly_leaves_the_others_impacts_in_a_view_of_one_check_only_and_no_combined_count(AccessProgramState state)
    {
        var npcOut = AccessJoinStep.Make(NpcFile(NpcResult(), state) with { Why = "The NPC check was stopped." }, PlayerFile(PlayerResult()), []);
        var playerOut = AccessJoinStep.Make(NpcFile(NpcResult()), PlayerFile(null, state) with { Why = "The player check was stopped." }, []);
        foreach (var (s, ran, why) in new[] { (npcOut, 1, "The NPC check was stopped."), (playerOut, 0, "The player check was stopped.") })
        {
            Assert.False(s.Join.Verified);
            Assert.Contains(AccessJoin.OneCheckOnly, s.Join.View);
            Assert.Null(s.CombinedWarnings);
            Assert.Equal("findings in this check", s.CountLabel);
            Assert.Equal(state, s.Receipts[1 - ran].State);
            Assert.Equal(why, s.Receipts[1 - ran].Why);
            Assert.Equal(AccessProgramState.Ran, s.Receipts[ran].State);
        }
        Assert.Equal((null, 1), (npcOut.Join.Totals.NpcImpacts, npcOut.Join.Totals.PlayerImpacts));
        Assert.Equal((3, null), (playerOut.Join.Totals.NpcImpacts, playerOut.Join.Totals.PlayerImpacts));
        Assert.Null(AccessJoinFile.TotalsDisagreement(npcOut));
        Assert.Null(AccessJoinFile.TotalsDisagreement(playerOut));
    }

    [Theory]
    [InlineData("access-model-33")] [InlineData("access-model-34")] [InlineData("access-model-35")]
    [InlineData("access-model-36")] [InlineData("access-model-37")] [InlineData("access-model-38")]
    [InlineData("access-model-32")]
    [InlineData("another-model")]
    [InlineData(null)]
    [InlineData("")]
    public void Packaging_a_scan_again_cannot_turn_an_old_or_unidentified_NPC_result_into_a_current_one(string? version)
    {
        var player = PlayerFile(PlayerResult());
        var current = NpcFile(NpcResult(wallGone: true));
        var fresh = AccessJoinStep.Make(current, player, []);
        Assert.True(fresh.Join.Verified);
        Assert.NotNull(AccessEarlierResult.Of(current.ResultText!).Result);
        var before = Both();
        var earlier = AccessJoinFile.Write(before);
        var measured = AccessJoinStep.Recheck(earlier, current, player).Saved!.Recheck;
        var npc = before.Join.Rows.Where(r => r.Use.Kind == AccessCheckKind.NpcAccess).ToList();
        Assert.Contains(npc, r => measured.Rows[r.Identity].Use == UseStatus.WorksAgain);

        // The identical result, with just the version changed or removed. The wall is gone in these bytes too.
        var json = JsonNode.Parse(current.ResultText!)!;
        var config = json["configuration"]!.AsObject();
        if (version is null) Assert.True(config.Remove("modelVersion"));
        else config["modelVersion"] = version;
        var file = current with { ResultText = json.ToJsonString() };
        var saved = AccessJoinStep.Make(file, player, []);
        var held = saved.Receipts[0];
        bool missing = string.IsNullOrEmpty(version);
        Assert.Equal(missing ? "This scan did not record which version of the NPC check it used, so scan the same mods again."
                             : "This scan used a different version of the NPC check, so scan the same mods again.", held.Why);
        Assert.NotEqual(AccessProgramState.Ran, held.State);
        Assert.Equal((version ?? "", current.ResultPath, current.ResultSha256), (held.EvidenceVersion, held.ResultPath, held.ResultSha256));
        Assert.Equal((null, 1), (saved.Join.Totals.NpcImpacts, saved.Join.Totals.PlayerImpacts));
        Assert.Null(saved.CombinedWarnings);
        Assert.Null(saved.Join.NpcConfiguration);
        Assert.Empty(saved.Join.NpcCoverage);
        Assert.Equal(AccessCheckKind.PlayerAccess, Assert.Single(saved.Join.Checks));
        Assert.Equal(AccessCheckKind.PlayerAccess, Assert.Single(saved.Join.Rows).Use.Kind);
        Assert.Null(AccessJoinFile.TotalsDisagreement(saved));
        Assert.Equal(held, AccessJoinFile.Read(AccessJoinFile.Write(saved)).Saved!.Receipts[0]);

        var later = AccessJoinStep.Recheck(earlier, file, player).Saved!;
        Assert.Equal(held, later.Receipts[0]);
        Assert.NotNull(later.Recheck.Refusal);
        Assert.All(npc, r => Assert.Equal((CauseStatus.NotMeasured, UseStatus.NotMeasured),
            (later.Recheck.Rows[r.Identity].Cause, later.Recheck.Rows[r.Identity].Use)));
        Assert.DoesNotContain(later.Recheck.Warnings, w => w.Cleared);
        var other = Assert.Single(before.Join.Rows, r => r.Use.Kind == AccessCheckKind.PlayerAccess);
        Assert.Equal(CauseStatus.StillBlocks, later.Recheck.Rows[other.Identity].Cause);

        // Nor is this a scan with zero warnings that can be the basis of a later comparison.
        string why = missing ? "The earlier scan did not record which version of the NPC check it used, so scan that load order again before comparing its warnings."
                             : "The earlier scan used a different version of the NPC check, so scan that load order again before comparing its warnings.";
        var raw = AccessEarlierResult.Of(file.ResultText!);
        Assert.Null(raw.Result);
        Assert.Equal(why, raw.Why);
        var off = PlayerFile(null, AccessProgramState.Skipped);
        var alone = AccessJoinStep.Make(file, off, []);
        Assert.Null(alone.Join.Totals.NpcImpacts);
        Assert.Empty(alone.Join.Checks);
        Assert.Empty(alone.Join.KeepsAccess);
        Assert.Empty(alone.Join.ClearInRoom ?? []);
        Assert.Empty(alone.Join.Warnings);
        Assert.Equal(why, AccessJoinStep.Recheck(AccessJoinFile.Write(alone), current, off).Refusal);
    }

    [Fact]
    public void A_result_that_ran_but_left_no_file_or_an_unreadable_one_is_stated_and_never_read_as_no_loss()
    {
        var absent = AccessJoinStep.Make(NpcFile(null), PlayerFile(PlayerResult()), []);
        Assert.Equal(AccessProgramState.Absent, absent.Receipts[0].State);
        Assert.Equal("The NPC check left no result file, so its uses are not in this view.", absent.Receipts[0].Why);
        Assert.Contains(AccessJoin.OneCheckOnly, absent.Join.View);

        var broken = AccessJoinStep.Make(NpcFile(NpcResult()) with { ResultText = "{ \"kind\": \"NpcAccess\", \"uses\": [" }, PlayerFile(PlayerResult()), []);
        Assert.Equal(AccessProgramState.Failed, broken.Receipts[0].State);
        Assert.Equal("The NPC check's result file evidence/npc/npc-access.json could not be read as an access result, so its uses are not in this view.", broken.Receipts[0].Why);
        Assert.Null(broken.CombinedWarnings);
        Assert.Null(broken.Join.Totals.NpcImpacts);

        var neither = AccessJoinStep.Make(NpcFile(null, AccessProgramState.Skipped) with { Why = "a" }, PlayerFile(null, AccessProgramState.Absent) with { Why = "b" }, []);
        Assert.Empty(neither.Join.Warnings);
        Assert.Null(neither.CombinedWarnings);
        Assert.StartsWith("Neither access check is in this view", neither.Join.View);
    }

    [Theory]
    [InlineData("setup")]
    [InlineData("calibrationSha256")]
    [InlineData("markerTableSha256")]
    [InlineData("shapes")]
    [InlineData("notAssessed")]
    public void A_current_version_does_not_make_a_damaged_NPC_result_usable(string missing)
    {
        var file = NpcFile(NpcResult(wallGone: true));
        var json = JsonNode.Parse(file.ResultText!)!;
        Assert.True((missing == "notAssessed" ? json["coverage"]![0]! : json["configuration"]!).AsObject().Remove(missing));
        var broken = file with { ResultText = json.ToJsonString() };
        var player = PlayerFile(PlayerResult());
        var saved = AccessJoinStep.Make(broken, player, []);
        Assert.Equal(AccessProgramState.Failed, saved.Receipts[0].State);
        Assert.Contains("could not be read as an access result", saved.Receipts[0].Why);
        Assert.Equal((null, 1), (saved.Join.Totals.NpcImpacts, saved.Join.Totals.PlayerImpacts));
        Assert.Equal(saved.Receipts[0], AccessJoinFile.Read(AccessJoinFile.Write(saved)).Saved!.Receipts[0]);
        Assert.Null(AccessEarlierResult.Of(broken.ResultText!).Result);
        var later = AccessJoinStep.Recheck(Earlier(), broken, player).Saved!.Recheck;
        Assert.DoesNotContain(later.Warnings, w => w.Cleared);
        Assert.DoesNotContain(later.Rows.Values, row => row.Use == UseStatus.WorksAgain);
    }

    [Fact]
    public void A_file_that_is_not_the_checks_own_whole_result_is_stated_as_failed_and_never_read_as_no_loss()
    {
        string notWhole = "The NPC check's result file evidence/npc/npc-access.json could not be read as an access result, so its uses are not in this view.";
        foreach (var (text, why) in new[]
        {
            ("{}", notWhole),
            ("{ \"kind\": \"NpcAccess\", \"implemented\": true }", notWhole),
            (AccessJson.Write(NpcResult() with { Implemented = false }), notWhole),
            (AccessJson.Write(PlayerResult()), "The NPC check's result file evidence/npc/npc-access.json holds the player check's result, so the NPC check's uses are not in this view."),
        })
        {
            var s = AccessJoinStep.Make(NpcFile(NpcResult()) with { ResultText = text }, PlayerFile(PlayerResult()), []);
            Assert.Equal((AccessProgramState.Failed, why), (s.Receipts[0].State, s.Receipts[0].Why));
            Assert.Contains(AccessJoin.OneCheckOnly, s.Join.View);
            Assert.Equal((1, (int?)null), (s.Join.Totals.LostUses, s.CombinedWarnings));
        }
    }

    [Fact]
    public void A_view_of_neither_check_is_labelled_as_no_count()
    {
        var s = AccessJoinStep.Make(NpcFile(null), PlayerFile(null, AccessProgramState.Stopped) with { Why = "stopped" }, []);
        Assert.Equal(AccessJoinFile.NoResultLabel, s.CountLabel);
    }

    [Fact]
    public void A_recheck_of_a_result_that_names_no_configuration_or_of_a_join_that_was_refused_is_refused()
    {
        // a later result without a configuration identity is not compared as if it were the same one
        var r = Recheck(NpcResult(wallGone: true) with { Configuration = null }, PlayerResult());
        Assert.StartsWith("The later NPC result does not name the configuration it ran on.", r.Recheck.Refusal?.Text);
        Assert.All(r.Recheck.Rows.Where(x => x.Key.StartsWith("NpcAccess", StringComparison.Ordinal) || x.Key.StartsWith("npc", StringComparison.OrdinalIgnoreCase)),
                   x => Assert.Equal(CauseStatus.NotMeasured, x.Value.Cause));
        Assert.DoesNotContain(r.Recheck.Warnings, w => w.Cleared);

        string refused = AccessJoinFile.Write(AccessJoinStep.Make(NpcFile(NpcResult()), PlayerFile(PlayerResult()) with { InputDigest = "inputs-2" }, []));
        var none = AccessJoinStep.Recheck(refused, NpcFile(NpcResult()), PlayerFile(PlayerResult()));
        Assert.Null(none.Saved);
        Assert.Equal(AccessJoinFile.EarlierNotJoined, none.Refusal);
    }

    [Fact]
    public void A_saved_file_whose_join_lacks_its_lists_is_refused_as_damaged()
    {
        var node = JsonNode.Parse(AccessJoinFile.Write(Both()))!;
        node["join"]!.AsObject().Remove("rows");
        Assert.Equal(AccessJoinFile.Damaged, AccessJoinFile.Read(node.ToJsonString()).Refusal);
    }

    [Fact]
    public void Two_results_that_ran_are_joined_only_when_both_name_what_they_measured_and_agree()
    {
        var noConfig = new ResultBuilder(AccessCheckKind.PlayerAccess, noConfiguration: true).Lost(Player("000A01"), R(Wall)).Build();
        var s = AccessJoinStep.Make(NpcFile(NpcResult()), PlayerFile(noConfig), []);
        Assert.False(s.Join.Verified);
        Assert.Empty(s.Join.Warnings);
        Assert.Equal("The player check's result names no configuration identity, so whether the two checks measured the same load orders, movement setup and version was not established.",
                     Assert.Single(s.Join.Refusals).Split(". ")[0] + ".");
        Assert.Equal("", s.Receipts[1].EvidenceVersion);

        var inputs = AccessJoinStep.Make(NpcFile(NpcResult()), PlayerFile(PlayerResult()) with { InputDigest = "inputs-2" }, []);
        Assert.StartsWith("The NPC check and the player check read other plugins or files.", Assert.Single(inputs.Join.Refusals));
        var calibration = AccessJoinStep.Make(NpcFile(NpcResult()), PlayerFile(PlayerResult()), []);
        Assert.True(calibration.Join.Verified);
        Assert.Equal(AccessPreviousState.OfArm(AccessArms.WithoutSelection).Key, calibration.Receipts[0].Baseline);
        Assert.Equal(AccessConfigurationIdentity.CurrentModelVersion, calibration.Receipts[1].EvidenceVersion);
    }

    // ---- item 5: the recheck against an earlier saved file --------------------------------------------------------------

    static string Earlier() => AccessJoinFile.Write(Both());

    static AccessRecheckSaved Recheck(AccessCheckResult? npc, AccessCheckResult? player, string? earlier = null)
    {
        var r = AccessJoinStep.Recheck(earlier ?? Earlier(), NpcFile(npc), PlayerFile(player));
        Assert.Null(r.Refusal);
        return r.Saved!;
    }

    [Fact]
    public void A_recheck_answers_every_earlier_row_and_warning_and_clears_a_warning_only_when_every_members_cause_is_cleared()
    {
        var earlier = AccessJoinFile.Read(Earlier()).Saved!;
        var r = Recheck(NpcResult(wallGone: true), PlayerResult());
        Assert.Equal(earlier.Join.Rows.Select(x => x.Identity).Order(StringComparer.Ordinal), r.Recheck.Rows.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(earlier.Join.Warnings.Select(w => w.FindingId), r.Recheck.Warnings.Select(w => w.FindingId));
        string Row(string target, AccessCheckKind kind) => earlier.Join.Rows.Single(x => x.Use.Target == target && x.Use.Kind == kind && x.Cause.Contains(Wall.FormKey)).Identity;
        Assert.Equal(new RowStatus(CauseStatus.Cleared, UseStatus.WorksAgain), r.Recheck.Rows[Row("000A01:Chairs.esp", AccessCheckKind.NpcAccess)]);
        // the player's use still meets the wall: its row still blocks, so the wall's warning is not cleared
        Assert.Equal(CauseStatus.StillBlocks, r.Recheck.Rows[Row("000A01:Chairs.esp", AccessCheckKind.PlayerAccess)].Cause);
        var wall = r.Recheck.Warnings.Single(w => earlier.Join.Warnings.Single(x => x.FindingId == w.FindingId).Units.Any(u => u.Identity == Wall.Identity));
        Assert.False(wall.Cleared);
        Assert.Equal((2, 1), (wall.UsesWorkAgain, wall.UsesStillOut));
        Assert.Equal(AccessJoinFile.RecheckKind, r.Kind);
        Assert.Equal(AccessJoinFile.WriteRecheck(r), AccessJoinFile.WriteRecheck(AccessJoinFile.ReadRecheck(AccessJoinFile.WriteRecheck(r))!));
    }

    [Fact]
    public void A_recheck_never_infers_a_repair_from_an_absent_row_or_an_absent_check()
    {
        // the later NPC result does not hold chair 000A01 at all; the player check left no result
        var later = new ResultBuilder(AccessCheckKind.NpcAccess, Config()).Lost(Npc("000A02"), new Rep([Wall], Restores: [Blocks(Wall)])).Build();
        var r = Recheck(later, null);
        var earlier = AccessJoinFile.Read(Earlier()).Saved!;
        foreach (var row in earlier.Join.Rows.Where(x => x.Use.Target == "000A01:Chairs.esp"))
            Assert.Equal(new RowStatus(CauseStatus.NotMeasured, UseStatus.NotMeasured), r.Recheck.Rows[row.Identity] with { UseWhy = null, LastFailingStep = null });
        Assert.DoesNotContain(r.Recheck.Warnings, w => w.Cleared);
        Assert.Equal(AccessProgramState.Absent, r.Receipts[1].State);
    }

    [Fact]
    public void A_recheck_takes_the_checks_own_answer_to_an_earlier_row()
    {
        var earlier = AccessJoinFile.Read(Earlier()).Saved!;
        var boxRow = earlier.Join.Rows.First(x => x.Cause.Contains(BoxA.FormKey));
        var answer = boxRow with { Status = new RowStatus(CauseStatus.Cleared, UseStatus.StillOutOfReach, "the box is gone and a crate stands there") };
        var r = Recheck(NpcResult(answers: [answer]), PlayerResult());
        Assert.Equal(answer.Status, r.Recheck.Rows[boxRow.Identity]);
    }

    /// <summary>One check's comparison refused, the other's made: the refused one's interactions are not listed, and what the other left open keeps its line.</summary>
    [Fact]
    public void Where_one_checks_comparison_is_refused_an_interaction_the_other_check_left_open_is_still_listed()
    {
        var open = new ResultBuilder(AccessCheckKind.PlayerAccess, Config()).NotAssessedAt(Player("000A01"), AccessStep.WalkingGroundAtUsePoint).Build();
        var r = Recheck(NpcResult(wallGone: true, calibration: "bbbb"), open).Recheck;
        Assert.NotNull(r.Refusal); Assert.NotEmpty(r.Members.Where(m => AccessIdentity.UseOf(m.Identity)!.StartsWith("npc", StringComparison.OrdinalIgnoreCase)));
        var kept = AccessObjects.Answered(r); Assert.NotEmpty(kept);
        Assert.Equal(r.Members.Where(m => !AccessIdentity.UseOf(m.Identity)!.StartsWith("npc", StringComparison.OrdinalIgnoreCase)), kept);
        Assert.All(kept, m => Assert.Equal(AccessMemberState.NotMeasured, m.State));
        Assert.Equal(r.Refusal.Text + " To compare the scans, scan the earlier load order again with this version of SkyWright.", AccessObjects.NotCompared(r));
        // which check that was belongs to the saved recheck: a file with the reason alone does not fit together
        Assert.Null(AccessJoinCheck.OwnDisagreement(r));
        Assert.Equal("the recheck does not say both why a check was not compared and which one", AccessJoinCheck.OwnDisagreement(r with { NotCompared = null }));
    }

    [Fact]
    public void A_recheck_across_configuration_identities_is_refused_with_its_sentence_and_answers_nothing_as_cleared()
    {
        var r = Recheck(NpcResult(wallGone: true, calibration: "bbbb"), PlayerResult(calibration: "bbbb"));
        var want = AccessConfigurationIdentity.RefuseComparison(Config(), Config("bbbb"))!;
        Assert.Equal(want, r.Recheck.Refusal);
        Assert.All(r.Recheck.Rows.Values, s => Assert.Equal(CauseStatus.NotMeasured, s.Cause));
        Assert.DoesNotContain(r.Recheck.Warnings, w => w.Cleared);

        var unreadable = AccessJoinStep.Recheck("not JSON at all", NpcFile(NpcResult()), PlayerFile(PlayerResult()));
        Assert.Null(unreadable.Saved);
        Assert.Equal(AccessJoinFile.NotJson, unreadable.Refusal);
    }

    [Fact]
    public void An_undo_returns_byte_identical_findings_and_a_recheck_against_them_clears_nothing()
    {
        string before = Earlier();
        string changed = AccessJoinFile.Write(AccessJoinStep.Make(NpcFile(NpcResult(wallGone: true)), PlayerFile(PlayerResult()), []));
        string undone = AccessJoinFile.Write(AccessJoinStep.Make(NpcFile(NpcResult()), PlayerFile(PlayerResult()), []));
        Assert.Contains($"\"schemaVersion\": {AccessJoinFile.SchemaVersion}", before);
        Assert.NotEqual(before, changed);
        Assert.Equal(before, undone);
        var r = Recheck(NpcResult(), PlayerResult(), before);
        Assert.All(r.Recheck.Rows.Values, s => Assert.Equal(CauseStatus.StillBlocks, s.Cause));
        Assert.DoesNotContain(r.Recheck.Warnings, w => w.Cleared);
    }

    /// <summary>A reason for no comparison is said as it was given, also one this version has no sentence for: it is never turned into a fault of reading a file. What the reader says of a file it could not read has its own sentence.</summary>
    [Fact]
    public void A_reason_not_known_to_this_version_is_shown_as_it_was_given()
    {
        foreach (string given in new[] { "The two scans were made on two computers.", "Two NPC results in the saved access findings file use different units.", AccessCheckResult.ComparisonContradictsItself, AccessJoinFile.EarlierNoNpcCheck, AccessJoinFile.EarlierChanged("X:/a") })
            Assert.Equal(given, AccessJoinFile.NotCompared(given));
        Assert.Equal((AccessJoinFile.EarlierApart, AccessJoinFile.EarlierOtherVersion), (AccessJoinFile.NotCompared(AccessJoinFile.EarlierNotJoined), AccessJoinFile.NotCompared(AccessJoinFile.OtherVersion)));
        foreach (string? unread in new[] { null, "", AccessJoinFile.CutShort, AccessJoinFile.NotJson, AccessJoinFile.NotThisKind, AccessJoinFile.Damaged, AccessJoinFile.CannotOpen("X:/a", "it does not exist"), AccessJoinFile.Read("{}").Refusal,
                     "Interaction 2 of the 3 not settled in the saved access findings file gives no reason, so nothing in the file is read; make the bundle again to write it.",
                     "The NPC check's counts of interactions not settled are missing from the saved access findings file, so nothing in the file is read; make the bundle again to write it.",
                     "The joined access file counts 1 interactions not settled for the reason NpcOnlyCreatures and lists at least 2, so its counts are wrong; run the scan again." })
            Assert.Equal(AccessJoinFile.EarlierUnread, AccessJoinFile.NotCompared(unread));
    }
}

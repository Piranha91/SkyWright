using System.Text.Json.Nodes;
using SkyWright.Engine;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The ordinary case: the NPC check ran and the bundle holds nothing of the player check, no plan row, no receipt
/// and no result. The bundle opens, counts, filters, is decided, undone, reopened and rechecked on the NPC result alone, says
/// in one sentence which check did not run and why, and says nothing of what the player can reach.</summary>
public sealed class AccessOneCheckTests : IDisposable
{
    const string I = "C:/Instance", P = "Default";
    readonly string _dir = Path.Combine(Path.GetTempPath(), "access-one-check-" + Guid.NewGuid().ToString("N"));
    DecisionStore Store() => new(Path.Combine(_dir, DecisionStore.FileName));
    static readonly DateTimeOffset When = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
    static readonly HashSet<string> Nothing = [];

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    /// <summary>A scan of a version without the player check: its plan and receipts name the NPC check only.</summary>
    static FindingsBundle NpcBundle(AccessJoinSaved saved)
    {
        var f = AccessSaved.Bundle(AccessJoinFile.Write(saved));
        var path = Path.Combine(f.Dir, "plan.json");
        var plan = JsonNode.Parse(File.ReadAllText(path))!;
        var checks = plan["checks"]!.AsArray();
        checks.Remove(checks.Single(c => (string?)c!["checkId"] == AccessKinds.PlayerCheckId));
        File.WriteAllText(path, plan.ToJsonString());
        File.Delete(Directory.EnumerateFiles(Path.Combine(f.Dir, "receipts"), AccessKinds.PlayerCheckId + "__*").Single());
        return f;
    }

    static BundleConflicts Opened() { using var f = NpcBundle(AccessSaved.NpcOnly()); return AccessSaved.Open(f).In(ReportMode.LoadOrder); }

    [Fact]
    public void The_bundle_opens_and_its_totals_are_the_NPC_checks_alone()
    {
        var b = Opened();
        var v = b.Access!;
        Assert.Equal((AccessBanner.OneCheckOnly, 3, 4), (v.Banner, v.Warnings.Count, v.Warnings.Sum(w => w.Impacts.Count)));
        Assert.Equal([AccessKinds.NpcCheckId], b.Checks.Where(c => AccessRows.IsAccessCheck(c.CheckId)).Select(c => c.CheckId));
        var c = AccessTally.Of(v)!;
        // four listed interactions, one of them under both boxes and counted once
        Assert.Equal((3, 3, 3, (int?)null), (c.Warnings, c.Interactions, c.Npc!.Value, c.Player));
        var t = Launcher.ClashCounts(b.Checks.Where(x => AccessRows.IsAccessCheck(x.CheckId)), null, v);
        Assert.Equal((3, 3, 0, 0), (t.Total, t.Per[AccessKinds.NpcCheckId], t.SharedAccess, t.HostedAccess));
        Assert.False(t.Per.ContainsKey(AccessKinds.PlayerCheckId));             // no line, so no zero
        var player = AccessTally.PerCheck(v).Single(l => l.Kind == AccessCheckKind.PlayerAccess);
        Assert.Equal((null, AccessSaved.PlayerSkipped), (player.Warnings, player.NoNumber));
    }

    [Fact]
    public void Its_lines_name_the_missing_check_once_with_why_and_claim_nothing_about_the_player()
    {
        var v = Opened().Access!;
        var lines = AccessLines.Of(v, Nothing);
        Assert.Equal([AccessLines.Heading, AccessSaved.PlayerSkipped, v.Words!.Warnings], lines.Take(3).Select(l => l.Text));
        var aboutPlayer = lines.Select(l => l.Text).Where(t => t.Contains("player", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.Equal([AccessSaved.PlayerSkipped, v.Words.Warnings, v.Words.KeepAccess], aboutPlayer);
        Assert.EndsWith("the player check did not run.", v.Words.KeepAccess);
        Assert.Contains("the player check did not run.", v.Words.Warnings);
        Assert.All(aboutPlayer, t => Assert.DoesNotContain("0 ", t));
    }

    [Fact]
    public void A_room_or_check_filter_counts_the_NPC_interactions_and_gives_the_player_no_number()
    {
        var v = Opened().Access!;
        var room = AccessTally.Filter(v, v.Warnings[0].Impacts[0].Cell, null);
        Assert.Equal((3, 3), (room.Warnings.Count, room.Counts!.Interactions));
        Assert.Null(room.Counts.Player);
        var npc = AccessTally.Filter(v, null, AccessKinds.NpcCheckId);
        Assert.Equal((3, 3, 0), (npc.Counts!.Warnings, npc.Counts.Interactions, npc.Counts.OutsideFilter));
        Assert.Null(npc.Counts.Player);
        Assert.Empty(AccessTally.Filter(v, "00FFFF:Elsewhere.esp", null).Warnings);
    }

    [Fact]
    public void A_warning_is_decided_undone_and_reopened_without_a_player_result()
    {
        var w = Opened().Access!.Warnings.Single(x => x.Impacts.Count == 2);
        Assert.Equal(2, AccessWarningDecisions.Decide(Store(), I, P, w, "intentional", "", When));
        var again = Opened().Access!.Warnings.Single(x => x.FindingId == w.FindingId);   // the bundle opened again, the store read again
        var s = AccessWarningDecisions.StandingOf(Store(), I, P, again);
        Assert.Equal((Standing.Applies, "intentional", 2, 2), (s.Standing, s.Verdict, s.Decided, s.Members));
        Assert.Equal(2, AccessWarningDecisions.Undo(Store(), I, P, again));
        Assert.Empty(Store().All);
        Assert.Equal(Standing.Undecided, AccessWarningDecisions.StandingOf(Store(), I, P, again).Standing);
    }

    [Fact]
    public void A_later_player_member_leaves_the_NPC_decision_standing_and_asks_only_about_itself()
    {
        var w = Opened().Access!.Warnings.Single(x => x.Impacts.Count == 2);
        AccessWarningDecisions.Decide(Store(), I, P, w, "intentional", "", When);
        var both = AccessRows.Of(AccessSaved.Both()).Warnings.Single(x => x.Impacts.Any(i => i.Who == ActorClass.Player));
        var s = AccessWarningDecisions.StandingOf(Store(), I, P, both);
        Assert.Equal((Standing.Reconsider, 2, 3), (s.Standing, s.Decided, s.Members));
        Assert.Equal(AccessCheckKind.PlayerAccess, Assert.Single(s.New).Kind);
    }

    [Fact]
    public void A_recheck_answers_the_NPC_interactions_without_a_player_result()
    {
        var npcOnly = AccessSaved.NpcOnly();
        var recheck = AccessJoinStep.Recheck(AccessJoinFile.Write(npcOnly), AccessSaved.File(AccessCheckKind.NpcAccess, AccessSaved.NpcResultWithoutTheWall()),
            AccessSaved.NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, AccessSaved.PlayerSkipped)).Saved!;
        using var f = NpcBundle(npcOnly);
        File.WriteAllText(Path.Combine(f.Dir, AccessRows.RecheckRel), AccessJoinFile.WriteRecheck(recheck));
        var r = AccessSaved.Open(f).Access!.Recheck!;
        Assert.Null(r.Refusal);
        Assert.Equal([AccessMemberState.ClearAgain, AccessMemberState.StillBlocked, AccessMemberState.StillBlocked, AccessMemberState.NotMeasured], r.Members.Select(m => m.State).Order());
        Assert.All(r.Members, m => Assert.DoesNotContain("player", m.Words, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_joined_file_with_no_receipt_of_the_player_check_opens_and_the_view_says_it_is_not_there()
    {
        var saved = AccessSaved.NpcOnly();
        using var f = NpcBundle(saved with { Receipts = saved.Receipts.Where(x => x.Kind == AccessCheckKind.NpcAccess).ToList() });
        var v = AccessSaved.Open(f).Access!;
        Assert.Equal([new AccessAbsentCheck(AccessCheckKind.PlayerAccess, AccessProgramState.Absent, null)], v.NotInView);
        Assert.Equal((3, 3), (AccessTally.Of(v)!.Warnings, AccessTally.Of(v)!.Interactions));
        Assert.Equal(v.Reason, AccessTally.PerCheck(v).Single(l => l.Kind == AccessCheckKind.PlayerAccess).NoNumber);
        Assert.Contains(AccessLines.Of(v, Nothing), l => l.Text == v.Reason);
    }
}

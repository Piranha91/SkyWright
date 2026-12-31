using System.Text.RegularExpressions;
using System.Windows.Controls;
using SkyWright.Engine;
using Workbench;
using Xunit;
using SkyWright.Engine.Tests.Access.Findings;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace WorkbenchTests;

/// <summary>The access section of the "In the world" list prints the joined file's sentences and composes none (plan 13.116
/// ruling 1).</summary>
[Collection("Shell")]
public class AccessLinesTests
{
    static readonly HashSet<string> Nothing = [];

    /// <summary>Every sentence the saved join and recheck hold, and the engine's own count sentence.</summary>
    static HashSet<string> Sentences(AccessJoinResult j, AccessRecheckResult? r = null)
    {
        var all = new HashSet<string>(StringComparer.Ordinal) { j.View };
        if (AccessCounting.Of(j) is { } c) all.Add(AccessWords.Counts(c));
        foreach (var w in j.Warnings)
        {
            all.UnionWith([w.Words!.Title, w.Words.Repair, .. w.Words.Notes]);
            foreach (var i in w.Impacts) all.UnionWith([i.Words!.Now, i.Words.Repair, .. i.Words.Notes]);
        }
        foreach (var x in j.Rows.Where(x => x.Words is not null)) all.UnionWith([x.Words!.Now, x.Words.Repair, .. x.Words.Notes]);
        all.UnionWith(AccessObjects.NotLost(j, AccessNames.None).Values);
        all.UnionWith(j.NotSettledGroups.Select(g => g.Words.Text));
        all.UnionWith(j.NotSettledGroups.Select(g => AccessObjects.NotSettled(j, g, AccessNames.None)!));
        if (j.Words is { } v) all.UnionWith([v.Warnings, v.KeepAccess, v.NotSettled]);
        foreach (var one in j.CheckViews) all.UnionWith(Sentences(one));
        if (r is not null) all.UnionWith([.. r.Warnings.Select(w => w.Words), .. r.Members.Select(m => AccessObjects.Rechecked(m, AccessNames.None))]);
        return all;
    }

    [Theory]
    [InlineData("both"), InlineData("npc"), InlineData("refused"), InlineData("recheck")]
    public void Every_line_is_a_sentence_of_the_joined_file(string what)
    {
        var saved = what switch { "npc" => AccessSaved.NpcOnly(), "refused" => AccessSaved.OtherInputs(), _ => AccessSaved.Both() };
        var recheck = what == "recheck" ? AccessSaved.Recheck().Recheck : null;
        var lines = AccessLines.Of(AccessRows.Of(saved) with { Recheck = recheck }, Nothing);
        var known = Sentences(saved.Join, recheck);
        known.UnionWith(saved.Receipts.Select(x => x.Why).OfType<string>());
        known.UnionWith([AccessLines.Heading, AccessLines.ShowAll]);
        // the fixture's objects have no name in the game, so each interaction's sentence, which calls the object by its plugin, is followed by the object's own reference, without the plugin again
        static string Line(AccessImpact i) { Assert.Contains($"an object from {i.Use.Target[7..]}", i.Words!.Now); return $"{i.Words.Now} (reference 00{i.Use.Target[..6]})"; }
        known.UnionWith(saved.Join.CheckViews.Append(saved.Join).SelectMany(j => j.Warnings).SelectMany(w => w.Impacts).Select(Line));
        Assert.Empty(lines.Select(l => l.Text).Where(t => !known.Contains(t)));
        // and what a modder must see is there: each warning's title and repair, each interaction, the count, what is not settled
        var shown = lines.Select(l => l.Text).ToHashSet(StringComparer.Ordinal);
        foreach (var j in saved.Join.CheckViews.Count > 0 ? saved.Join.CheckViews : [saved.Join])
        {
            Assert.NotEmpty(j.Warnings);
            foreach (var w in j.Warnings)
            {
                Assert.Contains(w.Words!.Title, shown);
                Assert.Contains(w.Words.Repair, shown);
                Assert.All(w.Impacts, i => Assert.Contains(lines, l => l.Text == Line(i) && l.Target == i.Use.Target && l.Cell == i.Cell));
            }
            Assert.Contains(j.Words!.Warnings, shown);
            Assert.All(j.NotSettledGroups, g => Assert.Contains(g.Words.Text, shown));
        }
        if (what == "npc") Assert.Contains(AccessSaved.PlayerSkipped, shown);
        if (recheck is not null) Assert.All(recheck.Members, m => Assert.Contains(AccessObjects.Rechecked(m, AccessNames.None), shown));
    }

    /// <summary>Two chairs of one name after a recheck: the app's lines hold no id in a sentence, and each chair's line ends with its own reference.</summary>
    [Fact]
    public void A_recheck_of_two_chairs_of_one_name_shows_each_with_its_reference()
    {
        var names = new AccessNames(new Dictionary<string, AccessNamed> { [AccessSaved.Hall] = new("Great Hall", null), ["000A01:Chairs.esp"] = new("Noble Chair", null), ["000A02:Chairs.esp"] = new("Noble Chair", null) });
        var player = AccessSaved.NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, AccessSaved.PlayerSkipped);
        AccessCheckFile Later(Func<ResultBuilder, ResultBuilder> of) => AccessSaved.File(AccessCheckKind.NpcAccess, of(new ResultBuilder(AccessCheckKind.NpcAccess, AccessSaved.Config())).Build());
        var saved = AccessJoinStep.Make(Later(b => b.Lost(ResultBuilder.Npc("000A01"), new Rep([AccessSaved.Wall])).Lost(ResultBuilder.Npc("000A02"), new Rep([AccessSaved.Wall]))), player, [], names);
        var later = AccessJoinStep.Recheck(AccessJoinFile.Write(saved), Later(b => b.Accessible(ResultBuilder.Npc("000A01"))), player, names: names).Saved!.Recheck;
        var view = AccessRows.Of(saved); int before = AccessLines.Of(view, Nothing).Count;
        Assert.Equal([
            "An object from Wall.esp may still block 1 of these 2 interactions. Of 2 interactions, 1 is clear again and 1 is not settled. "
              + "The later scan holds no result for Noble Chair in Great Hall, which does not show that its approach was cleared.",
            "NPCs can walk to Noble Chair in Great Hall again. (reference 00000A01 in Chairs.esp)",
            "The later scan holds no result for Noble Chair in Great Hall, which does not show that its approach was cleared. (reference 00000A02 in Chairs.esp)",
        ], AccessLines.Of(view with { Recheck = later }, Nothing).Skip(before).Select(l => l.Text));
    }

    /// <summary>Four chairs of one name behind the wall, all missing from the later scan, and two more of that name behind a box, one blocked and one clear: every chair has its own line, under the warning it belongs to, and the
    /// warning over the four says how many of them it does not name.</summary>
    [Fact]
    public void Every_chair_of_one_name_is_listed_under_its_own_warning_after_a_recheck()
    {
        var chairs = Enumerable.Range(1, 6).Select(i => ResultBuilder.Npc($"000A0{i}")).ToArray();
        var names = new AccessNames(chairs.Select(c => (c.Target, "Noble Chair")).Append((AccessSaved.Hall, "Great Hall")).ToDictionary(x => x.Item1, x => new AccessNamed(x.Item2, null)));
        var player = AccessSaved.NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, AccessSaved.PlayerSkipped);
        AccessCheckFile Later(Func<ResultBuilder, ResultBuilder> of) => AccessSaved.File(AccessCheckKind.NpcAccess, of(new ResultBuilder(AccessCheckKind.NpcAccess, AccessSaved.Config())).Build());
        var saved = AccessJoinStep.Make(Later(b => { for (int i = 0; i < 6; i++) b.Lost(chairs[i], new Rep([i < 4 ? AccessSaved.Wall : AccessSaved.BoxA])); return b; }), player, [], names);
        var recheck = AccessJoinFile.ReadRecheck(AccessJoinFile.WriteRecheck(AccessJoinStep.Recheck(AccessJoinFile.Write(saved), Later(b => b.Lost(chairs[4], new Rep([AccessSaved.BoxA])).Accessible(chairs[5])), player, names: names).Saved!))!.Recheck;
        var view = AccessRows.Of(saved); int before = AccessLines.Of(view, Nothing).Count;
        var lines = AccessLines.Of(view with { Recheck = recheck }, Nothing).Skip(before).ToList();
        string Id(RepairUnit u) => Assert.Single(saved.Join.Warnings, w => w.Units.Any(x => x.Identity == u.Identity)).FindingId;
        const string none = "The later scan holds no result for Noble Chair in Great Hall, which does not show that its approach was cleared.", blocked = "Still blocked: NPCs' walk to Noble Chair in Great Hall is blocked.";
        string[] wall = ["An object from Wall.esp may still block these interactions. None of the 4 interactions is settled. The later scan has no result for 4 objects named Noble Chair in Great Hall. Whether the approaches are clear is still open.",
                         none + " (reference 00000A01 in Chairs.esp)", none + " (reference 00000A02 in Chairs.esp)", none + " (reference 00000A03 in Chairs.esp)", none + " (reference 00000A04 in Chairs.esp)"],
                 box = ["An object from Boxes.esp still blocks 1 of these 2 interactions. Of 2 interactions, 1 is clear again and 1 is still blocked. " + blocked,
                        blocked + " (reference 00000A05 in Chairs.esp)", "NPCs can walk to Noble Chair in Great Hall again. (reference 00000A06 in Chairs.esp)"];
        Assert.Equal(lines[0].Text == wall[0] ? [.. wall, .. box] : [.. box, .. wall], lines.Select(l => l.Text));
        Assert.Equal(wall, lines.Where(l => l.Finding == Id(AccessSaved.Wall)).Select(l => l.Text)); Assert.Equal(box, lines.Where(l => l.Finding == Id(AccessSaved.BoxA)).Select(l => l.Text));
    }

    /// <summary>Three chairs of one name, two behind a wall and one behind a box, and a bench out of reach with no change found. A recheck saved before it kept which warning an interaction belongs to, and what tells two of one name
    /// apart, says over its lines that this was not saved, and every interaction still has its line; one saved now lists only the bench there, as in no warning.</summary>
    [Fact]
    public void An_older_recheck_says_that_which_warning_an_interaction_belongs_to_was_not_saved()
    {
        var chairs = Enumerable.Range(1, 3).Select(i => ResultBuilder.Npc($"000A0{i}")).ToArray(); var bench = ResultBuilder.Npc("000A09");
        var names = new AccessNames(chairs.Select(c => (c.Target, "Noble Chair")).Append((bench.Target, "Bench")).Append((AccessSaved.Hall, "Great Hall")).ToDictionary(x => x.Item1, x => new AccessNamed(x.Item2, null)));
        var player = AccessSaved.NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, AccessSaved.PlayerSkipped);
        AccessCheckFile Later(Func<ResultBuilder, ResultBuilder> of) => AccessSaved.File(AccessCheckKind.NpcAccess, of(new ResultBuilder(AccessCheckKind.NpcAccess, AccessSaved.Config())).Build());
        var saved = AccessJoinStep.Make(Later(b => b.Lost(chairs[0], new Rep([AccessSaved.Wall])).Lost(chairs[1], new Rep([AccessSaved.Wall])).Lost(chairs[2], new Rep([AccessSaved.BoxA])).Lost(bench)), player, [], names);
        string now = AccessJoinFile.WriteRecheck(AccessJoinStep.Recheck(AccessJoinFile.Write(saved), Later(b => b.Lost(chairs[2], new Rep([AccessSaved.BoxA])).Accessible(bench)), player, names: names).Saved!);
        var older = System.Text.Json.Nodes.JsonNode.Parse(now)!; foreach (var m in older["recheck"]!["members"]!.AsArray()) { m!.AsObject().Remove("findingId"); m.AsObject().Remove("reference"); }
        var view = AccessRows.Of(saved); int before = AccessLines.Of(view, Nothing).Count;
        string[] Lines(string file) => [.. AccessLines.Of(view with { Recheck = AccessJoinFile.ReadRecheck(file)!.Recheck }, Nothing).Skip(before).Select(l => l.Text)];
        const string none = "The later scan holds no result for Noble Chair in Great Hall, which does not show that its approach was cleared.", blocked = "Still blocked: NPCs' walk to Noble Chair in Great Hall is blocked.", clear = "NPCs can walk to Bench in Great Hall again.";
        Assert.Equal(["This recheck was saved without a record of which warning each interaction belongs to, so they are listed together here.", none, none, blocked, clear], Lines(older.ToJsonString()).Skip(2));
        // and where a line does not say which interaction it is about either, it is never taken for another that reads the same
        foreach (var m in older["recheck"]!["members"]!.AsArray().Take(2)) m!["identity"] = "NPC-ACCESS";
        var unknown = Lines(older.ToJsonString());
        Assert.Equal("This recheck was saved without a full record of which interaction some of its lines are about, so each of those has its own line here, and two of them may be about the same interaction.", unknown[0]);
        Assert.Equal(["This recheck was saved without a record of which warning each interaction belongs to, so they are listed together here.", none, none, blocked, clear], unknown.Skip(3));
        Assert.Equal(["This interaction was in no warning.", clear], Lines(now).TakeLast(2)); Assert.DoesNotContain(Lines(now), t => t.StartsWith("This recheck was saved", StringComparison.Ordinal));
    }

    /// <summary>Two chairs of one name, each behind a box of its own and both behind one wall, so the wall's removal is part of both repairs. The later scan finds the first blocked by the wall alone and holds nothing for the
    /// second: under the wall both are listed, and under each box only its own chair, so it can be read which chair is still blocked and which has no result.</summary>
    [Fact]
    public void A_repair_shared_by_two_chairs_of_one_name_lists_each_chair_under_every_warning_it_is_in()
    {
        AccessUse one = ResultBuilder.Npc("000A01"), two = ResultBuilder.Npc("000A02"); RepairUnit wall = AccessSaved.Wall, a = AccessSaved.BoxA, b = Ref("000B04", "Crates.esp");
        var names = new AccessNames(new Dictionary<string, AccessNamed> { [AccessSaved.Hall] = new("Great Hall", null), ["000A01:Chairs.esp"] = new("Noble Chair", null), ["000A02:Chairs.esp"] = new("Noble Chair", null) });
        var player = AccessSaved.NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, AccessSaved.PlayerSkipped);
        AccessCheckFile Later(Func<ResultBuilder, ResultBuilder> of) => AccessSaved.File(AccessCheckKind.NpcAccess, of(new ResultBuilder(AccessCheckKind.NpcAccess, AccessSaved.Config())).Build());
        Rep Both(RepairUnit box) => new([wall, box], Needed: [wall, box], Restores: [Blocks(wall), Blocks(box)]);
        var saved = AccessJoinStep.Make(Later(x => x.Lost(one, Both(a)).Lost(two, Both(b))), player, [], names); Assert.Equal(3, saved.Join.Warnings.Count);
        var recheck = AccessJoinFile.ReadRecheck(AccessJoinFile.WriteRecheck(AccessJoinStep.Recheck(AccessJoinFile.Write(saved), Later(x => x.Lost(one, new Rep([wall], Restores: [Blocks(wall)]))), player, names: names).Saved!))!.Recheck;
        var view = AccessRows.Of(saved); int before = AccessLines.Of(view, Nothing).Count; var lines = AccessLines.Of(view with { Recheck = recheck }, Nothing).Skip(before).ToList();
        string[] Under(RepairUnit u) { string id = Assert.Single(saved.Join.Warnings, w => w.Units.Any(x => x.Identity == u.Identity)).FindingId; return [.. lines.Where(l => l.Finding == id).Select(l => l.Text)]; }
        Assert.Equal([
            "An object from Wall.esp still blocks 1 of these 2 interactions and may still block 1 more. Of 2 interactions, 1 is still blocked and 1 is not settled. "
              + "Still blocked: NPCs' walk to Noble Chair in Great Hall is blocked. The later scan holds no result for Noble Chair in Great Hall, which does not show that its approach was cleared.",
            "Still blocked: NPCs' walk to Noble Chair in Great Hall is blocked. (reference 00000A01 in Chairs.esp)",
            "The later scan holds no result for Noble Chair in Great Hall, which does not show that its approach was cleared. (reference 00000A02 in Chairs.esp)",
        ], Under(wall));
        Assert.Equal([
            "An object from Boxes.esp no longer blocks this interaction. The earlier change no longer blocks Noble Chair in Great Hall, but another one does: NPCs' walk to Noble Chair in Great Hall is blocked.",
            "The earlier change no longer blocks Noble Chair in Great Hall, but another one does: NPCs' walk to Noble Chair in Great Hall is blocked. (reference 00000A01 in Chairs.esp)",
        ], Under(a));
        Assert.Equal([
            "An object from Crates.esp may still block this interaction. The later scan holds no result for Noble Chair in Great Hall, which does not show that its approach was cleared.",
            "The later scan holds no result for Noble Chair in Great Hall, which does not show that its approach was cleared. (reference 00000A02 in Chairs.esp)",
        ], Under(b));
        Assert.Equal(7, lines.Count);
    }

    /// <summary>Two blocked chairs that read the same are told apart by the reference a modder looks up in xEdit, in the scan's own warning as in a recheck of it; a chair whose sentence is enough has none.</summary>
    [Fact]
    public void Two_blocked_chairs_of_one_name_are_told_apart_in_the_warning_as_in_its_recheck()
    {
        var names = new AccessNames(new Dictionary<string, AccessNamed> { [AccessSaved.Hall] = new("Great Hall", null), ["000A01:Chairs.esp"] = new("Noble Chair", null), ["000A02:Chairs.esp"] = new("Noble Chair", null), ["000A03:Chairs.esp"] = new("Stool", null) });
        var player = AccessSaved.NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, AccessSaved.PlayerSkipped);
        AccessCheckFile Of(params string[] lost) => AccessSaved.File(AccessCheckKind.NpcAccess, lost.Aggregate(new ResultBuilder(AccessCheckKind.NpcAccess, AccessSaved.Config()), (b, id) => b.Lost(ResultBuilder.Npc(id), new Rep([AccessSaved.Wall]))).Build());
        var saved = AccessJoinStep.Make(Of("000A01", "000A02", "000A03"), player, [], names);
        var view = AccessRows.Of(saved) with { Names = names };
        List<string> Rows(string of) => AccessLines.Of(view, Nothing).Where(l => l.Kind == AccessLineKind.Interaction && l.Text.Contains(of, StringComparison.Ordinal)).Select(l => l.Text).ToList();
        var chairs = Rows("Noble Chair"); string said = saved.Join.Warnings.SelectMany(w => w.Impacts).First(i => i.Use.Target == "000A01:Chairs.esp").Words!.Now;
        Assert.Equal([said + " (reference 00000A01 in Chairs.esp)", said + " (reference 00000A02 in Chairs.esp)"], chairs);
        Assert.DoesNotContain("reference", Assert.Single(Rows("Stool")));
        var later = AccessJoinStep.Recheck(AccessJoinFile.Write(saved), Of("000A01", "000A02", "000A03"), player, names: names).Saved!.Recheck;
        Assert.Equal(["(reference 00000A01 in Chairs.esp)", "(reference 00000A02 in Chairs.esp)"], later.Members.Where(m => m.Words.Contains("Noble Chair", StringComparison.Ordinal)).Select(m => AccessObjects.Rechecked(m, names)[(m.Words.Length + 1)..]));
    }

    /// <summary>An object that has no name in the game cannot be found by what is said of it, so its reference stands there with no other like it in the scan; its plugin is said once.</summary>
    [Fact]
    public void One_blocked_object_without_a_name_has_its_reference_with_no_other_like_it()
    {
        var names = new AccessNames(new Dictionary<string, AccessNamed> { [AccessSaved.Hall] = new("Great Hall", null) });
        var saved = AccessJoinStep.Make(AccessSaved.File(AccessCheckKind.NpcAccess, new ResultBuilder(AccessCheckKind.NpcAccess, AccessSaved.Config()).Lost(ResultBuilder.Npc("000A01"), new Rep([AccessSaved.Wall])).Build()),
            AccessSaved.NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, AccessSaved.PlayerSkipped), [], names);
        string said = Assert.Single(Assert.Single(saved.Join.Warnings).Impacts).Words!.Now;
        Assert.Contains("an object from Chairs.esp", said);
        Assert.Equal(said + " (reference 00000A01)", Assert.Single(AccessLines.Of(AccessRows.Of(saved) with { Names = names }, Nothing), l => l.Kind == AccessLineKind.Interaction).Text);
    }

    /// <summary>An earlier scan whose access was measured in another way: the results give that reason and answer none of its warnings, although every chair is reachable in the later scan. The earlier file is this version's with another model's name in it.</summary>
    [Theory]
    [InlineData(false, true, false), InlineData(true, true, false), InlineData(false, true, true), InlineData(true, true, true), InlineData(false, false, true), InlineData(true, false, true)]
    public void An_earlier_scan_measured_in_another_way_is_not_answered_and_the_results_say_why(bool onlyLikely, bool model, bool calibration)
    {
        var player = AccessSaved.NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, AccessSaved.PlayerSkipped);
        AccessJoinSaved Scan(AccessCheckResult r) => AccessJoinStep.Make(AccessSaved.File(AccessCheckKind.NpcAccess, r), player, []);
        var was = onlyLikely ? new ResultBuilder(AccessCheckKind.NpcAccess, AccessSaved.Config()).Lost(ResultBuilder.Npc("000A01"), new Rep([AccessSaved.Wall], Likely: true)).Build() : AccessSaved.NpcResult();
        var now = AccessSaved.NpcResultClear();
        string here = was.Configuration!.ModelVersion, saved = AccessJoinFile.Write(Scan(was)); Assert.NotEmpty(AccessJoinFile.Read(saved).Saved!.Join.Warnings);
        IReadOnlyList<AccessLine> Shown(string earlier) =>
            AccessLines.Of(AccessRows.Of(Scan(now)) with { Recheck = AccessJoinStep.Recheck(earlier, AccessSaved.File(AccessCheckKind.NpcAccess, now), player).Saved!.Recheck }, Nothing);
        int alone = AccessLines.Of(AccessRows.Of(Scan(now)), Nothing).Count;
        Assert.Contains(Shown(saved).Skip(alone), l => l.Text.Contains(onlyLikely ? "No longer lost: its way was measured open. Which change had closed it was never confirmed." : "clear again", StringComparison.Ordinal));   // the same scans, measured alike, are answered
        string other = model ? saved.Replace(here, "another-model") : saved;
        if (calibration) { string made = System.Text.RegularExpressions.Regex.Replace(other, "(\"calibrationSha256\": *\")[^\"]*", "$1another-calibration"); Assert.NotEqual(other, made); other = made; }
        string said = model ? "No NPC warnings were compared or marked fixed. The two scans used different versions of SkyWright's access checks. A change in the checks could explain a difference in the warnings. To compare the scans, scan the earlier load order again with this version of SkyWright."
                            : "No NPC warnings were compared or marked fixed. The access calibration file differs between the two results. A use that differs between the two results may differ because of that and not because of the load orders, so their rows are not shown side by side. To compare the scans, scan the earlier load order again with this version of SkyWright.";
        Assert.Equal([said], Shown(other).Skip(alone).Select(l => l.Text));
    }

    /// <summary>Two named NPCs at one chair, one or both missing from the later scan: each has a line of its own that says whose it is.</summary>
    [Theory]
    [InlineData(true, "these interactions. Neither interaction is settled. The later scan holds no result for Lydia at Noble Chair in Great Hall, which does not show that its approach was cleared. "
                      + "The later scan holds no result for Sven at Noble Chair in Great Hall, which does not show that its approach was cleared.",
                "The later scan holds no result for Sven at Noble Chair in Great Hall, which does not show that its approach was cleared.")]
    [InlineData(false, "1 of these 2 interactions. Of 2 interactions, 1 is clear again and 1 is not settled. The later scan holds no result for Lydia at Noble Chair in Great Hall, which does not show that its approach was cleared.",
                "Sven can walk to Noble Chair in Great Hall again.")]
    public void A_recheck_of_two_npcs_at_one_chair_has_a_line_for_each(bool both, string counted, string sven)
    {
        const string wall = "An object from Wall.esp may still block ";
        AccessUse l = ResultBuilder.Npc("000A01") with { ActorOrClass = "000E01:Skyrim.esm" }, s = l with { ActorOrClass = "000E02:Skyrim.esm" };
        var names = new AccessNames(new Dictionary<string, AccessNamed> { [AccessSaved.Hall] = new("Great Hall", null), ["000A01:Chairs.esp"] = new("Noble Chair", null), ["000E01:Skyrim.esm"] = new("Lydia", null), ["000E02:Skyrim.esm"] = new("Sven", null) });
        var player = AccessSaved.NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, AccessSaved.PlayerSkipped);
        AccessCheckFile Later(Func<ResultBuilder, ResultBuilder> of) => AccessSaved.File(AccessCheckKind.NpcAccess, of(new ResultBuilder(AccessCheckKind.NpcAccess, AccessSaved.Config())).Build());
        var saved = AccessJoinStep.Make(Later(b => b.Lost(l, new Rep([AccessSaved.Wall])).Lost(s, new Rep([AccessSaved.Wall]))), player, [], names);
        var later = AccessJoinStep.Recheck(AccessJoinFile.Write(saved), Later(b => both ? b.Accessible(ResultBuilder.Npc("000A09")) : b.Accessible(s)), player, names: names).Saved!.Recheck;
        var view = AccessRows.Of(saved); int before = AccessLines.Of(view, Nothing).Count;
        Assert.Equal([wall + counted, "The later scan holds no result for Lydia at Noble Chair in Great Hall, which does not show that its approach was cleared.", sven],
                     AccessLines.Of(view with { Recheck = later }, Nothing).Skip(before).Select(x => x.Text));
    }

    [Fact]
    public void A_warning_counted_under_another_checks_warning_names_it_is_listed_and_is_counted_apart()
    {
        var saved = AccessSaved.Hosted();
        using var f = AccessSaved.Bundle(AccessJoinFile.Write(saved), playerRan: false);
        var v = AccessSaved.Open(f).Access!;
        var hosted = Assert.Single(Assert.Single(v.HostedUnder).Value);
        var own = Assert.Single(v.Warnings);
        Assert.Equal((AccessSaved.Landing().Identity, AccessSaved.Landing().Title), (hosted.HostedBy, hosted.HostTitle));
        Assert.Equal((AccessSaved.Landing(null).Identity, AccessSaved.Landing(null).Title, AccessSaved.Landing(null).NotComparable),
                     hosted.NotCompared.Select(o => (o.Row, o.Title, (string?)o.Why)).SingleOrDefault());
        Assert.Equal((null, 0), (own.HostTitle, own.NotCompared.Count));
        // the list: its own warning first, then the one counted elsewhere, whose lines name the other check's warnings
        var lines = AccessLines.Of(v, Nothing);
        Assert.Equal([own.FindingId, hosted.FindingId], lines.Where(l => l.Kind == AccessLineKind.Warning).Select(l => l.Finding));
        var under = lines.Where(l => l.Finding == hosted.FindingId && l.Kind == AccessLineKind.Detail).Select(l => l.Text).ToList();
        Assert.Single(under, t => t.Contains(hosted.HostTitle!, StringComparison.Ordinal));
        Assert.Single(under, t => t.Contains(hosted.NotCompared[0].Title!, StringComparison.Ordinal) && t.Contains(hosted.NotCompared[0].Why, StringComparison.Ordinal));
        // the counts: one of its own, one apart, and no player number
        var c = AccessTally.Of(v)!;
        Assert.Equal((1, 1, 2, (int?)null, (int?)null), (c.Warnings, c.HostedElsewhere, c.Interactions, c.Player, c.WithPlayer));
        var t = Launcher.ClashCounts([new CheckStatus(AccessKinds.NpcCheckId, "ran", 0, null)], null, v);
        Assert.Equal((1, 1, 1), (t.Total, t.Per[AccessKinds.NpcCheckId], t.HostedAccess));
        Assert.Contains(AccessWords.Counts(c), lines.Select(l => l.Text));
    }

    const string NotStarted = "The scan reached its 12-minute limit before the NPC check started, so no NPC walk was judged.";
    const string CutShort = "The NPC check did not finish in this run, so its uses are not in this view.";
    const string Limit = "this run's budget of 12.0 minute(s) was reached 12.0 minutes into this run, before this check launched: it was planned and not evaluated";

    /// <summary>A bundle reopened as the list shows it: its joined file (null: none was made) and the NPC check's receipt.</summary>
    static string[] Reopened(AccessCheckFile? joined, string execution, string? detail = null, string? started = null, string receipt = "r1")
    {
        var player = AccessSaved.NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, AccessSaved.PlayerSkipped);
        using var f = AccessSaved.Bundle(joined is null ? null : AccessJoinFile.Write(AccessJoinStep.Make(joined with { ReceiptId = "r1" }, player, [])));
        System.IO.File.Delete(System.IO.Path.Combine(f.Dir, "receipts", AccessKinds.PlayerCheckId + "__candidate-01__arm.json"));
        System.IO.File.WriteAllText(System.IO.Path.Combine(f.Dir, "receipts", AccessKinds.NpcCheckId + "__candidate-01__arm.json"), System.Text.Json.JsonSerializer.Serialize(new
        {
            receiptId = receipt, checkId = AccessKinds.NpcCheckId, armId = "candidate-01", startedUtc = started, result = new { execution },
            validation = new { accepted = execution == "completed", rejections = detail is null ? [] : new[] { new { cause = "budget-exhausted", detail } } }, outputs = Array.Empty<string>(),
        }));
        return [.. AccessLines.Of(AccessSaved.Open(f).In(ReportMode.LoadOrder).Access!, Nothing).Select(l => l.Text)];
    }

    static AccessCheckFile Npc(AccessProgramState state, string why) => AccessSaved.NotRun(AccessCheckKind.NpcAccess, state, why);

    [Fact]
    public void A_reopened_comparison_never_marks_a_chair_clear_from_a_different_version_of_the_NPC_check()
    {
        var one = ResultBuilder.Npc("000A01"); var two = ResultBuilder.Npc("000A02");
        var names = new AccessNames(new Dictionary<string, AccessNamed> { [AccessSaved.Hall] = new("Great Hall", null),
            [one.Target] = new("Noble Chair", null), [two.Target] = new("Noble Chair", null) });
        var off = AccessSaved.NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, AccessSaved.PlayerSkipped);
        var before = new ResultBuilder(AccessCheckKind.NpcAccess, AccessSaved.Config())
            .Lost(one, new Rep([AccessSaved.Wall])).Lost(two, new Rep([AccessSaved.Wall])).Build();
        var earlier = AccessJoinStep.Make(AccessSaved.File(AccessCheckKind.NpcAccess, before), off, [], names);
        string warning = Assert.Single(earlier.Join.Warnings).FindingId;
        IReadOnlyList<AccessLine> Read(AccessCheckResult result)
        {
            var file = AccessSaved.File(AccessCheckKind.NpcAccess, result);
            var saved = AccessJoinStep.Make(file, off, [], names);
            var checkedAgain = AccessJoinStep.Recheck(AccessJoinFile.Write(earlier), file, off, names: names).Saved!;
            using var f = AccessSaved.Bundle(AccessJoinFile.Write(saved), playerRan: false);
            System.IO.File.WriteAllText(AccessJoinFile.RecheckPathIn(f.Dir), AccessJoinFile.WriteRecheck(checkedAgain));
            var view = AccessSaved.Open(f).In(ReportMode.LoadOrder).Access!;
            Assert.False(Assert.Single(view.Recheck!.Warnings).Cleared);
            return AccessLines.Of(view, Nothing);
        }

        // Only the first chair was measured again. The missing row for the second chair proves no repair.
        var later = new ResultBuilder(AccessCheckKind.NpcAccess, AccessSaved.Config()).Accessible(one).Build();
        var said = Read(later).Where(l => l.Finding == warning).Select(l => l.Text).ToList();
        Assert.Contains(said, s => s.Contains("clear again") && s.Contains("1 is not settled"));
        Assert.Contains(said, s => s.Contains("walk to Noble Chair in Great Hall again") && s.Contains("00000A01"));
        Assert.Contains(said, s => s.Contains("no result for Noble Chair") && s.Contains("00000A02"));

        var old = Read(later with { Configuration = later.Configuration! with { ModelVersion = "access-model-32" } });
        Assert.DoesNotContain(old, l => l.Finding == warning || l.Text.Contains("clear again"));
        Assert.Single(old, l => l.Text == "This scan used a different version of the NPC check, so scan the same mods again.");
        Assert.Contains(old, l => l.Text.Contains("No NPC warnings were compared or marked fixed."));
    }

    [Theory]
    [InlineData(true, "This scan used a different version of the NPC check, so scan the same mods again.")]
    [InlineData(false, "This scan did not record which version of the NPC check it used, so scan the same mods again.")]
    public void Reopening_a_scan_keeps_the_reason_for_a_fresh_NPC_check_in_place_of_a_clear_count(bool identified, string why)
    {
        var clear = AccessSaved.NpcResultClear();
        var unusable = clear with { Configuration = identified ? clear.Configuration! with { ModelVersion = "access-model-32" } : null };
        Assert.Equal([AccessLines.Heading, why, AccessSaved.PlayerSkipped],
            Reopened(AccessSaved.File(AccessCheckKind.NpcAccess, unusable), "completed", null, "2026-12-24T17:42:24Z"));
    }

    /// <summary>The five states an NPC check can end in, each with the whole text a reopened scan shows for it. What decides is the
    /// receipt's status with its reason: a check that was off and one the scan never got to both have no start time.</summary>
    [Fact]
    public void A_reopened_scan_says_once_whether_the_check_was_off_left_out_never_started_cut_short_or_ran()
    {
        string off = AccessJoinFile.NotRun(true, false);
        Assert.Contains("was off for this scan", off);
        // no start time in any of these: switched off, not selected, never started
        Assert.Equal([AccessLines.Heading, off], Reopened(null, "held-back"));
        Assert.Equal([AccessLines.Heading, off], Reopened(null, "not-opted-in"));
        Assert.Equal([AccessLines.Heading, off], Reopened(null, "skipped-user"));
        Assert.Equal([AccessLines.Heading, NotStarted, AccessSaved.PlayerSkipped], Reopened(Npc(AccessProgramState.NotStarted, NotStarted), "skipped-budget", Limit));
        Assert.Equal([AccessLines.Heading, CutShort, AccessSaved.PlayerSkipped], Reopened(Npc(AccessProgramState.Stopped, CutShort), "stopped(deadline)", null, "2026-12-24T17:42:24Z"));
        var clear = Reopened(AccessSaved.File(AccessCheckKind.NpcAccess, AccessSaved.NpcResultClear()), "completed", null, "2026-12-24T17:42:24Z");
        Assert.Contains(clear, t => t.Contains("was measured clear"));
        Assert.DoesNotContain(clear, t => t == off || t == NotStarted || t == CutShort || t.Contains("the NPC check"));
    }

    /// <summary>A joined file of an earlier version calls a check that never started stopped. The receipt it was made from says
    /// which it was; the receipt of another run says nothing about it.</summary>
    [Fact]
    public void An_older_joined_file_that_calls_a_check_stopped_is_corrected_by_its_own_receipt_only()
    {
        var older = Npc(AccessProgramState.Stopped, CutShort);
        Assert.Equal([AccessLines.Heading, NotStarted, AccessSaved.PlayerSkipped], Reopened(older, "skipped-budget", Limit));
        Assert.Equal([AccessLines.Heading, CutShort, AccessSaved.PlayerSkipped], Reopened(older, "skipped-budget", Limit, receipt: "r2"));
        Assert.Equal([AccessLines.Heading, CutShort, AccessSaved.PlayerSkipped], Reopened(older, "timed-out", null, "2026-12-24T17:42:24Z"));
        // a load order left out by the limit on their number: the time did not run out for it
        Assert.DoesNotContain(Reopened(older, "skipped-budget", "arm candidate-01 was held back by --max-candidates 1: it was planned and not evaluated"), t => t.Contains("started") || t == CutShort);
    }

    static AccessUseResult Bed(string id, AccessOutcomeKind kind, NotAssessedReason? why = null) =>
        new(new AccessUse(AccessCheckKind.NpcAccess, "lay", id, AccessActors.NpcsInRoom, null), "000C01:Chairs.esp", new AccessOutcome(kind, AccessStep.WalkingGroundAtUsePoint, why), [], [], [], null, "test", []);

    static AccessJoinSaved NpcBeds(Dictionary<string, AccessNamed> named, params AccessUseResult[] uses)
    {
        var b = new SkyWright.Engine.Tests.Access.Findings.ResultBuilder(AccessCheckKind.NpcAccess, AccessSaved.Config());
        foreach (var u in uses) b.Use(u);
        named["000C01:Chairs.esp"] = new("Great Hall", null);
        return AccessJoinStep.Make(AccessSaved.File(AccessCheckKind.NpcAccess, b.Build()), AccessSaved.NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, AccessSaved.PlayerSkipped), [], new AccessNames(named));
    }

    static AccessUseResult Clear(string id) => Bed(id, AccessOutcomeKind.Accessible) with { Outcome = new AccessOutcome(AccessOutcomeKind.Accessible, AccessStep.Completion) };

    static NotAssessedReason Sides(string id) => NotAssessedReason.Of(NotAssessedCode.NpcSeatEntryUnread, ("target", $"CommonBed01 ({id})"), ("why", "its model names no side"));

    /// <summary>Two ladders of one name in one room with opposite results: the one out of reach carries its id, so it is not taken for the
    /// other, although no line names the other and the scan read no name for it.</summary>
    [Fact]
    public void An_object_out_of_reach_is_told_from_a_clear_one_of_its_name()
    {
        var names = new Dictionary<string, AccessNamed> { ["0A0001:Beds.esp"] = new("Ladder", "LadderDoor01") };
        var saved = NpcBeds(names, Bed("0A0001:Beds.esp", AccessOutcomeKind.AlreadyOutOfReachBefore), Clear("0A0002:Beds.esp"));
        var line = Assert.Single(AccessLines.Of(AccessRows.Of(saved) with { Names = new AccessNames(names) }, Nothing).Select(l => l.Text), t => t.StartsWith("The way to Ladder in Great Hall", StringComparison.Ordinal));
        Assert.EndsWith(" (reference 000A0001 in Beds.esp)", line, StringComparison.Ordinal);
    }

    /// <summary>One bed that two quests send an NPC to is two interactions and one object.</summary>
    [Fact]
    public void A_bed_that_two_quests_use_is_counted_as_one_object()
    {
        AccessUseResult From(string quest) => Bed("0A0003:Beds.esp", AccessOutcomeKind.NotAssessed, Sides("0A0003:Beds.esp")) with { Use = new AccessUse(AccessCheckKind.NpcAccess, "lay", "0A0003:Beds.esp", AccessActors.NpcsInRoom, quest) };
        var names = new Dictionary<string, AccessNamed> { ["0A0003:Beds.esp"] = new("Bed", null), ["0A0004:Beds.esp"] = new("Bed", null) };
        var saved = NpcBeds(names, From("0B0001:Beds.esp"), From("0B0002:Beds.esp"), Bed("0A0004:Beds.esp", AccessOutcomeKind.NotAssessed, Sides("0A0004:Beds.esp")));
        var lines = AccessLines.Of(AccessRows.Of(saved) with { Names = new AccessNames(names) }, Nothing).Select(l => l.Text).ToList();
        Assert.Contains(lines, t => t.StartsWith("3 NPC interactions could not be settled", StringComparison.Ordinal));
        Assert.Contains("2 objects: Bed in Great Hall (reference 000A0003 in Beds.esp); Bed in Great Hall (reference 000A0004 in Beds.esp).", lines);
    }

    /// <summary>How many were measured clear and how many are not settled stand right after the count of warnings, before any single
    /// result, with and without a warning: a long list below must not hide what the count leaves open.</summary>
    [Theory]
    [InlineData(true), InlineData(false)]
    public void The_counts_stand_before_the_single_results(bool warning)
    {
        var saved = warning ? AccessSaved.NpcOnly() : NpcBeds([], Bed("0A0001:Beds.esp", AccessOutcomeKind.AlreadyOutOfReachBefore), Clear("0A0002:Beds.esp"),
                                                              Bed("0A0003:Beds.esp", AccessOutcomeKind.NotAssessed, Sides("0A0003:Beds.esp")));
        Assert.Equal(warning, saved.Join.Warnings.Count > 0);
        var lines = AccessLines.Of(AccessRows.Of(saved), Nothing).ToList();
        int first = lines.FindIndex(l => l.Kind is AccessLineKind.Warning or AccessLineKind.Interaction or AccessLineKind.Current), counted = lines.FindIndex(l => l.Text == saved.Join.Words!.Warnings);
        Assert.True(counted > 0 && first > counted);
        var counts = new[] { saved.Join.Words!.KeepAccess, saved.Join.Words.NotSettled }.Where(t => t.Length > 0).ToList();
        Assert.True(counts.Count > (warning ? 0 : 1));
        Assert.Equal(counts, lines.Skip(counted + 1).Take(counts.Count).Select(l => l.Text));
    }

    /// <summary>Two beds of one name in one room are told apart by the id xEdit finds them with, those out of reach before the mods and
    /// those not settled alike.</summary>
    [Fact]
    public void Objects_that_read_the_same_carry_their_reference_id_and_each_unsettled_one_is_named()
    {
        static NotAssessedReason Open(string id) => NotAssessedReason.Of(NotAssessedCode.NpcSeatEntryUnread, ("target", $"CommonBed01 ({id})"), ("why", "its model names no side"));
        var b = new SkyWright.Engine.Tests.Access.Findings.ResultBuilder(AccessCheckKind.NpcAccess, AccessSaved.Config());
        foreach (var id in new[] { "0A0001:Beds.esp", "0A0002:Beds.esp" }) b.Use(Bed(id, AccessOutcomeKind.AlreadyOutOfReachBefore));
        foreach (var id in new[] { "0A0003:Beds.esp", "0A0004:Beds.esp", "0A0005:Beds.esp" }) b.Use(Bed(id, AccessOutcomeKind.NotAssessed, Open(id)));
        var names = new AccessNames(new[] { "0A0001", "0A0002", "0A0003", "0A0004" }.ToDictionary(x => x + ":Beds.esp", _ => new AccessNamed("Bed", "CommonBed01"))
                                    .Append(new("0A0005:Beds.esp", new AccessNamed("Oak Bed", null))).Append(new("000C01:Chairs.esp", new AccessNamed("Great Hall", null))).ToDictionary(x => x.Key, x => x.Value));
        var saved = AccessJoinStep.Make(AccessSaved.File(AccessCheckKind.NpcAccess, b.Build()), AccessSaved.NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, AccessSaved.PlayerSkipped), [], names);
        var lines = AccessLines.Of(AccessRows.Of(saved) with { Names = names }, Nothing).Select(l => l.Text).ToList();
        foreach (var id in new[] { "000A0001", "000A0002" }) Assert.Single(lines, t => t.StartsWith("The way to Bed in Great Hall", StringComparison.Ordinal) && t.EndsWith($" (reference {id} in Beds.esp)", StringComparison.Ordinal));
        Assert.Contains("3 objects: Bed in Great Hall (reference 000A0003 in Beds.esp); Bed in Great Hall (reference 000A0004 in Beds.esp); Oak Bed in Great Hall (reference 000A0005 in Beds.esp).", lines);
    }

    [Fact]
    public void A_warnings_other_interactions_fold_and_open_and_a_scan_without_either_check_says_only_that_they_were_off()
    {
        var v = AccessRows.Of(AccessHand.TwentyChairs());
        Assert.Equal(AccessLines.FoldAt, AccessLines.Of(v, Nothing).Count(l => l.Kind == AccessLineKind.Interaction));
        Assert.Equal(AccessHand.Route, Assert.Single(AccessLines.Of(v, Nothing), l => l.Kind == AccessLineKind.Fold).Finding);
        var open = AccessLines.Of(v, new HashSet<string> { AccessHand.Route });
        Assert.Equal(20, open.Count(l => l.Kind == AccessLineKind.Interaction));
        Assert.DoesNotContain(open, l => l.Kind == AccessLineKind.Fold);
        Assert.Contains(" off for this scan", Assert.Single(AccessLines.Of(AccessRows.Of(AccessSaved.Neither()), Nothing), l => l.Kind != AccessLineKind.Heading).Text);
        Assert.Equal("no joined file", Assert.Single(AccessLines.Of(AccessRows.Missing("no joined file"), Nothing), l => l.Kind == AccessLineKind.View).Text);
    }

    [Fact]
    public void The_window_lists_every_line_and_the_counts_above_the_list_hold_the_access_warnings()
    {
        using var f = AccessSaved.Bundle(AccessJoinFile.Write(AccessSaved.Both()));
        var whole = AccessSaved.Open(f);
        using var g = new FindingsBundle();
        var plain = AccessSaved.Open(g).In(ReportMode.LoadOrder);
        var list = (ListBox)typeof(Shell).GetField("ConflictList", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;
        Exception? failed = null; List<string> drawn = []; Shell.ListAccount? there = null, gone = null; IReadOnlyList<AccessLine> lines = [];
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var before = (Shell.Bundle, Shell.Ranked, Shell.Findings);
            try
            {
                Shell.Bundle = whole.In(ReportMode.LoadOrder);
                Shell.Ranked = []; Shell.Findings = [];
                there = Shell.AccountNow();
                lines = AccessLines.Of(Shell.Bundle.Access!, Nothing);
                Shell.FillConflicts();
                drawn = list.Items.OfType<ListBoxItem>().Where(i => i.Tag is AccessLine).Select(i => ((TextBlock)i.Content).Text).ToList();
                Shell.Bundle = plain;
                gone = Shell.AccountNow();
            }
            catch (Exception ex) { failed = ex; }
            finally { (Shell.Bundle, Shell.Ranked, Shell.Findings) = before; Shell.FillConflicts(); }
        });
        Assert.True(failed is null, "the list did not draw: " + failed);
        Assert.Equal(lines.Where(l => l.Kind != AccessLineKind.Heading).Select(l => l.Text), drawn);
        Assert.Equal((3, 3), (there!.Found - gone!.Found, there.Listed - gone.Listed));
    }

    /// <summary>The parts the access sentences are made of (the findings lane's list, "Sentences, each once"): none may be
    /// written in the app's own code, where it would be a second owner of the sentence.</summary>
    static readonly string[] Parts =
    [
        " the walk to ", "clear again once", "'s walk to ", "The walk of ", "There is no room left for",
        "nowhere left to stand", "is covered from every position", "would start toward", "The approach",
        "the one chair tested", "the player gets there by a jump", "and counted once", "listed under the whole edit", "are also listed under",
        "Counted under another check", "Which change blocks it", "so this is not a blocked approach", "another is still clear",
        "It is not counted as a warning", "No warning lists", "counted under other checks", "with no single change found",
        "outside this filter", "was measured clear for", "could not be settled", "can walk to", "The player can reach", "Still blocked",
        "no longer blocks", "did not settle whether", "left no later result", "holds no result for", "no longer there to use", "no longer there for",
        "any of these interactions", "all of these interactions", "Neither interaction is settled", "interactions is settled", "may still block", "not shown to block", "without proof that the earlier change", "has no result for", "approaches are clear", "was saved without a record", "was saved without a full record", "was in no warning", "were in no warning", "This is so for", "is listed with it", "are listed with them", "NPC interaction", "player interaction", "in both numbers", "the player check did not run", "was stopped before it finished",
        "one check only", "Neither access check", "warning about the same broken connection", "Whether this is the same problem as",
    ];

    [Fact]
    public void Results_with_access_warnings_alone_say_that_they_are_listed_and_that_an_interaction_opens_its_place()
    {
        Assert.Equal("None of these results names a placed object the 3D view can show, so no scene was opened; the 2 Conflicts and 3 Findings rows are listed to read.",
                     Workbench.Program.NothingToOpen(2, 3, 0));
        Assert.Equal("No scene was opened, because no Conflicts or Findings row names a placed object the 3D view can show. 1 access warning is listed; click an interaction under it to see its place.",
                     Workbench.Program.NothingToOpen(0, 0, 1));
        Assert.Equal("No scene was opened, because no Conflicts or Findings row names a placed object the 3D view can show. 4 access warnings are listed; click an interaction under one to see its place.",
                     Workbench.Program.NothingToOpen(2, 0, 4));
    }

    [Fact]
    public void No_access_sentence_is_written_in_the_apps_sources()
    {
        var root = ReviewSpeedPart2Tests.RepoRoot();
        // the parts are the engine's: each is in its sources, so a reworded sentence fails here instead of passing unseen
        var engine = string.Join("\n", Directory.EnumerateFiles(Path.Combine(root, "src", "SkyWright.Engine"), "Access*.cs").Select(File.ReadAllText));
        Assert.Empty(Parts.Where(p => !engine.Contains(p, StringComparison.Ordinal)));
        var files = Directory.EnumerateFiles(Path.Combine(root, "_geometry-harness", "workbench"), "*.cs").ToList();
        Assert.Contains(files, f => Path.GetFileName(f) == "AccessLines.cs");
        var found = new List<string>();
        foreach (var f in files)
            foreach (var (line, n) in File.ReadLines(f).Select((l, i) => (l, i + 1)))
                if (!Regex.IsMatch(line, @"^\s*//"))
                    found.AddRange(Parts.Where(p => line.Contains(p, StringComparison.OrdinalIgnoreCase)).Select(p => $"{Path.GetFileName(f)}:{n} '{p}'"));
        Assert.True(found.Count == 0, "access sentences written in the app: " + string.Join("; ", found));
    }

    /// <summary>The objects only animals or monsters are sent to, read back from a bundle: how many are left out, by which records, each object with its room; and a filter says it of its own room only.</summary>
    [Fact]
    public void Objects_only_animals_are_sent_to_are_said_apart_with_the_records_that_send_them()
    {
        static AccessUseResult Theirs(string id, string cell, params AccessUserTie[] ties) => new(ResultBuilder.Npc(id), cell, new AccessOutcome(AccessOutcomeKind.OnlyCreatures, AccessStep.Start), [], [], [], null, "test", [])
            { Users = new(AccessUsersKind.CreaturesOnly, [.. ties.Select(t => new AccessObjectUser("000F01:Chairs.esp", "Skeever", t, t == AccessUserTie.Package ? AccessUserWay.Object : AccessUserWay.Link))]) };
        var r = new ResultBuilder(AccessCheckKind.NpcAccess, AccessSaved.Config()).Lost(ResultBuilder.Npc("000A01"), R(AccessSaved.Wall)).Use(Theirs("000A05", AccessSaved.Hall, AccessUserTie.DefaultPackageList))
            .Use(Theirs("000A06", AccessSaved.Hall, AccessUserTie.DefaultPackageList)).Use(Theirs("000A07", AccessSaved.Cellar, AccessUserTie.Package)).Build();
        var saved = AccessJoinStep.Make(AccessSaved.File(AccessCheckKind.NpcAccess, r), AccessSaved.NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, AccessSaved.PlayerSkipped), []);
        using var f = AccessSaved.Bundle(AccessJoinFile.Write(saved), playerRan: false);
        var v = AccessSaved.Open(f).In(ReportMode.LoadOrder).Access!;
        string[] Said(AccessFilter? filter = null) => [.. AccessLines.Of(v, Nothing, filter: filter).Select(l => l.Text).Where(t => t.Contains("animals or monsters") || t.Contains("000A05") || t.Contains("000A07"))];
        const string Way = "they are linked to the object, and a package of their default package list targets that linked reference";
        var all = Said(); Assert.Equal(5, all.Length);
        Assert.Equal("3 interactions are in none of these numbers: the records identify only animals or monsters as their users.", all[0]);
        Assert.Equal($"The records identify only animals or monsters as the users of these 2 objects: {Way}. No person's way to them was checked.", all[1]); Assert.StartsWith("2 objects: ", all[2]);
        Assert.Contains("a package of their own targets it", all[3]); Assert.Contains("000A07", all[4]);
        var cellar = Said(AccessFilter.None with { Cell = AccessSaved.Cellar }); Assert.Equal(3, cellar.Length); Assert.StartsWith("1 interaction is in none", cellar[0]);
        Assert.DoesNotContain(AccessLines.Of(v, Nothing), l => l.Kind == AccessLineKind.NotSettled);
    }
}

extern alias npcaccessprobe;

using System.Numerics;
using HarnessShared;
using SkyWright.Core;
using SkyWright.Engine.Tests.Access.Contracts;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>npcaccessprobe --check, called whole in this process over a mod folder instance on disk, when an earlier load order one use is
/// compared with cannot be opened: the scan ends in order, that use is not assessed with the reason and the load order that failed, the
/// other use keeps its answer, and the page, the result, the saved result and what the app lists say so.</summary>
public sealed class AccessEarlierSetupNotOpenedTests : IDisposable
{
    const string Profile = "P";
    readonly string _dir = Directory.CreateTempSubdirectory("sw-earlier-setup-").FullName;
    string At(params string[] parts) => Path.Combine([_dir, .. parts]);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }

    /// <summary>A model file with nothing solid in it.</summary>
    static byte[] EmptyModel()
    {
        var f = new NiflySharp.NifFile();
        f.Create(new NiflySharp.NiVersion { FileVersion = NiflySharp.NiVersion.ToFile("20.2.0.7"), UserVersion = 12, StreamVersion = 100 }, withRootNode: true);
        using var ms = new MemoryStream();
        Assert.Equal(0, f.Save(ms));
        return ms.ToArray();
    }

    /// <summary>A hall with two idle markers. Crates, not selected, cuts its walking ground in two; Seats, selected, puts the far marker
    /// behind the cut; the master's near marker stands before it. Returns the two markers' keys and the hall's.</summary>
    (string Near, string Far, string Hall) Instance(string failing) => Instance(failing, out _, false);

    /// <summary>The same, and where <paramref name="twoHalls"/> says so a second hall without the cut, with a marker of Seats.</summary>
    (string Near, string Far, string Hall) Instance(string failing, out string other, bool twoHalls, bool cutSelected = false)
    {
        using var s = new Scene("Sv7");
        var hall = s.BuildHall();
        var idle = s.F.IdleMarker("Idle");
        var near = s.F.Master.Place(hall, idle, new Vector3(400, 256, 0));
        other = "";
        var second = twoHalls ? s.BuildHall() : null;
        var crates = s.F.Plugin("Crates");
        var seats = s.F.Plugin("Seats");
        // where the selected mod is the one that cuts it, the far marker is the master's
        (cutSelected ? seats : crates).Navmesh(hall, s.HallNavWithDoor((x, y) => x > 512 && x < 576));
        var far = (cutSelected ? s.F.Master : seats).Place(hall, idle, new Vector3(960, 440, 0));
        if (second is not null) { seats.Place(second, idle, new Vector3(400, 256, 0)); other = second.Cell.ToString(); }
        foreach (var d in new[] { At("game", "Data"), At("instance", "overwrite"), At("instance", "profiles", Profile) }) Directory.CreateDirectory(d);
        var plugins = new[] { (s.F.Master, "BaseMod"), (crates, "CratesMod"), (seats, "SeatsMod") };
        foreach (var (p, mod) in plugins)
        {
            Directory.CreateDirectory(At("instance", "mods", mod));
            File.Copy(s.Order.Paths[p.Key], At("instance", "mods", mod, p.FileName));
        }
        if (cutSelected)
        {
            // Seats as its author would mend it: the same file name, the cut taken out
            seats.Cell(hall).NavigationMeshes.Clear();
            s.Order.Rewrite(seats);
            Directory.CreateDirectory(At("restored"));
            File.Copy(s.Order.Paths[seats.Key], At("restored", seats.FileName));
        }
        byte[] empty = EmptyModel();
        foreach (var model in s.F.Meshes.Keys)
        {
            string at = At("instance", "mods", "BaseMod", model.StartsWith("meshes", StringComparison.OrdinalIgnoreCase) ? model : Path.Combine("meshes", model));
            Directory.CreateDirectory(Path.GetDirectoryName(at)!);
            File.WriteAllBytes(at, empty);
        }
        string profile = At("instance", "profiles", Profile);
        var names = plugins.Select(p => p.Item1.FileName).ToList();
        File.WriteAllLines(Path.Combine(profile, "modlist.txt"), ["+SeatsMod", "+CratesMod", "+BaseMod"]);
        File.WriteAllLines(Path.Combine(profile, "plugins.txt"), names.Select(n => "*" + n));
        File.WriteAllLines(Path.Combine(profile, "loadorder.txt"), names);
        void Order(string arm, List<string> list, List<string> mods) =>
            new CandidateFile(ConfigurationIdentity.CurrentSchema, arm, Profile, list, mods, [], CandidateFile.TextProvenance(new Dictionary<string, string> { ["arm"] = arm })).Write(At(arm + ".json"));
        Order(AccessArms.Combined, names, ["SeatsMod", "CratesMod", "BaseMod"]);
        // a plugin that is in no mod folder stands in the earlier load order's own list: that load order cannot be opened, and no other names it
        Order(AccessArms.WithoutSelection, failing == "earlier" ? [.. names[..2], "Gone.esp"] : names[..2], ["CratesMod", "BaseMod"]);
        new AccessArmOrders(AccessArmOrders.CurrentSchema, AccessArmOrders.InPlace, new(AccessArms.WithoutSelection, AccessArms.WithoutSelection + ".json"), new(AccessArms.Combined, AccessArms.Combined + ".json"),
                            [new AccessArmSelectionMod("SeatsMod", [seats.FileName], ["SeatsMod"])]).Write(At("arm-orders.json"));
        // a folder where the file of the mod's list with its masters alone would be written: that load order cannot be opened, and no other is touched
        if (failing == "masters") Directory.CreateDirectory(At("out", "synthesised-arms", "_ii__SeatsMod.json"));
        return (near.Key.ToString(), far.Key.ToString(), hall.Cell.ToString());
    }

    /// <summary>The program given the npc-access.json of an earlier run answers each row of it, the same from rooms judged now as from their saved results.</summary>
    [Fact]
    public void A_scan_given_an_earlier_result_answers_its_rows_from_judged_and_from_saved_rooms()
    {
        var (_, far, hall) = Instance("none", out _, false, cutSelected: true);
        Assert.Equal((0, ""), Probe(hall, "--saved-results", At("saved")));
        string first = At("first.json"); File.Copy(At("out", "npc-access.json"), first);
        var lost = Assert.Single(AccessJson.Read<AccessCheckResult>(File.ReadAllText(first))!.Uses, u => u.Use.Target == far);
        Assert.Equal(AccessOutcomeKind.Lost, lost.Outcome.Kind);
        string Answered(string store, bool reused, CauseStatus cause, UseStatus use)
        {
            Assert.Equal((0, ""), Probe(hall, "--saved-results", At(store), "--base", first));
            Assert.Equal(reused.ToString(), File.ReadAllLines(At("out", "reuse.tsv"))[1].Split('\t')[2]);
            var now = AccessJson.Read<AccessCheckResult>(File.ReadAllText(At("out", "npc-access.json")))!;
            Assert.Null(now.NothingCompared);
            var row = Assert.Single(now.BaseAnswers, r => r.Use.Target == far);
            Assert.Equal((cause, use), (row.Status!.Cause, row.Status.Use));
            return AccessJson.Write(now.BaseAnswers);
        }
        // nothing changed: a room with a lost use is judged afresh each time
        Assert.Equal(Answered("saved-cold", false, CauseStatus.StillBlocks, UseStatus.StillOutOfReach), Answered("saved", false, CauseStatus.StillBlocks, UseStatus.StillOutOfReach));
        // the same plugin, edited so that it cuts nothing: judged now, and from the saved room
        string edited = Assert.Single(Directory.GetFiles(At("restored")));
        File.Copy(edited, At("instance", "mods", "SeatsMod", Path.GetFileName(edited)), overwrite: true);
        Assert.Equal((0, ""), Probe(hall, "--saved-results", At("open")));
        Assert.Equal(Answered("open-cold", false, CauseStatus.Cleared, UseStatus.WorksAgain), Answered("open", true, CauseStatus.Cleared, UseStatus.WorksAgain));
        Assert.NotEqual(0, Probe(hall, "--fix-plugin", "Fix.esp").Exit);   // a fix is named for a comparison
    }

    /// <summary>A scan told to write where the earlier result lies is refused before it writes anything, by the folder's own name, by another spelling of it and through a junction; the earlier result keeps its bytes.</summary>
    [Theory]
    [InlineData("out")]
    [InlineData("OUT")]
    [InlineData("linked")]
    public void A_scan_never_writes_over_the_earlier_result_it_compares_with(string through)
    {
        var (_, _, hall) = Instance("none", out _, false, cutSelected: true);
        Assert.Equal((0, ""), Probe(hall));
        string earlier = At("out", "npc-access.json"), page = At("out", "npc-access.md");
        File.WriteAllText(earlier, File.ReadAllText(earlier) + "\n");   // the same result in other bytes, so that a file written over shows
        byte[] was = File.ReadAllBytes(earlier), pageWas = File.ReadAllBytes(page);
        if (through == "linked")
            using (var link = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", At("linked"), At("out")]) { CreateNoWindow = true, UseShellExecute = false })!) { link.WaitForExit(); Assert.Equal(0, link.ExitCode); }
        var (exit, errors) = Probe(hall, "--base", At(through, "npc-access.json"));
        Assert.Equal(was, File.ReadAllBytes(earlier)); Assert.Equal(pageWas, File.ReadAllBytes(page));
        Assert.Equal(2, exit);
        Assert.Equal($"npcaccessprobe did not start: the earlier result {At(through, "npc-access.json")} lies in the folder this scan writes to, {At("out")}, and could be written over; give this scan a results folder of its own with --output.", errors.Trim());
        if (through == "linked") Directory.Delete(At("linked"));
    }

    /// <summary>An earlier result that cannot be used ends nothing: the marker out of reach now is still reported, no row of the earlier scan is answered, and the result says why nothing was compared.</summary>
    [Fact]
    public void An_earlier_result_that_cannot_be_used_is_told_of_beside_the_whole_current_check()
    {
        var (_, far, hall) = Instance("none", out _, false, cutSelected: true);
        Assert.Equal((0, ""), Probe(hall));
        string whole = File.ReadAllText(At("out", "npc-access.json")), earlier = At("earlier.json");
        var bad = System.Text.Json.Nodes.JsonNode.Parse(whole)!;
        string With(string name, System.Text.Json.Nodes.JsonNode value) { var n = bad.DeepClone(); string key = n.AsObject().Single(p => p.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Key; n[key] = value; return n.ToJsonString(); }
        File.WriteAllText(earlier, whole);
        Assert.Equal((0, ""), Probe(hall, "--base", earlier));
        var both = AccessJson.Read<AccessCheckResult>(File.ReadAllText(At("out", "npc-access.json")))!;
        Assert.NotEmpty(both.BaseAnswers);
        foreach (var (text, why) in new[]
        {
            (null, "its result file is no longer there."),
            (AccessJson.Write(both with { NothingCompared = "Nothing was compared." }), "its result file contradicts itself: it says that nothing was compared and holds answers all the same."),
            (whole[..(whole.Length / 2)], "its result file is damaged or in another format."),
            (With("implemented", false), "that scan did not carry out the NPC check."),
            (With("uses", new System.Text.Json.Nodes.JsonArray((System.Text.Json.Nodes.JsonNode?)null)), "a part of its saved result is missing or damaged."),
            (whole, (string?)null),
        })
        {
            File.Delete(earlier); if (text is not null) File.WriteAllText(earlier, text);
            Assert.Equal((0, ""), Probe(hall, "--base", earlier));
            var now = AccessJson.Read<AccessCheckResult>(File.ReadAllText(At("out", "npc-access.json")))!;
            Assert.Equal(why is null ? null : "Nothing was compared with the earlier scan: " + why, now.NothingCompared);
            Assert.Equal(AccessOutcomeKind.Lost, Assert.Single(now.Uses, u => u.Use.Target == far).Outcome.Kind);
            Assert.Equal(why is null, now.BaseAnswers.Count > 0);
            Assert.DoesNotContain(now.BaseAnswers, r => r.Status!.Cause == CauseStatus.Cleared);
            Assert.Single(AccessCauses.Findings([now]).Findings);
        }
    }

    /// <summary>The program itself, started with the arguments a scan gives it: its exit code and all it writes as errors.</summary>
    (int Exit, string Errors) Probe(string room, params string[] more)
    {
        var start = new System.Diagnostics.ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        start.ArgumentList.Add(typeof(npcaccessprobe::AccessNpcCheckRun).Assembly.Location);
        foreach (string a in Arguments(room, more)) start.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(start)!;
        var output = p.StandardOutput.ReadToEndAsync(); var errors = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(TimeSpan.FromMinutes(5))) { p.Kill(true); Assert.Fail("the check did not end in five minutes"); }
        _ = output.Result;
        return (p.ExitCode, errors.Result.ReplaceLineEndings("\n"));
    }

    string[] Arguments(string room, string[] more) =>
    [
        "--check", "--arm-orders", At("arm-orders.json"), "--instance", At("instance"), "--profile", Profile, "--game", At("game"), "--output", At("out"),
        "--calibration", AccessCalibrationTests.TestPath("test-measured.json"), "--diagnostic-calibration", "--cells", room,
        "--primitive-solidity", Path.Combine(AccessTestCalibrationGuardTests.BuildData(), "primitive-solidity.json"), .. more,
    ];

    [Theory]
    [InlineData("earlier", "without-selection", "The load order without the selected mods")]
    [InlineData("masters", "ii:seatsmod", "The load order with SeatsMod and its masters alone")]
    public void An_earlier_load_order_that_cannot_be_opened_leaves_only_the_uses_that_need_it_not_assessed(string failing, string setup, string named)
    {
        var (near, far, hall) = Instance(failing);
        Assert.Equal((0, ""), Probe(hall, "--saved-results", At("saved")));   // nothing is said as an error: the scan went on
        string page = File.ReadAllText(At("out", "npc-access.md"));
        // the page's own row of that load order says why it was not opened (the reason may run over several lines)
        string start = $"| `{setup}` | not built: ";
        int at = page.IndexOf(start, StringComparison.Ordinal);
        Assert.True(at >= 0, page);
        string why = page[(at + start.Length)..page.IndexOf(" | ", at + start.Length, StringComparison.Ordinal)];
        Assert.Contains(failing == "earlier" ? "Gone.esp" : "_ii__SeatsMod.json", why);
        Assert.Contains("| not settled for BaselineNotMeasured: as first reason, among all reasons | 1, 1 |", page);

        var result = AccessJson.Read<AccessCheckResult>(File.ReadAllText(At("out", "npc-access.json")))!;
        var use = Assert.Single(result.Uses, u => u.Use.Target == far);
        Assert.Equal((AccessOutcomeKind.NotAssessed, NotAssessedCode.BaselineNotMeasured), (use.Outcome.Kind, use.Outcome.Reason?.Code));
        string target = use.Outcome.Reason!.Parts["target"];
        Assert.StartsWith("Sv7Idle", target);
        Assert.Equal($"{named} could not be built: its plugins could not be read ({why}). Whether {target} was within reach before depends on that load order.", use.Outcome.Reason.Sentence);
        Assert.Equal(AccessOutcomeKind.Accessible, Assert.Single(result.Uses, u => u.Use.Target == near).Outcome.Kind);
        Assert.Equal(2, result.Uses.Count(u => u.Use.Target == near || u.Use.Target == far));

        // the room's saved result holds the same two answers
        string saved = Assert.Single(Directory.GetFiles(AccessSavedResults.FolderOf(At("saved"), hall), "*.json"));
        string body = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(saved))!["body"]!.GetValue<string>();
        var kept = AccessJson.Read<AccessSavedRun.RoomAnswers>(System.Text.Json.Nodes.JsonNode.Parse(body)!["result"]!.GetValue<string>())!;
        Assert.Equal(use.Outcome.Reason.Sentence, Assert.Single(kept.Uses, u => u.Use.Target == far).Outcome.Reason?.Sentence);

        // what the app lists for it: the joined result's one reason
        var join = AccessJoin.Join(Scene.Receipt(result, arms: result.Configuration!.Arms), Scene.Receipt(result with { Kind = AccessCheckKind.PlayerAccess, Uses = [] }, AccessProgramState.Skipped), []);
        Assert.Equal(use.Outcome.Reason.Sentence.Replace(target, "Sv7Idle"), Assert.Single(join.NotSettledGroups, g => g.Code == NotAssessedCode.BaselineNotMeasured).Words.Text);
    }

    /// <summary>What npcaccessprobe --end-states prints where one room stopped at the time limit and another holds a use whose reason could not be named:
    /// a line and a number for each. Neither room is written down as done, and the next run judges both.</summary>
    [Fact]
    public void The_end_states_run_prints_the_time_limit_and_a_reason_not_named_apart()
    {
        var (_, far, hall) = Instance("nothing", out string other, twoHalls: true);
        int thrown = 0, asked = 0;
        var said = new List<string>();
        var input = new npcaccessprobe::AccessEndStatesRun.Input(At("arm-orders.json"), At("instance"), Profile, At("game"), At("ends"), AccessCalibrationTests.TestPath("test-measured.json"),
            Path.Combine(AccessTestCalibrationGuardTests.BuildData(), "primitive-solidity.json"), new HashSet<string> { hall, other }, null, null);
        Directory.CreateDirectory(At("ends"));
        string end = npcaccessprobe::AccessEndStatesRun.Run(input with
        {
            Options = (room, o) => room == other ? o with { Stop = () => { asked++; return true; } }
                : o with { Naming = use => { if (use.Contains(far, StringComparison.Ordinal)) { thrown++; throw new InvalidOperationException("the test's own fault."); } } },
        }, said.Add);
        Assert.True(thrown > 0, "no reason was named for the far marker, so nothing was tried");
        Assert.True(asked > 0, "the second hall was never judged, so nothing stopped at the time limit: " + string.Join(" / ", said) + " / " + end);
        Assert.Equal(["   1 room was left at the time limit; the next run goes on with it.",
                      "   1 use could not be explained, because a reason could not be named (the test's own fault); the next run checks it again."], said.Where(l => l.Contains("the next run", StringComparison.Ordinal)));
        Assert.StartsWith("0 rooms judged now (0 in which the check stopped), 0 before, 1 left at the budget; ", end);
        string[] Done() => [.. File.ReadLines(At("ends", "rooms.tsv")).Skip(1).Select(l => l.Split('\t')[0]).Order(StringComparer.Ordinal)];
        Assert.Empty(Done());
        npcaccessprobe::AccessEndStatesRun.Run(input, _ => { });
        Assert.Equal(new[] { hall, other }.Order(StringComparer.Ordinal), Done());
    }

    /// <summary>reuse.tsv says of a room apart whether a result of it is saved and whether its check finished every use: a room whose result
    /// could not be saved is complete and not saved.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_table_of_rooms_says_whether_each_was_saved_and_whether_it_was_complete(bool canSave)
    {
        var (_, _, hall) = Instance("nothing");
        string folder = AccessSavedResults.FolderOf(At("saved"), hall);
        if (!canSave) { Directory.CreateDirectory(At("saved")); File.WriteAllText(folder, "a file where the room's folder would be"); }
        Assert.Equal((0, ""), Probe(hall, "--saved-results", At("saved")));
        Assert.Equal(canSave, Directory.Exists(folder));
        var lines = File.ReadAllLines(At("out", "reuse.tsv")).Select(l => l.Split('\t')).ToList();
        Assert.Equal(new[] { "room", "place", "reused", "saved", "complete", "same as saved", "why", "key parts that changed" }, lines[0]);
        Assert.Equal(new[] { hall, "Sv7Hall", "False", canSave.ToString(), "True", "-" }, Assert.Single(lines.Skip(1))[..6]);
    }

    /// <summary>With the evaluation's own rooms, as the app starts it, the earlier load order is needed to say which rooms those are: the run ends
    /// with its exit code and writes no result, and says which load order it was in the modder's words.</summary>
    [Fact]
    public void A_scan_of_the_evaluations_own_rooms_ends_when_the_earlier_load_order_cannot_be_opened()
    {
        var (_, _, hall) = Instance("earlier");
        var (exit, errors) = Probe(hall, "--evaluated-rooms");
        Assert.Equal((2, $"""
            npcaccessprobe could not finish: The load order without the selected mods could not be opened (its plugins could not be read (The without-selection arm's order could not be resolved: without-selection.json describes an order this run will not evaluate:
               - candidate names 'Gone.esp', but no mod folder, the overwrite layer or the game Data folder provides a file by that name. A missing plugin is a DIFFERENT order, not this one)), so there is nothing to compare the load order with; check the named input and run it again.

            """.ReplaceLineEndings("\n")), (exit, errors));
        Assert.False(File.Exists(At("out", "npc-access.json")));
    }

    /// <summary>A reason saved before the load order that failed was named: it keeps the name, the target and the cause it has, and says of no
    /// load order that it was the one; a value it lacks is said to be missing.</summary>
    [Theory]
    [InlineData("""{ "mod": "without-selection", "target": "a chair", "why": "Gone.esp is missing" }""", "without-selection", "a chair", "Gone.esp is missing")]
    [InlineData("""{ "mod": "A and B", "why": "Gone.esp is missing" }""", "A and B", "the target", "Gone.esp is missing")]
    [InlineData("""{ "mod": "A", "target": "a chair" }""", "A", "a chair", "the cause was not saved")]
    public void A_reason_saved_before_the_load_order_was_named_keeps_what_it_has(string parts, string mod, string target, string why)
    {
        var r = AccessJson.Read<NotAssessedReason>($$"""{ "code": "BaselineNotMeasured", "parts": {{parts}} }""");
        Assert.Equal(NotAssessedCode.EarlierScanWithoutValues, r.Code);
        Assert.Equal($"The earlier scan recorded that a setup listed under {mod} could not be built: {why}. It saved no description of that setup, so it cannot show whether {target} was within reach before.", r.Sentence);
        Assert.Null(AccessWording.Problem(r.Words));
        Assert.Equal(r, AccessJson.Read<NotAssessedReason>(AccessJson.Write(r)));
    }

    [Fact]
    public void Each_earlier_load_order_is_named_as_what_it_holds()
    {
        Assert.Equal("The load order without the selected mods", AccessPreviousState.OfArm(AccessArms.WithoutSelection).Words);
        Assert.Equal("The load order with the selected mods' masters alone", AccessPreviousState.OfArm(AccessArms.Dependencies).Words);
        Assert.Equal("The load order with A.esp as the only selected mod besides its masters", AccessPreviousState.ModsOwnArm("A.esp").Words);
        Assert.Equal("The load order with A.esp, B.esp and C.esp as the only selected mods besides their masters", AccessPreviousState.ModsOwnArm("A.esp", "B.esp", "C.esp").Words);
        Assert.Equal("The load order with A.esp and its masters alone", AccessPreviousState.MastersAlone("A.esp").Words);
    }
}

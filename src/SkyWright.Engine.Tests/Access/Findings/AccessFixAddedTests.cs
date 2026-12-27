using SkyWright.Engine;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>A recheck after a fix was added to the load order: the plugins named as the fix may differ between the two
/// selections and nothing else may.</summary>
public class AccessFixAddedTests
{
    static readonly RepairUnit Hall = Nav("000D01");
    static AccessUse Chair(int i) => Npc($"000A{i:00}");
    static AccessSelectedMod Mod(string name, params string[] plugins) => new(name, plugins, [$@"mods\{name}"]);
    static readonly AccessSelectedMod Halls = Mod("Narrow Halls", "Strip.esp"), Patch = Mod("Narrow Halls Patch", "Fix.esp");
    static AccessConfigurationIdentity Of(params AccessSelectedMod[] mods) => Cfg() with { Arms = AccessArmSelection.InPlace(mods) };

    static string? Refused(AccessConfigurationIdentity a, AccessConfigurationIdentity b, params string[] fix) => AccessConfigurationIdentity.RefuseComparison(a, b, fix)?.Established;

    [Fact]
    public void Only_the_plugins_named_as_the_fix_may_differ_between_the_two_selections()
    {
        Assert.Null(Refused(Of(Halls), Of(Halls, Patch), "Fix.esp"));
        Assert.Null(Refused(Of(Halls, Patch), Of(Halls), "FIX.ESP"));                                             // taken away again
        Assert.Null(Refused(Of(Halls), Of(Halls with { Plugins = ["Strip.esp", "Fix.esp"] }), "Fix.esp"));        // saved into the mod's own folder
        Assert.Null(Refused(Of(Halls, Patch), Of(Halls, Patch with { Plugins = ["Fix 2.esp"] }), "Fix.esp", "Fix 2.esp"));

        // nothing named, or another plugin named
        Assert.Equal("The selected mods differ: Narrow Halls Patch only in the second.", Refused(Of(Halls), Of(Halls, Patch)));
        Assert.Equal("The selected mods differ: Narrow Halls Patch only in the second.", Refused(Of(Halls), Of(Halls, Patch), "Other.esp"));
        // the fix and something else
        Assert.Equal("The selected mods differ: Rugs only in the second.", Refused(Of(Halls), Of(Halls, Patch, Mod("Rugs", "Rugs.esp")), "Fix.esp"));
        Assert.Equal("The selected mods differ: Narrow Halls only in the first result.", Refused(Of(Halls, Patch), Of(Patch), "Fix.esp"));
        Assert.Equal("The selected mods differ: Narrow Halls Patch only in the second.", Refused(Of(Halls), Of(Halls, Patch with { Plugins = ["Fix.esp", "More.esp"] }), "Fix.esp"));
        Assert.Equal("The selected mod Narrow Halls has other plugins or folders in the first result than in the second: Extra.esp only in the second.",
                     Refused(Of(Halls), Of(Halls with { Plugins = ["Strip.esp", "Extra.esp", "Fix.esp"] }), "Fix.esp"));
        Assert.Equal(@"The selected mod Narrow Halls has other plugins or folders in the first result than in the second: mods\elsewhere only in the second; mods\Narrow Halls only in the first result.",
                     Refused(Of(Halls), Of(Halls with { Folders = [@"mods\elsewhere"] }, Patch), "Fix.esp"));
        // naming the fix excuses nothing but the selection
        Assert.Equal("The access calibration file differs between the two results.", Refused(Of(Halls), Of(Halls, Patch) with { CalibrationSha256 = "bbbb" }, "Fix.esp"));
        var floor = new ShapeDependency(@"meshes\floor.nif", "Skyrim - Meshes0.bsa", "0101");
        Assert.Equal(@"The shape floor.nif was read from Skyrim - Meshes0.bsa in the first result and from Narrow Halls Patch in the second.",
                     Refused(Of(Halls) with { Shapes = [floor] }, Of(Halls, Patch) with { Shapes = [floor with { Provider = "Narrow Halls Patch" }] }, "Fix.esp"));
    }

    // ---- the recheck, through the saved file ----

    static ResultBuilder Run(int blocked, params AccessSelectedMod[] mods)
    {
        var b = new ResultBuilder(AccessCheckKind.NpcAccess, Of(mods));
        for (int i = 1; i <= 3; i++) if (i <= blocked) b.Lost(Chair(i), new Rep([Hall], Restores: [Edge(1, 2)])); else b.Accessible(Chair(i));
        return b;
    }

    static AccessCheckFile File(ResultBuilder npc) => new(AccessCheckKind.NpcAccess, AccessProgramState.Ran, AccessArms.Combined, "inputs-1") { ResultText = AccessJson.Write(npc.Build()) };
    static readonly AccessCheckFile NoPlayer = new(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, "", "") { Why = "The player check was not planned in this run, so its uses are not in this view." };
    static string Earlier(ResultBuilder npc) => AccessJoinFile.Write(AccessJoinStep.Make(File(npc), NoPlayer, [], AccessWordsTests.Names));

    /// <summary>The recheck as a run reopened later reads it.</summary>
    static AccessRecheckResult Recheck(string earlier, ResultBuilder after, params string[] fix) =>
        AccessJoinFile.ReadRecheck(AccessJoinFile.WriteRecheck(AccessJoinStep.Recheck(earlier, File(after), NoPlayer, names: AccessWordsTests.Names, fixPlugins: fix).Saved!))!.Recheck;

    static string Says(AccessRecheckResult r) =>
        string.Join(", ", r.Members.Select(m => m.State).GroupBy(s => s).OrderBy(g => g.Key.ToString(), StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}")) + "; " + string.Join(", ", r.Warnings.Select(w => w.Cleared ? "cleared" : "not cleared"));

    /// <summary>A scan that looked past unmeasured head room and one that did not name other steps and reasons for the same uses: a recheck of one by the
    /// other is refused and says so, and shows no use as mended or changed. Two scans of one kind are compared.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(null, false)]
    public void A_recheck_between_a_scan_that_looked_past_head_room_and_one_that_did_not_is_refused(bool? first, bool? then)
    {
        ResultBuilder With(int blocked, bool? past)
        {
            var b = new ResultBuilder(AccessCheckKind.NpcAccess, Of(Halls) with { PastHeadRoom = past });
            for (int i = 1; i <= 3; i++) if (i <= blocked) b.Lost(Chair(i), new Rep([Hall], Restores: [Edge(1, 2)])); else b.Accessible(Chair(i));
            return b;
        }
        var r = Recheck(Earlier(With(3, first)), With(0, then));
        Assert.Equal(first is null ? "One of the two results does not say whether its NPC check looked for other obstacles past head room the lab has not measured."
            : $"The NPC check looked for other obstacles past head room the lab has not measured in the {(first == true ? "first" : "second")} result and not in the other.", r.Refusal?.Established);
        Assert.Equal("3 NotMeasured; not cleared", Says(r));
        Assert.Equal("3 ClearAgain; cleared", Says(Recheck(Earlier(With(3, then)), With(0, then))));
        Assert.Null(AccessWording.Problem(r.Refusal!));
    }

    [Fact]
    public void A_full_repair_a_partial_one_and_the_undo_are_answered_with_the_fix_named()
    {
        var full = Recheck(Earlier(Run(3, Halls)), Run(0, Halls, Patch), "Fix.esp");
        Assert.Null(full.Refusal);
        Assert.Equal("3 ClearAgain; cleared", Says(full));
        Assert.Equal(["Fix.esp"], full.FixPlugins);
        Assert.Equal("2 ClearAgain, 1 StillBlocked; not cleared", Says(Recheck(Earlier(Run(3, Halls)), Run(1, Halls, Patch), "Fix.esp")));
        // the fix taken out again: the partial run's one row is still blocked, and against the first run nothing is cleared
        Assert.Equal("1 StillBlocked; not cleared", Says(Recheck(Earlier(Run(1, Halls, Patch)), Run(3, Halls), "Fix.esp")));
        Assert.Equal("3 StillBlocked; not cleared", Says(Recheck(Earlier(Run(3, Halls)), Run(3, Halls), "Fix.esp")));
    }

    [Fact]
    public void A_recheck_in_which_something_else_also_changed_is_refused_by_name_and_clears_nothing()
    {
        foreach (var (after, fix, want) in new[]
        {
            (Run(0, Halls, Patch), Array.Empty<string>(), "The selected mods differ: Narrow Halls Patch only in the second."),
            (Run(0, Halls, Patch, Mod("Rugs", "Rugs.esp")), ["Fix.esp"], "The selected mods differ: Rugs only in the second."),
        })
        {
            var r = Recheck(Earlier(Run(3, Halls)), after, fix);
            Assert.Equal(want, r.Refusal?.Established);
            Assert.Equal("3 NotMeasured; not cleared", Says(r));
            Assert.All(r.Members, m => Assert.Contains(want, m.Words));
            Assert.Null(AccessWording.Problem(r.Refusal!));
        }
    }

    [Fact]
    public void The_two_results_themselves_are_compared_with_the_fix_named()
    {
        var (before, after) = (Run(3, Halls).Build(), Run(0, Halls, Patch).Build());
        Assert.NotNull(AccessRecheck.Refusal(before, after));
        Assert.Null(AccessRecheck.Refusal(before, after, ["Fix.esp"]));
    }
}

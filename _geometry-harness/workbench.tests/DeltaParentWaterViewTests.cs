using SkyWright.Core;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Item 14 of view round 3 (the coordinator's ruling of 2026-11-30, for the owner's review): the record conflict
/// view over the core's held-back water height, on the measured shape (WaterMod raises the exterior cell, Unaware restores
/// it and wins). The row's state is read from the core's data (ParentRow.Why "held back", HeldBack, Warning), never from
/// the element's name.</summary>
public sealed partial class DeltaParentTests
{
    RecordConflictState WaterView()
    {
        MakeExterior(new Dictionary<string, float?> { ["DeltaMaster"] = DefaultWrap, ["WaterMod"] = Raised });
        var resolver = LoadOrderResolver.Build(WaterOrder.Select(PluginPath).ToList());
        return new RecordConflictState(new CoreParentRecordSource(resolver, _cell, Path.Combine(Output, "(new patch)", "DeltaPatch.esp")));
    }

    static RecordRow Water(RecordConflictState s) => s.Rows.Single(r => r.Property == "WaterHeight");

    [Fact]
    public void AHeldBackRowIsItsOwnStateNotAConflictAndDoesNotCount()
    {
        var s = WaterView();
        var w = Water(s);
        Assert.Equal((PatchFrom.HeldBack, "Unaware.esp"), (w.Patch.From, w.Patch.Plugin));   // the copy the game uses today
        Assert.Equal("the worldspace's default", w.Patch.Value!.Text);
        Assert.False(w.Conflict); Assert.False(w.Undecided); Assert.Null(w.CannotWrite); Assert.Null(w.Why);
        Assert.StartsWith("WaterMod.esp changed the water height of this cell;", w.HeldBack);   // the core's sentence, shown under the row
        Assert.True(w.Cells.Single(c => c.Plugin == "WaterMod.esp").NotTaken);
        Assert.Contains(s.Shown, r => r.Property == "WaterHeight");   // under "Rows that differ"
        Assert.Equal(0, s.OpenValues);                                 // the count beside Write patch and the badge: nothing to choose
        Assert.Equal(0, s.OpenConflicts);
        Assert.Contains("No conflicts are open", s.OpenSentence);
    }

    [Fact]
    public void AHeldBackRowCanBeTakenWithTheCoresWarningAndUndoneBackToHeldBack()
    {
        var s = WaterView();
        Assert.Null(s.Take("WaterHeight", "WaterMod.esp"));
        var w = Water(s);
        Assert.Equal((PatchFrom.Chosen, "WaterMod.esp"), (w.Patch.From, w.Patch.Plugin));
        Assert.Null(w.HeldBack);
        Assert.Contains("carried into this cell only", w.Warning);   // the core's warning, shown under the row
        Assert.Equal(0, s.OpenValues);
        Assert.Null(s.Undo("WaterHeight"));
        Assert.Equal(PatchFrom.HeldBack, Water(s).Patch.From);
        Assert.Null(Water(s).Warning);
    }

    /// <summary>The held-back row drawn with the app's theme, and the same row taken with the core's warning: two PNGs when
    /// WB_RECORD_VIEW_SHOTS names a folder (as the worked example's pictures).</summary>
    [Fact, Trait("tier", "render")]
    public void TheViewDrawsAHeldBackRowAndItsTake()
    {
        var shots = Environment.GetEnvironmentVariable("WB_RECORD_VIEW_SHOTS");
        var s = WaterView();
        RecordConflictViewTests.Draw(s, shots, "g-held-back-water-height.png");
        Assert.Null(s.Take("WaterHeight", "WaterMod.esp"));
        RecordConflictViewTests.Draw(s, shots, "h-held-back-water-height-taken.png");
    }

    [Fact]
    public void AllPropertiesLeavesAHeldBackRowAsTheGameShowsItAndSaysSo()
    {
        var s = WaterView();
        var said = s.TakeAll("WaterMod.esp");
        Assert.Equal(PatchFrom.HeldBack, Water(s).Patch.From);
        Assert.DoesNotContain(s.Takes, t => t.Property == "WaterHeight");
        Assert.NotEmpty(s.Takes);   // the other rows were taken
        Assert.Contains("; the water height was left as the game shows it: take it on its own row if you mean to.", said);
        int holding = s.Rows.Count(r => r.Cells.Any(c => c.Plugin == "WaterMod.esp" && c.Value is not null));
        Assert.Contains($"for {holding - 1} of {holding} properties", said);
        Assert.DoesNotContain("\n", said);
    }
}

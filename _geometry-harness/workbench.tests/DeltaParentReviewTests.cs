using SkyWright.Core;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Xunit;

namespace WorkbenchTests;

/// <summary>The independent review of the delta-parent core (CLAUDE-REVIEW-delta-parents-core.md) and the coordinator's
/// rulings on it (Transfer.MD, 2026-11-30 17:26:35), on the worked example's fixture.</summary>
public sealed partial class DeltaParentTests
{
    static readonly ModKey LuxKey = ModKey.FromNameAndExtension("Lux.esp");
    static readonly ModKey CityKey = ModKey.FromNameAndExtension("CityMod.esp");
    static readonly ModKey WaterKey = ModKey.FromNameAndExtension("WaterMod.esp");

    // ---- M1: a plugin's change is measured against what its masters together give ----

    /// <summary>`LuxWater Patch.esp` masters Skyrim, Lux and WaterMod and keeps the vanilla lighting with WaterMod's water.
    /// It knew Lux's lighting and set it back: that is its own change, it overrules Lux, and the vanilla lighting is what
    /// the patch carries (the review's M1; before, its newest master WaterMod alone was its made-from, so it "changed
    /// nothing" and Lux's lighting was written silently).</summary>
    [Fact]
    public void APatchMasteringLuxAndWaterModThatKeepsVanillaLightingOverrulesLux()
    {
        Save(Variant("LuxWater Patch", c => c.WaterHeight = ModWater), Master, LuxKey, WaterKey);
        var o = CoreApply(null, false, "DeltaMaster.esm", "Lux.esp", "WaterMod.esp", "LuxWater Patch.esp");
        Assert.True(o.Success, o.Error);
        var cell = WrittenCell(out var masters);
        Assert.Equal(VanillaAmbient.ToArgb(), cell.Lighting!.AmbientColor.ToArgb());
        Assert.Equal(ModWater, cell.WaterHeight);
        Assert.Contains("LuxWater Patch.esp", masters);
        var plan = Assert.Single(o.ParentPlans);
        var change = Assert.Single(plan.Changes, c => c.Property == "Lighting.AmbientColor" && c.Plugin == "LuxWater Patch.esp");
        Assert.Equal("Lux.esp", change.MadeFrom);   // measured against Lux's value, which it knew
        Assert.Equal(new[] { "DeltaMaster.esm", "Lux.esp", "WaterMod.esp" }, plan.MadeFromOf["LuxWater Patch.esp"]);
        var row = plan.Rows.Single(r => r.Element == "Lighting.AmbientColor");
        Assert.Equal(("LuxWater Patch.esp", "change"), (row.Result, row.Why));
        // its water height agrees with WaterMod's change: no change of its own there
        Assert.DoesNotContain(plan.Changes, c => c.Property == "WaterHeight" && c.Plugin == "LuxWater Patch.esp");
    }

    /// <summary>A resolution patch mastering Lux and CityMod, whose lighting changes conflict, keeps CityMod's value: its
    /// masters conflict and it holds one of their values, so that is its own change superseding both. No question is
    /// asked; the patch carries CityMod's value by that patch's choice.</summary>
    [Fact]
    public void AResolutionPatchThatKeepsCityModsLightingSettlesTheConflict()
    {
        MakeCityModLighting();
        Save(Variant("Resolve", c => c.Lighting!.AmbientColor = CityAmbient), Master, LuxKey, CityKey);
        var o = CoreApply(null, false, "DeltaMaster.esm", "Lux.esp", "CityMod.esp", "Resolve.esp", "WaterMod.esp");
        Assert.True(o.Success, o.Error);
        Assert.Empty(o.ParentConflicts);
        var cell = WrittenCell(out var masters);
        Assert.Equal(CityAmbient.ToArgb(), cell.Lighting!.AmbientColor.ToArgb());
        Assert.Equal(ModWater, cell.WaterHeight);
        Assert.Contains("Resolve.esp", masters);
        var row = Assert.Single(o.ParentPlans).Rows.Single(r => r.Element == "Lighting.AmbientColor");
        Assert.Equal(("Resolve.esp", "change"), (row.Result, row.Why));
        var change = Assert.Single(Assert.Single(o.ParentPlans).Changes, c => c.Plugin == "Resolve.esp");
        Assert.Null(change.MadeFrom);   // its masters conflict: no one value it was made from
        Assert.Contains("Lux.esp", change.Old.Text); Assert.Contains("CityMod.esp", change.Old.Text);
    }

    /// <summary>Three plugins changing the lighting, where Lux is among LuxFix's masters and CityMod is not: LuxFix
    /// overrules Lux; CityMod and LuxFix do not know each other, so they conflict. Where LuxFix keeps Lux's value, it
    /// agrees with Lux, and Lux and CityMod conflict.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APluginThatMastersOneOfTwoChangersStillConflictsWithTheOther(bool ownValue)
    {
        MakeCityModLighting();
        var fix = System.Drawing.Color.FromArgb(0, 9, 9, 9);
        Save(Variant("LuxFix", c => c.Lighting!.AmbientColor = ownValue ? fix : LuxAmbient), Master, LuxKey);
        var o = CoreApply(null, false, "DeltaMaster.esm", "Lux.esp", "CityMod.esp", "LuxFix.esp");
        Assert.False(o.Success);
        var conflict = Assert.Single(o.ParentConflicts);
        Assert.Equal(ownValue ? new[] { "CityMod.esp", "LuxFix.esp" } : new[] { "Lux.esp", "CityMod.esp" }, conflict.Changes.Select(c => c.Plugin));
    }
}

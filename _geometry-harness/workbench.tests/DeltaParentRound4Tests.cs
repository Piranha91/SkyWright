using SkyWright.Core;
using SkyWright.Patch;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Xunit;

namespace WorkbenchTests;

/// <summary>Codex's review of core 3 (C:/hc-runs/2026-11-30-decouple-coord/CODEX-REVIEW-delta-parents-core3.md): its
/// must-fixes and other findings, each reproduced at the boundary the app and the tools write through.</summary>
public sealed partial class DeltaParentTests
{
    /// <summary>Broken.esp: a copy of the cell with its own water height, beside a package whose PKCU is cut short, so the
    /// index excludes the plugin as unreadable (the shape of CarriedParentWinnerTests' excluded plugin).</summary>
    void MakeBroken()
    {
        var bad = new SkyrimMod(new ModKey("Broken", ModType.Plugin), SkyrimRelease.SkyrimSE);
        var copy = _vanilla.DeepCopy(); copy.WaterHeight = 321; PutCell(bad, copy);
        bad.Packages.AddNew().EditorID = "BrokenParentPackage";
        Save(bad, Master);
        var path = PluginPath("Broken.esp");
        var bytes = File.ReadAllBytes(path);
        int pos = bytes.AsSpan().IndexOf("PKCU"u8); Assert.True(pos >= 0);
        BitConverter.GetBytes((ushort)99).CopyTo(bytes, pos + 4); File.WriteAllBytes(path, bytes);
    }

    /// <summary>MF1: the patch's cell equals WaterMod's, the readable winner below it; Broken.esp, excluded as unreadable,
    /// also holds the cell with another water height. Below the patch it may be the copy the game uses, and it was never
    /// compared: undo of the last child keeps the cell, with its masters, and says why. Above the patch (in the order) it is
    /// no concern and the cell goes. Outside the order the patch sees the whole order, so the cell stays.</summary>
    [Theory]
    [InlineData("below, patch in the order")]
    [InlineData("above, patch in the order")]
    [InlineData("patch outside the order")]
    public void UndoKeepsAParentAnUnreadablePluginMayWin(string shape)
    {
        Assert.True(CoreApply(null, false, "DeltaMaster.esm", "WaterMod.esp").Success);
        MakeBroken();
        var order = shape switch
        {
            "below, patch in the order" => new[] { PluginPath("DeltaMaster.esm"), PluginPath("WaterMod.esp"), PluginPath("Broken.esp"), PatchPath },
            "above, patch in the order" => new[] { PluginPath("DeltaMaster.esm"), PluginPath("WaterMod.esp"), PatchPath, PluginPath("Broken.esp") },
            _ => new[] { PluginPath("DeltaMaster.esm"), PluginPath("WaterMod.esp"), PluginPath("Broken.esp") },
        };
        WritePatchBuilder.RemovalOutcome removed;
        using (var r = LoadOrderResolver.Build(order.ToList()))
            removed = WritePatchBuilder.RemoveRecords(r, new[] { _child }, PatchPath);
        Assert.True(removed.Success, removed.Error);
        if (shape.StartsWith("above"))
        {
            Assert.Contains(removed.Removed, x => x.Target == _cell);
            return;
        }
        Assert.DoesNotContain(removed.Removed, x => x.Target == _cell);
        Assert.Contains($"the cell {FormIdToken.Of(_cell)} stays in the patch: whether it equals the copy the game uses without it cannot be told, since Broken.esp also holds it below the patch and could not be read this session", removed.Note);
        Assert.Contains("WaterMod.esp", WrittenCellMasters());
        using var written = SkyrimMod.CreateFromBinaryOverlay(PatchPath, SkyrimRelease.SkyrimSE);
        Assert.Equal(ModWater, written.EnumerateMajorRecords<ICellGetter>().Single().WaterHeight);
    }
}

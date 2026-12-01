using SkyWright.Core;
using SkyWright.Patch;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using Xunit;

namespace WorkbenchTests;

/// <summary>The water-height rule (the coordinator's ruling of 2026-11-30, decisions row 167, for the owner's review), after
/// the in-game test (C:/hc-runs/2026-11-30-water-height-ingame/RESULT.md): a patch that carried one exterior cell with
/// WaterMod's raised water left a straight step in the sea at the border with the neighbour it did not carry. The measured
/// shape: WaterMod raises cells A and B, Unaware (made from the master alone) restores both and wins, and a fix lands in A.
/// An exterior cell's water height is never forwarded on its own: the patch keeps the level the game shows today, the row is
/// held back naming WaterMod, and the write goes ahead; a take is still the modder's choice, written with a warning.
/// Outdoors 3.4e38, 4294953216 and an absent water height are one value; -2147483648 ("no water") and numbers are not.</summary>
public sealed partial class DeltaParentTests
{
    // the values as the plugin file stores them (table.md of the in-game run): c9ff7f4f, ffff7f7f, 000000cf
    static readonly float DefaultWrap = BitConverter.UInt32BitsToSingle(0x4F7FFFC9);   // 4294953216
    static readonly float DefaultMax = BitConverter.UInt32BitsToSingle(0x7F7FFFFF);    // 3.4e38
    static readonly float NoWater = BitConverter.UInt32BitsToSingle(0xCF000000);       // -2147483648
    const float Raised = -13600;
    static readonly string[] WaterOrder = { "DeltaMaster.esm", "WaterMod.esp", "Unaware.esp" };

    FormKey CellB => new(Master, 0x950);

    /// <summary>Every plugin's cell made the exterior cell A of one worldspace, beside a neighbour B, both with the plugin's
    /// water height (the master's where the map names none; null is a cell without one); Unaware.esp added, made from the
    /// master alone.</summary>
    void MakeExterior(IReadOnlyDictionary<string, float?> water)
    {
        Save(Variant("Unaware", _ => { }), Master);
        foreach (var path in Directory.GetFiles(Mods, "*.es?", SearchOption.AllDirectories))
        {
            var mod = SkyrimMod.CreateFromBinary(path, SkyrimRelease.SkyrimSE);
            var a = mod.EnumerateMajorRecords<Cell>().Single();
            mod.Cells.Records.Clear(); a.Flags &= ~Cell.Flag.IsInteriorCell;
            float? level = water.TryGetValue(mod.ModKey.Name, out var w) ? w : water["DeltaMaster"];
            a.WaterHeight = level;
            var b = new Cell(CellB, SkyrimRelease.SkyrimSE) { EditorID = "DeltaCellB", WaterHeight = level, Grid = new CellGrid { Point = new P2Int(1, 0) } };
            var world = new Worldspace(new FormKey(Master, 0x900), SkyrimRelease.SkyrimSE) { EditorID = "DeltaWorld" };
            var sub = new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock };
            sub.Items.Add(a); sub.Items.Add(b);
            var block = new WorldspaceBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock };
            block.Items.Add(sub); world.SubCells.Add(block);
            mod.Worldspaces.Add(world);
            var fileMasters = mod.ModHeader.MasterReferences.Select(m => m.Master).ToArray();   // each plugin keeps its own masters
            mod.BeginWrite.ToPath(path).WithLoadOrder(fileMasters)
                .WithKnownMasters(fileMasters.Select(k => new KeyedMasterStyle(k, MasterStyle.Full)).ToArray()).WithExtraIncludedMasters(fileMasters).Write();
        }
    }

    static uint Bits(float? v) => BitConverter.SingleToUInt32Bits(v ?? float.NaN);

    ParentRow WaterRow(WritePatchBuilder.PatchOutcome o) =>
        o.ParentPlans.Single(p => p.Record == _cell).Rows.Single(r => r.Element == "WaterHeight");

    [Fact]
    public void AnExteriorCellKeepsTheWaterHeightTheGameShowsToday()
    {
        MakeExterior(new Dictionary<string, float?> { ["DeltaMaster"] = DefaultWrap, ["WaterMod"] = Raised });
        var o = CoreApply(null, false, WaterOrder);
        Assert.True(o.Success, o.Error);
        Assert.Empty(o.ParentConflicts);
        var cell = WrittenCell(out var masters);
        Assert.Equal(_cell, cell.FormKey);
        Assert.Equal(0x4F7FFFC9u, Bits(cell.WaterHeight));   // Unaware's bytes, the level the game shows today
        Assert.DoesNotContain("WaterMod.esp", masters);
        var row = WaterRow(o);
        Assert.Equal(("Unaware.esp", "held back"), (row.Result, row.Why));
        Assert.Equal(new[] { "WaterMod.esp" }, row.ChangedBy);
        Assert.Equal(new[] { "WaterMod.esp" }, row.NotTaken);
        Assert.Contains($"in cell {FormIdToken.Of(_cell)}, WaterMod.esp changed the water height of this cell; SkyWright keeps the water height the game shows today", o.Warning);
        Assert.Contains("the game shows today (the worldspace's default level, from Unaware.esp), because carrying it into one cell would leave a step in the water at the border with its neighbouring cells", o.Warning);
        // a special value is shown in words, never as a number (the coordinator's wording ruling, 2026-11-30)
        Assert.Equal("the worldspace's default", row.Values["Unaware.esp"].Text);
        Assert.Equal("-13600", row.Values["WaterMod.esp"].Text);
        Assert.DoesNotContain("4294953216", o.Warning); Assert.DoesNotContain("E+09", o.Warning);
        Assert.Equal(new[] { "WaterMod.esp" }, row.HeldBack!.Plugins);   // [contract]
        Assert.StartsWith("WaterMod.esp changed the water height of this cell;", row.HeldBack.Sentence);   // [contract]
        Assert.Null(row.Warning);   // [contract]
    }

    [Fact]
    public void ATakeOfTheHeldBackWaterHeightIsWrittenWithAWarning()
    {
        MakeExterior(new Dictionary<string, float?> { ["DeltaMaster"] = DefaultWrap, ["WaterMod"] = Raised });
        var o = CoreApply(new[] { new ParentTake(_cell, "WaterHeight", "WaterMod.esp") }, false, WaterOrder);
        Assert.True(o.Success, o.Error);
        Assert.Equal(Raised, WrittenCell(out var masters).WaterHeight);
        Assert.Contains("WaterMod.esp", masters);
        var row = WaterRow(o);
        Assert.Equal(("WaterMod.esp", "taken"), (row.Result, row.Why));
        Assert.Contains("the water height taken from WaterMod.esp (-13600) is carried into this cell only; its neighbouring cells keep their own", o.Warning);
        Assert.Null(row.HeldBack);   // [contract]
        Assert.Contains("carried into this cell only", row.Warning);   // [contract]
        // the patch now holds the level: a later child-only write keeps the patch's own value
        var again = CoreWrite(null, false, extend: true, WaterOrder);
        Assert.True(again.Success, again.Error);
        Assert.Equal(Raised, WrittenCell(out _).WaterHeight);
    }

    /// <summary>The round-4 review's must-fix: a change a later plugin replaced while mastering its plugin was replaced on
    /// purpose, not held back. Fix.esp masters WaterMod.esp and sets its own level; Unaware wins below the patch. Fix's own
    /// change is live and held back; WaterMod's, which Fix replaced knowing it, is not named. Mixed: Other.esp, which Fix
    /// does not master, also changed the level: Other and Fix are named, WaterMod is not.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AChangeAnInformedPluginReplacedIsNotHeldBack(bool mixed)
    {
        const float FixLevel = -13900, OtherLevel = -13000;
        var levels = new Dictionary<string, float?> { ["DeltaMaster"] = DefaultWrap, ["WaterMod"] = Raised, ["Fix"] = FixLevel, ["Other"] = OtherLevel };
        Save(Variant("Fix", _ => { }), Master, ModKey.FromNameAndExtension("WaterMod.esp"));
        Save(Variant("Other", _ => { }), Master);
        MakeExterior(levels);
        // a patch whose base is today's level: Unaware wins below it, made from the master alone
        var order = mixed ? new[] { "DeltaMaster.esm", "WaterMod.esp", "Other.esp", "Fix.esp", "Unaware.esp" }
                          : new[] { "DeltaMaster.esm", "WaterMod.esp", "Fix.esp", "Unaware.esp" };
        var o = CoreApply(null, false, order);
        Assert.True(o.Success, o.Error);
        var row = WaterRow(o);
        Assert.Equal(0x4F7FFFC9u, Bits(WrittenCell(out _).WaterHeight));   // the level the game shows today, as before
        if (!mixed)
        {
            // Fix's own change is live (Unaware does not know it): held back, naming Fix only, never WaterMod
            Assert.Equal("held back", row.Why);
            Assert.Equal(new[] { "Fix.esp" }, row.HeldBack!.Plugins);   // [contract]
            Assert.DoesNotContain("WaterMod.esp", o.Warning);
            return;
        }
        Assert.Equal("held back", row.Why);
        Assert.Equal(new[] { "Other.esp", "Fix.esp" }, row.HeldBack!.Plugins);   // [contract]
        Assert.DoesNotContain("WaterMod.esp changed", o.Warning);
    }

    /// <summary>A change replaced on purpose by the winner itself (the review's shape: the unofficial patch masters
    /// HearthFires and overrides its level, and wins): not held back; the row is the winner's change.</summary>
    [Fact]
    public void AWinnerThatReplacedTheChangeOnPurposeIsNoHeldBackRow()
    {
        var levels = new Dictionary<string, float?> { ["DeltaMaster"] = DefaultWrap, ["WaterMod"] = Raised, ["Fix"] = -13900 };
        Save(Variant("Fix", _ => { }), Master, ModKey.FromNameAndExtension("WaterMod.esp"));
        MakeExterior(levels);
        var o = CoreApply(null, false, "DeltaMaster.esm", "WaterMod.esp", "Fix.esp");
        Assert.True(o.Success, o.Error);
        var row = WaterRow(o);
        Assert.Equal(("Fix.esp", "change"), (row.Result, row.Why));
        Assert.Null(row.HeldBack);   // [contract]
        Assert.DoesNotContain("step in the water", o.Warning ?? "");
        Assert.Equal(-13900, WrittenCell(out _).WaterHeight);
    }

    /// <summary>3.4e38, 4294953216 and absent are one water height outdoors: a plugin that only swaps one for another changed
    /// nothing, and the patch keeps the bytes of the copy it is built from.</summary>
    [Theory]
    [InlineData("wrap", "max")]
    [InlineData("max", "wrap")]
    [InlineData("wrap", "absent")]
    [InlineData("absent", "max")]
    public void SpecialWaterHeightsOutdoorsAreOneValue(string master, string mod)
    {
        float? V(string s) => s switch { "wrap" => DefaultWrap, "max" => DefaultMax, _ => null };
        MakeExterior(new Dictionary<string, float?> { ["DeltaMaster"] = V(master), ["WaterMod"] = V(mod) });
        var o = CoreApply(null, false, WaterOrder);
        Assert.True(o.Success, o.Error);
        var row = WaterRow(o);
        Assert.Equal("unchanged", row.Why);
        Assert.Empty(row.ChangedBy);
        Assert.Equal(Bits(V(master)), Bits(WrittenCell(out var masters).WaterHeight));   // Unaware's copy, as it is
        Assert.DoesNotContain("WaterMod.esp", masters);
    }

    /// <summary>-2147483648 is "no water", a value of its own: a change against the default, held back all the same.</summary>
    [Fact]
    public void NoWaterAgainstTheDefaultIsAChangeHeldBack()
    {
        MakeExterior(new Dictionary<string, float?> { ["DeltaMaster"] = DefaultWrap, ["WaterMod"] = NoWater });
        var o = CoreApply(null, false, WaterOrder);
        Assert.True(o.Success, o.Error);
        var row = WaterRow(o);
        Assert.Equal(("Unaware.esp", "held back"), (row.Result, row.Why));
        Assert.Equal(new[] { "WaterMod.esp" }, row.ChangedBy);
        Assert.Equal(0x4F7FFFC9u, Bits(WrittenCell(out _).WaterHeight));
        Assert.Equal("no water", row.Values["WaterMod.esp"].Text);
        Assert.Equal("the worldspace's default", row.Values["DeltaMaster.esm"].Text);
        // a take of "no water" warns in words too
        var taken = CoreApply(new[] { new ParentTake(_cell, "WaterHeight", "WaterMod.esp") }, false, WaterOrder);
        Assert.True(taken.Success, taken.Error);
        Assert.Contains("the water height taken from WaterMod.esp (no water) is carried into this cell only", taken.Warning);
    }

    /// <summary>Undo compares an exterior cell's water height the same way: the patch's 3.4e38 equals the winner's
    /// 4294953216, so the cell goes with its last child.</summary>
    [Fact]
    public void UndoTakesTheDefaultWaterHeightsAsOneValue()
    {
        MakeExterior(new Dictionary<string, float?> { ["DeltaMaster"] = DefaultWrap });
        var order = new[] { "DeltaMaster.esm", "Unaware.esp" };
        Assert.True(CoreApply(null, false, order).Success);
        var mod = SkyrimMod.CreateFromBinary(PatchPath, SkyrimRelease.SkyrimSE);
        mod.EnumerateMajorRecords<Cell>().Single().WaterHeight = DefaultMax;   // the patch as another tool saved it
        var keys = mod.ModHeader.MasterReferences.Select(m => m.Master).ToArray();
        mod.BeginWrite.ToPath(PatchPath).WithLoadOrder(keys)
            .WithKnownMasters(keys.Select(k => new KeyedMasterStyle(k, MasterStyle.Full)).ToArray()).WithExtraIncludedMasters(keys).Write();
        WritePatchBuilder.RemovalOutcome removed;
        using (var r = LoadOrderResolver.Build(order.Select(PluginPath).ToList()))
            removed = WritePatchBuilder.RemoveRecords(r, new[] { _child }, PatchPath);
        Assert.True(removed.Success, removed.Error);
        Assert.Contains(removed.Removed, x => x.Target == _cell);
    }

    /// <summary>The control: an interior cell's water height is forwarded as before (WaterMod's change over an unaware
    /// winner).</summary>
    [Fact]
    public void AnInteriorCellsWaterHeightIsForwardedAsBefore()
    {
        Save(Variant("Unaware", _ => { }), Master);
        var o = CoreApply(null, false, WaterOrder);
        Assert.True(o.Success, o.Error);
        Assert.Equal(ModWater, WrittenCell(out var masters).WaterHeight);
        Assert.Contains("WaterMod.esp", masters);
        Assert.Equal(("WaterMod.esp", "change"), (WaterRow(o).Result, WaterRow(o).Why));
    }

    /// <summary>The round-4 review's should-fix 1: the read-back (navedit's) still checks the level a held-back row writes.
    /// A patch whose exterior cell holds a level no plugin below it holds fails the read-back; the level the rule wrote holds.</summary>
    [Fact]
    public void TheReadBackChecksAHeldBackWaterHeight()
    {
        MakeExterior(new Dictionary<string, float?> { ["DeltaMaster"] = DefaultWrap, ["WaterMod"] = Raised });
        Assert.True(CoreApply(null, false, WaterOrder).Success);
        ParentReadBack Check()
        {
            using var r = LoadOrderResolver.Build(WaterOrder.Select(PluginPath).ToList());
            using var patch = SkyrimMod.CreateFromBinaryOverlay(PatchPath, SkyrimRelease.SkyrimSE);
            return ParentDelta.ReadBack(r, _cell, patch);
        }
        Assert.True(Check().Holds, string.Join("; ", Check().Differences));
        var mod = SkyrimMod.CreateFromBinary(PatchPath, SkyrimRelease.SkyrimSE);
        mod.EnumerateMajorRecords<Cell>().Single().WaterHeight = 555;   // a writer fault: a level nobody holds
        var keys = mod.ModHeader.MasterReferences.Select(m => m.Master).ToArray();
        mod.BeginWrite.ToPath(PatchPath).WithLoadOrder(keys)
            .WithKnownMasters(keys.Select(k => new KeyedMasterStyle(k, MasterStyle.Full)).ToArray()).WithExtraIncludedMasters(keys).Write();
        var bad = Check();
        Assert.False(bad.Holds);
        Assert.Contains(bad.Differences, d => d.StartsWith("WaterHeight: the patch holds 555"));
    }

    /// <summary>Should-fix 2: a forward on request of WaterMod's exterior cell does not carry its water height either: the
    /// forwarded copy holds Unaware's bytes, and the answer says why.</summary>
    [Fact]
    public void AForwardOfAnExteriorCellHoldsBackItsWaterHeight()
    {
        MakeExterior(new Dictionary<string, float?> { ["DeltaMaster"] = DefaultWrap, ["WaterMod"] = Raised });
        Order(WaterOrder);
        using var svc = HousecarlCalls.Open(Data, Mods, Profile, Path.Combine(_root, "water-forward"), TestCorpus.Path);
        var answer = ForwardTools.Forward(svc, source: "WaterMod.esp", formids: new[] { _cell.ToString() }, patch: "DeltaWaterForward");
        Assert.DoesNotContain("error:", answer);
        Assert.Contains("WaterMod.esp changed the water height of this cell", answer);
        using var written = SkyrimMod.CreateFromBinaryOverlay(Directory.GetFiles(Mods, "DeltaWaterForward.esp", SearchOption.AllDirectories).Single(), SkyrimRelease.SkyrimSE);
        Assert.Equal(0x4F7FFFC9u, Bits(written.EnumerateMajorRecords<ICellGetter>().Single().WaterHeight));
    }

    /// <summary>Should-fix 2: a worldspace's persistent top cell is exterior too: WaterMod's level is held back there.</summary>
    [Fact]
    public void APersistentTopCellsWaterHeightIsHeldBack()
    {
        Save(Variant("Unaware", _ => { }), Master);
        MakeWorld(top: true);
        var o = CoreApply(null, false, WaterOrder);
        Assert.True(o.Success, o.Error);
        Assert.Equal(("Unaware.esp", "held back"), (WaterRow(o).Result, WaterRow(o).Why));
        using var written = SkyrimMod.CreateFromBinaryOverlay(PatchPath, SkyrimRelease.SkyrimSE);
        Assert.Equal(VanillaWater, written.Worldspaces.Single().TopCell!.WaterHeight);
    }

    /// <summary>Should-fix 3: undo's sentence names special values in their in-sentence words.</summary>
    [Fact]
    public void UndoNamesSpecialWaterHeightsInWords()
    {
        MakeExterior(new Dictionary<string, float?> { ["DeltaMaster"] = DefaultWrap, ["WaterMod"] = NoWater });
        Assert.True(CoreApply(new[] { new ParentTake(_cell, "WaterHeight", "WaterMod.esp") }, false, WaterOrder).Success);
        WritePatchBuilder.RemovalOutcome removed;
        using (var r = LoadOrderResolver.Build(WaterOrder.Select(PluginPath).ToList()))
            removed = WritePatchBuilder.RemoveRecords(r, new[] { _child }, PatchPath);
        Assert.True(removed.Success, removed.Error);
        Assert.Contains("Water Height no water, which differs from Unaware.esp's the worldspace's default level", removed.Note);
    }

    /// <summary>Should-fix 4: two plugins held back: the sentence asks for one of their values.</summary>
    [Fact]
    public void TwoHeldBackPluginsAreNamedInThePlural()
    {
        Save(Variant("Other", _ => { }), Master);
        MakeExterior(new Dictionary<string, float?> { ["DeltaMaster"] = DefaultWrap, ["WaterMod"] = Raised, ["Other"] = -13000 });
        var o = CoreApply(null, false, "DeltaMaster.esm", "WaterMod.esp", "Other.esp", "Unaware.esp");
        Assert.True(o.Success, o.Error);
        Assert.Contains("WaterMod.esp and Other.esp changed the water height of this cell", o.Warning);
        Assert.Contains("take one of those plugins' values for it", o.Warning);
    }
}

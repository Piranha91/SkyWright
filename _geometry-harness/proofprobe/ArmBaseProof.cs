using HarnessShared;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;

// PROOF BY CONSTRUCTION — a trap arm's own base link reaches the index only as RefArmBase (C1758). RefBase and BaseChanges,
// which every mesh-by-base consumer reads, stay as they were for the trap arms, so no hazard or projectile mesh becomes a
// floor, a box or a solid shape by this change. A REFR's base reaches both. All in memory.
static class ArmBaseProof
{
    static readonly ModKey Mod = ModKey.FromNameAndExtension("ArmBaseProof.esp");
    static FormKey F(uint id) => new(Mod, id);

    static PlacedRef Ref(FormKey k, string arm, FormKey? @base, FormKey? armBase, string? link) =>
        new(k, arm, null, new Vec3(0, 0, 0), new Vec3(0, 0, 0), 1f, @base, false, false, false,
            ArmBase: armBase, ArmBaseLink: link);

    public static void Run(Action<string, bool, string> Check)
    {
        Console.WriteLine("\nPROOF — a trap arm's base reaches the index as RefArmBase only (_shared/OverlapIndex.cs, C1758)");
        FormKey cell = F(0x800), hazRef = F(0x900), arrowRef = F(0x901), refr = F(0x902);
        FormKey haz = F(0x810), proj = F(0x811), stat = F(0x812), haz2 = F(0x813);

        var idx = new OverlapIndex();
        idx.Record(0, cell, FormKey.Null, Ref(hazRef, "PlacedHazard", null, haz, "Hazard"));
        idx.Record(0, cell, FormKey.Null, Ref(arrowRef, "PlacedArrow", null, proj, "Projectile"));
        idx.Record(0, cell, FormKey.Null, Ref(refr, "PlacedObject", stat, stat, "Base"));
        // a later plugin re-bases the hazard: the arm base follows the winner, RefBase and BaseChanges still say nothing
        idx.Record(1, cell, FormKey.Null, Ref(hazRef, "PlacedHazard", null, haz2, "Hazard"));

        Check("arm-base/C1758 a: a trap arm's own link is in RefArmBase, at the last plugin's value",
              idx.RefArmBase.GetValueOrDefault(hazRef) == (haz2, "Hazard") && idx.RefArmBase.GetValueOrDefault(arrowRef) == (proj, "Projectile"),
              $"hazard {idx.RefArmBase.GetValueOrDefault(hazRef)}, arrow {idx.RefArmBase.GetValueOrDefault(arrowRef)}");
        Check("arm-base/C1758 b: no trap arm reaches RefBase or BaseChanges (what the mesh-by-base consumers read)",
              !idx.RefBase.ContainsKey(hazRef) && !idx.RefBase.ContainsKey(arrowRef)
              && !idx.BaseChanges.ContainsKey(hazRef) && !idx.BaseChanges.ContainsKey(arrowRef),
              $"RefBase {string.Join(",", idx.RefBase.Keys)}; BaseChanges {string.Join(",", idx.BaseChanges.Keys)}");
        Check("arm-base/C1758 c: control, a REFR's base reaches both maps",
              idx.RefBase.GetValueOrDefault(refr) == stat && idx.RefArmBase.GetValueOrDefault(refr) == (stat, "Base"),
              $"RefBase {idx.RefBase.GetValueOrDefault(refr)}, RefArmBase {idx.RefArmBase.GetValueOrDefault(refr)}");
        SwapProof(Check);
    }

    // DevBench SW09Bos.esp, 2026-12-19. PHZD was loaded. PARW was already disabled when
    // read, so this pins only the reference's base and transform, never an arrow body.
    static void SwapProof(Action<string, bool, string> Check)
    {
        var feed = new BosFeed(true);
        feed.Plugin(new SkyrimMod(Mod, SkyrimRelease.SkyrimSE));
        var forms = feed.Index!;
        var index = new OverlapIndex { Bos = forms };
        var deps = new DependencyIndex { Bos = forms };
        var cell = F(0x800);
        forms.NoteCell(cell, FormKey.Null);
        PlacedRef Add(uint id, uint? source, bool arrow, float x = 10, int plugin = 0)
        {
            var r = Ref(F(id), arrow ? "PlacedArrow" : "PlacedHazard", null,
                        source is { } b ? F(b) : null, arrow ? "Projectile" : "Hazard")
                    with { Persistent = true, Position = new Vec3(x, 20, 30) };
            forms.Note(r.FormKey, false, null, null);
            feed.Placed(r);
            index.Record(plugin, cell, FormKey.Null, r);
            deps.Record(plugin, cell, FormKey.Null, r);
            return r;
        }

        foreach (uint b in new uint[] { 0x80B, 0x80C, 0x8CE, 0x8CF, 0x865 })
            forms.Note(F(b), false, null, null);
        var hazard = Add(0x80D, 0x80B, false);
        var both = Add(0x80E, 0x80B, false, -120);
        var arrow = Add(0x8D0, 0x8CE, true);
        var sibling = Add(0x8D1, 0x8CE, true, -120);
        var moved = Add(0x867, 0x865, false);
        Add(0x999, 0x8CE, true);
        var unset = Add(0x999, null, true, plugin: 1); // An earlier link must not rescue the winner.
        var off = new BosFeed(false).Effective(arrow, cell, new BosApplyReport());
        Check("arm-base/BOS off leaves the placement alone",
              off.Base.IsNull && !off.Touched && off.Position.X == 10, $"{off.Base} at {off.Position}");
        var root = Directory.CreateTempSubdirectory("arm-bos-");
        try
        {
            File.WriteAllText(Path.Combine(root.FullName, "Trap_SWAP.ini"), """
                [Forms]
                0x80B~ArmBaseProof.esp|0x80C~ArmBaseProof.esp
                [References]
                0x8D0~ArmBaseProof.esp|0x8CF~ArmBaseProof.esp|posR(32,0,0)
                0x999~ArmBaseProof.esp|0x8CF~ArmBaseProof.esp
                [Transforms]
                0x867~ArmBaseProof.esp|posR(32,0,0)
                """);
            var layer = feed.Load([("test", root.FullName)]);
            var rep = new BosApplyReport();
            var h = feed.Effective(hazard, cell, rep);
            var a = feed.Effective(arrow, cell, rep);
            var u = feed.Effective(sibling, cell, rep);
            var t = feed.Effective(moved, cell, rep);
            var missing = feed.Effective(unset, cell, rep);
            Check("arm-base/BOS Forms reaches the hazard, References moves only the selected arrow once",
                  h.Swapped && h.Base == F(0x80C) && a.Swapped && a.Base == F(0x8CF) && a.Position.X == 42
                  && !u.Touched && u.Position.X == -120 && t.Position.X == 42 && !t.Swapped
                  && !missing.Touched && rep.NoBase == 1 && rep.Swapped == 2,
                  $"hazard {h.Base}, arrow {a.Base} X {a.Position.X}, transform X {t.Position.X}, missing {rep.NoBase}");
            var ov = BosHook.Apply(index, layer, 2);
            var dep = BosHook.Apply(deps, layer, 2);
            foreach (var (source, report, swaps, history) in new[] {
                ("overlap", ov, index.BosSwaps, index.History), ("records", dep, deps.BosSwaps, deps.History) })
            {
                Check($"arm-base/BOS {source} keeps source attribution and a refusal for the missing link",
                      report.Swapped == 3 && report.NoBase == 1 && report.TransformSteps == 2
                      && swaps[hazard.FormKey].EffectiveBase == F(0x80C) && swaps[both.FormKey].EffectiveBase == F(0x80C)
                      && swaps[arrow.FormKey].EffectiveBase == F(0x8CF) && swaps[arrow.FormKey].SwapFrom?.Where.Line == 4
                      && !swaps.ContainsKey(sibling.FormKey) && !swaps.ContainsKey(unset.FormKey)
                      && history.Winning(arrow.FormKey)?.Pos.X == 42 && history.Winning(moved.FormKey)?.Pos.X == 42,
                      $"swaps {report.Swapped}, steps {report.TransformSteps}, missing {report.NoBase}");
            }
            var drift = new PlacementHistory();
            drift.Record(arrow.FormKey, new Snap(0, arrow.Position, cell, false, false, FormKey.Null));
            var driftBases = new Dictionary<FormKey, FormKey> { [arrow.FormKey] = arrow.ArmBase ?? FormKey.Null };
            var oldBases = new Dictionary<FormKey, FormKey>();
            var driftReport = BosHook.Apply(drift, driftBases, index.RefArm, index.RefEncounterZone, forms, layer, 2,
                                            oldBases, new Dictionary<FormKey, BaseObjectSwaps.BosResolution>());
            Check("arm-base/BOS drift keeps both names and moves once",
                  driftReport.Swapped == 1 && oldBases[arrow.FormKey] == F(0x8CE) && driftBases[arrow.FormKey] == F(0x8CF)
                  && drift.Winning(arrow.FormKey)?.Pos.X == 42, $"swaps {driftReport.Swapped}");
            Check("arm-base/BOS preserves the trap links outside mesh maps",
                  index.RefArmBase[arrow.FormKey].Base == F(0x8CE) && index.RefArmBase[hazard.FormKey].Base == F(0x80B)
                  && index.RefBase.Count == 0 && index.BaseChanges.Count == 0 && deps.RefBase.Count == 0,
                  $"overlap {index.RefBase.Count}, records {deps.RefBase.Count}");
        }
        finally { root.Delete(recursive: true); }
    }
}

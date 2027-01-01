using HarnessShared;
using F = HarnessShared.BaseGameFixture;

// overlapprobe --self-test: _shared/BaseGameFixture.cs written (PD_FIXTURE_KEEP keeps it for a probe run). The rows the
// by-name population split decides come from probe runs on the written order; this checks the fixture is what its table says.
static class OverlapSelfTest
{
    public static int Run() => ProbeSelfTest.Run("overlapprobe", "BaseGameFixture (base-game plugin names)", t =>
    {
        var start = new Snap(0, default, default, false, false, default);
        var noise = start with { Plugin = 1, Rot = new(1e-4f, -1e-4f, 0), Scale = 1.0009f };
        var turn = noise with { Plugin = 2, Rot = new(0, 0, -1.01e-4f) };
        var resize = turn with { Plugin = 3, Scale = 1.002f };
        var physical = new PlacementHistory(trackShape: true);
        var census = new PlacementHistory();
        foreach (var step in new[] { start, noise, turn, resize })
        {
            physical.Record(default, step);
            census.Record(default, step);
        }
        t.Check("Turn and resize thresholds suppress jitter and retain real steps only in geometry history",
            !start.ShapeChanged(noise) && start.ShapeChanged(turn) && turn.ShapeChanged(resize)
            && physical.Of(default)!.Select(s => s.Plugin).SequenceEqual(new[] { 0, 2, 3 })
            && census.Of(default)!.Count == 1, string.Join(",", physical.Of(default)!.Select(s => s.Plugin)));

        // 104BB3:Skyrim.esm in the Markarth lab. Only the representation of the angle changed.
        var first = start with { Rot = new(-1.5707964f, 0.78539836f, 4.1887903f) };
        var wrapped = first with { Plugin = 1, Rot = new(4.712389f, 0.7853982f, 4.1887903f) };
        var turned = wrapped with { Plugin = 2, Rot = wrapped.Rot with { X = wrapped.Rot.X + 0.01f } };
        var angles = new PlacementHistory(trackShape: true);
        foreach (var step in new[] { first, wrapped, turned }) angles.Record(default, step);
        t.Check("A full turn forwards the pose but a further turn still changes it",
            !first.ShapeChanged(wrapped) && first.ShapeChanged(turned)
            && !start.ShapeChanged(start with { Rot = new(MathF.Tau, -MathF.Tau, 2 * MathF.Tau) })
            && angles.Of(default)!.Select(s => s.Plugin).SequenceEqual(new[] { 0, 2 }),
            string.Join(",", angles.Of(default)!.Select(s => s.Plugin)));

        var w = F.Write(t.Root);
        t.Check("CR-F0 the fixture writes Skyrim.esm, Dawnguard.esm, HearthFires.esm, CrMod.esp, CrA.esp, CrB.esp and the render box",
                w.Overlap.Count == 6 && w.Overlap.All(File.Exists) && File.Exists(Path.Combine(w.OverlapMods, F.SkyrimKey.Name, "meshes", F.MeshRel)),
                string.Join(", ", w.Overlap.Select(Path.GetFileName)));

        // The names the population split and the candidate filter read (_shared/BaseGamePlugins.cs).
        var seven = new[] { "Skyrim.esm", "Update.esm", "Dawnguard.esm", "HearthFires.esm", "Dragonborn.esm", "SkyrimVR.esm", "_ResourcePack.esl" };
        var spelled = seven.SelectMany(n => new[] { n, n.ToLowerInvariant(), n.ToUpperInvariant() }).ToList();
        t.Check("CR-N1 the seven base-game names are base game in any case; a Creation Club plugin and USSEP are not",
                spelled.All(BaseGamePlugins.IsBaseGame) && BaseGamePlugins.Names.Count == 7
                && !BaseGamePlugins.IsBaseGame("ccbgssse001-fish.esm") && !BaseGamePlugins.IsBaseGame(BaseGamePlugins.Ussep)
                && BaseGamePlugins.IsUssep("unofficial skyrim special edition patch.esp"),
                string.Join(", ", spelled.Where(n => !BaseGamePlugins.IsBaseGame(n))));
        t.Check("CR-N2 the core masters are Skyrim.esm and Update.esm in any case, and nothing else",
                BaseGamePlugins.IsCoreMaster("skyrim.esm") && BaseGamePlugins.IsCoreMaster("UPDATE.ESM") && BaseGamePlugins.IsCoreMaster("Skyrim.esm")
                && !BaseGamePlugins.IsCoreMaster("Dawnguard.esm") && !BaseGamePlugins.IsCoreMaster("Skyrim.esp"), "");

        // F5: the patch the console's "[patched, residual]" mark needs; the marks themselves come from probe runs.
        var patch = F.WritePatch(t.Root);
        using var po = Mutagen.Bethesda.Skyrim.SkyrimMod.CreateFromBinaryOverlay(patch, F.Rel);
        var masters = po.ModHeader.MasterReferences.Select(r => r.Master.FileName.String).ToList();
        t.Check("FF-F0 the fixture writes CrPatch.esp mastering Skyrim.esm, CrA.esp and CrB.esp, and nothing else",
                masters.SequenceEqual(new[] { "Skyrim.esm", "CrA.esp", "CrB.esp" }), string.Join(", ", masters));

        // Slice 4: the class split, the provenance-unknown count and the physical predicate (_shared/OverlapClassFixture.cs).
        OverlapClassSelfTest.Run(t);

        // P25: the plan's population (_shared/PopulationScope.cs) on its own fixture.
        PopulationSelfTest.Run(t);

        // Track P: the pair-loop timers and the acceleration's identity cases (AccelSelfTest.cs).
        AccelSelfTest.Run(t);

        // Gate C: the nudge judge's rule (NudgeSelfTest.cs).
        NudgeSelfTest.Run(t);

        // The nudge's first press: the neighbourhood from the world read is the whole-order one (NudgeScopeFeedSelfTest.cs).
        NudgeScopeFeedSelfTest.Run(t);

        // M4: where the base's marker flag was read, it decides, at overlap's candidates and the nudge's neighbours (MarkerFlagSelfTest.cs).
        MarkerFlagSelfTest.Run(t);
        PlacementRuleSelfTest.Run(t);
    });
}

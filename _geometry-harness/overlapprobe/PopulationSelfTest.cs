using HarnessShared;
using SkyWright.Core;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using NiflySharp.Blocks;
using SkyWright.Engine;
using F = HarnessShared.PopulationFixture;

// overlapprobe --self-test, P25 part: _shared/PopulationFixture.cs written, the scope (_shared/PopulationScope.cs) derived on
// the arm WITHOUT the delta (PpBase, PpA, PpB, PpMover) from a population naming PpDelta.esp and the PpMeshMod folder, and
// every seed rule checked against the fixture's table. The rows themselves come from real probe runs on the written order
// (tests/test_population_scope.py).
static class PopulationSelfTest
{
    public static void Run(ProbeSelfTest t)
    {
        var w = F.Write(t.Root);
        var pop = F.WritePopulation(w, Path.Combine(t.Root, "pp", "population.json"));
        PopulationReadFeedSelfTest.Check(t, w, pop);
        var idx = new OverlapIndex();
        int p = 0;
        foreach (var path in w.Order.Where(x => Path.GetFileName(x) is not ("PpDelta.esp" or "PpSkyMod.esp")))
        {
            using var mod = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE);
            idx.Ingest(p++, mod);
        }
        var scope = PopulationScope.Load(pop);
        scope.Bind(idx);
        string Has(params FormKey[] keys) => string.Join(", ", keys.Where(k => !scope.Seeds.Contains(k)));
        var fileRefs = new[] { F.D0, F.D3, F.B4, F.Dc1, F.PA, F.Mk, F.DE, F.Ds2, F.O1, F.N1, F.N2, F.U1 };

        t.Check("C400 S1 comes from the delta FILE: in an arm without PpDelta.esp its 12 references (new, overrides of PpBase refs) are seeds",
                scope.FileRefs.SetEquals(fileRefs) && fileRefs.All(scope.Seeds.Contains), $"file refs {scope.FileRefs.Count}; missing seeds: {Has(fileRefs)}");
        t.Check("C401 a delta cell is a population cell (IPop, IOther, E00, E50, E30) and IOut is not; a1 in IPop is in scope, a2 in IOut is not",
                scope.FileCells.SetEquals(new[] { F.IPop, F.IOther, F.E00, F.E50, F.E30 }) && scope.KeyInScope(F.A1, F.IPop) && !scope.KeyInScope(F.A2, F.IOut),
                string.Join(", ", scope.FileCells));
        t.Check("C402 the huge partner hA (filed in E10) is not itself in scope; its delta partner dE (E00) is",
                !scope.KeyInScope(F.HA, F.E10) && scope.KeyInScope(F.DE, F.E00), "");
        t.Check("C403 the persistent pA the delta moves is a seed by key; pA2 is not; the worldspace's persistent cell is never a population cell",
                scope.Seeds.Contains(F.PA) && !scope.Seeds.Contains(F.PA2) && !scope.FileCells.Contains(F.T) && !scope.KeyInScope(F.PA2, F.T), "");
        t.Check("C404 S3: Kc, whose enable parent mk the delta overrides, is a seed in the arm without the delta",
                scope.Seeds.Contains(F.Kc), string.Join(", ", scope.SeedCounts.Select(k => $"{k.Key} {k.Value}")));
        t.Check("C405 S4: x7, whose base PpStatX the delta overrides, is a seed", scope.Seeds.Contains(F.X7), "");
        t.Check("C406 S2: m8, whose model PpMeshMod ships, is a seed in an arm whose view lacks PpMeshMod",
                scope.Seeds.Contains(F.M8) && scope.ModFiles.Contains("meshes\\pp\\mshb.nif"), string.Join(", ", scope.ModFiles));
        // S2 by listing (mesh responsibility cases): PpMeshMod ships mshb (v1, s1, c1), mshs (t1, though PpStrongMod's wins), mshe (e1),
        // mshz (e3), slabm (hs4), cupm (c5), slabk (hs6), mshv (x13), slabv (hs7), cupv (c8); the PpDelta folder ships msho (o2, o3) and dnew (only delta references use it)
        var s2 = new[] { F.M8, F.V1, F.S1, F.C1, F.T1, F.E1, F.E3, F.Hs4, F.C5, F.O2, F.O3, F.W1, F.Q1, F.R1, F.Hs6, F.Hs7, F.C8, F.X13 };
        t.Check("C406 S2 for the mesh cases: every reference whose model a population folder lists is a seed", s2.All(scope.Seeds.Contains), $"missing: {Has(s2)}");
        var expected = fileRefs.Concat(new[] { F.Kc, F.X7 }).Concat(s2).ToHashSet();
        t.Check("C406 nothing else is a seed: exactly the 12 file references, Kc, x7 and the eighteen S2 references",
                scope.Seeds.SetEquals(expected), string.Join(", ", scope.Seeds.Except(expected)));
        // mesh responsibility, finding 2: an archive entry is read decompressed, so the same file compares equal loose and archived
        var bsaPath = Path.Combine(w.ModsDir, "PpBase", "PpBase.bsa");
        var loose = File.ReadAllBytes(Path.Combine(w.ModsDir, F.MeshModName, "meshes", "pp", "mshz.nif"));
        var fromArchive = AssetResolver.TryReadArchiveEntry(bsaPath, "meshes\\pp\\mshz.nif");
        bool compressedFlag = (BitConverter.ToUInt32(File.ReadAllBytes(bsaPath), 12) & 0x4) != 0;
        t.Check("C408 an LZ4-compressed archive entry reads back as the loose file's bytes (PpBase.bsa mshz = PpMeshMod mshz)",
                compressedFlag && fromArchive is not null && fromArchive.AsSpan().SequenceEqual(loose),
                $"compressed flag {compressedFlag}, read {fromArchive?.Length.ToString() ?? "nothing"} bytes, loose {loose.Length}");
        t.Check("C408 the equal-bytes mesh is equal: PpMeshMod's mshe is PpBase's byte for byte",
                File.ReadAllBytes(Path.Combine(w.ModsDir, F.MeshModName, "meshes", "pp", "mshe.nif")).AsSpan()
                    .SequenceEqual(File.ReadAllBytes(Path.Combine(w.ModsDir, "PpBase", "meshes", "pp", "mshe.nif"))), "");
        UnchangedCases(t, w, pop, idx, expected);
        Snap S(FormKey k) => idx.History.Winning(k)!.Value;
        t.Check("C407 the contact region holds c2 (E50, the ring of the delta's ds2) in an arm where ds2 does not exist; not c3 (E600)",
                scope.PlaceInScope(S(F.C2)) && !scope.PlaceInScope(S(F.C3)) && !scope.PlaceInScope(S(F.Hs3)), "");
        t.Check("C407 the contact region holds every placement in a seed's interior cell (hs1 in IOther), not one in IOut",
                scope.PlaceInScope(S(F.Hs1)) && !scope.PlaceInScope(S(F.A2)), "");
        t.Check("C400 the identity is the enable population plus the first 12 of the file's sha256",
                scope.Identity("load-time") == "load-time+population:" + scope.Sha256[..12] && scope.Sha256.Length == 64, scope.Identity("load-time"));

        // Refusals: one plain sentence each, never a silently narrower or wider run.
        string? Refused(Action a) { try { a(); return null; } catch (PopulationRefused ex) { return ex.Message; } }
        var bad = Path.Combine(t.Root, "pp", "population-badsha.json");
        File.WriteAllText(bad, File.ReadAllText(pop).Replace(FileSha(w.Order.First(x => Path.GetFileName(x) == "PpDelta.esp")), new string('0', 64)));
        var r1 = Refused(() => PopulationScope.Load(bad));
        t.Check("C400 refused: a delta plugin whose bytes are not the ones the population names", r1?.Contains("hashes to") == true, r1 ?? "(not refused)");
        var swapDir = Path.Combine(t.Root, "pp", "swapmod"); Directory.CreateDirectory(swapDir);
        File.WriteAllText(Path.Combine(swapDir, "PpThing_SWAP.ini"), "[Forms]\n");
        var swapPop = Path.Combine(t.Root, "pp", "population-swap.json");
        File.WriteAllText(swapPop, "{\"schema\": 1, \"plugins\": [], \"mods\": [{\"name\": \"swapmod\", \"path\": \"" + swapDir.Replace("\\", "\\\\") + "\"}]}");
        var r2 = Refused(() => PopulationScope.Load(swapPop));
        t.Check("C400 refused: a delta mod folder shipping a Base Object Swapper ini", r2?.Contains("Base Object Swapper") == true, r2 ?? "(not refused)");
        var collPath = Path.Combine(t.Root, "pp", "PpColl.esp");
        var cm = new SkyrimMod(new ModKey("PpColl", ModType.Plugin), SkyrimRelease.SkyrimSE);
        cm.CollisionLayers.Add(new CollisionLayer(new FormKey(cm.ModKey, 0x801), SkyrimRelease.SkyrimSE) { EditorID = "PpLayer", Index = 60 });
        cm.BeginWrite.ToPath(collPath).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();
        var collPop = Path.Combine(t.Root, "pp", "population-coll.json");
        File.WriteAllText(collPop, "{\"schema\": 1, \"plugins\": [{\"name\": \"PpColl.esp\", \"path\": \"" + collPath.Replace("\\", "\\\\") + "\", \"sha256\": \"" + FileSha(collPath) + "\"}], \"mods\": []}");
        var r3 = Refused(() => PopulationScope.Load(collPop));
        t.Check("C400 refused: a delta plugin carrying a collision-layer record", r3?.Contains("collision-layer") == true, r3 ?? "(not refused)");
        var emptyPop = Path.Combine(t.Root, "pp", "population-empty.json");
        File.WriteAllText(emptyPop, "{\"schema\": 1, \"plugins\": [], \"mods\": []}");
        var r4 = Refused(() => PopulationScope.Load(emptyPop));
        t.Check("C400 refused: a population naming nothing", r4?.Contains("names no plugin") == true, r4 ?? "(not refused)");
    }

    // S2's exception: a mesh proven the same as the copy the game uses without the delta. Both arms read one list.
    static void UnchangedCases(ProbeSelfTest t, F.Written w, string pop, OverlapIndex idx, HashSet<FormKey> before)
    {
        var listed = Path.Combine(t.Root, "pp", "population-unchanged.json");
        File.WriteAllText(listed, File.ReadAllText(pop).Replace("\"schema\": 1,", "\"schema\": 1, \"unchangedMeshes\": [\"Meshes/pp/mshe.nif\", \"meshes\\\\pp\\\\mshz.nif\"], \"questSwitches\": [\"" + F.A2 + "\"],"));
        var scope = PopulationScope.Load(listed);
        scope.Bind(idx);
        t.Check("C443 S2 skips exactly the references of the meshes the population lists as unchanged (e1, e3); every other seed stands",
                scope.Seeds.SetEquals(before.Except(new[] { F.E1, F.E3 })), "missing " + string.Join(", ", before.Except(scope.Seeds)) + "; extra " + string.Join(", ", scope.Seeds.Except(before)));
        var state = PopulationScope.Load(listed);
        state.Bind(idx, questSwitches: true);
        t.Check("C443 S5: a switch a quest newly reaches is a seed for the state arm, and for no other",
                state.Seeds.Contains(F.A2) && !scope.Seeds.Contains(F.A2), "");

        // two ticked mods with the same wider mesh over a third mod's: the change is theirs, it does not cancel out between them
        var two = Path.Combine(t.Root, "two-ticked");
        foreach (var (mod, half) in new[] { ("Upper", 60f), ("Lower", 60f), ("Below", 20f) })
        {
            var at = Path.Combine(two, "mods", mod, "meshes", "pp"); Directory.CreateDirectory(at);
            File.WriteAllBytes(Path.Combine(at, "wide.nif"), F.Mesh(half, true));
            if (mod == "Below") continue;   // two new meshes only the ticked mods ship
            File.WriteAllBytes(Path.Combine(at, "newdiffers.nif"), F.Mesh(mod == "Upper" ? 60 : 30, true));
            File.WriteAllBytes(Path.Combine(at, "newsame.nif"), F.Mesh(60, true));
        }
        Directory.CreateDirectory(Path.Combine(two, "overwrite")); Directory.CreateDirectory(Path.Combine(two, "Data"));
        using (var assets = AssetResolver.Build(Path.Combine(two, "overwrite"), Path.Combine(two, "mods"), Path.Combine(two, "Data"), ["Upper", "Lower", "Below"], []))
        {
            MeshOwner Of(params string[] ticked) => new MeshResponsibility(assets, ticked).Of("meshes\\pp\\wide.nif");
            var both = Of("Upper", "Lower"); var one = Of("Upper");
            t.Check("C445 two ticked mods with the same new mesh: measured against the mod below both, and the winner is credited",
                    both is { Shape: MeshShape.Credited, Folder: "Upper", Fallback.ProviderName: "Below" }, $"{both.Shape} {both.Folder} over {both.Fallback?.ProviderName}");
            foreach (var file in new[] { "newdiffers", "newsame" })
            {
                var owner = new MeshResponsibility(assets, ["Upper", "Lower"]).Of($"meshes\\pp\\{file}.nif");
                t.Check($"C446 a mesh only the two ticked mods ship ({(file == "newsame" ? "the same file twice" : "two versions")}) is new: one ticked mod is never what the other replaced",
                        owner is { Shape: MeshShape.NoFallback, Folder: "Upper", Fallback: null }, $"{owner.Shape} over {owner.Fallback?.ProviderName}");
            }
            var alone = new MeshResponsibility(assets, ["Upper"]).Of("meshes\\pp\\newdiffers.nif");
            t.Check("C446 control: with one of them ticked, the other's version is what it replaces",
                    alone is { Shape: MeshShape.Credited, Fallback.ProviderName: "Lower" }, $"{alone.Shape} over {alone.Fallback?.ProviderName}");
            t.Check("C445 control: with one of them ticked, the other is what wins without it, and nothing changes",
                    one is { Shape: MeshShape.EqualBytes, Fallback.ProviderName: "Lower" }, $"{one.Shape} over {one.Fallback?.ProviderName}");
        }

        // the comparison itself: only the same collision and the same visible geometry count as the same
        var box = F.Mesh(20, true);
        byte[] Changed(Action<NiflySharp.NifFile> edit) { var f = NifBoxFixture.Load(box); edit(f); return NifBoxFixture.Save(f); }
        string? Diff(byte[] b) => MeshEquivalence.Difference(box, b);
        var renamed = Changed(f => f.Blocks.OfType<BSTriShape>().First().Name = new("another name"));
        t.Check("C444 the same geometry in different bytes is the same mesh", !renamed.AsSpan().SequenceEqual(box) && Diff(renamed) is null, Diff(renamed) ?? "");
        // the box cut into two parts of six triangles, then the same with one triangle of the second part left out
        byte[] Cut(int second) => Changed(f =>
        {
            var soup = NifGeometry.Measure(box, includeTriangles: true).Model!.Soup!;
            var all = soup.Indices.Chunk(3).Select(i => new NiflySharp.Structs.Triangle((ushort)i[0], (ushort)i[1], (ushort)i[2])).ToList();
            var version = new NiflySharp.NiVersion { FileVersion = NiflySharp.NiVersion.ToFile("20.2.0.7"), UserVersion = 12, StreamVersion = 100 };
            f.Blocks.OfType<BSTriShape>().First().Create(version, soup.Vertices.ToList(), all.Take(6).ToList(), new(), new());
            var part = new BSTriShape { Name = new("second part"), Flags_ui = 0xEu, Scale = 1f };
            part.Create(version, soup.Vertices.ToList(), all.Skip(6).Take(second).ToList(), new(), new());
            part.IsSkinned = false;
            f.GetRootNodes().First().Children.AddBlockRef(f.AddBlock(part));
        });
        t.Check("C444 the same triangles cut into more parts are the same mesh", Diff(Cut(6)) is null, Diff(Cut(6)) ?? "");
        t.Check("C444 never skipped: cut into parts with one triangle gone", Diff(Cut(5)) is not null, "proven the same");
        foreach (var (what, bytes) in new (string, byte[])[]
        {
            ("a changed visible shape inside the same collision", F.Mesh(20, true, true)),
            ("a visible part moved one unit", Changed(f => f.Blocks.OfType<BSTriShape>().First().Translation = new(1, 0, 0))),
            ("a visible part hidden", Changed(f => f.Blocks.OfType<BSTriShape>().First().Flags_ui |= 1)),
            ("another collision layer", Changed(f => { var b = f.Blocks.OfType<bhkRigidBody>().First(); var x = b.HavokFilter; x.Layer_SL = NiflySharp.Enums.SkyrimLayer.SKYL_WEAPON; b.HavokFilter = x; })),
            ("collision moved", Changed(f => f.Blocks.OfType<NiNode>().Last().Translation = new(0, 0, 5))),
            ("no collision", F.Mesh(20, false)),
            ("another size", F.Mesh(21, true)),
            ("a file that cannot be read", F.NotANif),
        })
            t.Check($"C444 never skipped: {what}", Diff(bytes) is not null && MeshEquivalence.Difference(bytes, box) is not null, "proven the same");
    }

    static string FileSha(string path)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(s)).ToLowerInvariant();
    }
}

using System.Buffers.Binary;
using System.Text;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Skyrim;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>C2696 (the unit after R10, r11-window/GATE-A.md section 3: "a plan with no use_version row is written as today"):
/// the repair fixture's L5 relink through the window's own desk. Decoupling 2f adds the required RpD.esp master for the
/// carried CELL and WRLD. Compared with the original golden (BEFA8712, reproduced on 91c8ffb0), only that MAST/DATA pair
/// and TES4's size change: all record and GRUP bytes are identical. The parents now arrive in the first write rather
/// than a corrective forward. The assertions name their provider as well as pinning the complete patch.</summary>
[Collection("ProcessWatch")]
[Trait("tier", "integration")]
public sealed class NavRepairGoldenTests
{
    const string L5 = "000A05:Skyrim.esm";
    internal const string Golden = "EC0A871B3FC91A6F3BD74E7D7408912B030ACAC49491874D24DEEEC0C1E239B2";

    static RankedFinding Row() => new(1, new FindingRow("geometry.navmesh-ownership", "EDGE-IDX", "Skyrim.esm", "RpA.esp", "L5 links R5 triangle 3, past its table",
                                                        L5, null, "the names read did not reach this reference, so its cell is not known", "finding", "edge-idx|" + L5), false, "", 0);

    [Fact]
    public async Task C2696_a_plan_with_no_set_keeps_parent_winners_and_required_masters()
    {
        using var w = new NavRepairWorld();
        var desk = new RepairDesk(() => (w.Candidate, new WriteTarget(w.Instance, "P", w.DataDir, w.Output), NavRepairWorld.Probe, Path.Combine(w.Root, "work")),
                                  t => Task.FromResult(PatchWriter.OpenInProcess(t, Path.Combine(w.Root, "hc-golden"), TestCorpus.Path, _ => { })));
        try
        {
            var preview = await desk.PreviewAsync(Row());
            Assert.Null(preview.Set);
            var r = await desk.WriteAsync(Row(), "WbGolden");
            var esp = Path.GetFullPath(Path.Combine(w.Output, "houseCARL - WbGolden", "WbGolden.esp"));
            Assert.Equal(esp, Path.GetFullPath(r.Patch), ignoreCase: true);
            Assert.True(r.ReadBackHolds, r.ReadBack);
            Assert.Empty(r.Forwarded);
            using var patch = SkyrimMod.CreateFromBinaryOverlay(esp, SkyrimRelease.SkyrimSE);
            Assert.Equal(new[] { "Skyrim.esm", "RpD.esp" }, patch.ModHeader.MasterReferences.Select(m => m.Master.FileName.String));
            Assert.Equal("RpBorderCell", patch.EnumerateMajorRecords<ICellGetter>().Single().EditorID);
            Assert.Equal(L5, patch.EnumerateMajorRecords<INavigationMeshGetter>().Single().FormKey.ToString());
            var provider = Path.Combine(w.Instance, "mods", "RpD", "RpD.esp");
            // These records and their links are Skyrim-defined (master index zero in both files), so compare complete
            // record bytes, excluding the following owned-child GRUPs, with no FormID or field normalization.
            Assert.Equal(Record(provider, "WRLD", 0x800), Record(esp, "WRLD", 0x800));
            Assert.Equal(Record(provider, "CELL", 0x900), Record(esp, "CELL", 0x900));
            var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(esp)));
            Assert.True(sha == Golden, $"the patch's sha256 is {sha}, not the reviewed parent-winner golden ({Golden})");
        }
        finally { await desk.DisposeWriterAsync(); }
    }

    static byte[] Record(string path, string type, uint formId)
    {
        var bytes = File.ReadAllBytes(path);
        byte[]? Find(int start, int end)
        {
            for (int at = start; at < end;)
            {
                string signature = Encoding.ASCII.GetString(bytes, at, 4);
                int size = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at + 4, 4)));
                if (signature == "GRUP")
                {
                    if (Find(at + 24, at + size) is { } found) return found;
                    at += size;
                }
                else
                {
                    if (signature == type && BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at + 12, 4)) == formId)
                        return bytes.AsSpan(at, 24 + size).ToArray();
                    at += 24 + size;
                }
            }
            return null;
        }
        return Find(0, bytes.Length) ?? throw new InvalidOperationException($"{path} has no {type} {formId:X8}");
    }
}

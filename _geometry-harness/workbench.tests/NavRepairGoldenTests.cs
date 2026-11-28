using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>C2696 (the unit after R10, r11-window/GATE-A.md section 3: "a plan with no use_version row is written as today"):
/// the repair lane's write of a plan that carries no set, through the window's own desk, gives the very patch it gave before
/// the set route was added, byte for byte. The golden hash was read from this same test run on the tree before the unit
/// (7fdf10c1, a scratch copy built for it, r11-window/GATE-C.md says where): the repair fixture's L5 relink, written as
/// WbGolden.</summary>
[Collection("ProcessWatch")]
[Trait("tier", "integration")]
public sealed class NavRepairGoldenTests
{
    const string L5 = "000A05:Skyrim.esm";
    internal const string Golden = "BEFA871293D4FEE0051380D945DD3E7D1DAE382A734CD67C64355F2DFC35167C";   // base-golden/golden-1.log and golden-2.log

    static RankedFinding Row() => new(1, new FindingRow("geometry.navmesh-ownership", "EDGE-IDX", "Skyrim.esm", "RpA.esp", "L5 links R5 triangle 3, past its table",
                                                        L5, null, "the names read did not reach this reference, so its cell is not known", "finding", "edge-idx|" + L5), false, "", 0);

    [Fact]
    public async Task C2696_a_plan_with_no_set_is_written_by_the_lane_byte_for_byte_as_before()
    {
        using var w = new NavRepairWorld();
        var desk = new RepairDesk(() => (w.Candidate, new WriteTarget(w.Instance, "P", w.DataDir, w.Output), NavRepairWorld.Probe, Path.Combine(w.Root, "work")),
                                  t => Task.FromResult(PatchWriter.OpenInProcess(t, Path.Combine(w.Root, "hc-golden"), TestCorpus.Path, _ => { })));
        try
        {
            await desk.PreviewAsync(Row());
            var r = await desk.WriteAsync(Row(), "WbGolden");
            var esp = Path.GetFullPath(Path.Combine(w.Output, "houseCARL - WbGolden", "WbGolden.esp"));
            Assert.Equal(esp, Path.GetFullPath(r.Patch), ignoreCase: true);
            var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(esp)));
            Assert.True(sha == Golden, $"the patch's sha256 is {sha}, not the one the lane wrote before the set route ({Golden})");
        }
        finally { await desk.DisposeWriterAsync(); }
    }
}

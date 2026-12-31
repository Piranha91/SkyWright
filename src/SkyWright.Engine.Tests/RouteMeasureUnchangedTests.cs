using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Xunit;
using Xunit.Abstractions;

namespace SkyWright.Engine.Tests;

/// <summary>RN0-6: the route measurement's answers on <see cref="RouteScenes"/>' made-up scenes, every field, as one
/// digest, so this test fails when a change moves an answer. A change that is meant to move one updates the figures here
/// and says so.
///
/// 2026-12-31: the passage beside an object is measured on the geometry instead of counted in 16 u raster cells
/// (<see cref="RouteClearance"/>), which moves its three widths and its cap and nothing else. So there are two digests:
/// the one without the widths was taken with the engine as it was before that change (6f9a3639), the whole one after it.</summary>
[Trait("tier", "unit")]
public sealed class RouteMeasureUnchangedTests(ITestOutputHelper output)
{
    public const int Scenes = 600;

    static void Add(StringBuilder sb, RouteFacts f, bool widths)
    {
        static string F(float x) => x.ToString("R", CultureInfo.InvariantCulture);
        sb.Append(f.Judged).Append('|').Append(f.Why).Append('|').Append(f.Touched).Append('|').Append(f.Walkable).Append('|').Append(f.Free).Append('|')
          .Append(string.Concat(f.SplitAt.Select(b => b ? '1' : '0'))).Append('|').Append(string.Concat(f.SplitAtWithout.Select(b => b ? '1' : '0'))).Append('|')
          .Append(f.BoundaryGroups).Append('|').Append(F(f.Step)).Append('|').Append(f.Nx).Append('x').Append(f.Ny).Append('|')
          .Append(F(f.BandBottom)).Append('|').Append(F(f.BandTop)).Append('|').Append(f.Storeys).Append('|').Append(F(f.StoreyZ)).Append('|');
        if (f.Line is { } l)
            sb.Append(l.Status).Append('|').Append(l.Why).Append('|').Append(l.Ends).Append('|').Append(l.Pairs).Append('|').Append(l.PairsCut).Append('|')
              .Append(string.Join(";", l.Points.Select(p => F(p.X) + "," + F(p.Y)))).Append('|').Append(l.Cut).Append('|').Append(F(l.CutFrom)).Append('|')
              .Append(F(l.CutTo)).Append('|').Append(F(l.Length)).Append('|')
              .Append(widths ? $"{F(l.Passage)}|{F(l.PassageLeft)}|{F(l.PassageRight)}|{F(l.PassageCap)}|" : "").Append(F(l.CutRise)).Append('|').Append(F(l.CutFloat)).Append('|')
              .Append(l.CutOnStairs);
        sb.Append('\n');
    }

    [Fact]
    public void TheMeasurementsAnswersOnTheMadeUpScenesHaveNotMoved()
    {
        var sb = new StringBuilder(); var without = new StringBuilder();
        int measured = 0, judged = 0, touched = 0, lines = 0, cutLines = 0, coarse = 0, twoStoreys = 0;
        for (int seed = 0; seed < Scenes; seed++)
        {
            var s = RouteScenes.Make(seed);
            foreach (var ground in new[] { s.Whole, s.Cut, s.Kept })
            {
                var f = RouteScenes.Measure(s, ground);
                Add(sb, f, widths: true); Add(without, f, widths: false);
                measured++;
                if (f.Judged) judged++;
                if (f.Touched > 0) touched++;
                if (f.Line is { Found: true }) lines++;
                if (f.Line is { Cut: true }) cutLines++;
                if (f.Step > RouteScenes.Step) coarse++;
                if (f.Storeys > 1) twoStoreys++;
            }
        }
        static string Digest(StringBuilder b) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(b.ToString())));
        string said = $"measured {measured}, judged {judged}, touched {touched}, line found {lines}, line cut {cutLines}, coarser raster {coarse}, more than one storey {twoStoreys}; digest {Digest(without)}";
        output.WriteLine(said); output.WriteLine(Digest(sb));
        Assert.Equal(Expected, said);
        Assert.Equal(ExpectedWithWidths, Digest(sb));
    }

    const string Expected = "measured 1800, judged 1647, touched 1054, line found 109, line cut 60, coarser raster 147, more than one storey 198; "
                          + "digest F2E70D12C1E00934A8BE2B9EEF8FE3724FBF02CCDF60E464465D37C29F103FBB";
    const string ExpectedWithWidths = "3B4320072A079B053EDA038E64C617B8EA08BB2755DD9A35800F63886AF67102";
}

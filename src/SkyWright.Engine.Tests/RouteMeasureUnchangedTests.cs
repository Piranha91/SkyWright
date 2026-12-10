using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Xunit;
using Xunit.Abstractions;

namespace SkyWright.Engine.Tests;

/// <summary>RN0-6: the route measurement's answers on <see cref="RouteScenes"/>' made-up scenes, every field, as one
/// digest. The digest and the counts beside it were taken at c2d62cae, before the measurement's window, height read and
/// actor column were moved into helpers it shares with <see cref="RouteConnectivity.FloorsTouched"/>, so this test fails
/// when that sharing (or any later change) moves an answer. A change that is meant to move one updates the figures here
/// and says so.</summary>
[Trait("tier", "unit")]
public sealed class RouteMeasureUnchangedTests(ITestOutputHelper output)
{
    public const int Scenes = 600;

    static void Add(StringBuilder sb, RouteFacts f)
    {
        static string F(float x) => x.ToString("R", CultureInfo.InvariantCulture);
        sb.Append(f.Judged).Append('|').Append(f.Why).Append('|').Append(f.Touched).Append('|').Append(f.Walkable).Append('|').Append(f.Free).Append('|')
          .Append(string.Concat(f.SplitAt.Select(b => b ? '1' : '0'))).Append('|').Append(string.Concat(f.SplitAtWithout.Select(b => b ? '1' : '0'))).Append('|')
          .Append(f.BoundaryGroups).Append('|').Append(F(f.Step)).Append('|').Append(f.Nx).Append('x').Append(f.Ny).Append('|')
          .Append(F(f.BandBottom)).Append('|').Append(F(f.BandTop)).Append('|').Append(f.Storeys).Append('|').Append(F(f.StoreyZ)).Append('|');
        if (f.Line is { } l)
            sb.Append(l.Status).Append('|').Append(l.Why).Append('|').Append(l.Ends).Append('|').Append(l.Pairs).Append('|').Append(l.PairsCut).Append('|')
              .Append(string.Join(";", l.Points.Select(p => F(p.X) + "," + F(p.Y)))).Append('|').Append(l.Cut).Append('|').Append(F(l.CutFrom)).Append('|')
              .Append(F(l.CutTo)).Append('|').Append(F(l.Length)).Append('|').Append(F(l.Passage)).Append('|').Append(F(l.PassageLeft)).Append('|')
              .Append(F(l.PassageRight)).Append('|').Append(F(l.PassageCap)).Append('|').Append(F(l.CutRise)).Append('|').Append(F(l.CutFloat)).Append('|')
              .Append(l.CutOnStairs);
        sb.Append('\n');
    }

    [Fact]
    public void TheMeasurementsAnswersOnTheMadeUpScenesAreTheOnesBeforeItsHelpersWereShared()
    {
        var sb = new StringBuilder();
        int measured = 0, judged = 0, touched = 0, lines = 0, cutLines = 0, coarse = 0, twoStoreys = 0;
        for (int seed = 0; seed < Scenes; seed++)
        {
            var s = RouteScenes.Make(seed);
            foreach (var ground in new[] { s.Whole, s.Cut, s.Kept })
            {
                var f = RouteScenes.Measure(s, ground);
                Add(sb, f);
                measured++;
                if (f.Judged) judged++;
                if (f.Touched > 0) touched++;
                if (f.Line is { Found: true }) lines++;
                if (f.Line is { Cut: true }) cutLines++;
                if (f.Step > RouteScenes.Step) coarse++;
                if (f.Storeys > 1) twoStoreys++;
            }
        }
        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
        string said = $"measured {measured}, judged {judged}, touched {touched}, line found {lines}, line cut {cutLines}, coarser raster {coarse}, more than one storey {twoStoreys}; digest {digest}";
        output.WriteLine(said);
        Assert.Equal(Expected, said);
    }

    const string Expected = "measured 1800, judged 1647, touched 1054, line found 109, line cut 60, coarser raster 147, more than one storey 198; "
                          + "digest 4DCECA537011408468DED7BD4DC72E8DBB46A5DDB0C3F48D0C2E861CE2E477D0";
}

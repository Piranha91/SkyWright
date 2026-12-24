using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>Where a bundle keeps its access files has one owner, which the bundle step and the app both ask.</summary>
public class AccessBundlePathTests
{
    [Fact]
    public void A_bundles_access_files_are_where_the_saved_files_owner_says()
    {
        Assert.Equal(("enrichment/access-join/access-join.json", "enrichment/access-join/access-recheck.json"), (AccessJoinFile.BundleFile, AccessJoinFile.BundleRecheckFile));
        string dir = Path.Combine(Path.GetTempPath(), "a bundle");
        Assert.Equal(Path.Combine(dir, "enrichment", "access-join", "access-join.json"), AccessJoinFile.PathIn(dir));
        Assert.Equal(Path.Combine(dir, "enrichment", "access-join", "access-recheck.json"), AccessJoinFile.RecheckPathIn(dir));
    }
}

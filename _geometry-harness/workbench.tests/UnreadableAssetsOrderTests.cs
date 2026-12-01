using ViewProbe;
using Xunit;

namespace WorkbenchTests;

/// <summary>The process's unreadable-asset list comes out in a stable order (by kind and asset), whatever order the
/// read-ahead's workers recorded their extraction failures in.</summary>
public sealed class UnreadableAssetsOrderTests
{
    [Fact]
    public void Extraction_failures_come_out_by_asset_not_by_the_order_the_workers_finished()
    {
        string tag = Guid.NewGuid().ToString("N");
        UnreadableAssets.ArchiveReadFailed($@"textures\{tag}\zz.dds", @"C:\x\b.bsa", "late worker");
        UnreadableAssets.ArchiveReadFailed($@"textures\{tag}\aa.dds", @"C:\x\a.bsa", "early worker");
        var mine = UnreadableAssets.Entries.Where(e => e.Asset.Contains(tag, StringComparison.Ordinal)).Select(e => e.Asset).ToList();
        Assert.Equal(new[] { $@"textures\{tag}\aa.dds", $@"textures\{tag}\zz.dds" }, mine);
    }
}

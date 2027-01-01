using HarnessShared;
using Xunit;

namespace SkyWright.Engine.Tests;

/// <summary>Whose navmesh edit the winning version leaves out (<see cref="DetectorModel.FindClobber"/>). Plugin 0 defines the
/// navmesh; each case gives, in load order, the version each plugin supplies and the plugins it declares.</summary>
[Trait("tier", "unit")]
public sealed class LostNavmeshEditTests
{
    static (int Loser, int Winner, bool Material)? Find(string versions, params (int Plugin, int On)[] declares) =>
        DetectorModel.FindClobber(Enumerable.Range(0, versions.Length).ToList(),
            (p, on) => declares.Contains((p, on)), p => (1, 1, versions[p]));

    [Fact]
    public void An_edit_another_mod_overwrites_is_lost() => Assert.Equal((1, 2, true), Find("oab"));

    /// <summary>A's edit is lost to B's version; C then forwards B's unchanged and wins. The forward changed nothing about A.</summary>
    [Fact]
    public void An_identical_forward_never_hides_the_lost_edit_behind_it()
    {
        Assert.Equal((1, 3, true), Find("oabb"));
        Assert.Equal((1, 3, true), Find("oabb", (3, 2)));
        Assert.Equal((1, 4, true), Find("oabbb"));
    }

    static int Supplier(string versions) =>
        DetectorModel.WinningVersionSupplier(Enumerable.Range(0, versions.Length).ToList(), p => (1, 1, versions[p]));

    /// <summary>Definer, A (55 triangles), B (93), C forwarding B: C wins with B's version.</summary>
    [Fact]
    public void A_forwarded_version_keeps_its_winner_and_names_its_supplier()
    {
        Assert.Equal((1, 3, true), Find("oabb"));
        Assert.Equal(2, Supplier("oabb"));
        Assert.Equal(2, Supplier("oab"));       // the winner's own version
        Assert.Equal(0, Supplier("oao"));       // the original put back
        Assert.Null(Find("oob"));               // A copied the original: nothing of A's is lost to B
    }

    /// <summary>A carries the original along unchanged, so B's edit takes nothing from it.</summary>
    [Fact]
    public void An_unchanged_copy_is_no_edit_so_nobody_is_blamed_for_it()
    {
        Assert.Null(Find("oob"));
        // unchanged from the mod it was built on, not from the original: 2 carries 1's version, which 3 was built on
        Assert.Null(Find("oaab", (2, 1), (3, 1)));
        // and a copy does not stand in front of a real edit before it
        Assert.Equal((1, 3, true), Find("oaob"));
    }

    /// <summary>A plugin that puts the original back over the mod it was built on has made an edit.</summary>
    [Fact]
    public void Putting_the_original_back_over_its_own_master_is_an_edit() =>
        Assert.Equal((2, 3, true), Find("oaob", (2, 1), (3, 1)));

    [Fact]
    public void An_edit_the_winner_was_built_on_is_not_lost()
    {
        Assert.Null(Find("oab", (2, 1)));
        // the winner forwards the version of a mod that was built on the edit
        Assert.Null(Find("oabb", (2, 1), (3, 2)));
        Assert.NotNull(Find("oabc", (2, 1)));   // a different version stands on its own masters only
    }

    [Fact]
    public void An_edit_the_winner_carries_whole_is_reported_as_no_loss() => Assert.Equal((1, 2, false), Find("oaa"));
}

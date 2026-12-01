using SkyWright.Patch;
using Xunit;

namespace SkyWright.Engine.Tests;

public sealed class ReadToolCallsTests
{
    [Theory]
    [InlineData("housecarl_apply")]
    [InlineData("housecarl_forward")]
    [InlineData("housecarl_remove")]
    [InlineData("not_a_tool")]
    public void A_nonread_is_refused_before_the_service_or_binder_can_be_used(string tool)
    {
        // No usable service, and arguments the general binder refuses differently: the read gate must run first.
        var refusal = Assert.Throws<InvalidOperationException>(() => ReadToolCalls.Invoke(null!, tool,
            new Dictionary<string, object?> { ["in_place"] = true, ["acknowledge"] = true }));
        Assert.Equal($"SkyWright's record reader does not answer {tool}; ask for housecarl_records, housecarl_check or housecarl_asset_status.", refusal.Message);
    }
}

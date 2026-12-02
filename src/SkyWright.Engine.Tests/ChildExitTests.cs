using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests;

public sealed class ChildExitTests
{
    [Fact]
    public void A_process_whose_handle_did_not_signal_is_never_a_confirmed_stop()
    {
        using var child = ChildRunner.Launched.Start(new ChildJob("exit-test", new[] { "cmd.exe", "/c", "ping -n 120 127.0.0.1" }),
            pipes: true, suspended: true, null, null);
        Assert.Null(child.Refused);
        // Windows may report an empty job before signaling the process. Hold that observation at timeout.
        bool waited = false;
        child.StopWaitForTest = (_, _) => { waited = true; return 258; };
        var result = child.Stop(2);
        Assert.True(waited);
        Assert.False(result.Gone);
        Assert.Contains("exit was NOT confirmed", result.How);
        Assert.NotNull(child.WaitForExit(5));
    }
}

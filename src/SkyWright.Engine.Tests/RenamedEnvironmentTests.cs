using SkyWright.RunLog;
using Xunit;

namespace SkyWright.Engine.Tests;

public sealed class RenamedEnvironmentTests
{
    [Fact]
    public void An_old_only_reader_setting_refuses_but_an_explicit_new_one_wins()
    {
        var env = new Dictionary<string, string> { ["HOUSECARL_RECORD_READER_CMD"] = "old-reader" };
        string? Get(string name) => env.GetValueOrDefault(name);
        var ex = Assert.Throws<InvalidOperationException>(() => RenamedEnvironment.Read("SKYWRIGHT_RECORD_READER_CMD", Get));
        Assert.Equal("HOUSECARL_RECORD_READER_CMD is set but SkyWright now reads SKYWRIGHT_RECORD_READER_CMD; rename the setting and try again.", ex.Message);
        env["SKYWRIGHT_RECORD_READER_CMD"] = "selected-reader";
        Assert.Equal("selected-reader", RenamedEnvironment.Read("SKYWRIGHT_RECORD_READER_CMD", Get));
        env["SKYWRIGHT_RECORD_READER_CMD"] = " ";
        Assert.NotNull(RenamedEnvironment.Refusal("SKYWRIGHT_RECORD_READER_CMD", Get));
    }

    [Fact]
    public void External_launch_and_selected_run_store_keep_their_own_policy()
    {
        var env = new Dictionary<string, string>
        {
            ["WB_HOUSECARL_LAUNCH"] = "external.json", ["HOUSECARL_RUNLOG_DIR"] = "external-runs",
            ["SKYWRIGHT_RUNLOG_DIR"] = "owned-runs", ["HOUSECARL_SESSION_ID"] = "external-session",
        };
        string? Get(string name) => env.GetValueOrDefault(name);
        Assert.Equal("external.json", RenamedEnvironment.Read("WB_HOUSECARL_LAUNCH", Get));
        Assert.Equal("owned-runs", RenamedEnvironment.Read("SKYWRIGHT_RUNLOG_DIR", Get));
        Assert.Null(RenamedEnvironment.Refusal("SKYWRIGHT_SESSION_ID", Get));
    }
}

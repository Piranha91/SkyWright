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
    public void A_setting_suppressed_for_a_child_is_blanked_under_both_names_and_the_old_only_refusal_stands()
    {
        // the parent as this machine has it: both names set (old names spelled only by their owner)
        string oldConfig = RenamedEnvironment.Names["SKYWRIGHT_HARNESS_CONFIG"], oldTable = RenamedEnvironment.Names["SKYWRIGHT_PRIMITIVE_SOLIDITY"];
        var parent = new Dictionary<string, string> { ["SKYWRIGHT_HARNESS_CONFIG"] = "machine.json", [oldConfig] = "machine.json" };
        var child = new Dictionary<string, string>(parent);
        foreach (var (k, v) in RenamedEnvironment.Suppressed("SKYWRIGHT_HARNESS_CONFIG", "SKYWRIGHT_PRIMITIVE_SOLIDITY")) child[k] = v;
        string? InChild(string name) => child.GetValueOrDefault(name);
        Assert.Null(RenamedEnvironment.Refusal("SKYWRIGHT_HARNESS_CONFIG", InChild));
        Assert.Null(RenamedEnvironment.Refusal("SKYWRIGHT_PRIMITIVE_SOLIDITY", InChild));
        Assert.Equal("", RenamedEnvironment.Read("SKYWRIGHT_HARNESS_CONFIG", InChild));
        Assert.Equal(new[] { oldConfig, oldTable, "SKYWRIGHT_HARNESS_CONFIG", "SKYWRIGHT_PRIMITIVE_SOLIDITY" }.Order(StringComparer.Ordinal),
                     RenamedEnvironment.Suppressed("SKYWRIGHT_HARNESS_CONFIG", "SKYWRIGHT_PRIMITIVE_SOLIDITY").Keys.Order(StringComparer.Ordinal));
        Assert.All(RenamedEnvironment.Suppressed("SKYWRIGHT_HARNESS_CONFIG", "SKYWRIGHT_PRIMITIVE_SOLIDITY").Values, v => Assert.Equal("", v));
        // the old name alone, nothing suppressed: still refused
        var oldOnly = new Dictionary<string, string> { [oldConfig] = "machine.json" };
        Assert.Equal($"{oldConfig} is set but SkyWright now reads SKYWRIGHT_HARNESS_CONFIG; rename the setting and try again.",
                     RenamedEnvironment.Refusal("SKYWRIGHT_HARNESS_CONFIG", n => oldOnly.GetValueOrDefault(n)));
        Assert.Throws<ArgumentException>(() => RenamedEnvironment.Suppressed("SKYWRIGHT_RUNLOG_DIR"));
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

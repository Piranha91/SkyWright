extern alias npcaccessprobe;

using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Core;
using Xunit;
using ProbeArmOpen = npcaccessprobe::HarnessShared.AccessArmOpen;

namespace SkyWright.Engine.Tests.Access;

/// <summary>A load order that cannot be opened to its end leaves no plugin open: npcaccessprobe's own openers, called in this process
/// (the end of a process would close the files and hide it), over an instance with a good plugin followed by one cut off after
/// its header.</summary>
public sealed class AccessSetupOpenFailureTests : IDisposable
{
    const string Good = "Good.esp", Cut = "Cut.esp", Profile = "P";
    readonly string _dir = Path.Combine(Path.GetTempPath(), "access-open-failure-" + Guid.NewGuid().ToString("N")[..8]);
    string Instance => Path.Combine(_dir, "instance");
    string Game => Path.Combine(_dir, "game");
    string GoodPath => Path.Combine(Instance, "mods", "GoodMod", Good);
    string CutPath => Path.Combine(Instance, "mods", "CutMod", Cut);
    string Candidate => Path.Combine(_dir, "combined.json");
    readonly long _whole;

    public AccessSetupOpenFailureTests()
    {
        foreach (var d in new[] { Path.Combine(Game, "Data"), Path.Combine(Instance, "overwrite"), Path.Combine(Instance, "profiles", Profile), Path.GetDirectoryName(GoodPath)!, Path.GetDirectoryName(CutPath)! })
            Directory.CreateDirectory(d);
        WritePlugin(GoodPath); WritePlugin(CutPath);
        _whole = new FileInfo(CutPath).Length;
        string profile = Path.Combine(Instance, "profiles", Profile);
        File.WriteAllLines(Path.Combine(profile, "modlist.txt"), ["+CutMod", "+GoodMod"]);
        File.WriteAllLines(Path.Combine(profile, "plugins.txt"), ["*" + Good, "*" + Cut]);
        File.WriteAllLines(Path.Combine(profile, "loadorder.txt"), [Good, Cut]);
        Order("combined", Candidate, [Good, Cut], ["CutMod", "GoodMod"]);
        Order("without-selection", Path.Combine(_dir, "without.json"), [Good], ["GoodMod"]);
        new AccessArmOrders(AccessArmOrders.CurrentSchema, AccessArmOrders.InPlace, new("without-selection", "without.json"), new("combined", "combined.json"),
                            [new AccessArmSelectionMod("CutMod", [Cut], ["CutMod"])]).Write(Path.Combine(_dir, "arm-orders.json"));
    }

    public void Dispose()
    {
        // a file still held is the test's own finding, never hidden behind the clean-up's error
        try { Directory.Delete(_dir, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static void WritePlugin(string path)
    {
        var mod = new SkyrimMod(ModKey.FromFileName(Path.GetFileName(path)), SkyrimRelease.SkyrimSE);
        for (int i = 0; i < 4; i++) mod.Furniture.Add(new Furniture(mod.GetNextFormKey(), SkyrimRelease.SkyrimSE) { EditorID = "AxStool" + i });
        mod.WriteToBinary(path);
    }

    static void Order(string arm, string path, List<string> plugins, List<string> mods) =>
        new CandidateFile(ConfigurationIdentity.CurrentSchema, arm, Profile, plugins, mods, [],
                          CandidateFile.TextProvenance(new Dictionary<string, string> { ["arm"] = arm })).Write(path);

    /// <summary>The second plugin keeps its header, which the load order's own checks read, and loses the end of its records.</summary>
    void CutOff() { using var fs = new FileStream(CutPath, FileMode.Open, FileAccess.Write); fs.SetLength(_whole - 20); }

    static Exception? Write(string path) => Record.Exception(() => { using var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None); });

    void NothingIsHeld(string after)
    {
        Assert.True(Write(GoodPath) is null, $"{after}: the plugin before the unreadable one is still open: {Write(GoodPath)?.Message}");
        Assert.True(Write(CutPath) is null, $"{after}: the unreadable plugin is still open: {Write(CutPath)?.Message}");
    }

    npcaccessprobe::HarnessShared.AccessOpenArm OpenArm() =>
        ProbeArmOpen.Open("combined", Candidate, Profile, Game, ProbeArmOpen.Layout.Of(Instance, Game), _ => { });

    /// <summary>The setup opened for a run that shares no readings: opened whole it holds both plugins until it is disposed; stopped by
    /// the second plugin it holds neither.</summary>
    [Fact]
    public void A_setup_that_cannot_be_opened_leaves_no_plugin_open()
    {
        using (OpenArm()) Assert.True(Write(GoodPath) is IOException, "an open setup should hold its plugins");
        NothingIsHeld("after a setup that opened");
        CutOff();
        var ex = Record.Exception(() => { using var _ = OpenArm(); });
        Assert.NotNull(ex);
        Assert.DoesNotContain("could not be resolved", ex.Message);
        NothingIsHeld("after a setup that did not");
    }

    /// <summary>The same for the two measuring runs that open every plugin of an order themselves: the census and --open-cost.</summary>
    [Theory]
    [InlineData("census")]
    [InlineData("open-cost")]
    public void A_measuring_run_stopped_by_an_unreadable_plugin_leaves_no_plugin_open(string run)
    {
        void Run()
        {
            if (run == "open-cost") { npcaccessprobe::AccessOpenCostRun.Run(Path.Combine(_dir, "arm-orders.json"), Instance, Profile, Game, null, _ => { }); return; }
            var lay = ProbeArmOpen.Layout.Of(Instance, Game);
            using var assets = AssetResolver.Build(lay.OverwriteDir, lay.ModsDir, lay.DataDir, ["CutMod", "GoodMod"], []);
            npcaccessprobe::AccessCensus.Run(new([GoodPath, CutPath], lay.ModsDir, assets, [], null, "", null, "test"), _ => { });
        }
        Run();
        NothingIsHeld("after a run to its end");
        CutOff();
        var ex = Record.Exception(Run);
        Assert.NotNull(ex);
        Assert.DoesNotContain("could not be resolved", ex.Message);
        NothingIsHeld("after a run that was stopped");
    }

    /// <summary>The same for the opening that --end-states and --one-way-links share.</summary>
    [Fact]
    public void An_end_states_run_whose_combined_setup_cannot_be_read_leaves_no_plugin_open()
    {
        CutOff();
        var input = new npcaccessprobe::AccessEndStatesRun.Input(Path.Combine(_dir, "arm-orders.json"), Instance, Profile, Game, Path.Combine(_dir, "out"), "",
                                                            Path.Combine(Contracts.AccessTestCalibrationGuardTests.BuildData(), "primitive-solidity.json"), null, null, null);
        var ex = Record.Exception(() => npcaccessprobe::AccessEndStatesRun.Open(input, _ => { }));
        Assert.IsType<InvalidDataException>(ex);
        Assert.StartsWith("The combined setup could not be read (its plugins could not be read (", ex.Message);
        Assert.DoesNotContain("could not be resolved", ex.Message);
        NothingIsHeld("after the run's opening failed");
    }
}

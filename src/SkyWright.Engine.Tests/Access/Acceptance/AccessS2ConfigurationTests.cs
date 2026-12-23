using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Brief S2 turn 13 item 1 (plan 2.10, 13.110 ruling 3): the NPC check fills its result's configuration identity once, from the
// inputs the run used: the calibration file's hash, the movement setup, the marker table's hash, the model version, the arms
// and selection record, and every shape the combined setup's rooms read (path, provider, content hash), each once.

public class AccessS2ConfigurationTests
{
    [Fact]
    public void The_result_names_the_configuration_it_ran_on_from_its_own_inputs()
    {
        var (s, _, _, strip) = StrandedHall.Build();
        using var _s = s;
        var input = s.Input(Cal.Test, [s.F.Master, strip]);
        var r = NpcAccessCheck.Run(input);
        var c = r.Configuration;
        Assert.NotNull(c);
        Assert.Null(c!.Problem());
        Assert.Equal("calibration " + input.Calibration.Sha256 + ", markers " + input.MarkerTableSha256 + ", model " + input.ModelVersion
                     + ", setup " + input.Setup.Setup?.Name + " " + input.Setup.How + ", arms " + input.Arms!.Canonical(),
                     "calibration " + c.CalibrationSha256 + ", markers " + c.MarkerTableSha256 + ", model " + c.ModelVersion
                     + ", setup " + c.Setup.Setup?.Name + " " + c.Setup.How + ", arms " + c.Arms?.Canonical());
        // every shape the combined setup's rooms read, once each, as the combined arm's scenes name them
        var view = input.Scenes!.Build(AccessArms.Combined, []).View!;
        var expected = view.Cells.Select(view.Scene).OfType<AccessScene>().SelectMany(x => x.ShapesRead)
                           .Select(x => $"{AccessModelPath.Of(x.Path)} from {x.Provider} {x.Sha256}").Distinct().Order(StringComparer.Ordinal).ToList();
        Assert.NotEmpty(expected);
        Assert.Equal(string.Join("\n", expected), string.Join("\n", c.Shapes.Select(x => $"{x.Path} from {x.Provider} {x.ContentSha256}").Order(StringComparer.Ordinal)));
    }

    [Fact]
    public void Two_runs_on_the_same_inputs_have_one_key_and_a_replaced_floor_model_changes_it()
    {
        var (s, _, _, strip) = StrandedHall.Build();
        using var _s = s;
        var a = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, strip])).Configuration!;
        var b = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, strip])).Configuration!;
        var floor = s.F.Meshes.Single(m => m.Key.Contains($"_{Scene.ChairHallX}x{Scene.ChairHallY}x16_", StringComparison.Ordinal));
        s.F.ReplaceMesh(floor.Key, floor.Value with { Provider = "Loose Floor Replacer" });
        var c = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, strip])).Configuration!;
        Assert.Equal("same: True, replaced: False, refusal: The shape",
                     $"same: {a.Key == b.Key}, replaced: {a.Key == c.Key}, refusal: {string.Join(" ", (AccessConfigurationIdentity.RefuseComparison(a, c)?.Text ?? "none").Split(' ').Take(2))}");
    }
}

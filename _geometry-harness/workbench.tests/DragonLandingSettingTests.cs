using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Item 39: the Dragon landing markers choice is saved with the view's weather and read back. Since 2026-12-08 the
/// dragon model is the default: a file with no choice reads as the dragon, and the pad is stored explicitly.</summary>
public sealed class DragonLandingSettingTests
{
    [Fact]
    public void The_choice_is_remembered_and_a_file_with_none_reads_as_the_dragon()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sw-dragon-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, LauncherSettings.FileName);
            var s = new LauncherSettings("X:/Lab", "Default", "C:/Game", "X:/Out", null, Weather: "area");
            Assert.Equal(DragonLanding.Dragon, DragonLandingChoice.Items[0].Choice);                 // the default is listed first
            Assert.Null(LauncherSettings.Save(path, s with { DragonLanding = DragonLandingChoice.Word(DragonLanding.Pad) }));
            Assert.Contains("\"pad\"", File.ReadAllText(path), StringComparison.Ordinal);            // the pad is stored by name
            var back = LauncherSettings.Load(path);
            Assert.Null(back.Refusal);
            Assert.Equal(DragonLanding.Pad, DragonLandingChoice.Parse(back.Settings!.DragonLanding));
            Assert.Equal("area", back.Settings.Weather);                                       // kept beside the rest

            Assert.Null(LauncherSettings.Save(path, s with { DragonLanding = DragonLandingChoice.Word(DragonLanding.Dragon) }));
            Assert.DoesNotContain("dragon", File.ReadAllText(path), StringComparison.OrdinalIgnoreCase);   // the default writes nothing
            Assert.Equal(DragonLanding.Dragon, DragonLandingChoice.Parse(LauncherSettings.Load(path).Settings!.DragonLanding));
            Assert.Equal(DragonLanding.Dragon, DragonLandingChoice.Parse("dragon"));                // a file from before still reads

            // a file written before the choice existed
            File.WriteAllText(path, """
                {
                  "instance": "X:/Lab",
                  "profile": "Default",
                  "game": "C:/Game",
                  "output": "X:/Out",
                  "weather": "area"
                }
                """);
            var old = LauncherSettings.Load(path);
            Assert.Null(old.Refusal);
            Assert.Null(old.Settings!.DragonLanding);
            Assert.Equal(DragonLanding.Dragon, DragonLandingChoice.Parse(old.Settings.DragonLanding));

            Assert.Throws<InvalidOperationException>(() => DragonLandingChoice.Parse("wyvern"));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}

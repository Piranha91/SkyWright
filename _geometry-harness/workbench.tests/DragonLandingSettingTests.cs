using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Item 39: the Dragon landing markers choice is saved with the view's weather and read back; an older file reads as the pad.</summary>
public sealed class DragonLandingSettingTests
{
    [Fact]
    public void The_choice_is_remembered_and_an_older_file_reads_as_the_pad()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sw-dragon-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, LauncherSettings.FileName);
            var s = new LauncherSettings("X:/Lab", "Default", "C:/Game", "X:/Out", null, Weather: "area");
            Assert.Null(LauncherSettings.Save(path, s with { DragonLanding = DragonLandingChoice.Word(DragonLanding.Dragon) }));
            var back = LauncherSettings.Load(path);
            Assert.Null(back.Refusal);
            Assert.Equal(DragonLanding.Dragon, DragonLandingChoice.Parse(back.Settings!.DragonLanding));
            Assert.Equal("area", back.Settings.Weather);                                       // kept beside the rest

            Assert.Null(LauncherSettings.Save(path, s with { DragonLanding = DragonLandingChoice.Word(DragonLanding.Pad) }));
            Assert.DoesNotContain("dragon", File.ReadAllText(path), StringComparison.OrdinalIgnoreCase);   // the default writes nothing
            Assert.Equal(DragonLanding.Pad, DragonLandingChoice.Parse(LauncherSettings.Load(path).Settings!.DragonLanding));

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
            Assert.Equal(DragonLanding.Pad, DragonLandingChoice.Parse(old.Settings.DragonLanding));

            Assert.Throws<InvalidOperationException>(() => DragonLandingChoice.Parse("wyvern"));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}

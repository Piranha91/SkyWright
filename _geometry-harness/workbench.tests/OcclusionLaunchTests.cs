using System.Text.Json;
using Workbench;
using Xunit;

namespace WorkbenchTests;

[Collection("Shell"), Trait("tier", "unit")]
public sealed class OcclusionLaunchTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Explicit_continue_keeps_the_original_plan_and_publishes_only_after_verification(bool failVerification)
    {
        string root = Path.Combine(Path.GetTempPath(), "wb-occlusion-launch-" + Guid.NewGuid().ToString("N"));
        foreach (var dir in new[] { "profiles/P", "mods/Selected", "Data", "overwrite" }) Directory.CreateDirectory(Path.Combine(root, dir));
        File.WriteAllText(Path.Combine(root, "ModOrganizer.ini"), "[General]\nselected_profile=@ByteArray(P)\n");
        File.WriteAllText(Path.Combine(root, "profiles/P/modlist.txt"), "+Selected\n");
        File.WriteAllText(Path.Combine(root, "profiles/P/plugins.txt"), "");
        File.WriteAllText(Path.Combine(root, "profiles/P/loadorder.txt"), "");
        string script = Path.Combine(root, "standin.py"), exe = Path.Combine(root, "standin.cmd");
        File.WriteAllText(script, """
            import json,sys
            from pathlib import Path
            root=Path(__file__).resolve().parent; a=sys.argv[1:]; verb=a[0]
            with (root/'calls.jsonl').open('a') as f: f.write(json.dumps(a)+'\n')
            def val(flag): return a[a.index(flag)+1]
            if verb=='run':
                out=Path(val('--out'))/'bundle'/'evidence'; out.mkdir(parents=True); (out/'manifest.json').write_text('{}')
                (root/'entry-copy.json').write_text(Path(val('--entry')).read_text())
            if verb=='bundle':
                out=Path(val('--out')); out.mkdir(parents=True); (out/'manifest.json').write_text('{}')
            print(verb+' completed',flush=True)
            if verb=='verify-bundle' and (root/'fail').exists(): sys.exit(3)
            """);
        File.WriteAllText(exe, "@echo off\r\npython \"%~dp0standin.py\" %*\r\n");
        string? pipeline = Environment.GetEnvironmentVariable("WB_PIPELINE_CMD"), controller = Environment.GetEnvironmentVariable("WB_RUNCONTROL");
        var oldBundle = ShellCollection.Ui.Value.Invoke(() => Shell.Bundle);
        await using var l = new Launcher { SettingsPath = Path.Combine(root, "settings.json") };
        try
        {
            Environment.SetEnvironmentVariable("WB_PIPELINE_CMD", exe); Environment.SetEnvironmentVariable("WB_RUNCONTROL", exe);
            await l.OpenProfileAsync("free", root, "P", root); l.SelectMods(["Selected"], "set");
            l.SelectProbes([OcclusionRows.CheckId]); l.SetOutput(root + "-out");
            l.Run(); await l.RunTask!.WaitAsync(TimeSpan.FromSeconds(20)); Assert.Equal("done", l.RunState);
            using var entry = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "entry-copy.json")));
            Assert.Equal(OcclusionRows.CheckId, Assert.Single(entry.RootElement.GetProperty("evaluation").GetProperty("optIn").EnumerateArray()).GetString());
            string original = l.RunBundle!, manifest = File.ReadAllText(Path.Combine(original, "manifest.json"));
            Shell.Bundle = new BundleConflicts { Dir = original, PlanId = "stand-in", Arm = "baseline", Targets = [], VerifyPath = "", VerifySummary = "",
                Rows = [], Notes = [], EmitsRead = [], OcclusionPending = true };
            if (failVerification) File.WriteAllText(Path.Combine(root, "fail"), "fail verification");
            Assert.True(l.CanContinue); l.Continue(); await l.RunTask!.WaitAsync(TimeSpan.FromSeconds(20));
            var calls = File.ReadAllLines(Path.Combine(root, "calls.jsonl")).Select(x => JsonSerializer.Deserialize<string[]>(x)!).ToArray();
            Assert.Equal(new[] { "run", "resume", "finalize", "bundle", "verify-bundle" }, calls.Select(x => x[0]));
            Assert.Equal(Path.Combine(l.RunFolder!, "run", "evaluation"), calls[1][2]);
            Assert.Equal(manifest, File.ReadAllText(Path.Combine(original, "manifest.json")));
            if (failVerification) { Assert.Equal("refused", l.RunState); Assert.Equal(original, l.RunBundle); Assert.True(l.CanContinue); }
            else { Assert.Equal("done", l.RunState); Assert.NotEqual(original, l.RunBundle); Assert.False(l.CanContinue); }
        }
        finally
        {
            Shell.Bundle = oldBundle;
            Environment.SetEnvironmentVariable("WB_PIPELINE_CMD", pipeline); Environment.SetEnvironmentVariable("WB_RUNCONTROL", controller);
            Directory.Delete(root, true); if (Directory.Exists(root + "-out")) Directory.Delete(root + "-out", true);
        }
    }

    [Fact]
    public void Existing_bundle_destination_is_refused_before_a_command_is_created()
    {
        string root = Path.Combine(Path.GetTempPath(), "wb-occlusion-existing-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try { Assert.Throws<InvalidOperationException>(() => RunEngine.OfBuiltIn("absent.exe").Continuation("evaluation", root, "runlog")); }
        finally { Directory.Delete(root); }
    }
}

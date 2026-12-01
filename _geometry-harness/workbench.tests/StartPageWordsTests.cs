using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The owner's rulings on the Start page's words (decisions rows 183 and 185): the channel is headed "Conflict
/// Detection Workflow", and the word "probe" is nowhere a modder can see it: the page's text, its tooltips, its buttons,
/// the sentences the launcher puts on the page. Internal names, logs and state-tool keys keep their words.</summary>
[Collection("Shell"), Trait("tier", "render")]
public sealed class StartPageWordsTests
{
    /// <summary>Every string the page shows or announces: text, tooltips, button and header contents, accessible names;
    /// collapsed parts included (Details, Advanced), read from the logical tree.</summary>
    internal static List<string> Words(DependencyObject root)
    {
        var said = new List<string>();
        void Add(object? o) { if (o is string s && s.Length > 0) said.Add(s); else if (o is DependencyObject d) Walk(d); }
        void Walk(DependencyObject node)
        {
            switch (node)
            {
                case TextBlock t: said.Add(t.Text); break;
                case Run r: said.Add(r.Text); break;
                case TextBox: return;                                 // the folders the modder typed are not the page's words
            }
            if (node is FrameworkElement fe) { Add(fe.ToolTip); Add(AutomationProperties.GetName(fe)); }
            if (node is FrameworkContentElement fce) { Add(fce.ToolTip); }
            if (node is ContentControl { Content: string c }) said.Add(c);
            if (node is HeaderedContentControl { Header: string h }) said.Add(h);
            foreach (var child in LogicalTreeHelper.GetChildren(node))
                if (child is DependencyObject d) Walk(d); else if (child is string s) said.Add(s);
        }
        Walk(root);
        return said;
    }

    internal static string Instance(string name)
    {
        var inst = Path.Combine(Path.GetTempPath(), "hc-wb-" + name + "-" + Guid.NewGuid().ToString("N"));
        foreach (var d in new[] { "profiles/P", "mods/TopMod", "mods/OnMod", "mods/OffMod", "overwrite", "Data" }) Directory.CreateDirectory(Path.Combine(inst, d));
        File.WriteAllText(Path.Combine(inst, "ModOrganizer.ini"), "[General]" + Environment.NewLine + "selected_profile=@ByteArray(P)" + Environment.NewLine);
        File.WriteAllLines(Path.Combine(inst, "profiles", "P", "modlist.txt"), new[] { "+TopMod", "+Stuff_separator", "+OnMod", "-OffMod", "*DLC: Dawnguard" });
        return inst;
    }

    [Fact]
    public void TheChannelIsHeadedConflictDetectionWorkflowAndThePageNeverSaysProbe()
    {
        var inst = Instance("words");
        Exception? failed = null; List<string>? words = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            try
            {
                var l = Shell.Launcher;
                l.SettingsPath = Path.Combine(inst, "settings.json");
                l.OpenProfileAsync("free", inst, "P", inst).GetAwaiter().GetResult();
                l.SelectMods(new[] { "OnMod" }, "set");
                l.SetOutput(inst + "-out");
                var ui = (FrameworkElement)LauncherView.Build();
                LauncherView.Fill();
                words = Words(ui);
            }
            catch (Exception ex) { failed = ex; }
        });
        Assert.True(failed is null, "the Start tab did not build: " + failed);
        Assert.Contains("Conflict Detection Workflow", words!);
        // each check's tube is named by its title and says what it looks for in its tooltip
        Assert.Contains("Overlapping objects", words!);
        Assert.Contains(ProbeNames.Says("geometry.object-overlap"), words!);
        string? tip = null, bypassTip = null;
        ShellCollection.Ui.Value.Invoke(() => { tip = PipelineView.TipOf("geometry.route-cut"); bypassTip = PipelineView.TipOf("geometry.bos-overlay"); });
        Assert.Equal(ProbeNames.Says("geometry.route-cut"), tip);
        Assert.Equal(ProbeNames.Says("geometry.bos-overlay"), bypassTip);
        var probe = words!.Where(w => w.Contains("probe", StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
        Assert.True(probe.Count == 0, "the page says probe: " + string.Join(" | ", probe));
    }

    [Fact]
    public void TheSentencesTheLauncherPutsOnThePageSayCheckNotProbe()
    {
        const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        var l = new Launcher();
        typeof(Launcher).GetProperty(nameof(Launcher.RunTask), Any)!.SetValue(l, new TaskCompletionSource().Task);
        var said = new List<string> { l.AbortRun(), new Launcher().SelectProbes(new[] { "geometry.object-overlap" }) };
        said.AddRange(new string?[] { "census", "prepare", "scope", "plan", "evaluate", "records", "scenes", "bundle", null }.Select(PipelineAt.Words));
        foreach (var refusal in new Func<string>[] { () => new Launcher().SelectProbes(new[] { "environment.generated-output-regeneration" }), () => new Launcher().AbortProbe("geometry.object-overlap") })
            said.Add(Assert.Throws<InvalidOperationException>(refusal).Message);
        foreach (var s in said) Assert.DoesNotContain("probe", s, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Stopped the scan and every check it started.", said[0]);
    }
}

using System.Text.RegularExpressions;
using HarnessShared;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The switches' test hook (<see cref="EditingSettings.UseForTest"/>) cannot be reached from the app: no app source
/// calls it, and a call from the app's own assembly is refused, so the app reads its switches from the file only.</summary>
public sealed class EditingSettingsHookTests
{
    [Fact]
    public void No_app_source_calls_the_switches_test_hook()
    {
        var app = Path.Combine(CheckoutLayout.FindRoot()!, "_geometry-harness", "workbench");
        var call = new Regex(@"\bUseForTest\s*\(");
        var found = Directory.GetFiles(app, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
            .SelectMany(f => File.ReadLines(f).Select((l, i) => (f, l, i))
                .Where(x => call.IsMatch(x.l) && !(Path.GetFileName(x.f) == "EditingSettings.cs" && x.l.Contains("internal static IDisposable UseForTest(")))
                .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}"))
            .ToList();
        Assert.True(found.Count == 0, $"the app calls the switches' test hook at {string.Join(", ", found)}");
    }

    [Fact]
    public void A_call_of_the_hook_from_the_test_assembly_works_and_ends_when_disposed()
    {
        var before = EditingSettings.Current;
        using (EditingSettings.UseForTest(new EditingSettings(AllowEditing: true, AutoBackups: false)))
            Assert.Equal(new EditingSettings(true, false), EditingSettings.Current);
        Assert.Equal(before, EditingSettings.Current);
    }
}

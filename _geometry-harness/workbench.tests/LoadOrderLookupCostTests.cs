using System.Diagnostics;
using System.Globalization;
using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Workbench;
using Xunit;
using Xunit.Abstractions;

namespace WorkbenchTests;

/// <summary>M3c test 4, a RECORD, not a pass or fail on time: what a lookup that hits a kept index costs the calling thread
/// (<see cref="LoadOrderIndexes.For"/>, timed around the call), for a profile order and a candidate order of 301 and of 630
/// plugins, each plugin an empty one Mutagen writes into its own mod folder. "First hit" is the first lookup after the index
/// was built (the files were just written and read, so the system's file metadata is warm; only this path's code is cold);
/// "warm" is the median of 21 more. The only assertions are that each timed lookup was a hit. The figures are printed.</summary>
// "Shell": the kept indexes are one list for the whole process, so a test that asserts a hit cannot run beside others that fill it.
[Collection("Shell"), Trait("tier", "unit")]
public sealed class LoadOrderLookupCostTests : IDisposable
{
    static readonly SkyrimRelease Rel = SkyrimRelease.SkyrimSE;
    const string Profile = "P";
    readonly string _root = Path.Combine(Path.GetTempPath(), "m3c-cost-" + Guid.NewGuid().ToString("N"));
    readonly ITestOutputHelper _out;

    public LoadOrderLookupCostTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public async Task M3c_4_record_what_a_hit_costs_the_calling_thread()
    {
        foreach (int n in new[] { 301, 630 })
        {
            var (instance, game, plugins) = Fixture(n);
            var candidate = Path.Combine(_root, $"n{n}", "candidate.json");
            new CandidateFile(ConfigurationIdentity.CurrentSchema, "test", Profile, plugins, null, Array.Empty<string>(), null).Write(candidate);
            foreach (var (label, orderFile) in new[] { ("profile", (string?)null), ("candidate", candidate) })
            {
                var spec = new LoadOrderSpec(instance, Profile, game, orderFile, "cost " + label);
                var built = LoadOrderIndexes.For(spec);
                await built;
                var sw = Stopwatch.StartNew();
                var hit = LoadOrderIndexes.For(spec);
                double first = sw.Elapsed.TotalMilliseconds;
                Assert.Same(built, hit);
                var warm = new List<double>();
                for (int i = 0; i < 21; i++)
                {
                    sw.Restart();
                    hit = LoadOrderIndexes.For(spec);
                    warm.Add(sw.Elapsed.TotalMilliseconds);
                    Assert.Same(built, hit);
                }
                warm.Sort();
                _out.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "M3C-COST {0} plugins, {1} order: first hit {2:F2} ms; warm median of 21 {3:F2} ms (min {4:F2}, max {5:F2})",
                    n, label, first, warm[10], warm[0], warm[20]));
            }
        }
    }

    /// <summary>A hand-built MO2 instance of <paramref name="n"/> plugins, each an empty plugin in its own mod folder.</summary>
    (string Instance, string Game, string[] Plugins) Fixture(int n)
    {
        var at = Path.Combine(_root, $"n{n}");
        var instance = Directory.CreateDirectory(Path.Combine(at, "instance")).FullName;
        var game = Directory.CreateDirectory(Path.Combine(at, "game")).FullName;
        Directory.CreateDirectory(Path.Combine(game, "Data"));
        Directory.CreateDirectory(Path.Combine(instance, "overwrite"));
        var prof = Directory.CreateDirectory(Path.Combine(instance, "profiles", Profile)).FullName;
        var names = Enumerable.Range(1, n).Select(i => FormattableString.Invariant($"P{i:D4}.esp")).ToArray();
        var mods = new List<string>();
        foreach (var name in names)
        {
            var mod = Path.GetFileNameWithoutExtension(name);
            var dir = Directory.CreateDirectory(Path.Combine(instance, "mods", mod)).FullName;
            new SkyrimMod(new ModKey(mod, ModType.Plugin), Rel).BeginWrite.ToPath(Path.Combine(dir, name)).WithNoLoadOrder().Write();
            mods.Add("+" + mod);
        }
        mods.Reverse();   // MO2 lists the highest priority first
        File.WriteAllLines(Path.Combine(prof, "modlist.txt"), mods);
        File.WriteAllLines(Path.Combine(prof, "plugins.txt"), names.Select(x => "*" + x));
        File.WriteAllLines(Path.Combine(prof, "loadorder.txt"), names);
        return (instance, game, names);
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}

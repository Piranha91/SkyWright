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

/// <summary>M3d, a RECORD, not a pass or fail on time (RM3c-2): what the FIRST lookup of a candidate order costs the calling
/// thread (<see cref="LoadOrderIndexes.For"/>, timed around the call) on plugin files of real size: 300 copies of one
/// Mutagen-written plugin of about 4 MB (130 books of 30,000 characters each), each in its own mod folder. Runs only when
/// SKYWRIGHT_LOOKUP_COST_FIXTURE names a folder to build the fixture in (it is about 1.2 GB, so it is never built in the
/// temp folder); otherwise it prints that it did not run. The files were just written, so the system's file cache is warm;
/// a cold read from disk costs more. The only assertion is that the index it hands back holds the 300 plugins.</summary>
// "Shell": the kept indexes are one list for the whole process, so a test that asserts a hit cannot run beside others that fill it.
[Collection("Shell"), Trait("tier", "record")]
public sealed class LoadOrderFirstLookupCostTests
{
    static readonly SkyrimRelease Rel = SkyrimRelease.SkyrimSE;
    const string Profile = "P";
    const int Plugins = 300, Books = 130, TextChars = 30_000;
    readonly ITestOutputHelper _out;

    public LoadOrderFirstLookupCostTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public async Task M3d_record_what_a_first_candidate_lookup_costs_the_calling_thread_on_real_sized_plugins()
    {
        var root = Environment.GetEnvironmentVariable("SKYWRIGHT_LOOKUP_COST_FIXTURE");
        if (string.IsNullOrWhiteSpace(root)) { _out.WriteLine("M3D-COST not run: SKYWRIGHT_LOOKUP_COST_FIXTURE is not set"); return; }
        var at = Path.Combine(root, "run-" + Guid.NewGuid().ToString("N"));
        try
        {
            var (instance, game, names, bytes) = Fixture(at);
            var candidate = Path.Combine(at, "candidate.json");
            new CandidateFile(ConfigurationIdentity.CurrentSchema, "test", Profile, names, null, Array.Empty<string>(), null).Write(candidate);
            var spec = new LoadOrderSpec(instance, Profile, game, candidate, "cost candidate");
            var sw = Stopwatch.StartNew();
            var first = LoadOrderIndexes.For(spec);
            double ms = sw.Elapsed.TotalMilliseconds;
            _out.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "M3D-COST {0} plugins of {1:F2} MB ({2:F2} GB in all), candidate order: first lookup on the calling thread {3:F1} ms",
                names.Length, bytes / 1048576.0, names.Length * bytes / 1073741824.0, ms));
            Assert.Equal(Plugins, (await first).Plugins.Count);
        }
        finally { try { Directory.Delete(at, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    /// <summary>A hand-built MO2 instance of <see cref="Plugins"/> copies of one plugin of about 4 MB, each in its own mod
    /// folder, all in the profile's lists.</summary>
    static (string Instance, string Game, string[] Names, long Bytes) Fixture(string at)
    {
        var instance = Directory.CreateDirectory(Path.Combine(at, "instance")).FullName;
        var game = Directory.CreateDirectory(Path.Combine(at, "game")).FullName;
        Directory.CreateDirectory(Path.Combine(game, "Data"));
        Directory.CreateDirectory(Path.Combine(instance, "overwrite"));
        var prof = Directory.CreateDirectory(Path.Combine(instance, "profiles", Profile)).FullName;

        var one = Path.Combine(at, "one.esp");
        var mod = new SkyrimMod(new ModKey("one", ModType.Plugin), Rel);
        var text = new string('x', TextChars);
        for (int i = 0; i < Books; i++)
            mod.Books.Add(new Book(new FormKey(mod.ModKey, (uint)(0x800 + i)), Rel) { EditorID = FormattableString.Invariant($"CostBook{i}"), BookText = text });
        mod.BeginWrite.ToPath(one).WithNoLoadOrder().Write();

        var names = Enumerable.Range(1, Plugins).Select(i => FormattableString.Invariant($"P{i:D4}.esp")).ToArray();
        var mods = new List<string>();
        foreach (var name in names)
        {
            var folder = Path.GetFileNameWithoutExtension(name);
            var dir = Directory.CreateDirectory(Path.Combine(instance, "mods", folder)).FullName;
            File.Copy(one, Path.Combine(dir, name));
            mods.Add("+" + folder);
        }
        mods.Reverse();   // MO2 lists the highest priority first
        File.WriteAllLines(Path.Combine(prof, "modlist.txt"), mods);
        File.WriteAllLines(Path.Combine(prof, "plugins.txt"), names.Select(x => "*" + x));
        File.WriteAllLines(Path.Combine(prof, "loadorder.txt"), names);
        return (instance, game, names, new FileInfo(one).Length);
    }
}

using System.Text.RegularExpressions;
using Xunit;

namespace WorkbenchTests;

/// <summary>B28 (C12): the COLL table has one builder, SkyWright.Engine's CollisionLayerTable. A program that reads COLL records
/// hands each record (or each plugin) whole to its Note; anything else that reads a COLL record's index or flags, walks a
/// plugin's COLL group itself, or tests a layer's flags is a new copy of the rule. Making COLL records (a fixture's
/// <c>new CollisionLayer(…) { Flags = … }</c>) is not reading them.</summary>
[Trait("tier", "unit")]
public sealed class CollisionLayerOwnerTests
{
    static readonly string[] Owners = { Path.Combine("src", "SkyWright.Engine", "CollisionLayerTable.cs"), Path.Combine("src", "SkyWright.Engine", "NavcutLayers.cs") };

    // the one allowed use of a COLL getter outside the owner: handing it whole to a table's Note
    static readonly Regex HandsWhole = new(@"\bis\s+ICollisionLayerGetter\s+(\w+)\s*\)\s*\{?\s*[\w.]+\.Note\(\1\);", RegexOptions.CultureInvariant);
    // and a bare type test that binds nothing (PopulationScope refuses a population plugin carrying any COLL record): it reads
    // no layer, so it holds no copy of the rule
    static readonly Regex TypeTestOnly = new(@"\bis\s+ICollisionLayerGetter\s*\)", RegexOptions.CultureInvariant);
    static readonly (string Why, Regex Pattern)[] Copies =
    {
        ("walks a plugin's COLL group itself", new(@"\bin\s+[\w.()]+\.CollisionLayers\s*\)", RegexOptions.CultureInvariant)),
        ("queries a plugin's COLL group itself", new(@"\.CollisionLayers\s*\.\s*(Select|Where|ToDictionary|ToList|ToArray|First|FirstOrDefault|Single|Any|All|Records|Count\s*\()", RegexOptions.CultureInvariant)),
        ("tests a layer's flags", new(@"HasFlag\(\s*(Mutagen\.Bethesda\.Skyrim\.)?CollisionLayer\.Flag\.|&\s*(Mutagen\.Bethesda\.Skyrim\.)?CollisionLayer\.Flag\.", RegexOptions.CultureInvariant)),
        ("parses a layer's flags from text", new(@"Enum\.TryParse<\s*(Mutagen\.Bethesda\.Skyrim\.)?CollisionLayer\.Flag", RegexOptions.CultureInvariant)),
    };

    /// <summary>The copies of the COLL rule under <paramref name="root"/>, as "file:line why".</summary>
    internal static List<string> CopiesUnder(string root)
    {
        var found = new List<string>();
        foreach (var f in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, f);
            if (rel.Split(Path.DirectorySeparatorChar).Any(d => d is "bin" or "obj" or ".claude" or ".git")) continue;
            if (Owners.Contains(rel, StringComparer.OrdinalIgnoreCase) || Path.GetFileName(f) == "CollisionLayerOwnerTests.cs") continue;
            var lines = File.ReadAllLines(f);
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line.TrimStart().StartsWith("//", StringComparison.Ordinal) || line.TrimStart().StartsWith("///", StringComparison.Ordinal)) continue;
                if (line.Contains("ICollisionLayerGetter", StringComparison.Ordinal) && !HandsWhole.IsMatch(line) && !TypeTestOnly.IsMatch(line))
                    found.Add($"{rel}:{i + 1} reads a COLL record itself");
                foreach (var (why, p) in Copies)
                    if (p.IsMatch(line)) found.Add($"{rel}:{i + 1} {why}");
            }
        }
        return found;
    }

    [Fact]
    public void Only_the_engines_table_reads_COLL_records()
    {
        var copies = CopiesUnder(ReviewSpeedPart2Tests.RepoRoot());
        Assert.True(copies.Count == 0, "a copy of the COLL rule outside SkyWright.Engine.CollisionLayerTable: " + string.Join("; ", copies));
    }

    /// <summary>Control: the scan finds each shape of copy it names, written the way the old builders were.</summary>
    [Fact]
    public void The_scan_finds_each_kind_of_copy()
    {
        var dir = Path.Combine(Path.GetTempPath(), "coll-owner-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "Copy.cs"), string.Join("\n",
                "if (rec is ICollisionLayerGetter coll) { byIndex[coll.Index] = (coll.EditorID, coll.Flags); continue; }",
                "foreach (var c in mod.CollisionLayers) into[c.Index] = true;",
                "var n = mod.CollisionLayers.Where(c => c.Index == 49);",
                "bool cut = l.Flags.HasFlag(CollisionLayer.Flag.NavmeshObstacle);",
                "Enum.TryParse<CollisionLayer.Flag>(t, true, out var f);",
                "if (rec is ICollisionLayerGetter coll) { table.Note(coll); continue; }",
                "if (rec is ICollisionLayerGetter) throw new PopulationRefused(\"carries a collision-layer record\");",
                "m.CollisionLayers.Add(new CollisionLayer(K, Rel) { Index = 49, Flags = CollisionLayer.Flag.NavmeshObstacle });"));
            var copies = CopiesUnder(dir);
            Assert.Equal(new[]
            {
                "Copy.cs:1 reads a COLL record itself", "Copy.cs:2 walks a plugin's COLL group itself", "Copy.cs:3 queries a plugin's COLL group itself",
                "Copy.cs:4 tests a layer's flags", "Copy.cs:5 parses a layer's flags from text",
            }, copies);
        }
        finally { Directory.Delete(dir, true); }
    }
}

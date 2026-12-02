using System.Text.Json;
using System.Text.RegularExpressions;

namespace SkyWright.Guards;

// Taken in decoupling stage 5 from houseCARL's generator (src/housecarl-generator/RunCoverageProbe.cs at the pin
// 0ddd0592), which SkyWright ran over its own manifest with --root until then. It is SkyWright's own rule from here on:
// the arms are as they were; what only houseCARL's checkout had (its own manifest found from the running binary, the
// MCP server's filter, the configured local index) is gone, and a manifest that names an MCP server is refused.

/// <summary>
/// COVERAGE GUARD for the run contract (Q31 / roadmap 4.16). It rediscovers the owned automated
/// entry points MECHANICALLY and fails when the manifest and the tree disagree.
///
/// The point is the one the handoff makes: a newly added tool must not be able to bypass
/// instrumentation quietly. Anyone can forget to add a line to a manifest; nobody can forget to
/// add a project or a script, so the tree is the authority and the manifest is what must keep up.
///
/// Arms:
///   1  DISCOVERY   every executable project and tracked script in the repo appears in the manifest,
///                  and every manifest row still names something that exists.
///   2  CALLS       every row that claims an adapter has the adapter's call in its CODE (comments
///                  and strings removed first). A probe that loses its lifecycle line fails here
///                  rather than going quietly untimed, even if a comment still names the adapter.
///   3  EXEMPTIONS  a row with no instrumentation carries a REASON. "unknown" alone is a failure.
///   4  FILTER      the MCP row's covering filter is actually registered on the server, so the
///                  "every tool by construction" claim is checked and not merely asserted.
///   5  TRAVERSAL   the sweep itself: excluded trees are pruned BEFORE the walk descends into
///                  them, and an unreadable INCLUDED path is named and fails rather than being
///                  skipped into a shorter tree that passes arm 1 for the wrong reason.
///   6  METADATA    the capability registry is current.
///   7  CALL CHECK  arm 2's own rule over fixture sources: the adapter named only in a comment,
///                  a docstring or a string is not a call, in Python, C# and PowerShell.
///
/// Self-contained: reads the repo's own files. No game data, no store, no network.
/// </summary>
internal static class RunCoverageRule
{
    /// <summary>The guard over <paramref name="repo"/>'s manifest <paramref name="manifestRel"/>; <paramref name="list"/>
    /// also prints every entry point the sweep discovered.</summary>
    public static int RunGuard(string repo, string manifestRel, bool list = false)
    {
        Console.WriteLine("================================================================");
        Console.WriteLine(" run-coverage guard — no owned entry point escapes instrumentation");
        Console.WriteLine("================================================================");
        Console.WriteLine();
        int fail = 0;
        void Check(bool c, string label) { Console.WriteLine((c ? "  PASS  " : "  FAIL  ") + label); if (!c) fail++; }

        repo = Path.GetFullPath(repo);
        manifestRel = manifestRel.Replace('\\', '/');
        var manifestPath = Path.Combine(repo, manifestRel);
        if (!File.Exists(manifestPath))
        {
            Console.WriteLine($"  FAIL  no coverage manifest at {manifestPath}");
            return 1;
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var rows = doc.RootElement.GetProperty("entryPoints").EnumerateArray().ToList();
        var declared = rows.ToDictionary(
            r => r.GetProperty("path").GetString()!.Replace('\\', '/'),
            r => r, StringComparer.OrdinalIgnoreCase);
        // A manifest may name more folders the sweep prunes (a submodule, nested worktrees).
        var extraSkip = doc.RootElement.TryGetProperty("skipDirectories", out var sd)
            ? sd.EnumerateArray().Select(s => s.GetString()!).ToArray() : [];

        // ---- 1  DISCOVERY -------------------------------------------------------------
        Console.WriteLine("-- 1  discovery: the tree is the authority, the manifest keeps up");
        if (extraSkip.Length > 0) Console.WriteLine($"     the manifest also prunes: {string.Join(", ", extraSkip)}");
        var sweep = DiscoverEntryPoints(repo, extraSkip: extraSkip);
        var found = sweep.Found;
        Console.WriteLine($"     discovered {found.Count} owned entry point(s) in the tracked tree");
        // --list prints the walk's OWN result, so an external oracle can be compared against what
        // the sweep actually found rather than against the manifest it is checked against.
        if (list) foreach (var f in found) Console.WriteLine($"     DISCOVERED: {f.RelPath} ({f.Kind})");

        // An included path the sweep could not read makes the tree it reports a tree it never saw.
        // Reported and FAILED rather than skipped: a silently short sweep passes arms 1-2 by having
        // discovered less, which is the false-pass this guard exists to prevent (Q3).
        foreach (var u in sweep.Unreadable)
            Console.WriteLine($"     UNREADABLE: {u.RelPath} — {u.Reason}");
        Check(sweep.Unreadable.Count == 0,
              $"the sweep read every included path ({sweep.Unreadable.Count} unreadable)");

        var missing = Undeclared(found, declared.ContainsKey);
        foreach (var m in missing)
            Console.WriteLine($"     UNDECLARED: {m.RelPath} ({m.Kind}) — add a row to {manifestRel}");
        Check(missing.Count == 0, $"every discovered entry point is declared ({found.Count - missing.Count}/{found.Count})");

        var stale = declared.Keys.Where(p => !File.Exists(Path.Combine(repo, p.Replace('/', Path.DirectorySeparatorChar))))
                                 .ToList();
        foreach (var s in stale) Console.WriteLine($"     STALE ROW: {s} no longer exists");
        Check(stale.Count == 0, "every manifest row still names a file that exists");

        // ---- 2  CALLS -----------------------------------------------------------------
        Console.WriteLine();
        Console.WriteLine("-- 2  a row that claims an adapter has the adapter's call in its source");
        var callProblems = new List<string>();
        foreach (var row in rows)
        {
            var id = row.GetProperty("id").GetString()!;
            var rel = row.GetProperty("path").GetString()!.Replace('/', Path.DirectorySeparatorChar);
            var adapter = row.TryGetProperty("adapter", out var a) ? a.GetString() : "none";
            if (adapter is null or "none") continue;

            var full = Path.Combine(repo, rel);
            if (!File.Exists(full)) continue;               // arm 1 already reported it

            string source;
            switch (adapter)
            {
                case "csharp":
                    // the project's Program.cs beside its .csproj
                    var program = Path.Combine(Path.GetDirectoryName(full)!, "Program.cs");
                    if (!File.Exists(program)) { callProblems.Add($"{id}: no Program.cs beside {rel}"); continue; }
                    source = File.ReadAllText(program);
                    break;
                case "mcp-filter":
                    var where = row.TryGetProperty("instrumentedIn", out var w) ? w.GetString()! : null!;
                    if (where is null) { callProblems.Add($"{id}: adapter 'mcp-filter' with no instrumentedIn"); continue; }
                    source = File.ReadAllText(Path.Combine(repo, where.Replace('/', Path.DirectorySeparatorChar)));
                    break;
                case "python":
                case "powershell":
                    source = File.ReadAllText(full);
                    break;
                default:
                    callProblems.Add($"{id}: unknown adapter '{adapter}'");
                    continue;
            }
            if (AdapterCallProblem(adapter, source) is { } problem)
                callProblems.Add($"{id}: {problem}");
        }
        foreach (var p in callProblems) Console.WriteLine("     " + p);
        Check(callProblems.Count == 0, $"every declared adapter is actually called ({rows.Count - callProblems.Count}/{rows.Count} rows)");

        // ---- 3  EXEMPTIONS ------------------------------------------------------------
        Console.WriteLine();
        Console.WriteLine("-- 3  an uninstrumented entry point carries a reason");
        var unexplained = rows.Where(r =>
            (r.TryGetProperty("stageSource", out var ss) ? ss.GetString() : "unknown") == "unknown"
            && !r.TryGetProperty("exempt", out _)).ToList();
        foreach (var r in unexplained)
            Console.WriteLine($"     {r.GetProperty("id").GetString()}: stageSource 'unknown' with no exemption reason");
        Check(unexplained.Count == 0, "no row is uninstrumented without saying why");

        var exemptWithReason = rows.Count(r => r.TryGetProperty("exempt", out var e)
                                            && (e.GetString()?.Length ?? 0) > 40);
        Console.WriteLine($"     {exemptWithReason} exemption(s), each with a stated reason");

        // ---- 4  FILTER ----------------------------------------------------------------
        Console.WriteLine();
        Console.WriteLine("-- 4  the MCP claim is checked, not asserted");
        // The server is the manifest's `mcpServer`. A manifest without one may not claim the filter adapter either, so a
        // dropped key cannot turn this arm off while a row still leans on it.
        var mcpServer = doc.RootElement.TryGetProperty("mcpServer", out var ms) ? ms.GetString() : null;
        var filterRows = rows.Where(r => r.TryGetProperty("adapter", out var ad) && ad.GetString() == "mcp-filter").ToList();
        if (mcpServer is null)
        {
            Check(filterRows.Count == 0, $"no row claims the MCP filter without a declared mcpServer ({filterRows.Count} claim it)");
            Console.WriteLine("     this manifest declares no MCP server; there is no filter to check");
        }
        else
            Check(false, $"the manifest names an MCP server ({mcpServer}), but SkyWright has none whose filter this guard could check; remove mcpServer from {manifestRel}");

        // ---- 5  TRAVERSAL -------------------------------------------------------------
        // The sweep above can only be trusted if its own rules are checked, and the rule that
        // matters most cannot be observed from a clean tree: a tree with nothing unreadable in it
        // looks identical whether the exclusion prunes before descent or after. So the same
        // DiscoverEntryPoints runs over a fixture tree that DENIES named paths. The denials are
        // SIMULATED (a fixture reader throws UnauthorizedAccessException) — no ACL is touched.
        Console.WriteLine();
        Console.WriteLine("-- 5  the sweep prunes before it descends, and says what it could not read");
        foreach (var (ok, label) in TraversalSelfTest()) Check(ok, label);

        Console.WriteLine();
        Console.WriteLine("-- 6  capability metadata");
        var metadataProblems = ToolIndexRule.CheckMetadata(repo, manifestRel);
        foreach (var problem in metadataProblems) Console.WriteLine("     " + problem);
        Check(metadataProblems.Count == 0, "capability registry is current");

        // ---- 7  CALL CHECK ------------------------------------------------------------
        // Arm 2 over fixture sources: a word in a comment or a docstring is not a call.
        Console.WriteLine();
        Console.WriteLine("-- 7  arm 2 reads code, not comments or strings");
        foreach (var (ok, label) in CallCheckSelfTest()) Check(ok, label);

        Console.WriteLine();
        Console.WriteLine(fail == 0 ? "================ RUN-COVERAGE GUARD PASS ================"
                                    : $"================ {fail} CHECK(S) FAILED ================");
        return fail == 0 ? 0 : 1;
    }

    record EntryPoint(string RelPath, string Kind);

    /// <summary>A path inside the INCLUDED tree that the sweep could not read, and why. Never a
    /// silent skip: discovery that quietly drops what it could not open reports a tree it never
    /// saw, and every arm downstream of it then passes for the wrong reason.</summary>
    record UnreadablePath(string RelPath, string Reason);

    record Sweep(List<EntryPoint> Found, List<UnreadablePath> Unreadable);

    /// <summary>The directory listing the sweep walks through. The real one is the filesystem; the
    /// self-test (arm 5) substitutes a fixture tree that denies named paths, so pruning and the
    /// unreadable report are exercised deterministically without touching any real ACL.</summary>
    internal class TreeReader
    {
        public virtual IEnumerable<string> Directories(string dir) => Directory.EnumerateDirectories(dir);
        public virtual IEnumerable<string> Files(string dir) => Directory.EnumerateFiles(dir);
        public virtual string ReadText(string path) => File.ReadAllText(path);
        public static readonly TreeReader Real = new();
    }

    /// <summary>The directory names that are not part of the owned tree. Matched per PATH COMPONENT,
    /// case-insensitively — the same rule as before, now applied to a directory BEFORE the walk
    /// descends into it rather than to the paths a recursive enumeration already returned.</summary>
    static readonly string[] Skip =
    {
        "bin", "obj", "dist", "release", "generated", ".git", "node_modules",
        "__pycache__", "_runs", "runs", "renders", "_claude"
    };

    /// <summary>Which discovered entry points the manifest does not declare. Extracted so arm 1 and
    /// the self-test ask the same question of the same code.</summary>
    static List<EntryPoint> Undeclared(IEnumerable<EntryPoint> found, Func<string, bool> declared)
        => found.Where(f => !declared(f.RelPath)).ToList();

    /// <summary>The mechanical sweep: every executable project and every tracked script. Deliberately
    /// the same rule the Q31 inventory used, so the guard and the manifest cannot drift apart through
    /// two different definitions of "entry point".
    ///
    /// EXPLICIT WALK, pruning before descent. The previous shape asked for
    /// <c>EnumerateFiles(repo, pattern, AllDirectories)</c> and applied the exclusion to the paths
    /// that came back — so the recursion entered excluded trees first and an unreadable directory
    /// inside one (an evidence folder under <c>_claude/runs/</c>) threw UnauthorizedAccessException
    /// out of the guard before its own exclusion could ever apply. Ordering was the defect: the
    /// exclusion is now the reason the walk does not go there at all.</summary>
    static Sweep DiscoverEntryPoints(string repo, TreeReader? reader = null, string[]? extraSkip = null)
    {
        reader ??= TreeReader.Real;
        var found = new List<EntryPoint>();
        var unreadable = new List<UnreadablePath>();

        string Rel(string full) => Path.GetRelativePath(repo, full).Replace('\\', '/');
        bool Excluded(string rel) => rel.Split('/').Any(part => Skip.Contains(part, StringComparer.OrdinalIgnoreCase)
                                                              || (extraSkip?.Contains(part, StringComparer.OrdinalIgnoreCase) ?? false));

        var queue = new Queue<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { repo };
        queue.Enqueue(repo);
        while (queue.Count > 0)
        {
            var dir = queue.Dequeue();
            string[] subdirs, files;
            try
            {
                subdirs = reader.Directories(dir).ToArray();
                files = reader.Files(dir).ToArray();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                unreadable.Add(new UnreadablePath(dir == repo ? "." : Rel(dir), $"{ex.GetType().Name}: {ex.Message}"));
                continue;
            }

            foreach (var sub in subdirs)
            {
                if (Excluded(Rel(sub))) continue;       // pruned BEFORE the walk descends into it
                if (seen.Add(sub)) queue.Enqueue(sub);
            }

            foreach (var file in files)
            {
                var rel = Rel(file);
                if (Excluded(rel)) continue;
                if (rel.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                {
                    string text;
                    try { text = reader.ReadText(file); }
                    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                    { unreadable.Add(new UnreadablePath(rel, $"{ex.GetType().Name}: {ex.Message}")); continue; }
                    if (text.Contains("<OutputType>Exe</OutputType>") || text.Contains("Sdk=\"Microsoft.NET.Sdk.Web\""))
                        found.Add(new EntryPoint(rel, "csharp-exe"));
                }
                else if (rel.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase))
                {
                    // A hook is host-invoked plumbing, not an automated job with a workload to time.
                    if (rel.Contains("/hooks/", StringComparison.OrdinalIgnoreCase)) continue;
                    found.Add(new EntryPoint(rel, "script"));
                }
                else if (rel.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
                {
                    // The shared adapter is the instrumentation, not an instrumented entry point.
                    if (rel.EndsWith("scripts/runlog.py", StringComparison.OrdinalIgnoreCase)) continue;
                    // Nor is a test of it. A test is not an automated job with a workload to predict, and
                    // requiring every test file to declare a timing adapter would be busywork that teaches
                    // people to add rows without reading them.
                    var name = Path.GetFileNameWithoutExtension(rel);
                    if (rel.Contains("/tests/", StringComparison.OrdinalIgnoreCase)
                        || name.StartsWith("test_", StringComparison.OrdinalIgnoreCase)
                        || name.EndsWith("_test", StringComparison.OrdinalIgnoreCase)) continue;
                    found.Add(new EntryPoint(rel, "script"));
                }
            }
        }

        return new Sweep(found.OrderBy(f => f.RelPath, StringComparer.OrdinalIgnoreCase).ToList(),
                         unreadable.OrderBy(u => u.RelPath, StringComparer.OrdinalIgnoreCase).ToList());
    }

    /// <summary>An in-memory tree the sweep can walk. Paths are strings only — nothing is created
    /// on disk and no permission is changed — and a denied path throws the same exception type the
    /// filesystem raises, labelled SIMULATED so no reader mistakes it for a real ACL failure.</summary>
    sealed class FixtureTree : TreeReader
    {
        readonly Dictionary<string, SortedSet<string>> dirs = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, SortedSet<string>> files = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> bodies = new(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> denied = new(StringComparer.OrdinalIgnoreCase);
        public readonly string Root;

        public FixtureTree(string root) { Root = root; dirs[root] = new(StringComparer.OrdinalIgnoreCase); files[root] = new(StringComparer.OrdinalIgnoreCase); }

        public FixtureTree Add(string relPath, string body = "")
        {
            var full = Path.Combine(Root, relPath.Replace('/', Path.DirectorySeparatorChar));
            var parent = Path.GetDirectoryName(full)!;
            EnsureDir(parent);
            files[parent].Add(full);
            bodies[full] = body;
            return this;
        }

        public FixtureTree Deny(string relPath)
        { denied.Add(Path.Combine(Root, relPath.Replace('/', Path.DirectorySeparatorChar))); return this; }

        /// <summary>Register a directory that holds no files of its own, so a denied leaf still has
        /// a parent the walk can reach.</summary>
        public FixtureTree AddDir(string relPath)
        { EnsureDir(Path.Combine(Root, relPath.Replace('/', Path.DirectorySeparatorChar))); return this; }

        void EnsureDir(string full)
        {
            if (dirs.ContainsKey(full)) return;
            dirs[full] = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            files[full] = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            var parent = Path.GetDirectoryName(full);
            if (parent is null || full.Equals(Root, StringComparison.OrdinalIgnoreCase)) return;
            EnsureDir(parent);
            dirs[parent].Add(full);
        }

        void Gate(string path)
        {
            if (denied.Contains(path))
                throw new UnauthorizedAccessException($"SIMULATED: access to the path '{path}' is denied.");
        }

        public override IEnumerable<string> Directories(string dir)
        { Gate(dir); return dirs.TryGetValue(dir, out var d) ? d.ToArray() : Array.Empty<string>(); }
        public override IEnumerable<string> Files(string dir)
        { Gate(dir); return files.TryGetValue(dir, out var f) ? f.ToArray() : Array.Empty<string>(); }
        public override string ReadText(string path)
        { Gate(path); return bodies.TryGetValue(path, out var b) ? b : throw new FileNotFoundException(path); }
    }

    const string ExeProj = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType></PropertyGroup></Project>";
    const string LibProj = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net9.0</TargetFramework></PropertyGroup></Project>";

    /// <summary>Arm 5's cases. Two fixtures: one where every denial sits in an EXCLUDED tree (the
    /// sweep must complete, because it never goes there) and one that also denies an INCLUDED
    /// directory and an INCLUDED project file (the sweep must name both and fail). The same fixture
    /// pins what the exclusions must NOT eat: a nested executable project, a script outside hooks,
    /// and a driver that is neither the adapter nor a test.</summary>
    static IEnumerable<(bool Ok, string Label)> TraversalSelfTest()
    {
        // Never created on disk; Path.GetRelativePath is string arithmetic.
        var root = Path.Combine(AppContext.BaseDirectory, "__run_coverage_fixture__");

        FixtureTree Common() => new FixtureTree(root)
            .Add("src/tool/tool.csproj", ExeProj)               // included, nested, executable
            .Add("src/deep/nested/inner.csproj", ExeProj)       // included, deeper still
            .Add("src/lib/lib.csproj", LibProj)                 // a library is not an entry point
            .Add("src/tool/bin/staged.csproj", ExeProj)         // excluded by the 'bin' component
            .Add("src/tool/OBJ/cached.csproj", ExeProj)         // …case-insensitively, as before
            .Add("tools/sweep.ps1")                             // included script
            // A hook is host-invoked plumbing. The exception matches the "/hooks/" path segment, so
            // it is written here the way it applies: a hooks directory nested under something.
            .Add("plugin/hooks/session.ps1")
            .Add("scripts/driver.py")                           // included script
            .Add("scripts/runlog.py")                           // the adapter is the instrumentation
            .Add("tests/test_thing.py")                         // a test is not a timed job…
            .Add("src/tool/test_helper.py")                     // …by directory or by name
            .Add("src/tool/helper_test.py")
            .Add("Runs/legacy.py")                              // 'runs' excluded, any case
            .Add("_claude/notes.py");                           // the evidence tree is not ours

        var expected = new[]
        {
            "scripts/driver.py", "src/deep/nested/inner.csproj", "src/tool/tool.csproj", "tools/sweep.ps1",
        };

        // (a) every denial inside an excluded tree — pruning means the sweep never asks.
        var pruned = Common()
            .AddDir("_claude/runs/2026-01-01-evidence/tmp/denied").Deny("_claude/runs/2026-01-01-evidence/tmp/denied")
            .AddDir("src/tool/obj").Deny("src/tool/obj")
            .AddDir("Runs/denied").Deny("Runs/denied");
        var a = DiscoverEntryPoints(pruned.Root, pruned);
        yield return (a.Unreadable.Count == 0,
            $"a denied directory inside an excluded tree is never entered ({a.Unreadable.Count} unreadable; simulated denials)");
        yield return (a.Found.Select(f => f.RelPath).SequenceEqual(expected),
            "…and the included entry points survive the pruning, in order: " + string.Join(", ", a.Found.Select(f => f.RelPath)));
        yield return (a.Found.Single(f => f.RelPath == "src/tool/tool.csproj").Kind == "csharp-exe",
            "…each classified as before (an executable project is 'csharp-exe')");

        // (b) an unreadable INCLUDED directory and an unreadable INCLUDED project: named, and fatal.
        var blocked = Common()
            .AddDir("_claude/runs/2026-01-01-evidence/tmp/denied").Deny("_claude/runs/2026-01-01-evidence/tmp/denied")
            .AddDir("src/blocked").Deny("src/blocked")
            .Add("src/sealed/sealed.csproj", ExeProj).Deny("src/sealed/sealed.csproj");
        var b = DiscoverEntryPoints(blocked.Root, blocked);
        var names = b.Unreadable.Select(u => u.RelPath).ToArray();
        yield return (names.SequenceEqual(new[] { "src/blocked", "src/sealed/sealed.csproj" }),
            "an unreadable included directory and project are BOTH named: " + string.Join(", ", names));
        yield return (b.Unreadable.All(u => u.Reason.Contains("UnauthorizedAccessException")),
            "…with the access failure stated, not swallowed");
        yield return (b.Found.Select(f => f.RelPath).SequenceEqual(expected),
            "…and the readable part of the tree is still reported (the sweep continues past a denial)");

        // (c) the undeclared comparison arm 1 makes, over a tree that is known not to be empty.
        yield return (Undeclared(a.Found, _ => false).Count == expected.Length,
            "an entry point the manifest does not declare is still detected");
        yield return (Undeclared(a.Found, p => p != "src/tool/tool.csproj").Single().RelPath == "src/tool/tool.csproj",
            "…and exactly the undeclared one is named");
    }

    /// <summary>Arm 2's question for one source: null when the declared adapter is actually called,
    /// otherwise what is missing. Searched in CODE only — comments and string literals are removed
    /// first — so a docstring or a comment that names the adapter is not a call.</summary>
    internal static string? AdapterCallProblem(string adapter, string source)
    {
        switch (adapter)
        {
            case "csharp":
            case "mcp-filter":
            {
                var needle = adapter == "csharp" ? "RunLog.BeginProcess(" : "McpRequestFilter<CallToolRequestParams, CallToolResult>";
                return CodeOf(source, CSharpLexer, out _).Contains(needle)
                    ? null : $"adapter '{adapter}' declared but '{needle}' is not in its code (comments and strings excluded)";
            }
            case "powershell":
                return CodeOf(source, PowerShellLexer, out _).Contains("Start-HcRun")
                    ? null : "adapter 'powershell' declared but 'Start-HcRun' is not in its code (comments and strings excluded)";
            case "python":
            {
                var code = CodeOf(source, PythonLexer, out var strings);
                // Either it imports the shared adapter, or it IS a wrapper that loads scripts/runlog.py by path.
                bool bound = Regex.IsMatch(code, @"\bfrom\s+runlog\s+import\b|\bimport\s+runlog\b")
                          || (code.Contains("spec_from_file_location") && strings.Any(s => s.EndsWith("runlog.py", StringComparison.Ordinal)));
                bool called = Regex.IsMatch(code, @"\b(Run|Runner)\s*\(");
                if (bound && called) return null;
                return "adapter 'python' declared but its code " + (bound
                    ? "never opens a Run or a Runner"
                    : "neither imports runlog nor loads scripts/runlog.py by path") + " (comments and strings excluded)";
            }
            default:
                throw new ArgumentException($"unknown adapter '{adapter}'");
        }
    }

    /// <summary>One lexer step at <paramref name="i"/>: the length of a comment or string starting there
    /// (0 when neither), whether it is a string, and the string's contents.</summary>
    delegate int Lexer(string s, int i, out bool isString, out string text);

    /// <summary>The source with every comment and string literal replaced by a space; the string
    /// literals' contents are returned beside it.</summary>
    static string CodeOf(string s, Lexer lex, out List<string> strings)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        strings = new List<string>();
        for (int i = 0; i < s.Length;)
        {
            int n = lex(s, i, out var isString, out var text);
            if (n == 0) { sb.Append(s[i]); i++; continue; }
            if (isString) strings.Add(text);
            sb.Append(' ');
            i += n;
        }
        return sb.ToString();
    }

    static int ToLineEnd(string s, int i) { int e = s.IndexOf('\n', i); return (e < 0 ? s.Length : e) - i; }

    /// <summary>A quoted run starting at <paramref name="i"/> with <paramref name="close"/> ending it;
    /// <paramref name="escape"/> skips the next character; <paramref name="doubled"/> means a doubled close is literal.</summary>
    static int Quoted(string s, int i, int open, string close, char? escape, bool doubled, out string text)
    {
        int j = i + open;
        while (j < s.Length)
        {
            if (escape is { } e && s[j] == e) { j += 2; continue; }
            if (string.CompareOrdinal(s, j, close, 0, close.Length) == 0)
            {
                if (doubled && string.CompareOrdinal(s, j + close.Length, close, 0, close.Length) == 0) { j += 2 * close.Length; continue; }
                text = s.Substring(i + open, j - i - open);
                return j + close.Length - i;
            }
            j++;
        }
        text = s.Substring(Math.Min(i + open, s.Length));
        return s.Length - i;
    }

    static int PythonLexer(string s, int i, out bool isString, out string text)
    {
        isString = false; text = "";
        if (s[i] == '#') return ToLineEnd(s, i);
        // a string prefix (r, b, f, u and pairs) is only a prefix when it is not the tail of a name
        int p = i;
        if (i == 0 || !(char.IsLetterOrDigit(s[i - 1]) || s[i - 1] == '_'))
            while (p < s.Length && p - i < 2 && "rRbBfFuU".IndexOf(s[p]) >= 0) p++;
        if (p >= s.Length || (s[p] != '"' && s[p] != '\'')) return 0;
        // A backslash never ends a Python string, raw or not: r"\"" is one string.
        var q = s[p];
        var triple = new string(q, 3);
        isString = true;
        int n = string.CompareOrdinal(s, p, triple, 0, 3) == 0
            ? Quoted(s, p, 3, triple, '\\', false, out text)
            : Quoted(s, p, 1, q.ToString(), '\\', false, out text);
        return p - i + n;
    }

    static int CSharpLexer(string s, int i, out bool isString, out string text)
    {
        isString = false; text = "";
        if (string.CompareOrdinal(s, i, "//", 0, 2) == 0) return ToLineEnd(s, i);
        if (string.CompareOrdinal(s, i, "/*", 0, 2) == 0)
        {
            int e = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
            return (e < 0 ? s.Length : e + 2) - i;
        }
        int p = i;
        bool verbatim = false;
        while (p < s.Length && p - i < 3 && (s[p] == '$' || s[p] == '@')) { verbatim |= s[p] == '@'; p++; }
        if (p < s.Length && s[p] == '\'' && p == i)
        {
            isString = true;
            return Quoted(s, p, 1, "'", '\\', false, out text);
        }
        if (p >= s.Length || s[p] != '"') return 0;
        isString = true;
        if (string.CompareOrdinal(s, p, "\"\"\"", 0, 3) == 0)
        {
            int k = p; while (k < s.Length && s[k] == '"') k++;
            var fence = new string('"', k - p);
            return p - i + Quoted(s, p, fence.Length, fence, null, false, out text);
        }
        return p - i + (verbatim ? Quoted(s, p, 1, "\"", null, true, out text) : Quoted(s, p, 1, "\"", '\\', false, out text));
    }

    static int PowerShellLexer(string s, int i, out bool isString, out string text)
    {
        isString = false; text = "";
        if (string.CompareOrdinal(s, i, "<#", 0, 2) == 0)
        {
            int e = s.IndexOf("#>", i + 2, StringComparison.Ordinal);
            return (e < 0 ? s.Length : e + 2) - i;
        }
        if (s[i] == '#') return ToLineEnd(s, i);
        if (string.CompareOrdinal(s, i, "@'", 0, 2) == 0) { isString = true; return Quoted(s, i, 2, "\n'@", null, false, out text) ; }
        if (string.CompareOrdinal(s, i, "@\"", 0, 2) == 0) { isString = true; return Quoted(s, i, 2, "\n\"@", null, false, out text); }
        if (s[i] == '\'') { isString = true; return Quoted(s, i, 1, "'", null, true, out text); }
        if (s[i] == '"') { isString = true; return Quoted(s, i, 1, "\"", '`', true, out text); }
        return 0;
    }

    /// <summary>Arm 7's cases: fixture sources for each text adapter, the call present in code, and
    /// the same words present only in a comment, a docstring or a string.</summary>
    static IEnumerable<(bool Ok, string Label)> CallCheckSelfTest()
    {
        (bool, string) Ok(string adapter, string src, string what) =>
            (AdapterCallProblem(adapter, src) is null, $"{adapter}: {what} -> called");
        (bool, string) Missing(string adapter, string src, string what) =>
            (AdapterCallProblem(adapter, src) is not null, $"{adapter}: {what} -> NOT called");

        yield return Ok("python", "import sys\nfrom runlog import Run\n\nwith Run(\"x\"):\n    pass\n",
                        "imports runlog and opens a Run");
        yield return Ok("python",
            "import importlib.util\n_RUNLOG = None\ndef _runlog():\n    spec = importlib.util.spec_from_file_location(\"housecarl_runlog\", \"../scripts/runlog.py\")\n    return spec\n_RUNLOG = _runlog()\n_RUNLOG.Run(\"op\")\n",
                        "loads scripts/runlog.py by path and calls its Run");
        yield return Ok("python", "from runlog import Run, Runner\nr = Runner(jobs)\n", "imports and builds a Runner");
        yield return Ok("python", "X = re.compile(r\"[^\\\\\\\"]+\")\n\nfrom runlog import Run\nwith Run(\"x\"):\n    pass\n",
                        "a raw string holding an escaped quote, then the import (the quote does not end the string)");
        // Each of these holds the whole call shape (import and Run) where it is not code, so only stripping catches it.
        yield return Missing("python", "# from runlog import Run\n# with Run(\"x\"):\nprint('hello')\n",
                             "the import and the Run only in comments");
        yield return Missing("python", "\"\"\"Usage:\nfrom runlog import Run\nwith Run(\"x\"): ...\n\"\"\"\nprint('hello')\n",
                             "the import and the Run only in a docstring");
        yield return Missing("python", "print('from runlog import Run; Run(1)')\n", "the import and the Run only in a string");
        yield return Missing("python", "import runlog\nprint('hello')\n", "imports runlog but never opens a Run");
        yield return Missing("python", "def Run(x):\n    pass\nRun(1)\n", "calls a Run that is not runlog's");

        yield return Ok("csharp", "using X;\nusing var run = RunLog.BeginProcess(\"probe\", args);\n", "real call");
        yield return Missing("csharp", "// opens with RunLog.BeginProcess(...)\nConsole.WriteLine();\n",
                             "the call only in a line comment");
        yield return Missing("csharp", "/* RunLog.BeginProcess(\"probe\") */\nConsole.WriteLine();\n",
                             "the call only in a block comment");
        yield return Missing("csharp", "Console.WriteLine(\"RunLog.BeginProcess(\");\n", "the call only in a string");

        yield return Ok("powershell", "Import-Module RunLog.psm1\n$run = Start-HcRun -Op 'x'\n", "real call");
        yield return Missing("powershell", "# wrap in Start-HcRun some day\nWrite-Host hi\n", "the call only in a comment");
        yield return Missing("powershell", "<#\n  Start-HcRun opens the run\n#>\nWrite-Host hi\n",
                             "the call only in a block comment");
    }
}

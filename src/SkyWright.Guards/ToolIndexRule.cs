using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SkyWright.Guards;

// Taken in decoupling stage 5 from houseCARL's generator (src/housecarl-generator/ToolIndex.cs at the pin 0ddd0592),
// which SkyWright ran over its own manifest with --root until then. It is SkyWright's own rule from here on: the checks
// and the rendering of a public registry are as they were; what only houseCARL's checkout had (the MCP method rows
// reflected from its server, the generator's mode list, the local registry configured through the harness file) is
// gone, and a registry that asks for one of those is refused rather than rendered without it.

/// <summary>Question metadata and deterministic indexes. Timing discovery remains owned by RunCoverageRule.</summary>
internal static class ToolIndexRule
{
    static readonly string[] Pruned = { "bin", "obj", ".git", "__pycache__", "node_modules", "vendor", "dist", "release", "generated" };
    static readonly Regex Placeholder = new(@"\b(?:TODO|TBD|FIXME|see\s+code|n/a|placeholder)\b|…", RegexOptions.IgnoreCase);
    static readonly UTF8Encoding Utf8 = new(false);
    internal static string Text(JsonNode? n, string key) => n?[key]?.GetValue<string>() ?? "";
    static IEnumerable<JsonNode> Items(JsonNode? n) => n is JsonArray a ? a.Select(x => x ?? throw new InvalidDataException("null registry item")) : [];
    static IEnumerable<JsonNode> Rows(JsonNode doc) => Items(doc["entryPoints"]).Concat(Items(doc["supportingEntries"]));
    static IEnumerable<JsonNode> All(JsonNode doc) => Rows(doc).SelectMany(r => new[] { r }.Concat(Items(r["capabilities"])));
    static IEnumerable<string> Strings(JsonNode? n) => Items(n).Select(x => x.GetValue<string>());
    static JsonNode Read(string path) => JsonNode.Parse(File.ReadAllText(path)) ?? throw new InvalidDataException("Empty JSON: " + path);
    static string Normal(string value) => Regex.Replace(value.ToLowerInvariant(), @"[^a-z0-9]", "");

    internal static string Contained(string root, string relative)
    {
        if (Path.IsPathRooted(relative) || string.IsNullOrWhiteSpace(relative))
            throw new InvalidDataException("expected a repository-relative path: " + relative);
        var full = Path.GetFullPath(Path.Combine(root, relative));
        var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("path escapes registry root: " + relative);
        return full;
    }

    static List<string> Files(string root, string relative)
    {
        var result = new List<string>();
        var queue = new Queue<string>(); queue.Enqueue(Contained(root, relative));
        while (queue.TryDequeue(out var dir))
        {
            foreach (var sub in Directory.GetDirectories(dir).Order(StringComparer.Ordinal))
            {
                if (Pruned.Contains(Path.GetFileName(sub), StringComparer.OrdinalIgnoreCase)) continue;
                if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("included directory is a link; cannot prove coverage: " + sub);
                queue.Enqueue(sub);
            }
            foreach (var file in Directory.GetFiles(dir).Order(StringComparer.Ordinal))
            {
                var ext = Path.GetExtension(file).ToLowerInvariant();
                if (ext is ".py" or ".ps1" or ".psm1" || ext == ".csproj" &&
                    File.ReadAllText(file).Contains("<OutputType>Exe</OutputType>"))
                    result.Add(Path.GetRelativePath(root, file).Replace('\\', '/'));
            }
        }
        return result;
    }

    // Share the argument comparisons with the suite guard. Keep each syntax node so a caller can
    // distinguish two labels for one branch from two branches that run different checks.
    internal static IEnumerable<SyntaxNode> ArgumentValues(string source, bool includeContains)
    {
        var tree = CSharpSyntaxTree.ParseText(source);
        if (tree.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error))
            throw new InvalidDataException("C# parser errors: flag coverage unknown");
        static bool Direct(ExpressionSyntax e) => e is ElementAccessExpressionSyntax a && a.Expression.ToString() == "args";
        // A local that holds args[...] (`string flag = args[i];`) stands for it within the block that declares it.
        var aliases = tree.GetRoot().DescendantNodes().OfType<VariableDeclaratorSyntax>()
            .Where(v => v.Initializer?.Value is ExpressionSyntax init && Direct(init) && v.Parent?.Parent is LocalDeclarationStatementSyntax)
            .Select(v => (Name: v.Identifier.ValueText, Scope: v.Parent!.Parent!.Parent is GlobalStatementSyntax g ? g.Parent! : v.Parent!.Parent!.Parent!)).ToArray();
        bool Arg(ExpressionSyntax e) => Direct(e) || e is IdentifierNameSyntax id &&
            aliases.Any(a => a.Name == id.Identifier.ValueText && a.Scope.Span.Contains(id.Span));
        foreach (var b in tree.GetRoot().DescendantNodes().OfType<BinaryExpressionSyntax>())
            if (b.IsKind(SyntaxKind.EqualsExpression))
            { if (Arg(b.Left)) yield return b.Right; if (Arg(b.Right)) yield return b.Left; }
        foreach (var p in tree.GetRoot().DescendantNodes().OfType<IsPatternExpressionSyntax>())
            if (Arg(p.Expression)) yield return p.Pattern;
        foreach (var s in tree.GetRoot().DescendantNodes().OfType<SwitchStatementSyntax>())
            if (Arg(s.Expression))
                foreach (var label in s.Sections.SelectMany(x => x.Labels))
                    if (label is CaseSwitchLabelSyntax c) yield return c.Value;
                    else if (label is CasePatternSwitchLabelSyntax cp) yield return cp.Pattern;
        foreach (var s in tree.GetRoot().DescendantNodes().OfType<SwitchExpressionSyntax>())
            if (Arg(s.GoverningExpression))
                foreach (var arm in s.Arms) yield return arm.Pattern;
        if (includeContains)
            foreach (var call in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
                if (call.Expression is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax id, Name.Identifier.ValueText: "Contains" }
                    && id.Identifier.ValueText == "args" && call.ArgumentList.Arguments.Count > 0)
                    yield return call.ArgumentList.Arguments[0].Expression;
    }

    internal static HashSet<string> Flags(string source, string parser, string? sourceDirectory = null)
    {
        var flags = new HashSet<string>(StringComparer.Ordinal);
        if (parser == "csharp-args")
        {
            void Add(SyntaxNode n)
            {
                if (n is MemberAccessExpressionSyntax member)
                {
                    var parts = member.ToString().Split('.');
                    var candidates = sourceDirectory == null ? [] : Directory.GetFiles(sourceDirectory, "*.cs")
                        .SelectMany(p => CSharpSyntaxTree.ParseText(File.ReadAllText(p)).GetRoot().DescendantNodes().OfType<FieldDeclarationSyntax>())
                        .Where(f => f.Modifiers.Any(SyntaxKind.ConstKeyword) && (f.Parent as TypeDeclarationSyntax)?.Identifier.ValueText == parts[^2])
                        .SelectMany(f => f.Declaration.Variables).Where(v => v.Identifier.ValueText == parts[^1])
                        .Select(v => (v.Initializer?.Value as LiteralExpressionSyntax)?.Token.ValueText).Where(v => v != null).ToArray();
                    if (candidates.Length != 1) throw new InvalidDataException("flag constant cannot be resolved: " + member);
                    if (candidates[0]!.StartsWith("--")) flags.Add(candidates[0]!);
                    return;
                }
                foreach (var l in n.DescendantNodesAndSelf().OfType<LiteralExpressionSyntax>())
                    if (l.IsKind(SyntaxKind.StringLiteralExpression) && l.Token.ValueText.StartsWith("--")) flags.Add(l.Token.ValueText);
            }
            foreach (var value in ArgumentValues(source, includeContains: false)) Add(value);
        }
        else if (parser == "argparse")
        {
            // Only literal positional option strings in add_argument calls, not help text or child argv.
            foreach (Match call in Regex.Matches(source, "\\.add_argument\\(\\s*((?:[\"'][^\"'\\r\\n]*[\"']\\s*,?\\s*)+)"))
                foreach (Match value in Regex.Matches(call.Groups[1].Value, "[\"'](--[^\"']+)[\"']")) flags.Add(value.Groups[1].Value);
        }
        else throw new InvalidDataException("unsupported flag parser: " + parser);
        return flags;
    }

    // Catch copied questions and lexical restatements without banning useful shared vocabulary.
    // Synonym-only paraphrases still require human review; this is not a semantic classifier.
    static readonly HashSet<string> QuestionScaffolding = new(
        "a an the i we you it its this that these those how what which who where when why can could should would do does did is are was were be been to of for from in on at by with and or if then use task needs answer".Split(' '),
        StringComparer.Ordinal);
    static HashSet<string> ContentWords(string value) => Regex.Matches(value.ToLowerInvariant(), @"[\p{L}\p{N}]+")
        .Select(m => m.Value).Where(w => !QuestionScaffolding.Contains(w)).ToHashSet(StringComparer.Ordinal);
    internal static bool RestatesAnswer(string use, string answer)
    {
        var normalized = Normal(answer);
        if (normalized.Length > 0 && Normal(use).Contains(normalized, StringComparison.Ordinal)) return true;
        var words = ContentWords(answer);
        return words.Count > 0 && words.IsSubsetOf(ContentWords(use));
    }

    static void Prose(JsonNode row, List<string> errors, bool recipe)
    {
        var id = Text(row, "id");
        var answers = Strings(row["answers"]).ToArray();
        if (answers.Length == 0) errors.Add(id + ": missing answers");
        foreach (var q in answers)
        {
            if (!q.TrimEnd().EndsWith('?')) errors.Add(id + ": answer must end in ?");
            if (Regex.Matches(q, @"\b[\p{L}\p{N}]+\b").Count < 5) errors.Add(id + ": answer needs at least five words");
            if (Placeholder.IsMatch(q)) errors.Add(id + ": placeholder in answers");
        }
        var use = Text(row, "useWhen");
        if (string.IsNullOrWhiteSpace(use) && !recipe) errors.Add(id + ": missing useWhen");
        if (Placeholder.IsMatch(use)) errors.Add(id + ": placeholder in useWhen");
        var plain = Regex.Replace(use, @"^\s*Use(?:\s+for|\s+when)?\s+", "", RegexOptions.IgnoreCase);
        var names = new[] { id, Text(row, "title"), Path.GetFileNameWithoutExtension(Text(row, "path")) }.Where(s => s.Length > 0);
        if (names.Any(n => Normal(n) == Normal(plain) || Normal(n) == Normal(use))) errors.Add(id + ": useWhen restates name/title");
        if (answers.Any(q => RestatesAnswer(use, q))) errors.Add(id + ": useWhen contains or restates an answer");
        foreach (var key in new[] { "inputs", "outputs" })
            if (!Strings(row[key]).Any() || Strings(row[key]).Any(string.IsNullOrWhiteSpace)) errors.Add(id + ": missing " + key);
    }

    /// <summary>The folders a public registry's supporting-path sweep reads when its manifest names none.</summary>
    static readonly string[] DefaultRoots = { "scripts", ".claude/skills/devbench-in-game-testing/scripts" };

    internal static List<string> Validate(string root, JsonNode doc)
    {
        var errors = new List<string>();
        if (doc["schemaVersion"]?.GetValue<int>() != 2 || Text(doc, "defaultStatus") != "current") errors.Add("schemaVersion 2 and defaultStatus current required");
        if (Text(doc, "registryKind") != "public") errors.Add("registryKind must be public (a local registry is houseCARL's, configured through its harness file)");
        // houseCARL's own registry declared its MCP server, the per-method rows reflected from it and its generator's
        // mode list; SkyWright has none of the three, so a registry naming one cannot be checked here.
        foreach (var key in new[] { "mcpServer", "mcpMethods", "generatorProgram" })
            if (doc[key] != null) errors.Add(key + " is houseCARL's registry key; SkyWright has nothing it could check, so remove it");
        var rows = Rows(doc).ToArray(); var all = All(doc).ToArray();
        if (!rows.Any()) errors.Add("registry has no entries");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in all) if (Text(r,"id").Length == 0 || !ids.Add(Text(r, "id"))) errors.Add("missing/duplicate ID: " + Text(r, "id"));
        var validLinks = new HashSet<string>(ids, StringComparer.Ordinal);
        foreach (var r in all)
        {
            var id = Text(r, "id"); var role = Text(r, "role");
            if (role.Length > 0 && role is not ("reusable" or "recipe")) errors.Add(id + ": invalid role");
            if (role == "recipe") errors.Add(id + ": recipe role is local only");
            Prose(r, errors, false);
            var status = Text(r, "status");
            if (status.Length > 0 && status is not ("current" or "superseded" or "one-off")) errors.Add(id + ": invalid status");
            if (status is "superseded" or "one-off" && string.IsNullOrWhiteSpace(Text(r,"statusReason"))) errors.Add(id + ": missing statusReason");
            if (status == "superseded" && !Strings(r["replacedBy"]).Any()) errors.Add(id + ": missing replacedBy");
            foreach (var link in Strings(r["uses"]).Concat(Strings(r["replacedBy"])).Concat(Items(r["prefer"]).Select(p => Text(p,"id"))))
                if (link == id || !validLinks.Contains(link)) errors.Add(id + ": invalid link " + link);
            foreach (var p in Items(r["prefer"]))
                if (string.IsNullOrWhiteSpace(Text(p,"reason")) || Text(p,"reason").Contains('\n') || Text(p,"reason").Contains('\r')) errors.Add(id + ": prefer needs one-line reason");
            var evidence = Items(r["evidence"]).ToArray();
            if (!evidence.Any()) errors.Add(id + ": missing evidence");
            foreach (var e in evidence)
            {
                var path = Contained(root, Text(e,"path")); var anchor = Text(e,"anchor");
                if (anchor.Length == 0 || !File.Exists(path) || !File.ReadAllText(path).Contains(anchor)) errors.Add(id + ": missing source/anchor " + Text(e,"path"));
            }
        }
        foreach (var r in rows.SelectMany(r => Items(r["capabilities"])))
        {
            var selector = r["selector"];
            if (selector == null || Text(selector,"kind") is not ("cli" or "module") ||
                !Strings(selector["tokens"]).Any() || Strings(selector["tokens"]).Any(string.IsNullOrWhiteSpace))
                errors.Add(Text(r,"id") + ": invalid capability selector");
        }
        var byId = all.GroupBy(r => Text(r,"id")).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        bool Cycle(string id, HashSet<string> visiting)
        {
            if (!visiting.Add(id)) return true;
            if (byId.TryGetValue(id, out var row)) foreach (var next in Strings(row["replacedBy"])) if (Cycle(next, visiting)) return true;
            visiting.Remove(id); return false;
        }
        foreach (var id in ids) if (Cycle(id, new(StringComparer.Ordinal))) errors.Add(id + ": replacement cycle");
        foreach (var group in Items(doc["duplicateGroups"]))
        {
            var owners = Strings(group["owners"]).ToArray(); var members = Strings(group["members"]).ToArray();
            if (owners.Length == 0 || members.Length < 2 || string.IsNullOrWhiteSpace(Text(group,"disposition"))) errors.Add("invalid duplicate group: " + Text(group,"id"));
            foreach (var id in members.Concat(owners)) if (!validLinks.Contains(id)) errors.Add("unknown duplicate group ID: " + id);
            foreach (var member in members.Where(m => !owners.Contains(m)))
                if (!byId.TryGetValue(member, out var row) || owners.Any(o => !Items(row["prefer"]).Any(p => Text(p,"id") == o)))
                    errors.Add(member + ": missing duplicate-owner prefer");
        }
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            var id = Text(row,"id"); var rel = Text(row,"path");
            if (!paths.Add(rel)) errors.Add("duplicate path: " + rel);
            if (!File.Exists(Contained(root,rel))) errors.Add(id + ": missing source path " + rel);
            if (row["flagCoverage"] is JsonNode fc)
            {
                var sourcePath = Contained(root,Text(fc,"path"));
                var source = File.ReadAllText(sourcePath);
                var flags = Flags(source,Text(fc,"parser"),Path.GetDirectoryName(sourcePath));
                if (flags.Count == 0) errors.Add(id + ": parser unreadable/empty, coverage unknown");
                var selectors = Items(row["capabilities"]).SelectMany(c => Strings(c["selector"]?["tokens"])).ToHashSet(StringComparer.Ordinal);
                var declared = selectors.Where(s => s.StartsWith("--")).ToHashSet(StringComparer.Ordinal);
                if (row["modifiers"] is JsonObject modifiers)
                    foreach (var m in modifiers) { declared.Add(m.Key); if (string.IsNullOrWhiteSpace(m.Value?.GetValue<string>())) errors.Add(id + ": modifier has no purpose: " + m.Key); }
                foreach (var f in flags.Except(declared)) errors.Add(id + ": uncovered flag " + f);
                foreach (var f in declared.Except(flags)) errors.Add(id + ": stale flag " + f);
                if (Text(fc,"parser") == "argparse")
                    foreach (Match m in Regex.Matches(source,"\\.add_parser\\(\\s*[\"']([^\"']+)[\"']"))
                        if (!selectors.Contains(m.Groups[1].Value)) errors.Add(id + ": uncovered subcommand " + m.Groups[1].Value);
                Console.WriteLine($"     FLAG COVERAGE: {id}: {flags.Count} recognized flags (syntactic)");
            }
        }
        // A registry may require flag coverage of named rows (probes whose flags select modes).
        var rowIds = rows.Select(r => Text(r,"id")).ToHashSet(StringComparer.Ordinal);
        foreach (var id in Strings(doc["requiredFlagCoverage"]))
            if (!rowIds.Contains(id)) errors.Add(id + ": requiredFlagCoverage names no row");
            else if (rows.First(r => Text(r,"id") == id)["flagCoverage"] == null) errors.Add(id + ": mandatory flag coverage missing");
        // Routing sections rendered before the questions: each needs a title and text, and every in-index link resolves.
        var anchors = all.Select(r => Anchor(Text(r,"id"))).ToHashSet(StringComparer.Ordinal);
        foreach (var section in Items(doc["indexSections"]))
        {
            if (Text(section,"title").Length == 0 || Text(section,"text").Length == 0) errors.Add("index section needs a title and text: " + Text(section,"title"));
            foreach (Match m in Regex.Matches(Text(section,"text"), @"\]\(#([^)]+)\)"))
                if (!anchors.Contains(m.Groups[1].Value)) errors.Add("index section '" + Text(section,"title") + "' links to no row: #" + m.Groups[1].Value);
        }
        var roots = doc["toolRoots"] is JsonArray ? Strings(doc["toolRoots"]).ToArray() : DefaultRoots;
        foreach (var p in roots.SelectMany(r => Files(root,r)).Concat(Strings(doc["promotedPaths"])).Distinct(StringComparer.OrdinalIgnoreCase))
            if (!paths.Contains(p)) errors.Add("unregistered supporting/tool path: " + p);
        return errors;
    }

    static string Anchor(string id) => "tool-" + Regex.Replace(id.ToLowerInvariant(), @"[^a-z0-9_.-]", "-");
    static string Clean(string value) => value.Replace("\r", "").Replace("\n", " ");
    /// <summary>A row's link: every id a public registry links to is its own, in this index.</summary>
    static string Link(string id) => "#" + Anchor(id);

    /// <summary>The index a public registry renders to (what <see cref="Validate"/> accepted).</summary>
    internal static byte[] Render(string root, JsonNode doc, string output)
    {
        var rows = Rows(doc).ToArray();
        var b = new StringBuilder();
        void L(string line = "")
        {
            b.Append(line.TrimEnd()).Append('\n');
            if (line.EndsWith("  ", StringComparison.Ordinal)) b.Append('\n');
        }
        L("# Tools by question"); L();
        L("Generated from the capability registry. Edit its metadata and run `tool-index --write`; `tool-index --check` checks this public index."); L();
        L("Default status: current means source present; it does not prove deployment or a successful run."); L();
        L();
        foreach (var section in Items(doc["indexSections"]))
        {
            L("## " + Clean(Text(section,"title"))); L();
            L(Clean(Text(section,"text"))); L();
        }
        L("## Questions"); L();
        foreach (var item in rows.SelectMany(r => new[] { r }.Concat(Items(r["capabilities"])))
            .SelectMany(r => Strings(r["answers"]).Select(q => (Id: Text(r,"id"), Question: q)))
            .OrderBy(i => i.Question, StringComparer.Ordinal).ThenBy(i => i.Id, StringComparer.Ordinal))
            L($"- [{Clean(item.Question)}](#{Anchor(item.Id)}) — `{item.Id}`");
        L(); L("## Tools and modes"); L();
        foreach (var row in rows.OrderBy(r => Text(r,"id"), StringComparer.Ordinal))
        {
            foreach (var r in new[] { row }.Concat(Items(row["capabilities"]).OrderBy(c => Text(c,"id"),StringComparer.Ordinal)))
            {
                var id = Text(r,"id"); L($"<a id=\"{Anchor(id)}\"></a>"); L(); L("### " + id); L();
                foreach (var q in Strings(r["answers"])) L("**" + Clean(q) + "**  ");
                if (Text(r,"useWhen").Length > 0) { L(Clean(Text(r,"useWhen"))); L(); }
                if (r["selector"] != null) L("Selector: `" + string.Join(" ", Strings(r["selector"]?["tokens"])) + "`  ");
                L("Inputs: " + string.Join("; ",Strings(r["inputs"]).Select(Clean)) + "  ");
                L("Outputs: " + string.Join("; ",Strings(r["outputs"]).Select(Clean)) + "  ");
                if (Text(r,"status").Length > 0) L("Status: " + Text(r,"status") + ". " + Clean(Text(r,"statusReason")) + "  ");
                foreach (var p in Items(r["prefer"])) L($"Prefer [{Text(p,"id")}]({Link(Text(p,"id"))})" + (Text(p,"selector").Length > 0 ? " `" + Text(p,"selector") + "`" : "") + ": " + Clean(Text(p,"reason")) + "  ");
                foreach (var key in new[] { "uses", "replacedBy" })
                    if (Strings(r[key]).Any()) L(key + ": " + string.Join(", ",Strings(r[key]).Select(i => $"[{i}]({Link(i)})")) + "  ");
                foreach (var limit in Strings(r["limits"])) L("Limit: " + Clean(limit) + "  ");
                foreach (var e in Items(r["evidence"]))
                {
                    var rel = Path.GetRelativePath(Path.GetDirectoryName(output)!,Contained(root,Text(e,"path"))).Replace('\\','/');
                    L($"Source: [{Text(e,"path")}]({rel}) — `{Clean(Text(e,"anchor")).Replace("`","'")}`  ");
                }
                L();
            }
            if (row["modifiers"] is JsonObject mods && mods.Count > 0)
            {
                L("Modifiers (do not select a separate mode):"); L();
                foreach (var m in mods.OrderBy(p => p.Key,StringComparer.Ordinal)) L($"- `{m.Key}` — {Clean(m.Value!.GetValue<string>())}");
                L();
            }
        }
        return Utf8.GetBytes(b.ToString().TrimEnd() + "\n");
    }

    static void Emit(string path, byte[] bytes, bool write, List<string> errors)
    {
        if (write) File.WriteAllBytes(path,bytes);
        else if (!File.Exists(path) || !File.ReadAllBytes(path).SequenceEqual(bytes)) errors.Add("stale tool index: " + path);
    }

    /// <summary>The registry's metadata (the run-coverage guard's arm 6).</summary>
    internal static List<string> CheckMetadata(string repo, string manifest)
    {
        var errors = new List<string>();
        try { errors.AddRange(Validate(repo, Read(Contained(repo, manifest)))); }
        catch (Exception ex) { errors.Add("tool registry refused: " + ex.Message); }
        return errors;
    }

    /// <summary>The index <paramref name="index"/> is what the registry <paramref name="manifest"/> renders to (checked),
    /// or is rewritten (<paramref name="write"/>); both paths relative to <paramref name="repo"/>.</summary>
    public static int Run(string repo, string manifest, string index, bool write)
    {
        var errors = new List<string>();
        try
        {
            repo = Path.GetFullPath(repo);
            var doc = Read(Contained(repo, manifest));
            errors.AddRange(Validate(repo, doc));
            var indexPath = Contained(repo, index);
            if (errors.Count == 0) Emit(indexPath, Render(repo, doc, indexPath), write, errors);
        }
        catch (Exception ex) { errors.Add("tool index refused: " + ex.Message); }
        foreach (var e in errors) Console.Error.WriteLine("FAIL " + e);
        Console.WriteLine(errors.Count == 0 ? "TOOL INDEX PASS" : $"TOOL INDEX FAIL ({errors.Count})");
        return errors.Count == 0 ? 0 : 1;
    }
}

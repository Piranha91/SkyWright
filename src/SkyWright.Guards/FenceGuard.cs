using System.Text;
using System.Text.RegularExpressions;
using HarnessShared;

namespace SkyWright.Guards;

/// <summary>
/// The fence around the houseCARL integration module, <c>integration/housecarl/</c>: nothing outside it refers into it.
/// The module may use SkyWright; the app, the probes, runcontrol and the rest of the tree never reach the module, so
/// SkyWright runs whole without it. Each reference found outside is one sentence naming the file, the line and what it
/// names. A crossing that cannot be closed yet is on <see cref="SkyWright"/>'s named list with its reason and the step
/// that removes it; an entry there that matches nothing fails, so a closed crossing leaves the list.
///
/// What it learns from the module: names only. Every module file's Python module name (each <c>.py</c> stem) and file
/// name (<c>x.py</c>, <c>.html</c>), its project and program names (each <c>.csproj</c> stem), its top-level folder names
/// (but <c>tests</c>, <c>bin</c> and <c>obj</c>, which name nothing of its own), and the folder's own path.
///
/// What counts as a reference, by kind of file outside the module:
///   .py    an import of a module name (anywhere, a function's own import too; <c>import_module</c> and <c>__import__</c>
///          with a literal name), or a string literal outside comments and docstrings that names a module file, folder,
///          program, or the module's path (a path built from separate pieces, "integration" then "housecarl", is not
///          seen unless a piece names a module file or folder: the one such builder, runcontrol's accessor, is read by
///          its name below);
///   .cs    a string literal (comments removed) that names any of those, or holds Python source importing a module name
///          (runcontrol's self-test hands Python code to python -c); and the one accessor runcontrol has for the
///          module's source folder, <c>Checkout.Integration</c>, in code, so a caller that builds the path from it is
///          found even when it names no file;
///   .csproj .props .targets .sln .xaml .json   any text that names any of those (a project or linked source, a
///          registry adapter's program), and in a build file the module's layout properties, $(SkyWrightIntegration...);
///   .ps1 .cmd .bat .sh   a line that is not a comment and names any of those.
///
/// What it does not read, and why: comments and docstrings, and files of every other kind (.md, .txt, .html, .j2, .css,
/// images, binaries) are prose or data no program starts, imports or follows as a path; C# type use is left to the
/// compiler, which refuses a type the outside code has no project or source for (project references and linked sources
/// are read above). Folders that are not SkyWright's source are not walked (<see cref="NotSource"/>, matched by name at any
/// depth and printed on every run with the reason). The allowed
/// observers and the recorded outputs (<see cref="Exempt"/>) are read by name, printed on every run with their reason, and
/// an exemption that names nothing fails like a stale crossing. The direction module to outside is never a finding.
///
/// A second fence, about the AI-facing evaluation data that houseCARL held and the module now owns: the two evaluation
/// skills (houseCARL's <c>.claude/skills/evaluation-reporting</c>, <c>.claude/skills/world-edit-compatibility</c>; the
/// module's <c>claude-plugin/skills/</c>), houseCARL's agent definitions (<c>plugin/agents</c>), its two evaluation
/// standards (<c>standards/HOUSECARL_EVALUATION_PRESENTATION.md</c>, <c>HOUSECARL_EVALUATION_BUNDLE.md</c>) and its plugin's
/// manifest (<c>plugin/.claude-plugin/</c>). So
///   (1) outside the module, any reference to the skills (houseCARL's or the module's), the agents, the standards or the
///       plugin manifest is a finding: the app and the scan read none of it;
///   (2) inside the module, a reference to houseCARL's copy is a finding: the module reads its own, never the old place.
///       Its own skills (<c>claude-plugin/skills/&lt;skill&gt;</c>, a skill's bare name) are not findings there.
/// What counts: in a .py or .cs string literal (comments and docstrings removed, as above), a literal holding
/// <c>skills/&lt;either skill&gt;</c> (inside the module: <c>.claude/skills/&lt;either skill&gt;</c>, houseCARL's place),
/// <c>plugin/agents</c>, <c>plugin/.claude-plugin</c> or a <c>HOUSECARL_EVALUATION_PRESENTATION</c> /
/// <c>HOUSECARL_EVALUATION_BUNDLE</c> name, with any separator; outside the module, a literal that is exactly one of the
/// two skill names (a path piece, <c>Path.Combine(".claude", "skills", "evaluation-reporting")</c>); and three pair
/// rules that read the one file, not the code that joins its pieces (so a file naming both for other reasons is a
/// finding too): a literal <c>"agents"</c> with a literal <c>"plugin"</c>, a literal <c>".claude-plugin"</c> with a literal
/// <c>"plugin"</c>, and inside the module a skill's bare name with a literal <c>".claude"</c>. In build files, .json and
/// scripts, the path forms only (a skill's bare name in data or prose is a name, not a read). What they cannot see: a
/// path built from variables or across lines, a skill named in a data value a program later joins, prose files, and
/// what houseCARL's own programs read (the pin is not walked). Each fence has its own named list, printed with the step
/// that removes each entry; an entry that matches nothing fails.
/// </summary>
internal static class FenceGuard
{
    internal sealed record Crossing(string File, string[] Names, string Why, string Step);
    internal sealed record Exemption(string Path, string Why);
    internal sealed record Config(string Module, Exemption[] Exempt, Crossing[] Crossings,
                                  Crossing[]? SkillReadsOutside = null, Crossing[]? SkillReadsInside = null, Exemption[]? SkillExempt = null,
                                  Crossing[]? TestPlants = null);
    internal sealed record Finding(string File, int Line, string Name, string Kind);

    /// <summary>Folders that are not SkyWright's source (the pin, build output, git, editors, nested worktrees,
    /// generated output, vendored packages, the owner's notes). The one owner of that list: every guard that walks the
    /// checkout's source skips these through <see cref="IsNotSource"/> (this fence and no-console-windows).</summary>
    internal static readonly Exemption[] NotSource =
    [
        new("external", "the houseCARL pin, read-only here; its own code is not SkyWright's"),
        new("bin", "build output"),
        new("obj", "build output"),
        new(".git", "git's own store"),
        new(".vs", "editor state"),
        new(".idea", "editor state"),
        new(".claude", "agent session state and nested worktrees (ignored by git)"),
        new("worktrees", "nested git worktrees: other checkouts with their own fence"),
        new("_generated", "output the suites generate while they run"),
        new("generated", "generated output, houseCARL's rulebook among it (ignored by git)"),
        new("__pycache__", "Python's compiled cache"),
        new("artifacts", "install and packaging output (ignored by git)"),
        new("packages", "vendored NuGet packages: third-party builds, not SkyWright's code"),
        new("node_modules", "third-party JavaScript packages"),
        new("_claude", "the owner's notes repository (ignored by git)"),
    ];

    /// <summary>Whether a folder of this name is not SkyWright's source (<see cref="NotSource"/>), at any depth.</summary>
    internal static bool IsNotSource(string folder) =>
        NotSource.Any(x => string.Equals(x.Path, Path.GetFileName(folder.TrimEnd('\\', '/')), StringComparison.OrdinalIgnoreCase));

    internal static readonly Config SkyWright = new(
        Module: "integration/housecarl",
        Exempt:
        [
            new("Directory.Build.props", "allowed observer: the one owner of where the module builds (its output folder, its marker, and the folder the guards learn)"),
            new("scripts/build.ps1", "allowed observer: builds the module's own solution after the app's, in both configurations"),
            new("src/SkyWright.Guards/", "allowed observer: the guards run the module's suites and lookprobe's self-test, and this check"),
            new("docs/run-coverage.json", "allowed observer: the tool index's manifest names every entry point in the tree, the module's included"),
            new("docs/TOOLS.md", "allowed observer: the tool index rendered from that manifest"),
            new("_geometry-harness/runcontrol/known-answers/", "recorded output: runcontrol's expected values name the Python tool that computed them; they are compared, not followed"),
            new("_geometry-harness/tests/fixtures/evalreport/expected/", "recorded output: the report fixtures' expected values, written from the plan before the compiler existed"),
            new("_geometry-harness/tests/fixtures/evalrun/expected/", "recorded output: the controller oracle's expected values"),
            new("_geometry-harness/tests/fixtures/old-bundles/", "recorded output: bundles made before the AI-side rows left the app, frozen byte for byte (their manifests hash them); their enrichment records name the tools that made them"),
        ],
        Crossings:
        [
        ],
        SkillReadsOutside:
        [
        ],
        SkillReadsInside:
        [
        ],
        SkillExempt:
        [
            new("src/SkyWright.Guards/", "the guard names the folders it fences"),
        ],
        // a test that plants the very folder the rule is about, to show a program ignores it: not a read. The list holds
        // exactly this one entry (TestPlantsExpected); a second needs a change here, so a plant cannot slip in unreviewed.
        TestPlants:
        [
            new("_geometry-harness/runcontrol/SelfTestIdentity.cs", ["plugin/agents"],
                "identity I3 plants plugin/agents above a copy of runcontrol to show the plan neither reads it nor changes because of it",
                "kept: it tests the rule"),
        ]);

    /// <summary>How many test plants the guard accepts; one more is a code change, reviewed.</summary>
    internal const int TestPlantsExpected = 1;

    static readonly string[] SkillNames = ["evaluation-reporting", "world-edit-compatibility"];

    // These are external contracts, retained history, or the named owners/tests of refusal. No whole test tree
    // is exempt: a new old-name read in a different file fails, and removing the last use makes an entry stale.
    static readonly Crossing[] RetainedNames =
    [
        new("_geometry-harness/differential-sweep.ps1", ["HOUSECARL_MO2_INSTANCE"], "old-only instance refusal before starting a sweep", "retained"),
        new("src/SkyWright.RunLog/RunStore.cs", [".houseCARL-tmp"], "sweeps abandoned legacy snapshot temps only in the selected active store", "retained"),
        new("src/SkyWright.Engine.Tests/RunStoreBoundTests.cs", [".houseCARL-tmp"], "old snapshot temps are swept and recent temps remain", "retained"),
        new("SkyWright.sln", ["path:external/houseCARL"], "three existing pinned projects needed by external-server tests/generator", "stage 5"),
        new("_geometry-harness/workbench.tests/ExistingPluginWriteTests.cs", ["path:houseCARL"], "banned-word assertion proves owned replies never expose the old tool label", "retained"),
        new("_geometry-harness/_shared/HousecarlLaunch.cs", ["WB_HOUSECARL_LAUNCH"], "installed external server launch contract", "retained"),
        new("_geometry-harness/bundleenrich.py", ["HOUSECARL_DATA_DIR", "HOUSECARL_NEXUS_CATALOG_DIR"], "external reader environment and catalogue", "retained"),
        new("_geometry-harness/evalrun.py", ["HOUSECARL_DATA_DIR"], "help explicitly identifies the external reader setting", "retained"),
        new("_geometry-harness/runcontrol/NamesEnrichment.cs", ["HOUSECARL_DATA_DIR", "HOUSECARL_NEXUS_CATALOG_DIR"], "external catalogue location", "retained"),
        new("_geometry-harness/runcontrol/PrivateInstance.cs", ["HOUSECARL_DATA_DIR"], "explicit environment producer supports the external reader too", "retained"),
        new("_geometry-harness/runcontrol/Program.cs", ["WB_HOUSECARL_LAUNCH"], "external server client launch", "retained"),
        new("_geometry-harness/runcontrol/RecordReader.cs", ["HOUSECARL_DATA_DIR"], "passes old-only setting to the owned reader's specific refusal", "retained"),
        new("_geometry-harness/runcontrol/SelfTestBundle.cs", ["HOUSECARL_DATA_DIR", "HOUSECARL_NEXUS_CATALOG_DIR"], "external reader/catalogue and dual environment producer assertions", "retained"),
        new("_geometry-harness/runcontrol/SelfTestBundleDefault.cs", ["HOUSECARL_NEXUS_CATALOG_DIR"], "external catalogue fixture", "retained"),
        new("_geometry-harness/runcontrol/SelfTestIdentity.cs", ["HOUSECARL_DATA_DIR", "HOUSECARL_EVAL_SETTINGS"], "negative control proves module settings do not affect the owned identity", "retained"),
        new("_geometry-harness/runcontrol/known-answers/bundle.json", ["HOUSECARL_DATA_DIR"], "expected explicit external-reader environment", "retained"),
        new("_geometry-harness/runcontrol/known-answers/rows.json", ["HOUSECARL_DATA_DIR"], "expected explicit external-reader environment", "retained"),
        new("_geometry-harness/tests/fixtures/old-bundles/lab-record-rows/plan.json", ["HOUSECARL_PRIMITIVE_SOLIDITY"], "hashed historical bundle checked without rewriting it", "retained"),
        new("_geometry-harness/tests/fixtures/old-bundles/lab-record-rows/registry/check-registry.json", ["HOUSECARL_GAME_PATH", "HOUSECARL_MO2_INSTANCE", "HOUSECARL_MO2_PROFILE", "HOUSECARL_PRIMITIVE_SOLIDITY"], "hashed historical bundle checked without rewriting it", "retained"),
        new("_geometry-harness/tests/test_evalrun.py", ["HOUSECARL_EVAL_SETTINGS"], "negative module-setting control", "retained"),
        new("_geometry-harness/tests/test_plan_paths.py", ["HOUSECARL_EVAL_SETTINGS"], "negative module-setting control", "retained"),
        new("_geometry-harness/tests/test_extraction_scratch.py", ["HOUSECARL_DATA_DIR"], "real old-only scratch refusal and legacy preservation proof", "retained"),
        new("_geometry-harness/workbench.tests/ManualModeTests.cs", ["WB_HOUSECARL_LAUNCH"], "external launch tests", "retained"),
        new("_geometry-harness/workbench.tests/StateToolsTests.cs", ["HOUSECARL_DATA_DIR", "WB_HOUSECARL_LAUNCH", "houseCARL.user.json"], "tests start the actual pinned external server", "retained"),
        new("_geometry-harness/workbench.tests/test_real_data.py", ["HOUSECARL_RUNLOG_DIR"], "coordinator-owned runner isolates both owned and external stores", "coordinator migrates after unit 4"),
        new("_geometry-harness/workbench/Launcher.cs", ["WB_HOUSECARL_LAUNCH"], "external server launch", "retained"),
        new("docs/run-coverage.json", ["HOUSECARL_DATA_DIR", "HOUSECARL_REEL_FONT", "HOUSECARL_RUN_EVENTS", "WB_HOUSECARL_LAUNCH"], "external reader/module/launch contracts and pinned run-event standard provenance", "retained"),
        new("scripts/runlog.py", ["HOUSECARL_DATA_DIR", "HOUSECARL_RUNLOG_DIR", "HOUSECARL_SESSION_ID"], "accepted selected-store refusal/notice policy owner", "retained"),
        new("scripts/test_runlog_store.py", ["HOUSECARL_DATA_DIR", "HOUSECARL_RUNLOG_DIR", "HOUSECARL_SESSION_ID"], "selected-store and untouched legacy-store policy tests", "retained"),
        new("src/SkyWright.Engine.Tests/RunLogMoveTests.cs", ["HOUSECARL_SESSION_ID"], "isolates the historical run-log oracle from inherited external session", "retained"),
        new("src/SkyWright.Engine.Tests/RunStoreBoundTests.cs", ["HOUSECARL_RUNLOG_DIR", "HOUSECARL_SESSION_ID"], "selected-store refusal/notice tests", "retained"),
        new("src/SkyWright.Engine.Tests/RunStoreLocationTests.cs", ["HOUSECARL_DATA_DIR", "HOUSECARL_RUNLOG_DIR", "HOUSECARL_SESSION_ID"], "selected-store and untouched legacy-store policy tests", "retained"),
        new("src/SkyWright.RunLog/RunPaths.cs", ["HOUSECARL_DATA_DIR", "HOUSECARL_RUNLOG_DIR", "HOUSECARL_SESSION_ID"], "accepted selected-store refusal/notice policy owner", "retained"),
        new("src/SkyWright.RunLog/RenamedEnvironment.cs", global::SkyWright.RunLog.RenamedEnvironment.Names.Values.ToArray(), "one C# old-name refusal table", "retained"),
        new("_geometry-harness/renamed_environment.py", global::SkyWright.RunLog.RenamedEnvironment.Names.Values.ToArray(), "one Python old-name refusal table", "retained"),
        new("src/SkyWright.Engine.Tests/RenamedEnvironmentTests.cs", ["HOUSECARL_RECORD_READER_CMD", "HOUSECARL_RUNLOG_DIR", "HOUSECARL_SESSION_ID", "WB_HOUSECARL_LAUNCH"], "refusal and external/selected-store boundary tests", "retained"),
        new("_geometry-harness/tests/test_renamed_environment.py", ["HOUSECARL_DATA_DIR", "HOUSECARL_EVALRUN_TEST_HARNESS", "HOUSECARL_HARNESS_CONFIG", "HOUSECARL_MO2_INSTANCE", "HOUSECARL_RUNCONTROL", "HOUSECARL_TEST_OVERLAPPROBE", "HOUSECARL_VERIFY_MASK_CACHE", "houseCARL.user.json"], "real command/selector refusal and untouched legacy settings proof", "retained"),
        new("Directory.Build.props", ["path:external/houseCARL", "path:integration/housecarl"], "explicit pinned build input and integration-module output layout", "pin input leaves in stage 5"),
        new("scripts/build.ps1", ["path:external/houseCARL", "path:integration/housecarl"], "explicit pinned generator and separate integration-module build", "pin input leaves in stage 5"),
        new("docs/run-coverage.json", ["path:external/houseCARL", "path:integration/housecarl"], "pinned standard provenance and named module entry points", "retained"),
        new("src/SkyWright.Guards/HarnessSuitesGuard.cs", ["path:integration/housecarl"], "existing observer of the module's own suites", "retained"),
        new("src/SkyWright.Guards/RegistryGuards.cs", ["path:houseCARL"], "existing pinned generator path component", "stage 5"),
        new("_geometry-harness/_shared/HousecarlLaunch.cs", ["path:housecarl"], "installed client's external server key, not an owned data folder", "retained"),
        new("_geometry-harness/bundleenrich.py", ["path:houseCARL"], "external Nexus catalogue root", "retained"),
        new("_geometry-harness/runcontrol/NamesEnrichment.cs", ["path:houseCARL"], "external Nexus catalogue root", "retained"),
        new("_geometry-harness/runcontrol/SelfTestIdentity.cs", ["HOUSECARL_", "path:user/houseCARL", "path:user/houseCARL/houseCARL.evaluation.json", "path:with %LOCALAPPDATA%/houseCARL"], "clears inherited external settings and plants ignored module settings in the legacy root", "retained"),
        new("_geometry-harness/runcontrol/SelfTestPlan.cs", ["HOUSECARL_"], "removes inherited external settings from a controlled child", "retained"),
        new("_geometry-harness/tests/fixtures/old-bundles/lab-record-rows/plan.json", ["path:S:/Dev/houseCARL/_claude/runs/2026-10-03-reach-refusals-to-zero/data/primitive-solidity.json", "path:primitiveSolidity in S:/Dev/houseCARL/_claude/harness/harness.local.json"], "exact paths in the hashed historical bundle", "retained"),
        new("_geometry-harness/tests/test_evalrun.py", ["path:houseCARL"], "plants the ignored module settings folder", "retained"),
        new("_geometry-harness/tests/test_extraction_scratch.py", ["HOUSECARL_", "path:houseCARL"], "sanitizes child settings and seeds untouched legacy scratch", "retained"),
        new("_geometry-harness/tests/test_run_records.py", ["path:houseCARL"], "existing pinned coverage-manifest path component", "stage 5"),
        new("_geometry-harness/workbench.tests/BuildLayoutTests.cs", ["path:houseCARL"], "asserts the test-only server is the pinned external build", "retained"),
        new("_geometry-harness/workbench.tests/InProcessNamesTests.cs", ["path:houseCARL"], "external server's initialize name in the comparison transcript", "retained"),
        new("_geometry-harness/workbench.tests/LauncherUiTests.cs", ["path:houseCARL"], "visible external-server mode label", "retained"),
        new("_geometry-harness/workbench.tests/ProbeHelpTests.cs", ["path:houseCARL"], "banned visible word plant, not an output folder", "retained"),
        new("_geometry-harness/workbench.tests/StateToolsTests.cs", ["path:housecarl"], "explicit external-server mode", "retained"),
        new("_geometry-harness/workbench.tests/test_real_data.py", ["HOUSECARL_"], "coordinator-owned runner removes inherited settings before choosing isolated stores", "retained"),
        new("_geometry-harness/workbench/HousecarlMode.cs", ["path:housecarl"], "explicit external-server mode token", "retained"),
        new("_geometry-harness/workbench/Launcher.cs", ["path:housecarl"], "explicit external-server mode token", "retained"),
        new("_geometry-harness/workbench/LauncherView.cs", ["path:housecarl"], "explicit external-server mode token", "retained"),
        new("_geometry-harness/workbench/NavRepairLane.cs", ["path:houseCARL"], "existing internal patch-route discriminator; ownership still uses the marker owner", "retained"),
        new("scripts/runlog.py", ["path:houseCARL"], "legacy-store refusal owner", "retained"),
        new("scripts/test_runlog_store.py", ["path:houseCARL"], "seeded legacy-store preservation proof", "retained"),
        new("src/SkyWright.Engine.Tests/RunStoreLocationTests.cs", ["path:houseCARL"], "seeded legacy-store preservation proof", "retained"),
        new("src/SkyWright.RunLog/RunPaths.cs", ["path:houseCARL"], "legacy-store refusal owner", "retained"),
        new("src/SkyWright.Patch/ReadSentences.cs", ["path:https:/github.com/Avick3110/houseCARL/blob/main/docs/dialogue.md", "path:https:/github.com/Avick3110/houseCARL/blob/main/docs/facegen.md"], "links to the original external documentation", "retained"),
        new("_geometry-harness/tests/test_renamed_environment.py", ["HOUSECARL_"], "sanitizes inherited settings before real old-only/new-only/both command tests", "retained"),
    ];

    internal static IEnumerable<Finding> OldNamesIn(string rel, string kind, string text)
    {
        var literals = kind switch
        {
            ".py" => PythonParts(text).Literals,
            ".cs" or ".json" => CSharpParts(text).Literals,
            _ => text.Split('\n').Select((s, i) => (Line: i + 1, Text: s))
                .Where(x => !x.Text.TrimStart().StartsWith('#')).ToList(),
        };
        foreach (var (line, value) in literals)
        {
            foreach (Match match in Regex.Matches(value, @"(?:WB_)?HOUSECARL_[A-Z0-9_]*|houseCARL\.user\.json|\.house[cC][aA][rR][lL]-tmp|housecarl-(?:runlog|input)/"))
                yield return new(rel, line, match.Value, "old app spelling");
            // A path assembled from components is detected too (a literal "houseCARL"). The two existing source
            // roots get stable tokens; every other path or component is listed by its complete normalized literal.
            string path = Regex.Replace(value.Replace('\\', '/'), "/+", "/");
            if (!Regex.IsMatch(path, @"(?:^|/)housecarl(?:/|$)|housecarl-data", RegexOptions.IgnoreCase)) continue;
            string name = Regex.IsMatch(path, @"integration/housecarl(?:/|$)", RegexOptions.IgnoreCase) ? "integration/housecarl"
                : Regex.IsMatch(path, @"external/housecarl(?:/|$)", RegexOptions.IgnoreCase) ? "external/houseCARL" : path;
            yield return new(rel, line, "path:" + name, "old data path or component");
        }
    }

    // Scope: executable/config inputs outside the integration module; Markdown and module settings require review.
    internal static (List<Finding> Findings, List<string> Problems) ScanNames(string root, string module, Crossing[] retained)
    {
        var found = new List<Finding>();
        foreach (var file in Walk(root, Path.Combine(root, module)))
        {
            string rel = Norm(Path.GetRelativePath(root, file)), kind = Path.GetExtension(file).ToLowerInvariant();
            // The observer itself must spell every token it detects and every exact exception above.
            if (rel == "src/SkyWright.Guards/FenceGuard.cs" || !Read.Contains(kind)) continue;
            found.AddRange(OldNamesIn(rel, kind, File.ReadAllText(file)));
        }
        var problems = new List<string>();
        foreach (var entry in retained)
            foreach (var name in entry.Names)
                if (!found.Any(f => Same(f.File, entry.File) && f.Name == name))
                    problems.Add($"the retained old name {entry.File} [{name}] matches nothing; remove its stale exception");
        return (found, problems);
    }

    public static int RunGuard(string[] args)
    {
        Console.WriteLine("================================================================");
        Console.WriteLine(" fence guard — nothing outside integration/housecarl/ refers into it");
        Console.WriteLine("================================================================");
        int fail = 0;
        void Check(bool ok, string label) { Console.WriteLine((ok ? "  PASS  " : "  FAIL  ") + label); if (!ok) fail++; }

        foreach (var (ok, label) in SelfCheck()) Check(ok, "self-check: " + label);
        if (args.Contains("--self-check")) return fail == 0 ? 0 : 1;
        if (args.Any(a => a != "--self-check")) { Console.Error.WriteLine("fence takes only --self-check."); return 2; }

        var repo = CheckoutLayout.FindRoot();
        if (repo is null)
        {
            Console.WriteLine($"  FAIL  no SkyWright checkout ({CheckoutLayout.Marker}) above {AppContext.BaseDirectory}; run the guard from a checkout's build.");
            return 1;
        }
        Console.WriteLine($"  tree      {repo}");
        foreach (var e in NotSource) Console.WriteLine($"  not walked {e.Path}/ (a folder of this name at any depth) — {e.Why}");
        foreach (var e in SkyWright.Exempt) Console.WriteLine($"  exempt    {e.Path} — {e.Why}");
        foreach (var c in SkyWright.Crossings) Console.WriteLine($"  crossing  {c.File} [{string.Join(", ", c.Names)}] — {c.Why}; removed in {c.Step}");
        var (findings, problems, read) = Scan(repo, SkyWright);
        Console.WriteLine($"  read      {read} files outside the module");
        foreach (var p in problems) Check(false, p);
        var listed = findings.Where(f => Listed(SkyWright, f)).ToList();
        foreach (var f in listed) Console.WriteLine($"  named     {f.File}:{f.Line} {f.Kind} {f.Name}");
        foreach (var f in findings.Except(listed)) Check(false, Sentence(f));

        // the second fence: houseCARL's two evaluation skills and its agent definitions
        foreach (var e in SkyWright.SkillExempt ?? []) Console.WriteLine($"  skill-exempt {e.Path} — {e.Why}");
        foreach (var c in SkyWright.SkillReadsOutside ?? []) Console.WriteLine($"  skill read (outside) {c.File} [{string.Join(", ", c.Names)}] — {c.Why}; removed in {c.Step}");
        foreach (var c in SkyWright.SkillReadsInside ?? []) Console.WriteLine($"  skill read (module)  {c.File} [{string.Join(", ", c.Names)}] — {c.Why}; removed in {c.Step}");
        foreach (var c in SkyWright.TestPlants ?? []) Console.WriteLine($"  test plant {c.File} [{string.Join(", ", c.Names)}] — a test that plants the folder; not a read: {c.Why}; {c.Step}");
        var (outside, inside, skillProblems) = ScanSkills(repo, SkyWright);
        foreach (var p in skillProblems) Check(false, p);
        var outsideListed = outside.Where(f => ListedIn(SkyWright.SkillReadsOutside, f) || ListedIn(SkyWright.TestPlants, f)).ToList();
        var insideListed = inside.Where(f => ListedIn(SkyWright.SkillReadsInside, f)).ToList();
        foreach (var f in outsideListed.Concat(insideListed)) Console.WriteLine($"  named     {f.File}:{f.Line} {f.Kind} {f.Name}");
        foreach (var f in outside.Except(outsideListed)) Check(false, SkillSentence(f, inside: false));
        foreach (var f in inside.Except(insideListed)) Check(false, SkillSentence(f, inside: true));
        var plantLines = outside.Where(f => ListedIn(SkyWright.TestPlants, f)).ToList();
        int skillNamed = outsideListed.Count - plantLines.Count + insideListed.Count;
        Console.WriteLine("  name scope executable/config inputs outside integration/housecarl; Markdown and module settings require separate review");
        Console.WriteLine("  name observer src/SkyWright.Guards/FenceGuard.cs — defines the forbidden spellings and exact exceptions");
        foreach (var retained in RetainedNames)
            Console.WriteLine($"  retained  {retained.File} [{string.Join(", ", retained.Names)}] — {retained.Why}; {retained.Step}");
        var (oldNames, nameProblems) = ScanNames(repo, SkyWright.Module, RetainedNames);
        foreach (var p in nameProblems) Check(false, p);
        foreach (var f in oldNames.Where(f => !ListedIn(RetainedNames, f)))
            Check(false, $"{f.File}:{f.Line} uses {f.Name}; use the SkyWright name or record this exact external/history/test boundary with its reason.");
        Console.WriteLine(fail == 0
            ? $"\n  fence: holds ({listed.Count} references on the named crossing list; {skillNamed} reads on the named skill lists; "
              + $"{(SkyWright.TestPlants ?? []).Length} test plant ({plantLines.Count} lines), not a read)"
            : $"\n  fence: {fail} failed");
        return fail == 0 ? 0 : 1;
    }

    internal static string SkillSentence(Finding f, bool inside) => inside
        ? $"{f.File}:{f.Line} reads houseCARL's {f.Name} from inside the integration module; that data lives in the module now: read the module's own copy, or name the read with its reason and step in FenceGuard."
        : $"{f.File}:{f.Line} reads the AI-facing evaluation data {f.Name} from outside the integration module; the app and the scan read none of it: take it from SkyWright's data/ or move the reader into the module, or name it with its reason and step in FenceGuard.";

    static bool ListedIn(Crossing[]? list, Finding f) =>
        (list ?? []).Any(c => Same(c.File, f.File) && c.Names.Contains(f.Name, StringComparer.Ordinal));

    /// <summary>Every reference to houseCARL's two skills or plugin/agents: outside the module (less the skill
    /// exemptions), inside it, and every reason the two named lists are unsound.</summary>
    internal static (List<Finding> Outside, List<Finding> Inside, List<string> Problems) ScanSkills(string root, Config cfg)
    {
        var problems = new List<string>();
        var module = Path.Combine(root, cfg.Module);
        var outside = new List<Finding>();
        var inside = new List<Finding>();
        foreach (var e in cfg.SkillExempt ?? [])
        {
            var p = Path.Combine(root, e.Path);
            if (!(e.Path.EndsWith('/') ? Directory.Exists(p) : File.Exists(p)))
                problems.Add($"the skill exemption {e.Path} names nothing in this tree: a moved file would hide behind it");
        }
        void ReadFile(string file, List<Finding> into, bool inside)
        {
            var rel = Norm(Path.GetRelativePath(root, file));
            var kind = Path.GetExtension(file).ToLowerInvariant();
            if (!Read.Contains(kind)) return;
            into.AddRange(SkillsIn(rel, kind, File.ReadAllText(file), inside));
        }
        if (Directory.Exists(module))
            foreach (var file in Walk(root, module))
            {
                var rel = Norm(Path.GetRelativePath(root, file));
                if ((cfg.SkillExempt ?? []).Any(e => e.Path.EndsWith('/') ? rel.StartsWith(e.Path, StringComparison.OrdinalIgnoreCase) : Same(e.Path, rel))) continue;
                ReadFile(file, outside, inside: false);
            }
        if (Directory.Exists(module) && cfg.SkillReadsInside != null)
            foreach (var file in WalkModule(module)) ReadFile(file, inside, inside: true);
        outside = outside.Distinct().ToList();
        inside = inside.Distinct().ToList();
        if ((cfg.TestPlants?.Length ?? 0) > TestPlantsExpected)
            problems.Add($"the test-plant list holds {cfg.TestPlants!.Length} entries and the guard accepts {TestPlantsExpected}: a new plant is a reviewed change to TestPlantsExpected");
        foreach (var (list, found, label) in new[] { (cfg.SkillReadsOutside, outside, "outside"), (cfg.SkillReadsInside, inside, "module"), (cfg.TestPlants, outside, "test plant") })
            foreach (var c in list ?? [])
            {
                if (!File.Exists(Path.Combine(root, c.File))) { problems.Add($"the skill read ({label}) {c.File} names no file: a closed read leaves the list"); continue; }
                foreach (var n in c.Names)
                    if (!found.Any(f => Same(f.File, c.File) && f.Name == n))
                        problems.Add($"the skill read ({label}) {c.File} [{n}] matches nothing: a closed read leaves the list");
            }
        return (outside, inside, problems);
    }

    /// <summary>The module's own files, but its build output and caches.</summary>
    static IEnumerable<string> WalkModule(string module)
    {
        var stack = new Stack<string>();
        stack.Push(module);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            foreach (var f in Directory.EnumerateFiles(dir)) yield return f;
            foreach (var d in Directory.EnumerateDirectories(dir))
                if (!IsNotSource(d)) stack.Push(d);
        }
    }

    static readonly string[] StandardNames = ["HOUSECARL_EVALUATION_PRESENTATION", "HOUSECARL_EVALUATION_BUNDLE"];

    /// <summary>The forms one piece of text holds: a path form, and (for a code literal outside the module) a skill's
    /// bare name. Inside the module only houseCARL's places count: <c>.claude/skills/&lt;skill&gt;</c>, not the module's
    /// own <c>claude-plugin/skills/&lt;skill&gt;</c>.</summary>
    static IEnumerable<string> SkillForms(string s, bool literal, bool inside)
    {
        var t = Regex.Replace(s.Replace('\\', '/'), "/{2,}", "/");
        foreach (var n in SkillNames)
            if (inside
                    ? Regex.IsMatch(t, @"(?<![\w-])\.claude/skills/" + Regex.Escape(n) + @"(?![\w-])", RegexOptions.IgnoreCase)
                    : Regex.IsMatch(t, @"(?<![\w.-])skills/" + Regex.Escape(n) + @"(?![\w-])", RegexOptions.IgnoreCase))
                yield return (inside ? ".claude/skills/" : "skills/") + n;
        if (Regex.IsMatch(t, @"(?<![\w.-])plugin/agents(?![\w-])", RegexOptions.IgnoreCase)) yield return "plugin/agents";
        if (Regex.IsMatch(t, @"(?<![\w.-])plugin/\.claude-plugin(?![\w-])", RegexOptions.IgnoreCase)) yield return "plugin/.claude-plugin";
        foreach (var n in StandardNames)
            if (Regex.IsMatch(t, @"(?<![\w-])" + n + @"(?![\w-])", RegexOptions.IgnoreCase)) yield return n;
        if (literal && !inside)
            foreach (var n in SkillNames)
                if (string.Equals(s.Trim(), n, StringComparison.OrdinalIgnoreCase)) yield return n;
    }

    internal static IEnumerable<Finding> SkillsIn(string rel, string kind, string text, bool inside = false)
    {
        const string Kind = "reads";
        List<(int Line, string Text)>? lits = kind switch
        {
            ".py" => PythonParts(text).Literals,
            ".cs" => CSharpParts(text).Literals,
            _ => null,
        };
        if (lits != null)
        {
            foreach (var (line, s) in lits) foreach (var hit in SkillForms(s, literal: true, inside)) yield return new(rel, line, hit, Kind);
            // the pair rules: a literal "agents" or ".claude-plugin" in a file that also holds a literal "plugin"
            // (Path.Combine pieces, or PLUGIN = root / "plugin" then PLUGIN / "agents"); the finding is on the second
            // piece's line. Inside the module, a skill's bare name in a file that also holds a literal ".claude".
            // "plugin" as its own piece, or as the last piece of a longer literal ("external/houseCARL/plugin")
            if (lits.Any(l => EndsWithPiece(l.Text, "plugin")))
            {
                foreach (var (line, _) in lits.Where(l => l.Text == "agents")) yield return new(rel, line, "plugin + agents", Kind);
                foreach (var (line, _) in lits.Where(l => l.Text == ".claude-plugin")) yield return new(rel, line, "plugin + .claude-plugin", Kind);
            }
            if (inside && lits.Any(l => l.Text == ".claude"))
                foreach (var (line, s) in lits.Where(l => SkillNames.Contains(l.Text.Trim(), StringComparer.OrdinalIgnoreCase)))
                    yield return new(rel, line, ".claude + " + s.Trim(), Kind);
            yield break;
        }
        var lines = text.Split('\n');
        bool script = kind is ".ps1" or ".cmd" or ".bat" or ".sh";
        for (int i = 0; i < lines.Length; i++)
        {
            var t = lines[i].TrimStart();
            if (script && (t.StartsWith('#') || t.StartsWith("::") || t.StartsWith("REM ", StringComparison.OrdinalIgnoreCase))) continue;
            foreach (var hit in SkillForms(lines[i], literal: false, inside)) yield return new(rel, i + 1, hit, Kind);
        }
    }

    /// <summary>Whether a literal is the piece, or ends with it after a separator (/ or \, any number).</summary>
    static bool EndsWithPiece(string text, string piece)
    {
        var t = Regex.Replace(text.Trim().Replace('\\', '/'), "/{2,}", "/").TrimEnd('/');
        return string.Equals(t, piece, StringComparison.OrdinalIgnoreCase) || t.EndsWith("/" + piece, StringComparison.OrdinalIgnoreCase);
    }

    internal static string Sentence(Finding f) =>
        $"{f.File}:{f.Line} refers into integration/housecarl/ ({f.Kind} {f.Name}); move that code into the module, have the module call SkyWright instead, or name the crossing with its reason and step in FenceGuard.";

    static bool Listed(Config cfg, Finding f) =>
        cfg.Crossings.Any(c => Same(c.File, f.File) && c.Names.Contains(f.Name, StringComparer.Ordinal));

    static bool Same(string a, string b) => string.Equals(Norm(a), Norm(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>Every reference outside the module, every reason the configuration itself is unsound, and how many
    /// files were read.</summary>
    internal static (List<Finding> Findings, List<string> Problems, int Read) Scan(string root, Config cfg)
    {
        var problems = new List<string>();
        var module = Path.Combine(root, cfg.Module);
        if (!Directory.Exists(module)) return (new(), new() { $"the module folder {cfg.Module} does not exist" }, 0);
        var names = ModuleNames(module, cfg.Module);
        if (names.Python.Count == 0) problems.Add($"the module folder {cfg.Module} holds no Python module, so the check would match nothing");

        foreach (var e in cfg.Exempt)
        {
            var p = Path.Combine(root, e.Path);
            if (!(e.Path.EndsWith('/') ? Directory.Exists(p) : File.Exists(p)))
                problems.Add($"the exemption {e.Path} names nothing in this tree: a moved file would hide behind it");
        }

        var findings = new List<Finding>();
        int read = 0;
        foreach (var file in Walk(root, module))
        {
            var rel = Norm(Path.GetRelativePath(root, file));
            if (cfg.Exempt.Any(e => e.Path.EndsWith('/') ? rel.StartsWith(e.Path, StringComparison.OrdinalIgnoreCase) : Same(e.Path, rel))) continue;
            var kind = Path.GetExtension(file).ToLowerInvariant();
            if (!Read.Contains(kind)) continue;
            read++;
            findings.AddRange(FindIn(rel, kind, File.ReadAllText(file), names));
        }
        findings = findings.Distinct().ToList();
        foreach (var c in cfg.Crossings)
        {
            if (!File.Exists(Path.Combine(root, c.File))) { problems.Add($"the crossing {c.File} names no file: a closed crossing leaves the list"); continue; }
            foreach (var n in c.Names)
                if (!findings.Any(f => Same(f.File, c.File) && f.Name == n))
                    problems.Add($"the crossing {c.File} [{n}] matches nothing: a closed crossing leaves the list");
        }
        return (findings, problems, read);
    }

    static readonly HashSet<string> Read = [".py", ".cs", ".csproj", ".props", ".targets", ".sln", ".xaml", ".json", ".ps1", ".cmd", ".bat", ".sh"];

    internal sealed record Names(HashSet<string> Python, HashSet<string> Tokens, string ModulePath);

    /// <summary>What a reference into the module can name.</summary>
    static Names ModuleNames(string module, string modulePath)
    {
        var py = new HashSet<string>(StringComparer.Ordinal);
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.EnumerateFiles(module, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(module, f).Split(Path.DirectorySeparatorChar);
            if (rel.Any(p => p is "bin" or "obj" or "__pycache__")) continue;
            var ext = Path.GetExtension(f).ToLowerInvariant();
            if (ext == ".py") { py.Add(Path.GetFileNameWithoutExtension(f)); tokens.Add(Path.GetFileName(f)); }
            else if (ext == ".html") tokens.Add(Path.GetFileName(f));
            else if (ext == ".csproj") tokens.Add(Path.GetFileNameWithoutExtension(f));
        }
        foreach (var d in Directory.EnumerateDirectories(module))
        {
            var n = Path.GetFileName(d);
            if (n is not ("tests" or "bin" or "obj" or "__pycache__")) tokens.Add(n);
        }
        return new Names(py, tokens, Norm(modulePath));
    }

    static IEnumerable<string> Walk(string root, string module)
    {
        var stack = new Stack<string>();
        stack.Push(root);
        var mod = Path.GetFullPath(module).TrimEnd('\\', '/');
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            foreach (var f in Directory.EnumerateFiles(dir)) yield return f;
            foreach (var d in Directory.EnumerateDirectories(dir))
            {
                if (IsNotSource(d)) continue;
                if (string.Equals(Path.GetFullPath(d).TrimEnd('\\', '/'), mod, StringComparison.OrdinalIgnoreCase)) continue;
                stack.Push(d);
            }
        }
    }

    // ---- the reference rule, per kind of file

    internal static IEnumerable<Finding> FindIn(string rel, string kind, string text, Names n)
    {
        switch (kind)
        {
            case ".py":
                var (code, lits, dynamic) = PythonParts(text);
                foreach (var (line, s) in lits) foreach (var hit in InText(s, n)) yield return new(rel, line, hit, "names");
                foreach (var (line, mod) in PythonImports(code).Concat(dynamic)) if (n.Python.Contains(mod)) yield return new(rel, line, "import " + mod, "imports");
                break;
            case ".cs":
                var (csCode, csLits) = CSharpParts(text);
                foreach (var (line, s) in csLits)
                {
                    foreach (var hit in InText(s, n)) yield return new(rel, line, hit, "names");
                    foreach (var (_, mod) in PythonImports(s)) if (n.Python.Contains(mod)) yield return new(rel, line, "import " + mod, "hands python");
                }
                foreach (Match m in Regex.Matches(csCode, @"\bCheckout\.Integration\b"))
                    yield return new(rel, LineOf(csCode, m.Index), "Checkout.Integration", "uses");
                break;
            case ".ps1" or ".cmd" or ".bat" or ".sh":
                var lines = text.Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    var t = lines[i].TrimStart();
                    if (t.StartsWith('#') || t.StartsWith("::") || t.StartsWith("REM ", StringComparison.OrdinalIgnoreCase)) continue;
                    foreach (var hit in InText(lines[i], n)) yield return new(rel, i + 1, hit, "names");
                }
                break;
            default:
                var all = text.Split('\n');
                for (int i = 0; i < all.Length; i++)
                {
                    foreach (var hit in InText(all[i], n)) yield return new(rel, i + 1, hit, "names");
                    // a build file can reach the module through the layout's own properties without naming a file
                    if (kind is ".csproj" or ".props" or ".targets" && Regex.IsMatch(all[i], @"\$\(SkyWrightIntegration\w*\)"))
                        yield return new(rel, i + 1, "$(SkyWrightIntegration)", "uses");
                }
                break;
        }
    }

    /// <summary>The module names one piece of text holds.</summary>
    static IEnumerable<string> InText(string s, Names n)
    {
        // a separator however it is spelled: / or \, and \\ (an escaped backslash in a Python or C# literal) or // as one
        var t = Regex.Replace(s.Replace('\\', '/'), "/{2,}", "/");
        if (t.Contains(n.ModulePath, StringComparison.OrdinalIgnoreCase)) yield return n.ModulePath;
        foreach (var tok in n.Tokens)
            if (Regex.IsMatch(t, @"(?<![\w.-])" + Regex.Escape(tok) + @"(?![\w-])", RegexOptions.IgnoreCase)) yield return tok;
    }

    static int LineOf(string text, int index) { int l = 1; for (int i = 0; i < index && i < text.Length; i++) if (text[i] == '\n') l++; return l; }

    /// <summary>(line, module) of every import in Python code (strings and comments already blanked): at the start of a
    /// line, after a <c>;</c>, or after the colon of a one-line compound statement (<c>try: import x</c>,
    /// <c>if a: import x</c>, <c>else: import x</c>).</summary>
    static IEnumerable<(int, string)> PythonImports(string code)
    {
        foreach (Match m in Regex.Matches(code, @"(?m)(?:^|[;:])[ \t]*import[ \t]+([\w., \t]+)"))
            foreach (var part in m.Groups[1].Value.Split(','))
            {
                var mod = part.Trim().Split(' ', '\t')[0].Split('.')[0];
                if (mod.Length > 0) yield return (LineOf(code, m.Groups[1].Index), mod);
            }
        foreach (Match m in Regex.Matches(code, @"(?m)(?:^|[;:])[ \t]*from[ \t]+(\w+)[\w.]*[ \t]+import\b"))
            yield return (LineOf(code, m.Groups[1].Index), m.Groups[1].Value);
    }

    /// <summary>Python split into code (every string blanked to a marker, comments removed) and its string literals
    /// with their lines; a string that is a statement of its own (a docstring, or any bare string) is left out as prose.
    /// A literal handed straight to <c>import_module(</c> or <c>__import__(</c> is also a dynamic import.</summary>
    internal static (string Code, List<(int Line, string Text)> Literals, List<(int Line, string Module)> Dynamic) PythonParts(string text)
    {
        var code = new StringBuilder();
        var lits = new List<(int, string)>();
        var dynamic = new List<(int, string)>();
        int i = 0, line = 1, n = text.Length;
        bool lineHasCode = false;   // a token other than whitespace before this string on its logical line
        int depth = 0;              // bracket depth: a string inside brackets is never a statement
        while (i < n)
        {
            char c = text[i];
            if (c == '#') { while (i < n && text[i] != '\n') i++; continue; }
            if (c == '\n') { code.Append('\n'); line++; i++; if (depth == 0 && !(code.Length > 1 && code[^2] == '\\')) lineHasCode = false; continue; }
            int p = i;
            while (p < n && "rRbBuUfF".IndexOf(text[p]) >= 0 && p - i < 2) p++;
            if (p < n && (text[p] == '"' || text[p] == '\'') && (p == i || !char.IsLetterOrDigit(i > 0 ? text[i - 1] : ' ')))
            {
                char q = text[p];
                bool triple = p + 2 < n && text[p + 1] == q && text[p + 2] == q;
                bool raw = text.Substring(i, p - i).Contains('r', StringComparison.OrdinalIgnoreCase);
                int start = p + (triple ? 3 : 1), j = start;
                int startLine = line;
                while (j < n)
                {
                    if (!raw && text[j] == '\\') { if (j + 1 < n && text[j + 1] == '\n') line++; j += 2; continue; }
                    if (raw && text[j] == '\\') { j += 2; continue; }
                    if (text[j] == '\n') { if (!triple) break; line++; }
                    if (text[j] == q && (!triple || (j + 2 < n && text[j + 1] == q && text[j + 2] == q))) break;
                    j++;
                }
                var body = text.Substring(start, Math.Max(0, Math.Min(j, n) - start));
                bool statement = !lineHasCode && depth == 0 && IsStatementEnd(text, j + (triple ? 3 : 1));
                if (!statement) lits.Add((startLine, body));
                var before = code.ToString().TrimEnd();
                if (before.EndsWith("import_module(", StringComparison.Ordinal) || before.EndsWith("__import__(", StringComparison.Ordinal))
                    dynamic.Add((startLine, body.Split('.')[0]));
                code.Append("\"\"");
                for (int k = 0; k < body.Count(ch => ch == '\n'); k++) code.Append('\n');
                lineHasCode = true;
                i = Math.Min(n, j + (triple ? 3 : 1));
                continue;
            }
            if (c is '(' or '[' or '{') depth++;
            else if (c is ')' or ']' or '}') depth = Math.Max(0, depth - 1);
            if (!char.IsWhiteSpace(c)) lineHasCode = true;
            code.Append(c);
            i++;
        }
        return (code.ToString(), lits, dynamic);
    }

    /// <summary>Whether only whitespace or a comment follows a string up to the end of its line (a bare string statement).</summary>
    static bool IsStatementEnd(string text, int at)
    {
        for (int k = at; k < text.Length; k++)
        {
            if (text[k] == '\n' || text[k] == '#') return true;
            if (!char.IsWhiteSpace(text[k])) return false;
        }
        return true;
    }

    /// <summary>C# split into code (comments removed, strings blanked) and its string literals with their lines. An
    /// interpolated string's holes are read as code, so a literal inside a hole (<c>$"{Path.Combine(h, "x.py")}"</c>) is a
    /// literal of its own; the string's own text is one literal with each hole marked; a hole's format clause is text.</summary>
    internal static (string Code, List<(int Line, string Text)> Literals) CSharpParts(string text)
    {
        var s = new CsScanner(text);
        s.Code(hole: false);
        return (s.Out.ToString(), s.Lits);
    }

    sealed class CsScanner(string t)
    {
        int i, line = 1;
        readonly int n = t.Length;
        public readonly StringBuilder Out = new();
        public readonly List<(int, string)> Lits = new();

        void NewLine() { Out.Append('\n'); line++; }

        /// <summary>Code up to the end, or, in an interpolation hole, up to and past the hole's closing brace (a format
        /// clause, after a colon outside any bracket, is skipped as text).</summary>
        public void Code(bool hole, int closers = 1)
        {
            int braces = 0, brackets = 0;
            while (i < n)
            {
                char c = t[i];
                if (c == '/' && i + 1 < n && t[i + 1] == '/') { while (i < n && t[i] != '\n') i++; continue; }
                if (c == '/' && i + 1 < n && t[i + 1] == '*')
                {
                    int e = t.IndexOf("*/", i + 2, StringComparison.Ordinal); e = e < 0 ? n : e + 2;
                    for (int k = i; k < e; k++) if (t[k] == '\n') NewLine();
                    i = e; continue;
                }
                int p = i;
                while (p < n && (t[p] == '$' || t[p] == '@') && p - i < 8) p++;
                if (p < n && t[p] == '"' && (p == i || !char.IsLetterOrDigit(i > 0 ? t[i - 1] : ' '))) { String(p); continue; }
                if (c == '\'')
                {
                    int j = i + 1; while (j < n && t[j] != '\'' && t[j] != '\n') j += t[j] == '\\' ? 2 : 1;
                    Out.Append("' '"); i = Math.Min(n, j + 1); continue;
                }
                if (hole)
                {
                    if (c is '(' or '[') brackets++;
                    else if (c is ')' or ']') brackets = Math.Max(0, brackets - 1);
                    else if (c == '{') braces++;
                    else if (c == '}' && braces > 0) braces--;
                    else if (c == '}' || (c == ':' && braces == 0 && brackets == 0))
                    {
                        // the hole ends here; a format clause runs to the closing brace(s)
                        if (c == ':') while (i < n && t[i] != '}') { if (t[i] == '\n') NewLine(); i++; }
                        i = Math.Min(n, i + closers);
                        return;
                    }
                }
                if (c == '\n') NewLine(); else Out.Append(c);
                i++;
            }
        }

        /// <summary>One string literal starting with its prefix at i and its first quote at p.</summary>
        void String(int p)
        {
            var prefix = t.Substring(i, p - i);
            int dollars = prefix.Count(ch => ch == '$');
            bool verbatim = prefix.Contains('@');
            int quotes = 0; while (p + quotes < n && t[p + quotes] == '"') quotes++;
            bool raw = quotes >= 3;
            if (!raw) quotes = 1;
            if (!raw && quotes == 1 && p + 1 < n && t[p + 1] == '"' && !(p + 2 < n && t[p + 2] == '"')) { Lits.Add((line, "")); Out.Append("\"\""); i = p + 2; return; }
            int startLine = line;
            var lit = new StringBuilder();
            int j = p + quotes;
            int open = raw ? Math.Max(1, dollars) : 1;   // braces that open a hole
            while (j < n)
            {
                char c = t[j];
                if (raw && c == '"' && t.AsSpan(j).StartsWith(new string('"', quotes))) { j += quotes; break; }
                if (!raw && c == '"')
                {
                    if (verbatim && j + 1 < n && t[j + 1] == '"') { lit.Append('"'); j += 2; continue; }
                    j++; break;
                }
                if (!raw && !verbatim && c == '\\') { lit.Append(c); if (j + 1 < n) lit.Append(t[j + 1]); j += 2; continue; }
                if (!raw && !verbatim && c == '\n') { j++; NewLine(); break; }
                if (dollars > 0 && c == '{')
                {
                    if (!raw && j + 1 < n && t[j + 1] == '{') { lit.Append('{'); j += 2; continue; }
                    if (!raw || t.AsSpan(j).StartsWith(new string('{', open)))
                    {
                        lit.Append('\u0001');
                        i = j + open;
                        Code(hole: true, closers: open);
                        j = i;
                        continue;
                    }
                }
                if (dollars > 0 && !raw && c == '}' && j + 1 < n && t[j + 1] == '}') { lit.Append('}'); j += 2; continue; }
                if (c == '\n') NewLine();
                lit.Append(c);
                j++;
            }
            Lits.Add((startLine, lit.ToString()));
            Out.Append("\"\"");
            i = Math.Min(n, j);
        }
    }

    // ---- the check's own known answers

    internal static IEnumerable<(bool Ok, string Label)> SelfCheck()
    {
        var root = Path.Combine(Path.GetTempPath(), "sw-fence-selfcheck-" + Guid.NewGuid().ToString("N"));
        try
        {
            void Touch(string rel, string text) { var p = Path.Combine(root, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); }
            Touch("mod/m/tool.py", "import base\nprint(1)\n");
            Touch("mod/m/probe/probe.csproj", "<Project />");
            Touch("app/clean.py", "\"\"\"tool.py is mentioned in a docstring\"\"\"\n# and import tool in a comment\nimport base\nx = 'base.py'\n");
            Touch("app/Clean.cs", "// tool.py in a comment\n/* probe too */ var s = \"base.py\";\n");
            var cfg = new Config("mod/m", [], [], SkillReadsInside: []);
            Touch("app/old-setting.py", "chosen = 'HOUSECARL_RUNCONTROL'\n");
            var (oldNames, _) = ScanNames(root, "mod/m", []);
            yield return (oldNames.Any(f => f.File == "app/old-setting.py" && f.Line == 1 && f.Name == "HOUSECARL_RUNCONTROL"), "a planted old app setting fails through the real source traversal");
            File.Delete(Path.Combine(root, "app/old-setting.py"));
            foreach (var (file, source, name) in new[]
            {
                ("app/old-prefix.py", "key = 'HOUSECARL_' + suffix\n", "HOUSECARL_"),
                ("app/old-path.cs", "var p = @\"C:\\state\\houseCARL\\viewprobe-extract\";\n", "path:C:/state/houseCARL/viewprobe-extract"),
                ("app/old-component.cs", "var p = Path.Combine(local, \"houseCARL\", \"runs\");\n", "path:houseCARL"),
            })
            {
                Touch(file, source);
                var (planted, _) = ScanNames(root, "mod/m", []);
                yield return (planted.Any(f => f.File == file && f.Name == name), "a planted old prefix/path/component fails: " + file);
                File.Delete(Path.Combine(root, file));
            }
            var (cleanNames, _) = ScanNames(root, "mod/m", []);
            yield return (cleanNames.Count == 0, "removing the planted old setting restores the name fence");
            var (f0, p0, _) = Scan(root, cfg);
            yield return (f0.Count == 0 && p0.Count == 0, "a tree whose outside mentions the module only in comments and docstrings, and whose module imports outside code, holds: " + Describe(f0, p0));

            Touch("app/bad.py", "def f():\n    import tool\n");
            var (f1, _, _) = Scan(root, cfg);
            yield return (f1.Any(f => f.File == "app/bad.py" && f.Name == "import tool" && f.Line == 2), "an outside Python import of a module name fails on its line: " + Describe(f1, []));
            File.Delete(Path.Combine(root, "app/bad.py"));

            Touch("app/Bad.cs", "var argv = new[] { \"python\", Path.Combine(h, \"tool.py\") };\n");
            var (f2, _, _) = Scan(root, cfg);
            yield return (f2.Any(f => f.File == "app/Bad.cs" && f.Name == "tool.py"), "an outside C# literal naming a module script fails: " + Describe(f2, []));
            Touch("app/Bad.cs", "var code = \"import sys; import tool; print(1)\";\n");
            var (f2b, _, _) = Scan(root, cfg);
            yield return (f2b.Any(f => f.File == "app/Bad.cs" && f.Name == "import tool"), "an outside C# literal handing python an import of a module name fails: " + Describe(f2b, []));

            // interpolated strings: a literal inside a hole is a literal; the reader keeps its place after the string,
            // through format clauses and nested braces, and in verbatim and raw interpolated strings
            (string Code, string[] Names, string Label)[] interpolated =
            [
                ("var a = $\"{System.IO.Path.Combine(h, \"tool.py\")}\";\n", ["tool.py"], "a literal inside an interpolation hole"),
                ("var a = $\"{x}\"; var b = \"tool.py\";\n", ["tool.py"], "a literal after an interpolated string on the same line"),
                ("var a = $\"{n:0.00} {d:yyyy-MM-dd} {new[] { \"a\" }.Length} {Path.Combine(h, \"tool.py\")}\"; var b = \"probe\";\n", ["tool.py", "probe"], "a hole after format clauses and nested braces, and a literal after the string"),
                ("var a = $@\"{Path.Combine(h, \"tool.py\")}\\x\";\n", ["tool.py"], "a hole in a verbatim interpolated string"),
                ("var a = $\"\"\"{Path.Combine(h, \"tool.py\")}\"\"\";\n", ["tool.py"], "a hole in a raw interpolated string"),
            ];
            foreach (var (code, names, label) in interpolated)
            {
                Touch("app/Bad.cs", code);
                var (fi, _, _) = Scan(root, cfg);
                yield return (names.All(nm => fi.Any(f => f.File == "app/Bad.cs" && f.Name == nm && f.Line == 1)), $"C#: {label} fails: " + Describe(fi, []));
            }

            // an escaped separator spells the module's path as well as a plain one
            Touch("app/Bad.cs", @"var p = ""mod\\m\\y"";" + "\n");
            var (fe, _, _) = Scan(root, cfg);
            yield return (fe.Any(f => f.File == "app/Bad.cs" && f.Name == "mod/m"), "C#: the module's path with escaped backslashes fails: " + Describe(fe, []));
            File.Delete(Path.Combine(root, "app/Bad.cs"));
            Touch("app/bad.py", @"x = ""mod\\m\\y""" + "\n");
            var (fpe, _, _) = Scan(root, cfg);
            yield return (fpe.Any(f => f.File == "app/bad.py" && f.Name == "mod/m"), "Python: the module's path with escaped backslashes fails: " + Describe(fpe, []));

            // an import after the colon of a one-line compound statement
            foreach (var (code, label) in new[] { ("x = 1\ntry: import tool\nexcept ImportError: pass\n", "try: import"),
                                                  ("x = 1\nif True: import tool\n", "if ...: import"),
                                                  ("x = 1\nif x: pass\nelse: from tool import y\n", "else: from ... import") })
            {
                Touch("app/bad.py", code);
                var (fc, _, _) = Scan(root, cfg);
                int want = code.Split('\n').TakeWhile(l => !l.Contains("tool")).Count() + 1;
                yield return (fc.Any(f => f.File == "app/bad.py" && f.Name == "import tool" && f.Line == want), $"Python: {label} on one line fails on its line {want}: " + Describe(fc, []));
            }
            File.Delete(Path.Combine(root, "app/bad.py"));

            Touch("app/app.csproj", "<ItemGroup><ProjectReference Include=\"..\\mod\\m\\probe\\probe.csproj\" /></ItemGroup>");
            var (f3, _, _) = Scan(root, cfg);
            yield return (f3.Any(f => f.File == "app/app.csproj"), "an outside project reference into the module fails: " + Describe(f3, []));
            Touch("app/app.csproj", "<ItemGroup><Compile Include=\"$(SkyWrightIntegrationLayoutRoot)x.cs\" /></ItemGroup>");
            var (f3b, _, _) = Scan(root, cfg);
            yield return (f3b.Any(f => f.File == "app/app.csproj" && f.Name == "$(SkyWrightIntegration)"), "an outside build file using the module's layout properties fails: " + Describe(f3b, []));
            File.Delete(Path.Combine(root, "app/app.csproj"));

            Touch("x.sln", "Project(\"{FAE04EC0}\") = \"probe\", \"mod\\m\\probe\\probe.csproj\", \"{1}\"\n");
            var (f4, _, _) = Scan(root, cfg);
            yield return (f4.Any(f => f.File == "x.sln"), "a solution entry for a module project fails: " + Describe(f4, []));
            File.Delete(Path.Combine(root, "x.sln"));

            var (_, p5, _) = Scan(root, cfg with { Crossings = [new("app/clean.py", ["tool.py"], "fixture", "never")] });
            yield return (p5.Any(p => p.Contains("matches nothing")), "a named crossing that matches nothing fails: " + string.Join("; ", p5));

            var (_, p6, _) = Scan(root, cfg with { Exempt = [new("app/gone.py", "fixture")] });
            yield return (p6.Any(p => p.Contains("app/gone.py names nothing")), "an exemption that names nothing fails: " + string.Join("; ", p6));

            Touch("app/listed.py", "import tool\n");
            var c7 = cfg with { Crossings = [new("app/listed.py", ["import tool"], "fixture", "never")] };
            var (f7, p7, _) = Scan(root, c7);
            yield return (p7.Count == 0 && f7.All(f => Listed(c7, f)) && f7.Count == 1, "a reference on the named list passes and its entry is not stale: " + Describe(f7, p7));
            File.Delete(Path.Combine(root, "app/listed.py"));

            // the second fence: houseCARL's two evaluation skills and plugin/agents
            (string Rel, string Text, string Name, bool Inside, string Label)[] skill =
            [
                ("app/Bad.cs", "var p = \".claude\\\\skills\\\\evaluation-reporting\\\\references\\\\x.json\";\n", "skills/evaluation-reporting", false, "C#: a literal holding a skill's path"),
                ("app/bad.py", "p = root / \".claude\" / \"skills\" / \"world-edit-compatibility\"\n", "world-edit-compatibility", false, "Python: a skill's name as a path piece"),
                ("app/Bad.cs", "var a = Path.Combine(at, \"plugin\", \"agents\");\n", "plugin + agents", false, "C#: \"plugin\" and \"agents\" as pieces on one line"),
                ("app/app.props", "<P>$(Root).claude\\skills\\evaluation-reporting\\x.json</P>\n", "skills/evaluation-reporting", false, "a build file naming a skill's path"),
                ("app/data.json", "{ \"from\": \"external/houseCARL/plugin/agents/model-x.md\" }\n", "plugin/agents", false, "a data file naming plugin/agents"),
                ("mod/m/reader.py", "P = HC / \".claude/skills/evaluation-reporting/references/report-priorities.json\"\n", ".claude/skills/evaluation-reporting", true, "inside the module: a moved file at its old place"),
                ("mod/m/reader.py", "P = TREE / \".claude\" / \"skills\" / \"world-edit-compatibility\"\n", ".claude + world-edit-compatibility", true, "inside the module: houseCARL's place built from pieces"),
                ("mod/m/reader.py", "S = TREE / \"external/houseCARL/standards/HOUSECARL_EVALUATION_PRESENTATION.md\"\n", "HOUSECARL_EVALUATION_PRESENTATION", true, "inside the module: houseCARL's presentation standard"),
                ("mod/m/reader.py", "M = HC / \"plugin\" / \".claude-plugin\" / \"plugin.json\"\n", "plugin + .claude-plugin", true, "inside the module: houseCARL's plugin manifest from pieces"),
                ("mod/m/reader.py", "M = ROOT / \"external/houseCARL/plugin\" / \".claude-plugin\" / \"plugin.json\"\n", "plugin + .claude-plugin", true, "inside the module: houseCARL's plugin manifest, plugin the tail of a longer piece"),
                ("mod/m/Reader.cs", "var p = Path.Combine(root, \"external\\\\houseCARL\\\\plugin\\\\\", \"agents\");\n", "plugin + agents", true, "inside the module: houseCARL's agents, plugin the tail of a backslashed piece"),
                ("app/Bad.cs", "var p = \"docs\\\\HOUSECARL_EVALUATION_BUNDLE.md\";\n", "HOUSECARL_EVALUATION_BUNDLE", false, "C#: the bundle standard's name outside"),
                ("app/bad.py", "p = ROOT / \"integration/housecarl/claude-plugin/skills/evaluation-reporting/SKILL.md\"\n", "skills/evaluation-reporting", false, "Python: the module's own skill from outside"),
            ];
            foreach (var (rel, text, name, inside, label) in skill)
            {
                Touch(rel, text);
                var (so, si, _) = ScanSkills(root, cfg);
                var got = inside ? si : so;
                yield return (got.Any(f => f.File == rel && f.Name == name && f.Line == 1), $"skills: {label} fails: " + Describe(got, []));
                File.Delete(Path.Combine(root, rel));
            }
            Touch("app/registry.json", "{ \"skill\": \"world-edit-compatibility\", \"about\": \"read under the evaluation-reporting skill's rules\" }\n");
            Touch("app/Agents.cs", "var a = \"agents\"; // plugin/agents in a comment\n");
            Touch("app/two.py", "PLUGIN = ROOT / \"plugin\"\nx = 1\nAGENTS = PLUGIN / \"agents\"\n");
            var (sp0, _, _) = ScanSkills(root, cfg);
            yield return (sp0.Any(f => f.File == "app/two.py" && f.Name == "plugin + agents" && f.Line == 3), "skills: Python: \"plugin\" and \"agents\" as pieces on two lines of one file fails on the agents line: " + Describe(sp0, []));
            File.Delete(Path.Combine(root, "app/two.py"));
            Touch("mod/m/own.py", "S = MODULE / \"claude-plugin\" / \"skills\" / \"evaluation-reporting\" / \"SKILL.md\"\nT = MODULE / \"claude-plugin/skills/world-edit-compatibility/SKILL.md\"\n");
            var (_, si1, _) = ScanSkills(root, cfg);
            yield return (si1.Count == 0, "skills: inside the module, its own claude-plugin/skills (a path, or pieces with the bare name) holds: " + Describe(si1, []));
            File.Delete(Path.Combine(root, "mod/m/own.py"));
            var (sh, sih, sph) = ScanSkills(root, cfg);
            yield return (sh.Count == 0 && sih.Count == 0 && sph.Count == 0, "skills: a skill's bare name in data or prose, a lone \"agents\" and a comment hold: " + Describe(sh.Concat(sih).ToList(), sph));
            File.Delete(Path.Combine(root, "app/registry.json"));
            File.Delete(Path.Combine(root, "app/Agents.cs"));
            var (_, _, sp1) = ScanSkills(root, cfg with { SkillReadsOutside = [new("app/clean.py", ["plugin/agents"], "fixture", "never")] });
            yield return (sp1.Any(p => p.Contains("matches nothing")), "skills: a named outside read that matches nothing fails: " + string.Join("; ", sp1));
            var (_, _, sp2) = ScanSkills(root, cfg with { SkillReadsInside = [new("mod/m/tool.py", ["skills/evaluation-reporting"], "fixture", "never")] });
            yield return (sp2.Any(p => p.Contains("matches nothing")), "skills: a named module read that matches nothing fails: " + string.Join("; ", sp2));
            var (_, _, sp3) = ScanSkills(root, cfg with { TestPlants = [new("app/clean.py", ["plugin/agents"], "fixture", "kept")] });
            yield return (sp3.Any(p => p.Contains("test plant") && p.Contains("matches nothing")), "skills: a test plant that plants nothing fails: " + string.Join("; ", sp3));
            var (_, _, sp4) = ScanSkills(root, cfg with { TestPlants = [new("app/a.py", ["plugin/agents"], "fixture", "kept"), new("app/b.py", ["plugin/agents"], "fixture", "kept")] });
            yield return (sp4.Any(p => p.Contains($"accepts {TestPlantsExpected}")), "skills: a second test plant needs a change to the guard: " + string.Join("; ", sp4));
        }
        finally { try { Directory.Delete(root, true); } catch { /* temp cleanup best-effort */ } }
    }

    static string Describe(List<Finding> f, List<string> p) =>
        (f.Count == 0 ? "no findings" : string.Join("; ", f.Select(x => $"{x.File}:{x.Line} {x.Name}"))) + (p.Count > 0 ? " | " + string.Join("; ", p) : "");

    static string Norm(string p) => p.Replace('\\', '/');
}

using SkyWright.Guards;

// SkyWright.Guards <guard> [options]: one guard per run, exit 0 when it passes.
//   harness-suites [--full] [--self-check] [--run-log-check] [--jobs N] [--area app|module|all]
//                                            the Python suites and the probes' self-tests, up to N at once (HarnessSuitesGuard)
//   run-coverage                             every entry point has a row in docs/run-coverage.json (RegistryGuards)
//   tool-index [--write]                     docs/TOOLS.md is what that manifest renders to (RegistryGuards)
//   fence [--self-check]                     nothing outside integration/housecarl/ refers into it (FenceGuard)
//   child-runner                             the engine's child runner on real children and the real clock (ChildRunnerGuard)
//   no-console-windows [--baseline]          no program SkyWright starts opens a console window of its own (NoConsoleWindowGuard)
var guards = new Dictionary<string, Func<string[], int>>(StringComparer.Ordinal)
{
    ["harness-suites"] = HarnessSuitesGuard.RunGuard,
    ["run-coverage"] = RegistryGuards.RunCoverage,
    ["tool-index"] = RegistryGuards.ToolIndex,
    ["fence"] = FenceGuard.RunGuard,
    ["child-runner"] = ChildRunnerGuard.RunGuard,
    ["no-console-windows"] = NoConsoleWindowGuard.RunGuard,
};
if (args.Length == 0 || !guards.TryGetValue(args[0], out var run))
{
    Console.Error.WriteLine($"name a guard to run: {string.Join(", ", guards.Keys)} (for example: SkyWright.Guards harness-suites).");
    return 2;
}
return run(args[1..]);

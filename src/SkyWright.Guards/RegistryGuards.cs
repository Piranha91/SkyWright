using HarnessShared;

namespace SkyWright.Guards;

/// <summary>
/// SkyWright's run-coverage and tool-index guards over its manifest (<see cref="Manifest"/>) and its question index
/// (<see cref="Index"/>). Their rules are SkyWright's own, <see cref="RunCoverageRule"/> and <see cref="ToolIndexRule"/>
/// (taken from houseCARL's generator in decoupling stage 5; until then these guards ran the pinned generator with
/// <c>--root</c>). The manifest took the harness rows from houseCARL's in the split's M3.
/// </summary>
internal static class RegistryGuards
{
    internal const string Manifest = "docs/run-coverage.json";
    internal const string Index = "docs/TOOLS.md";

    /// <summary><c>run-coverage</c>: every owned entry point in the tree has a manifest row, and each row's adapter call,
    /// exemption and metadata hold.</summary>
    public static int RunCoverage(string[] args)
    {
        if (args.Length > 0) { Console.Error.WriteLine("run-coverage takes no options."); return 2; }
        return Checkout() is { } repo ? RunCoverageRule.RunGuard(repo, Manifest) : 1;
    }

    /// <summary><c>tool-index [--write]</c>: the index is what the manifest renders to (checked), or is rewritten.</summary>
    public static int ToolIndex(string[] args)
    {
        if (args is not ([] or ["--write"])) { Console.Error.WriteLine("tool-index takes only --write, to rewrite docs/TOOLS.md."); return 2; }
        return Checkout() is { } repo ? ToolIndexRule.Run(repo, Manifest, Index, write: args.Length == 1) : 1;
    }

    static string? Checkout()
    {
        var repo = CheckoutLayout.FindRoot();
        if (repo is null)
            Console.Error.WriteLine($"no SkyWright checkout ({CheckoutLayout.Marker}) above {AppContext.BaseDirectory}; run the guard from a checkout's build.");
        return repo;
    }
}

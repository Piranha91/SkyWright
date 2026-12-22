using System.Diagnostics;
using HarnessShared;
using SkyWright.Core;
using SkyWright.Engine;
using SkyWright.RunLog;

// npcaccessprobe — the access checks' reader (plan 2026-12-21 interaction access, stage S1).
//
// usage: npcaccessprobe --census --order CANDIDATE.json --instance DIR --profile NAME --game DIR --output DIR
//                       [--primitive-solidity FILE] [--cells A,B]
//   --census   walk the load order, build each interior cell's scene in the combined order and in every baseline its uses
//              have, and write census.json and census.md in --output: the cells that differ and why, uses by kind and
//              evidence class, exclusions by reason, baselines that qualify structurally, unread shapes by reason, shapes by
//              collision layer, shapes whose provider ships a plugin outside the baseline, the differing units per cell, and
//              the time and memory per cell. It measures no reach and gives no verdict.
//   --order    the combined order (a candidate file); without it the profile's own order
//   --primitive-solidity  the measured marker table; without it every box marker is unsettled
//   --cells    only these interior cells (editor ids or FormKeys, comma-separated)
// Reads the instance, the game and the plugins; writes only into --output, which must lie outside the instance and the game.

using var __run = RunLog.BeginProcess("npcaccessprobe", args);
if (args.Length == 0 || args.Length == 1 && args[0] == "--help")
{
    Console.WriteLine("npcaccessprobe --census [--order FILE] --instance DIR --profile NAME --game DIR --output DIR [--primitive-solidity FILE] [--cells A,B]");
    return args.Length == 0 ? 2 : 0;
}
try
{
    var values = new Dictionary<string, string>(StringComparer.Ordinal);
    bool census = false;
    for (int i = 0; i < args.Length; i++)
    {
        string flag = args[i];
        if (flag == "--census") { census = true; continue; }
        if (flag is not ("--instance" or "--profile" or "--game" or "--output" or "--order" or "--primitive-solidity" or "--cells")
            || i + 1 >= args.Length || args[i + 1].StartsWith("--") || !values.TryAdd(flag, args[++i]))
            throw new InvalidDataException($"The option {flag} is missing its value, repeated or unknown; use --help for the supported options.");
    }
    if (!census) throw new InvalidDataException("Only --census is built in this version; add --census to run it.");
    string Need(string key) => values.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v
        : throw new InvalidDataException($"{key} is required; name it explicitly for a census run.");
    string instance = Path.GetFullPath(Need("--instance")), game = Path.GetFullPath(Need("--game")), profile = Need("--profile");
    string output = Path.GetFullPath(Need("--output"));
    var folders = Mo2Instance.Folders(instance);
    var layout = Mo2OutputLayout.Of(instance, profile, game);
    if (OutputFolderPolicy.ReadOnlyWorkRefusal(output, layout) is { } refusal) throw new InvalidDataException(refusal);
    IReadOnlyList<PrimitiveMeasurement>? table = null; string tableHash = "none";
    if (values.TryGetValue("--primitive-solidity", out var tablePath)) (table, tableHash) = PrimitiveSolidity.ReadFile(tablePath);
    HashSet<string>? cells = values.TryGetValue("--cells", out var c)
        ? c.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase) : null;

    string dataDir = Path.Combine(game, "Data");
    var cfg = HarnessOrderCli.Resolve(profile, Path.Combine(folders.ProfilesDir, profile), folders.ModsDir, dataDir, folders.OverwriteDir, game,
                                      values.GetValueOrDefault("--order"), null, null);
    if (cfg.Refused) throw new InvalidDataException(cfg.RefusedReason);
    HarnessOrderCli.Print(cfg);
    using var assets = AssetResolver.Build(folders.OverwriteDir, folders.ModsDir, dataDir, cfg.EnabledMods, cfg.Archives.Archives);
    Directory.CreateDirectory(output);
    var sw = Stopwatch.StartNew();
    var report = AccessCensus.Run(new AccessCensus.Input(cfg.OrderedPaths.ToList(), folders.ModsDir, assets, cfg.Archives.Archives, table, tableHash, cells,
                                                         values.GetValueOrDefault("--order") ?? $"profile {profile}"), Console.WriteLine);
    AccessCensus.Write(output, report);
    Console.WriteLine($"npcaccessprobe: {report.CellsDiffering:N0} of {report.CellsWalked:N0} interior cells differ; {sw.Elapsed.TotalSeconds:0.0} s; peak {report.PeakWorkingSetMb:N0} MB; {Path.Combine(output, "census.md")}");
    return 0;
}
catch (Exception ex) when (ex is not OutOfMemoryException && ex is not StackOverflowException)
{
    Console.Error.WriteLine($"npcaccessprobe could not finish: {ex.Message.TrimEnd('.')}; check the named input and run it again.");
    return 2;
}

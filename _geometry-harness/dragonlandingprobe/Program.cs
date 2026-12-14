using System.Text.Json;
using HarnessShared;
using SkyWright.Core;
using SkyWright.Engine;
using SkyWright.RunLog;

using var run = RunLog.BeginProcess("dragonlandingprobe", args);
if (args.Length == 0 || args.Length == 1 && args[0] == "--help")
{
    Console.WriteLine("""
        dragonlandingprobe --instance DIR --profile NAME --game DIR --output DIR --cache DIR [--order FILE] [--wing-site FORMKEY --roof FORMKEY]
        Catalog dragon landing spots, dragon configurations and winning assets in a load order.
        Checks the ordinary fire dragon at a ground marker against a selected Whiterun shack.
        Defaults to Whiterun marker 10D8C4:Skyrim.esm and the Capital Whiterun shack 00FCDC:SurWR.esp.
        Writes dragon-landings.json and dragon-landings.md in the explicit output folder.
        Fit remains not measured until actor poses, support, motion and approach are validated.
        No plugin, profile, game file or in-game state is changed. Output/cache must be outside the instance and game.
        """);
    return args.Length == 0 ? 2 : 0;
}
try
{
    var values = new Dictionary<string, string>(StringComparer.Ordinal);
    for (int i = 0; i < args.Length; i++)
    {
        string flag = args[i];
        if (flag is not ("--instance" or "--profile" or "--game" or "--output" or "--cache" or "--order" or "--wing-site" or "--roof")
            || i + 1 >= args.Length || args[i + 1].StartsWith("--") || !values.TryAdd(flag, args[++i]))
            throw new InvalidDataException($"The option {flag} is missing, repeated or unknown; use --help for the supported options.");
    }
    string Need(string key) => values.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value
        : throw new InvalidDataException($"{key} is required; choose explicit inputs for this landing check.");
    string instance = Path.GetFullPath(Need("--instance")), game = Path.GetFullPath(Need("--game")), profile = Need("--profile");
    if (Path.GetFileName(profile) != profile || profile is "." or "..") throw new InvalidDataException("The profile must be a name in the chosen instance; choose one of its profiles.");
    var folders = Mo2Instance.Folders(instance);
    string output = Path.GetFullPath(Need("--output")), cache = Path.GetFullPath(Need("--cache"));
    var layout = Mo2OutputLayout.Of(instance, profile, game);
    foreach (string destination in new[] { output, cache })
        if (OutputFolderPolicy.ReadOnlyWorkRefusal(destination, layout) is { } refusal) throw new InvalidDataException(refusal);
    ResolvedConfiguration Resolve() => HarnessOrderCli.Resolve(profile, Path.Combine(folders.ProfilesDir, profile), folders.ModsDir, Path.Combine(game, "Data"),
        folders.OverwriteDir, game, values.GetValueOrDefault("--order"), null, null);
    var cfg = Resolve();
    if (cfg.Refused) throw new InvalidDataException(cfg.RefusedReason);
    HarnessOrderCli.Print(cfg);
    var identity = cfg.Identity("dragon-landing-sites-and-record-defined-dragons", "load-time-records");
    using var resolver = AssetResolver.Build(folders.OverwriteDir, folders.ModsDir, Path.Combine(game, "Data"), cfg.EnabledMods, cfg.Archives.Archives);
    var report = DragonLandingScan.Read(cfg.OrderedPaths, cache, resolver.Capture(), instance, profile,
        JsonSerializer.Serialize(identity), cfg.Limits, Console.WriteLine,
        wingSite: values.GetValueOrDefault("--wing-site", DragonWingRoof.DefaultSite),
        roofReference: values.GetValueOrDefault("--roof", DragonWingRoof.DefaultRoof));
    var after = Resolve();
    if (after.Refused || after.Identity("dragon-landing-sites-and-record-defined-dragons", "load-time-records").Fingerprint != identity.Fingerprint
        || resolver.RefreshIfStale())
        throw new InvalidDataException("The load order or asset providers changed during the check; run it again");
    DragonLandingReportIo.Write(output, report);
    Console.WriteLine($"{report.Sites.Count} landing interactions; {report.Dragons.Count} dragon configurations; {report.PairCount} pairs not measured.");
    Console.WriteLine(report.WingRoof?.Summary);
    Console.WriteLine($"Report: {Path.Combine(output, "dragon-landings.md")}");
    return 0;
}
catch (Exception ex) when (ex is not OutOfMemoryException && ex is not StackOverflowException)
{
    Console.Error.WriteLine($"The landing check could not finish: {ex.Message.TrimEnd('.')}; review the named input and run it again.");
    return 2;
}

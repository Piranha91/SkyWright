// SkyWright.Core has its own PluginUnreadableException; this probe means the harness one (_shared/PluginOpen.cs).
using PluginUnreadableException = HarnessShared.PluginUnreadableException;
using System.Diagnostics;
using System.Text.Json;
using HarnessShared;
using SkyWright.Core;
using SkyWright.RunLog;
using SkyWright.Engine;

// doorprobe — load doors another mod broke on the far side (the geometry.load-door check).
//
// A load door names the door it leads to and the point it puts you at. Two comparisons, both between two mods:
//   the return link     the far door led back with the records the door's mod was made with, and no longer does;
//   the arrival point   it was set for where the far door stood, and another mod stands that door more than 64 u away.
// Both are statements about records. Where the game finally stands the player is not measured.
// LoadDoorRule owns the decisions; DoorScan reads the facts; DoorEmit writes the rows and the coverage.
//
// usage: doorprobe --self-test
//        doorprobe --write-kd-emits DIR        (the self-test, writing KD22's emits and the wording fixture; a test fixture)
//        doorprobe [--order CANDIDATE.json] --emit OUT.json [--base EMIT.json] [--cells A,B] --instance DIR --profile NAME --game DIR
//   --emit     the conflict file: DOOR-PAIR and DOOR-ARRIVAL-POINT rows and the coverage counts; beside it OUT.json.doors.json,
//              every door's facts and both verdicts
//   --base     an earlier emit: each of its rows re-asked under this order (Predicates: Holds, Unmeasured, or Gone)
//   --cells    only the doors in these cells (editor ids or FormKeys): an instrument run
//   --world-read on|off  prepared scoped reads (default) or the whole-order walk they are compared with
//   --world-read-cache DIR  folder for the shared prepared files

using var __run = RunLog.BeginProcess("doorprobe", args);
if (args.Length == 1 && args[0] == "--self-test") return DoorSelfTest.Run();
if (args.Length == 2 && args[0] == "--write-kd-emits") return DoorSelfTest.Run(args[1]);

string Instance = HarnessTarget.Instance, GamePath = HarnessTarget.Game, profileName = HarnessTarget.Profile;
string? orderFile = null, emitPath = null, basePath = null; HashSet<string>? cells = null;
for (int i = 0; i < args.Length; i++)
{
    string a = args[i];
    string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value");
    try
    {
        switch (a)
        {
            case "--instance": Instance = Next(); break;
            case "--game": GamePath = Next(); break;
            case "--profile": profileName = Next(); break;
            case "--order": orderFile = Next(); break;
            case "--emit": emitPath = Next(); break;
            case "--base": basePath = Next(); break;
            case "--world-read-cache": WorldReadSwitch.CacheOption = Next(); break;
            case "--world-read":
                string choice = Next();
                WorldReadSwitch.Option = choice switch { "on" => true, "off" => false, _ => throw new ArgumentException("--world-read needs on or off") };
                break;
            case "--cells": cells = Next().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase); break;
            default: Console.Error.WriteLine($"doorprobe: unknown argument {a}; see the usage at the top of Program.cs."); return 2;
        }
    }
    catch (ArgumentException ex) { Console.Error.WriteLine($"doorprobe: {ex.Message.TrimEnd('.')}."); return 2; }
}
if (emitPath is null) { Console.Error.WriteLine("doorprobe: no --emit OUT.json was given, so the rows would go nowhere; name the file to write."); return 2; }
Instance = HarnessTarget.Require(Instance, "MO2 instance directory", "instance", "--instance");
GamePath = HarnessTarget.Require(GamePath, "game directory", "game", "--game");
profileName = HarnessTarget.Require(profileName, "MO2 profile name", "profile", "--profile");
var mo2Folders = HarnessTarget.Folders(Instance);
string profileDir = Path.Combine(mo2Folders.ProfilesDir, profileName), modsDir = mo2Folders.ModsDir;
string overwriteDir = mo2Folders.OverwriteDir, dataDir = Path.Combine(GamePath, "Data");

ConflictFile? baseFile = null;
if (basePath is not null)
{
    try { baseFile = ConflictIo.Read(basePath); }
    catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException)
    { Console.Error.WriteLine($"doorprobe: the base emit {basePath} could not be read ({ex.Message}); name a doorprobe emit."); return 2; }
}

var sw = Stopwatch.StartNew();
var cfg = HarnessOrderCli.Resolve(profileName, profileDir, modsDir, dataDir, overwriteDir, GamePath, orderFile, null, null);
if (cfg.Refused) { Console.Error.WriteLine(cfg.RefusedReason); return 2; }
HarnessOrderCli.Print(cfg);
var paths = cfg.OrderedPaths.ToList();
if (orderFile is null && OrderMasters.RefusalForProfile(profileDir, modsDir, dataDir, overwriteDir, paths) is { } missingMaster) { Console.Error.WriteLine(missingMaster); return 2; }

DoorResult result;
bool prepared = WorldReadSwitch.On(out var readRefusal);
if (readRefusal is not null) { Console.Error.WriteLine(readRefusal); return 2; }
try
{
    result = DoorScan.Run(new DoorInput(paths, cells, Prepared: prepared));
}
catch (PluginUnreadableException ex) { Console.Error.WriteLine(ex.Message); return 2; }
catch (Exception ex) when (ex is WorldReadException or IOException)
{ Console.Error.WriteLine($"doorprobe: {ex.Message}"); return 2; }
Console.WriteLine($"doorprobe: {result.Population:N0} load doors read; {sw.Elapsed.TotalSeconds:0.0} s");
Console.WriteLine("   the far door leads back:");
foreach (var (why, n) in result.PairCoverage) Console.WriteLine($"   {n,8:N0}  {why}");
Console.WriteLine("   the arrival point fits where the far door stands:");
foreach (var (why, n) in result.ArrivalCoverage) Console.WriteLine($"   {n,8:N0}  {why}");
foreach (var (why, n) in result.SetAside) Console.WriteLine($"   {n,8:N0}  set aside: {why}");
DoorEmit.Write(emitPath, result, baseFile, basePath, Instance, cfg.Identity("load-time", "baseline"));
int rows = result.Rows.Count(r => r.Pair.State != DoorState.NoRow) + result.Rows.Count(r => r.ArrivalPoint.State == DoorState.Reported);
Console.WriteLine($"wrote {rows:N0} row(s) -> {emitPath}; elapsed {sw.Elapsed.TotalSeconds:0.0} s; peak working set {Process.GetCurrentProcess().PeakWorkingSet64 / 1048576:N0} MiB");
return 0;

using System.Diagnostics;
using HarnessShared;
using ViewProbe;
using Xunit;

namespace WorkbenchTests;

/// <summary>RI1-1 (V2-1, Codex Q8): viewprobe's own argument loop and refusal, in the build's own viewprobe, started as the
/// app's runs start it: a checked mod given with no master option at all is refused in its one sentence when a scene is to be
/// drawn; given with an empty master list (known: none), with a master list, or with the masters marked unread, it is not,
/// and viewprobe goes on to look for the cell.
/// Codex Q30 (item 7): the refusal stands where it stood before RI1-1, after the load order is read and the bat files are
/// written: a run that draws no scene (--emit-bats) is not refused, and every earlier refusal keeps its priority and exit code.</summary>
[Trait("tier", "integration")]
public sealed class ViewprobeCheckedArgsTests
{
    static string Viewprobe => CheckoutLayout.ProgramExe(TestBuild.Layout.Root, "viewprobe");
    const string NoCell = "no cell given.";

    /// <summary>viewprobe on <paramref name="world"/>'s instance (profile Default), or on an empty made-up one.</summary>
    static (int Exit, string Err, string Out) Run(TiltedRefWorld? world, params string[] extra)
    {
        var root = Path.Combine(Path.GetTempPath(), "i1c-vp-" + Guid.NewGuid().ToString("N"));
        try
        {
            var inst = world?.Instance ?? Path.Combine(root, "inst");
            var game = world is null ? Path.Combine(root, "game") : Path.GetDirectoryName(world.DataDir)!;
            Directory.CreateDirectory(Path.Combine(inst, "profiles", "Default")); Directory.CreateDirectory(Path.Combine(game, "Data"));
            var psi = new ProcessStartInfo(Viewprobe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            // the options after the caller's, whose first may be the cell (viewprobe reads a cell as its first argument)
            foreach (var a in extra.Concat(new[] { "--instance", inst, "--profile", "Default", "--game", game })) psi.ArgumentList.Add(a);
            psi.Environment["SKYWRIGHT_RUNLOG_DIR"] = Path.Combine(root, "runlog");
            using var p = Process.Start(psi)!;
            var err = p.StandardError.ReadToEndAsync(); var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(120_000)) { p.Kill(true); throw new TimeoutException("viewprobe did not stop within two minutes"); }
            return (p.ExitCode, err.Result.Trim(), output.Result);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    static string LastLine(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";

    /// <summary>A shot list of the made-up world's one cell, in <paramref name="dir"/>.</summary>
    static string Worklist(string dir)
    {
        Directory.CreateDirectory(dir);
        var wl = Path.Combine(dir, "w.worklist.json");
        File.WriteAllText(wl, "{\"Label\":\"q30\",\"Cells\":[{\"Cell\":\"HcWbCell\",\"Shots\":[{\"Label\":\"s\",\"Eye\":[512,-600,200],\"Look\":[512,-256,64]}]}]}");
        return wl;
    }

    [Fact]
    public void RI1_1_viewprobe_refuses_a_checked_mod_given_with_no_master_option_at_all()
    {
        using var world = new TiltedRefWorld();
        var (exit, err, _) = Run(world, "HcWbCell", "--checked", "A.esp");
        Assert.Equal(1, exit);
        Assert.Equal(CheckedScope.MissingMasters, LastLine(err));
    }

    [Theory]
    [InlineData("known: none", new[] { "--checked", "A.esp", "--checked-masters", "" })]
    [InlineData("known", new[] { "--checked", "A.esp", "--checked-masters", "M.esm" })]
    [InlineData("unread", new[] { "--checked", "A.esp", "--checked-masters", "", "--checked-masters-unread" })]
    public void RI1_1_viewprobe_reads_a_known_empty_known_or_unread_master_set_and_goes_on(string what, string[] args)
    {
        // a cell the made-up load order does not hold: past the refusal, viewprobe looks for it and says it is not there
        using var world = new TiltedRefWorld();
        var (exit, err, _) = Run(world, new[] { "HcWbNoSuchCell" }.Concat(args).ToArray());
        Assert.True(LastLine(err) == "cell 'HcWbNoSuchCell' not found in the active load order.", $"the {what} master set: viewprobe exit {exit}: {err}");
        Assert.Equal(1, exit);
    }

    /// <summary>Codex Q30: bat files from a shot list with a checked mod named and no master option were written (exit 0)
    /// before RI1-1 moved the refusal ahead of them; bat files draw no plane, so they are written as before.</summary>
    [Fact]
    public void Q30_1_bat_files_with_a_checked_mod_and_no_master_option_are_written_as_before()
    {
        using var world = new TiltedRefWorld();
        var wl = Worklist(Path.Combine(world.Root, "wl"));
        var outDir = Path.Combine(world.Root, "bats");
        var (exit, err, output) = Run(world, "--worklist", wl, "--emit-bats", outDir, "--checked", "A.esp");
        Assert.True(exit == 0, $"bat files with --checked and no --checked-masters: viewprobe exit {exit}: {err}");
        Assert.True(File.Exists(Path.Combine(outDir, "MANIFEST.md")), $"no MANIFEST.md written: {output}");
        Assert.Equal("coc HcWbCell", File.ReadAllText(Path.Combine(outDir, "bat1.txt")).Trim());
    }

    /// <summary>Codex Q30: with a checked mod and no master option, each refusal that stood before the masters' refusal
    /// keeps its sentence and its exit code (before RI1-1: no cell, a shot list that does not read, a measurement option
    /// without the measurement it needs).</summary>
    [Theory]
    [InlineData("no cell", 1, NoCell, new[] { "--checked", "A.esp" })]
    [InlineData("report only without scalar measurements", 2, "--occlusion-report-only requires", new[] { "HcWbCell", "--occlusion-report-only", "--checked", "A.esp" })]
    [InlineData("a shot list that does not read", 1, "", new[] { "--worklist", "WORKLIST", "--checked", "A.esp" })]
    [InlineData("band counts without the depth measurement", 2, "--occlusion-band-counts requires", new[] { "HcWbCell", "--occlusion-band-counts", "--checked", "A.esp" })]
    public void Q30_1_an_earlier_refusal_keeps_its_place_and_exit_code_beside_a_checked_mod_with_no_master_option(string what, int code, string starts, string[] args)
    {
        var dir = Path.Combine(Path.GetTempPath(), "i1d-vp-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            var bad = Path.Combine(dir, "bad.worklist.json");
            File.WriteAllText(bad, "this is not a shot list");
            var (exit, err, _) = Run(null, args.Select(a => a == "WORKLIST" ? bad : a).ToArray());
            Assert.True(!err.Contains(CheckedScope.MissingMasters, StringComparison.Ordinal) && err.Length > 0, $"{what}: the masters' refusal came first: exit {exit}: {err}");
            Assert.StartsWith(starts, err, StringComparison.Ordinal);
            Assert.Equal(code, exit);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}

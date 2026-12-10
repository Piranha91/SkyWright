using System.Diagnostics;
using HarnessShared;
using ViewProbe;
using Xunit;

namespace WorkbenchTests;

/// <summary>RI1-1 (V2-1, Codex Q8): viewprobe's own argument loop and refusal, in the build's own viewprobe, started as the
/// app's runs start it: a checked mod given with no master option at all is refused in its one sentence; given with an empty
/// master list (known: none), with a master list, or with the masters marked unread, it is not, and viewprobe goes on to its
/// next argument check (no cell is given here, so it stops there, before reading any load order).</summary>
[Trait("tier", "integration")]
public sealed class ViewprobeCheckedArgsTests
{
    static string Viewprobe => CheckoutLayout.ProgramExe(TestBuild.Layout.Root, "viewprobe");
    const string NoCell = "no cell given.";

    static (int Exit, string Err) Run(params string[] extra)
    {
        var root = Path.Combine(Path.GetTempPath(), "i1c-vp-" + Guid.NewGuid().ToString("N"));
        try
        {
            var inst = Path.Combine(root, "inst"); var game = Path.Combine(root, "game");
            Directory.CreateDirectory(Path.Combine(inst, "profiles", "Default")); Directory.CreateDirectory(Path.Combine(game, "Data"));
            var psi = new ProcessStartInfo(Viewprobe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            foreach (var a in new[] { "--instance", inst, "--profile", "Default", "--game", game }.Concat(extra)) psi.ArgumentList.Add(a);
            psi.Environment["SKYWRIGHT_RUNLOG_DIR"] = Path.Combine(root, "runlog");
            using var p = Process.Start(psi)!;
            var err = p.StandardError.ReadToEndAsync(); var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(120_000)) { p.Kill(true); throw new TimeoutException("viewprobe did not stop within two minutes"); }
            return (p.ExitCode, err.Result.Trim());
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void RI1_1_viewprobe_refuses_a_checked_mod_given_with_no_master_option_at_all()
    {
        var (exit, err) = Run("--checked", "A.esp");
        Assert.Equal(1, exit);
        Assert.Equal(CheckedScope.MissingMasters, err);
    }

    [Theory]
    [InlineData("known: none", new[] { "--checked", "A.esp", "--checked-masters", "" })]
    [InlineData("known", new[] { "--checked", "A.esp", "--checked-masters", "M.esm" })]
    [InlineData("unread", new[] { "--checked", "A.esp", "--checked-masters", "", "--checked-masters-unread" })]
    public void RI1_1_viewprobe_reads_a_known_empty_known_or_unread_master_set_and_goes_on(string what, string[] args)
    {
        var (exit, err) = Run(args);
        Assert.True(err.StartsWith(NoCell, StringComparison.Ordinal), $"the {what} master set: viewprobe exit {exit}: {err}");
        Assert.Equal(1, exit);
    }
}

using System.Reflection;
using System.Text.Json;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkyWright.Engine;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Proposal 03 R1, through the real owners: runcontrol writes the population, overlapprobe runs both arms, conflictdiff
/// compares them, and the proof must be of the bytes on disk. Each test changes the patch at one point of the proof (through the
/// proof's own progress lines) and requires the refusal of the check that guards that point. The world is
/// <see cref="TiltedRefWorld"/>, as in H2b.</summary>
[Trait("tier", "integration")]
public sealed class RecheckProofTests
{
    static readonly Vec3 At = new(600f, -256f, 64f);

    sealed class Bed : IDisposable
    {
        public readonly TiltedRefWorld W = new();
        public string Game => Path.GetDirectoryName(W.DataDir)!;
        public string Folder = "", Bundle = "", Work = "";
        public string Patch => Path.Combine(Folder, "WbRe.esp");
        public void Dispose() => W.Dispose();
    }

    static async Task<Bed> Make()
    {
        var b = new Bed();
        var w = b.W;
        File.WriteAllText(Path.Combine(w.Instance, "ModOrganizer.ini"), "[General]\r\ngameName=Skyrim Special Edition\r\ngamePath=@ByteArray(" + b.Game.Replace("\\", "\\\\") + ")\r\nselected_profile=@ByteArray(Default)\r\n");
        Directory.CreateDirectory(Path.Combine(w.Instance, "overwrite"));
        var o = Path.Combine(w.Root, "out");
        using (var lib = HousecarlLibrary.Open(new WriteTarget(w.Instance, "Default", w.DataDir, o), Path.Combine(w.Root, "hcdata"), TestCorpus.Path))
        {
            var said = await lib.CallAsync("housecarl_apply", new Dictionary<string, object?>
            {
                ["ops"] = new[] { new Dictionary<string, object?> { ["formid"] = TiltedRefWorld.Ref.ToString(), ["field_path"] = "Placement.Position", ["value"] = "600,-256,64" } },
                ["patch"] = "WbRe", ["out_path"] = o,
            });
            Assert.False(said.TrimStart().StartsWith("error:"), said);
        }
        b.Folder = Path.Combine(o, "SkyWright - WbRe");
        b.Bundle = Path.Combine(w.Root, "bundle");
        Directory.CreateDirectory(Path.Combine(b.Bundle, "receipts")); Directory.CreateDirectory(Path.Combine(b.Bundle, "candidates"));
        File.WriteAllText(Path.Combine(b.Bundle, "plan.json"), """{"planId":"p","reviewArm":"candidate-01","arms":[{"armId":"candidate-01","kind":"candidate","candidateFile":"candidate-01.json"}]}""");
        File.WriteAllText(Path.Combine(b.Bundle, "candidates", "candidate-01.json"), JsonSerializer.Serialize(new { SchemaVersion = 1, Name = "the profile as it is", BaseProfile = "Default", Plugins = new[] { TiltedRefWorld.Master.FileName.String }, Mods = new[] { "WorldMod" }, Changes = Array.Empty<string>() }));
        File.WriteAllText(Path.Combine(b.Bundle, "receipts", "geometry.object-overlap__candidate-01__arm.json"),
            """{"adapter":{"kind":"ordersweep-probe","exe":"overlapprobe","args":["--order","{order}","--emit","{emit}","--base","{base}"],"populationFlag":"--population","commonFlags":true}}""");
        b.Work = Path.Combine(w.Root, "work", "recheck");
        return b;
    }

    static readonly ConflictRow Row = new("overlap|" + TiltedRefWorld.Ref + "|x", "geometry.object-overlap", "OVERLAP", "HcWbWorld.esm", "HcWbWorld.esm", "",
                                          TiltedRefWorld.Ref.ToString(), null, null, "000802:HcWbWorld.esm", null, null, null, null, "calibrated-inference", null);

    /// <summary>Recheck.RunAll as the app calls it after a write, with <paramref name="say"/> seeing every progress line.</summary>
    static RecheckResult Prove(Bed b, Action<string> say, IReadOnlyList<RequestedEdit>? asked = null, bool batch = false,
        IReadOnlyList<RecheckPairReuse.Receipt>? scanPairs = null)
    {
        var m = typeof(Recheck).GetMethod("RunAll", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
        var args = m.GetParameters().Select(p => p.Name switch
        {
            "bundleDir" => (object?)b.Bundle, "arm" => "candidate-01", "row" => Row, "patchPlugin" => "WbRe.esp", "patchFolder" => b.Folder,
            "instance" => b.W.Instance, "profile" => "Default", "game" => b.Game, "workDir" => b.Work,
            "engine" => RunEngine.OfBuiltIn(TestBuild.Runcontrol), "conflictdiffExe" => TestBuild.Program("conflictdiff"),
            "buildDirs" => Array.Empty<string>(), "localProbesRoot" => TestBuild.Layout.Root, "say" => say,
            "disabled" => null, "moved" => null, "ct" => CancellationToken.None, "routeAt" => null, "armReported" => null,
            "batch" => batch, "asked" => asked, "pairReuse" => null, "scanPairs" => scanPairs,
            _ => throw new Xunit.Sdk.XunitException($"Recheck.RunAll has a parameter {p.Name} this test does not know"),
        }).ToArray();
        try { return (RecheckResult)m.Invoke(null, args)!; }
        catch (TargetInvocationException ex) when (ex.InnerException is { } ie) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(ie); throw; }
    }

    /// <summary>Rewrite the patch in place with the reference at another place: same plugin, other bytes.</summary>
    static void Tamper(Bed b)
    {
        SkyrimMod copy;
        using (var read = SkyrimMod.CreateFromBinaryOverlay(b.Patch, SkyrimRelease.SkyrimSE)) copy = (SkyrimMod)read.DeepCopy();
        foreach (var r in copy.EnumerateMajorRecords<PlacedObject>()) r.Placement!.Position = new P3Float(777, -256, 64);
        using var master = SkyrimMod.CreateFromBinaryOverlay(Path.Combine(b.W.Instance, "mods", "WorldMod", TiltedRefWorld.Master.FileName.String), SkyrimRelease.SkyrimSE);
        copy.BeginWrite.ToPath(b.Patch).WithLoadOrder(new ISkyrimModGetter[] { master }).Write();
    }

    static readonly RequestedEdit Staged = new(TiltedRefWorld.Ref.ToString(), TiltedRefWorld.Pos, At, TiltedRefWorld.Rot, false);

    [Fact]
    public async Task Original_scan_answers_reach_the_first_proof_without_reusing_its_findings()
    {
        using var b = await Make();
        var scan = Path.Combine(b.W.Root, "original-scan.json");
        var pairs = Path.Combine(b.W.Root, "original-scan" + PairResultCache.FileSuffix);
        var exe = TestBuild.Program("overlapprobe");
        var (exit, said) = Recheck.Run(exe, new[] { "--order", Path.Combine(b.Bundle, "candidates", "candidate-01.json"),
            "--emit", scan, "--instance", b.W.Instance, "--profile", "Default", "--game", b.Game, "--pair-cache-write", pairs }, scan + ".log");
        Assert.True(exit == 0, said); Assert.True(File.Exists(pairs));
        Directory.CreateDirectory(b.Work);
        var digest = RunEngine.OfBuiltIn(TestBuild.Runcontrol).PackageDigest(Path.GetDirectoryName(exe)!, b.Work)!;
        var frozen = new RecheckPairReuse.Receipt(digest, pairs, RecheckDelta.Sha256Of(pairs), new FileInfo(pairs).Length);
        var cached = Prove(b, _ => { }, asked: new[] { Staged }, scanPairs: new[] { frozen });
        var log = File.ReadAllText(Path.Combine(b.Work, "unpatched.log"));
        Assert.Contains("--pair-cache-read", log); Assert.Contains(pairs, log);
        var first = RecheckSnapshot.Emit(Path.Combine(b.Work, "unpatched.json"));
        var second = RecheckSnapshot.Emit(Path.Combine(b.Work, "patched.json"));
        b.Work += "-comparison";
        var full = Prove(b, _ => { }, asked: new[] { Staged });
        Assert.Equal(full.Row, cached.Row); Assert.Equal(full.New, cached.New);
        Assert.Equal(JsonSerializer.Serialize(full.Coverage), JsonSerializer.Serialize(cached.Coverage));
        Assert.Equal(JsonSerializer.Serialize(first.Conflicts), JsonSerializer.Serialize(RecheckSnapshot.Emit(Path.Combine(b.Work, "unpatched.json")).Conflicts));
        Assert.Equal(JsonSerializer.Serialize(second.Conflicts), JsonSerializer.Serialize(RecheckSnapshot.Emit(Path.Combine(b.Work, "patched.json")).Conflicts));
        Assert.Equal(2, cached.Coverage!.Measured); Assert.Equal(0, cached.Coverage.Reused);
    }

    [Fact]
    public async Task A_proof_reads_the_patch_back_binds_both_runs_to_its_bytes_and_writes_its_receipt()
    {
        using var b = await Make();
        var r = Prove(b, _ => { }, asked: new[] { Staged });
        var d = Assert.IsType<PatchDelta>(r.Delta);
        Assert.Equal(PatchClass.Moves, d.Class);
        var moved = Assert.Single(d.Refs);
        Assert.Equal(PatchChange.Moved, moved.Kind);
        Assert.Equal(TiltedRefWorld.Pos, moved.WinnerPosition);
        Assert.Equal(At, moved.Position);
        Assert.Equal(RecheckDelta.Sha256Of(b.Patch), d.Sha256);
        var patched = RecheckSnapshot.Emit(Path.Combine(b.Work, "patched.json"));
        Assert.Equal(d.Sha256, patched.Configuration!.Plugins[^1].Sha256, ignoreCase: true);
        using var receipt = JsonDocument.Parse(File.ReadAllText(Assert.IsType<string>(r.Receipt)));
        Assert.Equal(RecheckSnapshot.ReceiptSchema, receipt.RootElement.GetProperty("schema").GetString());
        Assert.Equal(d.Sha256, receipt.RootElement.GetProperty("patch").GetProperty("sha256").GetString());
        var arms = receipt.RootElement.GetProperty("arms").EnumerateArray().ToList();
        Assert.Equal(2, arms.Count);
        foreach (var a in arms)
            Assert.Equal(RecheckDelta.Sha256Of(a.GetProperty("Emit").GetString()!), a.GetProperty("EmitSha256").GetString());
        Assert.Equal(2, r.Coverage!.Measured);
        Assert.Equal(0, r.Coverage.Reused);
        Assert.Equal(2, Directory.GetFiles(b.Work, "pairs-*.jsonl.gz").Length);
        Assert.DoesNotContain("--pair-cache-read", File.ReadAllText(Path.Combine(b.Work, "unpatched.log")));
        Assert.Contains("--pair-cache-read", File.ReadAllText(Path.Combine(b.Work, "patched.log")));
    }

    [Fact]
    public async Task Changed_pair_answers_after_the_patched_run_refuse_the_proof()
    {
        using var b = await Make();
        string? baseline = null;
        var ex = Assert.Throws<InvalidOperationException>(() => Prove(b, line =>
        {
            if (line.StartsWith("overlapprobe unpatched:")) baseline = Assert.Single(Directory.GetFiles(b.Work, "pairs-*.jsonl.gz"));
            if (line.StartsWith("overlapprobe patched:")) File.AppendAllText(Assert.IsType<string>(baseline), "changed");
        }, asked: new[] { Staged }));
        Assert.Contains("geometry answers changed", ex.Message);
        Assert.False(File.Exists(Path.Combine(b.Work, "proof-receipt.json")));
    }

    /// <summary>The patch changed after runcontrol wrote the population and before the patched run: the population names other
    /// bytes, and overlapprobe (the population's owner) refuses the run before the proof's own binding is reached. The proof's
    /// second guard for that case (<see cref="RecheckSnapshot.Unbound"/> on the population's hash) is tested in RecheckSnapshotTests.</summary>
    [Fact]
    public async Task A_patch_changed_after_its_population_is_written_is_refused()
    {
        using var b = await Make();
        bool done = false;
        var ex = Assert.Throws<InvalidOperationException>(() => Prove(b, s => { if (!done && s.StartsWith("overlapprobe unpatched:")) { Tamper(b); done = true; } }));
        Assert.True(done);
        Assert.Contains("overlapprobe patched exited 2 without an emit", ex.Message);
    }

    /// <summary>The patch changed after the patched run and before it was read back: the run measured other bytes.</summary>
    [Fact]
    public async Task A_patch_changed_after_its_patched_run_is_refused()
    {
        using var b = await Make();
        bool done = false;
        var ex = Assert.Throws<InvalidOperationException>(() => Prove(b, s => { if (!done && s.StartsWith("overlapprobe patched:")) { Tamper(b); done = true; } }));
        Assert.True(done);
        Assert.Contains("the patched overlapprobe run measured WbRe.esp with content", ex.Message);
    }

    /// <summary>The patch changed after it was read back and before the proof's end.</summary>
    [Fact]
    public async Task A_patch_changed_before_the_proof_ends_is_refused()
    {
        using var b = await Make();
        bool done = false;
        var ex = Assert.Throws<InvalidOperationException>(() => Prove(b, s => { if (!done && s.StartsWith("the patch read back:")) { Tamper(b); done = true; } }));
        Assert.True(done);
        Assert.Contains("changed while it was proved", ex.Message);
    }

    [Fact]
    public async Task A_patch_that_is_not_the_staged_change_is_refused()
    {
        using var b = await Make();
        var ex = Assert.Throws<InvalidOperationException>(() => Prove(b, _ => { }, asked: new[] { Staged with { At = new Vec3(650f, -256f, 64f) } }));
        Assert.Contains("is not the change that was staged", ex.Message);
        Assert.Contains("written at 600", ex.Message);
    }

    /// <summary>R2: a proof asked about one object judges every object the patch moves; here the patch moves only the world's
    /// reference, which the proof was not asked about, and the arms read by object name it.</summary>
    [Fact]
    public async Task A_proof_judges_an_object_the_patch_moves_beyond_what_it_was_asked_about()
    {
        using var b = await Make();
        var said = new List<string>();
        var m = typeof(Recheck).GetMethod("RunAll", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
        var other = "000999:HcWbWorld.esm";
        var args = m.GetParameters().Select(p => p.Name switch
        {
            "bundleDir" => (object?)b.Bundle, "arm" => "candidate-01", "row" => Row, "patchPlugin" => "WbRe.esp", "patchFolder" => b.Folder,
            "instance" => b.W.Instance, "profile" => "Default", "game" => b.Game, "workDir" => b.Work,
            "engine" => RunEngine.OfBuiltIn(TestBuild.Runcontrol), "conflictdiffExe" => TestBuild.Program("conflictdiff"),
            "buildDirs" => Array.Empty<string>(), "localProbesRoot" => TestBuild.Layout.Root, "say" => (Action<string>)said.Add,
            "disabled" => null, "moved" => new[] { other }, "ct" => CancellationToken.None, "routeAt" => null, "armReported" => null,
            "batch" => false, "asked" => null, "pairReuse" => null, "scanPairs" => null,
            _ => throw new Xunit.Sdk.XunitException($"Recheck.RunAll has a parameter {p.Name} this test does not know"),
        }).ToArray();
        RecheckResult r;
        try { r = (RecheckResult)m.Invoke(null, args)!; }
        catch (TargetInvocationException ex) when (ex.InnerException is { } ie) { throw new Xunit.Sdk.XunitException(ie.Message); }
        Assert.Equal($"{other}, {TiltedRefWorld.Ref}", r.Nudged);
        Assert.Contains(said, s => s.StartsWith($"the patch also moves {TiltedRefWorld.Ref}"));
    }

    /// <summary>R3: an Abort stops the running probe and the proof leaves no receipt: an unfinished proof is never read as one.</summary>
    [Fact]
    public async Task A_cancelled_proof_leaves_no_receipt()
    {
        using var b = await Make();
        using var stop = new CancellationTokenSource();
        var m = typeof(Recheck).GetMethod("RunAll", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
        var args = m.GetParameters().Select(p => p.Name switch
        {
            "bundleDir" => (object?)b.Bundle, "arm" => "candidate-01", "row" => Row, "patchPlugin" => "WbRe.esp", "patchFolder" => b.Folder,
            "instance" => b.W.Instance, "profile" => "Default", "game" => b.Game, "workDir" => b.Work,
            "engine" => RunEngine.OfBuiltIn(TestBuild.Runcontrol), "conflictdiffExe" => TestBuild.Program("conflictdiff"),
            "buildDirs" => Array.Empty<string>(), "localProbesRoot" => TestBuild.Layout.Root,
            "say" => (Action<string>)(s => { if (s.StartsWith("overlapprobe unpatched:")) stop.Cancel(); }),
            "disabled" => null, "moved" => null, "ct" => stop.Token, "routeAt" => null, "armReported" => null, "batch" => false, "asked" => new[] { Staged }, "pairReuse" => null, "scanPairs" => null,
            _ => throw new Xunit.Sdk.XunitException($"Recheck.RunAll has a parameter {p.Name} this test does not know"),
        }).ToArray();
        var ex = Assert.Throws<TargetInvocationException>(() => m.Invoke(null, args));
        Assert.IsAssignableFrom<OperationCanceledException>(ex.InnerException);
        Assert.True(stop.IsCancellationRequested);
        Assert.False(File.Exists(Path.Combine(b.Work, "proof-receipt.json")), "a cancelled proof wrote a receipt");
        Assert.False(File.Exists(Path.Combine(b.Work, "patched.json")), "the patched run ran after the Abort");
    }

    /// <summary>R4: a batch proof asked for exactly the edits its trial patch holds runs to its end, bound to the patch.</summary>
    [Fact]
    public async Task A_batch_proof_of_exactly_its_edits_runs_bound_to_the_patch()
    {
        using var b = await Make();
        var r = Prove(b, _ => { }, asked: new[] { Staged }, batch: true);
        Assert.Equal(PatchClass.Moves, r.Delta!.Class);
        Assert.True(File.Exists(r.Receipt));
    }

    /// <summary>A batch's trial patch is written from its edits alone, so a reference it changes beyond them is a refusal, not an enlargement.</summary>
    [Fact]
    public async Task A_batch_patch_changing_a_reference_beyond_its_edits_is_refused()
    {
        using var b = await Make();
        var ex = Assert.Throws<InvalidOperationException>(() => Prove(b, _ => { }, asked: Array.Empty<RequestedEdit>(), batch: true));
        Assert.Contains("also changes " + TiltedRefWorld.Ref, ex.Message);
    }
}

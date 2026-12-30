using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using HarnessShared;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>A real schema-2 bundle made by the controller itself (tests/fixtures/evalreport/make_report_fixtures.py, case
/// R3: plan, run, finalize, bundle over the fixture engine), generated once per test run into a temp folder. Like the
/// real bundles, it holds each sweep emit twice: the receipt's evidence copy under <c>evidence/</c> and the sweep copy at
/// the bundle root under the same relative path.</summary>
public sealed class R3Bundle : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "hc-wb-bundle-" + Guid.NewGuid().ToString("N"));
    public string Bundle { get; }
    public static string Checkout()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, HarnessShared.CheckoutLayout.Marker))) d = d.Parent;
        Assert.NotNull(d);
        return d!.FullName;
    }
    public static string Runcontrol => Environment.GetEnvironmentVariable("WB_RUNCONTROL") is { Length: > 0 } e ? e
        : TestBuild.Runcontrol;

    public R3Bundle()
    {
        var gen = Path.Combine(Checkout(), "_geometry-harness", "tests", "fixtures", "evalreport", "make_report_fixtures.py");
        var psi = new ProcessStartInfo("python") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add(gen); psi.ArgumentList.Add("--out"); psi.ArgumentList.Add(Root); psi.ArgumentList.Add("--only"); psi.ArgumentList.Add("R3");
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"the fixture generator failed ({p.ExitCode}): {o.Result}{e.Result}");
        using var idx = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "index.json")));
        var b = idx.RootElement.GetProperty("R3-many-findings-long-names").GetProperty("bundle").GetString()!;
        Bundle = Path.IsPathRooted(b) ? b : Path.GetFullPath(Path.Combine(Root, "..", b));
        if (!Directory.Exists(Bundle)) Bundle = Path.Combine(Root, "runs", "R3-many-findings-long-names", "bundle");
        Assert.True(File.Exists(Path.Combine(Bundle, "manifest.json")), $"no bundle at {Bundle}");
    }

    /// <summary>A fresh copy of the bundle to damage.</summary>
    public string Copy()
    {
        var dst = Path.Combine(Root, "copy-" + Guid.NewGuid().ToString("N")[..8]);
        foreach (var f in Directory.EnumerateFiles(Bundle, "*", SearchOption.AllDirectories))
        {
            var t = Path.Combine(dst, Path.GetRelativePath(Bundle, f));
            Directory.CreateDirectory(Path.GetDirectoryName(t)!);
            File.Copy(f, t);
        }
        return dst;
    }

    public void Dispose() { try { Directory.Delete(Root, true); } catch { } }
}

/// <summary>Stage-3 review H1: every file a receipt names is read from the path the controller's verify-bundle resolved
/// and checked, never from a second guess, and a bundle that does not verify is refused.</summary>
[Trait("tier", "integration")]
public class BundleTests : IClassFixture<R3Bundle>
{
    const string Overlap = "sweep/inv-0001/overlapprobe/baseline.json";
    readonly R3Bundle _b;
    public BundleTests(R3Bundle b) => _b = b;

    [Fact]
    public void Pair_answers_use_verified_evidence_paths_and_freeze_the_receipt_hash()
    {
        var dir = _b.Copy(); var verify = Path.Combine(dir + "-work", "verify.json");
        var said = BundleConflicts.Verify(dir, verify, RunEngine.OfBuiltIn(R3Bundle.Runcontrol));
        var first = BundleConflicts.Read(dir, "baseline", verify, said);
        var pair = Assert.Single(first.PairResults);
        var rel = Path.GetRelativePath(Path.Combine(dir, "evidence"), pair.Path);
        Assert.False(rel.StartsWith(".."));
        // The fixture's real sweep sidecar has passed receipt/manifest verification. Damage only the parallel
        // sweep copy after that verdict: the reader must still use the evidence copy the verifier resolved.
        File.WriteAllText(Path.Combine(dir, rel), "decoy");
        Assert.Equal(pair, Assert.Single(BundleConflicts.Read(dir, "baseline", verify, said).PairResults));
        Assert.Equal(Sha(pair.Path), pair.Sha256);
        Assert.Equal(Recheck.BundleDigest(dir, "overlapprobe"), pair.Package);
        File.WriteAllText(pair.Path, "CHANGED pair answers!");
        Assert.False(new RecheckPairReuse().Offer(pair));
        Assert.Throws<InvalidOperationException>(() => BundleConflicts.Read(dir, "baseline", verify, said));
    }

    static string Sha(string p) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))).ToLowerInvariant();

    /// <summary>Put a different file of the same name at the bundle root (the wrong root for a receipt's output) and
    /// record its hash in the manifest, so the bundle still verifies.</summary>
    static void PlantDecoy(string dir)
    {
        var decoy = new ConflictFile("overlapprobe", "decoy", "2026-11-14T00:00:00Z", new[]
        {
            new Conflict("OVERLAP", "Decoy.esp", "DecoyToo.esp", "a decoy row at the wrong root",
                new[] { new ConflictRecord("000D0C:Decoy.esp", "placed-ref", null, PhysicalState.Holds) },
                new[] { new ConflictRecord("000D0D:Decoy.esp", "placed-ref", null) }),
        }, Array.Empty<CoverageLine>());
        var path = Path.Combine(dir, Overlap.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(path), "the fixture has no sweep copy at the bundle root to replace");
        ConflictIo.Write(path, decoy);
        var mpath = Path.Combine(dir, "manifest.json");
        var m = JsonNode.Parse(File.ReadAllText(mpath))!;
        int n = 0;
        foreach (var row in m["evidence"]!.AsArray())
            if ((string?)row!["path"] == Overlap) { row["sha256"] = Sha(path); if (row["bytes"] is not null) row["bytes"] = new FileInfo(path).Length; n++; }
        Assert.Equal(1, n);
        File.WriteAllText(mpath, m.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    [Fact]
    public void Rows_come_from_the_receipts_evidence_copy_and_a_same_named_decoy_at_the_bundle_root_is_not_read()
    {
        var dir = _b.Copy();
        PlantDecoy(dir);
        var work = Path.Combine(dir + "-work");
        BundleConflicts? got = null;
        var ex = Record.Exception(() => got = BundleConflicts.Open(dir, "baseline", Path.Combine(work, "verify.json"), RunEngine.OfBuiltIn(R3Bundle.Runcontrol)));
        Assert.True(ex is null, "the bundle with a decoy at the wrong root was refused: " + ex?.Message);
        Assert.DoesNotContain(got!.Rows, r => r.A == "Decoy.esp" || r.B == "Decoy.esp");
        var emit = got.EmitsRead.Single(e => e.Receipt == "geometry.object-overlap__baseline__arm");
        Assert.Equal("evidence/" + Overlap, emit.Path);
        // Every row of the evidence copy, as conflictdiff keys rows, and nothing else from that check.
        var real = ConflictIo.Read(Path.Combine(dir, "evidence", Overlap.Replace('/', Path.DirectorySeparatorChar)));
        var want = real.Conflicts.SelectMany(c => c.Necessary.Select(r => ConflictIo.RowIdentity(c.Kind, r.FormKey,
            c.Alternative is { Count: > 0 } a ? a[0].FormKey : null, c.A, c.Alternative is { Count: > 0 } a2 ? a2[0].Triangle : null))).Distinct().OrderBy(x => x).ToList();
        var have = got.Rows.Where(r => r.CheckId == "geometry.object-overlap").Select(r => r.Identity).OrderBy(x => x).ToList();
        Assert.Equal(want, have);
    }

    [Fact]
    public void A_bundle_without_a_file_it_must_have_is_refused_by_that_files_name()
    {
        var dir = _b.Copy();
        using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "manifest.json")));
        var gone = manifest.RootElement.GetProperty("required").EnumerateArray().Select(x => x.GetString()!).Last(x => File.Exists(Path.Combine(dir, x)));
        File.Delete(Path.Combine(dir, gone));
        var ex = Assert.ThrowsAny<Exception>(() => BundleConflicts.Open(dir, "baseline", Path.Combine(dir + "-work", "verify.json"), RunEngine.OfBuiltIn(R3Bundle.Runcontrol)));
        Assert.Contains($"does not verify ({gone}: ", ex.Message);
    }

    [Fact]
    public void A_bundle_with_one_byte_changed_in_an_emit_is_refused_in_one_sentence()
    {
        var dir = _b.Copy();
        var p = Path.Combine(dir, "evidence", Overlap.Replace('/', Path.DirectorySeparatorChar));
        var bytes = File.ReadAllBytes(p);
        int i = Array.IndexOf(bytes, (byte)'O');            // the first letter of an "OVERLAP" kind: still valid JSON
        Assert.True(i >= 0);
        bytes[i] = (byte)'Q';
        File.WriteAllBytes(p, bytes);
        var ex = Assert.ThrowsAny<Exception>(() => BundleConflicts.Open(dir, "baseline", Path.Combine(dir + "-work", "verify.json"), RunEngine.OfBuiltIn(R3Bundle.Runcontrol)));
        Assert.Contains("does not verify", ex.Message);
        Assert.Contains(Overlap, ex.Message);
        Assert.DoesNotContain('\n', ex.Message.Trim());
    }

    [Fact]
    public void A_receipt_output_the_verdict_does_not_resolve_is_refused_not_guessed()
    {
        var dir = _b.Copy();
        var v = Path.Combine(dir + "-work", "verify.json");
        var said = BundleConflicts.Verify(dir, v, RunEngine.OfBuiltIn(R3Bundle.Runcontrol));
        var doc = JsonNode.Parse(File.ReadAllText(v))!;
        var outs = doc["receiptOutputs"]!.AsArray();
        var drop = outs.Where(o => (string?)o!["receipt"] == "geometry.object-overlap__baseline__arm").ToList();
        Assert.NotEmpty(drop);
        foreach (var o in drop) outs.Remove(o);
        File.WriteAllText(v, doc.ToJsonString());
        var ex = Assert.ThrowsAny<Exception>(() => BundleConflicts.Read(dir, "baseline", v, said));
        Assert.Contains("did not resolve", ex.Message);
    }

    /// <summary>Stage-3 review L-1: ranking key 4 on a candidate arm. The arm's overlap differential is made to name one
    /// row as new; that row must read "new on this arm" and rank above every row that ties with it on keys 1-3, including
    /// the ones its identity sorts after. The receipt is bound into the ledger, so an edited receipt cannot verify: the
    /// bundle is verified first and the edit made after, so this tests the reader and the ranking, not verify-bundle.</summary>
    [Fact]
    public void On_a_candidate_arm_a_row_the_differential_names_new_ranks_above_its_equals_on_keys_one_to_three()
    {
        const string Arm = "candidate-01-reorder";
        const string Diff = "receipts/geometry.object-overlap__" + Arm + "__diff.json";
        var dir = _b.Copy();
        var sevPath = Path.Combine(dir + "-work", "severity.json");
        Directory.CreateDirectory(Path.GetDirectoryName(sevPath)!);
        File.WriteAllText(sevPath, """{ "unread": 25, "default": 25, "weights": { "*": { } } }""");
        var sev = SeverityTable.Load(sevPath);

        var v = Path.Combine(dir + "-work", "verify.json");
        var said = BundleConflicts.Verify(dir, v, RunEngine.OfBuiltIn(R3Bundle.Runcontrol));
        var first = BundleConflicts.Read(dir, Arm, v, said);
        var r0 = ConflictRanking.Rank(first.Rows, sev).Where(r => r.Row.CheckId == "geometry.object-overlap").ToList();
        Assert.All(r0, r => Assert.Equal("not new", r.NewLabel));
        // The largest group that ties on keys 1-3; its last row by identity is the one made new.
        var group = r0.GroupBy(r => (r.InvolvesTarget, r.PhysicalGrade, r.EvidenceGrade)).OrderByDescending(g => g.Count()).First().ToList();
        Assert.True(group.Count >= 2, "the fixture has no two overlap rows that tie on keys 1-3");
        var chosen = group.OrderBy(r => r.Row.Identity, StringComparer.Ordinal).Last().Row.Identity;

        var p = Path.Combine(dir, Diff.Replace('/', Path.DirectorySeparatorChar));
        var d = JsonNode.Parse(File.ReadAllText(p))!;
        var created = d["orderEvaluation"]!["created"]!;
        created["created"] = 1; created["newDefect"] = 1;
        created["newExamples"] = new JsonArray(chosen);
        File.WriteAllText(p, d.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        var second = BundleConflicts.Read(dir, Arm, v, said);
        // W1d (Codex Q19): where a row was found is read from the verified baseline emit, which holds this row: a differential
        // naming it new does not make it new. Ranking key 4 is then shown on the row as the reader would stamp one found only
        // on the arm.
        Assert.False(second.Rows.Single(r => r.Identity == chosen).NewOnArm);
        var rows2 = second.Rows.Select(r => r.Identity == chosen ? r with { NewOnArm = true } : r).ToList();
        var r1 = ConflictRanking.Rank(rows2, sev).Where(r => r.Row.CheckId == "geometry.object-overlap").ToList();
        var hit = r1.Single(r => r.Row.Identity == chosen);
        Assert.Equal("new on this arm", hit.NewLabel);
        // its equals before it was new: RB3-1, a row new with the mod is the mod's (ScanScope.About), so key 1 may now set it apart too
        var was = group.Select(r => r.Row.Identity).ToHashSet(StringComparer.Ordinal);
        var ties = r1.Where(r => r.Row.Identity != chosen && was.Contains(r.Row.Identity)).ToList();
        Assert.NotEmpty(ties);
        Assert.All(ties, t => Assert.True(hit.Rank < t.Rank, $"the new row ranks {hit.Rank}, after {t.Row.Identity} at {t.Rank}"));
        Assert.All(ties, t => Assert.Equal("not new", t.NewLabel));
    }
}

public class StateBundleTests
{
    // Two accepted outputs, just as the saved-result reader receives them. Only the selected
    // setup lacks a measurement. The baseline has its own coverage and no new row.
    static BundleConflicts Read(ConflictFile selected, string execution = "completed", ConflictFile? extra = null)
    {
        const string checkId = SwitchWords.CheckId;
        string dir = Directory.CreateTempSubdirectory("state-read-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "receipts"));
            void Write(string file, object data) => File.WriteAllText(Path.Combine(dir, file), JsonSerializer.Serialize(data));
            Write("plan.json", new { planId = "fixture", reviewArm = "candidate-01",
                arms = new[] { new { armId = "baseline", kind = "baseline" }, new { armId = "candidate-01", kind = "candidate" } },
                targets = new[] { new { name = "MxObjects.esp" } },
                checks = new[] { new { checkId, evidence = new { strength = "record-fact" } } } });
            var outputs = new List<object>();
            foreach (var arm in new[] { "baseline", "candidate-01" })
            {
                var file = arm == "baseline" ? selected with { Conflicts = [], Coverage = [Contacts(0)] } : selected;
                string receipt = checkId + "__" + arm, path = arm + ".json";
                var files = new Dictionary<string, ConflictFile> { [path] = file };
                if (arm != "baseline" && extra is not null) files.Add("later.json", extra);
                foreach (var (name, result) in files)
                {
                    ConflictIo.Write(Path.Combine(dir, name), result);
                    var sha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(dir, name))));
                    outputs.Add(new { receipt, recordedPath = name, path = name, present = true, matches = true, sha256 });
                }
                Write("receipts/" + receipt + ".json", new { checkId, result = new { execution, coverage = file.Coverage },
                    validation = new { accepted = execution == "completed" }, outputs = files.Keys.Select(path => new { path }),
                    adapter = new { kind = "probe-emit", output = "conflict-file" } });
            }
            Write("verify.json", new { bundle = new { structurallyValid = true, complete = true, defects = Array.Empty<string>(),
                mismatched = Array.Empty<string>(), missing = Array.Empty<string>() }, toolIdentity = new { guarantee = "verified" }, receiptOutputs = outputs });
            return BundleConflicts.Read(dir, "candidate-01", Path.Combine(dir, "verify.json"), "verify: fixture verdict");
        }
        finally { Directory.Delete(dir, true); }
    }

    static CoverageLine Contacts(int n) => new("contact pairs", 1, new Dictionary<string, long> { ["Unmeasured"] = n },
        Note: n > 0 ? "The mesh could not be read." : null);

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(1, true)]
    [InlineData(0, false)]
    [InlineData(null, false)]
    public void Contact_coverage_preserves_findings_and_comparison(int? n, bool finding)
    {
        var row = new Conflict("STATE-CONTACT@Flip@(no map)", "MxObjects.esp", "MxRoom.esm", "If Flip changes, the shelf disappears.",
            [new ConflictRecord("000930:MxObjects.esp", "placed-ref", null, PhysicalState.Holds)],
            [new ConflictRecord("0008C0:MxRoom.esm", "placed-ref", null)]);
        var bundle = Read(new("stateprobe", "test", "now", finding ? [row] : [], n.HasValue ? [Contacts(n.Value)] : null));
        var c = Assert.Single(bundle.Checks);
        Assert.Equal(finding ? 1 : 0, bundle.Findings.Count);
        Assert.Equal(bundle.Findings.Count, c.Rows);
        Assert.Equal(0, c.Before);
        // The fixture saves no surface measurements. That is said once, last, apart from the contact line.
        Assert.Equal(NoSurfaces, c.Lines[^1]);
        var contact = c.Lines.Take(c.Lines.Count - 1).ToList();
        if (n is null) Assert.Equal("Contact coverage was not recorded.", Assert.Single(contact));
        else if (n == 0) Assert.Empty(contact);
        else Assert.Equal($"{n} {(n == 1 ? "contact" : "contacts")} could not be assessed. The mesh could not be read.", Assert.Single(contact));
    }

    const string NoSurfaces = "This scan saved no surface measurements for switch changes.";

    [Fact]
    public void A_scan_with_surface_measurements_says_so_beside_the_contact_line()
    {
        var measured = new ConflictFile("stateprobe", "test", "now", [], [Contacts(1),
            new("state-overlap changed obstructing references", 3, null), new("state-overlap placed surface pairs", 7, null)]);
        var c = Assert.Single(Read(measured).Checks);
        Assert.Equal(new[] { "1 contact could not be assessed. The mesh could not be read.",
            "Placed surfaces measured for 3 changes across switch conditions. 7 pairs checked." }, c.Lines);
        Assert.Equal(0, c.Rows);
    }

    [Theory]
    [InlineData("no stranded row under this order")]
    [InlineData("no row for this door under this order")]
    [InlineData("the class no longer holds under this order")]
    public void Disappearance_and_disagreement_do_not_establish_a_repair(string absence)
    {
        var subject = new ConflictRecord("000930:MxObjects.esp", "object", null, PhysicalState.Holds);
        var original = new ConflictFile("test", "test", "now", [new Conflict("STRANDED", "A", "B", "row", [subject], null)]);
        var clear = new Predicate("STRANDED", "A", "B", subject.FormKey, null, PhysicalState.Gone, "within reach of walkable ground");
        var legacy = clear with { Detail = absence };
        CreditOutcome Result(params Predicate[] proof) => Assert.Single(DifferentialRows.Credit(original,
            original with { Conflicts = [], Predicates = proof }).Outcome.Values);
        Assert.Equal(CreditOutcome.Repaired, Result(clear));
        Assert.Equal(CreditOutcome.Unmeasured, Result(legacy));
        Assert.Equal(CreditOutcome.Unmeasured, Result(clear, legacy));
        Assert.Equal(CreditOutcome.Unmeasured, Result(legacy, clear));
        Assert.Equal(CreditOutcome.Reclassified, Result(clear, clear with { Physical = PhysicalState.Holds }));
    }

    [Fact]
    public void A_clear_first_file_does_not_hide_a_later_gap()
    {
        var clean = new ConflictFile("stateprobe", "test", "now", [], [Contacts(0)]);
        var check = Assert.Single(Read(clean, extra: clean with { Coverage = [Contacts(2)] }).Checks);
        // Each output's lines carry its file name. The clear first file adds no contact line and hides nothing.
        string first = Assert.Single(check.Lines, line => !line.StartsWith("later.json — ", StringComparison.Ordinal));
        Assert.EndsWith(" — " + NoSurfaces, first);
        Assert.Equal(new[] { "later.json — 2 contacts could not be assessed. The mesh could not be read.", "later.json — " + NoSurfaces },
            check.Lines.Where(line => line.StartsWith("later.json — ", StringComparison.Ordinal)));
        Assert.Equal(3, check.Lines.Count);
        Assert.Equal(0, check.Rows);
        Assert.Empty(Read(clean, extra: clean with { Coverage = [Contacts(2)] }).Findings);
    }

    [Fact]
    public void Blocked_state_check_has_no_count_or_contact_verdict()
    {
        var c = Assert.Single(Read(new("stateprobe", "test", "now", [], [Contacts(0)]), "blocked-input").Checks);
        Assert.Equal("blocked", c.State);
        Assert.Null(c.Rows);
        Assert.Empty(c.Lines);
    }

    [WhenSetFact("WB_STATE_EXAMPLES")]
    public void Project_saved_state_examples()
    {
        var dir = Environment.GetEnvironmentVariable("WB_STATE_EXAMPLES")!;
        foreach (var path in Directory.EnumerateFiles(dir, "tab-*.json").Where(p => !p.EndsWith(".rows.json")))
        {
            var file = ConflictIo.Read(path);
            var b = Read(file);
            var c = Assert.Single(b.Checks);
            var coverage = file.Coverage!.Single(x => x.Population == "contact pairs");
            long n = coverage.Unjudgeable!["Unmeasured"];
            if (n > 0) Assert.Contains($"{n:N0} contact", Assert.Single(c.Lines, line => line.Contains(" could not be assessed.", StringComparison.Ordinal) && line.Contains("contact", StringComparison.Ordinal)));
            Assert.Equal(b.Findings.Count, c.Rows);
            Assert.Equal(0, c.Before);
            File.WriteAllText(Path.ChangeExtension(path, "projection.txt"), JsonSerializer.Serialize(new {
                c.State, c.Rows, c.Before, c.Lines, listed = CheckStatusWords.Rows(c), summary = CheckStatusWords.Short(c),
                findings = b.Findings.Select(x => x.Summary) }, new JsonSerializerOptions { WriteIndented = true }));
        }
    }
}

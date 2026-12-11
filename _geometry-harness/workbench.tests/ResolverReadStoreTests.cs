using System.Security.Cryptography;
using System.Text;
using HarnessShared;
using Xunit;

namespace WorkbenchTests;

/// <summary>M3a: the load-order resolver's plugin read store (<see cref="HarnessOrderCli.Resolve"/>, in-process, as the
/// workbench calls it). Every case goes through the public <c>Resolve</c> on a made-up MO2 instance, with nothing between two
/// resolves but a change to a plugin file (or a handle held on it); nothing reaches into or clears the store. What stands in:
/// the instance is a temp folder, the plugins are bare TES4 headers, and a file held open without sharing stands in for a write
/// replacing the file.</summary>
[Trait("tier", "unit")]
public sealed class ResolverReadStoreTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "m3a-store-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    /// <summary>A TES4 header: the ESM flag when <paramref name="esm"/>, and one MAST per master.</summary>
    static byte[] Header(bool esm, params string[] masters)
    {
        var body = new List<byte>();
        void Sub(string sig, byte[] data) { body.AddRange(Encoding.ASCII.GetBytes(sig)); body.AddRange(BitConverter.GetBytes((ushort)data.Length)); body.AddRange(data); }
        Sub("HEDR", BitConverter.GetBytes(1.7f).Concat(BitConverter.GetBytes(0)).Concat(BitConverter.GetBytes(0x800u)).ToArray());
        foreach (var m in masters) { Sub("MAST", Encoding.ASCII.GetBytes(m + "\0")); Sub("DATA", new byte[8]); }
        var head = new List<byte>(Encoding.ASCII.GetBytes("TES4"));
        head.AddRange(BitConverter.GetBytes(body.Count)); head.AddRange(BitConverter.GetBytes(esm ? 1u : 0u));
        head.AddRange(new byte[12]);
        return head.Concat(body).ToArray();
    }

    /// <summary>The sha256 of a file's bytes, computed here apart from the resolver.</summary>
    static string ShaOf(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    sealed record Instance(string Inst, string Profile, string Mods, string Data, string Overwrite, string Game)
    {
        public string Plugin(string name) => System.IO.Path.Combine(Mods, "Mod", name);
        public ResolvedConfiguration Resolve()
            => HarnessOrderCli.Resolve("Default", Profile, Mods, Data, Overwrite, Game, null, null, null);
    }

    /// <summary>One mod folder holding Base.esm and Extra.esm (master-flagged, no masters) and A.esp (masters Base.esm), all
    /// switched on, in that order; <paramref name="more"/> extra plugins Pnnn.esp (masters Base.esm) after them.</summary>
    Instance Make(string tag, int more = 0)
    {
        var inst = Path.Combine(_root, tag, "inst"); var game = Path.Combine(_root, tag, "game");
        var i = new Instance(inst, Path.Combine(inst, "profiles", "Default"), Path.Combine(inst, "mods"), Path.Combine(game, "Data"),
                             Path.Combine(inst, "overwrite"), game);
        foreach (var d in new[] { Path.Combine(i.Mods, "Mod"), i.Profile, i.Data, i.Overwrite }) Directory.CreateDirectory(d);
        var order = new List<string> { "Base.esm", "Extra.esm", "A.esp" };
        File.WriteAllBytes(i.Plugin("Base.esm"), Header(esm: true));
        File.WriteAllBytes(i.Plugin("Extra.esm"), Header(esm: true));
        File.WriteAllBytes(i.Plugin("A.esp"), Header(esm: false, "Base.esm"));
        for (int k = 0; k < more; k++)
        {
            var n = $"P{k:000}.esp";
            File.WriteAllBytes(i.Plugin(n), Header(esm: false, "Base.esm"));
            order.Add(n);
        }
        File.WriteAllText(Path.Combine(i.Profile, "loadorder.txt"), "# header\r\n" + string.Join("\r\n", order) + "\r\n");
        File.WriteAllText(Path.Combine(i.Profile, "plugins.txt"), string.Concat(order.Select(p => "*" + p + "\r\n")));
        File.WriteAllText(Path.Combine(i.Profile, "modlist.txt"), "# header\r\n+Mod\r\n");
        return i;
    }

    static ConfigPlugin Of(ResolvedConfiguration cfg, string name)
    {
        Assert.False(cfg.Refused, cfg.RefusedReason);
        return cfg.Plugins.Single(p => p.Name == name);
    }

    /// <summary>Everything the resolver read per plugin, in order, as one line each.</summary>
    static string Answer(ResolvedConfiguration cfg)
        => string.Join("\n", cfg.Plugins.Select(p => $"{p.Name}|{p.Sha256}|{p.Bytes}|{p.MasterFlag}|{p.MastersRead}|{string.Join(",", p.Masters)}"));

    [Fact]
    public void M3a_1_a_master_added_at_the_same_path_is_read_with_the_new_hash()
    {
        var i = Make("added");
        var a = i.Plugin("A.esp");
        var first = Of(i.Resolve(), "A.esp");
        Assert.Equal(new[] { "Base.esm" }, first.Masters);
        var before = File.GetLastWriteTimeUtc(a);

        // SkyWright's own in-place write adding a master: the same path, one more master, a new time
        File.WriteAllBytes(a, Header(esm: false, "Base.esm", "Extra.esm"));
        File.SetLastWriteTimeUtc(a, before.AddSeconds(5));
        var want = ShaOf(a);

        var second = Of(i.Resolve(), "A.esp");
        Assert.Equal(new[] { "Base.esm", "Extra.esm" }, second.Masters);
        Assert.Equal(want, second.Sha256);
        Assert.True(second.MastersRead);
    }

    [Fact]
    public void M3a_2_a_failed_read_is_not_kept()
    {
        var i = Make("failed");
        var a = i.Plugin("A.esp");
        var want = ShaOf(a);
        using (new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            // while the file cannot be opened: the order is resolved, A.esp is recorded as not read (the scan's "order not
            // known" for it), with the resolver's own sentence, and no content hash
            var locked = i.Resolve();
            var p = Of(locked, "A.esp");
            Assert.False(p.MastersRead);
            Assert.Empty(p.Masters);
            Assert.Equal("unreadable", p.Sha256);
            Assert.Contains("'A.esp': the TES4 header would not read, so its master flag and master list are recorded EMPTY in the "
                          + "identity and marked not read. That is an unreadable file, not a claim that it has no masters.", locked.Warnings);
        }
        var after = Of(i.Resolve(), "A.esp");
        Assert.True(after.MastersRead, "a header read that failed while the file was held was kept after it was released");
        Assert.Equal(new[] { "Base.esm" }, after.Masters);
        Assert.Equal(want, after.Sha256);
    }

    /// <summary>CONTROL (green before and after the fix): an unchanged file is read once. The second resolve runs while the
    /// file is held open without sharing, so a second read of it would fail and show as "not read" and "unreadable"; the same
    /// answer proves it was served from the store.</summary>
    [Fact]
    public void M3a_3_control_an_unchanged_file_is_not_read_again()
    {
        var i = Make("unchanged");
        var a = i.Plugin("A.esp");
        var want = ShaOf(a);
        var first = i.Resolve();
        Assert.Equal(want, Of(first, "A.esp").Sha256);
        ResolvedConfiguration second;
        using (new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.None)) second = i.Resolve();
        Assert.Equal(Answer(first), Answer(second));
        var p = Of(second, "A.esp");
        Assert.True(p.MastersRead);
        Assert.Equal(new[] { "Base.esm" }, p.Masters);
        Assert.Equal(want, p.Sha256);
    }

    /// <summary>A RECORD, not a test of the race (green before and after the M3a fix): many resolves at once over the same
    /// profile, each round on a new instance so every round fills the store from empty: no exception, and every answer is the
    /// one a lone resolve gives. The concurrency fix is the ConcurrentDictionary, shown by reading the code.</summary>
    [Fact]
    public void M3a_4_concurrent_resolves_agree()
    {
        const int rounds = 8, parallel = 16, plugins = 150;
        for (int r = 0; r < rounds; r++)
        {
            var i = Make($"concurrent-{r}", plugins);
            var start = new Barrier(parallel);
            var tasks = Enumerable.Range(0, parallel).Select(_ => Task.Run(() => { start.SignalAndWait(); return i.Resolve(); })).ToArray();
            Task.WaitAll(tasks);
            var answers = tasks.Select(t => Answer(t.Result)).Distinct().ToList();
            Assert.Single(answers);
            var lone = i.Resolve();
            Assert.Equal(answers[0], Answer(lone));
            Assert.Equal(3 + plugins, lone.Plugins.Count);
            Assert.All(lone.Plugins, p => Assert.Equal(ShaOf(p.Path), p.Sha256));
        }
    }

    /// <summary>M3b (RM3a-3): a plugin that hashes but whose header will not read (it does not start with TES4) is not
    /// stored. The second resolve runs while the file is held open without sharing: a stored entry would answer with the
    /// file's real hash, a fresh read fails and answers "unreadable".</summary>
    [Fact]
    public void M3b_2_a_hash_without_a_header_is_not_kept()
    {
        var i = Make("headerless");
        var a = i.Plugin("A.esp");
        File.WriteAllBytes(a, Encoding.ASCII.GetBytes("XXXX").Concat(new byte[40]).ToArray());
        var first = Of(i.Resolve(), "A.esp");
        Assert.False(first.MastersRead);
        Assert.Equal(ShaOf(a), first.Sha256);

        ResolvedConfiguration second;
        using (new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.None)) second = i.Resolve();
        Assert.Equal("unreadable", Of(second, "A.esp").Sha256);
    }

    /// <summary>M3b (RM3a-1): a candidate order's plugins are hashed at its legality check, so the "(hashed in N s)" figure
    /// <see cref="HarnessOrderCli.Print"/> shows (<see cref="ResolvedConfiguration.HashSeconds"/>) must include that hashing.
    /// Three plugins of 96 MB each; the oracle is the time this test takes to hash the same files itself.</summary>
    [Fact]
    public void M3b_1_a_candidate_orders_hashing_is_in_its_printed_time()
    {
        var i = Make("timed");
        var pad = new byte[96 << 20];
        File.WriteAllBytes(i.Plugin("Base.esm"), Header(esm: true).Concat(pad).ToArray());
        File.WriteAllBytes(i.Plugin("Extra.esm"), Header(esm: true).Concat(pad).ToArray());
        File.WriteAllBytes(i.Plugin("A.esp"), Header(esm: false, "Base.esm").Concat(pad).ToArray());
        var cand = Path.Combine(_root, "timed", "candidate.json");
        new CandidateFile(ConfigurationIdentity.CurrentSchema, "timed", "Default", new[] { "Base.esm", "Extra.esm", "A.esp" },
                          null, Array.Empty<string>(), null).Write(cand);

        var cfg = HarnessOrderCli.Resolve("Default", i.Profile, i.Mods, i.Data, i.Overwrite, i.Game, cand, null, null);
        Assert.False(cfg.Refused, cfg.RefusedReason);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var p in cfg.Plugins) Assert.Equal(ShaOf(p.Path), p.Sha256);
        var here = clock.Elapsed.TotalSeconds;
        Assert.True(cfg.HashSeconds >= here / 2,
            $"the resolver says it hashed for {cfg.HashSeconds:0.000} s; hashing the same three files here took {here:0.000} s");
    }
}

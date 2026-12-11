using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HarnessShared;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Codex Q29-A: a plugin whose header could not be read was recorded in the scan's configuration with no masters
/// and no word that the list was not read, and the results' scope (<see cref="BundleConflicts.ScopeOf"/>) took that empty list
/// as "known: no masters", over the plan's own record too. Through the producer every probe's emit carries
/// (<see cref="HarnessOrderCli.Resolve"/> on a made-up instance), the emit's own writing and reading
/// (<see cref="ConflictIo"/>), and the scope reader the results use.</summary>
[Trait("tier", "unit")]
public sealed class UnreadHeaderScopeTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "i1c-q29a-" + Guid.NewGuid().ToString("N"));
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

    /// <summary>The made-up load order, in one mod folder: Base.esm (read, no masters), M.esm (its header does not read),
    /// A.esp (masters M.esm), Lonely.esp (read, no masters, no flags) and U.esp (its header does not read). The emit a probe
    /// writes for it, read back as the results read it; <paramref name="older"/> strips the read mark, as a record written
    /// before it was carried.</summary>
    internal ConfigurationIdentity Emitted(bool older = false)
    {
        var mod = Path.Combine(_root, "inst", "mods", "Mod"); var profile = Path.Combine(_root, "inst", "profiles", "Default");
        var data = Path.Combine(_root, "game", "Data");
        foreach (var d in new[] { mod, profile, data, Path.Combine(_root, "inst", "overwrite") }) Directory.CreateDirectory(d);
        var order = new[] { "Base.esm", "M.esm", "A.esp", "Lonely.esp", "U.esp" };
        File.WriteAllBytes(Path.Combine(mod, "Base.esm"), Header(esm: true));
        File.WriteAllBytes(Path.Combine(mod, "M.esm"), Encoding.ASCII.GetBytes("not a plugin header"));
        File.WriteAllBytes(Path.Combine(mod, "A.esp"), Header(esm: false, "M.esm"));
        File.WriteAllBytes(Path.Combine(mod, "Lonely.esp"), Header(esm: false));
        File.WriteAllBytes(Path.Combine(mod, "U.esp"), Encoding.ASCII.GetBytes("TES4"));
        File.WriteAllText(Path.Combine(profile, "loadorder.txt"), "# header\r\n" + string.Join("\r\n", order) + "\r\n");
        File.WriteAllText(Path.Combine(profile, "plugins.txt"), string.Concat(order.Select(p => "*" + p + "\r\n")));
        File.WriteAllText(Path.Combine(profile, "modlist.txt"), "# header\r\n+Mod\r\n");
        var cfg = HarnessOrderCli.Resolve("Default", profile, Path.Combine(_root, "inst", "mods"), data, Path.Combine(_root, "inst", "overwrite"),
                                          Path.Combine(_root, "game"), null, null, null);
        Assert.False(cfg.Refused, cfg.RefusedReason);
        var emit = Path.Combine(_root, "emit.json");
        ConflictIo.Write(emit, new ConflictFile("test", "inst", "2026-12-10T00:00:00Z", Array.Empty<Conflict>(), Configuration: cfg.Identity("load-time", "baseline")));
        if (older)
        {
            var j = JsonNode.Parse(File.ReadAllText(emit))!;
            foreach (var p in j["Configuration"]!["Plugins"]!.AsArray()) p!.AsObject().Remove("MastersRead");
            File.WriteAllText(emit, j.ToJsonString());
        }
        var read = ConflictIo.Read(emit).Configuration!;
        // the fixture: five plugins in order; the two unreadable ones recorded with no masters and no flags
        Assert.Equal(order, read.Plugins.Select(p => p.Name));
        var by = read.Plugins.ToDictionary(p => p.Name);
        Assert.Equal(new[] { "M.esm" }, by["A.esp"].Masters);
        Assert.True(by["Base.esm"].MasterFlag && by["Base.esm"].Masters.Count == 0);
        foreach (var n in new[] { "M.esm", "U.esp", "Lonely.esp" }) Assert.True(!by[n].MasterFlag && !by[n].LightFlag && by[n].Masters.Count == 0, n);
        return read;
    }

    internal static ScanScope Scope(ConfigurationIdentity cfg, string target, string? footprint)
    {
        var fp = footprint is null ? "" : $$""", "footprint": { "masters": {{footprint}} } """;
        using var plan = JsonDocument.Parse($$"""{ "targets": [ { "name": "{{target}}"{{fp}} } ] }""");
        return BundleConflicts.ScopeOf(plan.RootElement, new[] { target }, cfg);
    }

    [Fact]
    public void Q29A_an_unread_master_down_the_chain_leaves_the_scope_blind()
    {
        // A.esp -> M.esm, and M.esm's header did not read: M.esm's own masters are not known
        var s = Scope(Emitted(), "A.esp", """[ "M.esm" ]""");
        Assert.Contains("M.esm", s.Trusted);
        Assert.True(s.Blind, "an unread master's header was taken as 'no masters': the scope is not blind");
        Assert.True(SceneDirector.CheckedOf(s).Unread);
    }

    [Fact]
    public void Q29A_an_unread_checked_plugin_with_a_configuration_entry_leaves_the_scope_blind()
    {
        var s = Scope(Emitted(), "U.esp", null);
        Assert.True(s.Blind, "the checked plugin's unread header was taken as 'no masters': the scope is not blind");
    }

    [Fact]
    public void Q29A_an_unread_configuration_entry_does_not_replace_the_plans_own_record()
    {
        // the plan's record of U.esp's masters (read apart from the configuration) stands
        var s = Scope(Emitted(), "U.esp", """[ "Lonely.esp" ]""");
        Assert.Contains("Lonely.esp", s.Trusted);
        Assert.False(s.Blind);
    }

    [Fact]
    public void Q29A_a_read_header_with_no_masters_is_a_known_empty_set()
    {
        var s = Scope(Emitted(), "Lonely.esp", null);
        Assert.False(s.Blind, "a header read with no masters was taken as unread");
        Assert.Empty(SceneDirector.CheckedOf(s).Masters);
    }

    /// <summary>A record written before the read mark: a list with a master, or a header flag, is evidence only a read header
    /// gives; an empty list with neither is not known (never "known: none").</summary>
    [Fact]
    public void Q29A_an_older_record_is_known_only_where_it_shows_a_read_header()
    {
        var older = Emitted(older: true);
        Assert.True(Scope(older, "Lonely.esp", null).Blind, "an older record's empty master list with no flag was taken as 'no masters'");
        Assert.True(Scope(older, "A.esp", null).Blind);                       // through M.esm, unread
        Assert.False(Scope(older, "Base.esm", null).Blind, "an older record of a read master-flagged header was taken as unread");
    }

    const string HeaderFailed = "a master's header could not be read, so some rows of the mod's own may be listed as conflicts with the load order";
    const string NotRecorded = "this scan did not record all of the mod's masters, so some rows of the mod's own may be listed as conflicts with the load order; scan again to settle it";

    /// <summary>Codex Q30: the results' note (<see cref="ScanScope.BlindNote"/>, which BundleConflicts adds to the results'
    /// notes) says a header could not be read only where the scan recorded that it could not; an older record that does not
    /// say whether it was read says that this scan did not record the masters. A scope that is not blind has no note.</summary>
    [Fact]
    public void Q30_3_the_note_says_a_header_could_not_be_read_only_where_the_scan_recorded_it()
    {
        var now = Emitted();
        Assert.Equal(HeaderFailed, Scope(now, "A.esp", """[ "M.esm" ]""").BlindNote);   // M.esm recorded as not read
        Assert.Equal(HeaderFailed, Scope(now, "U.esp", null).BlindNote);
        Assert.Null(Scope(now, "Lonely.esp", null).BlindNote);
        var older = Emitted(older: true);
        Assert.Equal(NotRecorded, Scope(older, "Lonely.esp", null).BlindNote);   // read, but the older record does not say so
        Assert.Equal(NotRecorded, Scope(older, "A.esp", null).BlindNote);
        Assert.Null(Scope(older, "Base.esm", null).BlindNote);
    }
}

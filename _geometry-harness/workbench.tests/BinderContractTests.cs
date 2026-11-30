using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SkyWright.Patch;
#if !PATCH_ALONE
using Workbench;   // the app's library, for the one case that also goes through it (not in SkyWright.Patch.Tests)
#endif
using Xunit;

namespace WorkbenchTests;

/// <summary>Decoupling stage 0c, the binder's contract (PLAN v2.1 B, v3.3 item 1a): what SkyWright's binder
/// (<see cref="HousecarlCalls.Open"/> and <see cref="HousecarlCalls.Invoke"/>, the one entry point the app's writer, runcontrol's
/// names read and recordprobe call) answers on the pin, recorded so the same inputs give the same answers after houseCARL's
/// code moves into SkyWright. Each case's transcript (the reply, or the refusal's type and sentence) is compared byte for
/// byte with <c>fixtures/binder/replies/&lt;case&gt;.txt</c> (git leaves those bytes alone, -text) after the narrow,
/// named rewrites of <see cref="Canon"/>; nothing else may differ. The fixture world sits in a folder of a fixed length
/// (<see cref="FixedRoot"/>), so a reply whose length or truncation point counts the folder's characters is the same
/// under any TEMP. Set SKYWRIGHT_BINDER_RECORD to a folder to write this build's transcripts there: the run then fails,
/// so a recording never passes as a comparison.</summary>
[Trait("tier", "integration")]
public sealed class BinderContractTests : IDisposable
{
    readonly TiltedRefWorld _w = new(withMesh: true, root: FixedRoot());
    readonly string _data;
    readonly IDisposable _svc;
    readonly Func<string, Dictionary<string, object?>, CancellationToken, string> _call;
    static readonly string Ref = TiltedRefWorld.Ref.ToString();
    bool _recorded;

    /// <summary>The length, in characters, of every fixture world's folder.</summary>
    internal const int RootLength = 160;

    /// <summary>A new folder under TEMP whose full path is exactly <see cref="RootLength"/> characters (its name padded
    /// with x), refused in one sentence when TEMP itself is too long.</summary>
    internal static string FixedRoot()
    {
        var stem = Path.Combine(Path.GetFullPath(Path.GetTempPath()), "hc-binder-" + Guid.NewGuid().ToString("N")[..8] + "-");
        if (stem.Length > RootLength - 1)
            throw new InvalidOperationException($"the temp folder {Path.GetTempPath()} is too long for the binder contract's {RootLength}-character fixture folder; point TEMP at a shorter folder.");
        return stem + new string('x', RootLength - stem.Length);
    }

    public BinderContractTests()
    {
        _data = Path.Combine(_w.Root, "hcdata");
        // the service's type is not named here (a rename moves it): the binder's own Open and Invoke carry it
        var svc = HousecarlCalls.Open(_w.DataDir, Mods, Profile, _data, TestCorpus.Path);
        _svc = svc;
        _call = (tool, args, ct) => HousecarlCalls.Invoke(svc, tool, args, ct);
    }

    string Mods => Path.Combine(_w.Instance, "mods");
    string Profile => Path.Combine(_w.Instance, "profiles", "Default");

    public void Dispose()
    {
        _svc.Dispose(); _w.Dispose();
        if (_recorded) throw new Xunit.Sdk.XunitException($"recorded this build's transcripts to {BinderInventoryTests.RecordDir}; nothing was compared. Copy them into fixtures/binder and run again without SKYWRIGHT_BINDER_RECORD.");
    }

    string Call(string tool, Dictionary<string, object?> args, CancellationToken ct = default) => _call(tool, args, ct);

    /// <summary>A call's transcript: its reply, or the exception's type and sentence (the exception the tool itself threw,
    /// never a reflection wrapper).</summary>
    string Transcript(Func<string> call)
    {
        try { return "reply:\n" + call(); }
        catch (Exception ex) { return $"threw {ex.GetType().FullName}: {ex.Message}"; }
    }

    /// <summary>The named rewrites a transcript gets before it is compared; every other byte (line endings included) is
    /// compared as written.
    /// 1. the fixture world's folder (a new temp folder per run, of a fixed length), in each spelling a reply uses, becomes &lt;world&gt;;
    /// 2. the index build stamp (epoch, derived from the folder's spelling and the files' times) becomes &lt;epoch&gt;;
    /// 3. timings (render_ms, *_ms, "N ms") become 0;
    /// 4. a spilled artifact's generated file name (its time and a random part) becomes &lt;artifact&gt;;
    /// 5. an artifact manifest's "created" time: its digits become 0, its shape (separators, precision, Z) is kept;
    /// 6. the folder list houseCARL cuts with an ellipsis in an unexpected-failure sentence (from ProfileDir=' to the …)
    ///    becomes &lt;folders&gt;…, because the cut falls inside a folder's machine-specific spelling;
    /// 7. the two character counts in a max_chars overrun sentence become &lt;n&gt;: the count is of the rendered JSON, in
    ///    which each backslash of the fixture folder is escaped, so it follows the folder's separator count, which no
    ///    fixed-length folder can pin.
    /// A written mod's meta.ini is hashed with only its created= digits canonicalized (<see cref="MetaIni"/>).</summary>
    internal static string Canon(string text, string root)
    {
        var full = Path.GetFullPath(root).TrimEnd('\\', '/');
        foreach (var spelling in new[] { full.Replace("\\", "\\\\"), full, full.Replace('\\', '/'), full.Replace("\\", "\\\\").ToLowerInvariant(), full.ToLowerInvariant(), full.Replace('\\', '/').ToLowerInvariant() })
            text = text.Replace(spelling, "<world>");
        text = Regex.Replace(text, @"(epoch[""']?\s*[:=]\s*""?)(e[0-9]+-)?[0-9a-fA-F]{8,64}", "$1<epoch>");
        text = Regex.Replace(text, @"(""?[a-z_]*_ms""?\s*[:=]\s*)[0-9]+(\.[0-9]+)?", "${1}0");
        text = Regex.Replace(text, @"([0-9]+(\.[0-9]+)?) ?ms\b", "0 ms");
        text = Regex.Replace(text, @"results[\\/]+[^\\/""\s]+\.jsonl", "results/<artifact>.jsonl");
        text = Regex.Replace(text, @"(?<=""created"":"")[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9:.]+Z(?="")", m => Regex.Replace(m.Value, "[0-9]", "0"));
        text = Regex.Replace(text, @"ProfileDir='[^…\r\n]*…", "<folders>…");
        text = Regex.Replace(text, @"this response is [0-9]+ chars(, over the max_chars=[0-9]+ it was given: .*? raise max_chars to at least )[0-9]+\.", "this response is <n> chars$1<n>.");
        return text;
    }

    /// <summary>Compare (or record) one case's transcript, as UTF-8 bytes.</summary>
    void Holds(string name, string transcript)
    {
        var bytes = new System.Text.UTF8Encoding(false).GetBytes(Canon(transcript, _w.Root));
        if (BinderInventoryTests.RecordDir is { } rec)
        {
            Directory.CreateDirectory(Path.Combine(rec, "replies"));
            File.WriteAllBytes(Path.Combine(rec, "replies", name + ".txt"), bytes);
            _recorded = true;
            return;
        }
        var file = Path.Combine(BinderInventoryTests.FixtureDir, "replies", name + ".txt");
        Assert.True(File.Exists(file), $"no recorded transcript for {name} at {file}; record one with SKYWRIGHT_BINDER_RECORD.");
        var want = File.ReadAllBytes(file);
        Assert.True(want.AsSpan().SequenceEqual(bytes), $"{name}: the binder's answer differs from the recorded one.\n--- recorded\n{System.Text.Encoding.UTF8.GetString(want)}\n--- this build\n{System.Text.Encoding.UTF8.GetString(bytes)}");
    }

    /// <summary>A file a tool wrote, for a transcript: its size and its bytes decoded as UTF-8 without dropping a BOM.</summary>
    static string Raw(string path) => File.Exists(path) ? $"bytes {new FileInfo(path).Length}\n" + System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(path)) : "(no file)";

    static Dictionary<string, object?> Placement(object formids) => new()
    {
        ["formids"] = formids, ["project"] = new Dictionary<string, object?> { ["form"] = "fields", ["fields"] = new[] { "Placement" }, ["depth"] = 2 }, ["format"] = "json",
    };

    static List<Dictionary<string, object?>> Move(float z) => new()
    {
        new() { ["formid"] = Ref, ["field_path"] = "Placement.Position", ["value"] = $"512,-256,{z}" },
    };

    // ---- the read tools' replies ------------------------------------------------------------------------------------

    /// <summary>The result shape the inventory records for a read tool: the top-level members of its json answer, in order.</summary>
    void ShapeHolds(string tool, string reply)
    {
        using var doc = JsonDocument.Parse(reply);
        var got = doc.RootElement.EnumerateObject().Select(p => p.Name).ToList();
        if (BinderInventoryTests.RecordDir is { } rec)
        {
            Directory.CreateDirectory(rec);
            File.WriteAllText(Path.Combine(rec, tool + ".keys.json"), JsonSerializer.Serialize(got));
            _recorded = true;                                          // the test fails at its end (Dispose)
            return;
        }
        var row = BinderInventoryTests.Inventory().First(r => (string?)r!["tool"] == tool)!;
        Assert.Equal(row["result"]!["jsonKeys"]!.AsArray().Select(k => (string)k!).ToList(), got);
    }

    [Fact]
    public void Records_answers_a_placement_read_as_recorded()
    {
        var reply = Call("housecarl_records", Placement(new[] { Ref }));
        ShapeHolds("housecarl_records", reply);
        Holds("records-placement-json", "reply:\n" + reply);
        Holds("records-everything-text", Transcript(() => Call("housecarl_records", new() { ["formids"] = new[] { Ref }, ["project"] = new Dictionary<string, object?> { ["form"] = "everything", ["depth"] = 2 } })));
    }

    [Fact]
    public void Asset_status_with_hash_and_check_answer_as_recorded()
    {
        var assets = Call("housecarl_asset_status", new() { ["asset_paths"] = new[] { @"meshes\hcwb\box.nif" }, ["hash"] = true, ["format"] = "json" });
        ShapeHolds("housecarl_asset_status", assets);
        Holds("asset-status-hash-json", "reply:\n" + assets);
        var check = Call("housecarl_check", new() { ["findings"] = new[] { "dangling" }, ["format"] = "json" });
        ShapeHolds("housecarl_check", check);
        Holds("check-dangling-json", "reply:\n" + check);
    }

    // ---- features that read the moved code's embedded resources ------------------------------------------------------

    /// <summary>The check's dangling sweep counts a link to an engine-supplied form (PlayerRef, 000014:Skyrim.esm, listed
    /// in the core's embedded engine-supplied-forms.json) apart from a link to a form nothing defines; a move that leaves
    /// the resource behind changes this answer. A form list in a second plugin holds both links.</summary>
    [Fact]
    public void The_dangling_check_counts_an_engine_supplied_form_from_the_embedded_list()
    {
        var engineMod = Path.Combine(Mods, "EngineMod");
        Directory.CreateDirectory(engineMod);
        var key = new Mutagen.Bethesda.Plugins.ModKey("HcWbEngine", Mutagen.Bethesda.Plugins.ModType.Plugin);
        var mod = new Mutagen.Bethesda.Skyrim.SkyrimMod(key, Mutagen.Bethesda.Skyrim.SkyrimRelease.SkyrimSE);
        var list = new Mutagen.Bethesda.Skyrim.FormList(new Mutagen.Bethesda.Plugins.FormKey(key, 0x800), Mutagen.Bethesda.Skyrim.SkyrimRelease.SkyrimSE) { EditorID = "HcWbEngineList" };
        var skyrim = new Mutagen.Bethesda.Plugins.ModKey("Skyrim", Mutagen.Bethesda.Plugins.ModType.Master);
        list.Items.Add(new Mutagen.Bethesda.Plugins.FormLink<Mutagen.Bethesda.Skyrim.ISkyrimMajorRecordGetter>(new Mutagen.Bethesda.Plugins.FormKey(skyrim, 0x14)));
        list.Items.Add(new Mutagen.Bethesda.Plugins.FormLink<Mutagen.Bethesda.Skyrim.ISkyrimMajorRecordGetter>(new Mutagen.Bethesda.Plugins.FormKey(TiltedRefWorld.Master, 0xABC)));
        mod.FormLists.Add(list);
        // the masters' order only (Skyrim.esm itself is not in the fixture's load order)
        var order = new Mutagen.Bethesda.Skyrim.ISkyrimModGetter[] { new Mutagen.Bethesda.Skyrim.SkyrimMod(skyrim, Mutagen.Bethesda.Skyrim.SkyrimRelease.SkyrimSE),
                                                                    new Mutagen.Bethesda.Skyrim.SkyrimMod(TiltedRefWorld.Master, Mutagen.Bethesda.Skyrim.SkyrimRelease.SkyrimSE) };
        mod.BeginWrite.ToPath(Path.Combine(engineMod, key.FileName.String)).WithLoadOrder(order).Write();
        File.AppendAllText(Path.Combine(Profile, "loadorder.txt"), key.FileName + "\r\n");
        File.AppendAllText(Path.Combine(Profile, "plugins.txt"), "*" + key.FileName + "\r\n");
        File.AppendAllText(Path.Combine(Profile, "modlist.txt"), "+EngineMod\r\n");
        using var s = HousecarlCalls.Open(_w.DataDir, Mods, Profile, Path.Combine(_w.Root, "hcdata-engine"), TestCorpus.Path);
        Holds("check-dangling-engine-supplied", Transcript(() => HousecarlCalls.Invoke(s, "housecarl_check", new Dictionary<string, object?> { ["findings"] = new[] { "dangling" }, ["format"] = "json" })));
    }

    /// <summary>A read through the SkyPatcher overlay (records source={overlay: skypatcher}), the feature that reads the
    /// core's embedded SkyPatcher catalog and field map; with no SkyPatcher INI in the order the answer still goes through
    /// that lane, and it is recorded as the pin gives it.</summary>
    [Fact]
    public void A_read_through_the_SkyPatcher_overlay_answers_as_recorded()
    {
        foreach (var state in new[] { "pre", "post" })
            Holds($"records-skypatcher-{state}", Transcript(() => Call("housecarl_records", new()
            {
                ["formids"] = new[] { Ref }, ["project"] = new Dictionary<string, object?> { ["form"] = "fields", ["fields"] = new[] { "Placement" }, ["depth"] = 2 },
                ["format"] = "json", ["source"] = new Dictionary<string, object?> { ["overlay"] = "skypatcher", ["state"] = state },
            })));
    }

    // ---- arguments ----------------------------------------------------------------------------------------------------

    /// <summary>A list given as a .NET array, as a list and as a JSON array is one argument: the same reply.</summary>
    [Fact]
    public void An_array_a_list_and_a_JSON_array_bind_to_the_same_argument()
    {
        var asArray = Call("housecarl_records", Placement(new[] { Ref }));
        var asList = Call("housecarl_records", Placement(new List<string> { Ref }));
        var asJson = Call("housecarl_records", Placement(JsonDocument.Parse($"[\"{Ref}\"]").RootElement.Clone()));
        Assert.Equal(Canon(asArray, _w.Root), Canon(asList, _w.Root));
        Assert.Equal(Canon(asArray, _w.Root), Canon(asJson, _w.Root));
        // a bare string where the tool takes a list is refused before houseCARL runs, naming the parameter, on one line
        var bare = Assert.Throws<InvalidOperationException>(() => Call("housecarl_records", Placement(Ref)));
        Assert.StartsWith("houseCARL's housecarl_records could not be given its formids (", bare.Message);
        Assert.EndsWith("); this is a fault in SkyWright.", bare.Message);
        Assert.DoesNotContain('\n', bare.Message);
    }

    /// <summary>An argument left out, given as null and given as JSON null all take the parameter's default.</summary>
    [Fact]
    public void An_omitted_argument_a_null_and_a_JSON_null_all_take_the_default()
    {
        var omitted = Call("housecarl_records", Placement(new[] { Ref }));
        var nulls = Placement(new[] { Ref }); nulls["types"] = null; nulls["limit"] = null; nulls["to_file"] = null;
        var jsonNulls = Placement(new[] { Ref }); jsonNulls["types"] = JsonDocument.Parse("null").RootElement.Clone(); jsonNulls["limit"] = JsonDocument.Parse("null").RootElement.Clone();
        Assert.Equal(Canon(omitted, _w.Root), Canon(Call("housecarl_records", nulls), _w.Root));
        Assert.Equal(Canon(omitted, _w.Root), Canon(Call("housecarl_records", jsonNulls), _w.Root));
        // and a default given explicitly is the same call
        var explicitDefault = Placement(new[] { Ref }); explicitDefault["conflicts_only"] = false; explicitDefault["offset"] = 0;
        Assert.Equal(Canon(omitted, _w.Root), Canon(Call("housecarl_records", explicitDefault), _w.Root));
    }

    [Fact]
    public void An_unknown_key_and_an_unbound_tool_are_refused_in_one_sentence_before_houseCARL_runs()
    {
        Holds("refusal-unknown-key", Transcript(() => Call("housecarl_records", new() { ["formid"] = Ref, ["fromids"] = new[] { Ref } })));
        Holds("refusal-unbound-tool", Transcript(() => Call("housecarl_create", new())));
    }

    /// <summary>in_place and acknowledge are refused on every writing tool, with or without a value, and nothing is written.</summary>
    [Fact]
    public void In_place_and_acknowledge_are_refused_on_every_writing_tool_and_nothing_is_written()
    {
        var before = Files(_w.Root);
        foreach (var tool in new[] { "housecarl_apply", "housecarl_remove", "housecarl_forward" })
        {
            Holds($"refusal-in-place-{tool[10..]}", Transcript(() => Call(tool, new() { ["in_place"] = "HcWbWorld.esm" })));
            Holds($"refusal-acknowledge-{tool[10..]}", Transcript(() => Call(tool, new() { ["acknowledge"] = false })));
        }
        Assert.Equal(before, Files(_w.Root));
    }

    // ---- cancellation and the tool's own exceptions -------------------------------------------------------------------

    /// <summary>A call whose token is already cancelled: the binder hands the token to the tool, and the exception the
    /// tool throws reaches the caller as itself (type and sentence, never a reflection wrapper). Through the app's library
    /// the call never starts.</summary>
    [Fact]
    public async Task A_cancelled_call_throws_the_tools_own_exception_and_through_the_apps_library_never_starts()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var thrown = Assert.ThrowsAny<Exception>(() => Call("housecarl_records", new() { ["types"] = new[] { "REFR" }, ["format"] = "json" }, cts.Token));
        Assert.IsNotType<System.Reflection.TargetInvocationException>(thrown);
        Assert.Null(thrown.InnerException);
        Holds("cancelled-records", $"threw {thrown.GetType().FullName}: {thrown.Message}");
#if !PATCH_ALONE
        using var lib = HousecarlLibrary.Open(new WriteTarget(_w.Instance, "Default", _w.DataDir, Mods), Path.Combine(_w.Root, "hcdata-lib"), TestCorpus.Path);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lib.CallAsync("housecarl_records", Placement(new[] { Ref }), cts.Token));
#else
        await Task.CompletedTask;   // the app's library is the workbench's; workbench.tests runs this half
#endif
    }

    /// <summary>A failure inside the tool (a profile folder that does not exist) is the tool's own error answer, not an
    /// exception; and a service that was closed still answers, as recorded on the pin.</summary>
    [Fact]
    public void A_failure_inside_the_tool_is_its_own_error_answer_and_a_closed_service_still_answers()
    {
        Holds("open-missing-profile", Transcript(() =>
        {
            using var s = HousecarlCalls.Open(_w.DataDir, Mods, Path.Combine(_w.Instance, "profiles", "NoSuchProfile"), Path.Combine(_w.Root, "hcdata-missing"), TestCorpus.Path);
            return HousecarlCalls.Invoke(s, "housecarl_records", Placement(new[] { Ref }));
        }));
        var closed = HousecarlCalls.Open(_w.DataDir, Mods, Profile, Path.Combine(_w.Root, "hcdata-closed"), TestCorpus.Path);
        closed.Dispose();
        Holds("closed-service-records", Transcript(() => HousecarlCalls.Invoke(closed, "housecarl_records", Placement(new[] { Ref }))));
    }

    // ---- file-backed replies ------------------------------------------------------------------------------------------

    /// <summary>A reply too big for max_chars spills to the service's results folder and names the file; to_file writes
    /// the artifact where it is told. Both files' contents are part of the transcript.</summary>
    [Fact]
    public void A_spilled_reply_and_a_to_file_reply_name_their_files_and_the_files_hold_the_rows()
    {
        var everything = new Dictionary<string, object?> { ["formids"] = new[] { Ref, "000801:HcWbWorld.esm", "000802:HcWbWorld.esm" }, ["project"] = new Dictionary<string, object?> { ["form"] = "everything", ["depth"] = 2 }, ["format"] = "json", ["max_chars"] = 400 };
        var spilled = Call("housecarl_records", everything);
        var results = Path.Combine(_data, "results");
        var spills = Directory.Exists(results) ? Directory.GetFiles(results, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList() : new List<string>();
        Holds("spilled-records", "reply:\n" + spilled + "\n--- files in the results folder: " + spills.Count + "\n" + string.Join("\n---\n", spills.Select(Raw)));

        var target = Path.Combine(_w.Root, "artifacts", "placement.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var toFile = Call("housecarl_records", new() { ["formids"] = new[] { Ref }, ["project"] = new Dictionary<string, object?> { ["form"] = "fields", ["fields"] = new[] { "Placement" }, ["depth"] = 2 }, ["to_file"] = target });
        Holds("to-file-records", "reply:\n" + toFile + "\n--- " + Raw(target));
    }

    // ---- the writing tools' replies -----------------------------------------------------------------------------------

    /// <summary>The writing tools as the app calls them: a dry run, a write to an Output Folder, a second write into the
    /// written folder, a forward dry run and the undo's remove; each reply, and the written files' bytes by hash
    /// (meta.ini's created= time canonicalized).</summary>
    [Fact]
    public void The_writing_tools_answer_as_recorded_and_write_the_recorded_bytes()
    {
        var o = Path.Combine(_w.Root, "out");
        Directory.CreateDirectory(o);
        var folder = Path.Combine(o, "houseCARL - WbBinder");
        var steps = new List<string>
        {
            "== apply dry run\n" + Transcript(() => Call("housecarl_apply", new() { ["ops"] = Move(70f), ["patch"] = "WbBinder", ["out_path"] = o, ["dry_run"] = true })),
            "== apply\n" + Transcript(() => Call("housecarl_apply", new() { ["ops"] = Move(71f), ["patch"] = "WbBinder", ["out_path"] = o })),
            "== files\n" + FolderDigest(folder),
            "== apply into\n" + Transcript(() => Call("housecarl_apply", new() { ["ops"] = Move(72f), ["into"] = folder })),
            "== files\n" + FolderDigest(folder),
            "== forward dry run\n" + Transcript(() => Call("housecarl_forward", new() { ["formids"] = new[] { Ref }, ["source"] = "HcWbWorld.esm", ["patch"] = "WbBinderFwd", ["dry_run"] = true })),
            "== remove\n" + Transcript(() => Call("housecarl_remove", new() { ["formids"] = new[] { Ref }, ["into"] = folder })),
            "== files\n" + FolderDigest(folder),
        };
        Holds("writing-tools", string.Join("\n", steps));
    }

    // ---- the service's opening ----------------------------------------------------------------------------------------

    /// <summary>What opening a service does to its data folder: the files there after the opening alone, and after one
    /// read.</summary>
    [Fact]
    public void Opening_a_service_and_one_read_make_the_recorded_files()
    {
        string Listing(string data) => Directory.Exists(data)
            ? string.Join("\n", Directory.GetFiles(data, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(data, f).Replace('\\', '/')).Order(StringComparer.Ordinal))
            : "(no folder)";
        var data = Path.Combine(_w.Root, "hcdata-open");
        var s = HousecarlCalls.Open(_w.DataDir, Mods, Profile, data, TestCorpus.Path);
        var opened = Listing(data);
        HousecarlCalls.Invoke(s, "housecarl_records", Placement(new[] { Ref }));
        s.Dispose();
        Holds("open-files", "after opening:\n" + opened + "\nafter one read and closing:\n" + Listing(data));
    }

    /// <summary>Each file of a folder: name, size and SHA-256; meta.ini's created= value is checked to be a time and
    /// canonicalized (the one value a write may change), every other byte hashed as written.</summary>
    internal static string FolderDigest(string folder)
    {
        if (!Directory.Exists(folder)) return "(no folder)";
        return string.Join("\n", Directory.GetFiles(folder).Order(StringComparer.Ordinal).Select(f =>
        {
            var bytes = File.ReadAllBytes(f);
            if (Path.GetFileName(f).Equals("meta.ini", StringComparison.OrdinalIgnoreCase)) bytes = MetaIni.CanonicalCreated(bytes);
            return $"{Path.GetFileName(f)} {bytes.Length} {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant()}";
        }));
    }

    static SortedDictionary<string, string> Files(string root) => new(Directory.GetFiles(root, "*", SearchOption.AllDirectories)
        .ToDictionary(f => f, f => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))), StringComparer.OrdinalIgnoreCase);
}

/// <summary>The one value a written mod's meta.ini may change between two writes of the same fix: its created= time.</summary>
internal static class MetaIni
{
    static readonly Regex Created = new(@"^created=(?<v>[^\r\n]*)(?=\r?\n|\z)", RegexOptions.Multiline);

    /// <summary>The bytes with each created= value's digits replaced by 0, after checking the value is a time; its shape
    /// (separators, precision, zone) and every other byte are kept, so a value that is not a time, or a time written in
    /// another shape, differs. Read as Latin-1 so every byte round-trips.</summary>
    internal static byte[] CanonicalCreated(byte[] bytes)
    {
        var text = System.Text.Encoding.Latin1.GetString(bytes);
        var canon = Created.Replace(text, m => DateTimeOffset.TryParse(m.Groups["v"].Value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out _)
            ? "created=" + Regex.Replace(m.Groups["v"].Value, "[0-9]", "0") : m.Value);
        return canon == text ? bytes : System.Text.Encoding.Latin1.GetBytes(canon);
    }
}

using System.Text.Json;
using SkyWright.Core;
using SkyWright.Patch;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Xunit;

namespace WorkbenchTests;

/// <summary>#1206: a plugin excluded for a record Mutagen cannot parse still touches records. Its overrides are
/// retained as header facts so writes that would copy a lower winner can refuse before any file changes.</summary>
[Trait("tier", "integration")]
public sealed class ExcludedPluginTouchTests : IDisposable
{
    const string BadName = "HcExBad.esp";
    const string CleanName = "HcExClean.esp";
    const string LateName = "HcExLate.esp";
    const string BrokenName = "HcExBroken.esp";   // the bad plugin cut short, so its record headers cannot be walked either
    const string GarbageName = "HcExGarbage.esp"; // not a plugin at all, so it cannot be opened

    readonly string _root = Path.Combine(Path.GetTempPath(), "hc-excluded-touch-" + Guid.NewGuid().ToString("N"));
    readonly LoadOrderService _svc;
    readonly FormKey _overridden;   // the master's weapon the bad plugin overrides
    readonly FormKey _overriddenLater;   // a master weapon the bad plugin overrides and a later plugin overrides again
    readonly FormKey _untouched;    // the master's keyword nothing else touches
    readonly FormKey _badOwn;       // a keyword the bad plugin defines
    readonly FormKey _cell;         // the master's interior cell the bad plugin overrides
    readonly FormKey _badRef;       // a placed object in that cell the bad plugin overrides
    readonly FormKey _cleanRef;     // a placed object in that cell the bad plugin does not touch
    readonly FormKey _plainCell;    // a master interior cell the bad plugin overrides, with no partial form above it
    readonly FormKey _cleanWeapon;  // the clean plugin's weapon, keyworded with the bad plugin's own keyword
    readonly FormKey _injected;     // a keyword the bad plugin injects under the master's FormID space
    readonly FormKey _missing;      // a master FormID no plugin defines
    readonly FormKey _lateWeapon;   // the late plugin's weapon, keyworded with the injected and the missing keyword

    public ExcludedPluginTouchTests()
    {
        HousecarlRulebook.Use(TestCorpus.Path);
        Directory.CreateDirectory(Path.Combine(_root, "game", "Data"));
        var master = new SkyrimMod(new ModKey("HcExMaster", ModType.Master), SkyrimRelease.SkyrimSE);
        var weapon = master.Weapons.AddNew(); weapon.EditorID = "HcExWeapon";
        weapon.BasicStats = new WeaponBasicStats { Damage = 10, Weight = 1 };
        var weapon2 = master.Weapons.AddNew(); weapon2.EditorID = "HcExWeaponLate";
        weapon2.BasicStats = new WeaponBasicStats { Damage = 10, Weight = 1 };
        var kw = master.Keywords.AddNew(); kw.EditorID = "HcExKeyword";
        _overridden = weapon.FormKey; _overriddenLater = weapon2.FormKey; _untouched = kw.FormKey;
        var cell = new Cell(master.GetNextFormKey(), SkyrimRelease.SkyrimSE) { EditorID = "HcExCell" };
        var refA = new PlacedObject(master.GetNextFormKey(), SkyrimRelease.SkyrimSE) { EditorID = "HcExRefBad" };
        var refB = new PlacedObject(master.GetNextFormKey(), SkyrimRelease.SkyrimSE) { EditorID = "HcExRefClean" };
        refA.Base.SetTo(weapon.FormKey); refB.Base.SetTo(weapon.FormKey);
        cell.Temporary.Add(refA); cell.Temporary.Add(refB);
        var block = new CellBlock { BlockNumber = 1, GroupType = GroupTypeEnum.InteriorCellBlock };
        var sub = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        var plainCell = new Cell(master.GetNextFormKey(), SkyrimRelease.SkyrimSE) { EditorID = "HcExPlainCell" };
        var refC = new PlacedObject(master.GetNextFormKey(), SkyrimRelease.SkyrimSE) { EditorID = "HcExRefPlain" };
        refC.Base.SetTo(weapon.FormKey);
        plainCell.Temporary.Add(refC);
        sub.Cells.Add(cell); sub.Cells.Add(plainCell); block.SubBlocks.Add(sub); master.Cells.Records.Add(block);
        _cell = cell.FormKey; _badRef = refA.FormKey; _cleanRef = refB.FormKey; _plainCell = plainCell.FormKey;
        master.Keywords.Add(new Keyword(new FormKey(master.ModKey, 0x1A00), SkyrimRelease.SkyrimSE) { EditorID = "HcExMasterFarKeyword" });   // so a compaction of the master renumbers

        var bad = new SkyrimMod(ModKey.FromNameAndExtension(BadName), SkyrimRelease.SkyrimSE);
        ((IWeapon)WriteEngine.GenericGetOrAddAsOverride(bad, weapon)).BasicStats = new WeaponBasicStats { Damage = 99, Weight = 1 };
        ((IWeapon)WriteEngine.GenericGetOrAddAsOverride(bad, weapon2)).BasicStats = new WeaponBasicStats { Damage = 99, Weight = 1 };
        WriteEngine.GenericGetOrAddAsOverride(bad, refA, master.ToImmutableLinkCache());   // carries the cell override with it
        WriteEngine.GenericGetOrAddAsOverride(bad, refC, master.ToImmutableLinkCache());
        var badKw = bad.Keywords.AddNew(); badKw.EditorID = "HcExBadKeyword";
        _badOwn = badKw.FormKey;
        bad.Packages.AddNew().EditorID = "HcExBadPackage";
        _injected = new FormKey(master.ModKey, 0xA00);
        bad.Keywords.Add(new Keyword(_injected, SkyrimRelease.SkyrimSE) { EditorID = "HcExInjectedKeyword" });
        _missing = new FormKey(master.ModKey, 0xA01);

        var clean = new SkyrimMod(ModKey.FromNameAndExtension(CleanName), SkyrimRelease.SkyrimSE);
        var cw = clean.Weapons.AddNew(); cw.EditorID = "HcExCleanWeapon";
        _cleanWeapon = cw.FormKey;
        cw.Keywords = new Noggog.ExtendedList<IFormLinkGetter<IKeywordGetter>> { badKw.ToLink() };
        clean.Keywords.Add(new Keyword(new FormKey(clean.ModKey, 0x1A00), SkyrimRelease.SkyrimSE) { EditorID = "HcExFarKeyword" });   // past the light range, so a compaction renumbers

        var late = new SkyrimMod(ModKey.FromNameAndExtension(LateName), SkyrimRelease.SkyrimSE);
        ((IWeapon)WriteEngine.GenericGetOrAddAsOverride(late, weapon2)).BasicStats = new WeaponBasicStats { Damage = 50, Weight = 1 };
        var lw = late.Weapons.AddNew(); lw.EditorID = "HcExLateWeapon";
        _lateWeapon = lw.FormKey;
        lw.Keywords = new Noggog.ExtendedList<IFormLinkGetter<IKeywordGetter>> { _injected.ToLink<IKeywordGetter>(), _missing.ToLink<IKeywordGetter>() };
        // A partial form of the cell above the excluded plugin, so the cell's winner stays the master's copy below both.
        var lateBlock = new CellBlock { BlockNumber = 1, GroupType = GroupTypeEnum.InteriorCellBlock };
        var lateSub = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        lateSub.Cells.Add(new Cell(cell.FormKey, SkyrimRelease.SkyrimSE) { EditorID = cell.EditorID, MajorRecordFlagsRaw = 0x4000 });
        lateBlock.SubBlocks.Add(lateSub); late.Cells.Records.Add(lateBlock);

        var mods = Path.Combine(_root, "inst", "mods");
        string Place(string mod, SkyrimMod m, params ISkyrimModGetter[] order)
        {
            Directory.CreateDirectory(Path.Combine(mods, mod));
            var path = Path.Combine(mods, mod, m.ModKey.FileName);
            m.BeginWrite.ToPath(path).WithLoadOrder(order).Write();
            return path;
        }
        Place("MasterMod", master);
        var badPath = Place("BadMod", bad, master);
        OverstatePkcuLength(badPath);
        Directory.CreateDirectory(Path.Combine(mods, "BrokenMod"));
        File.WriteAllBytes(Path.Combine(mods, "BrokenMod", BrokenName), OverstateNestedGroup(File.ReadAllBytes(badPath)));
        Place("CleanMod", clean, master, bad);
        Place("LateMod", late, master);
        Directory.CreateDirectory(Path.Combine(mods, "GarbageMod"));
        File.WriteAllBytes(Path.Combine(mods, "GarbageMod", GarbageName), new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });

        var inst = Path.Combine(_root, "inst");
        File.WriteAllText(Path.Combine(inst, "ModOrganizer.ini"),
            "[General]\r\ngameName=Skyrim Special Edition\r\nselected_profile=@ByteArray(Default)\r\ngamePath=@ByteArray("
            + Path.Combine(_root, "game").Replace(@"\", @"\\") + ")\r\n");
        var prof = Path.Combine(inst, "profiles", "Default");
        Directory.CreateDirectory(prof);
        var names = new[] { master.ModKey.FileName.String, BadName, BrokenName, CleanName, LateName, GarbageName };
        File.WriteAllText(Path.Combine(prof, "loadorder.txt"), "# header\r\n" + string.Join("\r\n", names) + "\r\n");
        File.WriteAllText(Path.Combine(prof, "plugins.txt"), string.Join("", names.Select(n => "*" + n + "\r\n")));
        File.WriteAllText(Path.Combine(prof, "modlist.txt"), "# header\r\n+GarbageMod\r\n+LateMod\r\n+CleanMod\r\n+BrokenMod\r\n+BadMod\r\n+MasterMod\r\n");
        _svc = LoadOrderService.WithInstance(inst, 0, new UserConfigStore(Path.Combine(_root, "user.json")));
    }

    public void Dispose()
    {
        _svc.Dispose();
        try { Directory.Delete(_root, true); } catch { /* temp cleanup best-effort */ }
    }

    /// <summary>Overstate the first PKCU subrecord's length so Mutagen throws mid-enumeration; the record headers stay intact.</summary>
    static void OverstatePkcuLength(string path)
    {
        var b = File.ReadAllBytes(path);
        for (int i = 0; i < b.Length - 6; i++)
        {
            if (b[i] != (byte)'P' || b[i + 1] != (byte)'K' || b[i + 2] != (byte)'C' || b[i + 3] != (byte)'U') continue;
            BitConverter.GetBytes((ushort)99).CopyTo(b, i + 4);
            File.WriteAllBytes(path, b);
            return;
        }
        Assert.Fail("Mutagen wrote no PKCU subrecord for the package");
    }

    /// <summary>Overstate the cell's temporary-children GRUP (type 9) so a header walk runs off the end; the top-level groups stay intact, so the file still opens.</summary>
    static byte[] OverstateNestedGroup(byte[] b)
    {
        for (int i = 0; i < b.Length - 16; i++)
        {
            if (b[i] != (byte)'G' || b[i + 1] != (byte)'R' || b[i + 2] != (byte)'U' || b[i + 3] != (byte)'P' || BitConverter.ToInt32(b, i + 12) != 9) continue;
            BitConverter.GetBytes(0x7FFFFFFF).CopyTo(b, i + 4);
            return b;
        }
        Assert.Fail("Mutagen wrote no temporary-children group for the cell");
        return b;
    }

    static string Fid(FormKey fk) => FormIdToken.Of(fk);


    string[] Snapshot() => Directory.GetFiles(_root, "*", SearchOption.AllDirectories)
        .Select(p => Path.GetRelativePath(_root, p) + " " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(p))))
        .Concat(Directory.GetDirectories(_root, "*", SearchOption.AllDirectories).Select(p => "directory " + Path.GetRelativePath(_root, p)))
        .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    void Warm() => RecordsTools.Records(_svc, formids: new[] { Fid(_untouched) }, project: new() { form = "summary" });
    static JsonElement Edits(FormKey key, string field, object value) => JsonSerializer.SerializeToElement(new[]
        { new { formid = Fid(key), field_path = field, value } });
    string Apply(FormKey key, string? patch = "ExGuard", string? into = null) =>
        ApplyTools.Apply(_svc, ops: Edits(key, "EditorID", "HcExEdited"), patch: patch, into: into);

    void RefusedWithoutChangingFiles(Func<string> call, FormKey key)
    {
        Warm();
        var before = Snapshot();
        var result = call();
        Assert.Contains(Fid(key), result);
        Assert.Contains("also touched by " + BadName, result);
        Assert.Contains("this write could undo", result);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void ActualDefaultApplyRefusesAnExcludedTouchWithoutChangingFiles() =>
        RefusedWithoutChangingFiles(() => Apply(_overridden), _overridden);

    [Fact]
    public void FileSnapshotAlsoDetectsAnEmptyOutputFolder()
    {
        Warm(); var before = Snapshot();
        Directory.CreateDirectory(Path.Combine(_root, "empty-output"));
        Assert.NotEqual(before, Snapshot());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DryRunStillRefusesAnExcludedTouch(bool forward) =>
        RefusedWithoutChangingFiles(() => forward
            ? ForwardTools.Forward(_svc, formids: new[] { Fid(_overridden) }, source: "HcExMaster.esm", patch: "DryForward", dry_run: true)
            : ApplyTools.Apply(_svc, ops: Edits(_overridden, "EditorID", "DryEdited"), patch: "DryApply", dry_run: true), _overridden);

    [Fact]
    public void InPlaceWinnerCopyFromStillRefusesTheExcludedSource() =>
        RefusedWithoutChangingFiles(() => ApplyTools.Apply(_svc, in_place: CleanName, acknowledge: true,
            ops: JsonSerializer.SerializeToElement(new[] {
                new { formid = Fid(_cleanWeapon), field_path = "BasicStats", op = "CopyFrom", from = Fid(_overridden) }
            })), _overridden);

    [Fact]
    public void NamingTheExcludedForwardSourceStillRefusesWithoutWriting() =>
        RefusedWithoutChangingFiles(() => ForwardTools.Forward(_svc, formids: new[] { Fid(_overridden) }, source: BadName, patch: "NamedExcluded"), _overridden);

    [Fact]
    public void ExtendingAnActivePatchBelowTheExcludedPluginConservativelyRefuses()
    {
        string profile = Path.Combine(_root, "inst", "profiles", "Default");
        string plugins = Path.Combine(profile, "plugins.txt");
        string enabled = File.ReadAllText(plugins);
        File.WriteAllText(plugins, enabled.Replace("*" + BadName, BadName));
        using (var seed = LoadOrderService.WithInstance(Path.Combine(_root, "inst"), 0, new UserConfigStore(Path.Combine(_root, "user.json"))))
            Assert.DoesNotContain("error:", ApplyTools.Apply(seed, patch: "BelowExcluded", ops: Edits(_overridden, "EditorID", "EarlierPatch")));
        string path = Directory.GetFiles(Path.Combine(_root, "inst", "mods"), "BelowExcluded.esp", SearchOption.AllDirectories).Single();
        File.WriteAllText(plugins, enabled.Replace("*" + BadName, "*BelowExcluded.esp\n*" + BadName));
        string order = Path.Combine(profile, "loadorder.txt");
        File.WriteAllText(order, File.ReadAllText(order).Replace(BadName, "BelowExcluded.esp\n" + BadName));
        string mods = Path.Combine(profile, "modlist.txt");
        File.WriteAllText(mods, "+" + Path.GetFileName(Path.GetDirectoryName(path)) + "\n" + File.ReadAllText(mods));
        using var svc = LoadOrderService.WithInstance(Path.Combine(_root, "inst"), 0, new UserConfigStore(Path.Combine(_root, "user.json")));
        RecordsTools.Records(svc, formids: new[] { Fid(_untouched) });
        var before = Snapshot();
        string result = ApplyTools.Apply(svc, into: Path.GetFileName(path), ops: Edits(_overridden, "EditorID", "RefusedEdit"));
        Assert.Contains("also touched by " + BadName, result);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void ApplyingAnUntouchedChildRefusesItsExcludedParentWithoutChangingFiles() =>
        RefusedWithoutChangingFiles(() => Apply(_cleanRef), _cell);

    [Fact]
    public void ForwardingAnUntouchedChildRefusesItsExcludedParentWithoutChangingFiles() =>
        RefusedWithoutChangingFiles(() => ForwardTools.Forward(_svc, formids: new[] { Fid(_cleanRef) },
            source: "HcExMaster.esm", patch: "ExParentForward"), _cell);

    [Fact]
    public void CreatingAChildRefusesItsExcludedParentWithoutChangingFiles() =>
        RefusedWithoutChangingFiles(() => {
            var result = _svc.CreateRecordsBatch(new[] { new CreateOp {
                RecordType = "PlacedObject", Editorid = "HcExNewChild", Parent = Fid(_cell), Collection = "Temporary",
            } }, patchName: "ExParentCreate", into: null);
            return result.Error ?? "wrote a new child";
        }, _cell);

    [Fact]
    public void ActualForwardRefusesAnExcludedTouchWithoutChangingFiles() =>
        RefusedWithoutChangingFiles(() => ForwardTools.Forward(_svc, formids: new[] { Fid(_overridden) },
            source: "HcExMaster.esm", patch: "ExGuardForward"), _overridden);

    [Fact]
    public void ActualInPlaceForwardRefusesAnExcludedTouchWithoutChangingFiles() =>
        RefusedWithoutChangingFiles(() => ForwardTools.Forward(_svc, formids: new[] { Fid(_overridden) },
            source: "HcExMaster.esm", in_place: CleanName, acknowledge: true), _overridden);

    [Fact]
    public void ActualCopyFromWinnerRefusesTheExcludedSourceWithoutChangingFiles() =>
        RefusedWithoutChangingFiles(() => ApplyTools.Apply(_svc, patch: "ExGuardCopy", ops: JsonSerializer.SerializeToElement(new[] {
            new { formid = Fid(_cleanWeapon), field_path = "BasicStats", op = "CopyFrom", from = Fid(_overridden) }
        })), _overridden);

    [Fact]
    public void AnExistingPatchAndItsMetadataStayUnchangedAfterRefusal()
    {
        var seed = Apply(_untouched, patch: "ExGuardExisting");
        Assert.DoesNotContain("error:", seed);
        var path = Directory.GetFiles(Path.Combine(_root, "inst", "mods"), "ExGuardExisting*.esp", SearchOption.AllDirectories).Single();
        RefusedWithoutChangingFiles(() => Apply(_overridden, patch: null, into: Path.GetFileName(path)), _overridden);
    }

    [Fact]
    public void AnUnrelatedKeyAndALaterReadableWinnerRemainWritable()
    {
        foreach (var (key, name) in new[] { (_untouched, "ExControlUnrelated"), (_overriddenLater, "ExControlLater") })
        {
            var result = Apply(key, patch: name);
            Assert.DoesNotContain("error:", result);
            var path = Directory.GetFiles(Path.Combine(_root, "inst", "mods"), name + "*.esp", SearchOption.AllDirectories).Single();
            using var patch = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE);
            Assert.Equal("HcExEdited", patch.EnumerateMajorRecords().Single(r => r.FormKey == key).EditorID);
        }
    }

    [Theory]
    [InlineData("apply")]
    [InlineData("dry-run")]
    [InlineData("forward")]
    [InlineData("in-place")]
    [InlineData("forward-in-place")]
    [InlineData("create")]
    public void WritesNameExcludedPluginsWhoseHeaderKeysAreUnknown(string lane)
    {
        string result = lane switch
        {
            "forward" => ForwardTools.Forward(_svc, formids: new[] { Fid(_untouched) }, source: "HcExMaster.esm", patch: "UnknownForward"),
            "forward-in-place" => ForwardTools.Forward(_svc, formids: new[] { Fid(_untouched) }, source: "HcExMaster.esm", in_place: CleanName, acknowledge: true),
            "in-place" => ApplyTools.Apply(_svc, in_place: CleanName, acknowledge: true, ops: Edits(_cleanWeapon, "EditorID", "UnknownEdited")),
            "create" => Create(),
            _ => ApplyTools.Apply(_svc, patch: "UnknownApply", dry_run: lane == "dry-run", ops: Edits(_untouched, "EditorID", "UnknownEdited")),
        };
        Assert.DoesNotContain("error:", result);
        Assert.Contains("writes are not checked against", result);
        Assert.Contains("Repair or disable", result);
        Assert.Contains(BrokenName, result);
        Assert.Contains(GarbageName, result);
        Assert.Contains("could undo", result);

        string Create()
        {
            var made = _svc.CreateRecordsBatch(new[] { new CreateOp { RecordType = "Keyword", Editorid = "UnknownNewKeyword" } }, "UnknownCreate", into: null);
            Assert.True(made.Success, made.Error);
            return made.Warning ?? "";
        }
    }

    [Fact]
    public void ExplicitInPlaceApplyDoesNotCopyTheLowerWinnerAndRemainsAllowed()
    {
        var result = ApplyTools.Apply(_svc, in_place: "HcExMaster.esm", acknowledge: true,
            ops: Edits(_overridden, "EditorID", "HcExInPlaceEdited"));
        Assert.DoesNotContain("error:", result);
        using var master = SkyrimMod.CreateFromBinaryOverlay(Path.Combine(_root, "inst", "mods", "MasterMod", "HcExMaster.esm"), SkyrimRelease.SkyrimSE);
        Assert.Equal("HcExInPlaceEdited", master.Weapons.Single(r => r.FormKey == _overridden).EditorID);
    }

    [Fact]
    public void KeysDefinedOnlyByTheExcludedPluginHaveNoReadableWriteSource()
    {
        Warm(); var before = Snapshot();
        foreach (var key in new[] { _badOwn, _injected })
        {
            var result = Apply(key);
            Assert.Contains("defined only by " + BadName, result);
            Assert.Contains("no readable version", result);
        }
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void AnExcludedDependentRefusesInPlaceCompactionBeforeAnyWrite()
    {
        Warm(); var before = Snapshot();
        var result = WriteTools.CompactPlugin(_svc, source: "HcExMaster.esm", esl: true, in_place: true, acknowledge: true);
        Assert.Contains("could not fully read " + BadName, result);
        Assert.Contains("refused", result);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void AnExcludedPluginThatDoesNotMasterTheTransformDoesNotBlockIt()
    {
        var result = WriteTools.CompactPlugin(_svc, source: CleanName, esl: true, in_place: true, acknowledge: true);
        Assert.DoesNotContain("could not fully read", result);
        Assert.DoesNotContain("refused", result);
        Assert.Contains("compacted " + CleanName + " IN PLACE", result);
    }

    [Fact]
    public void NestedHeaderKeysAndAPartialAboveTheExcludedCopyStillRefuse()
    {
        RefusedWithoutChangingFiles(() => Apply(_badRef, patch: "ExNested"), _badRef);
        // The later partial CELL does not supersede the excluded full copy; S48's actual winner is used.
        RefusedWithoutChangingFiles(() => Apply(_cell, patch: "ExCell"), _cell);
    }

    [Fact]
    public void AFailedNestedHeaderWalkPublishesNoPartialTouchList()
    {
        var mods = Path.Combine(_root, "inst", "mods");
        using var resolver = LoadOrderResolver.Build(new[] {
            Path.Combine(mods, "MasterMod", "HcExMaster.esm"), Path.Combine(mods, "BadMod", BadName),
            Path.Combine(mods, "BrokenMod", BrokenName), Path.Combine(mods, "LateMod", LateName)
        });
        var view = resolver.Capture();
        Assert.Equal(new[] { BadName }, view.ExcludedTouchers(_badRef));
        Assert.Empty(view.ExcludedTouchers(_cleanRef));
        Assert.Empty(view.ExcludedTouchers(_overriddenLater));
        Assert.Contains("record headers could not be listed", view.ExcludedPlugins[BrokenName]);
        Assert.ThrowsAny<Exception>(() => RecordHeaderKeys.Read(Path.Combine(mods, "BrokenMod", BrokenName)));
    }

    /// <summary>Allow editing's master check (round 7 review, should-fix 5): a plugin the index excluded for a record it
    /// cannot parse still has its header read, so a plugin built on the one written into is found; only a plugin that
    /// cannot be opened is listed as unread.</summary>
    [Fact]
    public void TheMasterCheckReadsTheHeaderOfAParseExcludedPlugin()
    {
        var mods = Path.Combine(_root, "inst", "mods");
        using var resolver = LoadOrderResolver.Build(new[] {
            Path.Combine(mods, "MasterMod", "HcExMaster.esm"), Path.Combine(mods, "BadMod", BadName),
            Path.Combine(mods, "LateMod", LateName), Path.Combine(mods, "GarbageMod", GarbageName)
        });
        Assert.True(resolver.ExcludedPlugins.ContainsKey(BadName), "the fixture's bad plugin is not excluded");
        var found = Workbench.ExistingPlugin.BuiltOn(resolver, new[] { "HcExMaster.esm", BadName, LateName, GarbageName }, "HcExMaster.esm");
        Assert.Contains(BadName, found.On);
        Assert.DoesNotContain(BadName, found.Unread);
        Assert.Equal(new[] { GarbageName }, found.Unread);
    }

    [Fact]
    public void AZeroLengthGroupIsRejectedInsteadOfPreventingProgress()
    {
        var path = Path.Combine(_root, "ZeroGroup.esp");
        var bytes = File.ReadAllBytes(Path.Combine(_root, "inst", "mods", "BadMod", BadName));
        int group = 24 + BitConverter.ToInt32(bytes, 4);
        Assert.Equal("GRUP", System.Text.Encoding.ASCII.GetString(bytes, group, 4));
        BitConverter.GetBytes(0).CopyTo(bytes, group + 4);
        File.WriteAllBytes(path, bytes);
        Assert.ThrowsAny<Exception>(() => RecordHeaderKeys.Read(path));
    }

    void SelectOrder(params string[] names) => File.WriteAllText(
        Path.Combine(_root, "inst", "profiles", "Default", "plugins.txt"),
        string.Join("", names.Select(n => "*" + n + "\r\n")));

    string ModPath(string mod, string plugin) => Path.Combine(_root, "inst", "mods", mod, plugin);

    static void SetCellFlags(string path, FormKey cell, uint flags)
    {
        var bytes = File.ReadAllBytes(path);
        for (int p = 0; p + 24 <= bytes.Length; p++)
            if (bytes.AsSpan(p, 4).SequenceEqual("CELL"u8)
                && (BitConverter.ToUInt32(bytes, p + 12) & 0xFFFFFF) == cell.ID)
            {
                BitConverter.GetBytes(flags).CopyTo(bytes, p + 8);
                File.WriteAllBytes(path, bytes);
                return;
            }
        Assert.Fail("fixture CELL not found");
    }

    [Fact]
    public void AnExcludedFullDefinerBelowOnlyReadablePartialStillRefusesTheWrite()
    {
        var path = ModPath("MasterMod", "HcExMaster.esm");
        var master = SkyrimMod.CreateFromBinary(path, SkyrimRelease.SkyrimSE);
        master.Packages.AddNew();
        master.BeginWrite.ToPath(path).WithNoLoadOrder().Write();
        OverstatePkcuLength(path);
        SelectOrder("HcExMaster.esm", LateName);
        Warm();
        var before = Snapshot();
        var result = Apply(_cell);
        Assert.Contains(Fid(_cell), result);
        Assert.Contains("HcExMaster.esm", result);
        Assert.Contains("excluded", result);
        Assert.Contains("this write could undo", result);
        Assert.Equal(before, Snapshot());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExcludedPartialAndFullCopiesKeepReadableWinnerPositions(bool excludedPartial)
    {
        SetCellFlags(ModPath("BadMod", BadName), _cell, excludedPartial ? 0x4000u : 0u);
        SelectOrder("HcExMaster.esm", BadName, LateName);
        using (var resolver = LoadOrderResolver.Build(new[] {
            ModPath("MasterMod", "HcExMaster.esm"), ModPath("BadMod", BadName), ModPath("LateMod", LateName) }))
        {
            var view = resolver.Capture();
            Assert.Equal("HcExMaster.esm", view.ResolveWinner(_cell)!.Value.WinnerPlugin);
            Assert.Equal(0, view.WinnerAt(_cell));
            Assert.Equal(excludedPartial ? Array.Empty<string>() : new[] { BadName }, view.ExcludedTouchers(_cell));
        }
        if (!excludedPartial) RefusedWithoutChangingFiles(() => Apply(_cell), _cell);
        else
        {
            var result = Apply(_cell);
            Assert.DoesNotContain("error:", result);
            var path = Directory.GetFiles(Path.Combine(_root, "inst", "mods"), "ExGuard*.esp", SearchOption.AllDirectories).Single();
            using var written = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE);
            var cell = written.EnumerateMajorRecords().OfType<ICellGetter>().Single(c => c.FormKey == _cell);
            Assert.Equal("HcExEdited", cell.EditorID);
            Assert.Equal(0, cell.MajorRecordFlagsRaw & 0x4000);
        }
    }

    [Fact]
    public void AReadableFullCellAfterTheExcludedFullCopyRemainsWritable()
    {
        SetCellFlags(ModPath("LateMod", LateName), _cell, 0);
        SelectOrder("HcExMaster.esm", BadName, LateName);
        using var resolver = LoadOrderResolver.Build(new[] {
            ModPath("MasterMod", "HcExMaster.esm"), ModPath("BadMod", BadName), ModPath("LateMod", LateName) });
        var view = resolver.Capture();
        Assert.Equal(LateName, view.ResolveWinner(_cell)!.Value.WinnerPlugin);
        Assert.Equal(1, view.WinnerAt(_cell));
        Assert.Empty(view.ExcludedTouchers(_cell));
        Assert.DoesNotContain("error:", Apply(_cell));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MemoryFailureDuringExcludedMasterClassificationEscapes(bool wrapped)
    {
        var mods = Path.Combine(_root, "inst", "mods");
        using var resolver = LoadOrderResolver.Build(new[] {
            Path.Combine(mods, "MasterMod", "HcExMaster.esm"), Path.Combine(mods, "BadMod", BadName)
        });
        var oom = new OutOfMemoryException("S47 classification fault");
        Exception fault = wrapped ? new System.Reflection.TargetInvocationException(oom) : oom;
        Assert.Throws<OutOfMemoryException>(() => RemapEngine.IdentifyExternalReferencers(resolver,
            new HashSet<FormKey> { _overridden }, new ClassificationFaultSet(fault), readDeclaredMasters: true));
    }

    // The public transform-set predicate throws only while an excluded plugin's master table is classified.
    sealed class ClassificationFaultSet(Exception fault) : IReadOnlySet<string>
    {
        readonly HashSet<string> _set = new(StringComparer.OrdinalIgnoreCase) { "HcExMaster.esm" };
        bool _seenBad;
        public bool Contains(string item)
        {
            if (item == BadName) _seenBad = true;
            if (_seenBad && _set.Contains(item)) throw fault;
            return _set.Contains(item);
        }
        public int Count => _set.Count;
        public IEnumerator<string> GetEnumerator() => _set.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        public bool IsProperSubsetOf(IEnumerable<string> other) => _set.IsProperSubsetOf(other);
        public bool IsProperSupersetOf(IEnumerable<string> other) => _set.IsProperSupersetOf(other);
        public bool IsSubsetOf(IEnumerable<string> other) => _set.IsSubsetOf(other);
        public bool IsSupersetOf(IEnumerable<string> other) => _set.IsSupersetOf(other);
        public bool Overlaps(IEnumerable<string> other) => _set.Overlaps(other);
        public bool SetEquals(IEnumerable<string> other) => _set.SetEquals(other);
    }

    [Fact]
    public void RemovingThePatchCopyRestoresItsPreApplyBytesDespiteAnExcludedTouch()
    {
        var seed = Apply(_untouched, patch: "ExUndo");
        Assert.DoesNotContain("error:", seed);
        var path = Directory.GetFiles(Path.Combine(_root, "inst", "mods"), "ExUndo*.esp", SearchOption.AllDirectories).Single();
        var baseline = File.ReadAllBytes(path);
        var plugins = Path.Combine(_root, "inst", "profiles", "Default", "plugins.txt");
        var enabled = File.ReadAllBytes(plugins);
        // Plant the copy while the faulty override is disabled, then put the original order back for undo.
        File.WriteAllText(plugins, File.ReadAllText(plugins).Replace("*" + BadName, BadName));
        using (var beforeExclusion = LoadOrderService.WithInstance(Path.Combine(_root, "inst"), 0,
                   new UserConfigStore(Path.Combine(_root, "user.json"))))
        {
            var added = ApplyTools.Apply(beforeExclusion, into: Path.GetFileName(path),
                ops: Edits(_overridden, "EditorID", "HcExUndoAdded"));
            Assert.DoesNotContain("error:", added);
        }
        File.WriteAllBytes(plugins, enabled);
        using var undo = LoadOrderService.WithInstance(Path.Combine(_root, "inst"), 0,
            new UserConfigStore(Path.Combine(_root, "user.json")));
        RecordsTools.Records(undo, formids: new[] { Fid(_untouched) });
        var otherBefore = Snapshot().Where(s => !s.StartsWith(Path.GetRelativePath(_root, path) + " ", StringComparison.Ordinal)).ToArray();
        var result = RemoveTools.Remove(undo, formids: new[] { Fid(_overridden) }, into: Path.GetFileName(path));
        Assert.DoesNotContain("error:", result);
        Assert.Equal(baseline, File.ReadAllBytes(path));
        var otherAfter = Snapshot().Where(s => !s.StartsWith(Path.GetRelativePath(_root, path) + " ", StringComparison.Ordinal)).ToArray();
        Assert.Equal(otherBefore, otherAfter);
        using var patch = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE);
        Assert.DoesNotContain(patch.EnumerateMajorRecords(), r => r.FormKey == _overridden);
        Assert.Contains(patch.EnumerateMajorRecords(), r => r.FormKey == _untouched);
    }
}

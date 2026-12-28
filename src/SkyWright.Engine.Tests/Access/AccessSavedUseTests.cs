using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Xunit;

namespace SkyWright.Engine.Tests.Access;

// Plan 13.231 (2), (3) and (5): what another build of SkyWright saved is removed when a scan starts, and nothing else ever is: no file
// the savers do not name, nothing behind a link, nothing while a scan uses the folder. A scan that cannot take its place keeps off it.
public sealed class AccessSavedUseTests : IDisposable
{
    const string Hall = "0133C8:Skyrim.esm", Den = "0133C9:Skyrim.esm";
    readonly string _root = Directory.CreateTempSubdirectory("sw-saved-use-").FullName;
    readonly List<string> _links = new();
    string Dir => Path.Combine(_root, "saved");
    string Outside => Path.Combine(_root, "outside");
    public void Dispose()
    {
        foreach (var l in _links) if (Directory.Exists(l)) Directory.Delete(l);   // the link alone, never what it points at
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    static string Hex(char c, int n) => new(c, n);
    static readonly string Old = Hex('0', 16), D = Hex('a', 64), Reading = $"a.esp.rooms.{D}.extract";
    static Dictionary<string, string> Parts(string build) => new() { ["build engine"] = build + "-engine", ["build reader"] = build + "-reader", ["options"] = "o" };
    static string SaveRoom(string dir, string room, string build) => AccessSavedResults.Save(dir, new AccessSavedRoom(room, "Hall", Parts(build), true, "[]", []));
    AccessSavedUse Take(string build, TimeSpan? wait = null) => AccessSavedUse.Take(Dir, build + "-engine", build + "-reader", wait);
    static string Put(string dir, string relative)
    {
        string p = Path.Combine(dir, relative.Replace('/', '\\'));
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, relative);
        return p;
    }
    static HashSet<string> Files(string dir) => Directory.Exists(dir) ? Directory.GetFiles(dir, "*", SearchOption.AllDirectories).ToHashSet(StringComparer.Ordinal) : [];
    static long Bytes(IEnumerable<string> files) => files.Sum(f => new FileInfo(f).Length);

    /// <summary>The savers' own forms, written out here apart from the code that makes and tests the names.</summary>
    static readonly Regex OwnForm = new(@"\\(plugins\\[0-9a-f]{16}\\[^\\]+\.es[pml]\.(whole|rooms|rooms-outdoors-whole)\.[0-9a-f]{64}\.extract|models\\([0-9a-f]{16}\\)?motion-v2\\([0-9A-F])\\(\.writer|\4[0-9A-F]{63}\.bin(\.[0-9a-f]{32}\.tmp)?)|[0-9A-Fa-f]{6}_[^\\]+\.es[pml]\\[0-9a-f]{64}\.json)(\.\d+-[0-9a-f]{32}\.saving)?\z");

    /// <summary>A clean-up by the new build: every file that went had the savers' own form, and they are the ones it says it removed.</summary>
    AccessSavedUse CleanedByNew(params string[] gone)
    {
        var before = Files(Dir); var outside = Files(Outside); long bytes = Bytes(gone);
        var use = Take("new");
        var went = before.Except(Files(Dir)).Order().ToList();
        Assert.All(went, f => Assert.Matches(OwnForm, f));
        Assert.Equal(gone.Order(), went);
        Assert.Equal(went, use.Removed.Order());
        Assert.Equal(bytes, use.RemovedBytes);
        Assert.Equal(outside, Files(Outside));
        return use;
    }

    [Fact]
    public void Only_what_another_build_saved_is_removed_and_files_with_look_alike_names_are_left_and_listed()
    {
        string damaged = SaveRoom(Dir, Den, "old"); File.WriteAllText(damaged, "cut");
        string[] gone =
        [
            SaveRoom(Dir, Hall, "old"), damaged, Put(Dir, $"plugins/{Old}/{Reading}"), Put(Dir, $"plugins/{Old}/my_mod-2.esm.whole.{D}.extract"),
            Put(Dir, $"plugins/{Old}/a.esl.rooms-outdoors-whole.{D}.extract"), Put(Dir, $"plugins/{Old}/{Reading}.123-{Hex('b', 32)}.saving"),
        ];
        string[] ours =
        [
            SaveRoom(Dir, Hall, "new"), Put(Dir, $"plugins/{AccessExtractStore.Build[..16]}/{Reading}"), Put(Dir, $"models/motion-v1/B/{Hex('B', 64)}.bin"),
        ];
        string[] others =
        [
            Put(Dir, "notes.txt"), Put(Dir, $"{D}.json"), Put(Dir, $"plugins/{Reading}"), Put(Dir, $"plugins/mine/{Reading}"), Put(Dir, $"mine/{D}.json"),
            Put(Dir, $"plugins/{Old}/notes.txt"), Put(Dir, $"plugins/{Old}/notes.extract"), Put(Dir, $"plugins/{Old}/a.esp.extract"),
            Put(Dir, $"plugins/{Old}/a.esp.rooms.{Hex('a', 63)}.extract"), Put(Dir, $"plugins/{Old}/a.esp.rooms.{Hex('C', 64)}.extract"),
            Put(Dir, $"plugins/{Old}/a.esp.cells.{D}.extract"), Put(Dir, $"plugins/{Old}/a.txt.rooms.{D}.extract"), Put(Dir, $"plugins/{Old}/B.esp.rooms.{D}.extract"),
            Put(Dir, $"plugins/{Old}/my mod.esp.rooms.{D}.extract"), Put(Dir, $"plugins/{Old}/{Reading}.saving"), Put(Dir, $"plugins/{Old}/{Reading}.bak"),
            Put(Dir, $"plugins/{Old}/more/{Reading}"),
            Put(Dir, "0133C8_Skyrim.esm/notes.json"), Put(Dir, $"0133C8_Skyrim.esm/{Hex('a', 63)}.json"), Put(Dir, $"0133C8_Skyrim.esm/{D}.json.bak"),
            Put(Dir, $"0133C8_Skyrim.esm/more/{D}.json"), Put(Dir, $"0133C8_notes/{D}.json"),
        ];
        using (var use = CleanedByNew(gone))
        {
            Assert.Equal((AccessSavedCleaning.Done, null), (use.Cleaning, use.Off));
            Assert.Empty(use.Problems);
            Assert.Equal(others.Order(), use.NotOurs.Order());
            Assert.Equal(Bytes(ours.Concat(others)), use.Bytes);
        }
        using var again = CleanedByNew();
        Assert.Equal(AccessSavedCleaning.Done, again.Cleaning);
    }

    void Link(string at, string to) { _links.Add(at); Junction(at, to); }

    internal static void Junction(string at, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(at)!);
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{at}\" \"{to}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
        string said = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(Directory.Exists(at) && new DirectoryInfo(at).Attributes.HasFlag(FileAttributes.ReparsePoint), "the test could not make a junction, so this case did not run: " + said);
    }

    /// <summary>Folders that lead to another place, holding files named exactly as the savers name them.</summary>
    [Theory]
    [InlineData("plugins")]
    [InlineData("models")]
    [InlineData("plugins/0000000000000000")]
    [InlineData("models/motion-v2")]
    [InlineData("0133C8_Skyrim.esm")]
    [InlineData("mine")]
    public void Nothing_behind_a_link_is_measured_or_removed_and_the_link_is_named(string link)
    {
        string old = SaveRoom(Dir, Den, "old"), own = SaveRoom(Dir, Den, "new");
        string room = SaveRoom(Outside, Hall, "old");
        Put(Outside, $"{Old}/{Reading}"); Put(Outside, Reading); Put(Outside, $"{D}.json"); Put(Outside, $"motion-v1/3/{Hex('B', 64)}.bin");
        File.Copy(room, Path.Combine(Outside, Path.GetFileName(room)));
        string at = Path.Combine(Dir, link.Replace('/', '\\'));
        Link(at, Outside);
        var outside = Files(Outside);
        Assert.Equal(6, outside.Count);
        using var use = Take("new");
        Assert.Equal(outside, Files(Outside));
        Assert.Equal([old], use.Removed);
        Assert.Equal([at], use.Links);
        Assert.Equal(new FileInfo(own).Length, use.Bytes);
        Assert.Empty(use.NotOurs);
        Assert.Contains($"{at} is a link to another place, so it was left out.", use.Lines());
    }

    static readonly string ModelsBuild = SkyWright.Engine.MotionDiskCache.BuildOf(typeof(AccessSavedUseTests).Module);

    /// <summary>What another build worked out of the models goes, in its own folder and in the older place without one; what this build worked
    /// out is used again, and files of other names or in other places stay and are listed.</summary>
    [Fact]
    public void The_model_answers_of_other_builds_are_removed_and_this_builds_are_used_again()
    {
        using (var first = Take("new")) Assert.Equal((false, false, false, false), Scan(Dir, first, out _, out _));
        string mine = Path.Combine(Dir, "models", ModelsBuild);
        Assert.Equal(2, Files(mine).Count);
        Assert.Equal(Files(mine), Files(Path.Combine(Dir, "models")));
        string b = Hex('B', 64), id = Hex('c', 32);
        var gone = new List<string>();
        foreach (string place in new[] { "models/motion-v2", $"models/{Old}/motion-v2" })
            gone.AddRange([Put(Dir, $"{place}/B/{b}.bin"), Put(Dir, $"{place}/B/{b}.bin.{id}.tmp"), Put(Dir, $"{place}/B/.writer"), Put(Dir, $"{place}/3/{Hex('3', 64)}.bin")]);
        string[] others =
        [
            Put(Dir, "models/notes.txt"), Put(Dir, $"models/{b}.bin"), Put(Dir, "models/motion-v2/notes.txt"), Put(Dir, $"models/motion-v2/{b}.bin"),
            Put(Dir, "models/motion-v2/B/notes.bin"), Put(Dir, $"models/motion-v2/3/{b}.bin"), Put(Dir, $"models/motion-v2/B/{b}.bin.bak"), Put(Dir, $"models/motion-v2/B/more/{b}.bin"),
            Put(Dir, $"models/motion-v2/mine/{b}.bin"), Put(Dir, $"models/{Old}/notes.txt"), Put(Dir, $"models/{Old}/B/{b}.bin"), Put(Dir, $"models/mine/motion-v2/B/{b}.bin"),
            Put(Dir, $"models/{Old}/{Old}/motion-v2/B/{b}.bin"),
        ];
        using (var use = CleanedByNew([.. gone]))
        {
            Assert.Equal((AccessSavedCleaning.Done, others.Length), (use.Cleaning, use.NotOurs.Count));
            Assert.Equal(others.Order(), use.NotOurs.Order());
            Assert.Equal((true, true, true, true), Scan(Dir, use, out _, out _));
        }
        foreach (var f in others) File.Delete(f);
        string last = Put(Dir, $"models/{Hex('1', 16)}/motion-v2/B/{b}.bin");
        using (CleanedByNew(last)) { }
        Assert.False(Directory.Exists(Path.Combine(Dir, "models", Hex('1', 16))), "an emptied folder of another build stayed");
    }

    static readonly byte[] Nif = [1, 2, 3];
    static AccessSavedKey Key(string build) => new(Parts(build));

    /// <summary>One scan's real reads and saves in the folder: what it took from there of a room, of another room, of a plugin and of a model.</summary>
    (bool Hall, bool Den, bool Plugin, bool Model) Scan(string dir, AccessSavedUse use, out AccessPluginReads reads, out string? why)
    {
        bool Room(string room, out string? w)
        {
            var found = AccessSavedResults.Find(dir, room, "Hall", Key("new")); w = found.Why;
            if (found.Hit is null) _ = Record.Exception(() => SaveRoom(dir, room, "new"));
            return found.Hit is not null;
        }
        bool hall = Room(Hall, out why), den = Room(Den, out _);
        string path = Path.Combine(_root, "Plugin.esp");
        if (!File.Exists(path))
        {
            var mod = new SkyrimMod(ModKey.FromFileName("Plugin.esp"), SkyrimRelease.SkyrimSE);
            mod.Furniture.AddNew("Chair");
            mod.WriteToBinary(path);
        }
        reads = new AccessPluginReads(new AccessExtractStore(Path.Combine(dir, "plugins"), new AccessPluginCells(Path.Combine(_root, "world")))) { Use = use };
        using (reads) { reads.Order([path]); reads.Extract(path, "Plugin.esp", null); }
        bool worked = false;
        int answer = use.ModelAnswers() is { } models ? models.GetOrCompute("test", Nif, 1, null, _ => { worked = true; return 7; }, v => v == 7) : 7;
        Assert.Equal(7, answer);
        return (hall, den, reads.Loaded == 1, use.ModelAnswers() is not null && !worked);
    }

    /// <summary>Every file of a folder with the digest of its bytes and when it was written, and every folder.</summary>
    static List<string> Whole(string dir) => Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
        .Select(f => $"{f} {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))} {File.GetLastWriteTimeUtc(f):O}")
        .Concat(Directory.GetDirectories(dir, "*", SearchOption.AllDirectories)).Order(StringComparer.Ordinal).ToList();

    static void Copy(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var d in Directory.GetDirectories(from, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(d.Replace(from, to));
        foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories)) File.Copy(f, f.Replace(from, to));
    }

    /// <summary>A real save and a real read after the scan took its place, with one folder of the store a link to a place holding the very files a
    /// scan would read there (whole, or cut so that a scan would replace them), or nothing: that place stays as it was, byte for byte,
    /// nothing of it is used, the rest of the store is used as ever, and the run names the folder and what was not used.</summary>
    [Theory]
    [CombinatorialLinks]
    public void A_scan_neither_reads_nor_writes_behind_a_link_in_its_saved_results(string link, string behind)
    {
        using (var first = Take("new")) Assert.Equal((false, false, false, false), Scan(Dir, first, out _, out _));
        using (var second = Take("new")) Assert.Equal((true, true, true, true), Scan(Dir, second, out _, out _));   // the control: all four are reused
        string build = AccessExtractStore.Build[..16];
        string bucket = Path.GetFileName(Path.GetDirectoryName(Assert.Single(Directory.GetFiles(Path.Combine(Dir, "models"), "*.bin", SearchOption.AllDirectories)))!);
        string at = Path.Combine(Dir, link.Replace("BUILD", build).Replace("MODELS", ModelsBuild).Replace("BUCKET", bucket).Replace('/', '\\'));
        if (Directory.Exists(at)) { Copy(at, Outside); Directory.Delete(at, true); } else { File.Delete(at); Put(Outside, "notes.txt"); }
        if (behind == "cut") foreach (var f in Files(Outside)) File.WriteAllText(f, "cut");
        if (behind == "nothing") { Directory.Delete(Outside, true); Directory.CreateDirectory(Outside); }
        foreach (var f in Files(Outside)) File.SetLastWriteTimeUtc(f, new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        var before = Whole(Outside);
        Link(at, Outside);

        using var use = Take("new");
        var got = Scan(Dir, use, out var reads, out var why);
        Assert.Equal(before, Whole(Outside));
        Assert.Null(use.Off);
        Assert.Contains(at, use.Links);
        Assert.Empty(use.Problems);   // a link is no failure of the clean-up
        Assert.Equal(AccessSavedCleaning.Done, use.Cleaning);
        bool room = link.StartsWith("0133C8", StringComparison.Ordinal), plugins = link.StartsWith("plugins", StringComparison.Ordinal), models = link.StartsWith("models", StringComparison.Ordinal);
        Assert.Equal((!room, true, !plugins, !models), got);
        if (room) Assert.Contains($"{at} is a link to another place and was left alone", why);
        if (plugins) { Assert.Equal((1, 0), (reads.Reads, reads.Saved)); Assert.Contains($"{at} is a link to another place and was left alone", reads.SaveProblem); }
        Assert.Contains(room ? $"This scan neither uses nor saves results in {at}, so if it checks that room it judges it afresh."
            : plugins ? $"This scan neither uses nor saves plugin readings in {at}, so it reads the plugins themselves."
            : models ? $"This scan neither uses nor adds saved model answers, because {at} is a link to another place."
            : $"The list of room results a clean-up has looked at is neither read from {at} nor saved there. When this folder can be cleaned up, SkyWright must check each saved room result; this scan tried to open 2.", use.Lines());
        Assert.True(new DirectoryInfo(at).Attributes.HasFlag(FileAttributes.ReparsePoint), "the link was replaced");
    }

    /// <summary>The nested link once more, in a models folder written with other capitals than SkyWright writes, which is the same folder to
    /// Windows: the link is found to be in the model answers' place, they are kept off, and the run says so.</summary>
    [Theory]
    [InlineData("MODELS", null)]
    [InlineData("models", "upper")]
    public void A_link_below_a_models_folder_of_other_capitals_keeps_the_scan_off_the_model_answers(string models, string? build)
    {
        using (var first = Take("new")) Scan(Dir, first, out _, out _);
        string cache = Path.Combine(Dir, "models", ModelsBuild, "motion-v2");
        string bucket = Path.GetFileName(Path.GetDirectoryName(Assert.Single(Directory.GetFiles(cache, "*.bin", SearchOption.AllDirectories)))!);
        string named = build is null ? ModelsBuild : ModelsBuild.ToUpperInvariant();
        Directory.Move(Path.Combine(Dir, "models", ModelsBuild), Path.Combine(_root, "aside"));
        Directory.Delete(Path.Combine(Dir, "models"));
        Directory.CreateDirectory(Path.Combine(Dir, models));
        Directory.Move(Path.Combine(_root, "aside"), Path.Combine(Dir, models, named));
        using (var control = Take("new")) Assert.Equal((true, true, true, true), Scan(Dir, control, out _, out _));   // the same folder to Windows
        string at = Path.Combine(Dir, models, named, "motion-v2", bucket);
        Copy(at, Outside); Directory.Delete(at, true);
        var before = Whole(Outside);
        Link(at, Outside);
        using var use = Take("new");
        Assert.Equal([at], use.Links);
        Assert.Equal((true, true, true, false), Scan(Dir, use, out _, out _));
        Assert.Equal(before, Whole(Outside));
        Assert.Null(use.ModelAnswers());
        Assert.Contains($"This scan neither uses nor adds saved model answers, because {at} is a link to another place.", use.Lines());
        Assert.Empty(use.NotOurs);
    }

    /// <summary>A store that could not be looked through whole may hold a link that was not seen: here one is there, below the model answers.
    /// Whether one is there or not, the model answers are kept off and the run says why; what is behind the link stays byte for byte.</summary>
    [Theory]
    [InlineData("0133C8_Skyrim.esm", true)]
    [InlineData("0133C8_Skyrim.esm", false)]
    [InlineData("models/MODELS/motion-v2", true)]
    [InlineData("plugins", true)]
    public void A_folder_not_looked_through_whole_keeps_the_scan_off_the_model_answers(string denied, bool linked)
    {
        using (var first = Take("new")) Scan(Dir, first, out _, out _);
        string cache = Path.Combine(Dir, "models", ModelsBuild, "motion-v2");
        string at = Path.GetDirectoryName(Assert.Single(Directory.GetFiles(cache, "*.bin", SearchOption.AllDirectories)))!;
        if (linked) { Copy(at, Outside); Directory.Delete(at, true); Link(at, Outside); } else Directory.CreateDirectory(Outside);
        string notes = Put(Dir, "notes.txt");
        var before = Whole(Outside);
        string shut = Path.Combine(Dir, denied.Replace("MODELS", ModelsBuild).Replace('/', '\\'));
        Deny(shut, FileSystemRights.ListDirectory, true);
        try
        {
            using var use = Take("new");
            Assert.Null(use.Bytes);
            bool reused = Scan(Dir, use, out _, out _).Model;
            Assert.Equal(before, Whole(Outside));
            Assert.Null(use.ModelAnswers());
            Assert.False(reused);
            if (!use.Links.Contains(at)) Assert.Contains(use.Lines(), l => l.StartsWith($"This scan neither uses nor adds saved model answers, because the saved results folder {Dir} could not be looked through for links (", StringComparison.Ordinal));
            Assert.Contains($"SkyWright did not recognize at least 1 file in the saved results folder and left it: {notes}.", use.Lines());
        }
        finally { Deny(shut, FileSystemRights.ListDirectory, false); }
    }

    /// <summary>A folder the clean-up cannot even look at is not passed over as one that is not there: the clean-up says that it could not look
    /// through everything.</summary>
    [Fact]
    public void A_folder_the_clean_up_cannot_look_at_is_not_taken_for_an_absent_one()
    {
        string build = Path.Combine(Dir, "models", Old), version = Path.Combine(build, SkyWright.Engine.MotionDiskCache.FolderName);
        Directory.CreateDirectory(Path.Combine(version, "aa"));
        Deny(version, FileSystemRights.ReadAttributes, true); Deny(build, FileSystemRights.ListDirectory, true);
        try
        {
            Assert.False(new DirectoryInfo(version).Exists);   // the premise: Windows' own question answers "not there"
            using var use = Take("new");
            Assert.Equal(AccessSavedCleaning.Failed, use.Cleaning);
            Assert.StartsWith($"The saved results folder {Dir} could not all be looked through for files that this build of SkyWright cannot reuse (", Assert.Single(use.Problems));
        }
        finally { Deny(build, FileSystemRights.ListDirectory, false); Deny(version, FileSystemRights.ReadAttributes, false); }
    }

    static void Deny(string folder, FileSystemRights right, bool on)
    {
        var d = new DirectoryInfo(folder);
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, right, AccessControlType.Deny);
        var acl = d.GetAccessControl(); if (on) acl.AddAccessRule(rule); else acl.RemoveAccessRule(rule); d.SetAccessControl(acl);
    }

    /// <summary>A room's folder that cannot be listed is not one in which nothing was saved: the room's reason says so.</summary>
    [Fact]
    public void A_room_folder_that_cannot_be_listed_is_not_said_to_hold_nothing()
    {
        SaveRoom(Dir, Hall, "old");
        string folder = AccessSavedResults.FolderOf(Dir, Hall);
        Deny(folder, FileSystemRights.ListDirectory, true);
        AccessSavedLookup found;
        try { found = AccessSavedResults.Find(Dir, Hall, "Hall", Key("new")); } finally { Deny(folder, FileSystemRights.ListDirectory, false); }
        Assert.Null(found.Hit);
        Assert.StartsWith($"The saved results of Hall ({Hall}) could not be looked through (", found.Why);
        Assert.EndsWith("); the room is judged afresh.", found.Why);
        Assert.Equal(new AccessSavedLookup(null, null), AccessSavedResults.Find(Dir, Den, "Den", Key("new")));
    }

    /// <summary>Make a file one that Windows marks as a link is marked (a reparse point), of a kind of this test's own: a symbolic link to a file
    /// needs a right this account may lack, and SkyWright asks for the mark alone. The kind leads nowhere, so opening the file fails.</summary>
    static void Mark(string file)
    {
        using var h = CreateFile(file, 0x40000000, 0, 0, 3, 0x02200000, 0);   // write; the file itself, not where it leads
        Assert.False(h.IsInvalid, "the file could not be opened to be marked, so this case did not run");
        var buffer = new byte[8 + 16 + 4];
        BitConverter.GetBytes(0x20001234u).CopyTo(buffer, 0); BitConverter.GetBytes((ushort)4).CopyTo(buffer, 4);
        new Guid("6f1d3c52-8f0e-4b57-9c36-1f7f5a4f2f11").ToByteArray().CopyTo(buffer, 8);
        Assert.True(DeviceIoControl(h, 0x000900A4, buffer, buffer.Length, 0, 0, out _, 0),
            $"the file could not be marked (error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}), so this case did not run");
    }

    /// <summary>Take the mark off again: what the file held is still in it, and can be read.</summary>
    static void Unmark(string file)
    {
        using var h = CreateFile(file, 0x40000000, 0, 0, 3, 0x02200000, 0);
        var buffer = new byte[8 + 16];
        BitConverter.GetBytes(0x20001234u).CopyTo(buffer, 0);
        new Guid("6f1d3c52-8f0e-4b57-9c36-1f7f5a4f2f11").ToByteArray().CopyTo(buffer, 8);
        Assert.True(DeviceIoControl(h, 0x000900AC, buffer, buffer.Length, 0, 0, out _, 0), "the mark could not be taken off");
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint how, uint flags, nint template);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle file, uint code, byte[] data, int size, nint result, int resultSize, out int returned, nint overlapped);

    static string FileOf(string dir, string role) => role switch
    {
        "room" => Assert.Single(Directory.GetFiles(AccessSavedResults.FolderOf(dir, Hall))),
        "plugin" => Assert.Single(Directory.GetFiles(Path.Combine(dir, "plugins"), "*.extract", SearchOption.AllDirectories)),
        "model" => Assert.Single(Directory.GetFiles(Path.Combine(dir, "models"), "*.bin", SearchOption.AllDirectories)),
        "lease" => Assert.Single(Directory.GetFiles(Path.Combine(dir, "models"), ".writer", SearchOption.AllDirectories)),
        _ => Path.Combine(dir, role),
    };

    /// <summary>A saved FILE that bears the mark of a link: it is not read, written, replaced or removed, what was not used is said, it is not
    /// called a link to another place, which it is not, and the rest of the store is used as ever.</summary>
    [Theory]
    [InlineData("room")]
    [InlineData("plugin")]
    [InlineData("model")]
    [InlineData("lease")]
    [InlineData(AccessSavedUse.CleanedName)]
    public void A_scan_neither_reads_nor_writes_a_saved_file_marked_as_a_link(string role)
    {
        using (var first = Take("new")) Scan(Dir, first, out _, out _);
        using (var second = Take("new")) Assert.Equal((true, true, true, true), Scan(Dir, second, out _, out _));
        string at = FileOf(Dir, role);
        if (role == "lease") foreach (var bin in Directory.GetFiles(Path.Combine(Dir, "models"), "*.bin", SearchOption.AllDirectories)) File.Delete(bin);   // so that a scan would write there
        byte[] held = File.ReadAllBytes(at);
        Mark(at);
        Assert.True(File.GetAttributes(at).HasFlag(FileAttributes.ReparsePoint));
        Assert.ThrowsAny<IOException>(() => File.ReadAllBytes(at));   // reading it would be seen
        var written = File.GetLastWriteTimeUtc(at);
        using (var use = Take("new"))
        {
            Assert.Null(use.Off);
            Assert.Equal([at], use.Links);
            Assert.Empty(use.Problems);
            var got = Scan(Dir, use, out var reads, out var why);
            Assert.Equal((role != "room", true, role != "plugin", role is not ("model" or "lease")), got);
            string said = $"{at} is not an ordinary file or folder (Windows marks it as a reparse point)";
            Assert.Contains(said + ", so it was left out.", use.Lines());
            Assert.DoesNotContain(use.Lines(), l => l.Contains("is a link", StringComparison.Ordinal));
            if (role == "room") Assert.Contains(said + " and was left alone", why);
            if (role == "plugin") Assert.Contains(said + " and was left alone", reads.SaveProblem);
            if (role is "model" or "lease") Assert.Contains($"This scan neither uses nor adds saved model answers, because {said}.", use.Lines());
            if (role == AccessSavedUse.CleanedName) Assert.Equal(2, use.RoomResultsRead);
        }
        Assert.True(File.GetAttributes(at).HasFlag(FileAttributes.ReparsePoint), "the marked file was replaced");
        Assert.Equal(written, File.GetLastWriteTimeUtc(at));
        Unmark(at);
        Assert.Equal(held, File.ReadAllBytes(at));
    }

    /// <summary>Another build's files that bear the mark are not removed, and an in-use file that does keeps the scan off.</summary>
    [Fact]
    public void A_marked_file_is_not_removed_and_a_marked_place_is_not_taken()
    {
        string old = Put(Dir, $"plugins/{Old}/{Reading}"), room = SaveRoom(Dir, Hall, "old"), gone = SaveRoom(Dir, Den, "old");
        Mark(old); Mark(room);
        using (var use = CleanedByNew(gone)) Assert.Equal(new[] { old, room }.Order(), use.Links.Order());
        string place = Path.Combine(Dir, AccessSavedUse.UseName);
        Mark(place);
        using var off = Take("new");
        Assert.Equal($"The saved results in {Dir} were not used or measured, because {place} is not an ordinary file or folder (Windows marks it as a reparse point) and was left alone; check that it is an ordinary file that can be read and written.", off.Off);
    }

    /// <summary>A second name of one file (a hard link) is no link to Windows: the file is there. What a scan saves or removes is the name in the
    /// store; the file under its other name keeps every byte, also where a scan replaces a damaged result.</summary>
    [Theory]
    [InlineData("whole")]
    [InlineData("cut")]
    [InlineData("old")]
    public void A_scan_never_changes_a_file_that_has_a_second_name_outside_the_store(string held)
    {
        using (var first = Take("new")) Scan(Dir, first, out _, out _);
        var inside = Files(Dir);
        if (held == "cut") foreach (var f in inside) if (!f.EndsWith(".writer", StringComparison.Ordinal) && Path.GetFileName(f) != AccessSavedUse.UseName) File.WriteAllText(f, "cut");
        string[] old = held == "old" ? [Put(Dir, $"plugins/{Old}/{Reading}"), SaveRoom(Dir, Hall, "old"), Put(Dir, $"models/{Old}/motion-v2/B/{Hex('B', 64)}.bin")] : [];
        Directory.CreateDirectory(Outside);
        foreach (var f in inside.Concat(old)) Assert.True(CreateHardLink(Path.Combine(Outside, f[(Dir.Length + 1)..].Replace('\\', '+')), f, 0), "the second name could not be made, so this case did not run");
        foreach (var f in Files(Outside)) File.SetLastWriteTimeUtc(f, new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        var before = Whole(Outside);
        using (var use = Take("new"))
        {
            Assert.Empty(use.Links);
            bool again = held != "cut";
            Assert.Equal((again, again, again, again), Scan(Dir, use, out _, out _));
            Assert.All(old, f => Assert.False(File.Exists(f), f + " stayed"));
        }
        Assert.Equal(before, Whole(Outside));
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLink(string name, string existing, nint security);

    sealed class CombinatorialLinksAttribute : Xunit.Sdk.DataAttribute
    {
        public override IEnumerable<object[]> GetData(System.Reflection.MethodInfo m) =>
            from link in new[] { "plugins", "plugins/BUILD", "models", "models/MODELS", "models/MODELS/motion-v2", "models/MODELS/motion-v2/BUCKET", "0133C8_Skyrim.esm", AccessSavedUse.CleanedName }
            from behind in new[] { "whole", "cut", "nothing" } select new object[] { link, behind };
    }

    /// <summary>Where a user keeps the store is their own choice: a store below a folder that is a link is used as any other.</summary>
    [Fact]
    public void A_store_in_a_work_folder_reached_through_a_link_is_used_as_any_other()
    {
        Directory.CreateDirectory(Outside);
        string work = Path.Combine(_root, "work"), dir = Path.Combine(work, "saved");
        Link(work, Outside);
        for (int scan = 0; scan < 2; scan++)
            using (var use = AccessSavedUse.Take(dir, "new-engine", "new-reader"))
            {
                Assert.Null(use.Off);
                Assert.Empty(use.Links);
                bool again = scan == 1;
                Assert.Equal((again, again, again, again), Scan(dir, use, out var reads, out _));
                Assert.Null(reads.SaveProblem);
            }
        Put(Path.Combine(Outside, "saved"), $"plugins/{Old}/{Reading}");
        using var after = AccessSavedUse.Take(dir, "new-engine", "new-reader");
        Assert.Equal([Path.Combine(dir, "plugins", Old, Reading)], after.Removed);
    }

    /// <summary>A folder of saved results that is itself a link, or whose in-use file is one: nothing behind it is opened, changed or measured,
    /// also not the mark of an older build's clean-up, and the scan keeps off it and says why.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_scan_keeps_off_a_folder_of_saved_results_that_is_a_link_and_leaves_everything_behind_it(bool known)
    {
        string room = SaveRoom(Outside, Hall, "old"), mark = Put(Outside, AccessSavedUse.CleanedName);
        Put(Outside, $"plugins/{Old}/{Reading}");
        var before = Files(Outside).ToDictionary(f => f, f => (File.ReadAllText(f), File.GetLastWriteTimeUtc(f)));
        using var alone = new FileStream(room, FileMode.Open, FileAccess.Read, FileShare.None);   // a read of it would be refused
        using var marked = new FileStream(mark, FileMode.Open, FileAccess.Read, FileShare.None);
        Link(Dir, Outside);
        using (var use = known ? Take("new") : AccessSavedUse.Take(Dir))
        {
            Assert.Equal($"The saved results in {Dir} were not used or measured, because {Dir} is a link to another place and was left alone; check that it is an ordinary folder that can be read and written.", use.Off);
            Assert.Equal([use.Off!], use.Lines());
            Assert.Equal((AccessSavedCleaning.NotAsked, null, $"{Dir} is a link to another place and was left alone"), (use.Cleaning, use.Bytes, use.SizeWhy));
        }
        alone.Dispose(); marked.Dispose();
        Assert.Equal(before, Files(Outside).ToDictionary(f => f, f => (File.ReadAllText(f), File.GetLastWriteTimeUtc(f))));
    }

    /// <summary>A stopped writer's temporary file behind a link is not this folder's to remove.</summary>
    [Theory]
    [InlineData("0133C8_Skyrim.esm", "")]
    [InlineData("", "0133C8_Skyrim.esm")]
    public void A_temporary_file_behind_a_link_is_left(string link, string below)
    {
        string kept = Put(Path.Combine(Outside, below), $"{D}.json.999999999-{Hex('b', 32)}.saving");
        File.SetLastWriteTimeUtc(kept, DateTime.UtcNow.AddDays(-2));
        Link(Path.Combine(Dir, link).TrimEnd('\\'), Outside);
        Assert.Equal(0, AccessSavedResults.CleanStale(Dir, Hall));
        Assert.True(File.Exists(kept));
        Assert.Equal(1, AccessSavedResults.CleanStale(link == "" ? Outside : MovedIn(kept), Hall));
    }

    /// <summary>The same file in an ordinary room folder, as the control: there it is removed.</summary>
    string MovedIn(string file)
    {
        string dir = Path.Combine(_root, "ordinary", "0133C8_Skyrim.esm");
        Directory.CreateDirectory(dir);
        string to = Path.Combine(dir, Path.GetFileName(file));
        File.Copy(file, to);
        File.SetLastWriteTimeUtc(to, DateTime.UtcNow.AddDays(-2));
        return Path.Combine(_root, "ordinary");
    }

    /// <summary>No scan that kept results here ever used another version of the model answers. Whoever gives them a new version retires this
    /// one too: AccessSavedUse removes nothing of the model cache, and the old folder would stay for ever.</summary>
    [Fact]
    public void The_model_answers_version_is_the_one_whose_predecessors_were_never_saved_here() =>
        Assert.True(SkyWright.Engine.MotionDiskCache.FolderName == "motion-v2",
            "the model answers have a new version: have MotionDiskCache remove its own older folders, by its own file names, then change this test");

    [Theory]
    [InlineData("read-only")]
    [InlineData("in use")]
    public void A_file_that_cannot_be_removed_is_told_by_name_and_removed_by_a_later_scan(string why)
    {
        string stuck = Put(Dir, $"plugins/{Old}/{Reading}"), other = SaveRoom(Dir, Hall, "old");
        FileStream? held = null;
        if (why == "read-only") File.SetAttributes(stuck, FileAttributes.ReadOnly); else held = new FileStream(stuck, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            using var use = CleanedByNew(other);
            Assert.Equal((AccessSavedCleaning.Failed, null), (use.Cleaning, use.Off));
            string told = Assert.Single(use.Problems);
            Assert.StartsWith($"{stuck}, which this build of SkyWright could not reuse, could not be removed (", told);
            Assert.EndsWith("); check that it is not read-only or open in another program.", told);
            Assert.Contains(told, use.Lines());
        }
        finally { held?.Dispose(); File.SetAttributes(stuck, FileAttributes.Normal); }
        using var next = CleanedByNew(stuck);
        Assert.Equal(AccessSavedCleaning.Done, next.Cleaning);
    }

    /// <summary>An emptied folder that cannot go (an older build saves into it at that moment) is no failure, and the clean-up goes on.</summary>
    [Fact]
    public void An_emptied_folder_that_stays_is_no_failure_of_the_clean_up()
    {
        string first = Put(Dir, $"plugins/{Old}/{Reading}"), second = SaveRoom(Dir, Hall, "old");
        var at = new DirectoryInfo(Path.GetDirectoryName(first)!);
        var me = WindowsIdentity.GetCurrent().User!;
        void Deny(DirectoryInfo d, FileSystemRights right, bool on)
        {
            var rule = new FileSystemAccessRule(me, right, AccessControlType.Deny);
            var acl = d.GetAccessControl(); if (on) acl.AddAccessRule(rule); else acl.RemoveAccessRule(rule); d.SetAccessControl(acl);
        }
        Deny(at, FileSystemRights.Delete, true); Deny(at.Parent!, FileSystemRights.DeleteSubdirectoriesAndFiles, true);
        try
        {
            using var use = CleanedByNew(first, second);
            Assert.Empty(use.Problems);
            Assert.Equal((AccessSavedCleaning.Done, true), (use.Cleaning, Directory.Exists(at.FullName)));
        }
        finally { Deny(at.Parent!, FileSystemRights.DeleteSubdirectoriesAndFiles, false); Deny(at, FileSystemRights.Delete, false); }
    }

    [Fact]
    public void Nothing_is_removed_while_a_scan_uses_the_folder_and_it_is_once_every_scan_has_ended()
    {
        var reader = Take("old");
        string[] old = [SaveRoom(Dir, Hall, "old"), Put(Dir, $"plugins/{Old}/{Reading}")];
        using (var other = CleanedByNew())
        {
            Assert.Equal((AccessSavedCleaning.AnotherScan, null), (other.Cleaning, other.Off));
            Assert.Empty(other.Problems);
            Assert.NotNull(AccessSavedResults.Find(Dir, Hall, "Hall", new AccessSavedKey(Parts("old"))).Hit);
            reader.Dispose();
            using var third = CleanedByNew();
            Assert.Equal(AccessSavedCleaning.AnotherScan, third.Cleaning);
        }
        using var after = CleanedByNew(old);
        Assert.Equal(AccessSavedCleaning.Done, after.Cleaning);
    }

    /// <summary>The new build cleans up and uses the folder; the old build joins and saves a room; both end. The new build's next scan
    /// removes that room, though its own clean-up was the last one.</summary>
    [Fact]
    public void A_room_another_build_saved_while_this_builds_scan_ran_is_removed_by_this_builds_next_scan()
    {
        string room;
        using (Take("new"))
        using (Take("old")) room = SaveRoom(Dir, Hall, "old");
        using var next = CleanedByNew(room);
        Assert.Equal(AccessSavedCleaning.Done, next.Cleaning);
    }

    /// <summary>An older build takes no place in the folder and knows no mark: what it saves after this build cleaned up goes at this build's next
    /// scan, though the mark says this build was the last to clean up, and this build's own results are used on without being opened by the
    /// clean-up again.</summary>
    [Fact]
    public void What_an_older_build_saves_after_a_clean_up_is_removed_by_the_next_scan()
    {
        string mine = SaveRoom(Dir, Hall, "new"), before = SaveRoom(Dir, Hall, "old");
        using (CleanedByNew(before)) { }
        string b = Hex('B', 64);
        string[] later = [SaveRoom(Dir, Hall, "old"), SaveRoom(Dir, Den, "old"), Put(Dir, $"plugins/{Old}/{Reading}"), Put(Dir, $"models/motion-v2/B/{b}.bin")];
        using (var use = CleanedByNew(later))
        {
            Assert.Equal(AccessSavedCleaning.Done, use.Cleaning);
            Assert.NotNull(AccessSavedResults.Find(Dir, Hall, "Hall", Key("new")).Hit);
            Assert.Equal((2, 3, 2), (use.RoomFoldersListed, use.RoomResultsSeen, use.RoomResultsRead));
        }
        using var next = CleanedByNew();
        Assert.Equal((1, 1, 0), (next.RoomFoldersListed, next.RoomResultsSeen, next.RoomResultsRead));
        Assert.True(File.Exists(mine));
    }

    /// <summary>The names another build found to be its own are not this build's.</summary>
    [Fact]
    public void The_mark_of_another_build_is_not_taken_for_this_ones()
    {
        string old = SaveRoom(Dir, Hall, "old");
        using (var use = Take("old")) Assert.Equal(1, use.RoomResultsRead);
        Assert.Contains(Path.GetFileNameWithoutExtension(old), File.ReadAllText(Path.Combine(Dir, AccessSavedUse.CleanedName)));
        using var now = CleanedByNew(old);
        Assert.Equal(1, now.RoomResultsRead);
    }

    /// <summary>A mark that names another build's result as this one's keeps that file and nothing more: the reader looks inside, and the
    /// answer is another room's or build's for no scan.</summary>
    [Fact]
    public void A_mark_that_is_wrong_leaves_a_file_and_never_gives_an_answer()
    {
        string mine = SaveRoom(Dir, Hall, "new"), old = SaveRoom(Dir, Hall, "old");
        File.Copy(old, mine, true);   // the older build's result under the very name this build looks for
        string mark = Put(Dir, AccessSavedUse.CleanedName);
        File.WriteAllText(mark, $"new-engine\nnew-reader\n{Path.GetFileNameWithoutExtension(mine)}\n{Path.GetFileNameWithoutExtension(old)}\n");
        using (var use = CleanedByNew())
        {
            Assert.Equal((1, 2, 0), (use.RoomFoldersListed, use.RoomResultsSeen, use.RoomResultsRead));
            var found = AccessSavedResults.Find(Dir, Hall, "Hall", Key("new"));
            Assert.Null(found.Hit);
            Assert.Contains("its file belongs to another key", found.Why);
        }
        File.Delete(mark);
        using var next = CleanedByNew(mine, old);
        Assert.Equal(2, next.RoomResultsRead);
    }

    /// <summary>The list says which results a clean-up found to be this build's then, not that they are whole now. One cut short later is not
    /// opened by the clean-up and so not removed; a lookup finds it damaged and never uses it, and the save that follows makes it whole. One
    /// that is not looked up again stays, until a clean-up runs without the list or with another build's.</summary>
    [Fact]
    public void A_listed_result_that_is_cut_short_is_never_used_and_stays_until_it_is_saved_again_or_the_list_is_made_anew()
    {
        string hall = SaveRoom(Dir, Hall, "new"), den = SaveRoom(Dir, Den, "new"), list = Path.Combine(Dir, AccessSavedUse.CleanedName);
        using (CleanedByNew()) { }
        Assert.All(new[] { hall, den }, f => Assert.Contains(Path.GetFileNameWithoutExtension(f), File.ReadAllText(list)));
        byte[] whole = File.ReadAllBytes(hall);
        foreach (var f in new[] { hall, den }) File.WriteAllBytes(f, File.ReadAllBytes(f)[..100]);
        using (var use = CleanedByNew())
        {
            Assert.Equal((2, 0), (use.RoomResultsSeen, use.RoomResultsRead));
            var found = AccessSavedResults.Find(Dir, Hall, "Hall", Key("new"));
            Assert.Null(found.Hit);
            Assert.Contains("its file is cut short or not a saved result", found.Why);
            Assert.Equal(hall, SaveRoom(Dir, Hall, "new"));
            Assert.Equal(whole, File.ReadAllBytes(hall));
            Assert.NotNull(AccessSavedResults.Find(Dir, Hall, "Hall", Key("new")).Hit);
        }
        using (CleanedByNew()) Assert.Equal(100, new FileInfo(den).Length);   // no scan asked for this one again
        File.Delete(list);
        using var anew = CleanedByNew(den);
        Assert.Equal(2, anew.RoomResultsRead);
        Assert.True(File.Exists(hall));
    }

    /// <summary>A mark cut anywhere, or of other content, only has more results opened: this build's stay and are used, the older build's go.</summary>
    [Fact]
    public void A_mark_cut_at_any_byte_keeps_no_older_result_and_costs_no_own_one()
    {
        string mine = SaveRoom(Dir, Hall, "new"), den = AccessSavedResults.Save(Dir, new AccessSavedRoom(Den, "Den", new Dictionary<string, string>(Parts("new")) { ["n"] = "2" }, true, "[]", [])), mark = Path.Combine(Dir, AccessSavedUse.CleanedName);
        using (CleanedByNew()) { }
        byte[] whole = File.ReadAllBytes(mark);
        Assert.Equal("new-engine\nnew-reader\n".Length + 2 * 65, whole.Length);
        for (int cut = 0; cut <= whole.Length; cut += cut < 30 || cut > whole.Length - 70 ? 1 : 7)
        {
            string old = SaveRoom(Dir, Den, "old");
            File.WriteAllBytes(mark, whole[..cut]);
            using var use = CleanedByNew(old);
            Assert.InRange(use.RoomResultsRead, 1, 3);
            Assert.True(File.Exists(mine) && File.Exists(den));
            Assert.Equal(whole, File.ReadAllBytes(mark));
        }
    }

    /// <summary>Scans of one build that start and end together, each saving a result: the mark is whole whenever it is read, no own result is
    /// lost, and none of an older build outlives the last clean-up.</summary>
    [Fact]
    public void Scans_of_one_build_that_end_together_leave_a_whole_mark()
    {
        var bad = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var saved = new System.Collections.Concurrent.ConcurrentBag<string>();
        string mark = Path.Combine(Dir, AccessSavedUse.CleanedName);
        var whole = new Regex(@"\Anew-engine\nnew-reader\n([0-9a-f]{64}\n)*\z");
        using var stop = new CancellationTokenSource();
        var watch = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
                try { if (File.Exists(mark)) { using var r = new StreamReader(new FileStream(mark, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)); string t = r.ReadToEnd(); if (!whole.IsMatch(t)) bad.Enqueue(t); } }
                catch (IOException) { } catch (UnauthorizedAccessException) { }
        });
        Parallel.For(0, 4, new ParallelOptions { MaxDegreeOfParallelism = 4 }, scan =>
        {
            for (int n = 0; n < 25; n++)
            {
                using var use = Take("new");
                if (use.Off is not null) bad.Enqueue(use.Off);
                foreach (var p in use.Problems) bad.Enqueue(p);
                saved.Add(AccessSavedResults.Save(Dir, new AccessSavedRoom(scan % 2 == 0 ? Hall : Den, "Hall", new Dictionary<string, string>(Parts("new")) { ["n"] = $"{scan} {n}" }, true, "[]", [])));
                SaveRoom(Dir, Hall, "old");
            }
        });
        stop.Cancel(); watch.Wait();
        Assert.Empty(bad);
        using (var last = Take("new")) Assert.Equal(AccessSavedCleaning.Done, last.Cleaning);
        Assert.Equal(saved.Order(), Files(Dir).Where(f => f.EndsWith(".json", StringComparison.Ordinal)).Order());
        Assert.Matches(whole, File.ReadAllText(mark));
        using var next = CleanedByNew();
        Assert.Equal((100, 0), (next.RoomResultsSeen, next.RoomResultsRead));
    }

    /// <summary>What a run's result says of disk space is measured when it has saved, for both places that hold what scans prepared.</summary>
    [Fact]
    public void The_result_says_how_big_both_places_were_when_the_scan_ended()
    {
        string old = Put(Dir, $"plugins/{Old}/{Reading}"), prepared = Directory.CreateDirectory(Path.Combine(_root, "prepared")).FullName;
        using var use = CleanedByNew(old);
        Assert.Equal($"Results are saved in {Dir}, which holds no saved results.", use.Lines().First());
        Assert.Equal([$"When this scan ended, the files in the saved results folder {Dir} took no space.", $"When this scan ended, the files in the prepared plugins folder {prepared}, which other scans use too, took no space.",
                      "1 file in the saved results folder that this build of SkyWright could not reuse was removed (less than 0.1 MB)."], use.Ended(prepared));
        File.WriteAllBytes(Put(Dir, $"plugins/{AccessExtractStore.Build[..16]}/{Reading}"), new byte[2_340_000]);
        File.WriteAllBytes(Put(prepared, "s1/a.swr"), new byte[40_960_000]);
        File.WriteAllBytes(Put(Outside, "b.swr"), new byte[9_000_000]);
        Link(Path.Combine(prepared, "away"), Outside);
        Assert.Equal([$"When this scan ended, the files in the saved results folder {Dir} took 2.3 MB.", $"When this scan ended, the files in the prepared plugins folder {prepared}, which other scans use too, took 41.0 MB, not counting 1 link or special file."], use.Ended(prepared).Take(2));
        File.WriteAllBytes(Put(prepared, "README.txt"), new byte[1_000_000]);   // whoever put it there, it is in the folder
        Link(Path.Combine(prepared, "s1", "off"), Outside);
        Assert.Equal($"When this scan ended, the files in the prepared plugins folder {prepared}, which other scans use too, took 42.0 MB, not counting 2 links or special files.", use.Ended(prepared)[1]);
        Put(Dir, "notes.txt");
        Assert.Contains($"When this scan ended, the files in the saved results folder {Dir} took 2.3 MB.", use.Ended(prepared));
    }

    /// <summary>A scan that kept off its saved results says so, and still where the prepared plugins are.</summary>
    [Fact]
    public void The_result_of_a_scan_that_kept_off_names_the_reason_and_the_prepared_plugins()
    {
        Directory.CreateDirectory(Path.Combine(Dir, AccessSavedUse.UseName));
        using var use = Take("new");
        string prepared = Path.Combine(_root, "prepared");
        Assert.Equal([use.Off!, $"There are no prepared plugins in {prepared}: the folder is not there."], use.Ended(prepared));
    }

    /// <summary>A place for prepared plugins that is not a folder that can be read is neither empty nor absent.</summary>
    [Theory]
    [InlineData("a file", "a file stands where the folder should be")]
    [InlineData("a link", "it is a link to another place and was left alone")]
    [InlineData("denied", "denied")]
    public void Prepared_plugins_that_cannot_be_measured_are_told_with_the_reason(string what, string why)
    {
        string prepared = Path.Combine(_root, "prepared");
        var denied = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        void Deny(bool on) { var d = new DirectoryInfo(prepared); var acl = d.GetAccessControl(); if (on) acl.AddAccessRule(denied); else acl.RemoveAccessRule(denied); d.SetAccessControl(acl); }
        if (what == "a file") File.WriteAllText(prepared, "x");
        else if (what == "a link") { Put(Outside, "a.swr"); Link(prepared, Outside); }
        else { Put(prepared, "a.swr"); Deny(true); }
        try
        {
            using var use = Take("new");
            string told = use.Ended(prepared)[1];
            Assert.StartsWith($"When this scan ended, the size of the prepared plugins folder {prepared}, which other scans use too, could not be read (", told);
            Assert.Contains(why, told);
        }
        finally { if (what == "denied") Deny(false); }
    }

    /// <summary>A scan that starts while another cleans up waits for it, and keeps off the folder, saying so, when that takes too long.</summary>
    [Fact]
    public void A_scan_waits_for_another_scans_clean_up_and_keeps_off_when_it_does_not_end()
    {
        using (Take("new")) { }
        var cleaning = new FileStream(Path.Combine(Dir, AccessSavedUse.UseName), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using (var kept = Take("new", TimeSpan.FromSeconds(1)))
        {
            Assert.Equal($"Another program was using the saved results folder {Dir}. This scan skipped the saved files.", kept.Off);
            Assert.Equal([kept.Off!], kept.Lines());
        }
        AccessSavedUse? got = null;
        var scan = new Thread(() => got = Take("new"));
        scan.Start();
        Assert.False(scan.Join(400), "the scan did not wait for the clean-up");
        cleaning.Dispose();
        Assert.True(scan.Join(TimeSpan.FromSeconds(30)));
        using (got) using (var other = Take("new"))
        {
            Assert.Null(got!.Off);
            Assert.Equal(AccessSavedCleaning.AnotherScan, other.Cleaning);
        }
    }

    /// <summary>A place in the folder that cannot be taken for another reason than a scan is not called a scan; a run given such a use
    /// reads its plugins, neither reads nor writes the store, and says why.</summary>
    [Fact]
    public void A_folder_that_cannot_be_opened_keeps_the_scan_off_it_and_says_so()
    {
        Directory.CreateDirectory(Path.Combine(Dir, AccessSavedUse.UseName));
        string old = Put(Dir, $"plugins/{Old}/{Reading}");
        var use = Take("new");
        Assert.StartsWith($"The saved results in {Dir} were not used, because {Path.Combine(Dir, AccessSavedUse.UseName)} could not be opened (", use.Off);
        Assert.EndsWith("); check that the folder can be read and written.", use.Off);
        Assert.Equal((AccessSavedCleaning.NotAsked, null, true), (use.Cleaning, use.Bytes, File.Exists(old)));
        string path = Path.Combine(_root, "Plugin.esp");
        var mod = new SkyrimMod(ModKey.FromFileName("Plugin.esp"), SkyrimRelease.SkyrimSE);
        mod.Furniture.AddNew("Chair");
        mod.WriteToBinary(path);
        var before = Files(Dir);
        using var reads = new AccessPluginReads(new AccessExtractStore(Path.Combine(Dir, "plugins"), new AccessPluginCells(Path.Combine(_root, "world")))) { Use = use };
        reads.Order([path]);
        reads.Extract(path, "Plugin.esp", null);
        Assert.Equal((1, 0, 0, use.Off), (reads.Reads, reads.Loaded, reads.Saved, reads.SaveProblem));
        Assert.Equal(before, Files(Dir));
        Assert.False(Directory.Exists(Path.Combine(_root, "world")));
    }

    /// <summary>What the clean-up says is what it saw: a damaged result of this very build is one it could not reuse, not another version's; a
    /// name it does not know is not recognized; one file is one file.</summary>
    [Fact]
    public void The_clean_up_says_of_files_only_what_it_saw_of_them()
    {
        string mine = SaveRoom(Dir, Hall, "new"); File.WriteAllText(mine, "cut");
        string notes = Put(Dir, "notes.txt");
        using (var use = CleanedByNew(mine))
            Assert.Equal(["1 file in the saved results folder that this build of SkyWright could not reuse was removed (less than 0.1 MB).",
                          $"SkyWright did not recognize 1 file in the saved results folder and left it: {notes}."], use.Lines().Skip(1));
        string more = Put(Dir, "notes2.txt");
        string den = SaveRoom(Dir, Den, "new"), old = SaveRoom(Dir, Hall, "old"); File.WriteAllText(den, "cut");
        using var next = CleanedByNew(den, old);
        Assert.Equal(["2 files in the saved results folder that this build of SkyWright could not reuse were removed (less than 0.1 MB).",
                      $"SkyWright did not recognize 2 files in the saved results folder and left them, the first {notes}."], next.Lines().Skip(1));
    }

    /// <summary>A room's result that cannot be opened was not seen to be another build's, and its removal was not tried.</summary>
    [Fact]
    public void A_result_that_cannot_be_opened_is_left_and_nothing_is_said_of_who_saved_it()
    {
        string mine = SaveRoom(Dir, Hall, "new");
        using (new FileStream(mine, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            using var use = CleanedByNew();
            string told = Assert.Single(use.Problems);
            Assert.StartsWith($"{mine} could not be read to see whether this build of SkyWright can reuse it (", told);
            Assert.EndsWith("), so it was left; check that it can be read and is not open in another program.", told);
        }
        using var next = CleanedByNew();
        Assert.Empty(next.Problems);
    }

    /// <summary>A file is removed as damaged only after a whole read shows damage. Here the start of this build's good result is locked
    /// by another program: it can be opened and not read. It stays byte for byte, the run says which file could not be read, the damaged
    /// result beside it goes, and when the lock is gone the next scan reuses the result.</summary>
    [Fact]
    public void A_good_result_whose_read_fails_is_kept_and_reused_when_it_can_be_read_again()
    {
        string mine = SaveRoom(Dir, Hall, "new"), damaged = SaveRoom(Dir, Den, "new");
        byte[] whole = File.ReadAllBytes(mine);
        File.WriteAllBytes(damaged, whole[..100]);
        using (var other = new FileStream(mine, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        {
            other.Lock(0, 16);
            using (File.OpenHandle(mine, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { }   // it opens
            Assert.Throws<IOException>(() => { using var r = new FileStream(mine, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); r.ReadExactly(new byte[16]); });
            using (var use = CleanedByNew(damaged))
            {
                Assert.True(File.Exists(mine), "a good result was removed because it could not be read just then");
                Assert.Equal(AccessSavedCleaning.Failed, use.Cleaning);
                string told = Assert.Single(use.Problems);
                Assert.StartsWith($"{mine} could not be read to see whether this build of SkyWright can reuse it (", told);
                Assert.Contains(told, use.Lines());
            }
            other.Unlock(0, 16);
        }
        Assert.Equal(whole, File.ReadAllBytes(mine));
        using var next = CleanedByNew();
        Assert.Equal((AccessSavedCleaning.Done, 1), (next.Cleaning, next.RoomResultsRead));   // looked at again: the list does not name it
        Assert.NotNull(AccessSavedResults.Find(Dir, Hall, "Hall", Key("new")).Hit);
    }

    /// <summary>Every kind of damage that a whole read shows, each in a result that names this build: these are removed, and nothing else of this
    /// build is. The sound result beside it stays.</summary>
    [Theory]
    [InlineData("cut")]
    [InlineData("checksum")]
    [InlineData("key")]
    [InlineData("file name")]
    [InlineData("broken body")]
    [InlineData("field missing outside")]
    [InlineData("field missing inside")]
    [InlineData("field twice")]
    public void A_result_that_a_whole_read_shows_to_be_damaged_is_removed(string damage)
    {
        string sound = SaveRoom(Dir, Den, "new"), at = SaveRoom(Dir, Hall, "new"), raw = File.ReadAllText(at);
        string body = System.Text.Json.Nodes.JsonNode.Parse(raw)!["body"]!.GetValue<string>();
        static string Sealed(string b) => System.Text.Json.JsonSerializer.Serialize(new System.Text.Json.Nodes.JsonObject { ["sha256"] = AccessSavedKey.Of(b), ["body"] = b });
        string Changed(string old, string by) { Assert.Contains(old, body); return body.Replace(old, by); }
        string key = Path.GetFileNameWithoutExtension(at), other = Path.Combine(Path.GetDirectoryName(at)!, D + ".json");
        if (damage == "file name") { File.Move(at, other); at = other; }
        else File.WriteAllText(at, damage switch
        {
            "cut" => raw[..100],
            "checksum" => System.Text.Json.JsonSerializer.Serialize(new System.Text.Json.Nodes.JsonObject { ["sha256"] = D, ["body"] = body }),
            "key" => Sealed(Changed(key, D)),
            "broken body" => Sealed(body[..^1]),
            "field missing outside" => System.Text.Json.JsonSerializer.Serialize(new System.Text.Json.Nodes.JsonObject { ["body"] = body }),
            "field missing inside" => Sealed(Changed("\"complete\":true,", "")),
            _ => Sealed(Changed("\"complete\":true,", "\"complete\":true,\"complete\":true,")),
        });
        using var use = CleanedByNew(at);
        Assert.Empty(use.Problems);
        Assert.True(File.Exists(sound));
    }

    /// <summary>A result of <paramref name="room"/> by this build that also names a setup built on demand, written at a minute of a day.</summary>
    static string SaveWith(string dir, string room, string setup, int minute)
    {
        string at = AccessSavedResults.Save(dir, new AccessSavedRoom(room, "Hall", new Dictionary<string, string>(Parts("new")) { [setup] = "1" }, true, "[]", []));
        File.SetLastWriteTimeUtc(at, new DateTime(2026, 1, 2, 3, minute, 0, DateTimeKind.Utc));
        return at;
    }

    /// <summary>A sound result of another room, under its own name but in this room's folder and newer than this room's own: neither the
    /// setups the next key names nor the reason for a miss come from it. With no result of the room itself there, none is there.</summary>
    [Fact]
    public void Another_rooms_result_in_a_rooms_folder_is_not_taken_for_the_rooms_latest()
    {
        const string own = $"inputs>i:own>{Hall}", dens = $"inputs>i:dens>{Hall}";
        string mine = SaveWith(Dir, Hall, own, 1), den = SaveWith(Outside, Den, dens, 2);
        string stray = Path.Combine(Path.GetDirectoryName(mine)!, Path.GetFileName(den));
        File.Copy(den, stray); File.SetLastWriteTimeUtc(stray, File.GetLastWriteTimeUtc(den));
        Assert.True(File.GetLastWriteTimeUtc(stray) > File.GetLastWriteTimeUtc(mine));
        var parts = AccessSavedResults.LatestParts(Dir, Hall)!;
        Assert.Contains(own, parts);
        Assert.DoesNotContain(dens, parts);
        var found = AccessSavedResults.Find(Dir, Hall, "Hall", new AccessSavedKey(new Dictionary<string, string>(Parts("new")) { ["options"] = "third" }));
        Assert.Null(found.Hit);
        Assert.Equal(($"SkyWright checked Hall ({Hall}) again because the check's settings changed, and the mods selected for the check changed.", $"{own} | options"), (found.Why, found.Changed));
        File.Delete(mine);
        Assert.Null(AccessSavedResults.LatestParts(Dir, Hall));
        Assert.Equal(new AccessSavedLookup(null, null), AccessSavedResults.Find(Dir, Hall, "Hall", Key("new")));
    }

    /// <summary>The room's newest result cannot be read now: the older one is taken, the reason speaks of the one that was read, both files stay,
    /// and the newest is taken again when it can be read.</summary>
    [Fact]
    public void A_newest_result_that_cannot_be_read_leaves_the_older_one_in_use_and_the_reason_says_which_was_read()
    {
        const string older = $"inputs>i:older>{Hall}", newer = $"inputs>i:newer>{Hall}";
        string first = SaveWith(Dir, Hall, older, 1), second = SaveWith(Dir, Hall, newer, 2);
        byte[] was = File.ReadAllBytes(first), then = File.ReadAllBytes(second);
        AccessSavedKey Of(string setup) => new(new Dictionary<string, string>(Parts("new")) { [setup] = "1" });
        AccessSavedLookup Third() => AccessSavedResults.Find(Dir, Hall, "Hall", new AccessSavedKey(new Dictionary<string, string>(Parts("new")) { ["options"] = "third" }));
        using (var other = new FileStream(second, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        {
            other.Lock(0, 16);
            Assert.Contains(older, AccessSavedResults.LatestParts(Dir, Hall)!);
            Assert.NotNull(AccessSavedResults.Find(Dir, Hall, "Hall", Of(older)).Hit);
            Assert.Contains("its file could not be read: ", AccessSavedResults.Find(Dir, Hall, "Hall", Of(newer)).Why);
            Assert.Equal(($"SkyWright checked Hall ({Hall}) again because the check's settings changed, and the mods selected for the check changed.", $"{older} | options"), (Third().Why, Third().Changed));
            other.Unlock(0, 16);
        }
        Assert.Equal(was, File.ReadAllBytes(first));
        Assert.Equal(then, File.ReadAllBytes(second));
        Assert.Contains(newer, AccessSavedResults.LatestParts(Dir, Hall)!);
        Assert.Equal(($"SkyWright checked Hall ({Hall}) again because the check's settings changed, and the mods selected for the check changed.", $"{newer} | options"), (Third().Why, Third().Changed));
    }

    /// <summary>The clean-up looked through everything; only its own list could not be saved, and that is what it says.</summary>
    [Fact]
    public void A_list_that_cannot_be_saved_is_not_a_folder_that_could_not_be_looked_through()
    {
        string old = SaveRoom(Dir, Hall, "old"), mark = Path.Combine(Dir, AccessSavedUse.CleanedName);
        Directory.CreateDirectory(mark);
        using var use = CleanedByNew(old);
        string told = Assert.Single(use.Problems);
        Assert.StartsWith($"The list of the room results this clean-up looked at could not be saved as {mark} (", told);
        Assert.EndsWith("), so a later clean-up may need to open them again; check that the folder can be written.", told);
    }

    /// <summary>Whoever holds the folder is not known: the holder here is no scan.</summary>
    [Fact]
    public void A_folder_in_use_is_said_to_be_in_use_and_not_by_whom()
    {
        using (Take("new")) { }
        using var held = new FileStream(Path.Combine(Dir, AccessSavedUse.UseName), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var use = CleanedByNew();
        Assert.Contains("The saved results folder was in use by another program, so this scan cleaned up nothing there.", use.Lines());
    }

    /// <summary>A folder's size is measured, or measured as nothing, or not known with the reason; a clean-up that could not look is a
    /// failure, not another scan.</summary>
    [Fact]
    public void A_folder_that_cannot_be_read_is_neither_empty_nor_in_use_by_another_scan()
    {
        using (var fresh = Take("new")) { Assert.Equal(0L, fresh.Bytes); Assert.Contains($"Results are saved in {Dir}, which holds no saved results.", fresh.Lines()); }
        string old = Put(Dir, $"plugins/{Old}/{Reading}");
        var plugins = new DirectoryInfo(Path.Combine(Dir, "plugins"));
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        var acl = plugins.GetAccessControl(); acl.AddAccessRule(rule); plugins.SetAccessControl(acl);
        try
        {
            Assert.IsType<UnauthorizedAccessException>(Record.Exception(() => plugins.GetDirectories()));
            using var use = Take("new");
            Assert.Equal((AccessSavedCleaning.Failed, null, 0), (use.Cleaning, use.Off, use.Removed.Count));
            Assert.StartsWith($"The saved results folder {Dir} could not all be looked through for files that this build of SkyWright cannot reuse (", Assert.Single(use.Problems));
            Assert.Null(use.Bytes);
            Assert.Contains(use.Lines(), l => l.StartsWith($"Results are saved in {Dir}, whose size could not be read (", StringComparison.Ordinal));
        }
        finally { acl = plugins.GetAccessControl(); acl.RemoveAccessRule(rule); plugins.SetAccessControl(acl); }
        using var next = CleanedByNew(old);
        Assert.Equal(AccessSavedCleaning.Done, next.Cleaning);
    }
}

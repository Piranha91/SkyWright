using System.Text;
using HarnessShared;
using Xunit;

namespace SkyWright.Engine.Tests.Access;

// The reviewer's store cases (plan 13.92, board 15:20:47): a saved result that cannot be read is a miss with its reason and no
// exception escapes; two writers of one key each write their own temporary file and put it in place in one step, so a reader
// never sees part of a file; temporary files a stopped writer left are ignored by reads and removed only when they are the
// store's own, their process is gone and they are older than this process.
public class AccessSavedStoreCasesTests
{
    const string Room = "013A78:Skyrim.esm", Place = "FalkreathDengeirsHall";

    static Dictionary<string, string> Parts() => new(StringComparer.Ordinal)
    {
        [$"inputs combined {Room}"] = AccessSavedKey.Of("room 013A78 ... chair at (10, 20, 0)"),
        ["calibration"] = AccessSavedKey.Of("calibration v1"),
    };

    sealed class Dir : IDisposable
    {
        public readonly string Path = Directory.CreateTempSubdirectory("sw-store-cases-").FullName;
        public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
    }

    static AccessSavedRoom Saved(string result) => new(Room, Place, Parts(), true, result, []);

    public static TheoryData<string> Damages => new() { "held open by another program", "cut short", "half written", "not JSON", "another key inside" };

    [Theory]
    [MemberData(nameof(Damages))]
    public void A_saved_result_that_cannot_be_read_is_a_miss_with_its_reason_and_nothing_escapes(string damage)
    {
        using var d = new Dir();
        var key = new AccessSavedKey(Parts());
        string path = AccessSavedResults.Save(d.Path, Saved("[]"));
        byte[] whole = File.ReadAllBytes(path);
        FileStream? held = null;
        switch (damage)
        {
            case "held open by another program": held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); break;
            case "cut short": File.WriteAllBytes(path, whole[..(whole.Length - 7)]); break;
            case "half written": File.WriteAllBytes(path, whole[..(whole.Length / 2)]); break;
            case "not JSON": File.WriteAllBytes(path, Encoding.UTF8.GetBytes("\u0000\u0001 not a saved result")); break;
            default:
                // the file of another key put under this key's name
                var other = new Dictionary<string, string>(Parts()) { ["calibration"] = AccessSavedKey.Of("calibration v2") };
                string otherPath = AccessSavedResults.Save(d.Path, new AccessSavedRoom(Room, Place, other, true, "[]", []));
                File.Copy(otherPath, path, overwrite: true);
                break;
        }
        try
        {
            AccessSavedLookup? found = null;
            var ex = Record.Exception(() => found = AccessSavedResults.Find(d.Path, Room, Place, key));
            Assert.True(ex is null, $"the lookup let an exception escape: {ex}");
            Assert.Null(found!.Hit);
            Assert.NotNull(found.Why);
            Assert.EndsWith("the room is judged afresh.", found.Why);
            Assert.Contains(damage == "held open by another program" ? "could not be read" : damage == "another key inside" ? "another key" : "cut short or not a saved result", found.Why);
            var latest = Record.Exception(() => AccessSavedResults.LatestParts(d.Path, Room));
            Assert.True(latest is null, $"listing the room's saved results let an exception escape: {latest}");
        }
        finally { held?.Dispose(); }
    }

    [Fact]
    public void Two_writers_of_one_key_leave_a_valid_result_and_a_reader_never_sees_part_of_a_file()
    {
        using var d = new Dir();
        var key = new AccessSavedKey(Parts());
        // two results for the same key, large enough that a write takes a while
        string a = "[" + string.Join(",", Enumerable.Repeat("\"a\"", 40_000)) + "]", b = "[" + string.Join(",", Enumerable.Repeat("\"b\"", 40_000)) + "]";
        var faults = new System.Collections.Concurrent.ConcurrentQueue<string>();
        int hits = 0;
        using var stop = new CancellationTokenSource();
        void Write(string result)
        {
            for (int i = 0; i < 60; i++)
                try { AccessSavedResults.Save(d.Path, Saved(result)); }
                catch (Exception ex) { faults.Enqueue($"a writer failed: {ex.GetType().Name}: {ex.Message}"); }
        }
        var reader = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
                try
                {
                    var f = AccessSavedResults.Find(d.Path, Room, Place, key);
                    if (f.Hit is { } h) { Interlocked.Increment(ref hits); if (h.Result != a && h.Result != b) faults.Enqueue("the reader was given a result neither writer wrote"); }
                    else if (f.Why is not null) faults.Enqueue($"the reader saw a damaged file: {f.Why}");
                }
                catch (Exception ex) { faults.Enqueue($"the reader failed: {ex.GetType().Name}: {ex.Message}"); }
        });
        Task.WaitAll(Task.Run(() => Write(a)), Task.Run(() => Write(b)));
        stop.Cancel();
        reader.Wait();
        Assert.True(faults.IsEmpty, string.Join("\n", faults.Distinct().Take(5)));
        Assert.True(hits > 0, "the reader never found the saved result");
        var last = AccessSavedResults.Find(d.Path, Room, Place, key);
        Assert.NotNull(last.Hit);
        Assert.True(last.Hit!.Result == a || last.Hit.Result == b);
        // one file per key and no temporary file left
        Assert.Equal([key.Digest + ".json"], Directory.GetFiles(AccessSavedResults.FolderOf(d.Path, Room)).Select(Path.GetFileName).ToArray());
    }

    /// <summary>A reader looking for a key while its first result is being put in place finds nothing or the result; it is never
    /// told that the result was made with another key (the file can appear between the reader's two looks at the folder).</summary>
    [Fact]
    public void A_result_saved_while_it_is_looked_for_is_found_or_missing_and_never_called_another_keys()
    {
        var key = new AccessSavedKey(Parts());
        var told = new System.Collections.Concurrent.ConcurrentQueue<string>();
        for (int round = 0; round < 400; round++)
        {
            using var d = new Dir();
            using var saved = new ManualResetEventSlim();
            using var ready = new CountdownEvent(3);
            var readers = Enumerable.Range(0, 3).Select(_ => Task.Factory.StartNew(() =>
            {
                ready.Signal();
                bool last;
                do
                {
                    last = saved.IsSet;
                    var f = AccessSavedResults.Find(d.Path, Room, Place, key);
                    if (f.Why is not null) told.Enqueue(f.Why);
                    if (last && f.Hit is null) told.Enqueue("the result was not found after it was saved");
                } while (!last);
            }, TaskCreationOptions.LongRunning)).ToArray();
            ready.Wait();
            AccessSavedResults.Save(d.Path, Saved("[]"));
            saved.Set();
            Task.WaitAll(readers);
        }
        Assert.True(told.IsEmpty, string.Join("\n", told.Distinct().Take(5)));
    }

    [Fact]
    public void Temporary_files_are_ignored_by_reads_and_only_the_stores_own_stale_ones_are_removed()
    {
        using var d = new Dir();
        var key = new AccessSavedKey(Parts());
        string path = AccessSavedResults.Save(d.Path, Saved("[]"));
        string folder = Path.GetDirectoryName(path)!;
        var old = DateTime.UtcNow.AddDays(-2);
        string F(string name, string text = "{\"sha256\":") { string p = Path.Combine(folder, name); File.WriteAllText(p, text); File.SetLastWriteTimeUtc(p, old); return p; }
        string stale = F($"{key.Digest}.json.999999-{Guid.NewGuid():N}{AccessSavedResults.TempSuffix}");           // a stopped writer's
        string mine = F($"{key.Digest}.json.{Environment.ProcessId}-{Guid.NewGuid():N}{AccessSavedResults.TempSuffix}"); // a running writer's
        string fresh = Path.Combine(folder, $"{key.Digest}.json.999998-{Guid.NewGuid():N}{AccessSavedResults.TempSuffix}");
        File.WriteAllText(fresh, "{");                                                                                     // written after this process started
        string foreign = F("notes.saving");
        string other = F("readme.txt");
        Assert.NotNull(AccessSavedResults.Find(d.Path, Room, Place, key).Hit);
        Assert.Equal(1, AccessSavedResults.CleanStale(d.Path, Room));
        Assert.False(File.Exists(stale));
        Assert.All(new[] { mine, fresh, foreign, other, path }, p => Assert.True(File.Exists(p), $"{Path.GetFileName(p)} was removed"));
    }
}

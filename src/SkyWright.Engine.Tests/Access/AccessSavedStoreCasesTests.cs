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
        // each writer's result of each round is its own, for the same key, large enough that a write takes a while
        static string Text(int writer, int round) => "[" + string.Join(",", Enumerable.Repeat($"\"{(char)('a' + writer)}{round}\"", 40_000)) + "]";
        // which writer's which round a result is; null when it is not one whole result a writer wrote
        static (int Writer, int Round)? Of(string result) =>
            result.IndexOf('"', 2) is var end and > 3 && result[2] is 'a' or 'b' && int.TryParse(result.AsSpan(3, end - 3), out int round) && Text(result[2] - 'a', round) == result
                ? (result[2] - 'a', round) : null;
        const int rounds = 60, reads = 20;
        var faults = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var limit = System.Diagnostics.Stopwatch.StartNew();
        int hits = 0, writing = 2;
        int[] lastRound = [-1, -1];
        using var reading = new ManualResetEventSlim();
        // The reader and the writers have threads of their own, and no writer starts before the reader has looked once: a pool task
        // may be given no thread until the writers are done. The writers go on until the reader has read beside them.
        void Read()
        {
            int[] seen = [-1, -1];
            while (Volatile.Read(ref writing) > 0)
                try
                {
                    var f = AccessSavedResults.Find(d.Path, Room, Place, key);
                    if (f.Hit is { } h)
                    {
                        if (Of(h.Result) is not { } r) faults.Enqueue("the reader was given a result neither writer wrote");
                        else if (r.Round < seen[r.Writer]) faults.Enqueue("the reader was given a writer's earlier result after its later one");
                        else { seen[r.Writer] = r.Round; if (Volatile.Read(ref writing) == 2) Interlocked.Increment(ref hits); }
                    }
                    else if (f.Why is not null) faults.Enqueue($"the reader saw a damaged file: {f.Why}");
                    reading.Set();
                }
                catch (Exception ex) { faults.Enqueue($"the reader failed: {ex.GetType().Name}: {ex.Message}"); reading.Set(); }
        }
        void Write(int writer)
        {
            try
            {
                for (int i = 0; i < rounds || Volatile.Read(ref hits) < reads && faults.IsEmpty && limit.Elapsed < TimeSpan.FromSeconds(120); i++)
                {
                    AccessSavedResults.Save(d.Path, Saved(Text(writer, i)));
                    lastRound[writer] = i;
                    // what is saved now is this result or one the other writer put in its place, never this writer's earlier one
                    AccessSavedRoom? now = null;
                    for (int look = 0; now is null && look < 50; look++) now = AccessSavedResults.Find(d.Path, Room, Place, key).Hit;
                    if (now is null || Of(now.Result) is not { } r || r.Writer == writer && r.Round != i) faults.Enqueue("a result was saved and is not there");
                }
            }
            catch (Exception ex) { faults.Enqueue($"a writer failed: {ex.GetType().Name}: {ex.Message}"); }
            finally { Interlocked.Decrement(ref writing); }
        }
        var reader = new Thread(Read) { IsBackground = true }; var writers = new[] { 0, 1 }.Select(w => new Thread(() => Write(w)) { IsBackground = true }).ToList();
        reader.Start();
        Assert.True(reading.Wait(TimeSpan.FromSeconds(120)), "the reader did not start");
        foreach (var w in writers) w.Start();
        foreach (var w in writers) w.Join();
        reader.Join();
        Assert.True(faults.IsEmpty, string.Join("\n", faults.Distinct().Take(5)));
        Assert.True(hits >= reads, $"the reader found the saved result {hits} times while both wrote, not {reads}");
        var last = AccessSavedResults.Find(d.Path, Room, Place, key);
        Assert.NotNull(last.Hit);
        // the last write put in place is the last of one of the writers
        Assert.True(Of(last.Hit!.Result) is { } end && end.Round == lastRound[end.Writer], "the saved result is not the last one a writer saved");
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

    /// <summary>Another scan's result put in the room's folder as this key's own, written at <paramref name="minutes"/>.</summary>
    static void Publish(string dir, AccessSavedRoom saved, int minutes)
    {
        string path = AccessSavedResults.Save(dir, saved);
        if (saved.Room != Room)
        {
            string here = System.IO.Path.Combine(AccessSavedResults.FolderOf(dir, Room), System.IO.Path.GetFileName(path));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(here)!);
            File.Move(path, here);
            path = here;
        }
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(minutes));
    }

    /// <summary>A result of another key: this one but for <paramref name="part"/>, so a refusal that names the part names the file it was read from.</summary>
    static AccessSavedRoom Other(string part) => Saved("[\"other\"]") with { Parts = new Dictionary<string, string>(Parts()) { [part] = AccessSavedKey.Of("changed") } };
    static readonly string Inputs = $"inputs combined {Room}";

    /// <summary>What a lookup says of a result does not depend on when it was put in place: before the lookup, or by another scan
    /// between the lookup's two looks at the folder (the key's own file, then the room's other results). It is used, or refused with
    /// a sentence that says what is wrong with it. In every case a result lies there that differs in the room's inputs alone, so
    /// a sentence that names the inputs was made from that one and a sentence that names the calibration from the other.</summary>
    [Theory]
    [InlineData("this key", false, null)]
    [InlineData("this key", true, null)]
    [InlineData("another room inside", false, "could not be used (its file belongs to another room or key); the room is judged afresh.")]
    [InlineData("another room inside", true, "could not be used (its file belongs to another room or key); the room is judged afresh.")]
    [InlineData("not complete", false, "could not be used (its check, or that of a room joined to it, did not finish every use); the room is judged afresh.")]
    [InlineData("not complete", true, "could not be used (its check, or that of a room joined to it, did not finish every use); the room is judged afresh.")]
    [InlineData("another key", false, "was made with another calibration, so the room is judged afresh.")]
    [InlineData("another key", true, "was made with another calibration, so the room is judged afresh.")]
    [InlineData("another key, written earlier", false, "was made with another inputs combined 013A78:Skyrim.esm, so the room is judged afresh.")]
    [InlineData("another key, written earlier", true, "was made with another inputs combined 013A78:Skyrim.esm, so the room is judged afresh.")]
    public void A_result_put_in_place_before_or_during_a_lookup_is_judged_the_same_way(string what, bool during, string? refusal)
    {
        using var d = new Dir();
        Publish(d.Path, Other(Inputs), 1);
        int minutes = what == "another key, written earlier" ? 0 : 2;
        var result = what switch
        {
            "this key" => Saved("[\"mine\"]"),
            "another room inside" => Saved("[\"mine\"]") with { Room = "013A79:Skyrim.esm" },
            "not complete" => Saved("[\"mine\"]") with { Complete = false },
            _ => Other("calibration"),
        };
        bool looked = false;
        if (!during) Publish(d.Path, result, minutes);
        var found = AccessSavedResults.Find(d.Path, Room, Place, new AccessSavedKey(Parts()), () => { looked = true; if (during) Publish(d.Path, result, minutes); });
        Assert.Equal(during || what.StartsWith("another key", StringComparison.Ordinal), looked);   // the key's own file is looked for first
        Assert.Equal(refusal is null ? null : (refusal.StartsWith("was made", StringComparison.Ordinal) ? $"The most recent saved result of {Place} ({Room}) that this scan could read " : $"The saved result of {Place} ({Room}) ") + refusal, found.Why);
        Assert.Equal(refusal is null ? "[\"mine\"]" : null, found.Hit?.Result);
    }

    /// <summary>Two results put in place between a lookup's two looks, this key's own and another key's: the own one is used, whichever
    /// was written last. The other one carries a part of its own, which shows that it is the room's newest result.</summary>
    [Theory]
    [InlineData(3)]
    [InlineData(2)]
    [InlineData(1)]
    public void A_result_saved_during_a_lookup_is_used_whatever_else_was_saved_beside_it(int otherAt)
    {
        using var d = new Dir();
        Publish(d.Path, Other(Inputs), 0);
        var found = AccessSavedResults.Find(d.Path, Room, Place, new AccessSavedKey(Parts()), () =>
        {
            Publish(d.Path, Saved("[\"mine\"]"), 2);
            Publish(d.Path, Other("option selection"), otherAt);
            if (otherAt != 2) Assert.Equal(otherAt > 2, AccessSavedResults.LatestParts(d.Path, Room)!.Contains("option selection"));
        });
        Assert.Null(found.Why);
        Assert.Equal("[\"mine\"]", found.Hit?.Result);
    }

    /// <summary>Which of a room's results is its newest does not depend on the order the folder lists them in: the later written, and
    /// of two written at one time the first by name.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_newest_result_does_not_depend_on_the_order_of_the_folder(bool reversed)
    {
        var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var files = new[] { ("a.json", t), ("b.json", t.AddMinutes(1)), ("c.json", t.AddMinutes(1)), ("d.json", t.AddMinutes(-1)) };
        Assert.Equal(["b.json", "c.json", "a.json", "d.json"], (reversed ? files.Reverse() : files).NewestFirst());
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

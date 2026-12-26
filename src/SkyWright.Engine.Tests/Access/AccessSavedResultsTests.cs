using HarnessShared;
using Xunit;

namespace SkyWright.Engine.Tests.Access;

// A room's saved result is reused only when every part of its key matches and it is complete (plan 13.70 (2), HANDBACK-4 (5)):
// each changed part misses and is named; undoing it hits again; a stopped room or one with an exception is never reused; a
// truncated file, a flipped byte and a file of another key are refused with one sentence; a change in a room the check read for
// it misses the room that read it.
public class AccessSavedResultsTests
{
    const string Room = "013A78:Skyrim.esm", Place = "FalkreathDengeirsHall", Dep = "013A79:Skyrim.esm";

    static Dictionary<string, string> Parts() => new(StringComparer.Ordinal)
    {
        [$"inputs combined {Room}"] = AccessSavedKey.Of("room 013A78 ... chair at (10, 20, 0)"),
        [$"inputs arm:previous {Room}"] = AccessSavedKey.Of("room 013A78 ... chair at (10, 20, 0) previous"),
        [$"inputs combined {Dep}"] = AccessSavedKey.Of("room 013A79 ... door"),
        ["model meshes\\furniture\\chair.nif"] = AccessSavedKey.Of([1, 2, 3]),
        ["build engine"] = AccessSavedKey.Of([9, 9]),
        ["build probe"] = AccessSavedKey.Of([8, 8]),
        ["calibration"] = AccessSavedKey.Of("calibration v1"),
        ["markers"] = AccessSavedKey.Of("markers v1"),
        ["option selection"] = AccessSavedKey.Of("Snazzy; COTN"),
    };

    static AccessSavedRoom Saved(Dictionary<string, string> parts, bool complete = true) =>
        new(Room, Place, parts, complete, "{\"uses\":[{\"outcome\":\"NotAssessed\"}]}", [Dep]);

    [Fact]
    public void A_saved_result_is_reused_only_when_every_key_part_matches_and_it_is_complete()
    {
        string dir = Path.Combine(Path.GetTempPath(), "sw-saved-" + Guid.NewGuid().ToString("N"));
        try
        {
            var parts = Parts();
            var key = new AccessSavedKey(parts);
            // nothing saved yet: no hit and nothing to say
            Assert.Equal(new AccessSavedLookup(null, null), AccessSavedResults.Find(dir, Room, Place, key));
            string path = AccessSavedResults.Save(dir, Saved(parts));
            var hit = AccessSavedResults.Find(dir, Room, Place, key);
            Assert.NotNull(hit.Hit); Assert.Null(hit.Why);
            Assert.Equal(Saved(parts).Result, hit.Hit!.Result);
            Assert.Equal([Dep], hit.Hit.Dependencies);

            // each changed part misses and names the part; undoing it hits again
            foreach (var part in new[] { $"inputs combined {Room}", "model meshes\\furniture\\chair.nif", "build engine", "calibration", "option selection", $"inputs combined {Dep}" })
            {
                var changed = new Dictionary<string, string>(parts) { [part] = AccessSavedKey.Of("changed " + part) };
                var miss = AccessSavedResults.Find(dir, Room, Place, new AccessSavedKey(changed));
                Assert.Null(miss.Hit);
                Assert.Equal($"The most recent saved result of {Place} ({Room}) that this scan could read was made with another {part}, so the room is judged afresh.", miss.Why);
                Assert.NotNull(AccessSavedResults.Find(dir, Room, Place, new AccessSavedKey(parts)).Hit);
            }

            // a stopped room (or one whose check threw) is never reused as complete
            var stoppedParts = new Dictionary<string, string>(parts) { ["option budget"] = AccessSavedKey.Of("600 s") };
            AccessSavedResults.Save(dir, Saved(stoppedParts, complete: false));
            var stopped = AccessSavedResults.Find(dir, Room, Place, new AccessSavedKey(stoppedParts));
            Assert.Null(stopped.Hit);
            Assert.Equal($"The saved result of {Place} ({Room}) could not be used (its check, or that of a room joined to it, did not finish every use); the room is judged afresh.", stopped.Why);

            // a truncated file, a flipped byte and a file of another key are refused with the sentence
            byte[] good = File.ReadAllBytes(path);
            File.WriteAllBytes(path, good[..(good.Length / 2)]);
            Assert.Equal($"The saved result of {Place} ({Room}) could not be used (its file is cut short or not a saved result); the room is judged afresh.",
                         AccessSavedResults.Find(dir, Room, Place, key).Why);
            Assert.Null(AccessSavedResults.Find(dir, Room, Place, key).Hit);
            var flipped = (byte[])good.Clone();
            int at = Array.LastIndexOf(flipped, (byte)'N');                     // a letter inside the saved result's text
            flipped[at] = (byte)'M';
            File.WriteAllBytes(path, flipped);
            Assert.Equal($"The saved result of {Place} ({Room}) could not be used (its file does not match its own checksum); the room is judged afresh.",
                         AccessSavedResults.Find(dir, Room, Place, key).Why);
            File.WriteAllBytes(path, good);
            Assert.NotNull(AccessSavedResults.Find(dir, Room, Place, key).Hit);
            var other = new Dictionary<string, string>(parts) { ["calibration"] = AccessSavedKey.Of("calibration v2") };
            string otherPath = Path.Combine(AccessSavedResults.FolderOf(dir, Room), new AccessSavedKey(other).Digest + ".json");
            File.Copy(path, otherPath);
            Assert.Equal($"The saved result of {Place} ({Room}) could not be used (its file belongs to another key); the room is judged afresh.",
                         AccessSavedResults.Find(dir, Room, Place, new AccessSavedKey(other)).Why);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}

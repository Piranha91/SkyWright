using System.Text.Json;
using System.Text.Json.Nodes;

namespace ViewProbe;

static class PlanesSelectionMapSelfTest
{
    internal static void Run(Action<bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(), "planes-selection-map-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string first = Path.Combine(dir, "first selection.json"), second = Path.Combine(dir, "second selection.json"), map = Path.Combine(dir, "map.json");
            File.WriteAllText(first, """{"schema":"occlusion-report-selection/1","planes":["000800:Test.esp"],"subjects":["000900:Test.esp"]}""");
            File.WriteAllText(second, """{"schema":"occlusion-report-selection/1","planes":["000801:Test.esp"],"subjects":["000901:Test.esp"]}""");
            var a = PlanesReportSelection.Read(first); var b = PlanesReportSelection.Read(second);
            JsonObject Manifest() => JsonSerializer.SerializeToNode(new { schema = PlanesReportSelection.MapSchema,
                views = new[] { new { view = "first view", selection = Path.GetFileName(first), sha256 = a.Sha256 },
                    new { view = "second view", selection = Path.GetFileName(second), sha256 = b.Sha256 } } })!.AsObject();
            IReadOnlyDictionary<string, PlanesReportSelection> Read(JsonObject doc, params string[] labels)
            { File.WriteAllText(map, doc.ToJsonString()); return PlanesReportSelection.ReadMap(map, labels); }
            string[] labels = { "first view", "second view" };
            var mapped = Read(Manifest(), labels);
            check(mapped[labels[0]].Sha256 == a.Sha256 && mapped[labels[1]].Sha256 == b.Sha256 && a.Sha256 != b.Sha256,
                "SM1 separate views retain their own exact selection bytes");
            bool Refused(JsonObject doc, params string[] names)
            { try { Read(doc, names); return false; } catch (InvalidDataException) { return true; } }
            void Reject(string name, Action<JsonObject> change)
            { var doc = Manifest(); change(doc); check(Refused(doc, labels), name); }
            Reject("SM2 swapped selection paths refuse", d => d["views"]![0]!["selection"] = Path.GetFileName(second));
            Reject("SM3 altered selection hashes refuse", d => d["views"]![0]!["sha256"] = new string('0', 64));
            Reject("SM4 missing mapped views refuse", d => d["views"]!.AsArray().RemoveAt(1));
            Reject("SM5 unexpected mapped views refuse", d => d["views"]![1]!["view"] = "unrequested");
            Reject("SM6 repeated mapped views refuse", d => d["views"]![1]!["view"] = labels[0]);
            check(Refused(Manifest(), labels[0], labels[0]), "SM7 duplicate worklist labels cannot bind two selections");
            Reject("SM8 unknown map fields refuse", d => d["ignored"] = true);
            Reject("SM9 unsupported map schemas refuse", d => d["schema"] = "occlusion-report-selection-map/0");
            var shared = Manifest(); shared["views"]![1]!["selection"] = Path.GetFileName(first); shared["views"]![1]!["sha256"] = a.Sha256;
            var same = Read(shared, labels);
            check(same.Values.All(s => s.Sha256 == a.Sha256), "SM10 multiple cameras may share one unchanged pair selection");
            shared["views"]![1]!["sha256"] = b.Sha256;
            check(Refused(shared, labels), "SM11 repeated file paths still validate each requested hash");
            File.AppendAllText(first, " ");
            check(Refused(Manifest(), labels), "SM12 even semantically identical changed file bytes invalidate the map");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}

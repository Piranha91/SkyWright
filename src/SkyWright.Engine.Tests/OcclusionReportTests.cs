using System.Text.Json.Nodes;
using Xunit;

namespace SkyWright.Engine.Tests;

[Trait("tier", "unit")]
public sealed class OcclusionReportTests
{
    const string Subject = "000B01:Mod.esp";
    static JsonObject Report() => JsonNode.Parse("""
        {"schema":"occlusion-view-research-v2","candidateBodies":[
          {"id":0,"subject":"000B01:Mod.esp","shape":"wall","block":7,"reason":null},
          {"id":1,"subject":"000B02:Mod.esp","status":"unassessed","reason":"unreadable mesh"}],
         "planes":[{"formKey":"000A01:Planes.esp","candidates":[
          {"candidate":0,"relation":"Inside","predictedCulled":true,
           "visibility":{"RasterPixels":12,"VisiblePixels":10,"HiddenPixels":2,"Issue":null,"Assessed":true,
            "Band":{"Policy":"occlusion-visible-band/1","InBandPixels":3,"Issue":null,"Assessed":true}}},
          {"candidate":1}]}]}
        """)!.AsObject();
    static JsonObject Overlay(JsonObject report) => report["planes"]![0]!["candidates"]![0]!.AsObject();
    static OcclusionPixelResult Score(JsonObject report, string subject = Subject, bool complete = true)
        => OcclusionReport.ScoreSubject(OcclusionReport.ReadPlanes(report).Single(), subject, complete);

    [Fact]
    public void Borrowed_join_preserves_identity_and_scores_the_actual_overlay()
    {
        var doc = Report(); var row = OcclusionReport.ReadPlanes(doc).Single().Rows.First();
        Assert.Same(doc["candidateBodies"]![0], row.Body); Assert.Same(Overlay(doc), row.Overlay);
        Assert.Equal(Subject, row["subject"]!.GetValue<string>());
        var result = Score(doc); Assert.True(result.VisibleHiding); Assert.Equal(3, result.InBandPixels);
        Assert.Equal(10, result.WholeRasterPixels); Assert.Equal(31, result.NativePixels);
        Assert.False(Score(doc, complete: false).VisibleHiding);
    }

    [Fact]
    public void Legacy_materialisation_preserves_sparse_rows_and_scores_identically()
    {
        var doc = Report(); var rows = OcclusionReport.Materialise(doc).Single();
        Assert.False(rows[0].ContainsKey("id")); Assert.False(rows[0].ContainsKey("candidate"));
        Assert.False(rows[1].ContainsKey("predictedCulled")); Assert.False(rows[1].ContainsKey("shape"));
        var old = new JsonObject { ["schema"] = OcclusionReport.SchemaV1,
            ["planes"] = new JsonArray(new JsonObject { ["candidates"] = new JsonArray(rows.Select(r => (JsonNode)r).ToArray()) }) };
        Assert.Equal(Score(doc).InBandPixels, Score(old).InBandPixels);
        Assert.True(Score(old).VisibleHiding);
    }

    [Fact]
    public void Unknown_sparse_missing_and_refused_subjects_are_unassessed()
    {
        Assert.False(Score(Report(), "000B02:Mod.esp").Assessed);
        Assert.False(Score(Report(), "000B03:Mod.esp").Assessed);
        var doc = Report(); Overlay(doc)["relation"] = "unassessed: unsupported orientation";
        var refusal = Score(doc); Assert.False(refusal.VisibleHiding);
        Assert.Contains("unassessed: unsupported orientation", refusal.Issues);
        doc = Report(); Overlay(doc)["predictedCulled"] = false;
        Assert.False(Score(doc).Assessed);
    }

    [Theory]
    [InlineData("RasterPixels")][InlineData("VisiblePixels")][InlineData("HiddenPixels")]
    [InlineData("Issue")][InlineData("Assessed")]
    public void Missing_required_visibility_field_cannot_default_to_zero(string field)
    {
        var doc = Report(); Overlay(doc)["visibility"]!.AsObject().Remove(field);
        var score = Score(doc); Assert.False(score.Assessed); Assert.Equal(1, score.UnassessedShapes);
    }

    [Fact]
    public void Inconsistent_assessed_flags_and_missing_band_fields_are_refused()
    {
        var doc = Report(); Overlay(doc)["visibility"]!["Assessed"] = false;
        Assert.False(Score(doc).Assessed);
        doc = Report(); Overlay(doc)["visibility"]!["Band"]!["Assessed"] = false;
        Assert.False(Score(doc).Assessed);
        foreach (var field in new[] { "Policy", "Issue", "Assessed", "InBandPixels" })
        { doc = Report(); Overlay(doc)["visibility"]!["Band"]!.AsObject().Remove(field); Assert.False(Score(doc).Assessed); }
    }

    [Fact]
    public void A_written_blocker_check_is_read_back_and_decides_an_incomplete_scene()
    {
        OcclusionPixelResult With(BlockerCheck check)
        {
            var doc = Report();
            Overlay(doc)["visibility"]!["Blockers"] = System.Text.Json.JsonSerializer.SerializeToNode(check);
            return Score(doc, complete: false);
        }
        Assert.True(With(new(3, null, null)).VisibleHiding);
        Assert.Contains("Bridge", Assert.Single(With(new(3, null, "Bridge")).Issues));
        Assert.False(With(new(null, null, null)).Assessed);
        var bad = Report(); Overlay(bad)["visibility"]!["Blockers"] = new JsonObject { ["Moving"] = null };
        Assert.False(Score(bad, complete: false).Assessed);
    }

    // The Windhelm bridge behind an eFPS plane, from the offline render of 2027-01-01.
    // Four of its six parts are hidden and measured, one crosses the plane, and one has a material the renderer does
    // not support. The scene round it was not fully drawn.
    const string Bridge = "09F280:Skyrim.esm";
    static JsonObject BridgeReport() => JsonNode.Parse(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "fixtures", "windhelm-bridge-report-only.json")))!.AsObject();
    static IEnumerable<JsonObject> Measured(JsonObject report) => report["planes"]![0]!["candidates"]!.AsArray()
        .Select(c => c!["visibility"]).OfType<JsonObject>();

    [Fact]
    public void A_proven_loss_stands_beside_an_unread_part_which_stays_noted()
    {
        var doc = BridgeReport(); Assert.Equal(6, doc["candidateBodies"]!.AsArray().Count);
        foreach (bool complete in new[] { false, true })
        {
            var score = Score(doc, Bridge, complete);
            Assert.True(score.Assessed); Assert.True(score.VisibleHiding);
            Assert.Equal(38_660, score.InBandPixels); Assert.Equal(4, score.VisibleShapes);
            Assert.Equal(1, score.UnassessedShapes); Assert.Contains("material unsupported", Assert.Single(score.Issues));
        }
    }

    [Fact]
    public void A_missing_bridge_across_the_sightline_keeps_the_same_view_uncertain()
    {
        var doc = BridgeReport();
        foreach (var seen in Measured(doc)) seen["Blockers"]!["Missing"] = "Missing bridge";
        var score = Score(doc, Bridge, complete: false);
        Assert.False(score.Assessed); Assert.False(score.VisibleHiding);
        Assert.Contains(score.Issues, i => i.StartsWith("Missing bridge", StringComparison.Ordinal));
    }

    [Fact]
    public void A_zero_loss_with_an_unread_part_is_never_cleared()
    {
        var doc = BridgeReport();
        foreach (var seen in Measured(doc))
        {
            seen["HiddenPixels"] = seen["RasterPixels"]!.DeepClone(); seen["VisiblePixels"] = 0;
            seen["Band"]!["InBandPixels"] = 0; seen["Blockers"]!["InBandPastFixed"] = 0;
        }
        foreach (bool complete in new[] { false, true })
        {
            var score = Score(doc, Bridge, complete);
            Assert.False(score.Assessed); Assert.False(score.VisibleHiding); Assert.Equal(1, score.UnassessedShapes);
        }
        // with that part read and outside the plane, the same zero does count
        doc["candidateBodies"]![4]!["reason"] = null; doc["candidateBodies"]![4]!["sourceIssue"] = null;
        doc["planes"]![0]!["candidates"]![4]!["relation"] = "Outside";
        Assert.True(Score(doc, Bridge, complete: false) is { Assessed: true, VisibleHiding: false });
    }

    [Fact]
    public void A_report_that_contradicts_itself_still_refuses_a_loss()
    {
        var doc = BridgeReport(); doc["planes"]![0]!["candidates"]![1]!["predictedCulled"] = true;
        Assert.False(Score(doc, Bridge).Assessed);
    }

    [Fact]
    public void Bad_schema_join_and_duplicate_overlays_are_rejected()
    {
        void Reject(Action<JsonObject> change)
        { var doc = Report(); change(doc); Assert.Throws<InvalidDataException>(() => OcclusionReport.Materialise(doc)); }
        Reject(d => d["schema"] = "future");
        Reject(d => d["candidateBodies"]![0]!["id"] = 1);
        Reject(d => Overlay(d)["candidate"] = 9);
        Reject(d => Overlay(d)["subject"] = Subject);
        Reject(d => d["planes"]![0]!["candidates"]!.AsArray().Add(Overlay(d).DeepClone()));
    }
}

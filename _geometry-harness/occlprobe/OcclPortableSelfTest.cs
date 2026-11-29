using System.Text;

static class OcclPortableSelfTest
{
    internal static void Run(string dir, string source, OcclDirectedBinding binding, OcclDirectedPairResult pair,
        OcclDirectedMeasurement measurement, Action<string, bool, string> check)
    {
        bool Refuses(Action act) { try { act(); return false; } catch (Exception ex) when (ex is IOException or InvalidDataException) { return true; } }
        string folder = Path.Combine(dir, "portable"), destination = Path.Combine(folder, "resume.work.jsonl");
        var files = OcclDirectedCheckpoint.Export(source, destination, binding);
        var saved = OcclDirectedCheckpoint.Read(destination, binding);
        var copied = saved.Measurements[measurement.ViewId];
        check("PC1 portable export keeps committed pairs and exact report identity", saved.Pairs.Single().Id == pair.Id
            && copied.ReportSha256 == measurement.ReportSha256 && copied.ReportPath.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && files.Count == 2 && OcclRenderEvidence.ReadFile(copied.ReportPath, copied.ReportSha256).Sha256 == measurement.ReportSha256,
            "checkpoint and report bytes, not a re-scored approximation");
        string relocated = Path.Combine(dir, "relocated");
        foreach (string file in files)
        {
            string to = Path.Combine(relocated, Path.GetRelativePath(folder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Copy(file, to);
        }
        var moved = OcclDirectedCheckpoint.Read(Path.Combine(relocated, Path.GetFileName(destination)), binding);
        var movedReport = moved.Measurements[measurement.ViewId];
        byte[] sourceBytes = File.ReadAllBytes(measurement.ReportPath);
        try
        {
            File.WriteAllText(measurement.ReportPath, "changed source report");
            check("PC2 relocated package reads its own copied report after the original changes",
                movedReport.ReportPath.StartsWith(relocated + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && OcclRenderEvidence.ReadFile(movedReport.ReportPath, movedReport.ReportSha256).Sha256 == measurement.ReportSha256,
                "no dependency on original run folder");
            string invalid = Path.Combine(dir, "bad-export.work.jsonl");
            check("PC3 changed source bytes invalidate an attempted export", Refuses(() => OcclDirectedCheckpoint.Export(source, invalid, binding))
                && Refuses(() => OcclDirectedCheckpoint.Read(invalid, binding)), "the failed copy cannot be resumed");
        }
        finally { File.WriteAllBytes(measurement.ReportPath, sourceBytes); }
        string escape = Path.Combine(dir, "escaping.work.jsonl");
        using (var writer = new OcclDirectedCheckpoint(escape, binding))
        { writer.Pair(pair); writer.Measurement(measurement with { ReportPath = "../outside-planes.json" }); }
        check("PC4 portable report paths cannot escape the package", Refuses(() => OcclDirectedCheckpoint.Read(escape, binding)), "relative path containment");
        check("PC5 export refuses existing destinations and changed builds", Refuses(() => OcclDirectedCheckpoint.Export(source, destination, binding))
            && Refuses(() => OcclDirectedCheckpoint.Read(destination, binding with { Build = "changed" })), "no overwrite or identity relaxation");
        string cancelledPath = Path.Combine(dir, "cancelled-export.work.jsonl"); bool cancelled = false;
        try { OcclDirectedCheckpoint.Export(source, cancelledPath, binding, new CancellationToken(true)); }
        catch (OperationCanceledException) { cancelled = true; }
        check("PC6 cancelled export publishes no checkpoint", cancelled && !File.Exists(cancelledPath), "cancel before copying");
        File.WriteAllBytes(movedReport.ReportPath, Encoding.UTF8.GetBytes("{\"changed\":true}"));
        check("PC7 a changed bundled report still fails its measurement hash", Refuses(() => OcclRenderEvidence.ReadFile(movedReport.ReportPath, movedReport.ReportSha256)),
            "portable does not mean trusted without revalidation");
    }
}

using SkyWright.Engine;

namespace RunControl;

/// <summary>The earlier scan a comparison of access warnings is made with: the bytes of its joined access file, taken out of a results folder that
/// verify-bundle's own rule found whole, or the sentence that says why nothing is compared. A warning removed from that file together with its rows and
/// counts leaves nothing in the file that contradicts itself; the folder's manifest and check results give it away, so a file with no folder is refused.</summary>
public sealed class AccessEarlier
{
    AccessEarlier(byte[]? join, string? refusal, string? record) => (Join, Refusal, Record) = (join, refusal, record);

    /// <summary>The earlier scan's joined file as it was when its folder was verified; null when nothing is compared.</summary>
    internal byte[]? Join { get; }

    /// <summary>Why nothing is compared, as the step records it.</summary>
    internal string? Refusal { get; }

    /// <summary>Where verify-bundle's answer for the earlier folder was written, in this scan's bundle; null when there was no folder to verify.</summary>
    internal string? Record { get; }

    /// <summary>Verifies the earlier results folder and takes its joined file. Nothing is written into that folder: the answer goes to <paramref name="record"/>,
    /// under this scan's bundle <paramref name="d"/>. Whether that scan settled every use (evaluation.complete) is not asked: a whole folder with uses left open
    /// still answers its warnings. <paramref name="meanwhile"/>: the self-tests' own, run once the folder's files have been hashed. Never throws for what the earlier folder holds, so a bad one costs the comparison and not this scan.</summary>
    public static AccessEarlier Take(string results, string d, string record, Action? meanwhile = null)
    {
        if (!Directory.Exists(results)) return new(null, File.Exists(results) ? AccessJoinFile.EarlierContradicts : AccessJoinFile.EarlierUnread, null);
        string answer = PyPath.Join(d, record);
        Directory.CreateDirectory(Path.GetDirectoryName(answer)!);
        try
        {
            int exit = VerifyBundle.Run(results, answer, quiet: true, hashed: meanwhile);
            var said = PyValue.Dict(PyJson.LoadEvalFile(answer));
            var bundle = Ev.OrEmpty(said.Get("bundle"));
            if (exit != Exit.Ok || !Ev.Eq(bundle.Get("complete"), true))
            {
                var defects = Ev.Items(bundle.Get("defects")).Select(x => Ev.Str(Ev.G(x, "kind"))).ToList();
                return new(null, defects.Contains(AccessJoinBundle.OtherVersionKind) ? AccessJoinFile.OtherVersion
                    : defects.Contains("manifest-missing") || defects.Contains("access-join-unreadable") ? AccessJoinFile.EarlierUnread : AccessJoinFile.EarlierContradicts, record);
            }
            if (Ev.OrEmpty(Ev.OrEmpty(said.Get("accessChecks")).Get("files")).Get("join") is not PyDict file) return new(null, AccessJoinFile.EarlierUnread, record);
            byte[] join = File.ReadAllBytes(PyPath.Join(results, Ev.Str(file["path"])));
            // read once and held to the digest the manifest records and the verifier found, should the folder have changed since
            return Ev.Eq(file.Get("sha256"), Hashing.Sha256Bytes(join)) ? new(join, null, record) : new(null, AccessJoinFile.EarlierContradicts, record);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return new(null, AccessJoinFile.EarlierContradicts, File.Exists(answer) ? record : null); }
    }

    /// <summary>Why a scan's results cannot be written to <paramref name="output"/> while it is compared with the results in <paramref name="earlier"/>: one is the
    /// other or lies inside it, so writing would change the earlier scan. Both are taken where they really are, so a folder reached through a junction or a link counts as
    /// the folder it leads to. A junction further down in either folder is not looked for. Null: they are apart.</summary>
    internal static string? Overlap(string earlier, string output)
    {
        static string Real(string p) => PyPath.NormCase(PyPath.Resolve(p)).Replace('/', '\\').TrimEnd('\\') + "\\";
        string e = Real(earlier), o = Real(output);
        return e.StartsWith(o, StringComparison.Ordinal) || o.StartsWith(e, StringComparison.Ordinal)
            ? $"This scan's results folder ({output}) and the earlier scan's ({earlier}) overlap, so writing one would change the other; choose another folder for this scan's results." : null;
    }

    /// <summary>A joined file of the self-tests' own, whose folder holds no whole bundle. No command reaches it.</summary>
    internal static AccessEarlier ForSelfTest(string joinedFile) => new(File.ReadAllBytes(joinedFile), null, null);
}

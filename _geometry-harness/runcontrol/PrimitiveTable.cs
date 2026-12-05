namespace RunControl;

/// <summary>The caller's measured primitive table. A plan freezes the explicitly named file and passes
/// that copy to stateprobe; ambient environment variables and harness settings never select a table.</summary>
public static class PrimitiveTable
{
    public const string FileName = "inputs/primitive-solidity.json";
    public const string NoneGiven = "no --primitive-solidity input was given";

    /// <summary>A named table that is missing or invalid refuses the plan; omission is recorded as not given.</summary>
    public static (PyDict? record, byte[]? bytes, string? refusal) Read(string? flag)
    {
        string? path = string.IsNullOrEmpty(flag) ? null : flag;
        const string source = "--primitive-solidity";
        if (path == null) return (new PyDict { ["given"] = false, ["why"] = NoneGiven }, null, null);
        if (!File.Exists(path))
            return (null, null, $"the primitive table {path} (from {source}) does not exist; point {source} at station Q's "
                                + "table or remove it to evaluate without one.");
        byte[] data = File.ReadAllBytes(path);
        object? rows;
        try { rows = PyJson.Loads(PyJson.Decode(data, bom: false)); }
        catch (FormatException ex)
        {
            return (null, null, $"the primitive table {path} (from {source}) is not JSON ({ex.Message}); fix the table or remove {source}.");
        }
        bool measured = rows is List<object?> { Count: > 0 } list
                        && list.All(r => r is PyDict d && PyValue.Strip(Py.Truthy(d.Get("evidence")) ? PyText.Str(d["evidence"]) : "").Length > 0);
        if (!measured)
            return (null, null, $"the primitive table {path} (from {source}) is not a list of measured entries each naming its "
                                + $"evidence; fix the table or remove {source}.");
        return (new PyDict
        {
            ["given"] = true, ["file"] = FileName, ["sha256"] = Hashing.Sha256Bytes(data), ["source"] = source, ["path"] = PyPath.Str(path),
            ["entries"] = (long)((List<object?>)rows!).Count,
        }, data, null);
    }
}

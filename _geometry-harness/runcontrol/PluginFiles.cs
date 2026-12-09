using HarnessShared;

namespace RunControl;

/// <summary>What the controller reads from a plugin file, through the probes' own header reader (PluginHeader).</summary>
public static class PluginFiles
{
    /// <summary>The plugin extensions: SkyWright.Core's list, not one of runcontrol's own.</summary>
    public static readonly string[] Suffixes = SkyWright.Core.PluginFile.Extensions;

    /// <summary>A file whose name ends in a plugin extension (SkyWright.Core's rule).</summary>
    public static bool IsPlugin(string path) => SkyWright.Core.PluginFile.IsPlugin(path);

    // V1-7: the file is in the modder's own folders (a mod, MO2's overwrite or the game's Data), so it is the scan's answer
    // (a choice refusal), not a fault of SkyWright's
    static PluginHeader Read(string path) =>
        PluginHeader.TryRead(path)
        ?? throw new ChoiceRefusal($"{PyPath.Name(path)} is not a plugin the game can read (it has no TES4 header); check the file at "
                                   + $"{PyOrder.Fwd(path)}, and reinstall the mod it comes from or remove it.");

    /// <summary>One plugin's header as the preparation records it: path, sha256, masters, and the header's own ESM and
    /// ESL bits (what the file states; IsMaster is the load-group test).</summary>
    public static PyDict Header(string path)
    {
        string p = PyPath.Str(path);
        var h = Read(p);
        return new PyDict
        {
            ["path"] = PyOrder.Fwd(p), ["sha256"] = Hashing.Sha256File(p), ["masters"] = Py.Objs(h.Masters),
            ["esm"] = h.EsmBitSet, ["esl"] = h.EslBitSet,
        };
    }

    /// <summary>The record count a plugin's header states, or null when it states none.</summary>
    public static long? Records(string path) => Read(PyPath.Str(path)).Records;

    /// <summary>Whether a plugin loads with the masters: its header's ESM bit, or the extension the engine treats as
    /// master-flagged (the header reader's own two halves of MasterFlag).</summary>
    public static bool IsMaster(string name, PyDict headers) =>
        Py.Truthy((headers.Get(name) as PyDict)?.Get("esm")) || PluginHeader.MasterExtension(name);
}

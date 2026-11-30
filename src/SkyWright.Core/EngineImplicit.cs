using System.Text.Json;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Core;

/// <summary>Engine-supplied forms: real forms the engine creates itself, which no plugin defines, so the load-order index
/// cannot resolve them. The set is data, <c>engine-supplied-forms.json</c>, each entry citing its sources. A PRECISE set,
/// never a range: most ids below 0x800 in Skyrim.esm are ordinary records there.
/// <para>ANY tool that flags "target not in the active load order" must exempt them, and only AFTER ordinary resolution
/// fails, so a plugin that does define a record at one of these ids still resolves to it. Today that is the errors
/// sweep, the dialogue condition lints, the SKSE config audit, and the identity resolver behind
/// <c>housecarl_resolve</c> / <c>resolve_names</c>.</para></summary>
public static class EngineImplicit
{
    static readonly (IReadOnlyDictionary<FormKey, EngineSuppliedForm> Forms, IReadOnlyDictionary<string, string> Sources) Data = Load();

    static (IReadOnlyDictionary<FormKey, EngineSuppliedForm>, IReadOnlyDictionary<string, string>) Load()
    {
        using var doc = JsonDocument.Parse(EmbeddedJson.Read("engine-supplied-forms.json", "Engine-supplied form list"));
        var root = doc.RootElement;
        var sources = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var s in root.GetProperty("sources").EnumerateObject()) sources[s.Name] = s.Value.GetString()!;
        var forms = new Dictionary<FormKey, EngineSuppliedForm>();
        foreach (var e in root.GetProperty("forms").EnumerateArray())
        {
            var fk = FormKey.Factory(e.GetProperty("formid").GetString()!);
            var cited = e.GetProperty("sources").EnumerateArray().Select(x => x.GetString()!).ToList();
            foreach (var c in cited)
                if (!sources.ContainsKey(c))
                    throw new InvalidOperationException($"Engine-supplied form {fk} cites unknown source '{c}'.");
            forms.Add(fk, new EngineSuppliedForm(fk, e.GetProperty("type").GetString()!, e.GetProperty("editorid").GetString()!, cited));
        }
        return (forms, sources);
    }

    /// <summary>Every engine-supplied form, with the sources that establish it.</summary>
    public static IReadOnlyList<EngineSuppliedForm> All => Data.Forms.Values.ToList();

    /// <summary>The source keys the list cites, each with what it is.</summary>
    public static IReadOnlyDictionary<string, string> Sources => Data.Sources;

    /// <summary>True when <paramref name="fk"/> is an engine-supplied form.</summary>
    public static bool IsImplicit(FormKey fk) => Data.Forms.ContainsKey(fk);

    /// <summary>The engine-supplied form's identity, for a resolver that must report WHAT the form is rather than merely skip it.</summary>
    public static bool TryDescribe(FormKey fk, out string type, out string editorId)
    {
        if (Data.Forms.TryGetValue(fk, out var d)) { (type, editorId) = (d.Type, d.EditorId); return true; }
        type = editorId = ""; return false;
    }
}

/// <summary>One engine-supplied form: its FormKey, catalog type, editor id, and the source keys that establish it.</summary>
public sealed record EngineSuppliedForm(FormKey FormKey, string Type, string EditorId, IReadOnlyList<string> Sources);

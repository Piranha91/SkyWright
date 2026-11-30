using System.Collections;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;

namespace SkyWright.Core;

/// <summary>Where in a record a FormKey sits: the field paths, in the read grammar (<c>Model.AlternateTextures[0].NewTexture</c>),
/// found by walking the record's modeled fields the way the read engine expands them. Used to name the field a dangling
/// link is in; a path it returns re-enters <c>housecarl_records project.fields</c>.</summary>
public static class FormLinkPaths
{
    const int MaxDepth = 16;

    /// <summary>Every path in <paramref name="record"/> whose link points at <paramref name="target"/>, in walk order.
    /// Dictionaries are not entered (the read grammar has no key step), so a link only reachable through one is
    /// not returned; a caller that expected more occurrences than it got must say the path was not found.</summary>
    public static IReadOnlyList<string> Locate(IMajorRecordGetter record, FormKey target)
    {
        var found = new List<string>();
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        visited.Add(record);
        WalkFields(record, "", target, found, visited, 0);
        return found;
    }

    static void WalkFields(object node, string prefix, FormKey target, List<string> found, HashSet<object> visited, int depth)
    {
        foreach (var name in ReadEngine.ReflectedFieldNames(node.GetType()))
        {
            var prop = WriteEngine.ResolveProperty(node.GetType(), name);
            if (prop is null) continue;
            object? val;
            try { val = prop.GetValue(node); } catch { continue; }
            if (MayHold(val, target)) Walk(val, prefix.Length == 0 ? name : prefix + "." + name, target, found, visited, depth + 1);
        }
    }

    static void Walk(object? val, string path, FormKey target, List<string> found, HashSet<object> visited, int depth)
    {
        if (val is null || depth > MaxDepth || val is string) return;
        if (val is IFormLinkGetter link)
        {
            if (link.FormKeyNullable is { } fk && fk == target) found.Add(path);
            return;
        }
        var t = val.GetType();
        if (t.IsPrimitive || t.IsEnum || val is IDictionary || IsGenericDictionary(t) || IsPrimitiveSequence(t)) return;
        if (!t.IsValueType && !visited.Add(val)) return;
        if (val is IEnumerable en)
        {
            int i = 0;
            try
            {
                foreach (var item in en)
                {
                    if (MayHold(item, target)) Walk(item, $"{path}[{i}]", target, found, visited, depth + 1);
                    i++;
                }
            }
            catch { /* an element that will not enumerate holds no path we can name */ }
            return;
        }
        if (ReadEngine.IsModeledContent(t)) WalkFields(val, path, target, found, visited, depth);
    }

    /// <summary>Whether <paramref name="val"/> can hold the target, decided without walking it: a link is compared, a
    /// Mutagen link container is asked through its own link enumeration (so the walk only descends the branches that
    /// hold the target, never a whole worldspace), a list may hold it, and anything else holds no link.</summary>
    static bool MayHold(object? val, FormKey target)
    {
        switch (val)
        {
            case null or string: return false;
            case IFormLinkGetter l: return l.FormKeyNullable is { } fk && fk == target;
            case IFormLinkContainerGetter c:
                try { return c.EnumerateFormLinks().Any(l => l.FormKeyNullable is { } fk && fk == target); }
                catch { return true; }   // cannot tell cheaply: walk it
            case IEnumerable: return !IsPrimitiveSequence(val.GetType());
            default: return false;
        }
    }

    static bool IsPrimitiveSequence(Type t) =>
        t.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>)
                                   && i.GetGenericArguments()[0] is { } e && (e.IsPrimitive || e.IsEnum));

    static bool IsGenericDictionary(Type t) =>
        t.GetInterfaces().Any(i => i.IsGenericType &&
            (i.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>) || i.GetGenericTypeDefinition() == typeof(IDictionary<,>)));
}

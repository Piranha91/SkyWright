using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;

namespace SkyWright.Engine;

/// <summary>Compatibility of prepared facts, independent of unrelated Engine builds or build configuration.
/// The project embeds the reader/writer and their source dependencies. Add a dependency there when extending
/// preparation; its source then participates automatically on every later edit. Parser libraries are hashed as
/// shipped, including their non-framework dependency closure. No build path, timestamp or module id participates.</summary>
internal static class WorldReadSourceIdentity
{
    internal const string ResourcePrefix = "SkyWright.WorldRead.Source.";
    static readonly Lazy<string> fingerprint = new(Create);
    internal static string Fingerprint => fingerprint.Value;
    internal static Guid Version => new(Convert.FromHexString(Fingerprint).AsSpan(0, 16));

    static string Create() => ReadInput(CreateCore);

    // Identity is read before a prepared file is opened, so the file reader's exception filters cannot catch this.
    internal static T ReadInput<T>(Func<T> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            // the cause is said (which file, and why): the bare sentence left a failing preload unexplained (item 8)
            throw new WorldReadException($"The world reader could not read its parser files ({OneLine(ex.Message)}); retry, and if it fails again, rebuild the complete SkyWright package.", ex);
        }
        catch (InvalidOperationException ex) { throw new WorldReadException(ex.Message, ex); }
    }

    static string OneLine(string s) => string.Join(' ', s.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)).Trim().TrimEnd('.');

    static string CreateCore()
    {
        var assembly = typeof(WorldRead).Assembly;
        var sources = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException("The world reader's source identity is missing; rebuild the complete Engine package.");
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            sources.Add(name[ResourcePrefix.Length..], reader.ReadToEnd());
        }
        if (new[] { "WorldRead.cs", "WorldReadFile.cs", "WorldReadSourceIdentity.cs", "WorldGrid.cs",
                    "PlacementExtract.cs", "LoadDoors.cs", "LandHeight.cs", "BaseModel.cs", "EnableState.cs",
                    "BaseObjectSwaps.cs", "PluginTextEncoding.cs", "RecordNaming.cs" }.Any(name => !sources.ContainsKey(name)))
            throw new InvalidOperationException("The world reader's source identity is incomplete; rebuild the complete Engine package.");

        var libraries = new Dictionary<string, string>(StringComparer.Ordinal);
        var pending = new Queue<Assembly>(new[] { typeof(ISkyrimModGetter).Assembly, typeof(FormKey).Assembly });
        while (pending.TryDequeue(out var library))
        {
            string name = library.GetName().Name!;
            if (libraries.ContainsKey(name)) continue;
            if (string.IsNullOrEmpty(library.Location))
                throw new InvalidOperationException("A world reader dependency has no file identity; use a complete unpacked SkyWright package.");
            libraries.Add(name, WorldReadFile.LibrarySha(library.Location));
            foreach (var dependency in library.GetReferencedAssemblies())
            {
                string dep = dependency.Name!;
                if (dep is "netstandard" or "mscorlib" or "System" or "Microsoft.CSharp"
                    || dep.StartsWith("System.", StringComparison.Ordinal)) continue;
                pending.Enqueue(Assembly.Load(dependency));
            }
        }
        return Compute(sources, libraries);
    }

    internal static string Compute(IEnumerable<KeyValuePair<string, string>> sources, IEnumerable<KeyValuePair<string, string>> libraries)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(string value) { hash.AppendData(Encoding.UTF8.GetBytes(value)); hash.AppendData(new byte[] { 0 }); }
        Add("SkyWright.WorldRead.SourceIdentity/1");
        void Group(string kind, IEnumerable<KeyValuePair<string, string>> values, bool source)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in values.OrderBy(v => v.Key, StringComparer.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(item.Key) || item.Value is null || !seen.Add(item.Key))
                    throw new ArgumentException("The world reader identity repeats or omits an input; supply unique named inputs.");
                if (source && Regex.IsMatch(item.Value, @"^\s*#\s*(if|elif)\b", RegexOptions.Multiline))
                    throw new InvalidOperationException("The world reader uses conditional compilation; give those variants separate cache identities before using prepared data.");
                Add(kind); Add(item.Key); Add(source ? item.Value.Replace("\r\n", "\n", StringComparison.Ordinal) : item.Value);
            }
        }
        Group("source", sources, true); Group("parser", libraries, false);
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }
}

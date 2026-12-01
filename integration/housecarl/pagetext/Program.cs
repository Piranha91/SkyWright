using System.Globalization;
using System.Text;
using System.Text.Json;
using AdviceProbe;
using PageText;
using SkyWright.RunLog;

// PAGETEXT — full saved page text and numbered passages, without interpretation or network access.
// pagetext --mod ID --page [ID=]FILE [--with ID --page ID=FILE] --out DIR
//          [--catalog DIR] [--instance DIR --profile NAME --game DIR]
// A catalogue is read only when explicitly named. A profile is optional and supplies facts, never a reading.
using var run = RunLog.BeginProcess("pagetext", args);
try
{
    int? target = null;
    var neighbours = new List<int>();
    var pages = new Dictionary<int, string>();
    var barePages = new List<string>();
    string? catalog = null, instance = null, profile = null, game = null;
    string output = Path.GetFullPath("pagetext-out");
    for (int i = 0; i < args.Length; i++)
    {
        string flag = args[i];
        if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            throw new ArgumentException($"{flag} needs a value");
        string value = args[++i];
        switch (flag)
        {
            case "--mod": target = Id(value); break;
            case "--with": neighbours.Add(Id(value)); break;
            case "--page":
                int equals = value.IndexOf('=');
                if (equals > 0 && int.TryParse(value[..equals], out int pageId))
                {
                    if (pageId <= 0 || !pages.TryAdd(pageId, value[(equals + 1)..])) throw new ArgumentException("each --page must name one positive page id once");
                }
                else barePages.Add(value);
                break;
            case "--catalog": catalog = Path.GetFullPath(value); break;
            case "--out": output = Path.GetFullPath(value); break;
            case "--instance": instance = Path.GetFullPath(value); break;
            case "--profile": profile = value; break;
            case "--game": game = Path.GetFullPath(value); break;
            default: throw new ArgumentException($"unknown option {flag}");
        }
    }
    if (target is null) throw new ArgumentException("--mod must name the page to prepare");
    if (barePages.Count > 1 || (barePages.Count == 1 && !pages.TryAdd(target.Value, barePages[0])))
        throw new ArgumentException("a bare --page names only the target page; use ID=FILE for neighbours");
    int count = new[] { instance, profile, game }.Count(x => x is not null);
    if (count is > 0 and < 3) throw new ArgumentException("profile facts need --instance, --profile and --game together");
    var requested = new[] { target.Value }.Concat(neighbours).Distinct().ToArray();
    if (pages.Keys.Any(id => !requested.Contains(id))) throw new ArgumentException("a supplied page is neither --mod nor a named --with neighbour");
    foreach (string root in new[] { catalog, instance, game }.OfType<string>())
        if (output.Equals(root, StringComparison.OrdinalIgnoreCase)
            || output.StartsWith(root.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("--out must be outside the read-only catalogue, instance and game folders");
    if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
        throw new ArgumentException("--out is not empty; choose a new evidence folder");
    Directory.CreateDirectory(output);
    var json = new JsonSerializerOptions { WriteIndented = true };
    var pageDocs = new List<object>();
    int available = 0;
    run.Stage("pages", "preparing whole saved pages", requested.Length, "pages");
    foreach (int id in requested)
    {
        try
        {
            RawPageArchive raw = pages.TryGetValue(id, out string? path) ? RawPageArchive.Read(id, path)
                : catalog is not null ? RawPageArchive.FromCatalog(id, catalog)
                : throw new InvalidDataException($"no saved page was supplied for {id}");
            var mod = raw.Data.GetProperty("mod");
            string text = PageWords.Clean(mod.GetProperty("description").GetString()!);
            string textName = $"description-{id}.txt";
            File.WriteAllText(Path.Combine(output, textName), text, new UTF8Encoding(false));
            pageDocs.Add(new { pageId = id, status = "available", name = mod.GetProperty("name").GetString(),
                url = $"https://www.nexusmods.com/skyrimspecialedition/mods/{id}", readDate = raw.ReadDate, readAt = raw.ReadAt,
                source = new { kind = pages.ContainsKey(id) ? "saved-archive" : "named-catalogue", path = raw.SourcePath,
                    catalog = pages.ContainsKey(id) ? null : catalog, sha256 = raw.Sha256 },
                text, textFile = textName, textSha256 = PageWords.Hash(text), spanUnit = "unicode-code-points",
                passages = PageWords.Passages(text),
                requirements = mod.GetProperty("modRequirements").GetProperty("nexusRequirements").GetProperty("nodes").Clone() });
            available++;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            pageDocs.Add(new { pageId = id, status = "unavailable", reason = OneLine(ex.Message) });
        }
        run.Progress(pageDocs.Count);
    }
    run.Stage("write", "saving page evidence", 1, "documents");
    string? factsName = null;
    if (count == 3)
    {
        var facts = ProfileFacts.Read(instance!, profile!, game!);
        factsName = "profile-facts.json";
        File.WriteAllText(Path.Combine(output, factsName), JsonSerializer.Serialize(facts, json), new UTF8Encoding(false));
    }
    File.WriteAllText(Path.Combine(output, "pages.json"), JsonSerializer.Serialize(new {
        schemaVersion = 1, producer = "pagetext", targetPageId = target.Value, pages = pageDocs,
        profileFacts = factsName, readingStatus = "not-read", note = "Page text is prepared; no model reading has been supplied."
    }, json), new UTF8Encoding(false));
    run.Progress(1);
    if (available != requested.Length)
    {
        Console.Error.WriteLine("REFUSED: one or more saved pages are unavailable (see pages.json); supply the named full archives and retry.");
        return 2;
    }
    Console.WriteLine($"Prepared {available} whole page(s) in {output}; a model reading is still required.");
    return 0;
}
catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException)
{
    Console.Error.WriteLine($"REFUSED: page text could not be prepared ({OneLine(ex.Message)}); check the named saved pages and explicit profile folders, then retry.");
    return 2;
}

static int Id(string value)
{
    string number = value.TrimEnd('/').Split('/').Last();
    if (int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out int id) && id > 0) return id;
    throw new ArgumentException("a page id must be a positive Nexus mod id or its page URL");
}
static string OneLine(string text) => text.Replace('\r', ' ').Replace('\n', ' ');

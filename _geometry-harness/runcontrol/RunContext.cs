using SkyWright.Core;

namespace RunControl;

/// <summary>A selection entry resolved against its instance: the entry, the machine file, the run folder and where
/// the plugins are read. An in-place entry (the workbench's manual mode) reads a chosen profile where it is; a lab
/// entry reads a source profile and prepares a profile in the lab.</summary>
public sealed class RunContext
{
    public string EntryPath { get; }
    public string? MachinePath { get; }
    public PluginNames Names { get; } = new();
    public Entry Entry { get; }
    public PyDict Machine { get; }
    public string Out { get; }
    public PyDict? InPlace { get; }
    public string Instance { get; } = "";
    public string Game { get; } = "";
    public string? Template { get; }
    public string SourceInstance { get; } = "";
    public string SourceProfile { get; } = "";
    public string SourceGame { get; } = "";
    public string Id { get; }
    public string Profile { get; } = "";
    Mo2FolderPaths? _folders, _sourceFolders;
    /// <summary>One resolved layout per run; later stages keep the folders the first read used.</summary>
    public Mo2FolderPaths Folders => _folders ??= ResolveFolders(Instance);
    public Mo2FolderPaths SourceFolders => SourceInstance == Instance ? Folders : _sourceFolders ??= ResolveFolders(SourceInstance);

    internal static Mo2FolderPaths ResolveFolders(string instance)
    {
        try { return Mo2Instance.Folders(instance); }
        catch (InvalidOperationException ex) when (MemoryFailure.Find(ex) is null) { throw new Refusal(ex.Message); }
    }

    /// <summary>Test seam: what Resolve returns, in place of reading an instance.</summary>
    public Func<PyDict>? ResolveWith { get; init; }

    public RunContext(string entryPath, string? machinePath, string outDir)
        : this(Py.D(ReadNamed(entryPath, "--entry")), machinePath != null ? Py.D(ReadNamed(machinePath, "--machine")) : new PyDict(), outDir)
    {
        EntryPath = PyPath.Str(entryPath);
        MachinePath = machinePath == null ? null : PyPath.Str(machinePath);
    }

    /// <summary>Reads a file named on the command line; a missing one is refused in one sentence.</summary>
    static object? ReadNamed(string path, string flag) => File.Exists(path) ? PyJson.ReadPipelineFile(path)
        : throw new Refusal($"{flag} {path}: no such file; give the path of an existing JSON file.");

    /// <summary>A context over documents already read; `id` stands in when the entry is not a whole one (tests).</summary>
    public RunContext(PyDict entry, PyDict machine, string outDir, string? id = null)
    {
        EntryPath = "";
        var doc = Names.Normalise(entry);
        Entry = new Entry(doc);
        Machine = machine;
        Out = PyPath.Str(outDir);
        if (id != null) { Id = id; return; }
        InPlace = Py.Truthy(doc.Get("inPlace")) ? Py.D(doc["inPlace"]) : null;
        if (InPlace != null)
        {
            Instance = PyPath.Str(Py.S(InPlace["instance"]));
            Game = PyPath.Str(Py.S(InPlace["game"]));
            SourceInstance = Instance;
            SourceProfile = Profile = Py.S(InPlace["profile"]);
            SourceGame = Game;
            Id = PyText.Str(doc["id"]);
            return;
        }
        var lab = new PyDict(Py.DictOrEmpty(machine.Get("lab"))).Update(Py.DictOrEmpty(doc.Get("lab")));
        Instance = PyPath.Str(Py.S(lab["instance"]));
        Game = PyPath.Str(Py.S(lab["game"]));
        Template = lab.Get("templateProfile") as string;
        var src = Py.D(doc["source"]);
        SourceInstance = PyPath.Str(Py.S(src["instance"]));
        SourceProfile = Py.S(src["profile"]);
        SourceGame = Py.Truthy(src.Get("game")) ? PyPath.Str(Py.S(src["game"])) : Game;
        Id = PyText.Str(doc["id"]);
        Profile = Py.Truthy(doc.Get("profile")) ? Py.S(doc["profile"]) : $"EP-{Id}";
    }

    /// <summary>Headers, baseline and every arm's ordered plugins, providers and mods.</summary>
    public PyDict Resolve() => ResolveWith != null ? ResolveWith() : InPlace != null ? InPlaceResolve.Resolve(this) : LabResolve.Resolve(this);
}

namespace RunControl;

/// <summary>Where the NPC check keeps the rooms it has judged, so that a later scan judges only rooms whose inputs changed: one
/// folder in the Work Folder that the scan was started from, beside the scans' own folders. The probe reuses a room only when
/// every input it recorded is the same (AccessSavedResults), so scans of any mods may share the folder. A run started without a
/// Work Folder keeps its rooms in its own output folder.</summary>
internal static class AccessSavedFolder
{
    internal const string Name = "npc-access-saved", NoteFile = "npc-access-saved.json", Token = "{savedRooms}";

    /// <summary>Fills <see cref="Token"/> in the check's arguments.</summary>
    internal static (string status, string why)? Fill(Executor ex, PyDict plan, PyDict check, PyDict arm, List<string> args)
    {
        args.Add(Of(ex.Run, PyPath.Join(ex.Run, "outputs", Ev.Str(check["checkId"]))));
        return null;
    }

    /// <summary>Record in the run's folder which Work Folder's rooms its NPC check uses.</summary>
    internal static void Note(string work, string outDir) =>
        PyJson.WritePipelineFile(PyPath.Join(outDir, NoteFile), new PyDict { ["folder"] = PyPath.Join(PyPath.Resolve(work), Name) });

    /// <summary>The folder for the evaluation at <paramref name="run"/> (its parent is the run's folder).</summary>
    internal static string Of(string run, string checkOutput)
    {
        string note = Path.Combine(Directory.GetParent(PyPath.Resolve(run))!.FullName, NoteFile);
        return File.Exists(note) ? Ev.Str(PyValue.Dict(PyJson.ReadPipelineFile(note))["folder"]) : PyPath.Join(checkOutput, "saved");
    }
}

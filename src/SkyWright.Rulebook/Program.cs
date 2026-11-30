using SkyWright.Rulebook;

// SkyWright.Rulebook <output folder> <reference folder>: writes the rulebook (corpus.json and corpus.summary.md) into the
// output folder and the slim reference tree (*.jsonl) into the reference folder, from one reflection walk over Mutagen.
// scripts\build.ps1 runs it before the build; exit 0 when both are written.
if (args.Length != 2 || args.Any(string.IsNullOrWhiteSpace))
{
    Console.Error.WriteLine("SkyWright.Rulebook takes two folders, where to write corpus.json and where to write the reference files; run it through scripts\\build.ps1.");
    return 2;
}
return CorpusGenerator.GenerateAll(Path.GetFullPath(args[0]), Path.GetFullPath(args[1]));

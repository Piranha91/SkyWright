namespace RunControl;

/// <summary>One sentence: what went wrong and what to try.</summary>
public class Refusal(string sentence) : Exception(sentence);

/// <summary>The process exit codes, as the Python controller returns them.</summary>
public static class Exit
{
    public const int Ok = 0, Refused = SkyWright.Core.ScanRefusal.Exit, Judgement = 3;

    /// <summary>B-1: a refusal of the modder's own choices; the app shows its sentence alone (ScanRefusal.Choice).</summary>
    public const int Choice = SkyWright.Core.ScanRefusal.Choice;

    /// <summary>B-1: the exit a refusal ends the program with (its one owner): <see cref="Choice"/> for a
    /// <see cref="ChoiceRefusal"/>, <see cref="Refused"/> for every other.</summary>
    public static int Of(Refusal r) => r is ChoiceRefusal ? Choice : Refused;
}

/// <summary>B-1: a refusal of the modder's own choices (their ticks, their profile's files, their folders), which they act
/// on: the scan's answer, not a fault. Every other <see cref="Refusal"/> is shown as a failure with its log.</summary>
public class ChoiceRefusal(string sentence) : Refusal(sentence);

/// <summary>A refusal recorded with its sentence that does not stop the stages after it.</summary>
public class NonBlockingRefusal(string sentence) : Refusal(sentence);

/// <summary>The run waits for a judgement a person or a model makes; one sentence says which file it waits for.</summary>
public class Awaiting(string sentence) : Exception(sentence);

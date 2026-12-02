namespace SkyWright.Patch;

/// <summary>The last-line tool-body guard: every MCP tool body runs inside
/// <see cref="Tool(string,System.Func{string})"/> so an unconverted exception returns a named error; the
/// stay-wrapped contract is in <c>docs/architecture/tool-call-argument-shim.md</c>.</summary>
internal static class Guard
{
    /// <summary>Rethrow only a real request cancellation; a cancel with a live request token is named as a body failure.</summary>
    public static string Tool(string tool, Func<string> body, CancellationToken ct = default)
    {
        try { return body(); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (ProfileUnreadableException ex) { return Transient(ex); }
        catch (CorpusUnavailableException ex) { return "error: " + ex.Message; }
        catch (Exception ex) when (SkyWright.Core.MemoryFailure.Find(ex) is not null) { return OutOfMemory(tool, ex); }
        catch (Exception ex) { return Named(tool, ex); }
    }

    /// <summary>The async twin, for tool bodies that await.</summary>
    public static async Task<string> Tool(string tool, Func<Task<string>> body, CancellationToken ct = default)
    {
        try { return await body(); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (ProfileUnreadableException ex) { return Transient(ex); }
        catch (CorpusUnavailableException ex) { return "error: " + ex.Message; }
        catch (Exception ex) when (SkyWright.Core.MemoryFailure.Find(ex) is not null) { return OutOfMemory(tool, ex); }
        catch (Exception ex) { return Named(tool, ex); }
    }

    /// <summary>A profile file locked by MO2 mid-re-sort is a named transient, not an internal failure; a corpus that
    /// did not load refuses in its own sentence, since retrying cannot help.</summary>
    static string Transient(ProfileUnreadableException ex) => "error: " + ex.Message;

    /// <summary>Running out of memory is the machine's, not a bug: say so, with what the process could use, and what to try.</summary>
    static string OutOfMemory(string tool, Exception ex)
    {
        Console.Error.WriteLine($"[SkyWright] {tool} ran out of memory: {ex}");
        var gc = GC.GetGCMemoryInfo();
        return $"error: {tool} ran out of memory reading this ({gc.TotalCommittedBytes >> 20} MB held, {gc.TotalAvailableMemoryBytes >> 20} MB " +
               "usable by this process). Ask for fewer records per call (a shorter formids list, or limit=/offset= to page), or close other " +
               "programs and repeat the read.";
    }

    static string Named(string tool, Exception ex)
    {
        Console.Error.WriteLine($"[SkyWright] {tool} unhandled exception: {ex}");   // full stack → stderr (the MCP log), never stdout (the protocol channel)
        return $"error: {tool} failed unexpectedly — {ex.GetType().Name}: {Flatten(ex.Message)} This is an " +
               "internal SkyWright failure (the arguments bound fine), not bad input. Retry once — a transient " +
               "mid-refresh hiccup self-heals on the next call; if it persists, capture this exact message in a bug report.";
    }

    /// <summary>Collapse an exception message to one bounded line for the wire.</summary>
    internal static string Flatten(string message)
    {
        var s = message.Replace("\r", "").Replace("\n", " | ").Trim();
        if (s.Length > 0 && !s.EndsWith('.')) s += ".";
        return s.Length > 300 ? s[..300] + "…" : s;
    }
}

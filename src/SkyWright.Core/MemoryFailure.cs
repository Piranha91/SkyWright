using System.Runtime.ExceptionServices;

namespace SkyWright.Core;

/// <summary>Running out of memory belongs to the machine, never to the field, record or plugin being read: a catch that
/// turns failures into notes passes this one on, unwrapped from a reflection call or a task, so the caller can say what it
/// is. Contract in docs/architecture/read-engine.md.</summary>
public static class MemoryFailure
{
    /// <summary>The out-of-memory in <paramref name="ex"/>, its inner exceptions or an aggregate's, or null.</summary>
    public static Exception? Find(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
        {
            if (ex is OutOfMemoryException or InsufficientMemoryException) return ex;
            if (ex is AggregateException agg)
                foreach (var inner in agg.InnerExceptions)
                    if (Find(inner) is { } found) return found;
        }
        return null;
    }

    /// <summary>Rethrows the out-of-memory in <paramref name="ex"/>, with its own stack; returns otherwise.</summary>
    public static void ThrowIfOutOfMemory(Exception ex)
    {
        if (Find(ex) is { } oom) ExceptionDispatchInfo.Capture(oom).Throw();
    }
}

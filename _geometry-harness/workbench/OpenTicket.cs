using System.Numerics;

namespace Workbench;

/// <summary>One user open, allocated before any lookup. Identity owns both publication and cleanup.</summary>
internal sealed class OpenTicket(long number)
{
    internal long Number { get; } = number;
    internal bool IsCurrent => ReferenceEquals(SceneDirector.CurrentTicket, this);
    internal string? Land;
    internal (Vector3 At, string What)? Point;
    internal (string Ref, IReadOnlyList<Vector3> Points, IReadOnlyList<Vector3>? Closed)? Route;
    internal Shell.NavAsk? Nav;
    /// <summary>The Conflicts row this open lands (its identity), or null: its landing says the row's re-check outcome the
    /// banner has not shown (<see cref="Shell.Landed"/>).</summary>
    internal string? Row;
    internal void Drop() { Land = null; Point = null; Route = null; Nav = null; Row = null; }
}

/// <summary>The request's own ticket, even when its dispatcher flush admits another open.</summary>
internal sealed record SceneReceipt(OpenTicket Ticket, string Sentence)
{
    public static implicit operator string(SceneReceipt receipt) => receipt.Sentence;
    public override string ToString() => Sentence;
}

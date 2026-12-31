using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The tile of a check the registry holds back: greyed with one plain reason, unless the registry lets it be
/// selected on its own.</summary>
[Trait("tier", "unit")]
public sealed class HeldCheckTests
{
    // words a modder should never meet on the tile
    static readonly string[] Banned = { "own view", "form", "optIn", "opt-in", "bound", "emit", "predicate", "STRANDED", "Unmeasured", "Holds", "winning" };

    static void Plain(string text)
    {
        foreach (var b in Banned)
            Assert.False(System.Text.RegularExpressions.Regex.IsMatch(text, $@"\b{System.Text.RegularExpressions.Regex.Escape(b)}\b"), $"'{b}' in: {text}");
    }

    [Fact]
    public void A_check_the_registry_holds_is_greyed_with_one_plain_sentence_read_from_the_field()
    {
        var held = Launcher.Registry().Where(c => c.Held && !c.RequiresExplicitSelection).ToList();
        var l = new Launcher();
        // each held check gives its own reason when the registry names one (heldWhy), else the general one
        foreach (var c in held) { Assert.Equal(c.HeldReason ?? Launcher.HeldWhy, l.WhyNotHere(c)); Plain(l.WhyNotHere(c)!); Assert.Single(System.Text.RegularExpressions.Regex.Matches(l.WhyNotHere(c) + ".", @"[.!?](\s|$)")); }
        Assert.Contains(held, c => c.Id == "loadability.dangling-references" && c.HeldReason == "it is held back until it has found a real clash between two mods");
        // the same check not held is not greyed: the field decides, not the id
        Assert.Null(l.WhyNotHere(held[0] with { Held = false }));
        Plain(Launcher.HeldWhy);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(Launcher.HeldWhy + ".", @"[.!?](\s|$)"));
    }

    [Fact]
    public void Individual_selection_permission_comes_from_the_registry_not_the_check_id()
    {
        var c = Assert.Single(Launcher.Registry(), c => c.Id == OcclusionRows.CheckId);
        var l = new Launcher();
        Assert.True(c.Held);
        Assert.True(c.RequiresExplicitSelection);
        Assert.Null(l.WhyNotHere(c));
        Assert.Null(l.WhyNotHere(c with { Id = "fixture.other-held-check" }));
        Assert.Equal(c.HeldReason, l.WhyNotHere(c with { AllowExplicitSelection = false }));
        Assert.False((c with { Held = false }).RequiresExplicitSelection);
    }
}

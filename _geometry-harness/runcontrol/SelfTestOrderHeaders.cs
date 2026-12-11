using System.Text;

namespace RunControl;

// Codex Q31: the order step (OrderEnrichment.Step, the bundle's own step) on a made-up bundle whose emit records a
// header as not read. Worked by hand: an unread header, or an older record that does not say, gives no master list
// and no flags, so the step must not call the order free. bundleenrich.py's test_order_headers.py runs the same cases.
public static partial class SelfTestFinalize
{
    const string OrderPlan = """
        { "targets": [ { "name": "A.esp" }, { "name": "B.esp" } ],
          "arms": [ { "armId": "c1", "requested": { "plugins": [
            { "name": "M.esp", "sha256": "mm" }, { "name": "A.esp", "sha256": "aa" }, { "name": "B.esp", "sha256": "bb" }, { "name": "N.esp", "sha256": "nn" } ] } } ] }
        """;

    // One Configuration.Plugins row; read: true, false, or null for an older record with no mark.
    static string Row(string name, string sha, string masters, bool? read, bool flag = false) =>
        $$"""{ "Name": "{{name}}", "Sha256": "{{sha}}", "Masters": [{{masters}}], "MasterFlag": {{(flag ? "true" : "false")}}, "LightFlag": false{{(read == null ? "" : $", \"MastersRead\": {(read.Value ? "true" : "false")}")}} }""";

    static PyDict OrderStep(params string[] rows)
    {
        using var t = new Temp();
        t.Write("manifest.json", Encoding.UTF8.GetBytes("""{ "plan": "plan.json", "evidence": [ { "kind": "emit", "path": "evidence/e.json", "armId": "c1" } ] }"""));
        t.Write("plan.json", Encoding.UTF8.GetBytes(OrderPlan));
        t.Write("evidence/e.json", Encoding.UTF8.GetBytes("""{ "Configuration": { "Plugins": [ """ + string.Join(", ", rows) + " ] } }"));
        return OrderEnrichment.Step(t.Root);
    }

    // RO1-2: the sentence, word for word. A header the scan recorded as not read could not be read, and scanning again
    // alone does not help; an older record that does not say is settled by scanning again.
    static string? Unread(PyDict st, string sentence) =>
        Same("status", Ev.Str(st.Get("status")), "unknown") ?? Same("sentence", Ev.Str(st.Get("sentence")), sentence);

    static string CouldNotRead(string plugin) =>
        $"The header of {plugin} could not be read, so SkyWright cannot tell whether the order of A.esp and B.esp is a choice; "
        + $"check that {plugin} is a plugin and readable, then scan again.";

    public static void OrderHeaderCases()
    {
        Case("order step (Q31): A.esp's header recorded as not read: not called free", () => Unread(OrderStep(
            Row("M.esp", "mm", "", true), Row("A.esp", "aa", "", false), Row("B.esp", "bb", "", true)), CouldNotRead("A.esp")));
        Case("order step (Q31): a master in the chain, M.esp, recorded as not read: not called free", () => Unread(OrderStep(
            Row("M.esp", "mm", "", false), Row("A.esp", "aa", "\"M.esp\"", true), Row("B.esp", "bb", "", true)), CouldNotRead("M.esp")));
        Case("order step (Q31): an older record, A.esp with no masters, no flags and no read mark: not called free", () => Unread(OrderStep(
            Row("M.esp", "mm", "", null, flag: true), Row("A.esp", "aa", "", null), Row("B.esp", "bb", "\"M.esp\"", null)),
            "This scan did not record whether the header of A.esp was read, so SkyWright cannot tell whether the order of A.esp and "
            + "B.esp is a choice; scan again to settle it."));
        Case("order step (Q31) control: every header read, or an older record showing a read header, is still free", () =>
        {
            foreach (var st in new[]
            {
                OrderStep(Row("M.esp", "mm", "", true), Row("A.esp", "aa", "\"M.esp\"", true), Row("B.esp", "bb", "", true)),
                OrderStep(Row("M.esp", "mm", "", null, flag: true), Row("A.esp", "aa", "\"M.esp\"", null), Row("B.esp", "bb", "\"M.esp\"", null)),
            })
            {
                string? why = Same("status", Ev.Str(st.Get("status")), "refused");
                if (why != null || !Ev.Str(st.Get("sentence")).StartsWith("The order of A.esp and B.esp is free", StringComparison.Ordinal))
                    return why ?? $"sentence: {Show(Ev.Str(st.Get("sentence")))}";
            }
            return null;
        });
        // Codex Q39: A lists M, M's older record shows nothing (no list, no flag, no mark) and no file is at hand: M may
        // itself require B, so M is judged by the same rule as a pair record and the order is not called free
        Case("order step (Q39): an older record in the chain, M.esp with no masters, no flags and no read mark: not called free", () => Unread(OrderStep(
            Row("M.esp", "mm", "", null), Row("A.esp", "aa", "\"M.esp\"", true), Row("B.esp", "bb", "", true)),
            "This scan did not record whether the header of M.esp was read, so SkyWright cannot tell whether the order of A.esp and "
            + "B.esp is a choice; scan again to settle it."));
        // Codex Q39: one of the pair requires the other through a master; the rule reads only the pair's direct lists,
        // so the order is not called free: the answer is unknown, naming the master the order may be forced through
        const string ThroughM = "Whether the order is a choice is not said: A.esp lists M.esp as a master, which needs B.esp, "
            + "so the order may be forced through M.esp.";
        Case("order step (Q39): A.esp lists M.esp, M.esp lists B.esp, every header read: not called free", () => Unread(OrderStep(
            Row("M.esp", "mm", "\"B.esp\"", true), Row("A.esp", "aa", "\"M.esp\"", true), Row("B.esp", "bb", "", true)), ThroughM));
        Case("order step (Q39): A.esp lists M.esp, M.esp lists N.esp, N.esp lists B.esp, every header read: not called free", () => Unread(OrderStep(
            Row("M.esp", "mm", "\"N.esp\"", true), Row("A.esp", "aa", "\"M.esp\"", true), Row("B.esp", "bb", "", true),
            Row("N.esp", "nn", "\"B.esp\"", true)), ThroughM));
        Case("order step (Q39) control: A.esp lists M.esp, M.esp lists N.esp, which reaches no B.esp, every header read: still free", () =>
        {
            var st = OrderStep(Row("M.esp", "mm", "\"N.esp\"", true), Row("A.esp", "aa", "\"M.esp\"", true), Row("B.esp", "bb", "", true),
                Row("N.esp", "nn", "", true));
            string? why = Same("status", Ev.Str(st.Get("status")), "refused");
            return why != null || !Ev.Str(st.Get("sentence")).StartsWith("The order of A.esp and B.esp is free", StringComparison.Ordinal)
                ? why ?? $"sentence: {Show(Ev.Str(st.Get("sentence")))}" : null;
        });
    }
}

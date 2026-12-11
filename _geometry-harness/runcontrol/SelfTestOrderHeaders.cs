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
            { "name": "M.esp", "sha256": "mm" }, { "name": "A.esp", "sha256": "aa" }, { "name": "B.esp", "sha256": "bb" } ] } } ] }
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

    static string? Unread(PyDict st, string plugin) =>
        Same("status", Ev.Str(st.Get("status")), "unknown")
        ?? Same("sentence", Ev.Str(st.Get("sentence")),
            $"The header of {plugin} was not read, so SkyWright cannot tell whether the order of A.esp and B.esp is a choice; scan again.");

    public static void OrderHeaderCases()
    {
        Case("order step (Q31): A.esp's header recorded as not read: not called free", () => Unread(OrderStep(
            Row("M.esp", "mm", "", true), Row("A.esp", "aa", "", false), Row("B.esp", "bb", "", true)), "A.esp"));
        Case("order step (Q31): a master in the chain, M.esp, recorded as not read: not called free", () => Unread(OrderStep(
            Row("M.esp", "mm", "", false), Row("A.esp", "aa", "\"M.esp\"", true), Row("B.esp", "bb", "", true)), "M.esp"));
        Case("order step (Q31): an older record, A.esp with no masters, no flags and no read mark: not called free", () => Unread(OrderStep(
            Row("M.esp", "mm", "", null, flag: true), Row("A.esp", "aa", "", null), Row("B.esp", "bb", "\"M.esp\"", null)), "A.esp"));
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
    }
}

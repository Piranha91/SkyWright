using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using HarnessShared;
using SkyWright.Engine;
using SkyWright.RunLog;

namespace SkyWright.Guards;

/// <summary>
/// No program SkyWright starts opens a command prompt window of its own: the guard <c>SkyWright.Guards no-console-windows</c>.
///
/// Why one setting is enough (measured 2026-11-30, and shown again by every run of the live half): a console program
/// started by a parent that has no console (the WPF app) gets a new, visible console window; one started with
/// CREATE_NO_WINDOW gets a console with no window (GetConsoleWindow returns 0), and its own console children inherit that
/// console, so they open no window either. So every start whose output SkyWright reads carries the no-window setting:
/// <c>CREATE_NO_WINDOW</c> in <see cref="ChildRunner"/>, <c>CreateNoWindow = true</c> on a C# ProcessStartInfo, and
/// <c>creationflags=runlog.no_window()</c> (scripts/runlog.py) on a Python subprocess start. Microsoft's pages:
/// learn.microsoft.com/windows/win32/procthread/process-creation-flags (CREATE_NO_WINDOW, 0x08000000) and
/// learn.microsoft.com/dotnet/api/system.diagnostics.processstartinfo.createnowindow (ignored when UseShellExecute is true);
/// Python's: docs.python.org/3/library/subprocess.html (subprocess.CREATE_NO_WINDOW, Windows only, 3.7 and later).
///
/// Two halves:
///   (1) source: every C# start site outside integration/ and the folders that are not SkyWright's source
///       (<see cref="FenceGuard.NotSource"/>: the pin, build output, the owner's notes and the rest) (a <c>new ProcessStartInfo</c>, or Process.Start
///       given a program by name) sets <c>CreateNoWindow = true</c> in its statement or the four lines after it, and every
///       subprocess start in SkyWright's own Python tools (scripts/ and _geometry-harness/, test files apart: they run
///       under a windowless harness parent and inherit its console) passes <c>runlog.no_window()</c>. A start meant to
///       show the user something, or to print into the caller's own console, is on <see cref="ShownList"/> with its reason;
///       an entry there that matches nothing fails, so a removed site leaves the list.
///   (2) live: from a parent that has left its console (FreeConsole, so it stands where the WPF app stands), a reporter
///       child is started through ChildRunner (plain and under a deadline), through the app's start helper
///       (RunLogFolder.Start, compiled in from the workbench) and through the Python helper; each reporter, and a
///       grandchild it starts with no window setting of its own, says whether it has a visible console window. None may.
///       <c>--baseline</c> also runs the same starts without the setting, which must show windows (the check can see
///       one); it flashes two console windows on the screen, so it is not part of the plain guard.
/// </summary>
internal static class NoConsoleWindowGuard
{
    internal sealed record Shown(string File, string Snippet, string Why);

    /// <summary>The named list: starts that keep a window, or the caller's console, on purpose.</summary>
    internal static readonly Shown[] ShownList =
    [
        new("_geometry-harness/workbench/SessionLog.cs", "UseShellExecute = true",
            "opens the session log in the user's own text viewer"),
        new("src/SkyWright.Guards/RegistryGuards.cs", "new ProcessStartInfo(exe) { WorkingDirectory = repo, UseShellExecute = false }",
            "houseCARL's rulebook generator prints into the guard's own console (its output is not read, so it must reach the terminal)"),
        new("_geometry-harness/runcontrol/ReaderClient.cs", "RedirectStandardInput = true, RedirectStandardOutput = true",
            "the record reader's standard error is the caller's own, as Python's Popen leaves it; a child with no window of its own "
            + "loses an unredirected stream that points at the caller's console (measured), so it shares the caller's console, "
            + "which has no window when SkyWright started the caller"),
        new("_geometry-harness/leftbehindprobe/Program.cs", "new ProcessStartInfo(\"git\", $\"-C",
            "git's standard error is left to the caller's console (only its output is read); it shares that console, windowless "
            + "when SkyWright started the probe"),
        new("_geometry-harness/bundleenrich.py", "stdin=subprocess.PIPE",
            "the names reader's standard error is left to the caller's console (only its output is read); it shares that console"),
        new("src/SkyWright.Guards/NoConsoleWindowGuard.cs", "CreateNoWindow = false, // the grandchild",
            "the live check's grandchild is started as an unflagged start would be, to show it inherits the windowless console"),
        new("src/SkyWright.Guards/NoConsoleWindowGuard.cs", "CreateNoWindow = false, // the baseline",
            "the --baseline control starts a child without the setting, to show the check sees a window"),
    ];

    // Folders that are not SkyWright's source are FenceGuard.NotSource's to name (one owner; the owner's notes
    // repository _claude among them). This guard's own scope (summary, half 1) leaves out only the integration module:
    // that is SkyWright source, but not this check's.
    static readonly string[] OutOfScope = ["integration"];

    public static int RunGuard(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--report") return Report(args[1], args.Length > 2 && args[2] == "grand");
        if (args.Length >= 2 && args[0] == "--scenario") return Scenario(args[1], args.Length > 2 ? args[2] : null);
        bool baseline = args.Contains("--baseline");
        var root = CheckoutLayout.FindRoot();
        if (root is null)
        {
            Console.Error.WriteLine($"no SkyWright checkout ({CheckoutLayout.Marker}) above {AppContext.BaseDirectory}; run the guard from a checkout's build.");
            return 1;
        }
        int fail = 0;
        void Check(bool c, string label) { Console.WriteLine((c ? "  PASS  " : "  FAIL  ") + label); if (!c) fail++; }

        Console.WriteLine("-- source: every start whose output SkyWright reads has no window of its own");
        var (findings, stale) = Scan(root);
        foreach (var s in ShownList) Console.WriteLine($"  listed  {s.File}: {s.Why}");
        foreach (var f in findings) Console.WriteLine("  FAIL  " + f);
        foreach (var s in stale) Console.WriteLine($"  FAIL  the named list's entry for {s.File} (\"{s.Snippet}\") matches no start there; remove it from NoConsoleWindowGuard.ShownList.");
        fail += findings.Count + stale.Count;
        if (findings.Count == 0 && stale.Count == 0) Console.WriteLine("  PASS  every C# start sets CreateNoWindow = true and every Python start passes runlog.no_window(), but the named list");

        Console.WriteLine("-- live: from a parent with no console, no child or grandchild has a visible console window");
        if (!OperatingSystem.IsWindows()) Console.WriteLine("  SKIP  console windows are a Windows matter");
        else
        {
            foreach (var kind in new[] { "childrunner-plain", "childrunner-bounded", "app-helper", "python-helper" })
            {
                var (lines, why) = RunScenario(kind, root);
                if (why is not null) { Check(false, why); continue; }
                var shown = lines.Where(l => l.Contains(" visible=true", StringComparison.Ordinal)).ToList();
                Check(lines.Count == 2 && shown.Count == 0,
                      $"{kind}: {lines.Count} report(s), {shown.Count} with a visible console window (want 2 reports, child and grandchild, none visible)"
                      + (lines.Count != 2 || shown.Count > 0 ? ": " + string.Join(" | ", lines) : ""));
            }
            if (baseline)
                foreach (var kind in new[] { "baseline-psi", "python-plain" })
                {
                    var (lines, why) = RunScenario(kind, root);
                    if (why is not null) { Check(false, why); continue; }
                    var shown = lines.Count(l => l.Contains(" visible=true", StringComparison.Ordinal));
                    Check(lines.Count == 2 && shown == 2,
                          $"baseline {kind}: {shown} of {lines.Count} report(s) with a visible console window (want 2 of 2: without the setting a window opens) : {string.Join(" | ", lines)}");
                }
        }
        Console.WriteLine(fail == 0 ? "================ NO-CONSOLE-WINDOWS GUARD PASS ================" : $"================ {fail} CHECK(S) FAILED ================");
        return fail == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ source --

    // a ProcessStartInfo made with or without parentheses or target-typed, and Process.Start given a program by name or
    // a program and its arguments (no ProcessStartInfo to carry the setting)
    static readonly Regex CsStart = new(@"new\s+(System\.Diagnostics\.)?ProcessStartInfo\s*[({]|ProcessStartInfo\s+\w+\s*=\s*new\s*[({]|Process\.Start\s*\(\s*(""|@""|\$""|Path\.|[^,()""]+,)");
    // subprocess imported under another name hides its starts from PyStart
    static readonly Regex PyAlias = new(@"^[ \t]*(from[ \t]+subprocess[ \t]+import\b|import[ \t]+[^\n#]*\bsubprocess[ \t]+as\b)", RegexOptions.Multiline);
    static readonly Regex CsNoWindow = new(@"CreateNoWindow\s*=\s*true");
    static readonly Regex PyStart = new(@"\bsubprocess\.(run|Popen|call|check_call|check_output)\s*\(|\bos\.(system|popen|spawn\w*|startfile)\s*\(|\basyncio\.create_subprocess_\w+\s*\(");

    internal static (List<string> Findings, List<Shown> Stale) Scan(string root)
    {
        var findings = new List<string>();
        var used = new HashSet<Shown>();
        foreach (var file in Walk(root, ".cs"))
        {
            var rel = Rel(root, file);
            var lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                var code = lines[i].TrimStart();
                if (code.StartsWith("//", StringComparison.Ordinal) || code.StartsWith("*", StringComparison.Ordinal)) continue;
                var start = CsStart.Match(lines[i]);
                if (!start.Success) continue;
                var listed = ShownList.FirstOrDefault(s => s.File == rel && lines[i].Contains(s.Snippet, StringComparison.Ordinal)
                    || s.File == rel && Statement(lines, i).Contains(s.Snippet, StringComparison.Ordinal));
                if (listed is not null) { used.Add(listed); continue; }
                if (CsNoWindow.IsMatch(Statement(lines, i))) continue;
                findings.Add(start.Value.StartsWith("Process.", StringComparison.Ordinal) && !start.Value.Contains("ProcessStartInfo")
                    ? $"{rel}:{i + 1} starts a program with Process.Start and no ProcessStartInfo, so it opens its own console window when SkyWright has none; start it through a ProcessStartInfo with CreateNoWindow = true (a start meant to show the user something goes on NoConsoleWindowGuard's named list with its reason)."
                    : $"{rel}:{i + 1} starts a program without CreateNoWindow = true, so it opens its own console window when SkyWright has none; add CreateNoWindow = true to that ProcessStartInfo (a start meant to show the user something goes on NoConsoleWindowGuard's named list with its reason).");
            }
        }
        foreach (var file in Walk(root, ".py"))
        {
            var rel = Rel(root, file);
            var name = Path.GetFileName(file);
            if (name.StartsWith("test_", StringComparison.Ordinal) || name == "conftest.py" || rel.Split('/').Contains("tests")) continue;
            var text = File.ReadAllText(file);
            var code = PythonCode(text);
            foreach (Match a in PyAlias.Matches(code))
                findings.Add($"{rel}:{1 + text.Take(a.Index).Count(c => c == '\n')} imports subprocess under another name, so this guard cannot see its starts; "
                             + "use import subprocess and call subprocess.run/Popen with creationflags=runlog.no_window() (scripts/runlog.py).");
            foreach (Match m in PyStart.Matches(code))
            {
                int line = 1 + text.Take(m.Index).Count(c => c == '\n');
                var call = CallText(code, m.Index + m.Length - 1);
                var listed = ShownList.FirstOrDefault(s => s.File == rel && call.Contains(s.Snippet, StringComparison.Ordinal));
                if (listed is not null) { used.Add(listed); continue; }
                if (m.Value.StartsWith("subprocess.", StringComparison.Ordinal) && call.Contains("no_window(", StringComparison.Ordinal)) continue;
                findings.Add(m.Value.StartsWith("subprocess.", StringComparison.Ordinal)
                    ? $"{rel}:{line} starts a program without the no-window helper, so it opens its own console window when its parent has none; pass creationflags=runlog.no_window() (scripts/runlog.py) to that {m.Value.TrimEnd('(', ' ')} call."
                    : $"{rel}:{line} starts a program with {m.Value.TrimEnd('(', ' ')}, which cannot keep it windowless; use subprocess with creationflags=runlog.no_window() (scripts/runlog.py) instead.");
            }
        }
        return (findings, ShownList.Where(s => !used.Contains(s)).ToList());
    }

    static IEnumerable<string> Walk(string root, string ext)
    {
        var stack = new Stack<string>(new[] { root });
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            foreach (var d in Directory.GetDirectories(dir))
                if (!FenceGuard.IsNotSource(d) && !OutOfScope.Contains(Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)) stack.Push(d);
            foreach (var f in Directory.GetFiles(dir, "*" + ext)) yield return f;
        }
    }

    static string Rel(string root, string file) => Path.GetRelativePath(root, file).Replace('\\', '/');

    // The start's statement: from its line to the first ';' outside braces and parentheses, and the four lines after
    // (where a caller sets psi.CreateNoWindow on the start it was handed).
    static string Statement(string[] lines, int at)
    {
        var sb = new StringBuilder();
        int depth = 0, end = -1;
        for (int i = at; i < lines.Length && end < 0; i++)
        {
            foreach (var c in lines[i])
            {
                if (c is '{' or '(') depth++;
                else if (c is '}' or ')') depth--;
                else if (c == ';' && depth <= 0) { end = i; break; }
            }
            sb.AppendLine(lines[i]);
            if (i - at > 40) break;
        }
        for (int i = Math.Max(end, at) + 1; i < lines.Length && i <= Math.Max(end, at) + 4; i++) sb.AppendLine(lines[i]);
        return sb.ToString();
    }

    // Python source with comments blanked and string contents kept but neutralised for brackets, offsets unchanged.
    internal static string PythonCode(string text)
    {
        var o = text.ToCharArray();
        int i = 0;
        while (i < o.Length)
        {
            char c = text[i];
            if (c == '#') { while (i < o.Length && text[i] != '\n') o[i++] = ' '; continue; }
            if (c is '"' or '\'')
            {
                bool triple = i + 2 < text.Length && text[i + 1] == c && text[i + 2] == c;
                string close = triple ? new string(c, 3) : c.ToString();
                int j = i + close.Length;
                while (j < text.Length && string.CompareOrdinal(text, j, close, 0, close.Length) != 0)
                {
                    if (!triple && text[j] == '\n') break;
                    int step = text[j] == '\\' ? 2 : 1;   // an escaped character, a quote included, stays in the string
                    for (int k = j; k < j + step && k < text.Length; k++)
                        if (text[k] is '(' or ')' or '[' or ']' or '{' or '}' or '#') o[k] = ' ';
                    j += step;
                }
                i = Math.Min(text.Length, j + close.Length);
                continue;
            }
            i++;
        }
        return new string(o);
    }

    // The call's text from its opening parenthesis to the matching close.
    static string CallText(string code, int open)
    {
        int depth = 0;
        for (int i = open; i < code.Length; i++)
        {
            if (code[i] == '(') depth++;
            else if (code[i] == ')' && --depth == 0) return code[open..(i + 1)];
        }
        return code[open..];
    }

    // -------------------------------------------------------------------- live --

    static List<string> Self()
    {
        var exe = Environment.ProcessPath!;
        var list = new List<string> { exe };
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            list.Add(System.Reflection.Assembly.GetEntryAssembly()!.Location);
        return list;
    }

    static ProcessStartInfo Redirected(IEnumerable<string> argv)
    {
        var a = argv.ToList();
        var psi = new ProcessStartInfo(a[0]) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var x in a.Skip(1)) psi.ArgumentList.Add(x);
        return psi;
    }

    static (string Out, string Err, int Exit) RunToEnd(ProcessStartInfo psi)
    {
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        var o = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (o, err.Result, p.ExitCode);
    }

    // Starts the scenario's parent (which leaves its console first) and returns the reporters' lines.
    static (List<string> Lines, string? Why) RunScenario(string kind, string root)
    {
        try
        {
            var (o, e, x) = RunToEnd(Redirected(Self().Concat(new[] { "no-console-windows", "--scenario", kind, root })));
            var lines = o.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("report ", StringComparison.Ordinal)).ToList();
            if (x != 0) return (lines, $"{kind}: the scenario exited {x}: {(e + o).Trim()}");
            return (lines, null);
        }
        catch (System.ComponentModel.Win32Exception ex) { return (new(), $"{kind}: the scenario could not start ({ex.Message}); rebuild the guard."); }
    }

    // A parent standing where the WPF app stands: no console. Starts one reporter the scenario's way.
    static int Scenario(string kind, string? root)
    {
        FreeConsole();
        var report = Self().Concat(new[] { "no-console-windows", "--report", kind, "grand" }).ToList();
        var dir = Path.Combine(Path.GetTempPath(), "sw-ncw-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var saved = RunPaths.Override;
        try
        {
            RunPaths.Override = Path.Combine(dir, "store");
            switch (kind)
            {
                case "childrunner-plain":
                case "childrunner-bounded":
                {
                    var runner = kind.EndsWith("plain") ? new ChildRunner("ncw-" + kind, Path.Combine(dir, "logs"))
                                                        : new ChildRunner("ncw-" + kind, Path.Combine(dir, "logs"), ChildRunner.Now() + 60);
                    var r = runner.Run(new ChildJob("ncw-report", report) { CaptureOutput = true });
                    Console.Write(r.StandardOutput);
                    return r.ExitCode == 0 ? 0 : 3;
                }
                case "app-helper":
                {
                    var psi = Workbench.RunLogFolder.Start(report[0], Path.Combine(dir, "runlog"));
                    psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
                    foreach (var a in report.Skip(1)) psi.ArgumentList.Add(a);
                    var (o, _, x) = RunToEnd(psi);
                    Console.Write(o);
                    return x;
                }
                case "baseline-psi":
                {
                    var psi = new ProcessStartInfo(report[0]) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                        CreateNoWindow = false, // the baseline: a start without the setting, which must show a window
                    };
                    foreach (var a in report.Skip(1)) psi.ArgumentList.Add(a);
                    var (o, _, x) = RunToEnd(psi);
                    Console.Write(o);
                    return x;
                }
                case "python-helper":
                case "python-plain":
                {
                    // the Python child leaves its own console too, then starts the reporter the helper's way (or plainly)
                    var code = "import ctypes, subprocess, sys\n"
                             + "ctypes.windll.kernel32.FreeConsole()\n"
                             + "sys.path.insert(0, sys.argv[1])\n"
                             + "import runlog\n"
                             + "flags = runlog.no_window() if sys.argv[2] == 'helper' else 0\n"
                             + "r = subprocess.run(sys.argv[3:], capture_output=True, text=True, creationflags=flags)\n"
                             + "sys.stdout.write(r.stdout)\n"
                             + "sys.exit(r.returncode)\n";
                    var argv = new List<string> { "python", "-c", code, Path.Combine(root!, "scripts"), kind == "python-helper" ? "helper" : "plain" };
                    argv.AddRange(report);
                    ProcessStartInfo psi;
                    try { psi = Redirected(argv); }
                    catch (Exception ex) { Console.Error.WriteLine($"python could not be prepared: {ex.Message}"); return 4; }
                    (string o, string e, int x) got;
                    try { got = RunToEnd(psi); }
                    catch (System.ComponentModel.Win32Exception) { Console.Error.WriteLine("python is not on PATH; put Python 3.12 first on PATH and run the guard again."); return 4; }
                    Console.Write(got.o);
                    if (got.x != 0) Console.Error.Write(got.e);
                    return got.x;
                }
                default:
                    Console.Error.WriteLine($"no scenario named {kind}.");
                    return 2;
            }
        }
        finally
        {
            RunPaths.Override = saved;
            try { Directory.Delete(dir, recursive: true); } catch { /* best-effort temp cleanup */ }
        }
    }

    // The reporter: whether this process has a visible console window; with "grand", the same for a grandchild started
    // with no window setting of its own.
    static int Report(string tag, bool grand)
    {
        Thread.Sleep(300);
        var h = GetConsoleWindow();
        bool visible = h != IntPtr.Zero && IsWindowVisible(h);
        var lines = new List<string> { $"report {tag} pid={Environment.ProcessId} hwnd=0x{h.ToInt64():x} visible={(visible ? "true" : "false")} cp={GetConsoleOutputCP()}" };
        if (grand)
        {
            var argv = Self().Concat(new[] { "no-console-windows", "--report", tag + "/grandchild" }).ToList();
            var psi = new ProcessStartInfo(argv[0]) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                CreateNoWindow = false, // the grandchild: started as an unflagged start would be
            };
            foreach (var a in argv.Skip(1)) psi.ArgumentList.Add(a);
            var (o, _, _) = RunToEnd(psi);
            lines.AddRange(o.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("report ", StringComparison.Ordinal)));
        }
        foreach (var l in lines) Console.WriteLine(l);
        return 0;
    }

    [DllImport("kernel32.dll")] static extern IntPtr GetConsoleWindow();
    [DllImport("kernel32.dll")] static extern bool FreeConsole();
    [DllImport("kernel32.dll")] static extern uint GetConsoleOutputCP();
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
}

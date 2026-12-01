using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using SkyWright.Engine;
using SkyWright.RunLog;

namespace SkyWright.Guards;

/// <summary>
/// The child runner in a terminal: a parent with a console window lets its plain child share that console, so Ctrl+C in
/// the terminal reaches the child and the child writes in the terminal's code page; only a parent with no console window
/// starts its child windowless (the no-console-windows guard shows that half).
///
/// The guard starts a parent attached to a pseudoconsole (ConPTY, the way Windows Terminal hosts a shell; nothing is
/// shown on the screen: learn.microsoft.com/windows/console/creating-a-pseudoconsole-session, and GetConsoleWindow there
/// "returns a window handle for message queue purposes only", learn.microsoft.com/windows/console/getconsolewindow). The
/// parent sets its console's output code page to 65001 (SetConsoleOutputCP), runs a plain ChildRunner child that reports
/// its console window and output code page (the no-console-windows reporter), then runs a plain child that pings for 30 s and sends Ctrl+C to its console
/// (GenerateConsoleCtrlEvent(CTRL_C_EVENT, 0): "all processes that share the console of the calling process"), handling
/// the signal itself with a handler routine (not the inheritable ignore attribute, which the child would inherit:
/// learn.microsoft.com/windows/console/setconsolectrlhandler). The child must be gone within 5 s.
/// </summary>
internal static class ChildRunnerTerminal
{
    internal const string Flag = "--terminal";

    /// <summary>The guard's side: the cases' verdicts, each with its label.</summary>
    public static List<(bool Ok, string Label)> Cases(string dir)
    {
        var results = new List<(bool, string)>();
        var report = Path.Combine(dir, "terminal-report.txt");
        string? why = RunInPseudoConsole(SelfArgs(report, dir), TimeSpan.FromSeconds(90));
        var lines = File.Exists(report) ? File.ReadAllLines(report) : Array.Empty<string>();
        string Get(string key) => lines.FirstOrDefault(l => l.StartsWith(key + "=", StringComparison.Ordinal))?[(key.Length + 1)..] ?? "";
        foreach (var l in lines) Console.WriteLine("        terminal parent: " + l);
        if (why is not null) results.Add((false, $"the terminal parent could not run: {why}"));
        results.Add((Get("window") == "yes", $"a parent in a pseudoconsole (a terminal) has a console window (GetConsoleWindow {Get("hwnd")})"));
        results.Add((Get("hwnd-child") == Get("hwnd") && Get("cp-child") == "65001" && Get("oem") != "65001",
                     $"a plain child shares the terminal's console: the same console window ({Get("hwnd-child")}, parent {Get("hwnd")}) and the parent's output code page 65001 (child saw {Get("cp-child")}, this machine's default {Get("oem")})"));
        results.Add((Get("py-flags") == "0",
                     $"in a terminal, runlog.no_window() adds no flag, so a Python tool's child shares the terminal's console too (it gave {Get("py-flags")})"));
        results.Add((Get("ctrlc") == "stopped",
                     $"Ctrl+C in the terminal stops a plain child: {Get("ctrlc-detail")}"));
        return results;
    }

    static string SelfArgs(string report, string dir)
    {
        var exe = Environment.ProcessPath!;
        var parts = new List<string> { exe };
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            parts.Add(System.Reflection.Assembly.GetEntryAssembly()!.Location);
        parts.AddRange(new[] { "child-runner", Flag, report, dir });
        return ChildRunner.CommandLine(parts);
    }

    /// <summary>The parent's side, inside the pseudoconsole: writes key=value lines to <paramref name="report"/>.</summary>
    public static int Parent(string report, string dir)
    {
        var said = new List<string>();
        void Say(string k, string v) { said.Add($"{k}={v}"); File.WriteAllLines(report, said); }
        var hwnd = GetConsoleWindow();
        Say("hwnd", "0x" + hwnd.ToInt64().ToString("x"));
        Say("window", hwnd != IntPtr.Zero ? "yes" : "no");
        Say("oem", GetOEMCP().ToString());
        var saved = RunPaths.Override;
        RunPaths.Override = Path.Combine(dir, "terminal-store");
        try
        {
            Say("set-cp", SetConsoleOutputCP(65001) ? $"ok, now {GetConsoleOutputCP()}" : $"failed ({Marshal.GetLastWin32Error()})");
            // the no-console-windows reporter says its console window and its console's output code page (GetConsoleOutputCP)
            var exe = Environment.ProcessPath!;
            var rep = new ChildRunner("crg-terminal-rep", Path.Combine(dir, "terminal-logs"))
                .Run(new ChildJob("crg-terminal-rep-job", new[] { exe, "no-console-windows", "--report", "terminal-child" }) { CaptureOutput = true });
            var said1 = (rep.StandardOutput ?? "").Trim();
            Say("child-report", said1);
            var m = Regex.Match(said1, @"hwnd=(0x[0-9a-f]+) .* cp=(\d+)");
            Say("hwnd-child", m.Success ? m.Groups[1].Value : "none");
            Say("cp-child", m.Success ? m.Groups[2].Value : "none");

            // the Python helper, asked from a process in the same terminal: it adds nothing, so its child shares the console
            if (HarnessShared.CheckoutLayout.FindRoot() is { } root)
            {
                var py = new ChildRunner("crg-terminal-py", Path.Combine(dir, "terminal-logs"))
                    .Run(new ChildJob("crg-terminal-py-job", new[] { "python", "-c",
                        "import sys; sys.path.insert(0, sys.argv[1]); import runlog; print(runlog.no_window())",
                        Path.Combine(root, "scripts") }) { CaptureOutput = true });
                Say("py-flags", (py.StandardOutput ?? "").Trim() is { Length: > 0 } f ? f : $"none (exit {py.ExitCodeUnsigned})");
            }
            else Say("py-flags", "none (no checkout found)");

            // a process started in a new process group (as a tool that runs this guard may start it) ignores Ctrl+C, and
            // that is inherited; restore normal processing, as a shell in a terminal has it, then handle it here ourselves
            SetConsoleCtrlIgnore(IntPtr.Zero, false);
            Handler keep = _ => true;
            SetConsoleCtrlHandler(keep, true);
            var sw = Stopwatch.StartNew();
            var sender = new Thread(() =>
            {
                Thread.Sleep(1500);
                Say("ctrlc-sent", GenerateConsoleCtrlEvent(0, 0) ? "ok" : $"failed ({Marshal.GetLastWin32Error()})");
            }) { IsBackground = true };
            sender.Start();
            var r = new ChildRunner("crg-terminal-ctrlc", Path.Combine(dir, "terminal-logs"))
                .Run(new ChildJob("crg-terminal-ctrlc-job", new[] { "cmd.exe", "/c", "ping -n 30 127.0.0.1" }));
            var secs = sw.Elapsed.TotalSeconds;
            GC.KeepAlive(keep);
            Say("ctrlc", secs < 6.5 ? "stopped" : "ran-on");
            Say("ctrlc-detail", $"the child returned after {secs:N1}s with exit {r.ExitCodeUnsigned} (Ctrl+C sent at 1.5s; want gone by 6.5s, a 30 s ping otherwise)");
        }
        catch (Exception ex) { Say("error", ex.GetType().Name + ": " + ex.Message); }
        finally { RunPaths.Override = saved; }
        return 0;
    }

    // Starts commandLine attached to a new pseudoconsole, drains its output, waits, then closes the pseudoconsole.
    static string? RunInPseudoConsole(string commandLine, TimeSpan wait)
    {
        if (!CreatePipe(out var inRead, out var inWrite, IntPtr.Zero, 0)) return $"CreatePipe failed ({Marshal.GetLastWin32Error()})";
        if (!CreatePipe(out var outRead, out var outWrite, IntPtr.Zero, 0)) return $"CreatePipe failed ({Marshal.GetLastWin32Error()})";
        int hr = CreatePseudoConsole(new Coord { X = 120, Y = 30 }, inRead, outWrite, 0, out var hpc);
        if (hr != 0) return $"CreatePseudoConsole returned 0x{hr:x8}";
        var drain = new Thread(() =>
        {
            using var s = new FileStream(new SafeFileHandle(outRead, true), FileAccess.Read, 1);
            var buf = new byte[4096];
            try { while (s.Read(buf, 0, buf.Length) > 0) { } } catch (IOException) { }
        }) { IsBackground = true };
        drain.Start();
        IntPtr attrs = IntPtr.Zero;
        try
        {
            var size = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            attrs = Marshal.AllocHGlobal(size);
            // PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE, the value Microsoft's ConPTY sample (microsoft/terminal, MiniTerm) uses;
            // the handle itself is the value, its size a pointer's
            if (!InitializeProcThreadAttributeList(attrs, 1, 0, ref size)
                || !UpdateProcThreadAttribute(attrs, 0, (IntPtr)0x00020016, hpc, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                return $"the pseudoconsole attribute could not be set ({Marshal.GetLastWin32Error()})";
            var si = new StartupInfoEx();
            si.cb = Marshal.SizeOf<StartupInfoEx>();
            si.lpAttributeList = attrs;
            // EXTENDED_STARTUPINFO_PRESENT; no handles inherited, so the parent's standard handles are the pseudoconsole's
            if (!CreateProcessW(null, new StringBuilder(commandLine), IntPtr.Zero, IntPtr.Zero, false, 0x00080000, IntPtr.Zero, null, ref si, out var pi))
                return $"CreateProcess failed ({Marshal.GetLastWin32Error()})";
            CloseHandle(pi.hThread);
            var done = WaitForSingleObject(pi.hProcess, (uint)wait.TotalMilliseconds) == 0;
            if (!done) TerminateProcess(pi.hProcess, 1);
            CloseHandle(pi.hProcess);
            return done ? null : $"it did not finish within {wait.TotalSeconds:N0}s";
        }
        finally
        {
            if (attrs != IntPtr.Zero) { DeleteProcThreadAttributeList(attrs); Marshal.FreeHGlobal(attrs); }
            ClosePseudoConsole(hpc);
            CloseHandle(inRead); CloseHandle(outWrite); CloseHandle(inWrite);
            drain.Join(5000);
        }
    }

    delegate bool Handler(uint ctrlType);

    [StructLayout(LayoutKind.Sequential)] struct Coord { public short X, Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StartupInfoEx
    {
        public int cb;
        public IntPtr lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        public IntPtr lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)] struct ProcessInformation { public IntPtr hProcess, hThread; public int pid, tid; }

    const string K = "kernel32.dll";
    [DllImport(K)] static extern IntPtr GetConsoleWindow();
    [DllImport(K)] static extern uint GetOEMCP();
    [DllImport(K)] static extern uint GetConsoleOutputCP();
    [DllImport(K, SetLastError = true)] static extern bool SetConsoleOutputCP(uint cp);
    [DllImport(K, SetLastError = true)] static extern bool SetConsoleCtrlHandler(Handler handler, bool add);
    [DllImport(K, SetLastError = true, EntryPoint = "SetConsoleCtrlHandler")] static extern bool SetConsoleCtrlIgnore(IntPtr none, bool add);
    [DllImport(K, SetLastError = true)] static extern bool GenerateConsoleCtrlEvent(uint ctrlEvent, uint group);
    [DllImport(K, SetLastError = true)] static extern bool CreatePipe(out IntPtr read, out IntPtr write, IntPtr attrs, uint size);
    [DllImport(K)] static extern int CreatePseudoConsole(Coord size, IntPtr input, IntPtr output, uint flags, out IntPtr hpc);
    [DllImport(K)] static extern void ClosePseudoConsole(IntPtr hpc);
    [DllImport(K, SetLastError = true)] static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
    [DllImport(K, SetLastError = true)] static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returnSize);
    [DllImport(K)] static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport(K, SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcessW(string? app, StringBuilder commandLine, IntPtr pa, IntPtr ta, bool inherit, uint flags,
                                      IntPtr env, string? cwd, ref StartupInfoEx si, out ProcessInformation pi);
    [DllImport(K, SetLastError = true)] static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport(K, SetLastError = true)] static extern bool TerminateProcess(IntPtr h, uint code);
    [DllImport(K, SetLastError = true)] static extern bool CloseHandle(IntPtr h);
}

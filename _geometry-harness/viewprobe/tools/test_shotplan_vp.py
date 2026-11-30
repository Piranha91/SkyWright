"""Which viewprobe a plan launches, and what it says when it cannot use the built one.

    python test_shotplan_vp.py

No game, no renderer and no build: every case below fabricates a repository shape on disk and asks
the real resolver what it would run. One case uses the actual checkout, because that is the path
callers get.

Why this file exists. `vp_command` returned `dotnet run --project ... -c Release` whatever was on
disk, so every planner invocation paid a build check it did not need. Preferring a built executable
is worth that only if the preference is HONEST about the two cases where the built one is not the
right answer - it is not there at all, or it is older than the sources it was built from - because
the cost `dotnet run` was paying for is exactly that guarantee. So the contract checked here is a
pair: prefer the built executable, and when falling back, SAY SO with the reason.

The staleness question is asked of every project in THIS repository that the executable is built
from - the probe itself, the shared harness sources and the core library - because a change in any
of them makes the executable old. The rendering library lives in another repository and is not
checked; the fallback line says so rather than leaving a reader to assume it was.

The notice goes to stderr, where `Probe.run`'s own echo already goes, so a caller parsing stdout
sees nothing new (`capture_acquire.py` keeps shotplan's streams and its exit code).
"""
from __future__ import annotations

import contextlib
import io
import os
import sys
import tempfile
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import shotplan as S
import buildlayout  # noqa: E402  (shotplan put the harness folder on the path)

FAILS = []

OLD, NEW = time.time() - 4000, time.time() - 100     # mtimes are SET, never slept for


def check(name, cond, detail=""):
    if not cond:
        FAILS.append(name)
    print(("  ok   " if cond else "  FAIL ") + name + (("  " + detail) if detail else ""))


def build_of(root):
    """The fake build folder a fabricated repository's viewprobe source folder `root` is built into."""
    return os.path.join(os.path.dirname(os.path.dirname(root)), "build")


def call_vp_command(vp=None, root=None):
    """vp_command with its output captured. Returns (cmd, stdout, stderr). A fabricated `root` runs from its own
    fake build (build_of)."""
    out, err = io.StringIO(), io.StringIO()
    with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
        try:
            cmd = S.vp_command(vp) if root is None else S.vp_command(vp, root=root, build=build_of(root))
        except SystemExit as e:                  # a refusal: no command, its sentence on stderr
            cmd = None
            err.write(str(e.code))
    return cmd, out.getvalue(), err.getvalue()


def write(path, text, when):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as f:
        f.write(text)
    os.utime(path, (when, when))
    return path


def fabricate(base, *, exe=True, newer=None):
    """A repository shaped like this one: the probe, the shared sources, the core library, and
    optionally a built executable in a fake build folder (build_of(root), with this checkout's build
    marker, so the executable sits where buildlayout says). `newer` names which source is NEWER than
    the executable."""
    root = os.path.join(base, "_geometry-harness", "viewprobe")
    files = {
        "viewprobe": os.path.join(root, "Program.cs"),
        "shared": os.path.join(base, "_geometry-harness", "_shared", "Worklist.cs"),
        "core": os.path.join(base, "src", "SkyWright.Core", "WriteEngine.cs"),
        "runlog": os.path.join(base, "src", "SkyWright.RunLog", "RunLog.cs"),
        "engine": os.path.join(base, "src", "SkyWright.Engine", "MeshIntersection.cs"),
    }
    for key, path in files.items():
        write(path, "// %s\n" % key, NEW if key == newer else OLD)
    # A stale build output must not be mistaken for a source: it sits under bin/ and is ignored.
    write(os.path.join(root, "bin", "Generated.cs"), "// build output\n", NEW)
    buildlayout.plant_marker(build_of(root))
    exe_path = str(buildlayout.program_under(build_of(root), "viewprobe"))
    if exe:
        os.makedirs(os.path.dirname(exe_path), exist_ok=True)
        with open(exe_path, "wb") as f:
            f.write(b"MZ")
        stamp = OLD + 1000                      # newer than an OLD source, older than a NEW one
        os.utime(exe_path, (stamp, stamp))
    return root, exe_path, files


# --------------------------------------------------------------------------- the cases --

def test_explicit_vp_is_unchanged():
    """The control. --vp has always won and must keep winning, whatever is on disk."""
    cmd, out, err = call_vp_command("C:/somewhere/viewprobe.exe --extra")
    check("explicit --vp is split and used verbatim",
          cmd == ["C:/somewhere/viewprobe.exe", "--extra"], repr(cmd))
    check("explicit --vp prints no notice", out == "" and err == "", repr(out + err))


def test_built_exe_is_preferred():
    with tempfile.TemporaryDirectory() as tmp:
        root, exe, _ = fabricate(tmp)
        cmd, out, err = call_vp_command(None, root=root)
        check("a built executable is what gets run", cmd == [exe], repr(cmd))
        check("...and no dotnet build check is paid for it",
              "dotnet" not in [os.path.basename(c).lower() for c in cmd], repr(cmd))
        check("...silently, because nothing was given up", out == "" and err == "", repr(out + err))


def test_no_executable_refuses_and_says_so():
    """A build rewrites the configuration's one build folder, which a running evaluation may be
    using, so the planner never builds: it refuses and names --vp (2026-10-13 incident)."""
    with tempfile.TemporaryDirectory() as tmp:
        root, _, _ = fabricate(tmp, exe=False)
        cmd, out, err = call_vp_command(None, root=root)
        check("with no built executable nothing is run, and nothing is built", cmd is None, repr(cmd))
        check("...the refusal names --vp", "--vp" in err, repr(err))
        check("...naming the executable it looked for", "viewprobe.exe" in err, repr(err))
        check("...on stderr, never on the stdout a caller parses", out == "", repr(out))


def stale_case(which, filename):
    """An executable older than a source in ANY project this repository builds it from."""
    with tempfile.TemporaryDirectory() as tmp:
        root, _, files = fabricate(tmp, newer=which)
        cmd, out, err = call_vp_command(None, root=root)
        check("a %s source newer than the executable is refused, not rebuilt" % which,
              cmd is None, repr(cmd))
        check("...naming --vp", "--vp" in err, repr(err))
        check("...and the reason names %s" % filename, filename in err, repr(err))
        check("...on stderr", out == "", repr(out))


def test_stale_against_the_probe_itself():
    stale_case("viewprobe", "Program.cs")


def test_stale_against_the_shared_sources():
    stale_case("shared", "Worklist.cs")


def test_stale_against_the_core_library():
    stale_case("core", "WriteEngine.cs")


def test_stale_against_the_run_log():
    """SkyWright.RunLog (src/SkyWright.RunLog) is built into the renderer like the core: a newer run-log source is stale."""
    stale_case("runlog", "RunLog.cs")


def test_stale_against_the_engine():
    """SkyWright.Engine (src/SkyWright.Engine) is built into the renderer like the core: a newer engine source is stale."""
    stale_case("engine", "MeshIntersection.cs")


def test_the_fallback_says_what_it_could_not_check():
    """The rendering library is in another repository. A reader must not have to assume whether it
    was part of the staleness question."""
    with tempfile.TemporaryDirectory() as tmp:
        root, _, _ = fabricate(tmp, exe=False)
        _cmd, _out, err = call_vp_command(None, root=root)
        check("the refusal names the repository it could not check",
              "repositor" in err.lower(), repr(err))


def test_a_build_output_is_not_a_source():
    """bin/ holds generated .cs files that are newer than the executable by construction. Counting
    them would make every run stale and the preference would never apply."""
    with tempfile.TemporaryDirectory() as tmp:
        root, exe, _ = fabricate(tmp)
        cmd, _out, err = call_vp_command(None, root=root)
        check("a generated file under bin/ does not make the executable stale",
              cmd == [exe], repr(cmd) + " " + repr(err))


def test_resolver_reports_both_halves():
    """The resolver is asked directly, because the drivers need the reason as data, not as a
    printed line."""
    fn = getattr(S, "viewprobe_exe", None)
    if fn is None:
        check("shotplan exposes a viewprobe_exe resolver", False,
              "no attribute `viewprobe_exe` in shotplan")
        return
    with tempfile.TemporaryDirectory() as tmp:
        root, exe, _ = fabricate(tmp)
        got = fn(root, build_of(root))
        check("resolver returns (path, reason)", isinstance(got, tuple) and len(got) == 2, repr(got))
        if isinstance(got, tuple) and len(got) == 2:
            check("...the path of the built executable", got[0] == exe, repr(got))
    with tempfile.TemporaryDirectory() as tmp:
        root, _, _ = fabricate(tmp, exe=False)
        got = fn(root, build_of(root))
        check("resolver returns no path when there is none",
              isinstance(got, tuple) and got[0] is None, repr(got))
        check("...with a reason a caller can print",
              isinstance(got, tuple) and isinstance(got[1], str) and len(got[1]) > 10, repr(got))


def test_this_checkout_default():
    """The path every caller actually takes, on the real checkout - so which arm applies is
    MEASURED here rather than assumed. A source file touched after the last build (a sabotage
    restore does exactly that, content unchanged) is a real stale executable to this rule, and the
    honest answer is then the fallback, naming that file. After a rebuild the other arm applies.
    """
    built = str(buildlayout.program("viewprobe"))
    if not os.path.isfile(built):
        check("this checkout has a built viewprobe to prefer", False,
              "not built: %s - this case cannot decide anything here" % built)
        return
    # stale by the resolver's own rule (the newest of the exe and the dlls a deploy replaces, P75)
    resolved, why = S.viewprobe_exe(S.VIEWPROBE_DIR)
    stale = resolved is None
    src = why.split(" is newer than", 1)[0] if stale else None
    cmd, out, err = call_vp_command(None)
    print("       vp_command(None) here -> %r" % (cmd,))
    if err.strip():
        print("       and it said: %s" % err.strip().splitlines()[0])
    check("the notice never touches stdout", out == "", repr(out))
    if stale:
        check("a checkout whose sources are newer than its build refuses",
              cmd is None, repr(cmd))
        check("...naming the source that is newer",
              os.path.basename(src or "") in err, repr(err[:160]))
    else:
        check("the default command is not a dotnet build check",
              cmd and cmd[:2] != ["dotnet", "run"], repr(cmd))
        check("the default command is the built executable",
              cmd and os.path.normcase(cmd[0]) == os.path.normcase(built), repr(cmd[:1]))
        check("...with nothing printed, because nothing was given up", err == "", repr(err))


def test_cell_is_still_the_first_argument_viewprobe_sees():
    """The Runner rule that predates this change and must survive it: the cell is args[0]
    LITERALLY, whatever the base command is."""
    with tempfile.TemporaryDirectory() as tmp:
        root, exe, _ = fabricate(tmp)
        saved, S.VIEWPROBE_DIR = S.VIEWPROBE_DIR, root     # the Runner resolves the default root
        saved_build, S.VIEWPROBE_BUILD = S.VIEWPROBE_BUILD, build_of(root)     # ...and the default build
        try:
            r = S.Runner("SomeCell", vp=None, out=None, size=320, echo=False)
        except TypeError as e:
            check("a Runner can be built with no --vp", False, str(e)[:80])
            return
        finally:
            S.VIEWPROBE_DIR = saved
            S.VIEWPROBE_BUILD = saved_build
        base = r.base
        check("the base command ends where the cell begins",
              base and (base[-1] == "--" or os.path.basename(base[-1]).lower() == "viewprobe.exe"),
              repr(base))
        check("the Runner's cell is unchanged by the base command", r.cell == "SomeCell")
        cmd, _, _ = call_vp_command(None, root=root)
        check("nothing is appended after the executable that could take args[0]",
              cmd == [exe], repr(cmd))


# --------------------------------------------------- P75: a deploy replaces the dll, not the exe (window 2, 2026-10-19)

T0 = time.time() - 9000                          # an old executable, from the first build


def deployed(base, *, exe=T0, dll=None, core=None, sources=None):
    """A repository whose built viewprobe was later DEPLOYED: the managed viewprobe.dll (and the core library's
    SkyWright.Core.dll) replaced in place, the apphost viewprobe.exe left with its first build's time.
    sources: {"viewprobe" | "shared" | "core": mtime}."""
    root = os.path.join(base, "_geometry-harness", "viewprobe")
    files = {"viewprobe": os.path.join(root, "Program.cs"),
             "shared": os.path.join(base, "_geometry-harness", "_shared", "CellBoundaryIndex.cs"),
             "core": os.path.join(base, "src", "SkyWright.Core", "WriteEngine.cs")}
    for key, path in files.items():
        write(path, "// %s\n" % key, (sources or {}).get(key, T0 - 1000))
    buildlayout.plant_marker(build_of(root))
    out = str(buildlayout.program_dir_under(build_of(root), "viewprobe"))
    os.makedirs(out, exist_ok=True)
    made = {}
    for name, when in (("viewprobe.exe", exe), ("viewprobe.dll", dll), ("SkyWright.Core.dll", core)):
        if when is None:
            continue
        path = os.path.join(out, name)
        with open(path, "wb") as f:
            f.write(b"MZ")
        os.utime(path, (when, when))
        made[name] = path
    return root, made


def test_c590_dll_only_deploy_is_current():
    """C590. Pilgrim's video pilot (P75): the deploy replaced viewprobe.dll after a source change, the exe kept its
    first build's time, and shotplan refused the production renderer as stale. The build that runs is the dll's."""
    with tempfile.TemporaryDirectory() as tmp:
        root, made = deployed(tmp, exe=T0, dll=T0 + 6000, core=T0 + 6000, sources={"shared": T0 + 3000})
        cmd, out, err = call_vp_command(None, root=root)
        check("C590 a source newer than the exe but older than the deployed dll is not stale",
              cmd == [made["viewprobe.exe"]], repr(cmd) + " " + repr(err[:200]))
        got = S.viewprobe_exe(root, build_of(root))
        check("C590 ...and the reason names the file it judged (viewprobe.dll)", "viewprobe.dll" in got[1], repr(got[1]))


def test_c591_stale_renderer_still_refused():
    """C591. A source newer than every built file (exe and dll) is a stale renderer: still refused, naming the source
    and the file it was judged against."""
    with tempfile.TemporaryDirectory() as tmp:
        root, made = deployed(tmp, exe=T0, dll=T0 + 3000, core=T0 + 3000, sources={"shared": T0 + 6000})
        cmd, out, err = call_vp_command(None, root=root)
        check("C591 a source newer than the exe and the dll is refused", cmd is None, repr(cmd))
        check("C591 ...naming the source", "CellBoundaryIndex.cs" in err, repr(err[:200]))
        check("C591 ...and the built file it was judged against", "viewprobe.dll" in err, repr(err[:200]))
        check("C591 ...on stderr", out == "", repr(out))


def test_c592_core_library_judged_against_its_dll():
    """C592. The core library's sources are judged against the newest of the renderer's build and SkyWright.Core.dll:
    a core source older than a deployed core dll is current; one newer than every built file is refused. A renderer
    source is never excused by a newer core dll alone."""
    with tempfile.TemporaryDirectory() as tmp:
        root, made = deployed(tmp, exe=T0, dll=T0 + 1000, core=T0 + 6000, sources={"core": T0 + 3000})
        cmd, _out, err = call_vp_command(None, root=root)
        check("C592 a core source older than the deployed core dll is current", cmd == [made["viewprobe.exe"]],
              repr(cmd) + " " + repr(err[:200]))
    with tempfile.TemporaryDirectory() as tmp:
        root, made = deployed(tmp, exe=T0, dll=T0 + 1000, core=T0 + 3000, sources={"core": T0 + 6000})
        cmd, _out, err = call_vp_command(None, root=root)
        check("C592 a core source newer than every built file is refused", cmd is None and "WriteEngine.cs" in err,
              repr(cmd) + " " + repr(err[:200]))
    with tempfile.TemporaryDirectory() as tmp:
        root, made = deployed(tmp, exe=T0, dll=T0 + 1000, core=T0 + 6000, sources={"viewprobe": T0 + 3000})
        cmd, _out, err = call_vp_command(None, root=root)
        check("C592 a renderer source newer than viewprobe.dll is refused even when the core dll is newer",
              cmd is None and "Program.cs" in err, repr(cmd) + " " + repr(err[:200]))


def main():
    for fn in (test_explicit_vp_is_unchanged,
               test_built_exe_is_preferred,
               test_no_executable_refuses_and_says_so,
               test_stale_against_the_probe_itself,
               test_stale_against_the_shared_sources,
               test_stale_against_the_core_library,
               test_stale_against_the_run_log,
               test_stale_against_the_engine,
               test_the_fallback_says_what_it_could_not_check,
               test_a_build_output_is_not_a_source,
               test_resolver_reports_both_halves,
               test_this_checkout_default,
               test_cell_is_still_the_first_argument_viewprobe_sees,
               test_c590_dll_only_deploy_is_current,
               test_c591_stale_renderer_still_refused,
               test_c592_core_library_judged_against_its_dll):
        print(fn.__name__)
        try:
            fn()
        except TypeError as e:
            # `vp_command(vp, root=...)` not being reachable is itself the missing contract.
            check(fn.__name__ + ": reachable", False, "TypeError: " + str(e)[:90])
    print("\n%d checks failed" % len(FAILS))
    for f in FAILS:
        print("  ", f)
    return 1 if FAILS else 0


if __name__ == "__main__":
    sys.exit(main())

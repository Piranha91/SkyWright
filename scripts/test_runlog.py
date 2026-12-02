"""Tests for the Python run-log adapter (Q31 / roadmap 4.16).

Fake clock, temp store, no network, no game data. The point of these is the same as the C#
guard's: the dishonest failure here is not a wrong number, it is a confident one, so most of
what is checked is what the adapter refuses to claim.

    python scripts/test_runlog.py

Exits 0 on pass, 1 on failure. Also runnable under pytest, but deliberately dependency-free
so it works from a plain checkout.
"""
import json
import inspect
import os
import platform
import shutil
import subprocess
import sys
import tempfile
import threading
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "_geometry-harness"))
from renamed_environment import read as environment

sys.path.insert(0, str(Path(__file__).resolve().parent))
import runlog                                                    # noqa: E402
import heldprocess                                               # noqa: E402

FAILURES = []


def process_exit_confirmation_checks():
    """An empty job count is not permission to release files while a process handle is unsignaled."""
    if os.name != "nt":
        return
    import ctypes
    from types import SimpleNamespace

    class Kernel:
        def __init__(self, fault):
            self.fault, self.terminated, self.closed, self.waited = fault, False, [], []

        def QueryInformationJobObject(self, job, kind, buf, size, returned):
            if self.fault == "query" or self.fault == "list" and kind == 3:
                ctypes.set_last_error(5)
                return False
            data = bytearray(size)
            if kind == 1:
                data[36:40] = (3 if self.terminated and self.fault == "new-child" else 2).to_bytes(4, "little")
                data[40:44] = (0 if self.terminated else 2).to_bytes(4, "little")
            elif kind == 3:
                data[:4] = data[4:8] = (1 if self.fault == "missing-member" else 2).to_bytes(4, "little")
                width = ctypes.sizeof(ctypes.c_void_p)
                for i, pid in enumerate((11, 22)):
                    data[8 + i * width:8 + (i + 1) * width] = pid.to_bytes(width, "little")
            ctypes.memmove(buf, bytes(data), size)
            return True

        def OpenProcess(self, access, inherit, pid):
            if self.fault == "open":
                ctypes.set_last_error(5)
                return 0
            return pid + 100

        def IsProcessInJob(self, handle, job, result):
            if self.fault == "membership-exception":
                raise OSError("injected membership read failure")
            ctypes.cast(result, ctypes.POINTER(ctypes.c_int))[0] = int(self.fault != "foreign")
            return True

        def TerminateJobObject(self, job, code):
            self.terminated = True
            ctypes.set_last_error(5)
            return self.fault != "terminate"

        def WaitForSingleObject(self, handle, milliseconds):
            self.waited.append(handle)
            return 258 if (self.fault == "unsignaled" and handle == 122 or self.fault == "root-unsignaled" and handle == 111) else 0

        def CloseHandle(self, handle):
            self.closed.append(handle)
            return True

    original = runlog._kernel32
    try:
        for fault in ("unsignaled", "root-unsignaled", "query", "list", "missing-member", "open", "foreign", "membership-exception", "terminate", "new-child", "none"):
            kernel = Kernel(fault)
            runlog._kernel32 = lambda: kernel
            tree = runlog._ProcessTree(SimpleNamespace(pid=11, _handle=111), job=7)
            try:
                gone, why = tree.stop(0.01)
                check(fault != "membership-exception", "process exit: a membership read exception is propagated")
            except OSError as ex:
                check(fault == "membership-exception", f"process exit: only the injected membership failure throws: {ex}")
                gone, why = False, str(ex)
            check(gone == (fault == "none"), f"process exit: {fault} gives confirmed={gone}: {why}")
            check(kernel.terminated, f"process exit: {fault} still attempts to terminate its owned job")
            if fault == "none":
                check(122 in kernel.waited, "process exit: the descendant's own handle is waited on")
                check(122 in kernel.closed, "process exit: the descendant handle is released")
            check(111 not in kernel.closed, "process exit: the launched process's borrowed handle stays owned by Popen")
            if fault == "membership-exception":
                check(122 in kernel.closed, "process exit: a held descendant handle is released even when reading membership throws")
    finally:
        runlog._kernel32 = original


def real_tree_stop_checks(store: Path):
    """Real processes, no fake kernel: the stop itself (the Runner's one owner of it) returns "confirmed" only once every
    process of the tree has exited. Windows empties a job's count a few milliseconds before it signals a dying process,
    so a stop that judged by the count alone fails here; five rounds make that near certain."""
    if os.name != "nt":
        return
    print("\n-- 9e  a confirmed stop returns only after every process of a real tree has exited")
    spawner = store / "stop-spawner.py"
    spawner.write_text(SPAWNER, encoding="utf-8")
    for round_ in range(1, 6):
        pidfile = store / f"stop-pids-{round_}.txt"
        tree = runlog._ProcessTree.launch([sys.executable, str(spawner), str(pidfile)], stdout=subprocess.DEVNULL,
                                          stderr=subprocess.DEVNULL)
        holder = PidHolder(pidfile)
        try:
            until = time.monotonic() + 15
            while time.monotonic() < until and not {"parent", "child"} <= set(holder.held):
                time.sleep(0.02)
            gone, how = tree.stop(15.0)
            returned_at = time.time()
            left, unheld = holder.judge(returned_at)     # judged at once, before the job's handle is closed
        finally:
            tree.close()
        offsets = holder.describe(returned_at, "the stop's return")
        print(f"   round {round_}: stop said {gone} ({how}); {offsets}")
        check(not unheld, f"real stop, round {round_}: the launched process and its descendant were held while they ran "
                          f"(not held: {unheld})")
        check(gone, f"real stop, round {round_}: the stop says the tree is gone ({how})")
        check(not left, f"real stop, round {round_}: every process of the tree had exited when the stop returned "
                        f"(left: {left})")


def monitored_tail_checks(store: Path):
    """An observer that stops a monitored job after it ended by itself: the record says the tree is gone only when every
    process the tree had was held by its own handle while it ran and that handle is signaled; otherwise it says what it
    knows (how many were never held). It never rests a "confirmed gone" on the job's count alone."""
    if os.name != "nt":
        return
    print("\n-- 9f  a stop after a natural exit claims only what the processes' own handles confirm")
    out = store / "tail-out"

    def after_exit(event):
        return {"stop": "tail-test", "message": "stopped after it ended", "metrics": {}} \
            if event.get("kind") == "exited" else None

    def ran(op, job_id, descendant, poll):
        spawn = (f"import subprocess, sys; subprocess.Popen([sys.executable, '-c', {descendant!r}], "
                 "stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)")
        res = runlog.Runner(op, out_dir=out).run([{"id": job_id, "argv": [sys.executable, "-c", spawn]}],
                                                 echo=False, observer=after_exit, poll_seconds=poll)[0]
        log = out / f"{job_id}.txt"
        text = log.read_text(encoding="utf-8") if log.exists() else ""
        row = next((x for x in reversed(history()) if x.get("op") == job_id), {})
        return res, (text.splitlines()[1] if text.count("\n") else text), row

    # every process lives long enough to be held at a 20 ms poll: confirmed by their own handles
    res, trailer, row = ran("py-tail-held", "tail-held", "import time; time.sleep(0.5)", 0.02)
    check(res.get("stopped") == "observer" and res.get("treeStopped") is True and row.get("treeStopped") is True
          and "tree confirmed gone" in trailer and "each confirmed by its own handle" in trailer,
          f"natural exit, every process held: confirmed gone by their own handles (got treeStopped "
          f"{res.get('treeStopped')!r}, RunLog {row.get('treeStopped')!r}; trailer {trailer!r})")
    # a descendant that starts and ends between two 2 s polls is never held: not confirmed, and the trailer says why
    res, trailer, row = ran("py-tail-missed", "tail-missed", "pass", 2.0)
    check(res.get("stopped") == "observer" and res.get("treeStopped") is False,
          f"natural exit, a descendant never held: NOT confirmed gone (got treeStopped {res.get('treeStopped')!r})")
    check("NOT confirmed gone" in trailer and "not confirmed by their own handles" in trailer,
          f"natural exit, a descendant never held: the trailer says what is known, not 'tree confirmed gone' "
          f"(got {trailer!r})")
    check(row.get("treeStopped") is False, f"natural exit, a descendant never held: RunLog records treeStopped False "
                                          f"(got {row.get('treeStopped')!r})")


def held_handles_bounded_checks():
    """Review of the stop follow-ups, should-fix (d): monitored polling holds each process of the tree by its own handle,
    but a handle whose process has exited is closed at the next poll and counted, so a long job with many short-lived
    children holds only the ones still running; a tree that ends by itself is still confirmed only when every process it
    had was held and seen exited."""
    if os.name != "nt":
        return
    print("\n-- 9g  monitored polling keeps handles only on the processes still running")
    n = 6
    code = (f"import subprocess, sys\nfor _ in range({n}):\n"
            "    subprocess.run([sys.executable, '-c', 'import time; time.sleep(0.4)'])\n")
    tree = runlog._ProcessTree.launch([sys.executable, "-c", code], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    most = 0
    try:
        until = time.monotonic() + 60
        while tree.proc.poll() is None and time.monotonic() < until:
            tree.hold_members()
            most = max(most, len(tree.held))
            time.sleep(0.05)
        tree.hold_members()
        empty = tree.wait_empty(time.perf_counter() + 10)
        gone, how = tree.ended_confirmed(10.0)
    finally:
        tree.close()
    # held at once: the running child, and a console host Windows may start for a windowless tree (one at most overlap)
    check(most <= 3, f"held handles stay bounded: at most {most} held at once over {n} short-lived children")
    total = int(how.split()[1]) if how.startswith("all ") and how.split()[1].isdigit() else 0
    check(empty and gone and total >= n + 1 and "each confirmed by its own handle" in how,
          f"the tree that ended by itself is still confirmed by every process's own handle ({empty}, {gone}: {how})")


def check(condition, label):
    print(("  PASS  " if condition else "  FAIL  ") + label)
    if not condition:
        FAILURES.append(label)


def history():
    return runlog.read_history()


def pid_alive(pid: int) -> bool:
    """Whether a process id still names a live process. Windows: OpenProcess + GetExitCodeProcess
    (STILL_ACTIVE is 259); POSIX: signal 0. Dependency-free on purpose: psutil is not assumed."""
    if os.name == "nt":
        import ctypes
        from ctypes import wintypes
        k32 = ctypes.WinDLL("kernel32", use_last_error=True)
        k32.OpenProcess.restype = wintypes.HANDLE
        k32.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
        k32.GetExitCodeProcess.argtypes = [wintypes.HANDLE, ctypes.POINTER(wintypes.DWORD)]
        k32.CloseHandle.argtypes = [wintypes.HANDLE]
        h = k32.OpenProcess(0x1000, False, pid)            # PROCESS_QUERY_LIMITED_INFORMATION
        if not h:
            return False
        try:
            code = wintypes.DWORD()
            return bool(k32.GetExitCodeProcess(h, ctypes.byref(code))) and code.value == 259
        finally:
            k32.CloseHandle(h)
    try:
        os.kill(pid, 0)
        return True
    except OSError:
        return False


# How a test child publishes its own PID at argv[1]: write a temp file, then rename it into place,
# so a .pid a reader can see always holds the whole PID even if the child is killed mid-publish.
PUBLISH_PID = ("p=pathlib.Path(sys.argv[1]); t=p.with_name(p.name+'.tmp'); "
               "t.write_text(str(os.getpid())); os.replace(t,p)")


def monitored_runner_red_checks(store: Path):
    """Real-process RED for the optional monitored Runner contract.

    The adapter exercises today's Runner when the new keywords are absent, so the RED records the
    actual serial/capture behavior instead of treating an unsupported-keyword TypeError as proof.
    Once the API exists the same observations travel through its observer path.
    """
    print("\n-- 9c  monitored Runner: live output, overlap and observer stop")
    params = inspect.signature(runlog.Runner.run).parameters
    supported = all(x in params for x in ("max_parallel", "observer", "poll_seconds"))
    work = store / "monitored-red"
    work.mkdir(parents=True, exist_ok=True)

    seen = []
    seen_lock = threading.Lock()

    def record(event):
        row = dict(event)
        row["observedAt"] = time.time()
        if row.get("kind") == "output" and isinstance(row.get("ownedPid"), int):
            row["ownedPidAliveAtObservation"] = pid_alive(row["ownedPid"])
        with seen_lock:
            seen.append(row)
        return None

    # Three real lifetimes. Child-written timestamps are authoritative for overlap; callback order
    # is never used as a substitute for process concurrency.
    stamps = work / "lifetimes"
    stamps.mkdir(exist_ok=True)
    life_code = ("import json,os,pathlib,sys,time; p=pathlib.Path(sys.argv[1]); ident=sys.argv[2]; "
                 "p.joinpath(ident+'.start').write_text(json.dumps({'t':time.time(),'pid':os.getpid()})); "
                 "print('early-'+ident,flush=True); time.sleep(0.55); "
                 "p.joinpath(ident+'.end').write_text(json.dumps({'t':time.time(),'pid':os.getpid()})); "
                 "print('late-'+ident,flush=True)")
    jobs = [{"id": f"live-{x}", "argv": [sys.executable, "-c", life_code, str(stamps), x]}
            for x in ("a", "b", "c")]
    runner = runlog.Runner("py-monitored-red-lifetimes", out_dir=work / "life-out")
    if supported:
        results = runner.run(jobs, echo=False, max_parallel=2, observer=record, poll_seconds=0.05)
    else:
        results = runner.run(jobs, echo=False)
    intervals = {}
    for ident in ("a", "b", "c"):
        start = json.loads((stamps / f"{ident}.start").read_text(encoding="utf-8"))
        end = json.loads((stamps / f"{ident}.end").read_text(encoding="utf-8"))
        intervals[ident] = (start["t"], end["t"], start["pid"])
    points = sorted([(a, 1) for a, _, _ in intervals.values()] +
                    [(b, -1) for _, b, _ in intervals.values()], key=lambda x: (x[0], x[1]))
    active = maximum = 0
    for _, delta in points:
        active += delta
        maximum = max(maximum, active)
    overlap = maximum == 2
    third_waited = intervals["c"][0] >= min(intervals["a"][1], intervals["b"][1])
    result_order = [x["id"] for x in results] == [x["id"] for x in jobs]
    live_before_exit = any(e.get("kind") == "output" and "early-a" in e.get("text", "")
                           and e.get("ownedPid") == intervals["a"][2]
                           and e.get("ownedPidAliveAtObservation") is True
                           and e["observedAt"] < intervals["a"][1]
                           for e in seen)

    # The monitor makes a real cap decision after both parent and descendant identities exist. On
    # the old API it cannot deliver that decision to Runner; the real natural result exposes the RED.
    cap_pids = work / "cap-pids.txt"
    cap_code = ("import os,pathlib,subprocess,sys,time; p=pathlib.Path(sys.argv[1]); "
                "p.write_text('parent %d\\n'%os.getpid()); "
                "c=subprocess.Popen([sys.executable,'-c',\"import os,pathlib,sys,time; pathlib.Path(sys.argv[1]).open('a').write('child %d\\\\n'%os.getpid()); time.sleep(1.2)\",str(p)]); "
                "time.sleep(1.2)")
    cap_requests = []

    def cap_observer(event):
        record(event)
        if (event.get("kind") == "sample" and event.get("jobId") == "cap" and not cap_requests
                and set(read_pids(cap_pids)) == {"parent", "child"}):
            decision = {"stop": "process-commit-cap", "message": "test cap",
                        "metrics": {"commitBytes": 1}}
            cap_requests.append(decision)
            return decision
        return None

    cap_job = {"id": "cap", "argv": [sys.executable, "-c", cap_code, str(cap_pids)]}
    if supported:
        cap_result = runlog.Runner("py-monitored-red-cap").run(
            [cap_job], echo=False, observer=cap_observer, poll_seconds=0.05)[0]
    else:
        holder = {}
        t = threading.Thread(target=lambda: holder.setdefault(
            "result", runlog.Runner("py-monitored-red-cap").run([cap_job], echo=False)[0]))
        t.start()
        until = time.monotonic() + 3
        while len(read_pids(cap_pids)) < 2 and time.monotonic() < until:
            time.sleep(0.02)
        decision = {"stop": "process-commit-cap", "message": "test cap",
                    "metrics": {"commitBytes": 1}}
        cap_requests.append(decision)       # actual monitor decision; old Runner has no delivery surface
        t.join(4)
        cap_result = holder["result"]
    recorded_pids = read_pids(cap_pids)
    cap_stop = (bool(cap_requests) and set(recorded_pids) == {"parent", "child"}
                and cap_result.get("stopped") == "observer"
                and cap_result.get("stopReason") == "process-commit-cap"
                and cap_result.get("treeStopped") is True
                and all(not pid_alive(pid) for pid in recorded_pids.values()))

    # Fatal observer failure: two active real trees must be cleaned and queued work must not start.
    fault_dir = work / "fault"
    fault_dir.mkdir(exist_ok=True)
    fault_code = ("import os,pathlib,sys,time; print('fault-tail',flush=True); "
                  + PUBLISH_PID + "; time.sleep(0.7)")
    fault_jobs = [{"id": f"fault-{x}", "argv": [sys.executable, "-c", fault_code,
                   str(fault_dir / f"{x}.pid")]} for x in ("a", "b", "queued")]
    fault_seen = []
    fault_observed_pids = {}

    def fault_observer(event):
        record(event)
        live_faults = {name: int((fault_dir / f"{name}.pid").read_text())
                       for name in ("a", "b") if (fault_dir / f"{name}.pid").exists()}
        if (event.get("kind") == "sample" and not fault_seen and set(live_faults) == {"a", "b"}
                and all(pid_alive(pid) for pid in live_faults.values())):
            fault_seen.append(event["jobId"])
            fault_observed_pids.update(live_faults)
            raise RuntimeError("injected observer failure")
        return None

    fault_raised = False
    if supported:
        try:
            runlog.Runner("py-monitored-red-fault", out_dir=fault_dir / "logs").run(
                fault_jobs, echo=False, max_parallel=2, observer=fault_observer, poll_seconds=0.05)
        except RuntimeError as ex:
            fault_raised = "injected observer failure" in str(ex)
    else:
        fault_holder = {}
        ft = threading.Thread(target=lambda: fault_holder.setdefault(
            "result", runlog.Runner("py-monitored-red-fault").run(fault_jobs, echo=False)))
        ft.start()
        until = time.monotonic() + 2
        while not all((fault_dir / f"{x}.pid").exists() for x in ("a", "b")) and time.monotonic() < until:
            time.sleep(0.02)
        try:
            fault_observer({"kind": "sample", "jobId": "fault-a", "ownedPid":
                            int((fault_dir / "a.pid").read_text())})
        except RuntimeError:
            pass                         # the old Runner never received or propagated this failure
        ft.join(4)
    fault_pids = [int(p.read_text()) for p in fault_dir.glob("*.pid")]
    fatal_cleanup = (fault_raised and bool(fault_seen) and set(fault_observed_pids) == {"a", "b"}
                     and not (fault_dir / "queued.pid").exists()
                     and len(fault_pids) == 2 and all(not pid_alive(pid) for pid in fault_pids)
                     and len(list((fault_dir / "logs").glob("*.txt"))) == 2
                     and all("fault-tail" in p.read_text(encoding="utf-8", errors="replace")
                             for p in (fault_dir / "logs").glob("*.txt")))

    # Invalid/non-finite decisions are delivered by the same real callback and must be fatal, not
    # interpreted as continue or as a zero-valued successful sample.
    invalid_called = []

    def invalid_observer(event):
        record(event)
        if event.get("kind") == "sample" and not invalid_called:
            invalid_called.append(True)
            return {"stop": "process-commit-cap", "message": "bad metrics",
                    "metrics": {"commitBytes": float("nan")}}
        return None

    invalid_pid = work / "invalid.pid"
    invalid_job = {"id": "invalid", "argv": [sys.executable, "-c", fault_code, str(invalid_pid)]}
    invalid_raised = False
    invalid_result = None
    if supported:
        try:
            invalid_result = runlog.Runner("py-monitored-red-invalid").run(
                [invalid_job], echo=False, observer=invalid_observer, poll_seconds=0.05)[0]
        except Exception:
            invalid_raised = True
    else:
        invalid_holder = {}
        it = threading.Thread(target=lambda: invalid_holder.setdefault(
            "result", runlog.Runner("py-monitored-red-invalid").run([invalid_job], echo=False)[0]))
        it.start()
        until = time.monotonic() + 2
        while not invalid_pid.exists() and time.monotonic() < until:
            time.sleep(0.02)
        invalid_observer({"kind": "sample", "jobId": "invalid", "ownedPid": int(invalid_pid.read_text())})
        it.join(3)
        invalid_result = invalid_holder["result"]
    invalid_ok = (bool(invalid_called) and (invalid_raised or (
        invalid_result and invalid_result.get("stopped") == "observer-error"))
        and (not invalid_pid.exists() or not pid_alive(int(invalid_pid.read_text()))))

    # Deadline and observer use one owned-tree terminal path. The requested cap is deliberately
    # earlier; the old deadline-only path therefore cannot satisfy the observation.
    race_requests = []

    def race_observer(event):
        record(event)
        if event.get("kind") == "sample" and not race_requests:
            d = {"stop": "system-memory-cap", "message": "test race", "metrics": {"freeBytes": 1}}
            race_requests.append(d)
            return d
        return None

    race_pid = work / "race.pid"
    race_job = {"id": "race", "argv": [sys.executable, "-c", fault_code, str(race_pid)]}
    race_runner = runlog.Runner("py-monitored-red-race", deadline=time.perf_counter() + 0.5)
    if supported:
        race_result = race_runner.run([race_job], echo=False, observer=race_observer,
                                      poll_seconds=0.05)[0]
    else:
        race_holder = {}
        rt = threading.Thread(target=lambda: race_holder.setdefault(
            "result", race_runner.run([race_job], echo=False)[0]))
        rt.start()
        until = time.monotonic() + 1
        while not race_pid.exists() and time.monotonic() < until:
            time.sleep(0.01)
        race_observer({"kind": "sample", "jobId": "race", "ownedPid": int(race_pid.read_text())})
        rt.join(3)
        race_result = race_holder["result"]
    race_ok = (bool(race_requests) and race_result.get("stopped") == "observer"
               and race_result.get("stopReason") == "system-memory-cap"
               and race_result.get("treeStopped") is True
               and (not race_pid.exists() or not pid_alive(int(race_pid.read_text()))))

    # Prelaunch refusal creates no child and output-triggered stop retains the triggering tail.
    pre_marker = work / "prelaunch-ran"
    pre_result = runlog.Runner("py-monitored-prelaunch").run([
        {"id": "pre", "argv": [sys.executable, "-c",
         "import pathlib,sys; pathlib.Path(sys.argv[1]).write_text('ran')", str(pre_marker)]}],
        echo=False, observer=lambda e: ({"stop": "telemetry-unavailable", "message": "no reading",
                                        "metrics": {}} if e["kind"] == "prelaunch" else None))[0]
    prelaunch_ok = pre_result.get("stopped") == "observer-before-launch" and not pre_marker.exists()

    slow_marker = work / "slow-prelaunch-ran"
    def slow_prelaunch(e):
        if e["kind"] == "prelaunch": time.sleep(.2)
        return None
    slow_runner = runlog.Runner("py-monitored-slow-prelaunch", deadline=time.perf_counter() + .1)
    slow_result = slow_runner.run([{"id": "slow-pre", "argv": [sys.executable, "-c",
        "import pathlib,sys; pathlib.Path(sys.argv[1]).write_text('ran')", str(slow_marker)]}],
        echo=False, observer=slow_prelaunch, poll_seconds=.02)[0]
    slow_prelaunch_ok = (slow_result.get("stopped") == "before-launch"
                         and not slow_marker.exists())

    output_dir = work / "output-stop"
    def output_stop(e):
        record(e)
        if e.get("kind") == "output" and "TRIGGER" in e.get("text", ""):
            return {"stop": "system-memory-cap", "message": "from output",
                    "metrics": {"freeBytes": 2}}
        return None
    output_result = runlog.Runner("py-monitored-output-stop", out_dir=output_dir).run([
        {"id": "output-stop", "argv": [sys.executable, "-c",
         "import sys,time; print('TRIGGER-tail',flush=True); time.sleep(5)"]}],
        echo=False, observer=output_stop, poll_seconds=0.02)[0]
    output_log = (output_dir / "output-stop.txt").read_text(encoding="utf-8", errors="replace")
    output_stop_ok = (output_result.get("stopped") == "observer"
                      and "TRIGGER-tail" in output_log and "freeBytes" in output_log)

    # Incremental decoding must preserve a multibyte character split across writes and the final
    # bytes emitted immediately before exit.
    tail_dir = work / "tail"
    split_code = ("import os,time; os.write(1,b'prefix-\\xe2'); time.sleep(.08); "
                  "os.write(1,b'\\x82\\xac-final'); os.write(2,b'err-tail')")
    runlog.Runner("py-monitored-tail", out_dir=tail_dir).run([
        {"id": "tail", "argv": [sys.executable, "-c", split_code]}], echo=False,
        observer=record, poll_seconds=0.02)
    tail_log = (tail_dir / "tail.txt").read_text(encoding="utf-8", errors="replace")
    tail_ok = "prefix-€-final" in tail_log and "err-tail" in tail_log and "�" not in tail_log

    # Invalid return shape is fatal and cleans the real child.
    shape_pid = work / "shape.pid"
    def bad_shape(e):
        if e.get("kind") == "sample" and shape_pid.exists(): return {"bogus": True}
        return None
    shape_raised = False
    try:
        runlog.Runner("py-monitored-bad-shape").run([
            {"id": "shape", "argv": [sys.executable, "-c", fault_code, str(shape_pid)]}],
            echo=False, observer=bad_shape, poll_seconds=0.02)
    except Exception:
        shape_raised = True
    shape_ok = shape_raised and shape_pid.exists() and not pid_alive(int(shape_pid.read_text()))

    # A coordination interruption must set cancellation before the executor waits for workers.
    interrupt_dir = work / "interrupt"
    interrupt_dir.mkdir(exist_ok=True)
    interrupt_jobs = [{"id": f"interrupt-{x}", "argv": [sys.executable, "-c",
                      "import os,pathlib,sys,time; " + PUBLISH_PID + "; time.sleep(5)",
                      str(interrupt_dir / f"{x}.pid")]} for x in ("a", "b")]
    real_wait = runlog.concurrent.futures.wait
    interrupted = False
    def interrupt_wait(*args, **kwargs):
        until = time.monotonic() + 2
        while len(list(interrupt_dir.glob("*.pid"))) < 2 and time.monotonic() < until:
            time.sleep(.01)
        raise KeyboardInterrupt("injected coordination interrupt")
    runlog.concurrent.futures.wait = interrupt_wait
    try:
        runlog.Runner("py-monitored-interrupt").run(interrupt_jobs, echo=False,
            max_parallel=2, observer=record, poll_seconds=0.02)
    except KeyboardInterrupt:
        interrupted = True
    finally:
        runlog.concurrent.futures.wait = real_wait
    interrupt_pids = [int(p.read_text()) for p in interrupt_dir.glob("*.pid")]
    interrupt_ok = interrupted and len(interrupt_pids) == 2 and all(not pid_alive(p) for p in interrupt_pids)

    # Preserve the originating observer exception even when a peer notices cancellation and
    # finishes its tree cleanup first.
    root_dir = work / "root-cause"
    root_dir.mkdir(exist_ok=True)
    root_jobs = [{"id": x, "argv": [sys.executable, "-c",
                 "import os,pathlib,sys,time; " + PUBLISH_PID + "; time.sleep(5)",
                 str(root_dir / f"{x}.pid")]} for x in ("origin", "peer")]
    real_stop = runlog._ProcessTree.stop
    def delayed_stop(tree, allowance):
        origin = root_dir / "origin.pid"
        if origin.exists() and tree.proc.pid == int(origin.read_text()): time.sleep(.35)
        return real_stop(tree, allowance)
    def root_observer(e):
        if (e.get("kind") == "sample" and e.get("jobId") == "origin"
                and all((root_dir / f"{x}.pid").exists() for x in ("origin", "peer"))):
            raise ValueError("root-observer-cause")
        return None
    root_error = None
    runlog._ProcessTree.stop = delayed_stop
    try:
        runlog.Runner("py-monitored-root-cause").run(root_jobs, echo=False,
            max_parallel=2, observer=root_observer, poll_seconds=.02)
    except BaseException as ex:
        root_error = ex
    finally:
        runlog._ProcessTree.stop = real_stop
    root_pids = [int(p.read_text()) for p in root_dir.glob("*.pid")]
    root_cause_ok = (isinstance(root_error, ValueError) and str(root_error) == "root-observer-cause"
                     and len(root_pids) == 2 and all(not pid_alive(p) for p in root_pids))

    check(supported, "Runner exposes the optional monitored keywords")
    check(live_before_exit, "a real child's flushed output is observed while that PID lives and before its end stamp")
    check(overlap and third_waited and result_order,
          "three real children overlap at maximum two, the third waits, and results stay in input order")
    check(cap_stop, "a real monitor cap decision stops the owned parent/descendant tree and both are gone")
    check(fatal_cleanup, "an observer exception cleans every active tree and prevents the queued child")
    check(invalid_ok, "a non-finite observer decision becomes observer-error with child cleanup")
    check(race_ok, "an early observer stop composes with a later deadline through one cleaned terminal path")
    check(prelaunch_ok, "a prelaunch refusal creates no child side effect")
    check(slow_prelaunch_ok, "a deadline crossed inside prelaunch prevents child creation")
    check(output_stop_ok, "an output-triggered stop preserves triggering output and metrics in the durable log")
    check(tail_ok, "normal final drain preserves split UTF-8 and stdout/stderr tail bytes")
    check(shape_ok, "an invalid observer return is fatal and cleans its real child")
    check(interrupt_ok, "a coordination interruption cleans every active owned child before escaping")
    check(root_cause_ok, "parallel cleanup preserves the originating observer failure")


# Stands in for the cleanup kill landing inside the publish step: the first file the child creates
# is left empty and the process dies before writing its PID.
PUBLISH_CUT = """import os, pathlib
def _cut(self, *a, **k):
    open(self, "w").close()
    os._exit(97)
pathlib.Path.write_text = _cut
"""


def pid_publish_checks(store: Path):
    """PR-1/PR-2: a .pid file a reader can see always holds the whole PID, even when the child is
    killed mid-publish (the ci-all crash: int('') on an existing, empty root-cause .pid)."""
    print("\n-- 9e  a test child's PID file appears only once it holds the whole PID")
    work = store / "pid-publish"
    work.mkdir(parents=True, exist_ok=True)
    code = "import os,pathlib,sys,time; " + PUBLISH_PID

    cut = work / "cut.pid"
    cut_run = subprocess.run([sys.executable, "-c", PUBLISH_CUT + code, str(cut)], timeout=60)
    torn = cut.exists() and not cut.read_text(encoding="utf-8").strip().isdigit()
    check(cut_run.returncode == 97, f"PR-1 the injected kill fired inside the publish step (exit {cut_run.returncode})")
    check(not torn, "PR-1 a child killed mid-publish leaves no .pid a reader can see without a PID")

    whole = work / "whole.pid"
    whole_run = subprocess.run([sys.executable, "-c", code, str(whole)], timeout=60)
    text = whole.read_text(encoding="utf-8") if whole.exists() else None
    leftovers = sorted(x.name for x in work.iterdir() if x.name.startswith(whole.name) and x != whole)
    check(whole_run.returncode == 0 and text is not None and text.strip().isdigit() and not leftovers,
          f"PR-2 an uncut publish leaves exactly one .pid holding a PID (text {text!r}, leftovers {leftovers})")


SPAWNER = r'''
import os, subprocess, sys, time
pidfile = sys.argv[1]
with open(pidfile, "a") as f:
    f.write("parent %d\n" % os.getpid())
code = "import os, sys, time\nopen(sys.argv[1], 'a').write('child %d\\n' % os.getpid())\ntime.sleep(600)\n"
subprocess.Popen([sys.executable, "-c", code, pidfile])
time.sleep(600)
'''


class PidHolder:
    """Holds each process a test pid file names by its own handle as soon as its line appears, while run() is still
    going, bound by creation time (scripts/heldprocess.py, the one owner): the line existed when it was read, so the
    process it names was created before that moment; a later process given the same number is never held or ended.
    `judge` then says which held process had not exited at the instant run() returned. POSIX has no held handles: there
    it falls back to the process ids, and says so."""

    def __init__(self, pidfile: Path):
        self.pidfile, self.held, self._stop = pidfile, {}, threading.Event()
        self._thread = threading.Thread(target=self._bind, daemon=True) if os.name == "nt" else None
        if self._thread:
            self._thread.start()

    def _bind(self):
        while not self._stop.is_set():
            pids = read_pids(self.pidfile)
            named_at = time.time()                       # after the read: each line read existed by now
            for name, pid in pids.items():
                if name not in self.held:
                    self.held[name] = heldprocess.hold(pid, named_at, name)
            self._stop.wait(0.02)

    def _finish(self):
        self._stop.set()
        if self._thread:
            self._thread.join()

    def judge(self, returned_at, wait_until=None):
        """(left, unheld): the held processes not exited by `returned_at` (Unix seconds; each survivor is then ended
        through its own handle), and the named processes that were never held. With `wait_until` (time.monotonic()),
        each held process is first given until then to exit. Closes every handle."""
        self._finish()
        self._judged = True
        names = read_pids(self.pidfile)
        if os.name != "nt":
            return [f"{k} pid {v} (by id)" for k, v in names.items() if pid_alive(v)], []
        unheld = [f"{k} pid {v}: {self.held[k].why if k in self.held else 'its line appeared only after run() returned'}"
                  for k, v in names.items() if k not in self.held or self.held[k].why]
        left = heldprocess.survivors_at(list(self.held.values()), time.monotonic() if wait_until is None else wait_until,
                                        then=2.0, exited_by=returned_at)
        return [f"{w.label} pid {w.pid} ({w.late(2.0)})" for w in left], unheld

    def describe(self, returned_at, what="run()'s return"):
        return f"exit offsets from {what}: " + (", ".join(
            f"{w.label} {w.exited - returned_at:+.4f}s" if w.exited else f"{w.label} {w.why or 'not exited'}"
            for w in self.held.values()) or "none held")

    def end_all(self):
        """The watchdog's hammer: end every held process through its own handle."""
        if getattr(self, "_judged", False):
            return                                       # the handles are closed: nothing is ended by a stale value
        k, _ = heldprocess.kernel()
        for w in list(self.held.values()):
            if w.handle:
                k.TerminateProcess(w.handle, 1)


class StopClock:
    """Records the moment each tree stop returns (it wraps `runlog._ProcessTree.stop`). A case that judges the tree at
    run()'s return cannot tell a stop that waits for each process's own handle from one that does not: the Runner's
    bookkeeping after the stop (its log, its record) takes longer than the few milliseconds between the job's count
    reaching zero and a dying process being signaled. Judged at the stop's own return, it can."""

    def __enter__(self):
        self.at, self._real = [], runlog._ProcessTree.stop
        real, at = self._real, self.at

        def timed(tree, allowance):
            got = real(tree, allowance)
            at.append(time.time())
            return got
        runlog._ProcessTree.stop = timed
        return self

    def __exit__(self, *exc):
        runlog._ProcessTree.stop = self._real


def read_pids(pidfile: Path) -> dict:
    out = {}
    if pidfile.exists():
        for line in pidfile.read_text(encoding="utf-8").splitlines():
            parts = line.split()
            if len(parts) == 2 and parts[1].isdigit():
                out[parts[0]] = int(parts[1])
    return out


def none_left(holder, label):
    """At the end of a case: every process its pid file named, held by its own handle while it ran, must have exited by
    now. One that has not is ended through that handle, never by a bare process id; one the test could not hold is
    named here, not ended."""
    left, unheld = holder.judge(time.time())
    if unheld:
        print(f"   {label}: never held, so not ended by the test: {unheld}")
    check(not left, f"{label}: no process of the tree had to be ended by the test (left {left}; never held {unheld})")


def deadline_checks(store: Path):
    """A Runner given a deadline stops the process TREE it launched, within the stated cleanup
    allowance, and records the stop as its own named outcome. The watchdog here protects the machine
    only: if it has to fire, enforcement did not happen and the check FAILS."""
    print("\n-- 9b  the runner's deadline stops the launched process tree")
    import time
    allowance = getattr(runlog, "DEADLINE_CLEANUP_S", 15.0)
    # the deadline is an absolute time.perf_counter() value (the Runner's documented scale)
    evidence = environment("SKYWRIGHT_DEADLINE_EVIDENCE_DIR")

    def make_runner(op, deadline, **kw):
        try:
            return runlog.Runner(op, deadline=deadline, **kw), True
        except TypeError:
            return runlog.Runner(op, **kw), False       # no deadline support: the child runs unbounded

    # (1) a short child under a deadline finishes normally, exit and trailer intact
    out = store / "deadline-out"
    r, supported = make_runner("py-deadline-short", time.perf_counter() + 60, out_dir=out)
    check(supported, "Runner accepts a deadline (opt-in)")
    res = r.run([{"id": "short-under-deadline", "argv": [sys.executable, "-c", "print('quick')"]}], echo=False)[0]
    row = next((x for x in history() if x.get("op") == "short-under-deadline"), {})
    check(res["exitCode"] == 0 and not res.get("stopped"), "a short child under a deadline finishes normally")
    check(row.get("status") == "Completed" and row.get("outcome") == "Ok",
          "...and its RunLog record is Completed/Ok, not a stop")
    log = out / "short-under-deadline.txt"
    check(log.exists() and "(exit 0," in log.read_text(encoding="utf-8"),
          "...with the Runner's normal completion trailer")

    # (3) a deadline already past launches nothing
    marker = store / "must-not-exist.txt"
    r, supported = make_runner("py-deadline-past", time.perf_counter() - 1)
    res = r.run([{"id": "launch-after-deadline",
                  "argv": [sys.executable, "-c", f"open(r'{marker}', 'w').write('ran')"]}], echo=False)[0]
    check(not marker.exists(), "a deadline already past starts no child (no side effect on disk)")
    check(res.get("stopped") == "before-launch" and res.get("exitCode") is None,
          f"...and the result names it before-launch with no exit code (got {res.get('stopped')!r}, "
          f"{res.get('exitCode')!r})")
    check(not any(x.get("op") == "launch-after-deadline" for x in history()),
          "...and no child attempt is recorded for a process that never existed")

    # (2) a slow child that spawns a descendant is stopped, tree and all
    spawner = store / "spawner.py"
    spawner.write_text(SPAWNER, encoding="utf-8")
    pidfile = store / "tree-pids.txt"
    budget = 3.0
    fired = threading.Event()

    def watchdog():
        fired.set()
        holder.end_all()                                 # through the held handles, never a bare pid

    dog = threading.Timer(budget + allowance + 20, watchdog)
    dog.daemon = True
    t0 = time.perf_counter()
    r, supported = make_runner("py-deadline-tree", t0 + budget, out_dir=out)
    holder = PidHolder(pidfile)
    dog.start()
    with StopClock() as stops:
        res = r.run([{"id": "slow-tree", "argv": [sys.executable, str(spawner), str(pidfile)]}], echo=False)[0]
    returned_at = time.time()
    returned = time.perf_counter() - t0
    pids = read_pids(pidfile)
    # The stop's promise is zero: each process of the tree, held by its own handle while it ran, has already exited at
    # the instant the stop returns with treeStopped true (a caller may release its lock then). Judged at the stop's own
    # return (StopClock), not run()'s, so a stop that did not wait for the processes' handles fails here.
    dog.cancel()
    stopped_at = stops.at[-1] if stops.at else returned_at
    left, unheld = holder.judge(stopped_at)
    line = (f"deadline {budget:.1f}s + allowance {allowance:.1f}s; run() returned at {returned:.2f}s; "
            f"pids {pids}; {holder.describe(returned_at)}; watchdog fired {fired.is_set()}; result {res}")
    print("   evidence: " + line)
    if evidence:
        Path(evidence).mkdir(parents=True, exist_ok=True)
        (Path(evidence) / "runner-tree-stop.txt").write_text(line + "\n", encoding="utf-8")
    # A failing label carries the evidence itself, so the harness's compact output (FAIL lines only) names the cause.
    brief = (f"recorded {', '.join(k for k in ('parent', 'child') if k in pids) or 'neither'} of parent/child; "
             f"run() returned at {returned:.2f}s; {holder.describe(returned_at)}; "
             f"watchdog fired {fired.is_set()}; stopped {res.get('stopped')!r}, treeStopped {res.get('treeStopped')!r}")

    def tree_check(condition, label):
        check(condition, label if condition else f"{label} [{brief}]")

    tree_check(not fired.is_set(), "the watchdog did not have to intervene (enforcement came from the Runner)")
    tree_check("parent" in pids and "child" in pids, "both the launched child and its descendant recorded a PID")
    tree_check(not unheld, f"both were held by their own handles while they ran (not held: {unheld})")
    tree_check(len(stops.at) == 1, f"the tree was stopped once ({len(stops.at)} stops)")
    tree_check(not left, f"no process of the tree is left at the instant the stop returns (left: {left})")
    tree_check(returned <= budget + allowance, f"run() returned within deadline + allowance ({returned:.2f}s)")
    tree_check(res.get("stopped") == "deadline" and res.get("treeStopped") is True,
               "the result names the stop as deadline, with the tree confirmed stopped")
    row = next((x for x in history() if x.get("op") == "slow-tree"), {})
    check(row.get("status") == "Cancelled" and row.get("stoppedBy") == "deadline"
          and row.get("status") != "Completed",
          f"RunLog records a Cancelled attempt stopped by the deadline, never Completed (got {row.get('status')!r})")
    check("deadline-exceeded" in str(row.get("error") or ""), "...with a named deadline-exceeded error")
    tlog = out / "slow-tree.txt"
    text = tlog.read_text(encoding="utf-8") if tlog.exists() else ""
    check(tlog.exists() and "(exit " not in text.split("\n\n", 1)[0] and "stopped at the deadline" in text,
          "the stopped child's log carries a stop trailer, never the completion trailer")


# The launched process starts its descendant FIRST, then records both PIDs itself (the descendant's
# from Popen, so nothing depends on the descendant's own startup time).
EARLY_SPAWNER = r'''
import os, subprocess, sys, time
pidfile, dsecs, dcode, then = sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4]
code = ("import sys, time\ntime.sleep(float(sys.argv[1]))\nprint('descendant-done', flush=True)\n"
        "sys.exit(int(sys.argv[2]))\n")
p = subprocess.Popen([sys.executable, "-c", code, dsecs, dcode], stdout=sys.stdout, stderr=subprocess.DEVNULL,
                     stdin=subprocess.DEVNULL)
with open(pidfile, "a") as f:
    f.write("child %d\nparent %d\n" % (p.pid, os.getpid()))
print("launched-done", flush=True)
if then == "sleep":
    time.sleep(600)
sys.exit(0)
'''


class _Kernel32Wrap:
    """Delegates to the real kernel32 binding, except AssignProcessToJobObject: `mode="delay"` holds
    the real call back for at least `delay` seconds and until the launched process has recorded both
    PIDs or `delay_max` passed (widening the launch window deterministically, with no production hook,
    and robust to a loaded machine), recording what the launched process had written at that moment; `mode="refuse"` returns
    FALSE without assigning (a containment failure)."""

    def __init__(self, real, mode, delay=0.0, pidfile=None, delay_max=3.0):
        self._real, self._mode, self._delay, self._pidfile = real, mode, delay, pidfile
        self._delay_max = delay_max
        self.calls = []

    def __getattr__(self, name):
        return getattr(self._real, name)

    def AssignProcessToJobObject(self, job, h):
        import time
        if self._mode == "refuse":
            self.calls.append((0.0, {}))
            return False
        t = time.perf_counter()
        time.sleep(self._delay)
        while (time.perf_counter() - t < self._delay_max and self._pidfile
               and not {"parent", "child"} <= set(read_pids(self._pidfile))):
            time.sleep(0.05)
        slept = time.perf_counter() - t
        self.calls.append((slept, read_pids(self._pidfile) if self._pidfile else {}))
        return self._real.AssignProcessToJobObject(job, h)


def deadline_tree_gap_checks(store: Path):
    """The two gaps in "the whole launched tree is stopped at the deadline": (a) a descendant created
    between process creation and job assignment, (b) a launched process that exits while its
    descendants keep running. Any PID this section has to kill itself is a FAILED control."""
    print("\n-- 9c  the deadline covers the launch window and descendants that outlive the launched process")
    import time
    allowance = getattr(runlog, "DEADLINE_CLEANUP_S", 15.0)
    evidence = environment("SKYWRIGHT_DEADLINE_EVIDENCE_DIR")
    spawner = store / "early-spawner.py"
    spawner.write_text(EARLY_SPAWNER, encoding="utf-8")
    out = store / "deadline-out"

    def record(name, line):
        print("   evidence: " + line)
        if evidence:
            Path(evidence).mkdir(parents=True, exist_ok=True)
            (Path(evidence) / name).write_text(line + "\n", encoding="utf-8")

    def row_for(op):
        return next((x for x in reversed(history()) if x.get("op") == op), {})

    real_k32 = runlog._kernel32

    # (a) launch window: assignment delayed ~1 s; the launched process spawns its descendant at once
    if os.name == "nt":
        pidfile = store / "window-pids.txt"
        budget = 10.0
        wrap = _Kernel32Wrap(real_k32(), "delay", delay=1.0, pidfile=pidfile)
        runlog._kernel32 = lambda: wrap
        holder = PidHolder(pidfile)
        try:
            t0 = time.perf_counter()
            r = runlog.Runner("py-deadline-window", deadline=t0 + budget, out_dir=out)
            res = r.run([{"id": "window-tree", "argv": [sys.executable, str(spawner), str(pidfile), "600", "0",
                                                         "sleep"]}], echo=False)[0]
            returned_at = time.time()
            returned = time.perf_counter() - t0
        finally:
            runlog._kernel32 = real_k32
        pids = read_pids(pidfile)
        left, unheld = holder.judge(returned_at)
        line = (f"launch window: assign delayed {[round(c[0], 2) for c in wrap.calls]}s; PIDs written by the "
                f"launched process before assignment {[c[1] for c in wrap.calls]}; deadline {budget:.1f}s + "
                f"allowance {allowance:.1f}s; run() returned at {returned:.2f}s; {holder.describe(returned_at)}; "
                f"pids {pids}; result {res}")
        record("runner-launch-window.txt", line)
        check(len(wrap.calls) == 1 and wrap.calls[0][0] >= 0.9,
              "launch window: the wrapped assignment really was delayed ~1 s (the control is not vacuous)")
        check(len(wrap.calls) == 1 and wrap.calls[0][1] == {},
              "launch window: the launched process ran nothing before it was in the job "
              f"(at assignment it had written {wrap.calls[0][1] if wrap.calls else None})")
        check("parent" in pids and "child" in pids, "launch window: both PIDs recorded")
        check(not unheld, f"launch window: both were held by their own handles while they ran (not held: {unheld})")
        check(not left, f"launch window: no process of the tree is left at the instant run() returns (left: {left})")
        check(returned <= budget + allowance, f"launch window: run() returned within deadline + allowance "
                                              f"({returned:.2f}s)")
        check(res.get("stopped") == "deadline" and res.get("treeStopped") is True,
              "launch window: the result is a deadline stop with the tree confirmed gone")

    # (b) early exit: the launched process exits 0 at once, its descendant sleeps on
    pidfile = store / "early-pids.txt"
    budget = 6.0
    t0 = time.perf_counter()
    r = runlog.Runner("py-deadline-early", deadline=t0 + budget, out_dir=out)
    holder = PidHolder(pidfile)
    with StopClock() as stops:
        res = r.run([{"id": "early-exit-tree", "argv": [sys.executable, str(spawner), str(pidfile), "600", "0",
                                                        "exit"]}], echo=False)[0]
    returned_at = time.time()
    returned = time.perf_counter() - t0
    pids = read_pids(pidfile)
    left, unheld = holder.judge(stops.at[-1] if stops.at else returned_at)   # at the stop's own return (StopClock)
    line = (f"early exit: deadline {budget:.1f}s + allowance {allowance:.1f}s; run() returned at {returned:.2f}s; "
            f"{holder.describe(returned_at)}; pids {pids}; result {res}")
    record("runner-early-exit.txt", line)
    check("parent" in pids and "child" in pids, "early exit: both PIDs recorded")
    check(res.get("stopped") == "deadline" and res.get("treeStopped") is True,
          f"early exit: a descendant still running at the deadline makes it a deadline stop, never a completion "
          f"(got stopped={res.get('stopped')!r}, exitCode={res.get('exitCode')!r})")
    check(budget - 0.1 <= returned <= budget + allowance,
          f"early exit: run() kept watching until the deadline and returned within the allowance ({returned:.2f}s)")
    # the launched process exited by itself before the stop: it is held too, and only the descendant is the stop's
    check(not unheld, f"early exit: both were held by their own handles while they ran (not held: {unheld})")
    check(len(stops.at) == 1, f"early exit: the tree was stopped once ({len(stops.at)} stops)")
    check(not left, f"early exit: no process of the tree is left at the instant the stop returns (left: {left})")
    row = row_for("early-exit-tree")
    check(row.get("status") == "Cancelled" and row.get("stoppedBy") == "deadline",
          f"early exit: RunLog records Cancelled / stoppedBy deadline (got {row.get('status')!r}, "
          f"{row.get('stoppedBy')!r})")
    tlog = out / "early-exit-tree.txt"
    text = tlog.read_text(encoding="utf-8") if tlog.exists() else ""
    check(tlog.exists() and "(exit " not in text.split("\n\n", 1)[0] and "stopped at the deadline" in text,
          "early exit: the log carries the stop trailer, not the completion trailer")

    # (b') companion: the descendant finishes (exit 7) ~1 s later, well before the deadline
    pidfile = store / "early-done-pids.txt"
    budget = 20.0
    t0 = time.perf_counter()
    r = runlog.Runner("py-deadline-early-done", deadline=t0 + budget, out_dir=out)
    holder = PidHolder(pidfile)
    res = r.run([{"id": "early-exit-descendant-done", "argv": [sys.executable, str(spawner), str(pidfile), "1.0",
                                                               "7", "exit"]}], echo=False)[0]
    returned_at = time.time()
    returned = time.perf_counter() - t0
    pids = read_pids(pidfile)
    left, unheld = holder.judge(returned_at)        # by held handles; a survivor is ended through its own handle
    line = (f"early exit, descendant done in 1 s: deadline {budget:.1f}s; run() returned at {returned:.2f}s; "
            f"{holder.describe(returned_at)}; pids {pids}; result {res}")
    record("runner-early-exit-descendant-done.txt", line)
    check("parent" in pids and "child" in pids, "descendant done: both PIDs recorded")
    check(not res.get("stopped") and res.get("exitCode") == 0,
          f"descendant done: a normal completion with the LAUNCHED process's exit code 0, not the descendant's 7 "
          f"(got stopped={res.get('stopped')!r}, exitCode={res.get('exitCode')!r})")
    check(not unheld, f"descendant done: both were held by their own handles while they ran (not held: {unheld})")
    check(returned >= 0.9 and pids and not left,
          f"descendant done: run() returned only after the descendant ended ({returned:.2f}s, left at return {left})")
    tlog = out / "early-exit-descendant-done.txt"
    text = tlog.read_text(encoding="utf-8") if tlog.exists() else ""
    check("(exit 0," in text and "descendant-done" in text and "launched-done" in text,
          "descendant done: completion trailer, and output read after the whole tree ended (descendant's line present)")
    row = row_for("early-exit-descendant-done")
    check(row.get("status") == "Completed" and row.get("outcome") == "Ok",
          f"descendant done: RunLog Completed/Ok (got {row.get('status')!r}/{row.get('outcome')!r})")

    # (c) containment cannot be established: the child must not run uncontained under a deadline
    if os.name == "nt":
        marker = store / "uncontained-ran.txt"
        budget = 3.0
        wrap = _Kernel32Wrap(real_k32(), "refuse")
        runlog._kernel32 = lambda: wrap
        try:
            t0 = time.perf_counter()
            r = runlog.Runner("py-deadline-uncontained", deadline=t0 + budget, out_dir=out)
            res = r.run([{"id": "uncontained-child", "argv": [
                sys.executable, "-c", f"open(r'{marker}', 'w').write('ran'); import time; time.sleep(600)"]}],
                echo=False)[0]
            returned = time.perf_counter() - t0
        finally:
            runlog._kernel32 = real_k32
        line = f"containment refused: run() returned at {returned:.2f}s; marker exists {marker.exists()}; result {res}"
        record("runner-containment-refused.txt", line)
        check(len(wrap.calls) >= 1, "containment refused: the refusing assignment was actually called")
        check(not marker.exists(), "containment refused: the child never ran a line of its own")
        check(res.get("stopped") == "uncontained" and res.get("exitCode") is None,
              f"containment refused: the result names it 'uncontained' with no exit code (got {res.get('stopped')!r}, "
              f"{res.get('exitCode')!r})")
        row = row_for("uncontained-child")
        check(row.get("status") == "Cancelled" and row.get("stoppedBy") == "containment"
              and "containment-failed" in str(row.get("error") or ""),
              f"containment refused: RunLog records Cancelled / stoppedBy containment with a named error "
              f"(got {row.get('status')!r}, {row.get('stoppedBy')!r})")
        check(returned < budget, f"containment refused: refused at once, not at the deadline ({returned:.2f}s)")


# A separate controller process running a Runner under a deadline. `kill`: it is killed from outside by its
# PID mid-run. `raise`: Popen.wait is wrapped so the Runner's bounded wait raises once both tree PIDs exist;
# the controller then stays alive, so a tree that disappears was stopped by the Runner, not by its exit.
CONTROLLER = r'''
import os, subprocess, sys, time
scripts, mode, pidfile, spawner, store, budget, linger = sys.argv[1:8]
sys.path.insert(0, scripts)
os.environ["SKYWRIGHT_RUNLOG_DIR"] = store
import runlog

def both():
    return os.path.exists(pidfile) and {"parent", "child"} <= {l.split()[0] for l in open(pidfile).read().splitlines() if l.strip()}

if mode == "raise":
    real_wait = subprocess.Popen.wait
    state = {"raised": False}
    def wait(self, timeout=None):
        if timeout is not None and not state["raised"]:
            state["raised"] = True
            t = time.perf_counter()
            while time.perf_counter() - t < 10 and not both():
                time.sleep(0.05)
            raise RuntimeError("injected failure inside the bounded wait")
        return real_wait(self, timeout)
    subprocess.Popen.wait = wait
r = runlog.Runner("ctl-" + mode, deadline=time.perf_counter() + float(budget))
try:
    res = r.run([{"id": "ctl-tree-" + mode, "argv": [sys.executable, spawner, pidfile]}], echo=False)
    print("RETURNED", res, flush=True)
except BaseException as ex:
    print("RAISED", type(ex).__name__, ex, flush=True)
    time.sleep(float(linger))
'''


def deadline_review_checks(store: Path):
    """Review V1: the tree must not outlive the controller or an exception in the bounded wait (F1); a stop
    that cannot be confirmed must say so (F5); a stopped attempt reports no exit code of its own (F6)."""
    print("\n-- 9d  the tree dies with its controller; unconfirmed stops say so; stops carry no exit code")
    import time
    allowance = getattr(runlog, "DEADLINE_CLEANUP_S", 15.0)
    evidence = environment("SKYWRIGHT_DEADLINE_EVIDENCE_DIR")
    spawner = store / "spawner.py"
    spawner.write_text(SPAWNER, encoding="utf-8")
    early = store / "early-spawner.py"
    early.write_text(EARLY_SPAWNER, encoding="utf-8")
    controller = store / "controller.py"
    controller.write_text(CONTROLLER, encoding="utf-8")
    out = store / "deadline-out"
    scripts = str(Path(runlog.__file__).resolve().parent)

    def record(name, line):
        print("   evidence: " + line)
        if evidence:
            Path(evidence).mkdir(parents=True, exist_ok=True)
            (Path(evidence) / name).write_text(line + "\n", encoding="utf-8")

    def wait_both(pidfile, limit):
        t = time.perf_counter()
        while time.perf_counter() - t < limit:
            p = read_pids(pidfile)
            if "parent" in p and "child" in p:
                return p
            time.sleep(0.05)
        return read_pids(pidfile)

    if os.name == "nt":
        # F1a: the controller is killed by its PID mid-run; the tree must not survive it
        cstore = store / "ctl-kill-store"
        pidfile = store / "ctl-kill-pids.txt"
        budget = 8.0
        holder = PidHolder(pidfile)
        t0, m0 = time.perf_counter(), time.monotonic()
        ctl = subprocess.Popen([sys.executable, str(controller), scripts, "kill", str(pidfile), str(spawner),
                                str(cstore), str(budget), "0"], stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        pids = wait_both(pidfile, budget)
        killed_at, killed_wall = time.perf_counter() - t0, time.time()
        ctl.kill()                                       # the controller, through the Popen we launched
        ctl.wait(timeout=30)
        # by held handles, each given until deadline + allowance; a survivor is ended through its own handle
        left, unheld = holder.judge(float("inf"), wait_until=m0 + budget + allowance)
        record("runner-controller-killed.txt",
               f"controller killed at {killed_at:.2f}s; deadline {budget:.1f}s + allowance {allowance:.1f}s; "
               f"{holder.describe(killed_wall, 'the kill')}; left {left}; pids {pids}")
        check("parent" in pids and "child" in pids, "controller killed: both tree PIDs recorded before the kill")
        check(not unheld, f"controller killed: both were held by their own handles while they ran (not held: {unheld})")
        check(not left, f"controller killed: both processes of the tree ended within deadline + allowance "
                        f"({budget + allowance:.1f}s; left {left})")

        # F1b: an exception inside the bounded wait; the controller stays alive afterwards
        cstore = store / "ctl-raise-store"
        pidfile = store / "ctl-raise-pids.txt"
        budget, linger = 20.0, 6.0
        holder = PidHolder(pidfile)
        t0 = time.perf_counter()
        ctl = subprocess.Popen([sys.executable, str(controller), scripts, "raise", str(pidfile), str(spawner),
                                str(cstore), str(budget), str(linger)], stdout=subprocess.PIPE,
                               stderr=subprocess.STDOUT, text=True)
        first = ctl.stdout.readline()
        raised_at, raised_wall = time.perf_counter() - t0, time.time()
        pids = read_pids(pidfile)
        # by held handles, each given the allowance; then whether the controller was still alive when all had ended
        left, unheld = holder.judge(float("inf"), wait_until=time.monotonic() + allowance)
        ctl_alive_then = ctl.poll() is None
        try:
            rest = ctl.communicate(timeout=60)[0]
        except subprocess.TimeoutExpired:
            ctl.kill()
            rest = ctl.communicate()[0]
        rows = runlog.read_history(cstore / "history.jsonl")
        row = next((x for x in reversed(rows) if x.get("op") == "ctl-tree-raise"), {})
        record("runner-exception-in-wait.txt",
               f"controller said {first.strip()!r} at {raised_at:.2f}s; {holder.describe(raised_wall, 'the raise')}; "
               f"left {left} (controller still alive then: {ctl_alive_then}); "
               f"pids {pids}; RunLog status {row.get('status')!r} treeStopped {row.get('treeStopped')!r} "
               f"error {str(row.get('error'))[:200]!r}")
        check(first.startswith("RAISED RuntimeError"), "exception in wait: the injected failure really propagated")
        check("parent" in pids and "child" in pids, "exception in wait: both tree PIDs recorded")
        check(not unheld, f"exception in wait: both were held by their own handles while they ran (not held: {unheld})")
        check(not left and ctl_alive_then is True,
              "exception in wait: the Runner stopped the tree before re-raising (gone while the controller lives)")
        check(row.get("status") not in (None, "Completed") and row.get("treeStopped") is True,
              f"exception in wait: the attempt is not Completed and records the tree as stopped "
              f"(got {row.get('status')!r}, treeStopped {row.get('treeStopped')!r})")

        # F5: a member that keeps being reported after termination -> NOT confirmed, never a clean stop
        pidfile = store / "unconfirmed-pids.txt"
        real_active = runlog._ProcessTree._job_active
        runlog._ProcessTree._job_active = lambda self: max(1, real_active(self) or 0)
        holder = PidHolder(pidfile)
        try:
            t0 = time.perf_counter()
            r = runlog.Runner("py-deadline-unconfirmed", deadline=t0 + 2.0, cleanup_seconds=2.0, out_dir=out)
            res = r.run([{"id": "unconfirmed-tree", "argv": [sys.executable, str(spawner), str(pidfile)]}],
                        echo=False)[0]
            returned = time.perf_counter() - t0
        finally:
            runlog._ProcessTree._job_active = real_active
        pids = read_pids(pidfile)
        row = next((x for x in reversed(history()) if x.get("op") == "unconfirmed-tree"), {})
        tlog = out / "unconfirmed-tree.txt"
        text = tlog.read_text(encoding="utf-8") if tlog.exists() else ""
        record("runner-unconfirmed-stop.txt", f"returned at {returned:.2f}s; result {res}; RunLog treeStopped "
                                              f"{row.get('treeStopped')!r} error {str(row.get('error'))[:160]!r}")
        check(res.get("stopped") == "deadline" and res.get("treeStopped") is False,
              f"unconfirmed stop: the result says treeStopped False (got {res.get('treeStopped')!r})")
        check("NOT confirmed gone" in text and "terminated and confirmed gone" not in text,
              "unconfirmed stop: the log trailer says NOT confirmed gone")
        check(row.get("treeStopped") is False and "NOT confirmed" in str(row.get("error") or ""),
              "unconfirmed stop: RunLog records treeStopped False with NOT confirmed in the error")
        check(returned <= 2.0 + 2.0 + 1.0, f"unconfirmed stop: gave up after the cleanup allowance ({returned:.2f}s)")
        time.sleep(0.3)
        none_left(holder, "unconfirmed stop")

    # F6: a stopped attempt has no exit code of its own; the launched process's own code, if it exited itself
    pidfile = store / "exitcode-slow-pids.txt"
    holder = PidHolder(pidfile)
    t0 = time.perf_counter()
    res = runlog.Runner("py-deadline-exit-slow", deadline=t0 + 2.0, out_dir=out).run(
        [{"id": "exitcode-slow", "argv": [sys.executable, str(spawner), str(pidfile)]}], echo=False)[0]
    row = next((x for x in reversed(history()) if x.get("op") == "exitcode-slow"), {})
    record("runner-exitcode-slow.txt", f"result {res}; RunLog exitCode {row.get('exitCode')!r} launchedExitCode "
                                       f"{row.get('launchedExitCode', 'absent')!r}")
    check(res.get("stopped") == "deadline" and res.get("exitCode") is None and "launchedExitCode" in res
          and res.get("launchedExitCode") is None,
          f"exit code, stopped while running: exitCode None and launchedExitCode None (got {res.get('exitCode')!r}, "
          f"{res.get('launchedExitCode', 'absent')!r})")
    check(row.get("exitCode") is None and "launchedExitCode" in row and row.get("launchedExitCode") is None,
          f"exit code, stopped while running: RunLog exitCode None, launchedExitCode None (got {row.get('exitCode')!r})")
    none_left(holder, "exit code, stopped while running")
    pidfile = store / "exitcode-early-pids.txt"
    holder = PidHolder(pidfile)
    t0 = time.perf_counter()
    res = runlog.Runner("py-deadline-exit-early", deadline=t0 + 2.0, out_dir=out).run(
        [{"id": "exitcode-early", "argv": [sys.executable, str(early), str(pidfile), "600", "0", "exit"]}],
        echo=False)[0]
    row = next((x for x in reversed(history()) if x.get("op") == "exitcode-early"), {})
    record("runner-exitcode-early.txt", f"result {res}; RunLog exitCode {row.get('exitCode')!r} launchedExitCode "
                                        f"{row.get('launchedExitCode', 'absent')!r}")
    check(res.get("stopped") == "deadline" and res.get("exitCode") is None and res.get("launchedExitCode") == 0,
          f"exit code, launched process exited 0 but its tree was stopped: exitCode None, launchedExitCode 0 "
          f"(got {res.get('exitCode')!r}, {res.get('launchedExitCode', 'absent')!r})")
    check(row.get("exitCode") is None and row.get("launchedExitCode") == 0,
          f"exit code, early exit: RunLog exitCode None, launchedExitCode 0 (got {row.get('exitCode')!r}, "
          f"{row.get('launchedExitCode', 'absent')!r})")
    none_left(holder, "exit code, early exit")


def main():
    store = Path(tempfile.mkdtemp(prefix="hc-runlog-pytest-"))
    caller_store = os.environ.get("SKYWRIGHT_RUNLOG_DIR")
    os.environ["SKYWRIGHT_RUNLOG_DIR"] = str(store)
    try:
        print("=" * 64)
        print(" python run-log adapter")
        print("=" * 64)

        # ---- 1  lifecycle -------------------------------------------------------
        print("\n-- 1  lifecycle: status and outcome are different questions")
        clock = runlog.FakeClock()
        with runlog.Run("py-ok", clock=clock) as r:
            clock.advance(3)
            r.tally(ok=1)
        with runlog.Run("py-refused", clock=clock) as r:
            clock.advance(1)
            r.refuse("you did not tell me where the game is", exit_code=2)

        threw = False
        try:
            with runlog.Run("py-raised", clock=clock):
                clock.advance(1)
                raise ValueError("deliberate")
        except ValueError:
            threw = True

        h = history()
        ok = [x for x in h if x["op"] == "py-ok"][0]
        ref = [x for x in h if x["op"] == "py-refused"][0]
        raised = [x for x in h if x["op"] == "py-raised"][0]
        check(ok["status"] == "Completed" and ok["outcome"] == "Ok", "a clean run is completed/ok")
        check(ref["status"] == "Completed" and ref["outcome"] == "Refused" and ref["exitCode"] == 2,
              "a refusal is completed/refused with its exit code")
        check(raised["status"] == "Failed" and "ValueError" in raised["error"],
              "an exception is recorded as failed, with its type")
        check(threw, "...and the exception still reaches the caller — the context manager never swallows it")

        # ---- 2  counts ----------------------------------------------------------
        print("\n-- 2  counts: unknown totals, and processed work is not successful work")
        with runlog.Run("py-counts", stage_source="counted", clock=clock) as r:
            r.stage("unknown", total=None, unit="cells")
            r.advance()
            check(r.record["stages"][-1]["total"] is None, "an unknown total stays None, never 0")
            r.stage("known", total=12, unit="tests")
            r.progress(12)
            r.tally(ok=9, inconclusive=3)
            clock.advance(2)
        c = [x for x in history() if x["op"] == "py-counts"][0]
        check(c["counts"]["ok"] == 9 and c["counts"]["inconclusive"] == 3,
              "12 processed with 9 ok and 3 inconclusive stays distinguishable from twelve passes")

        with runlog.Run("py-revise", stage_source="counted", clock=clock) as r:
            r.stage("sweep", total=100, unit="cells")
            r.progress(100)
            r.revise_total(160, "discovered 60 more cells")
            check(r.record["stages"][-1]["revision"] == "discovered 60 more cells",
                  "a revised total carries its reason")

        # ---- 3  time ------------------------------------------------------------
        print("\n-- 3  time: a pause is wait, never active; a clock change moves nothing")
        with runlog.Run("py-time", clock=clock) as r:
            clock.advance(10)
            r.pause("waiting for consent")
            clock.advance(30)
            r.resume()
            clock.advance(5)
        t = [x for x in history() if x["op"] == "py-time"][0]
        check(abs(t["wallSeconds"] - 45) < 0.01, "wall time includes the pause (45s)")
        check(abs(t["waitSeconds"] - 30) < 0.01, "the pause is counted as wait (30s)")
        check(abs(t["activeSeconds"] - 15) < 0.01, "active time excludes it (15s)")

        with runlog.Run("py-skew", clock=clock) as r:
            clock.advance(4)
            clock.skew_wall_clock(-3600)
            clock.advance(4)
        s = [x for x in history() if x["op"] == "py-skew"][0]
        check(abs(s["wallSeconds"] - 8) < 0.01, "a wall-clock change does not alter a measured duration")

        # ---- 4  liveness --------------------------------------------------------
        print("\n-- 4  liveness: a heartbeat is not work")
        with runlog.Run("py-liveness", stage_source="counted", clock=clock) as r:
            r.stage("work", total=10)
            clock.advance(1)
            r.advance()
            progress_at = r.record["lastProgressUtc"]
            processed_at = r.record["counts"]["processed"]
            clock.advance(120)
            r.liveness("still waiting")
            check(r.record["counts"]["processed"] == processed_at,
                  "a heartbeat does not increment processed work")
            check(r.record["lastProgressUtc"] == progress_at,
                  "...and does not refresh last-real-progress")
            check(r.record["lastLivenessUtc"] > progress_at, "...while liveness itself moves forward")

        # ---- 5  features --------------------------------------------------------
        print("\n-- 5  features: a bad size is refused by name, not stored")
        with runlog.Run("py-features", clock=clock) as r:
            r.feature("plugins", 120, "plugins")
            r.feature("bad", float("nan"), "items")
            r.feature("negative", -3, "items")
            check("plugins" in r.record["features"], "a valid size is recorded")
            check("bad" not in r.record["features"] and "negative" not in r.record["features"],
                  "NaN and a negative size are refused")
            check(any("refused" in n for n in r.record["notes"]),
                  "...and the refusal is noted rather than silent")

        # ---- 6  serialization ---------------------------------------------------
        print("\n-- 6  serialization refuses what it cannot round-trip")
        fail, _ = runlog._dumps({"x": float("nan")})
        check(fail is not None and "serialize" in fail,
              "a non-finite number is refused with a reason, not written as invalid JSON")

        # ---- 7  degraded --------------------------------------------------------
        print("\n-- 7  a broken store degrades visibly and harmlessly")
        blocked = store / "blocked"
        blocked.mkdir()
        (blocked / "events").write_text("not a directory", encoding="utf-8")
        os.environ["SKYWRIGHT_RUNLOG_DIR"] = str(blocked)
        with runlog.Run("py-degraded", clock=clock) as r:
            r.stage("work", total=3)
            r.advance()
            degraded = r.record["runlogDegraded"]
        check(degraded, "the record says the store was unavailable")
        os.environ["SKYWRIGHT_RUNLOG_DIR"] = str(store)

        # ---- 8  concurrency -----------------------------------------------------
        print("\n-- 8  concurrent writers, intact lines")
        before = len(history())
        threads = []
        for i in range(16):
            def work(n=i):
                with runlog.Run(f"py-parallel-{n % 4}") as r:
                    r.tally(ok=1)
            t = threading.Thread(target=work)
            threads.append(t)
            t.start()
        for t in threads:
            t.join()
        raw = (store / "history.jsonl").read_text(encoding="utf-8").strip().split("\n")
        parsed = 0
        for line in raw:
            try:
                json.loads(line)
                parsed += 1
            except ValueError:
                pass
        check(len(history()) - before == 16, "all 16 concurrent writers landed")
        check(parsed == len(raw), "...with every line intact — none split or interleaved")

        # ---- 9  runner ----------------------------------------------------------
        print("\n-- 9  the shared runner: real exit codes, retries as attempts")
        runner = runlog.Runner("py-runner", out_dir=store / "out")
        results = runner.run([
            {"id": "child-ok", "argv": [sys.executable, "-c", "print('hello')"]},
            {"id": "child-fail", "argv": [sys.executable, "-c", "import sys; sys.exit(3)"]},
        ], echo=False)
        check(results[0]["exitCode"] == 0 and results[1]["exitCode"] == 3,
              "each child's REAL exit code comes back to the caller")
        kids = {x["op"]: x for x in history() if x.get("mode") == "child"}
        check(kids["child-fail"]["outcome"] == "Refused",
              "a non-zero child is a refusal, not a crash the run never had")
        check(kids["child-ok"]["parentRunId"] is not None, "children are attributed to their parent")

        retry_runner = runlog.Runner("py-retry", retries=1)
        retry_runner.run([{"id": "always-fails", "logicalId": "job-9",
                           "argv": [sys.executable, "-c", "import sys; sys.exit(1)"]}], echo=False)
        attempts = [x for x in history() if x.get("logicalId") == "job-9"]
        check(len(attempts) == 2, "a retry is a second ATTEMPT of one logical job")
        check(sum(1 for a in attempts if a["counts"]["ok"] > 0) == 0,
              "...and two failures are never two successes")

        # ---- 9b  runner deadline ------------------------------------------------
        deadline_checks(store)
        deadline_tree_gap_checks(store)
        deadline_review_checks(store)
        process_exit_confirmation_checks()
        real_tree_stop_checks(store)
        monitored_tail_checks(store)
        held_handles_bounded_checks()

        # ---- 9c monitored runner RED ------------------------------------------
        monitored_runner_red_checks(store)
        pid_publish_checks(store)

        # ---- 10  estimator bridge ----------------------------------------------
        print("\n-- 10  the estimator is never reimplemented here")
        est = runlog.estimate("py-ok")
        check(est["basis"] == "learning" and est.get("seconds") is None
              and any("no estimate" in l for l in est["limitations"]),
              "it makes no number and says the C# estimator is the one — it does not invent a second model")

        # ---- 11  cross-language identity ---------------------------------------
        # The identity is what makes the comparability key, so a mismatch means a Python run is
        # invisible to the C# estimator. That happened for real (a machine-name case difference).
        # The same known answers are asserted on the C# side (RunStoreLocationTests).
        print("\n-- 11  the adapters agree on the host identity (known answers shared with the C# tests)")
        h = {"machine": "0123456789", "os": "windows", "cores": 8}
        check(runlog._compat_key("x", None, 1, h, {}) == "74079f5a61e7"
              and runlog._compat_key("viewprobe", "scan", 1, h, {"concurrency": 2, "storage": "ssd"}) == "4ebf8a988702",
              "the comparability key matches the C# known answers")
        check(runlog._short("skywright-runlog/examplehost", 10) == "9ecd770381"
              and runlog.opaque_id("C:/Some/Instance") == "e600095354",
              "...as do the machine-id and input-id hashes")
        check(runlog._host()["machine"] == runlog._short("skywright-runlog/" + (platform.node() or "unknown").strip().lower(), 10),
              "...and this machine's id is the lower-cased name's hash, as RunPaths.Host makes it")

        print()
        if FAILURES:
            print(f"================ {len(FAILURES)} CHECK(S) FAILED ================")
            for f in FAILURES:
                print("   - " + f)
            return 1
        print("================ PYTHON ADAPTER PASS ================")
        return 0
    finally:
        if caller_store is None:
            os.environ.pop("SKYWRIGHT_RUNLOG_DIR", None)
        else:
            os.environ["SKYWRIGHT_RUNLOG_DIR"] = caller_store
        shutil.rmtree(store, ignore_errors=True)


if __name__ == "__main__":
    sys.exit(main())

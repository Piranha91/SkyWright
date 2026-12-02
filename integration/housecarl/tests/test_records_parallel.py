"""Known answers for reading a capture's arms side by side: what arms share, how many run, and what a failure leaves.

    python test_records_parallel.py [PREFIX]     KEEP_HARNESS names the _geometry-harness copy under test.

Real evalrecords capture processes and a real Runner, with a stand-in reader; memory
readings are injected through a file. The slot cases use the real idle_lock on a private runs root, from KEEP_IDLE_LOCK or
the repository's _claude/tools, and say so when it isn't there. No game, no lab, no houseCARL server.
RECORDS_PARALLEL_PLANT_11B=survivor plants a real surviving process as one more reader in case 11b, which must go red.
RECORDS_PARALLEL_PLANT_11=survivor does the same in case 11.
"""
import ctypes
import json
import os
import shutil
import subprocess
import sys
import tempfile
import threading
import time
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.dont_write_bytecode = True
sys.path.insert(0, str(HERE.parent))  # the module's folder
import skywright_paths as SW  # noqa: E402  where SkyWright's checkout is
HARNESS = Path(os.environ.get("KEEP_HARNESS") or SW.HARNESS).resolve()   # SkyWright's tools: evalrun.py and its suite
sys.path[:0] = [str(HERE), str(HARNESS), str(HARNESS.parent / "scripts")]
import test_records_keep_work as K  # noqa: E402

T = K.T
FAKE = K.FAKE
ER = str(SW.MODULE / "evalrecords.py")
PLENTY = {"availMB": 60000, "commitMB": 80000, "totalMB": 64000}
ARMS = ["baseline", "candidate-01", "candidate-02", "candidate-03"]
HAS_WORKERS = "--workers" in subprocess.run([sys.executable, ER, "capture", "--help"], capture_output=True, text=True).stdout
print(f"capture takes --workers: {HAS_WORKERS}", flush=True)


class Lab(K.Lab):
    def __init__(self, tmp: Path, arms=None):
        self.arm_ids = list(arms or ARMS)
        super().__init__(tmp)
        self.events = tmp / "events"
        self.events.mkdir()
        self.mem = tmp / "memory.json"
        self.set_memory(**PLENTY)
        self.runlog = tmp / "runlog"

    def write_plan(self, order=None):
        req = {"plugins": [{"name": p, "path": str(self.data / p), "sha256": K.sha(self.data / p)} for p in self.plugins],
               "providers": [{"name": "M1", "kind": "mod"}], "overlays": [], "population": "load-time"}
        arms = [{"armId": a, "kind": "baseline" if a == "baseline" else "candidate", "plugins": list(self.plugins), "mods": ["M1"], "candidateFile": f"{a}.json",
                 "candidateSha256": "c" * 64, "requested": req} for a in self.arm_ids]
        plan = {"planId": "p" * 12, "arms": arms,
                "checks": [{"checkId": c, "adapter": {"kind": "mcp-only"}, "arms": [{"armId": a, "status": "mcp-only"} for a in self.arm_ids]} for c in K.CHECKS]}
        (self.run_dir / "plan.json").write_text(json.dumps(plan), encoding="utf-8")

    def set_memory(self, **d):
        tmp = self.mem.with_suffix(".tmp")
        tmp.write_text(json.dumps(d), encoding="utf-8")
        os.replace(tmp, self.mem)

    def env(self, script=None, **more):
        e = dict(os.environ, FAKE_CAPTURE_DIR=str(self.events), FAKE_CAPTURE_SCRIPT=json.dumps(script or {}), EVALRECORDS_MEMORY_FILE=str(self.mem),
                 SKYWRIGHT_RUNLOG_DIR=str(self.runlog), PYTHONIOENCODING="utf-8")
        e.update(more)
        return e

    def argv(self, workers=None, deadline=None, reader_data=True):
        self.n += 1
        self.out = getattr(self, "fixed_out", None) or self.t / f"out-{self.n}"
        args = [sys.executable, ER, "capture", "--run", str(self.run_dir), "--baseline-from", str(self.t / "prep.json"),
                "--reader-cmd", f'"{sys.executable}" "{FAKE}"', "--data", str(self.data), "--mods", str(self.mods),
                "--overwrite", str(self.overwrite), "--profile-dir", str(self.profile), "--out", str(self.out), "--checkpoints", str(self.t / "ckpt")]
        if reader_data:
            args += ["--reader-data", str(self.t / "reader-data")]
        if deadline:
            args += ["--arm-deadline-min", str(deadline)]
        # the capture of today has no such option: it then runs its one way, and each case fails on its own assertion
        if workers is not None and HAS_WORKERS:
            args += ["--workers", str(workers)]
        return args

    def capture(self, workers=None, script=None, deadline=None, **more):
        p = subprocess.run(self.argv(workers, deadline), capture_output=True, text=True, encoding="utf-8", errors="replace", env=self.env(script, **more))
        self.last = p
        return p

    def popen(self, workers=None, script=None, **more):
        return subprocess.Popen(self.argv(workers), stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, env=self.env(script, **more))

    def event_rows(self):
        rows = []
        for f in self.events.glob("*.jsonl"):
            rows += [json.loads(x) for x in f.read_text(encoding="utf-8").splitlines() if x.strip()]
        return sorted(rows, key=lambda r: r["t"])

    def starts(self, arm=None):
        return [r for r in self.event_rows() if r["event"] == "start" and (arm is None or r["arm"] == arm)]

    def wait_starts(self, n, seconds=30, keep_alive=True) -> bool:
        end = time.time() + seconds
        while time.time() < end:
            if len(self.starts()) >= n:
                return True
            time.sleep(0.1)
        return False

    def most_at_once(self):
        most = now = 0
        for r in self.event_rows():
            now += {"start": 1, "end": -1}.get(r["event"], 0)
            most = max(most, now)
        return most

    def summary(self):
        f = self.out / "capture-summary.json"
        return json.loads(f.read_text(encoding="utf-8")) if f.is_file() else {}

    def record(self):
        f = self.out / "capture-workers.json"
        return json.loads(f.read_text(encoding="utf-8")) if f.is_file() else {}

    def attempts(self, arm):
        return [a.get("outcome") for a in ((self.record().get("arms") or {}).get(arm) or {}).get("attempts", [])]

    def checkpoint(self, arm):
        return (self.t / "ckpt" / arm / "checkpoint.json").is_file()

    def session_files(self, arm):
        return list((self.t / "ckpt" / arm).glob(f"*/sessions/{arm}/*"))


def idle_lock():
    named = os.environ.get("KEEP_IDLE_LOCK")
    f = Path(named) if named else HARNESS.parent / "_claude" / "tools" / "idle_lock.py"
    return f if f.is_file() else None


# ---------------------------------------------------------------- one worker

def case_01_one_worker_reads_in_this_process(tmp):
    lab = Lab(tmp / "a", arms=ARMS[:2])
    p = lab.popen(workers=1)
    pid = p.pid
    p.wait(timeout=120)
    T.check(p.returncode == 0, f"01: the capture finished, exit {p.returncode}")
    T.expect(sorted({r["ppid"] for r in lab.starts()}), [pid], "01: every reader is a child of the capture itself, so no worker process stands between")
    T.check(not (lab.out / "workers").exists(), "01: one worker leaves no workers folder")
    for arm in ARMS[:2]:
        sent = [r["method"] for r in lab.event_rows() if r["event"] == "request" and r["arm"] == arm]
        kept = [json.loads(x)["method"] for f in (lab.t / "ckpt" / arm).glob(f"*/sessions/{arm}/request.jsonl") for x in f.read_text(encoding="utf-8").splitlines()]
        T.expect(kept, sent, f"01: {arm}'s transcript holds what its reader was sent, in order")


# ---------------------------------------------------------------- what arms must not share

def case_02_each_reader_has_its_own_view_and_data_folder(tmp):
    lab = Lab(tmp / "a")
    lab.capture(workers=3)
    T.check(lab.last.returncode == 0, f"02: the capture finished, exit {lab.last.returncode}")
    rows = lab.starts()
    T.expect(sorted(Path(r["profile"]).name for r in rows), sorted(ARMS), "02: each reader's view is its own arm's")
    T.expect(sorted(Path(r["dataDir"] or "").name for r in rows), sorted(ARMS), "02: each reader has its own data folder")
    T.check(len({r["profile"] for r in rows}) == 4 and len({r["dataDir"] for r in rows}) == 4, "02: no two readers share a folder")
    T.expect(sorted({str(Path(r["profile"]).parent.parent) for r in rows}), [str(lab.out)], "02: the views stay where one worker puts them")


def case_03_each_arm_holds_its_own_evidence(tmp):
    lab = Lab(tmp / "a")
    lab.capture(workers=3)
    s = lab.summary()
    for arm in ARMS:
        req = list((lab.t / "ckpt" / arm).glob(f"*/sessions/{arm}/request.jsonl"))
        T.check(len(req) == 1, f"03: {arm} has one request transcript")
        if req:
            first = json.loads(req[0].read_text(encoding="utf-8").splitlines()[0])
            T.expect(first["params"]["clientInfo"]["name"], f"evalrun:{'p' * 12}:{arm}", f"03: {arm}'s transcript carries its own token")
        for doc in (s.get(arm) or {}).get("imports", []):
            d = json.loads(Path(doc).read_text(encoding="utf-8"))
            T.expect(d["armId"], arm, f"03: {arm}'s import names it")
            T.check(all(arm in o["path"] for o in d["outputs"] if o["role"] != "rows"), f"03: {arm}'s import rests on its own transcript")
    T.check(len(lab.starts()) == 4, f"03: one reader per arm, got {len(lab.starts())}")


def case_04_the_summary_keeps_plan_order(tmp):
    lab = Lab(tmp / "a", arms=ARMS[:3])
    # the first arm in the plan is slowest, and the capture is asked to read them together
    lab.capture(workers=3, script={"baseline": {"delay": 4}, "candidate-01": {"delay": 2}})
    ends = [r["arm"] for r in lab.event_rows() if r["event"] == "end"]
    T.expect(ends and ends[-1], "baseline", "04: the slowest arm, first in the plan, ended last")
    T.expect(list(lab.summary()), ARMS[:3], "04: the summary is in plan order whatever order arms finished")
    T.check(all("imports" in v for v in lab.summary().values()), "04: every arm has its imports")


def case_05_arms_really_overlap(tmp):
    check_overlap(tmp)


def case_05b_slow_reader_start_still_proves_overlap(tmp):
    check_overlap(tmp, initialize_delay=4)


def check_overlap(tmp, initialize_delay=0):
    lab = Lab(tmp / "a")
    script = {a: {"waitForReaders": 3} for a in ARMS}
    script["candidate-02"]["initializeDelay"] = initialize_delay
    p = lab.capture(workers=3, script=script)
    T.check(p.returncode == 0, f"05: capture finished, exit {p.returncode}: {p.stderr[-200:]}")
    T.expect(lab.most_at_once(), 3, "05: three readers ran at once, no more")
    T.expect(lab.record().get("workers"), 3, "05: the record says three")
    T.check(all(a.get("reader", {}).get("pid") or a.get("reader") == {} for arm in ARMS for a in lab.record().get("arms", {}).get(arm, {}).get("attempts", [])), "05: attempts name their reader")
    rec = lab.record().get("arms", {})
    T.expect(sorted(rec), sorted(ARMS), "05: every arm is in the record")
    for arm in ARMS:
        pids = [a["reader"].get("pid") for a in rec.get(arm, {}).get("attempts", []) if a.get("reader")]
        T.expect(pids, [r["pid"] for r in lab.starts(arm)], f"05: {arm}'s record names the reader that answered it")


# ---------------------------------------------------------------- failure

def case_06_a_reader_that_dies_beside_others_reads_again_alone(tmp):
    lab = Lab(tmp / "a")
    p = lab.capture(workers=3, script={"candidate-01": {"exitOnce": True, "delay": 1}, "baseline": {"delay": 3}})
    T.check(p.returncode == 0, f"06: the capture ends clean once the arm reads alone, exit {p.returncode}: {p.stdout[-300:]}")
    T.expect(lab.attempts("candidate-01"), ["refused-beside-others", "finished"], "06: one failed attempt beside others, then one alone")
    T.expect(lab.attempts("baseline"), ["finished"], "06: the arm beside it is not disturbed")
    T.check(all(lab.checkpoint(a) for a in ARMS), "06: every arm ends with a checkpoint")
    T.check("imports" in lab.summary().get("candidate-01", {}), "06: only the second attempt's answer stands")


def case_07_a_refusal_cured_alone_stays_visible(tmp):
    lab = Lab(tmp / "a", arms=ARMS[:2])
    p = lab.capture(workers=2, script={"candidate-01": {"refuseBeside": 4}, "baseline": {"delay": 3}})
    T.check(p.returncode == 0, f"07: the capture ends clean once the arm reads alone, exit {p.returncode}: {p.stdout[-300:]}")
    T.check("refused" not in lab.summary().get("candidate-01", {"refused": "absent"}), "07: the arm's final answer is the one read alone")
    cap = json.loads((lab.out / "capture-workers.json").read_text(encoding="utf-8")) if (lab.out / "capture-workers.json").is_file() else {}
    T.check("candidate-01" in (cap.get("curedAlone") or {}), "07: capture-workers.json names the arm a retry cured")


def case_06b_a_capture_process_that_dies_is_named_and_read_again(tmp):
    lab = Lab(tmp / "a", arms=ARMS[:3])
    p = lab.capture(workers=3, script={"candidate-01": {"killParentOnce": True}, "baseline": {"delay": 3}})
    T.check(p.returncode == 0, f"06b: the capture ends clean, exit {p.returncode}: {p.stdout[-300:]}")
    T.expect(lab.attempts("candidate-01"), ["refused-beside-others", "finished"], "06b: the dead process counts as one failed attempt")
    rec = (lab.record().get("arms") or {}).get("candidate-01", {}).get("attempts", [{}])
    T.check("no result" in str(rec[0].get("reason")), f"06b: its reason says it left no result, got {rec[0].get('reason')}")


def case_08_an_arm_refused_alone_too_is_refused(tmp):
    lab = Lab(tmp / "a", arms=ARMS[:3])
    p = lab.capture(workers=3, script={"candidate-01": {"refuse": True}, "baseline": {"delay": 2}})
    T.expect(p.returncode, 2, "08: a refused arm makes the capture's exit 2")
    v = lab.summary().get("candidate-01", {})
    T.check("refused" in v and "imports" not in v, f"08: the summary says refused and no imports, got {v}")
    T.check(not lab.checkpoint("candidate-01"), "08: no checkpoint for an arm that did not finish")
    T.check(lab.checkpoint("baseline") and lab.checkpoint("candidate-02"), "08: the others finish and are kept")
    T.expect(lab.attempts("candidate-01"), ["refused-beside-others", "refused"], "08: tried beside others, then alone, and no more")


def case_09_a_deadline_is_named_and_not_retried(tmp):
    check_deadline_overlap(tmp)


def case_09b_a_slow_reader_still_overlaps_the_deadline_arm(tmp):
    # Stagger starts without consuming most of the unchanged six-second deadline.
    check_deadline_overlap(tmp, initialize_delay=1)


def check_deadline_overlap(tmp, initialize_delay=0):
    lab = Lab(tmp / "a", arms=ARMS[:3])
    # Hold the successful readers until all three have recorded their starts.
    # A fixed sleep lets a loaded machine finish one reader before another starts.
    script = {a: {"waitForReaders": 3} for a in lab.arm_ids}
    script["candidate-01"]["hang"] = True
    script["candidate-02"]["initializeDelay"] = initialize_delay
    p = lab.capture(workers=3, script=script, deadline=0.1)
    T.expect(p.returncode, 2, "09: the deadline makes the capture's exit 2")
    v = lab.summary().get("candidate-01", {})
    T.check("deadline" in str(v.get("refused")), f"09: the arm is refused at its deadline, got {v}")
    T.check(all("refused" not in lab.summary().get(a, {}) for a in ("baseline", "candidate-02")), "09: only that arm is refused")
    T.expect(len(lab.starts("candidate-01")), 1, "09: a deadline is not retried")
    T.check(lab.checkpoint("baseline") and lab.checkpoint("candidate-02"), "09: finished arms are kept")
    T.check(not lab.checkpoint("candidate-01"), "09: the stopped arm has no checkpoint")
    attempts = {a: lab.record().get("arms", {}).get(a, {}).get("attempts", []) for a in lab.arm_ids}
    one_each = all(len(rows) == 1 for rows in attempts.values())
    T.check(one_each, f"09: every worker has one recorded attempt, got {attempts}")
    if not one_each:
        return
    workers = {a: (rows[0].get("startedEpoch"), rows[0].get("endedEpoch")) for a, rows in attempts.items()}
    complete_workers = all(isinstance(start, (int, float)) and isinstance(end, (int, float)) and start < end
                           for start, end in workers.values())
    T.check(complete_workers, f"09: worker intervals have recorded starts and ends, got {workers}")

    # A killed reader need not emit 'end'; counting its unmatched 'start' can
    # report overlap with a later reader. Use complete intervals, and prove real
    # reader execution as well as worker lifetime (which includes startup).
    readers = {}
    rows = lab.event_rows()
    for arm in ("baseline", "candidate-02"):
        starts = [r for r in rows if r["arm"] == arm and r["event"] == "start"]
        ends = [r for r in rows if r["arm"] == arm and r["event"] == "end"]
        complete = len(starts) == len(ends) == 1 and starts[0]["pid"] == ends[0]["pid"] and starts[0]["t"] < ends[0]["t"]
        T.check(complete, f"09: {arm} has one complete reader interval, got {starts}, {ends}")
        if complete:
            readers[arm] = (starts[0]["t"], ends[0]["t"])
    print(f"   09 intervals: {json.dumps({'workers': workers, 'readers': readers}, sort_keys=True)}", flush=True)
    if complete_workers and len(readers) == 2:
        worker_overlap = max(start for start, _ in workers.values()) < min(end for _, end in workers.values())
        reader_overlap = max(start for start, _ in readers.values()) < min(end for _, end in readers.values())
        T.check(worker_overlap and reader_overlap, "09: recorded worker and successful-reader intervals overlap")


def case_10_a_reader_gone_between_calls_is_still_the_deadline(tmp):
    import evalrecords as er
    s = er.Session(f'"{sys.executable}" "{FAKE}"', {}, "evalrun:p:baseline", deadline_s=60)
    s.timer.cancel()
    s.timed_out = True
    s.p.kill()
    s.p.wait()
    got = None
    try:
        s.call("tools/call", {"name": "x", "arguments": {}})
    except BaseException as ex:
        got = ex
    T.check(isinstance(got, er.Refusal) and "deadline" in str(got), f"10: a write to a stopped reader is the deadline's refusal, got {type(got).__name__}: {got}")


def case_11_a_stop_from_outside_ends_the_whole_tree_and_keeps_finished_work(tmp):
    from runlog import Runner
    lab = Lab(tmp / "a")
    argv = lab.argv(workers=3)
    env = lab.env({"candidate-03": {"hang": True}})
    end = time.perf_counter() + 12
    job = {"id": "outer", "argv": argv, "env": {k: env[k] for k in ("FAKE_CAPTURE_DIR", "FAKE_CAPTURE_SCRIPT", "EVALRECORDS_MEMORY_FILE", "SKYWRIGHT_RUNLOG_DIR")}}
    # Each reader is held by an identity-bound handle taken as its start event appears, so while it runs and BEFORE the
    # stop from outside; one that cannot be bound (gone already, or its number now another process's) counts as gone.
    watched, seen, running, planted = [], set(), threading.Event(), []
    plant = os.environ.get("RECORDS_PARALLEL_PLANT_11") == "survivor"

    def bind():
        while not running.is_set() and time.perf_counter() < end - 0.3:
            try:
                rows = lab.starts()
            except (OSError, ValueError):  # a start line being written: read again
                rows = []
            if plant and rows and not planted:
                # The planted arm: a real process outside the capture's tree, named as one more reader exactly as a
                # reader names itself; it survives the stop, and the case must go red on it by its own assertion.
                planted.append(subprocess.Popen([sys.executable, "-c", "import time; time.sleep(60)"]))
                time.sleep(0.5)
                (lab.events / f"planted-{planted[0].pid}.jsonl").write_text(
                    json.dumps({"event": "start", "t": time.time(), "arm": "planted-survivor", "pid": planted[0].pid}) + "\n", encoding="utf-8")
                print(f"   PLANTED: a survivor outside the capture's tree, pid {planted[0].pid}", flush=True)
                continue
            for r in rows:
                if (r["pid"], r["t"]) not in seen:
                    seen.add((r["pid"], r["t"]))
                    watched.extend(watch_readers([r]))
            time.sleep(0.1)

    binder = threading.Thread(target=bind, daemon=True)
    binder.start()
    try:
        res = Runner("outer-stop", deadline=end).run([job], echo=False)[0]
    finally:
        stopped, stopped_mono = time.time(), time.monotonic()
        running.set()
        binder.join()
    T.expect(res.get("stopped"), "deadline", "11: the outer stop reached its deadline with the hung arm still reading")
    T.check(res.get("treeStopped") is True, "11: the whole tree is confirmed gone")
    unbound = [r for r in lab.starts() if (r["pid"], r["t"]) not in seen]
    # Measured: the hung reader was still running at the instant the stop returned in 2 of 10 runs beside a build, exiting
    # -0.004 s and +0.003 s around it: the stop confirms by the job's active-process count reaching zero, and Windows signals
    # the process object a few ms later. The 1.0 s bound below is INTERIM, not the stop's contract: a caller acts the
    # moment the stop returns (evalpipeline release_stopped_lock), so the stop is to confirm exit by the processes' own
    # handles in its own lane, and then this bound returns to zero.
    left = survivors_at(watched, stopped_mono + 1.0)
    for w in watched:
        if w.handle is not None or w.exited:
            print(f"   11: {w.arm} pid {w.pid} exit offset from the stop's return: "
                  + (f"{w.exited - stopped:+.3f} s" if w.exited and w not in left else "none, alive at 1.0 s"), flush=True)
    if left or any(w.why for w in watched) or unbound:
        print(f"   11: the stop returned at {stopped:.3f}; each reader by its identity:", flush=True)
        for w in watched:
            fate = (w.late() if w in left
                    else f"exited at {w.exited:.3f} ({w.exited - stopped:+.3f} s from the stop's return)" if w.exited
                    else f"counted gone: {w.why}" if w.why else "exit time unread")
            print(f"     {w.arm} pid {w.pid} created {w.created} start event {w.started:.3f}: {fate}", flush=True)
        for r in unbound:
            print(f"     {r.get('arm')} pid {r['pid']} start event {r['t']:.3f}: counted gone, its start appeared only at the stop", flush=True)
    if planted:
        planted[0].kill()
        planted[0].wait(timeout=10)
    T.check(bool(watched), f"11: readers were held before the stop, got {len(watched)}")
    # The hung arm is the one reader the stop must end; it may never pass as "counted gone" (fast arms may be unbound).
    hung = [w for w in watched if w.arm == "candidate-03"]
    why = "; ".join(w.why or "held" for w in hung) or "its start event was not seen before the stop"
    T.check(any(w.handle is not None and not w.why for w in hung),
            f"11: the hung arm candidate-03 was held by a live handle before the stop, got: {why}")
    T.expect([f"{w.arm} pid {w.pid}" for w in left], [], "11: no reader is left 1.0 s after the stop returns (an interim bound; the stop's own promise is zero)")
    T.check(not (lab.out / "capture-summary.json").is_file(), "11: a stopped capture writes no summary")
    done = [a for a in ARMS if lab.checkpoint(a)]
    T.expect(sorted(done), sorted(ARMS[:3]), "11: finished arms are kept, the hung one not")
    before = len(lab.starts())
    p = lab.capture(workers=3)
    T.check(p.returncode == 0, f"11: the rerun finished, exit {p.returncode}")
    T.expect(sorted(r["arm"] for r in lab.starts()[before:]), ["candidate-03"], "11: the rerun reads only what did not finish")


class _Watched:
    """One reader held by an identity-bound process handle: opened while the reader runs, its creation time read from
    that handle and checked against the reader's own start event, so a later process given the same number is never
    mistaken for it."""

    def __init__(self, row):
        self.pid, self.arm, self.started = row["pid"], row.get("arm"), row["t"]
        self.handle, self.created, self.exited, self.why, self.bound = None, None, None, "", None

    def late(self, then=5.0):
        """What became of a reader still running at the bound, from the after-watch."""
        if self.exited:
            return f"still running at the bound; exited {self.exited - self.bound:+.3f} s after it"
        return f"still alive {then:g} s after the bound (ended by the test)"


def _k32():
    from ctypes import wintypes as W
    k = ctypes.WinDLL("kernel32", use_last_error=True)
    k.OpenProcess.restype, k.OpenProcess.argtypes = W.HANDLE, [W.DWORD, W.BOOL, W.DWORD]
    k.GetProcessTimes.restype = W.BOOL
    k.GetProcessTimes.argtypes = [W.HANDLE] + [ctypes.POINTER(W.FILETIME)] * 4
    k.WaitForSingleObject.restype, k.WaitForSingleObject.argtypes = W.DWORD, [W.HANDLE, W.DWORD]
    k.TerminateProcess.restype, k.TerminateProcess.argtypes = W.BOOL, [W.HANDLE, W.UINT]
    k.CloseHandle.restype, k.CloseHandle.argtypes = W.BOOL, [W.HANDLE]
    return k, W


def _times(k, W, h):
    """(creation, exit) of the process behind handle h, as Unix seconds; exit is None while it runs."""
    ft = [W.FILETIME() for _ in range(4)]
    if not k.GetProcessTimes(h, *[ctypes.byref(f) for f in ft]):
        return None, None
    unix = [((f.dwHighDateTime << 32) | f.dwLowDateTime) / 1e7 - 11644473600 for f in ft[:2]]
    return unix[0], (unix[1] if unix[1] > 0 else None)


def watch_readers(rows):
    """Open a handle on each reader that is running now (SYNCHRONIZE, query, terminate), bound to the reader by its
    creation time: a process created after the reader wrote its start event is a different process, never held, never
    ended."""
    k, W = _k32()
    watched = []
    for r in rows:
        w = _Watched(r)
        h = k.OpenProcess(0x00100000 | 0x1000 | 0x0001, False, w.pid)
        if not h:
            w.why = f"no handle (error {ctypes.get_last_error()})"
        else:
            w.handle = h
            w.created, _ = _times(k, W, h)
            # Fail-closed, no allowance: a reader is created well before its interpreter writes the start line. Should
            # that ever reject a real reader, it is reported unbound with this reason and case 11's hung-arm check goes red.
            if w.created is None or w.created > w.started:
                w.why = f"pid {w.pid} was created at {w.created}, after its reader's start event at {w.started}: not that reader"
                k.CloseHandle(h)  # never watched or ended: it is another process
                w.handle = None
        watched.append(w)
    return watched


def survivors_at(watched, deadline, then=5.0):
    """Wait on every handle up to one fixed monotonic deadline; return the readers still running at it (each one's exit
    time is recorded on it). A survivor is then watched up to `then` seconds more, for the log only (the verdict stays
    the one at the deadline), so a reader still ending is told from one that stays; then any survivor is ended, so no
    stray process outlives the case, and every handle is closed."""
    k, W = _k32()
    for w in watched:
        if w.handle:
            k.WaitForSingleObject(w.handle, max(0, int((deadline - time.monotonic()) * 1000)))
    left = []
    for w in watched:
        if w.handle:
            if k.WaitForSingleObject(w.handle, 0) == 0:
                _, w.exited = _times(k, W, w.handle)
            else:
                left.append(w)
    at = time.time()
    after = time.monotonic() + then
    for w in left:
        w.bound = at
        if k.WaitForSingleObject(w.handle, max(0, int((after - time.monotonic()) * 1000))) == 0:
            _, w.exited = _times(k, W, w.handle)
    for w in watched:
        if w.handle:
            if w in left and not w.exited:
                k.TerminateProcess(w.handle, 1)
            k.CloseHandle(w.handle)
    return left


def case_11b_killing_the_capture_alone_ends_its_arms(tmp):
    lab = Lab(tmp / "a", arms=ARMS[:3])
    p = lab.popen(workers=3, script={a: {"delay": 60} for a in ARMS})
    started = lab.wait_starts(3, 20)
    T.check(started, f"11b: three readers started, got {len(lab.starts())}")
    planted = None
    if os.environ.get("RECORDS_PARALLEL_PLANT_11B") == "survivor":
        # The planted arm: a real process outside the capture's tree, named as one more reader exactly as a reader names
        # itself; it survives the kill, and the case must go red on it by its own assertion.
        planted = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(60)"])
        time.sleep(0.5)
        (lab.events / f"planted-{planted.pid}.jsonl").write_text(
            json.dumps({"event": "start", "t": time.time(), "arm": "planted-survivor", "pid": planted.pid}) + "\n", encoding="utf-8")
        print(f"   PLANTED: a survivor outside the capture's tree, pid {planted.pid}", flush=True)
    # Each reader's handle is taken while it runs, BEFORE the capture is killed, and bound to it by creation time.
    watched = watch_readers(lab.starts())
    unbound = [f"{w.arm} pid {w.pid}: {w.why}" for w in watched if w.why]
    T.expect(unbound, [], "11b: every reader is held by its own process handle before the capture is killed")
    p.kill()
    p.wait()
    killed = time.time()
    left = survivors_at(watched, time.monotonic() + 6)  # the same 6 s bound as before, now on the readers' own handles
    if left or unbound:
        print(f"   11b: capture pid {p.pid} killed at {killed:.3f}; each reader by its identity:", flush=True)
        for w in watched:
            fate = (w.late() if w in left
                    else f"exited at {w.exited:.3f} ({w.exited - killed:+.3f} s after the kill)" if w.exited else w.why or "exit time unread")
            print(f"     {w.arm} pid {w.pid} created {w.created} start event {w.started:.3f}: {fate}", flush=True)
    if planted is not None:
        planted.wait(timeout=10)
    T.expect([f"{w.arm} pid {w.pid}" for w in left], [], "11b: killing the capture leaves no reader running")


def case_11c_a_process_newer_than_the_start_event_is_never_held_or_ended(tmp):
    """The control for the identity binding of 11, 11b and 16b: a start row naming a process created AFTER the row's
    time (as a reused number would be) comes back unbound with its reason, is not a survivor, and is left running; at
    the boundary, a row 1 ms before the process's own creation time is refused and one equal to it is held."""
    t = time.time()
    time.sleep(0.05)
    newer = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(60)"])

    def still_running():
        try:  # an ending process is signaled a few ms after TerminateProcess, so give it half a second to show
            return newer.wait(timeout=0.5) is None
        except subprocess.TimeoutExpired:
            return True

    def refused(row_t, tag):
        watched = watch_readers([{"event": "start", "t": row_t, "arm": "reused-number", "pid": newer.pid}])
        left = survivors_at(watched, time.monotonic() + 0.2, then=0)
        w = watched[0]
        print(f"   11c{tag}: start event {row_t:.7f}, pid {newer.pid} created {w.created}: {w.why or 'held'}", flush=True)
        T.check(w.handle is None and "not that reader" in w.why, f"11c{tag}: a newer process is not held as the reader, got: {w.why or 'held'}")
        T.expect([x.pid for x in left], [], f"11c{tag}: a newer process is never counted a surviving reader")
        T.check(still_running(), f"11c{tag}: a newer process is never ended by the reader cleanup, got exit {newer.poll()}")

    try:
        refused(t, "")
        k, W = _k32()
        h = k.OpenProcess(0x1000, False, newer.pid)
        created, _ = _times(k, W, h) if h else (None, None)
        if h:
            k.CloseHandle(h)
        T.check(created is not None, f"11c: the newer process's own creation time is read, got {created}")
        if created is not None:
            # (a) the refused side of the boundary: a start row 1 ms before the process's creation
            refused(created - 0.001, "a")
            # (b) the accepted side: a row at exactly the creation time is held; released without being ended
            w = watch_readers([{"event": "start", "t": created, "arm": "boundary", "pid": newer.pid}])[0]
            print(f"   11cb: start event {created:.7f}, pid {newer.pid} created {w.created}: {w.why or 'held'}", flush=True)
            T.check(w.handle is not None and not w.why, f"11cb: a row at exactly the creation time is held, got: {w.why or 'held'}")
            if w.handle is not None:
                k.CloseHandle(w.handle)
                w.handle = None
            T.check(still_running(), f"11cb: releasing a held handle ends nothing, got exit {newer.poll()}")
    finally:
        newer.kill()
        newer.wait(timeout=10)


def case_12_finished_arms_are_reused_at_any_worker_count(tmp):
    lab = Lab(tmp / "a")
    lab.capture(workers=1)
    n = len(lab.starts())
    T.expect(n, 4, "12: the first capture reads every arm")
    p = lab.capture(workers=3)
    T.expect(len(lab.starts()), n, "12: one worker's arms are reused at three")
    T.check(all(v.get("reused") for v in lab.summary().values()), "12: the summary says reused")
    lab2 = Lab(tmp / "b")
    lab2.capture(workers=3)
    n = len(lab2.starts())
    lab2.capture(workers=1)
    T.expect(len(lab2.starts()), n, "12: three workers' arms are reused at one")
    T.check(p.returncode == 0, "12: the reuse is a clean exit")


# ---------------------------------------------------------------- memory

def case_13a_memory_free(tmp):
    lab = Lab(tmp / "a")
    lab.capture(workers="auto", script={a: {"delay": 2} for a in ARMS})
    r = lab.record()
    T.expect(r.get("case"), "free", "13a: the record says memory was free")
    T.check(r.get("workers", 0) > 1, f"13a: more than one worker, got {r.get('workers')}")
    T.check(lab.most_at_once() > 1, "13a: more than one reader really ran at once")
    T.check(not r.get("warning"), "13a: no warning")
    T.check(bool(r.get("estimates")), "13a: the estimates are recorded")


def case_13b_memory_held_by_others_warns(tmp):
    lab = Lab(tmp / "a")
    lab.set_memory(availMB=13000, commitMB=80000, totalMB=64000)
    p = lab.capture(workers="auto", script={a: {"delay": 2} for a in ARMS})
    r = lab.record()
    T.expect(r.get("case"), "held-by-others", "13b: the record says others hold it")
    T.expect(r.get("workers"), 2, "13b: what fits now runs")
    w = str(r.get("warning"))
    T.check("13000 MB" in w and "Close" in w and "recordWorkers" in w, f"13b: the warning says how much, what to do and how to refuse, got {w}")
    T.check("WARNING" in p.stdout and "Close" in p.stdout, "13b: the warning is printed too")
    T.expect(lab.most_at_once(), 2, "13b: two at once, as chosen")


def case_13c_memory_absent_is_one_worker_in_process(tmp):
    lab = Lab(tmp / "a")
    lab.set_memory(availMB=7000, commitMB=9000, totalMB=8000)
    p = lab.capture(workers="auto")
    r = lab.record()
    T.check(p.returncode == 0, f"13c: it still reads, exit {p.returncode}")
    T.expect(r.get("case"), "absent", "13c: the record says the machine hasn't the memory")
    T.expect(r.get("workers"), 1, "13c: one worker")
    T.check(not r.get("warning"), "13c: nothing to warn about: closing programs wouldn't help")
    T.check(not (lab.out / "workers").exists(), "13c: today's route, in process")


def case_13d_commit_counts_as_well_as_physical(tmp):
    lab = Lab(tmp / "a")
    lab.set_memory(availMB=60000, commitMB=9000, totalMB=64000)
    lab.capture(workers="auto")
    T.expect(lab.record().get("workers"), 1, "13d: too little commit means one worker, however much physical is free")


def case_26_the_warning_names_the_limit_that_applied(tmp):
    lab = Lab(tmp / "commit")
    lab.set_memory(availMB=60000, commitMB=14000, totalMB=64000)
    lab.capture(workers="auto")
    r = lab.record()
    T.expect(r.get("limit"), "commit", "26: commit was the limit, and the record says so")
    w = str(r.get("warning"))
    T.check("14000 MB of commit" in w, f"26: the warning names commit, got {w}")
    T.check("60000" not in w, f"26: and doesn't call the plentiful physical memory the reason, got {w}")
    lab = Lab(tmp / "physical")
    lab.set_memory(availMB=13000, commitMB=80000, totalMB=64000)
    lab.capture(workers="auto")
    r = lab.record()
    T.expect(r.get("limit"), "physical", "26: physical was the limit, and the record says so")
    w = str(r.get("warning"))
    T.check("13000 MB of physical memory" in w and "80000" not in w, f"26: the warning names physical, got {w}")


def case_27_the_warning_leaves_out_what_nobody_can_close(tmp):
    import evalrecords_workers as W
    listing = '"Memory Compression","3","Services","0","5,000,000 K"\n"System","4","Services","0","4,000,000 K"\n"svchost.exe","9","Services","0","3,000,000 K"\n' \
              '"MyEditor.exe","10","Console","1","2,048,000 K"\n"MyEditor.exe","11","Console","1","1,024,000 K"\n"Browser.exe","12","Console","1","1,024 K"\n'
    T.expect(W.programs_in(listing), [("MyEditor.exe", 3000), ("Browser.exe", 1)], "27: only programs a user could close, largest first, summed by name")
    lab = Lab(tmp / "a")
    lab.set_memory(availMB=13000, commitMB=80000, totalMB=64000)
    lab.capture(workers="auto")
    T.check("Memory Compression" not in str(lab.record().get("warning")), f"27: a real warning doesn't name it, got {lab.record().get('warning')}")


def case_14_with_nothing_running_an_arm_always_starts(tmp):
    lab = Lab(tmp / "a", arms=ARMS[:2])
    lab.set_memory(availMB=100, commitMB=100, totalMB=64000)
    p = lab.capture(workers="auto")
    T.check(p.returncode == 0, f"14: no bare failure for lack of memory, exit {p.returncode}: {p.stderr[-200:]}")
    T.check(all("imports" in v for v in lab.summary().values()) and lab.summary(), "14: every arm read")
    T.expect(lab.record().get("case"), "held-by-others", "14: and the record says why it went one at a time")


def _when_started(lab, n, fn):
    def body():
        if lab.wait_starts(n, 40):
            fn()
    t = threading.Thread(target=body, daemon=True)
    t.start()
    return t


def case_15_low_memory_stops_the_newest_and_it_reads_again_alone(tmp):
    lab = Lab(tmp / "a", arms=ARMS[:3])

    def low_then_back():
        lab.set_memory(availMB=1000, commitMB=80000, totalMB=64000)
        time.sleep(3)
        lab.set_memory(**PLENTY)
    _when_started(lab, 3, low_then_back)
    p = lab.capture(workers=3, script={a: {"delay": 8} for a in ARMS})
    T.check(p.returncode == 0, f"15: the capture ends clean, exit {p.returncode}: {p.stdout[-300:]}")
    firsts = {arm: (lab.record().get("arms") or {}).get(arm, {}).get("attempts", [{}])[0].get("launched", 0) for arm in ARMS[:3]}
    order = sorted(firsts, key=firsts.get)
    newest = order[2]
    T.expect(lab.attempts(newest), ["stopped-for-memory", "finished"], "15: the newest arm is stopped, then reads alone")
    for arm in order[:2]:
        T.expect(lab.attempts(arm), ["finished"], f"15: {arm}, older, keeps reading")
    # what the second attempt leaves holds only that attempt
    req = [f for f in lab.session_files(newest) if f.name == "request.jsonl"]
    T.check(len(req) == 1, "15: one request transcript")
    if req:
        n = sum(1 for x in req[0].read_text(encoding="utf-8").splitlines() if json.loads(x).get("method") == "initialize")
        T.expect(n, 1, "15: the transcript holds one session, the second attempt's")
    T.check(not [f for f in lab.session_files(newest) if f.name.endswith(".partial")], "15: no partial file is left beside it")
    T.expect(len(lab.starts(newest)), 2, "15: it had two readers, one per attempt")
    doc = json.loads(Path(lab.summary()[newest]["imports"][0]).read_text(encoding="utf-8"))
    resp = next(o for o in doc["outputs"] if o["role"] == "response")
    T.expect(resp["sha256"], K.sha(Path(resp["path"])), "15: the import's transcript is the file that's there")


def case_15b_memory_that_stays_low_ends(tmp):
    lab = Lab(tmp / "a", arms=ARMS[:3])
    _when_started(lab, 3, lambda: lab.set_memory(availMB=1000, commitMB=80000, totalMB=64000))
    p = subprocess.Popen(lab.argv(3), stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, encoding="utf-8", errors="replace", env=lab.env({a: {"delay": 8} for a in ARMS}))
    try:
        out, _ = p.communicate(timeout=120)
    except subprocess.TimeoutExpired:
        p.kill()
        out, _ = p.communicate()
        T.check(False, "15b: repeated stops did not end within two minutes")
    T.check(p.returncode == 0, f"15b: the capture ends clean, exit {p.returncode}: {out[-300:]}")
    outcomes = {a: lab.attempts(a) for a in ARMS[:3]}
    T.check(all(o and o[-1] == "finished" and len(o) <= 2 for o in outcomes.values()), f"15b: every arm finishes, in at most two attempts, got {outcomes}")
    T.check(sum(1 for o in outcomes.values() if o == ["finished"]) >= 1, f"15b: the last one running is never stopped, got {outcomes}")
    T.check(sum(1 for o in outcomes.values() if o and o[0] == "stopped-for-memory") >= 1, f"15b: and low memory did stop arms, got {outcomes}")


# ---------------------------------------------------------------- transcripts as they arrive

def case_16_transcripts_as_they_arrive_are_the_same_bytes(tmp):
    import evalrecords as er
    cmd = f'"{sys.executable}" "{FAKE}"'

    def drive(**k):
        s = er.Session(cmd, {}, "evalrun:p:baseline", **k)
        s.tool("housecarl_check", {"findings": ["dangling"]})
        s.close()
        return s
    (tmp / "lists").mkdir()
    drive().write(tmp / "lists")
    try:
        s = drive(stream_to=tmp / "stream")
        s.write(tmp / "stream")
    except TypeError:
        T.check(False, "16: a session can write its transcript as messages arrive")
        return
    for f in ("request.jsonl", "response.jsonl"):
        a, b = (tmp / "lists" / f).read_bytes(), (tmp / "stream" / f).read_bytes()
        T.check(a == b, f"16: {f} is byte for byte what the lists write ({len(a)} and {len(b)} bytes)")
        T.check(not (tmp / "stream" / (f + ".partial")).exists(), f"16: {f} has its real name once closed")


def case_16b_a_killed_arm_leaves_no_finished_transcript(tmp):
    lab = Lab(tmp / "a", arms=ARMS[:1])
    p = lab.popen(workers=1, script={"baseline": {"delay": 30}})
    T.check(lab.wait_starts(1, 20), "16b: the reader started")
    watched = watch_readers(lab.starts())  # held by identity while it runs, so the cleanup below ends only this reader
    time.sleep(1)
    names = {f.name for f in lab.session_files("baseline")}
    T.check("response.jsonl.partial" in names, f"16b: the response is on disk as it arrives, under its working name, got {names}")
    T.check("response.jsonl" not in names, "16b: no finished name while reading")
    p.kill()
    p.wait()
    names = {f.name for f in lab.session_files("baseline")}
    T.check("response.jsonl" not in names and "request.jsonl" not in names, f"16b: a hard kill leaves no file an import could name, got {names}")
    survivors_at(watched, time.monotonic() + 1, then=0)  # ends a leftover reader through its own handle


def case_16c_a_refused_arm_keeps_its_partial_transcript(tmp):
    lab = Lab(tmp / "a", arms=ARMS[:1])
    p = lab.capture(workers=1, script={"baseline": {"refuse": True}})
    T.expect(p.returncode, 2, "16c: refused")
    names = {f.name for f in lab.session_files("baseline")}
    T.check({"request.jsonl", "response.jsonl"} <= names, f"16c: the refused arm keeps what it read, as today, got {names}")


# ---------------------------------------------------------------- the slot

def case_17_workers_stay_under_one_slot(tmp):
    tool = idle_lock()
    if tool is None:
        print("   17: idle_lock.py is not in this checkout: not run", flush=True)
        return
    lab = Lab(tmp / "a")
    root = tmp / "runs"
    root.mkdir()
    lock = root / "x" / "HEAVY-LOCK-capture"
    lock.parent.mkdir()
    hold = [sys.executable, str(tool), "hold", "--lock", str(lock), "--purpose", "records", "--max-min", "5", "--wait-timeout-min", "1", "--runs-root", str(root), "--no-wait", "--"]
    p = subprocess.Popen(hold + lab.argv(workers=3), stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, env=lab.env({a: {"delay": 5} for a in ARMS}))
    T.check(lab.wait_starts(3, 30), f"17: three readers ran under the hold, got {len(lab.starts())}")
    locks = [f.name for f in root.rglob("HEAVY-LOCK*")]
    T.expect(locks, ["HEAVY-LOCK-capture"], "17: one lock on the machine while workers read")
    T.check((root / "HEAVY-SLOT").is_file(), "17: one slot, held")
    st = subprocess.run([sys.executable, str(tool), "status", "--runs-root", str(root), "--text"], capture_output=True, text=True, encoding="utf-8", errors="replace").stdout
    T.check("records" in st and "holder: pid" in st, f"17: the queue names one holder and its purpose, got {st[-200:]}")
    second = subprocess.run([sys.executable, str(tool), "hold", "--lock", str(root / "x" / "HEAVY-LOCK-second"), "--purpose", "second", "--max-min", "1", "--wait-timeout-min", "1", "--runs-root", str(root),
                             "--no-wait", "--slot-wait-min", "0.03", "--", sys.executable, "-c", "pass"], capture_output=True, text=True, encoding="utf-8", errors="replace")
    T.expect(second.returncode, 3, "17: a second heavy job waits for the slot, and gives up while the capture reads")
    p.wait(timeout=120)
    T.expect(p.returncode, 0, "17: the capture finished")
    T.check(not (root / "HEAVY-SLOT").exists(), "17: the slot is free once it ends")


def case_20_a_childs_run_store_is_its_parents(tmp):
    lab = Lab(tmp / "a", arms=ARMS[:3])
    env = lab.env()
    env.pop("SKYWRIGHT_RUNLOG_DIR", None)
    env["SKYWRIGHT_DATA_DIR"] = str(tmp / "parent-data")         # the parent's store, chosen by its data folder
    p = subprocess.run(lab.argv(3), capture_output=True, text=True, encoding="utf-8", errors="replace", env=env)
    T.check(p.returncode == 0, f"20: finished, exit {p.returncode}: {p.stderr[-200:]}")
    want = str(tmp / "parent-data" / "runs")
    T.expect(sorted({r["runlogDir"] for r in lab.starts()}), [want], "20: every reader writes the parent's run store, not one under its private data folder")
    hist = tmp / "parent-data" / "runs" / "history.jsonl"
    ops = [json.loads(x)["op"] for x in hist.read_text(encoding="utf-8").splitlines()] if hist.is_file() else []
    T.expect(ops.count("evalrecords"), 4, "20: the parent's and each child's own run are in that one store")


def case_21_an_earlier_captures_document_is_never_read(tmp):
    lab = Lab(tmp / "a", arms=ARMS[:2])
    lab.fixed_out = tmp / "a" / "same-out"
    lab.capture(workers=2)
    T.check(all("imports" in v for v in lab.summary().values()) and lab.summary(), "21: the first capture read both arms")
    # new plugin bytes reread both; this time one arm's capture process dies every time, in the folder holding the earlier documents
    (lab.data / "Subj.esp").write_bytes(b"changed")
    p = lab.capture(workers=2, script={"candidate-01": {"killParent": True}, "baseline": {"delay": 3}})
    v = lab.summary().get("candidate-01", {})
    T.check("refused" in v and "imports" not in v, f"21: the arm that didn't finish is refused, whatever an earlier capture left, got {v}")
    T.expect(p.returncode, 2, "21: and the capture's exit says so")


def case_22_finished_means_exit_imports_and_checkpoint(tmp):
    import evalrecords_workers as W
    f = tmp / "one.json"
    f.write_text("{}", encoding="utf-8")
    ok = {"summary": {"a": {"imports": [str(f)]}}}
    yes, no = (lambda arm, v: True), (lambda arm, v: False)
    T.expect(W.judge("a", ok, 0, yes)[0], "finished", "22: exit 0, imports on disk and a checkpoint is finished")
    T.expect(W.judge("a", ok, 1, yes)[0], "none", "22: a nonzero exit is not finished, whatever the document says")
    T.expect(W.judge("a", ok, None, yes)[0], "none", "22: a stopped process is not finished")
    T.expect(W.judge("a", ok, 0, no)[0], "none", "22: no checkpoint is not finished")
    gone = {"summary": {"a": {"imports": [str(tmp / "gone.json")]}}}
    T.expect(W.judge("a", gone, 0, yes)[0], "none", "22: an import that isn't on disk is not finished")
    T.expect(W.judge("a", {"summary": {"a": {"findings": {}}}}, 0, yes)[0], "none", "22: a document with no imports is not finished")
    T.expect(W.judge("a", {"summary": {"b": ok["summary"]["a"]}}, 0, yes)[0], "none", "22: another arm's result is not this arm's")
    T.expect(W.judge("a", None, 0, yes)[0], "none", "22: no document is not finished")
    T.expect(W.judge("a", {"summary": {"a": {"refused": "why"}}}, 2, yes)[0], "refused", "22: a refusal is a refusal")


def case_23_an_unreadable_document_is_no_result(tmp):
    import evalrecords_workers as W
    f = tmp / "half.json"
    f.write_text('{"summary": {"a": {"imports"', encoding="utf-8")
    try:
        got = W.read_doc(f)
    except Exception as ex:
        got = f"raised {type(ex).__name__}"
    T.expect(got, None, "23: a document cut short counts as no result and raises nothing")
    T.expect(W.read_doc(tmp / "absent.json"), None, "23: so does an absent one")
    lab = Lab(tmp / "a", arms=ARMS[:1])
    lab.set_memory(**PLENTY)
    lab.capture(workers=1)
    T.check(not list((lab.out).rglob("*.json.tmp")), "23: nothing is left under a working name")


def case_24_a_bad_worker_value_is_one_plain_sentence(tmp):
    for bad in ("0", "-1", "2.5", "many"):
        lab = Lab(tmp / f"v{bad}", arms=ARMS[:1])
        p = lab.capture(workers=bad)
        T.expect(p.returncode, 2, f"24: --workers {bad} is refused")
        T.check("auto or a whole number" in p.stderr and "Traceback" not in p.stderr, f"24: --workers {bad} gets one sentence, got {p.stderr[-160:]!r}")
        T.expect(lab.starts(), [], f"24: --workers {bad} reads no arm")


def case_25_a_failed_measurement_costs_no_transcript(tmp):
    import evalrecords as er
    import evalrecords_workers as W
    lab = Lab(tmp / "a", arms=ARMS[:1])
    plan = json.loads((lab.run_dir / "plan.json").read_text(encoding="utf-8"))
    view = tmp / "view"
    er.write_view(view, plan["arms"][0], lab.profile)
    saved = W.process_counters

    def boom(_p=None):
        raise RuntimeError("no counters here")
    W.process_counters = boom
    counters, got = {}, None
    session = tmp / "session"
    try:
        got = er.capture_arm(plan, plan["arms"][0], ["Base.esm", "Win.esp"], f'"{sys.executable}" "{FAKE}"', {"HouseCarl__ProfileDir": str(view)}, session, er.FieldScope(), lambda m: None, counters=counters)
    except Exception as ex:
        T.check(False, f"25: a failed measurement must not fail the arm, got {type(ex).__name__}: {ex}")
    finally:
        W.process_counters = saved
    T.check(got is not None, "25: the arm's answer stands")
    T.check((session / "request.jsonl").is_file() and (session / "response.jsonl").is_file(), f"25: its transcript has its real names, got {sorted(p.name for p in session.iterdir())}")


class RemovalLab(Lab):
    """K.RemovalLab's plugins and headers on two arms, read side by side."""

    def __init__(self, tmp: Path):
        super().__init__(tmp, arms=ARMS[:2])
        self.plugins = list(K.REMOVAL_MASTERS)
        for p, ms in K.REMOVAL_MASTERS.items():
            K.write_plugin(self.data / p, ms, esm=p.endswith(".esm"))
        (tmp / "prep.json").write_text(json.dumps({"baseline": ["Base.esm", "Mid.esm", "Solo.esm", "Lux.esp", "Win.esp"]}), encoding="utf-8")
        self.write_plan()


def case_28_a_masters_removal_is_found_by_a_child_capture(tmp):
    lab = RemovalLab(tmp / "a")
    p = lab.capture(workers=2, FAKE_CAPTURE_SCENARIO="removal")
    T.check(p.returncode == 0, f"28: finished, exit {p.returncode}: {p.stderr[-200:]}")
    T.expect(lab.record().get("workers"), 2, "28: the arms were read side by side, each in its own child capture")
    for arm in ARMS[:2]:
        T.expect(lab.attempts(arm), ["finished"], f"28: {arm} was read by a child capture")
        K.check_removals(K.contested(lab.summary(), arm), f"28 {arm}")


def case_29_a_master_missing_from_disk_is_counted_by_name_in_a_child_capture(tmp):
    lab = RemovalLab(tmp / "a")
    (lab.data / "Mid.esm").unlink()
    p = lab.capture(workers=2, FAKE_CAPTURE_SCENARIO="removal")
    T.check(p.returncode == 0, f"29: finished, exit {p.returncode}: {p.stderr[-200:]}")
    T.expect(lab.record().get("workers"), 2, "29: the arms were read side by side")
    for arm in ARMS[:2]:
        doc = K.contested(lab.summary(), arm)
        T.expect(K.removal_rows(doc), [], f"29 {arm}: none of Late.esp's removals is judged with its master unreadable")
        T.expect(doc["Coverage"][0]["Unjudgeable"], {K.REMOVED_BY_NAME: 3}, f"29 {arm}: each is counted under its own reason")


def case_30_workers_keep_the_explicit_overwrite_in_their_keys(tmp):
    lab = Lab(tmp / "a", arms=ARMS[:2])
    relocated = lab.t / "separate-overwrite"
    lab.overwrite.rename(relocated)
    lab.overwrite = relocated
    p = lab.capture(workers=2)
    T.check(p.returncode == 0, f"30: first capture finished: {p.stderr[-200:]}")
    T.expect(lab.record().get("workers"), 2, "30: real worker processes read the two arms")
    T.expect(len(lab.starts()), 2, "30: both arms first read")
    p = lab.capture(workers=2)
    T.check(p.returncode == 0, "30: unchanged capture finished")
    T.expect(len(lab.starts()), 2, "30: workers and parent agree on keys and reuse both arms")
    (lab.overwrite / "new.nif").write_bytes(b"changed")
    p = lab.capture(workers=2)
    T.check(p.returncode == 0, "30: changed capture finished")
    T.expect(len(lab.starts()), 4, "30: changed overwrite rereads both arms")


CASES = {k: v for k, v in sorted(globals().items()) if k.startswith("case_")}


def main():
    want = sys.argv[1] if len(sys.argv) > 1 else ""
    tmp = Path(tempfile.mkdtemp(prefix="hc-par-"))
    os.environ.setdefault("SKYWRIGHT_RUNLOG_DIR", str(tmp / "runlog"))
    os.environ["PYTHONIOENCODING"] = "utf-8"
    reds = []
    try:
        for name, fn in CASES.items():
            if want and not name.startswith("case_" + want):
                continue
            print(f"\n=== {name} ===", flush=True)
            before = len(T.FAILURES)
            d = tmp / name
            d.mkdir()
            try:
                fn(d)
            except Exception as ex:  # a crash is reported as such: a sabotage arm red by crash is not red
                T.check(False, f"{name} CRASHED {type(ex).__name__}: {ex}")
            if len(T.FAILURES) > before:
                reds.append(name)
            print(f"   -> {'RED' if len(T.FAILURES) > before else 'green'}", flush=True)
    finally:
        shutil.rmtree(tmp, ignore_errors=True)
    print(f"\n{len(T.FAILURES)} failed checks; red: {' '.join(reds)}")
    return 1 if T.FAILURES else 0


if __name__ == "__main__":
    sys.exit(main())

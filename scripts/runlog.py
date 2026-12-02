"""SkyWright's run log — the Python writer of the run contract SkyWright.RunLog writes from C#.

Writes the SAME JSONL the C# adapter writes, into the SAME store, so a Python driver's jobs
sit in one history beside the probes they shell out to. Nothing here re-implements the
estimator: `estimate()` makes no number and says so; SkyWright.RunLog's C# estimator is the one.

Two things to reach for:

    from runlog import Run, Runner

    with Run("my-driver", stage_source="counted") as run:      # one operation
        run.feature("cells", len(cells), "cells")
        run.stage("sweep", total=len(cells), unit="cells")
        for c in cells:
            ...
            run.advance()

    Runner(...).run(jobs)                                       # a multi-job driver

`Runner` is the shared runner an ad-hoc driver should use instead of hand-rolling a
subprocess loop: it opens a parent run, opens a child run per job, preserves each child's
real exit code and output, and records retries as attempts of one logical job rather than
as separate successes. That is the point — the requirement should not depend on anyone
remembering the boilerplate.

The store is resolved exactly as SkyWright.RunLog's RunPaths resolves it: SKYWRIGHT_RUNLOG_DIR, else
SKYWRIGHT_DATA_DIR/runs, else the platform's local state directory (%LOCALAPPDATA%/SkyWright/runs on
Windows). Never a repo path, and never houseCARL's own store: an old HOUSECARL_ name set without its
SKYWRIGHT_ one is refused in one sentence (`store_refusal()`), and nothing is written.

The store's bound (history compaction, event-file retention, repair of crashed runs) has one owner, SkyWright.RunLog's
RunStore, which runs it when a C# run finishes. This writer appends its history lines under the same cross-process
lock (waiting up to LOCK_WAIT_S, never appending without it) and takes no lock for its own event stream.
"""
from __future__ import annotations

import contextlib
import concurrent.futures
import codecs
import hashlib
import json
import math
import os
import platform
import subprocess
import sys
import threading
import time
import uuid
from datetime import datetime, timezone
from pathlib import Path

SCHEMA_VERSION = 1
PROGRESS_THROTTLE_S = 1.0
LIVENESS_INTERVAL_S = 30.0
#: A history line is at most this long (RunContract.MaxHistoryLineBytes); an event line at most MAX_LINE_BYTES.
MAX_HISTORY_LINE_BYTES = 16 * 1024
MAX_LINE_BYTES = 64 * 1024
#: How long a history append waits for the shared lock (RunStore.LockWait). A compaction holds it from its read to
#: its replace, so an append never proceeds without it.
LOCK_WAIT_S = 10.0
#: How long a deadline stop may take, past the deadline, to terminate the launched tree, confirm it
#: is empty and write the log. Stated in the contract; a stop that cannot be confirmed inside it is
#: reported as `treeStopped: false`, never as a clean stop.
DEADLINE_CLEANUP_S = 15.0

__all__ = ["Run", "Runner", "store_dir", "read_history", "estimate", "Clock", "FakeClock", "no_window"]


class _ObserverError(RuntimeError):
    pass


def _finite(value):
    return isinstance(value, (int, float)) and not isinstance(value, bool) and math.isfinite(value)


def _finite_json(value):
    if value is None or isinstance(value, (str, bool, int)):
        return True
    if isinstance(value, float):
        return math.isfinite(value)
    if isinstance(value, list):
        return all(_finite_json(x) for x in value)
    if isinstance(value, dict):
        return all(isinstance(k, str) and _finite_json(v) for k, v in value.items())
    return False


# --------------------------------------------------------------------------- clock --

class Clock:
    """Wall time for correlation, monotonic time for duration. Never conflated: a system
    clock change must not alter a measured duration."""

    def utcnow(self) -> datetime:
        return datetime.now(timezone.utc)

    def monotonic(self) -> float:
        return time.monotonic()


class FakeClock(Clock):
    """A clock a test drives by hand, so timing behaviour is proven in milliseconds
    instead of by sleeping for hours."""

    def __init__(self, start: datetime | None = None):
        self._wall = start or datetime(2026, 1, 1, tzinfo=timezone.utc)
        self._mono = 0.0

    def utcnow(self):
        return self._wall

    def monotonic(self):
        return self._mono

    def advance(self, seconds: float):
        self._mono += seconds
        self._wall = self._wall.fromtimestamp(self._wall.timestamp() + seconds, timezone.utc)

    def skew_wall_clock(self, seconds: float):
        """Move the wall clock without moving the monotonic one — a clock change. Durations
        must not notice."""
        self._wall = self._wall.fromtimestamp(self._wall.timestamp() + seconds, timezone.utc)


# --------------------------------------------------------------------------- paths --

RUNLOG_DIR_VARIABLE = "SKYWRIGHT_RUNLOG_DIR"
DATA_DIR_VARIABLE = "SKYWRIGHT_DATA_DIR"
SESSION_ID_VARIABLE = "SKYWRIGHT_SESSION_ID"
#: The old names, refused when set without their new ones (the same pairs RunPaths.Refusal names).
_RENAMED = (("HOUSECARL_RUNLOG_DIR", RUNLOG_DIR_VARIABLE), ("HOUSECARL_SESSION_ID", SESSION_ID_VARIABLE))


def _env(name):
    v = os.environ.get(name)
    return v.strip() if v and v.strip() else None


def store_dir() -> Path:
    explicit = _env(RUNLOG_DIR_VARIABLE)
    if explicit:
        return Path(explicit)
    data = _env(DATA_DIR_VARIABLE)
    if data:
        return Path(data) / "runs"
    if os.name == "nt":
        local = os.environ.get("LOCALAPPDATA")
        if local:
            return Path(local) / "SkyWright" / "runs"
    xdg = _env("XDG_STATE_HOME")
    if xdg:
        return Path(xdg) / "skywright" / "runs"
    return Path.home() / ".local" / "state" / "skywright" / "runs"


def legacy_store_dir() -> Path | None:
    """houseCARL's per-user store, which SkyWright never writes. None off Windows."""
    local = os.environ.get("LOCALAPPDATA") if os.name == "nt" else None
    return Path(local) / "houseCARL" / "runs" if local else None


def store_selected() -> bool:
    """True when the caller chose the store (SKYWRIGHT_RUNLOG_DIR or SKYWRIGHT_DATA_DIR), as RunPaths.IsSelectedStore."""
    return bool(_env(RUNLOG_DIR_VARIABLE) or _env(DATA_DIR_VARIABLE))


def store_refusal() -> str | None:
    """Why the store may not be used in this process, as one sentence, or None when it may. An old name refuses only
    the process-wide fallback store: a store the caller chose is never turned off by one."""
    for old, new in (_RENAMED if not store_selected() else ()):
        if _env(old) and not _env(new):
            return (f"{old} is set but {new} is not: SkyWright's run log no longer reads the old name, "
                    f"so set {new} (or unset {old}) and run again")
    legacy = legacy_store_dir()
    if legacy is not None:
        try:
            same = os.path.normcase(os.path.abspath(store_dir())) == os.path.normcase(os.path.abspath(legacy))
        except (OSError, ValueError):
            same = False
        if same:
            return (f"the run log folder {store_dir()} is houseCARL's own store, which SkyWright never writes; "
                    f"choose another folder for {RUNLOG_DIR_VARIABLE}")
    return None


def store_notices() -> list[str]:
    """What this process's runs should be told once (RunPaths.Notices): an old name no longer followed."""
    said = []
    if store_refusal():
        return said
    if not store_selected() and _env("HOUSECARL_DATA_DIR"):
        said.append(f"HOUSECARL_DATA_DIR is set, but SkyWright's run log no longer follows it, so this run is recorded in "
                    f"{store_dir()}; set {DATA_DIR_VARIABLE} or {RUNLOG_DIR_VARIABLE} to choose the folder")
    if store_selected() and _env("HOUSECARL_SESSION_ID") and not _env(SESSION_ID_VARIABLE):
        said.append(f"HOUSECARL_SESSION_ID is set but {SESSION_ID_VARIABLE} is not, so this run is recorded without a "
                    f"session id; set {SESSION_ID_VARIABLE} to stamp one")
    return said


_SAID = set()


def _say_once(sentence: str):
    if sentence in _SAID:
        return
    _SAID.add(sentence)
    print(f"[SkyWright run log] {sentence}", file=sys.stderr)


def _short(text: str, n: int) -> str:
    return hashlib.sha256(text.encode("utf-8")).hexdigest()[:n]


def opaque_id(path: str | None) -> str:
    """A stable opaque id for an input path. History can tell one load order from another
    without the store carrying anyone's drive layout."""
    return "" if not path else _short("skywright-input/" + str(path).strip().lower(), 10)


def _host() -> dict:
    # LOWERCASED before hashing. Windows does not agree with itself about the case of a machine
    # name: measured 2026-09-06, platform.node() kept the name's own case where .NET's
    # Environment.MachineName upper-cased it, so the same machine hashed to two ids and the C# estimator could not see a
    # single Python-written run. test_runlog.py checks the three adapters still agree.
    try:
        machine = (platform.node() or "unknown").strip().lower()
    except Exception:
        machine = "unknown"
    return {
        "machine": _short("skywright-runlog/" + machine, 10),
        "os": {"nt": "windows"}.get(os.name, sys.platform.replace("darwin", "macos")),
        "cores": os.cpu_count() or 0,
        "runtime": f"python {platform.python_version()}",
    }


def _iso(dt: datetime) -> str:
    return dt.astimezone(timezone.utc).isoformat().replace("+00:00", "Z")


def _compat_key(op, mode, algo_epoch, host, resources) -> str:
    res = resources or {}
    raw = "|".join([op, mode or "", str(algo_epoch), host["machine"], host["os"],
                    str(host["cores"]), str(res.get("concurrency") or ""),
                    str(res.get("storage") or "")])
    return _short(raw, 12)


# ------------------------------------------------------------------------ appending --

@contextlib.contextmanager
def _exclusive(path: Path):
    """Serialise appends to a SHARED file across threads and processes.

    Needed because Windows has no atomic append from Python: the CRT emulates O_APPEND as
    seek-then-write, so two writers can compute the same offset and one silently overwrites
    the other. Measured on this repo 2026-09-06: 16 concurrent writers, 14 lines landed, no
    error raised anywhere -- the exact "silently drop history" failure the contract forbids.

    The C# and PowerShell adapters get a genuinely atomic append from the OS (FILE_APPEND_DATA),
    but they take this same lock for the shared history file anyway, so a Python writer's
    seek-and-write cannot land between another language's append and lose it.
    """
    lock_path = str(path) + ".lock"
    deadline = time.monotonic() + LOCK_WAIT_S
    # The C# writer holds the lock file open with no sharing, so even opening it waits: the open and the lock share one
    # deadline, and an append that cannot get both in time is not made (it would race a compaction's replace).
    while True:
        try:
            fd = os.open(lock_path, os.O_RDWR | os.O_CREAT, 0o644)
            break
        except OSError:
            if time.monotonic() >= deadline:
                raise _LockTimeout(lock_path)
            time.sleep(0.005)
    held = False
    try:
        if os.name == "nt":
            import msvcrt
            while True:
                try:
                    msvcrt.locking(fd, msvcrt.LK_NBLCK, 1)
                    held = True
                    break
                except OSError:
                    if time.monotonic() >= deadline:
                        break
                    time.sleep(0.005)
        else:
            import fcntl
            fcntl.flock(fd, fcntl.LOCK_EX)
            held = True
        if not held:
            raise _LockTimeout(lock_path)
        yield
    finally:
        try:
            if held:
                if os.name == "nt":
                    import msvcrt
                    os.lseek(fd, 0, os.SEEK_SET)
                    msvcrt.locking(fd, msvcrt.LK_UNLCK, 1)
                else:
                    import fcntl
                    fcntl.flock(fd, fcntl.LOCK_UN)
        finally:
            os.close(fd)


def _too_long(line: str) -> bool:
    return len(line.encode("utf-8")) + 1 > MAX_HISTORY_LINE_BYTES


def _slim(record: dict) -> dict:
    """The record cut to fit one history line, as RunStore.Slim cuts it: stages to the first and last 20, notes to 10 of
    at most 300 characters (one says it was cut), artifacts to 20, estimate limitations to 5."""
    r = json.loads(json.dumps(record))
    stages = r.get("stages") or []
    if len(stages) > 40:
        r["stages"] = stages[:20] + stages[-20:]
    notes = [n if len(n) <= 300 else n[:299] + "\u2026" for n in (r.get("notes") or [])[:9]]
    notes.append(f"(detail cut: the full record exceeded the {MAX_HISTORY_LINE_BYTES}-byte history line cap)")
    r["notes"] = notes
    r["artifacts"] = (r.get("artifacts") or [])[:20]
    for k in ("prediction", "remaining"):
        if isinstance(r.get(k), dict) and len(r[k].get("limitations") or []) > 5:
            r[k]["limitations"] = r[k]["limitations"][:5]
    return r


def _slimmest(record: dict) -> dict:
    """Cut harder, as RunStore.Slimmest does: no stages, artifacts or argument shape, one note, the error cut to 300."""
    r = _slim(record)
    r["stages"], r["artifacts"] = [], []
    r["notes"] = [f"(detail cut: the full record exceeded the {MAX_HISTORY_LINE_BYTES}-byte history line cap, so stages, "
                  "notes and artifacts were dropped)"]
    if isinstance(r.get("error"), str) and len(r["error"]) > 300:
        r["error"] = r["error"][:299] + "\u2026"
    if isinstance(r.get("resources"), dict):
        r["resources"].pop("args", None)
    for k in ("prediction", "remaining"):
        if isinstance(r.get(k), dict):
            r[k]["limitations"] = []
    return r


class _LockTimeout(Exception):
    def __init__(self, lock_path):
        super().__init__(f"the history lock {lock_path} was held by another process for over {LOCK_WAIT_S:g} s")


def _append_line(path: Path, line: str, shared: bool = False) -> str | None:
    """One line, one write; a shared file (the history) under the cross-process lock, a run's own event stream without
    one. Returns the failure reason, or None."""
    data = (line.replace("\r", "").replace("\n", " ") + "\n").encode("utf-8")
    cap = MAX_HISTORY_LINE_BYTES if shared else MAX_LINE_BYTES
    if len(data) > cap:
        return f"a line of {len(data)} bytes for {path.name} is over the {cap}-byte limit, so it was not written"
    last = None
    for attempt in range(6):
        try:
            path.parent.mkdir(parents=True, exist_ok=True)
            with (_exclusive(path) if shared else contextlib.nullcontext()):
                fd = os.open(str(path), os.O_WRONLY | os.O_CREAT | getattr(os, "O_BINARY", 0), 0o644)
                try:
                    os.lseek(fd, 0, os.SEEK_END)
                    os.write(fd, data)    # unbuffered, one syscall, under the lock
                finally:
                    os.close(fd)
            return None
        except _LockTimeout as ex:
            return str(ex)
        except OSError as ex:
            last = ex
            time.sleep(0.008 * (2 ** attempt))
    return f"{type(last).__name__}: {last}"


def _write_atomic(path: Path, text: str) -> str | None:
    try:
        path.parent.mkdir(parents=True, exist_ok=True)
        tmp = path.with_suffix(path.suffix + ".skywright-tmp")
        tmp.write_text(text, encoding="utf-8")
        os.replace(tmp, path)             # atomic on both platforms we run on
        return None
    except OSError as ex:
        return f"{type(ex).__name__}: {ex}"


def _dumps(obj) -> tuple[str | None, str]:
    """Serialize, guarded, and REFUSE a non-finite number rather than emitting one: `NaN`
    is not valid JSON, every other reader in this project rejects it, and a value that
    cannot round-trip has no business in a durable history."""
    try:
        return None, json.dumps(obj, allow_nan=False, default=str)
    except (ValueError, TypeError) as ex:
        return f"could not serialize: {type(ex).__name__}: {ex}", ""


# ----------------------------------------------------------------------------- run --

class Run:
    """One attempt of one operation. Use as a context manager; the terminal record is
    written on exit, including on an exception (recorded as an error, never swallowed)."""

    def __init__(self, op, *, mode=None, parent_run_id=None, session_id=None,
                 logical_id=None, attempt=1, tool_version="0.0.0-dev", algo_epoch=1,
                 stage_source="single-stage", resources=None, heartbeat=False,
                 predict=False, clock: Clock | None = None):
        self.clock = clock or Clock()
        self._lock = threading.RLock()
        self._start_mono = self.clock.monotonic()
        self._stage_start_mono = self._start_mono
        self._seq = 0
        self._last_persisted_progress = float("-inf")
        self._pause_started = None
        self._heartbeat_stop = None
        now = self.clock.utcnow()
        host = _host()
        resources = dict(resources or {})

        safe_op = "".join(c if (c.isalnum() or c in "-_") else "-" for c in (op or "run"))[:32]
        self.record = {
            "schemaVersion": SCHEMA_VERSION,
            "runId": f"{safe_op}-{now.strftime('%Y%m%dT%H%M%S%f')[:-3]}-{uuid.uuid4().hex[:8]}",
            "parentRunId": parent_run_id,
            "sessionId": session_id or _env(SESSION_ID_VARIABLE),
            "logicalId": logical_id,
            "attempt": attempt,
            "op": op,
            "mode": mode,
            "toolVersion": tool_version,
            "algoEpoch": algo_epoch,
            "compatKey": _compat_key(op, mode, algo_epoch, host, resources),
            "host": host,
            "resources": resources,
            "status": "Running",
            "outcome": "Unknown",
            "stageSource": {"single-stage": "SingleStage", "counted": "Counted",
                            "external-opaque": "ExternalOpaque",
                            "unknown": "Unknown"}.get(stage_source, "SingleStage"),
            "startedUtc": _iso(now),
            "wallSeconds": 0.0, "queuedSeconds": 0.0, "waitSeconds": 0.0, "activeSeconds": 0.0,
            "counts": {"processed": 0, "total": None, "ok": 0, "skipped": 0,
                       "inconclusive": 0, "failed": 0, "retries": 0},
            "features": {}, "stages": [], "artifacts": [], "notes": [],
            "pid": os.getpid(),
            "lastLivenessUtc": _iso(now),
            "runlogDegraded": False,
        }
        self._degraded_reported = False
        fail = self._ensure_store()
        if fail:
            self._degrade(fail)
        else:
            for notice in store_notices():
                _say_once(notice)
        self._emit("start", status="Running")
        self._persist()
        if predict:
            self.predict()
        if heartbeat:
            self._start_heartbeat()

    # -- store -------------------------------------------------------------------

    @property
    def run_id(self):
        return self.record["runId"]

    def _ensure_store(self):
        refused = store_refusal()
        if refused:
            return refused
        try:
            d = store_dir()
            (d / "events").mkdir(parents=True, exist_ok=True)
            (d / "active").mkdir(parents=True, exist_ok=True)
            return None
        except OSError as ex:
            return f"{type(ex).__name__}: {ex}"

    def _degrade(self, reason):
        """Visible and harmless: reported once on stderr (the independent status channel),
        stamped on the record, and never raised into the caller's work."""
        with self._lock:
            if self._degraded_reported:
                return
            self._degraded_reported = True
            self.record["runlogDegraded"] = True
            self.record["degradedReason"] = reason
        print(f"[SkyWright run log] {self.record['op']} ({self.run_id}): {reason} "
              "(the operation itself is unaffected).", file=sys.stderr)

    def _emit(self, kind, **kw):
        with self._lock:
            self._seq += 1
            seq = self._seq - 1
        event = {"schemaVersion": SCHEMA_VERSION, "runId": self.run_id, "seq": seq,
                 "t": _iso(self.clock.utcnow()), "kind": kind,
                 "stage": kw.get("stage", self.record.get("stage")),
                 "wallSeconds": round(self.elapsed_wall(), 3)}
        for k in ("processed", "total", "message", "status", "outcome", "estimate"):
            if kw.get(k) is not None:
                event[k] = kw[k]
        fail, line = _dumps(event)
        fail = fail or store_refusal() or _append_line(store_dir() / "events" / f"{self.run_id}.jsonl", line)
        if fail:
            self._degrade(fail)

    def _persist(self):
        with self._lock:
            self.record["wallSeconds"] = self.elapsed_wall()
            self.record["activeSeconds"] = self.elapsed_active()
        fail, text = _dumps(self.record)
        fail = fail or store_refusal() or _write_atomic(store_dir() / "active" / f"{self.run_id}.json", text)
        if fail:
            self._degrade(fail)

    # -- features and stages -----------------------------------------------------

    def feature(self, name, value, unit="items", at="preflight"):
        """`at` records WHEN the size became knowable. A preflight estimate may use only
        preflight features — that is what stops the estimator being trained on counts that
        exist only after the job is over."""
        if value is None or not isinstance(value, (int, float)) or value != value or value < 0:
            self.note(f"feature '{name}' refused: {value!r} is not a finite, non-negative size")
            return self
        with self._lock:
            self.record["features"][name] = {
                "value": float(value), "unit": unit,
                "at": {"preflight": "Preflight", "discovered": "Discovered",
                       "final": "Final"}.get(at, "Preflight")}
        return self

    def input(self, key, path):
        with self._lock:
            self.record["resources"][key] = opaque_id(path)
        return self

    def resource(self, key, value):
        """A None value is stored as UNKNOWN, not dropped: cache and machine state are
        never guessed."""
        with self._lock:
            self.record["resources"][key] = value
        return self

    def stage(self, ident, title=None, total=None, unit="items", weight=1.0, stage_count=None):
        with self._lock:
            self._close_stage()
            self.record["stages"].append({
                "id": ident, "title": title, "index": len(self.record["stages"]),
                "count": stage_count, "weight": weight if weight > 0 else 1.0,
                "processed": 0, "total": total, "unit": unit,
                "startedUtc": _iso(self.clock.utcnow()), "wallSeconds": 0.0})
            self.record["stage"] = ident
            self._stage_start_mono = self.clock.monotonic()
            self.record["lastProgressUtc"] = _iso(self.clock.utcnow())
        self._emit("stage", stage=ident, total=total, message=title)
        self._persist()                     # lifecycle and stage events are never throttled
        return self

    def _close_stage(self):
        if self.record["stages"]:
            self.record["stages"][-1]["wallSeconds"] = self.clock.monotonic() - self._stage_start_mono

    def revise_total(self, total, reason):
        """Discovering more work is allowed and revises the percentage WITH a reason.
        Silently exceeding 100 % or freezing at 99 % is not."""
        with self._lock:
            if not self.record["stages"]:
                self.stage("work", total=total)
            self.record["stages"][-1]["total"] = total
            self.record["stages"][-1]["revision"] = reason
        self._emit("progress", total=total, message="revised: " + reason)
        self._persist()
        return self

    def advance(self, delta=1):
        return self._progress(None, delta)

    def progress(self, processed):
        return self._progress(processed, None)

    def _progress(self, processed, delta):
        with self._lock:
            if not self.record["stages"]:
                self.stage("work")
            s = self.record["stages"][-1]
            s["processed"] = processed if processed is not None else s["processed"] + (delta or 1)
            self.record["counts"]["processed"] = sum(x["processed"] for x in self.record["stages"])
            now_iso = _iso(self.clock.utcnow())
            self.record["lastProgressUtc"] = now_iso        # REAL work advanced
            self.record["lastLivenessUtc"] = now_iso
            mono = self.clock.monotonic()
            persist = mono - self._last_persisted_progress >= PROGRESS_THROTTLE_S
            if persist:
                self._last_persisted_progress = mono
        if persist:
            s = self.record["stages"][-1]
            self._emit("progress", stage=s["id"], processed=s["processed"], total=s["total"])
            self._persist()
        return self

    def tally(self, ok=0, skipped=0, inconclusive=0, failed=0, retries=0):
        """Result tallies, kept apart from processed work: '12/12 processed; 3
        inconclusive' must stay distinguishable from twelve passes."""
        with self._lock:
            c = self.record["counts"]
            c["ok"] += ok; c["skipped"] += skipped; c["inconclusive"] += inconclusive
            c["failed"] += failed; c["retries"] += retries
        return self

    def artifact(self, path):
        with self._lock:
            if str(path) not in self.record["artifacts"]:
                self.record["artifacts"].append(str(path))
        return self

    def note(self, text):
        with self._lock:
            self.record["notes"].append(text)
        self._emit("note", message=text)
        return self

    # -- pause / liveness --------------------------------------------------------

    def pause(self, reason):
        with self._lock:
            if self._pause_started is not None:
                return self
            self._pause_started = self.clock.monotonic()
            self.record["status"] = "Waiting"
        self._emit("pause", message=reason, status="Waiting")
        self._persist()
        return self

    def resume(self):
        with self._lock:
            if self._pause_started is None:
                return self
            self.record["waitSeconds"] += self.clock.monotonic() - self._pause_started
            self._pause_started = None
            self.record["status"] = "Running"
        self._emit("resume", status="Running")
        self._persist()
        return self

    def liveness(self, note=None):
        """Says the run is alive. NEVER touches processed work and NEVER refreshes
        lastProgressUtc — a run can be alive and doing nothing, and the reader has to be
        able to see that."""
        with self._lock:
            self.record["lastLivenessUtc"] = _iso(self.clock.utcnow())
        self._emit("liveness", message=note)
        self._persist()
        return self

    def _start_heartbeat(self):
        self._heartbeat_stop = threading.Event()

        def beat():
            while not self._heartbeat_stop.wait(LIVENESS_INTERVAL_S):
                try:
                    self.liveness()
                except Exception:
                    pass          # a heartbeat must never take the run down
        t = threading.Thread(target=beat, name="runlog-heartbeat", daemon=True)
        t.start()

    # -- estimates ---------------------------------------------------------------

    def predict(self):
        """Record that no preflight estimate is made here. There is ONE estimator (the C# one);
        this does not re-implement it, and says so plainly."""
        est = estimate(self.record["op"], self.record.get("mode"),
                       {k: v["value"] for k, v in self.record["features"].items()
                        if v["at"] == "Preflight"})
        with self._lock:
            if self.record.get("prediction") is None:
                self.record["prediction"] = est       # written once, never overwritten
            self.record["remaining"] = est
        self._emit("estimate", message=est.get("basis"), estimate=est)
        self._persist()
        return est

    # -- terminal ----------------------------------------------------------------

    def elapsed_wall(self):
        return self.clock.monotonic() - self._start_mono

    def elapsed_active(self):
        wall = self.elapsed_wall()
        wait = self.record["waitSeconds"] + (
            0 if self._pause_started is None else self.clock.monotonic() - self._pause_started)
        return max(0.0, wall - self.record["queuedSeconds"] - wait)

    def _finish(self, status, outcome, exit_code=None, error=None):
        with self._lock:
            if self.record["status"] in ("Completed", "Failed", "Cancelled", "Interrupted"):
                return                                 # first terminal wins
            self.resume()                              # an open pause is closed, not lost
            self._close_stage()
            self.record["status"] = status
            self.record["outcome"] = outcome
            self.record["exitCode"] = exit_code
            if error:
                self.record["error"] = " ".join(str(error).split())
            self.record["endedUtc"] = _iso(self.clock.utcnow())
            self.record["wallSeconds"] = self.elapsed_wall()
            self.record["activeSeconds"] = max(
                0.0, self.record["wallSeconds"] - self.record["queuedSeconds"] - self.record["waitSeconds"])
            self.record["remaining"] = None            # finished: no remaining time to claim
            p = self.record.get("prediction")
            if p and p.get("seconds") is not None and status == "Completed":
                actual = self.record["activeSeconds"]
                self.record["predictionError"] = {
                    "absoluteSeconds": abs(actual - p["seconds"]),
                    "relative": (abs(actual - p["seconds"]) / p["seconds"]) if p["seconds"] > 0 else None,
                    "withinRange": (p.get("lowSeconds") or p["seconds"]) <= actual <= (p.get("highSeconds") or p["seconds"]),
                }
        if self._heartbeat_stop:
            self._heartbeat_stop.set()
        self._emit("end", status=status, outcome=outcome, message=error)
        refused = store_refusal()
        if refused:
            self._degrade(refused)
            return
        active = store_dir() / "active" / f"{self.run_id}.json"
        # Too big for one history line: keep the identity and everything the estimator reads, cut the detail, then cut
        # harder (the same cuts RunStore.Slim and RunStore.Slimmest make).
        fail, line = _dumps(self.record)
        if not fail and _too_long(line):
            fail, line = _dumps(_slim(self.record))
        if not fail and _too_long(line):
            fail, line = _dumps(_slimmest(self.record))
        if not fail and _too_long(line):
            fail = (f"this run's record is {len(line.encode('utf-8')) + 1} bytes even with its detail cut, over the "
                    f"{MAX_HISTORY_LINE_BYTES}-byte history line limit, so it is kept only as {active}")
        elif not fail:
            appended = _append_line(store_dir() / "history.jsonl", line, shared=True)
            if appended:
                fail = (f"{appended}, so this run's record is kept as {active} and the store's daily upkeep adds it to "
                        "the history later")
        if fail:
            # Never lose the run: its terminal record stays in active/, where the repair step finds it.
            self._persist()
            self._degrade(fail)
            return
        try:
            active.unlink(missing_ok=True)
        except OSError:
            pass                                        # a stale snapshot is repaired later

    def complete(self, outcome="Ok", exit_code=0):
        self._finish("Completed", outcome, exit_code)

    def refuse(self, reason, exit_code=2):
        self._finish("Completed", "Refused", exit_code, reason)

    def fail(self, error, exit_code=1):
        self._finish("Failed", "Error", exit_code, error)

    def cancel(self, reason=None):
        self._finish("Cancelled", "Unknown", None, reason)

    def stop_at_deadline(self, reason, launched_exit_code=None, tree_stopped=None):
        """The caller's deadline stopped this attempt's process tree. `Cancelled` (never `Completed`),
        outcome `Unknown`, `stoppedBy: "deadline"`, and the error names it — a stopped attempt is not a
        result and is excluded from completion training like any other cancellation. `exitCode` is null:
        the tree produced no result. `launchedExitCode` is the launched process's own code when it had
        exited by itself before the stop (its descendants were still running), else null."""
        with self._lock:
            self.record["stoppedBy"] = "deadline"
            self.record["treeStopped"] = tree_stopped
            self.record["launchedExitCode"] = launched_exit_code
        self._finish("Cancelled", "Unknown", None, "deadline-exceeded: " + str(reason))

    def stop_uncontained(self, reason, tree_stopped=None):
        """The caller's deadline could not be enforced because the launched process could not be
        contained, so it was terminated before it ran. `Cancelled`, outcome `Unknown`,
        `stoppedBy: "containment"`, and the error names it."""
        with self._lock:
            self.record["stoppedBy"] = "containment"
            self.record["treeStopped"] = tree_stopped
            self.record["launchedExitCode"] = None
        self._finish("Cancelled", "Unknown", None, "containment-failed: " + str(reason))

    def __enter__(self):
        return self

    def __exit__(self, exc_type, exc, tb):
        if exc_type is KeyboardInterrupt:
            self.cancel("interrupted at the keyboard")
        elif exc_type is not None:
            self.fail(f"{exc_type.__name__}: {exc}")
        else:
            self.complete()
        return False                                    # never swallow the caller's exception


# ----------------------------------------------------------------------- no window --

def no_window(extra=0):
    """``creationflags`` for a program SkyWright starts and reads the output of, joined with ``extra``: CREATE_NO_WINDOW
    when this process has no console window, else nothing added; 0 off Windows, where Popen takes no creation flags.
    The one owner: every subprocess start in SkyWright's Python tools passes ``creationflags=runlog.no_window()``
    (SkyWright.Guards no-console-windows fails one that does not). A console program started by a parent with no console
    (the WPF app, or a tool it started windowless) gets a new, visible console window; started with CREATE_NO_WINDOW it
    gets a console with no window, and its own children inherit that console, so they open none either (measured
    2026-11-30). A parent with a console window (a terminal) lets the child share it, as before, so Ctrl+C there reaches
    the child too. GetConsoleWindow is NULL when there is no such console window
    (learn.microsoft.com/windows/console/getconsolewindow). Python's page: docs.python.org/3/library/subprocess.html,
    "Windows Constants" (CREATE_NO_WINDOW, 3.7+, Windows only); Microsoft's:
    learn.microsoft.com/windows/win32/procthread/process-creation-flags, the same rule as SkyWright.Engine's ChildRunner."""
    if sys.platform != "win32":
        return 0
    import ctypes
    get_console_window = ctypes.WinDLL("kernel32").GetConsoleWindow
    get_console_window.restype = ctypes.c_void_p             # an HWND; None when there is no console window
    if get_console_window():
        return extra
    return subprocess.CREATE_NO_WINDOW | extra


# -------------------------------------------------------------------------- runner --

class Runner:
    """The shared multi-job runner. An ad-hoc driver uses this instead of its own
    subprocess loop, so lifecycle records, child attribution, retry accounting and live
    output all come for free rather than depending on someone remembering them.

    A job is a dict: {"id", "argv", "cwd"?, "env"?, "features"?, "logicalId"?}.

    `deadline` (opt-in; None keeps the historical behaviour exactly) is an absolute
    `time.perf_counter()` value. A job not yet launched when it has passed is never started
    (result `stopped: "before-launch"`, no child attempt recorded, the parent notes it). The unit
    of work is the launched process TREE, identified only from launch evidence: on Windows a Job
    Object the process joins while still suspended (it cannot run, or create a descendant, before
    it is in the job), on POSIX the launched process's own session. A job is finished only when
    the tree is empty: if the launched process exits while descendants still run, the Runner keeps
    watching them, bounded by the deadline. A tree not empty at the deadline — whether or not the
    launched process has exited — is stopped whole and must be confirmed gone within
    `cleanup_seconds`; the attempt is recorded `Cancelled` with `stoppedBy: "deadline"`, its log
    carries a stop trailer instead of the `(exit N, …)` completion trailer, and the result carries
    `stopped: "deadline"`, `treeStopped`, `exitCode: None` (a stopped tree produced no result) and
    `launchedExitCode` (the launched process's own code if it had exited by itself, else None). The job
    is kill-on-close, so the tree also dies with the controller; any exception inside the bounded wait
    terminates the job and confirms it empty before re-raising (the attempt records
    `stoppedBy: "exception"` and `treeStopped`, never Completed). A tree that empties before the deadline completes
    normally with the launched process's exit code, its output read after the whole tree ended.
    If containment cannot be established (job creation, assignment or the thread resume fails),
    the suspended process is terminated before it runs: result `stopped: "uncontained"`,
    `exitCode: None`, RunLog `Cancelled` with `stoppedBy: "containment"` and a
    `containment-failed: …` error. A stopped or refused job is not retried.
    """

    def __init__(self, op, *, out_dir=None, session_id=None, retries=0, clock=None,
                 deadline=None, cleanup_seconds=None):
        self.op = op
        self.out_dir = Path(out_dir) if out_dir else None
        self.session_id = session_id
        self.retries = retries
        self.clock = clock or Clock()
        self.deadline = deadline
        self.cleanup_seconds = DEADLINE_CLEANUP_S if cleanup_seconds is None else float(cleanup_seconds)

    def run(self, jobs, echo=True, *, max_parallel=1, observer=None, poll_seconds=0.25):
        if observer is not None or max_parallel != 1:
            return self._run_monitored(jobs, echo, max_parallel, observer, poll_seconds)
        results = []
        with Run(self.op, mode="runner", stage_source="counted", heartbeat=True,
                 session_id=self.session_id, clock=self.clock) as parent:
            parent.feature("jobs", len(jobs), "jobs")
            parent.stage("jobs", "running jobs", len(jobs), "jobs")
            for job in jobs:
                res = self._one(parent, job, echo)
                results.append(res)
                parent.advance()
                if res.get("stopped"):
                    parent.tally(skipped=1)
                else:
                    parent.tally(ok=1 if res["exitCode"] == 0 else 0,
                                 failed=0 if res["exitCode"] == 0 else 1)
        return results

    def _run_monitored(self, jobs, echo, max_parallel, observer, poll_seconds):
        if not isinstance(max_parallel, int) or isinstance(max_parallel, bool) or max_parallel < 1:
            raise ValueError("max_parallel must be a positive integer")
        if observer is not None and not callable(observer):
            raise TypeError("observer must be callable or None")
        if not isinstance(poll_seconds, (int, float)) or isinstance(poll_seconds, bool) \
                or not (float(poll_seconds) > 0) or not _finite(float(poll_seconds)):
            raise ValueError("poll_seconds must be finite and positive")
        jobs = list(jobs)
        results = [None] * len(jobs)
        self._observer = observer
        self._observer_lock = threading.Lock()
        self._monitor_cancel = threading.Event()
        self._monitor_failure = None
        self._monitor_poll = float(poll_seconds)
        fatal = None
        with Run(self.op, mode="runner", stage_source="counted", heartbeat=True,
                 session_id=self.session_id, clock=self.clock) as parent:
            parent.feature("jobs", len(jobs), "jobs")
            parent.stage("jobs", "running jobs", len(jobs), "jobs")
            with concurrent.futures.ThreadPoolExecutor(max_workers=max_parallel) as pool:
                try:
                    active, next_index = {}, 0

                    def submit_one(index):
                        fut = pool.submit(self._one_monitored_job, parent, jobs[index], echo)
                        active[fut] = index

                    while next_index < len(jobs) and len(active) < max_parallel:
                        submit_one(next_index); next_index += 1
                    while active:
                        done, _ = concurrent.futures.wait(active,
                            return_when=concurrent.futures.FIRST_COMPLETED)
                        for fut in done:
                            index = active.pop(fut)
                            try:
                                result = fut.result()
                                results[index] = result
                                parent.advance()
                                if result.get("stopped"):
                                    parent.tally(skipped=1)
                                else:
                                    parent.tally(ok=1 if result["exitCode"] == 0 else 0,
                                                 failed=0 if result["exitCode"] == 0 else 1)
                            except BaseException as ex:
                                if fatal is None:
                                    fatal = ex
                                    self._monitor_cancel.set()
                        if fatal is None:
                            while next_index < len(jobs) and len(active) < max_parallel:
                                submit_one(next_index); next_index += 1
                    if self._monitor_failure is not None:
                        raise self._monitor_failure
                    if fatal is not None:
                        raise fatal
                except BaseException:
                    self._monitor_cancel.set()
                    raise
        return results

    def _observe(self, event):
        if self._observer is None:
            return None
        if self._monitor_cancel.is_set():
            raise _ObserverError("another monitored job failed")
        with self._observer_lock:
            if self._monitor_cancel.is_set():
                raise _ObserverError("another monitored job failed")
            try:
                decision = self._observer(event)
                if decision is None:
                    return None
                if not isinstance(decision, dict) or not isinstance(decision.get("stop"), str) \
                        or not decision["stop"].strip():
                    raise _ObserverError("observer returned an invalid stop decision")
                if "message" in decision and not isinstance(decision["message"], str):
                    raise _ObserverError("observer stop message must be text")
                metrics = decision.get("metrics", {})
                if not isinstance(metrics, dict) or not _finite_json(metrics):
                    raise _ObserverError("observer stop metrics must be a finite JSON object")
                return {"stop": decision["stop"], "message": decision.get("message", ""),
                        "metrics": metrics}
            except BaseException:
                if self._monitor_failure is None:
                    self._monitor_failure = sys.exc_info()[1]
                self._monitor_cancel.set()
                raise

    def _one_monitored_job(self, parent, job, echo):
        logical = job.get("logicalId") or job["id"]
        last = None
        for attempt in range(1, self.retries + 2):
            if self._monitor_cancel.is_set():
                raise _ObserverError("another monitored job failed")
            last = self._one_monitored(parent, job, echo, logical, attempt)
            if last.get("stopped") or last.get("refused") or last["exitCode"] == 0:
                return last
            parent.tally(retries=1)
        return last

    def _one_monitored(self, parent, job, echo, logical, attempt):
        import tempfile
        identity = {"jobId": job["id"], "logicalId": logical, "attempt": attempt}
        if self.deadline is not None and time.perf_counter() >= self.deadline:
            return {"id": job["id"], "exitCode": None, "seconds": 0.0, "runId": None,
                    "attempt": 0, "stopped": "before-launch"}
        pre = self._observe({"kind": "prelaunch", **identity})
        if pre is not None:
            parent.note(f"observer: job {job['id']} refused before launch: {pre['stop']} {pre['message']}")
            return {"id": job["id"], "exitCode": None, "seconds": 0.0, "runId": None,
                    "attempt": attempt, "stopped": "observer-before-launch",
                    "stopReason": pre["stop"], "metrics": pre["metrics"], "treeStopped": True}
        if self._monitor_cancel.is_set():
            raise _ObserverError("another monitored job failed before launch")
        if self.deadline is not None and time.perf_counter() >= self.deadline:
            parent.note(f"deadline: job {job['id']} was not started — prelaunch crossed the deadline")
            return {"id": job["id"], "exitCode": None, "seconds": 0.0, "runId": None,
                    "attempt": 0, "stopped": "before-launch"}
        with Run(job["id"], mode="child", parent_run_id=parent.run_id,
                 session_id=self.session_id, logical_id=logical, attempt=attempt,
                 stage_source="external-opaque", clock=self.clock) as child:
            for name, (value, unit) in (job.get("features") or {}).items():
                child.feature(name, value, unit)
            t0 = self.clock.monotonic()
            out_fd, out_name = tempfile.mkstemp(prefix="hc-runner-out-")
            err_fd, err_name = tempfile.mkstemp(prefix="hc-runner-err-")
            os.close(out_fd); os.close(err_fd)
            tree = None
            code = None
            preserve_raw = False
            try:
                with open(out_name, "wb", buffering=0) as out, open(err_name, "wb", buffering=0) as err:
                    tree = _ProcessTree.launch(job["argv"], cwd=job.get("cwd"),
                        env={**os.environ, **(job.get("env") or {})}, stdout=out, stderr=err)
                if tree.refused:
                    return self._uncontained(parent, child, job, echo, attempt, tree,
                                             self.clock.monotonic() - t0)
                owned_pid = tree.proc.pid
                offsets = {"stdout": 0, "stderr": 0}
                names = {"stdout": out_name, "stderr": err_name}
                decoders = {s: codecs.getincrementaldecoder("utf-8")(errors="replace")
                            for s in names}
                captured = {s: [] for s in names}

                def drain(final=False, emit=True):
                    found = None
                    for stream, name in names.items():
                        with open(name, "rb") as src:
                            src.seek(offsets[stream]); data = src.read(); offsets[stream] += len(data)
                        text = decoders[stream].decode(data, final=final)
                        if text:
                            captured[stream].append(text)
                            if echo:
                                print(text, end="", file=sys.stdout if stream == "stdout" else sys.stderr,
                                      flush=True)
                            if emit and found is None:
                                found = self._observe({"kind": "output", **identity,
                                    "ownedPid": owned_pid, "stream": stream, "text": text})
                    return found

                def write_log(trailer):
                    nonlocal preserve_raw
                    stdout = "".join(captured["stdout"])
                    stderr = "".join(captured["stderr"])
                    text = stdout + (("\n---- stderr ----\n" + stderr) if stderr else "")
                    if self.out_dir:
                        self.out_dir.mkdir(parents=True, exist_ok=True)
                        p = self.out_dir / f"{job['id']}.txt"
                        try:
                            p.write_text(f"$ {' '.join(job['argv'])}\n{trailer}\n\n{text}", encoding="utf-8")
                            child.artifact(p)
                        except BaseException:
                            preserve_raw = True
                            with child._lock:
                                child.record["rawOutputPaths"] = [out_name, err_name]
                            raise

                decision = self._observe({"kind": "started", **identity, "ownedPid": owned_pid,
                                          "treeKind": tree.how})
                while True:
                    decision = decision or drain()
                    if decision is not None:
                        break
                    if self._monitor_cancel.is_set():
                        raise _ObserverError("another monitored job failed")
                    tree.hold_members()      # so that a tree which ends by itself is confirmed by its own handles
                    code = tree.proc.poll()
                    if code is not None and tree.is_empty():
                        break
                    if self.deadline is not None and time.perf_counter() >= self.deadline:
                        decision = {"stop": "deadline", "message": "deadline passed", "metrics": {}}
                        break
                    decision = self._observe({"kind": "sample", **identity, "ownedPid": owned_pid,
                                              "elapsedSeconds": self.clock.monotonic() - t0})
                    if decision is not None:
                        break
                    time.sleep(self._monitor_poll)
                if decision is not None:
                    gone, how = tree.stop(self.cleanup_seconds)
                    try: tree.proc.wait(timeout=0.1)
                    except subprocess.SubprocessError: pass
                    code = tree.proc.poll()
                    secs = self.clock.monotonic() - t0
                    drain(final=True, emit=False)
                    reason = decision["stop"]
                    stopped = "deadline" if reason == "deadline" else "observer"
                    write_log(f"(stopped by {reason} after {secs:0.1f}s: tree "
                              f"{'confirmed gone' if gone else 'NOT confirmed gone'} ({how}); "
                              f"metrics {json.dumps(decision['metrics'], sort_keys=True)}; no completion)")
                    with child._lock:
                        child.record["stoppedBy"] = reason
                        child.record["treeStopped"] = gone
                        child.record["launchedExitCode"] = code
                        child.record["ownedPid"] = owned_pid
                    child._finish("Cancelled", "Unknown", None,
                                  f"{reason}: {decision['message']} ({how})")
                    return {"id": job["id"], "exitCode": None, "launchedExitCode": code,
                            "seconds": secs, "runId": child.run_id, "attempt": attempt,
                            "ownedPid": owned_pid, "stopped": stopped, "stopReason": reason,
                            "metrics": decision["metrics"], "treeStopped": bool(gone)}
                tail_decision = drain(final=True)
                tail_decision = tail_decision or self._observe(
                    {"kind": "exited", **identity, "ownedPid": owned_pid,
                     "launchedExitCode": code})
                secs = self.clock.monotonic() - t0
                if tail_decision is not None:
                    reason = tail_decision["stop"]
                    # The tree ended by itself; nothing was stopped. Only what a process's own handle confirmed is "gone".
                    gone, how = tree.ended_confirmed(self.cleanup_seconds)
                    write_log(f"(stopped by {reason} after natural exit {code}, {secs:0.1f}s: "
                              f"tree {'confirmed gone' if gone else 'NOT confirmed gone'} ({how}); metrics "
                              f"{json.dumps(tail_decision['metrics'], sort_keys=True)}; no completion)")
                    with child._lock:
                        child.record["stoppedBy"] = reason
                        child.record["treeStopped"] = gone
                        child.record["launchedExitCode"] = code
                        child.record["ownedPid"] = owned_pid
                    child._finish("Cancelled", "Unknown", None,
                                  f"{reason}: {tail_decision['message']} (tree already empty; {how})")
                    return {"id": job["id"], "exitCode": None, "launchedExitCode": code,
                            "seconds": secs, "runId": child.run_id, "attempt": attempt,
                            "ownedPid": owned_pid, "stopped": "observer", "stopReason": reason,
                            "metrics": tail_decision["metrics"], "treeStopped": gone}
                write_log(f"(exit {code}, {secs:0.1f}s)")
                if echo:
                    print(f"   {job['id']:44} exit {code}  {secs:7.1f}s"
                          + (f"  (attempt {attempt})" if attempt > 1 else ""))
                with child._lock:
                    child.record["ownedPid"] = owned_pid
                if code == 0:
                    child.tally(ok=1); child.complete()
                else:
                    child.refuse(f"exit code {code}", code)
                return {"id": job["id"], "exitCode": code, "seconds": secs,
                        "runId": child.run_id, "attempt": attempt, "ownedPid": owned_pid}
            except BaseException as ex:
                if tree is not None and not tree.refused:
                    gone, how = tree.stop(self.cleanup_seconds)
                    try: tree.proc.wait(timeout=0.1)
                    except subprocess.SubprocessError: pass
                    code = tree.proc.poll()
                    try:
                        drain(final=True, emit=False)
                        write_log(f"(stopped by observer-error after {self.clock.monotonic() - t0:0.1f}s: "
                                  f"tree {'confirmed gone' if gone else 'NOT confirmed gone'} ({how}); "
                                  f"{type(ex).__name__}: {ex}; no completion)")
                    except BaseException as log_ex:
                        preserve_raw = True
                        child.note(f"durable monitored log failed: {type(log_ex).__name__}: {log_ex}; "
                                   f"raw output preserved at {out_name} and {err_name}")
                    with child._lock:
                        child.record["stoppedBy"] = "observer-error"
                        child.record["treeStopped"] = gone
                        child.record["ownedPid"] = tree.proc.pid
                    child.note(f"{type(ex).__name__} in monitored Runner; tree cleanup: {how}")
                self._monitor_cancel.set()
                raise
            finally:
                if tree is not None:
                    tree.close()
                if not preserve_raw:
                    for name in (out_name, err_name):
                        try: os.unlink(name)
                        except OSError: pass

    def _one(self, parent, job, echo):
        logical = job.get("logicalId") or job["id"]
        last = None
        if self.deadline is not None and time.perf_counter() >= self.deadline:
            parent.note(f"deadline: job {job['id']} was not started — the deadline had already passed")
            if echo:
                print(f"   {job['id']:44} not started: deadline passed")
            return {"id": job["id"], "exitCode": None, "seconds": 0.0, "runId": None,
                    "attempt": 0, "stopped": "before-launch"}
        for attempt in range(1, self.retries + 2):
            if self.deadline is not None:
                last = self._one_bounded(parent, job, echo, logical, attempt)
                if last.get("stopped") or last["exitCode"] == 0:
                    return last
                parent.tally(retries=1)
                if time.perf_counter() >= self.deadline:
                    return last
                continue
            with Run(job["id"], mode="child", parent_run_id=parent.run_id,
                     session_id=self.session_id, logical_id=logical, attempt=attempt,
                     stage_source="external-opaque", clock=self.clock) as child:
                for name, (value, unit) in (job.get("features") or {}).items():
                    child.feature(name, value, unit)
                t0 = self.clock.monotonic()
                proc = subprocess.run(job["argv"], cwd=job.get("cwd"),
                                      env={**os.environ, **(job.get("env") or {})},
                                      capture_output=True, text=True,
                                      encoding="utf-8", errors="replace", creationflags=no_window())
                secs = self.clock.monotonic() - t0
                text = (proc.stdout or "") + (
                    ("\n---- stderr ----\n" + proc.stderr) if proc.stderr else "")
                if self.out_dir:
                    self.out_dir.mkdir(parents=True, exist_ok=True)
                    p = self.out_dir / f"{job['id']}.txt"
                    p.write_text(f"$ {' '.join(job['argv'])}\n(exit {proc.returncode}, "
                                 f"{secs:0.1f}s)\n\n{text}", encoding="utf-8")
                    child.artifact(p)
                if echo:
                    print(f"   {job['id']:44} exit {proc.returncode}  {secs:7.1f}s"
                          + (f"  (attempt {attempt})" if attempt > 1 else ""))
                # The child's REAL exit code survives the wrapper, and a non-zero code is a
                # refusal, not a crash — the probes use exit 2 for "you did not tell me where".
                if proc.returncode == 0:
                    child.tally(ok=1)
                    child.complete()
                else:
                    child.refuse(f"exit code {proc.returncode}", proc.returncode)
                last = {"id": job["id"], "exitCode": proc.returncode, "seconds": secs,
                        "runId": child.run_id, "attempt": attempt}
            if last["exitCode"] == 0:
                return last
            # A retry is another ATTEMPT of one logical job, never a second success.
            parent.tally(retries=1)
        return last

    def _one_bounded(self, parent, job, echo, logical, attempt):
        """One attempt under the deadline. Output goes to temporary files, not pipes, so reading it
        can never block on a handle some descendant still holds."""
        import tempfile
        with Run(job["id"], mode="child", parent_run_id=parent.run_id,
                 session_id=self.session_id, logical_id=logical, attempt=attempt,
                 stage_source="external-opaque", clock=self.clock) as child:
            for name, (value, unit) in (job.get("features") or {}).items():
                child.feature(name, value, unit)
            t0 = self.clock.monotonic()
            with tempfile.TemporaryFile() as out, tempfile.TemporaryFile() as err:
                tree = _ProcessTree.launch(job["argv"], cwd=job.get("cwd"),
                                           env={**os.environ, **(job.get("env") or {})},
                                           stdout=out, stderr=err)
                if tree.refused:
                    return self._uncontained(parent, child, job, echo, attempt, tree,
                                             self.clock.monotonic() - t0)
                stopped, tree_stopped, stop_note, code = False, None, None, None
                try:
                    try:
                        code = tree.proc.wait(timeout=max(0.0, self.deadline - time.perf_counter()))
                        # The launched process ended; the tree is the unit of work. Watch it until it is
                        # empty, still bounded by the deadline: a descendant running at the deadline makes
                        # this a stop, never a completion, and output is read only after the tree ended.
                        if not tree.wait_empty(self.deadline):
                            stopped = True
                            tree_stopped, stop_note = tree.stop(self.cleanup_seconds)
                            stop_note = (f"the launched process had exited {code}, but its descendants were "
                                         f"still running at the deadline; {stop_note}")
                    except subprocess.TimeoutExpired:
                        stopped = True
                        code = None                  # it had not exited by itself; the stop's code is not its own
                        tree_stopped, stop_note = tree.stop(self.cleanup_seconds)
                except BaseException as ex:
                    # Any other exit from the bounded section (an exception, an interrupt) never leaves the
                    # tree running: terminate the job, confirm it empty, record that on the attempt, re-raise.
                    try:
                        gone, how = tree.stop(self.cleanup_seconds)
                    except BaseException as again:       # the stop itself failed; kill-on-close still applies
                        gone, how = False, f"the stop itself raised {type(again).__name__}: {again}"
                    with child._lock:
                        child.record["stoppedBy"] = "exception"
                        child.record["treeStopped"] = gone
                        child.record["launchedExitCode"] = code
                    child.note(f"{type(ex).__name__} inside the bounded wait for {job['id']}: launched process "
                               f"tree terminated and {'confirmed gone' if gone else 'NOT confirmed gone'} ({how})")
                    raise
                finally:
                    tree.close()
                secs = self.clock.monotonic() - t0
                out.seek(0)
                err.seek(0)
                stdout = out.read().decode("utf-8", errors="replace")
                stderr = err.read().decode("utf-8", errors="replace")
            text = stdout + (("\n---- stderr ----\n" + stderr) if stderr else "")
            if stopped:
                trailer = (f"(stopped at the deadline after {secs:0.1f}s: launched process tree "
                           f"{'terminated and confirmed gone' if tree_stopped else 'NOT confirmed gone'} "
                           f"({stop_note}); no completion)")
            else:
                trailer = f"(exit {code}, {secs:0.1f}s)"
            if self.out_dir:
                self.out_dir.mkdir(parents=True, exist_ok=True)
                p = self.out_dir / f"{job['id']}.txt"
                p.write_text(f"$ {' '.join(job['argv'])}\n{trailer}\n\n{text}", encoding="utf-8")
                child.artifact(p)
            if echo:
                print(f"   {job['id']:44} " + (f"STOPPED at deadline {secs:7.1f}s" if stopped
                                               else f"exit {code}  {secs:7.1f}s")
                      + (f"  (attempt {attempt})" if attempt > 1 else ""))
            if stopped:
                child.stop_at_deadline(f"the caller's deadline passed while {job['id']} was running; "
                                       f"process tree {'stopped' if tree_stopped else 'NOT confirmed stopped'}"
                                       f" ({stop_note})", code, tree_stopped)
                parent.note(f"deadline: job {job['id']} stopped after {secs:0.1f}s "
                            f"(tree {'confirmed gone' if tree_stopped else 'NOT confirmed gone'})")
                return {"id": job["id"], "exitCode": None, "launchedExitCode": code, "seconds": secs,
                        "runId": child.run_id, "attempt": attempt, "stopped": "deadline",
                        "treeStopped": bool(tree_stopped)}
            if code == 0:
                child.tally(ok=1)
                child.complete()
            else:
                child.refuse(f"exit code {code}", code)
            return {"id": job["id"], "exitCode": code, "seconds": secs, "runId": child.run_id,
                    "attempt": attempt}

    def _uncontained(self, parent, child, job, echo, attempt, tree, secs):
        """Containment could not be established, so the deadline could not be enforced on this tree.
        The launched process was created suspended and never ran; it has been terminated. Nothing is
        run uncontained under a deadline."""
        reason = (f"{job['id']} was not run — {tree.refused}; the process was created "
                  f"suspended, never ran, and was terminated "
                  f"({'confirmed exited' if tree.tree_gone else 'exit NOT confirmed'})")
        if self.out_dir:
            self.out_dir.mkdir(parents=True, exist_ok=True)
            p = self.out_dir / f"{job['id']}.txt"
            p.write_text(f"$ {' '.join(job['argv'])}\n(not run: containment-failed: {reason}; no completion)\n",
                         encoding="utf-8")
            child.artifact(p)
        if echo:
            print(f"   {job['id']:44} NOT RUN: containment could not be established")
        child.stop_uncontained(reason, bool(tree.tree_gone))
        parent.note(f"deadline: job {job['id']} not run — {tree.refused}")
        return {"id": job["id"], "exitCode": None, "launchedExitCode": None, "seconds": secs,
                "runId": child.run_id, "attempt": attempt, "stopped": "uncontained",
                "treeStopped": bool(tree.tree_gone),
                "refused": tree.refused}


_CREATE_SUSPENDED = 0x00000004


class _ProcessTree:
    """The process tree ONE launch owns, identified from launch evidence only — never by executable
    name. Windows: the process is created SUSPENDED, assigned to a fresh Job Object that carries
    JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE (so the tree dies with the last handle: a controller that is itself
    killed, or that closes the job on an exception, takes its tree with it), and only then is
    its primary thread resumed, so it cannot run a single instruction — or create a descendant — before
    it is in the job; every process in the tree is in the job (nested jobs are supported since Windows
    8), including ones whose own parent has already exited. If the job cannot be created or made kill-on-close, the process
    cannot be assigned, or its thread cannot be resumed, the still-suspended process is terminated and
    the launch is `refused` (the caller reports it by name; nothing runs uncontained). POSIX: the
    launched process leads its own session (set before exec, so there is no window), and the stop is
    `killpg`; a descendant that calls setsid itself leaves the group and is not covered. The POSIX
    branch has no executed controls (the deadline controls run on Windows only), so its guarantee is
    unverified (HOUSECARL_RUN_EVENTS.md §4, "Platform limit")."""

    def __init__(self, proc, job=None, how="", refused=None, tree_gone=None):
        self.proc, self.job, self.how, self.refused, self.tree_gone = proc, job, how, refused, tree_gone
        self.held = {}   # pid -> handle, taken by hold_members while a monitored job runs; closed by close()
        self.held_exited = 0   # held processes seen exited by their own handle, whose handles hold_members closed
        self._exited_pids = set()

    @classmethod
    def launch(cls, argv, **kw):
        if os.name != "nt":
            return cls(subprocess.Popen(argv, start_new_session=True, creationflags=no_window(kw.pop("creationflags", 0)), **kw), None, "session")
        import ctypes
        proc = subprocess.Popen(argv, creationflags=no_window(kw.pop("creationflags", 0) | _CREATE_SUSPENDED), **kw)
        job, why = None, None
        try:
            k32 = _kernel32()
            job = k32.CreateJobObjectW(None, None)
            if not job:
                why = f"CreateJobObject failed (Windows error {ctypes.get_last_error()})"
            elif not _set_kill_on_close(k32, job):
                why = ("SetInformationJobObject could not set JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE "
                       f"(Windows error {ctypes.get_last_error()})")
            else:
                h = k32.OpenProcess(0x0100 | 0x0001 | 0x1000, False, proc.pid)  # SET_QUOTA|TERMINATE|QUERY_LIMITED
                if not h:
                    why = f"OpenProcess on the launched pid failed (Windows error {ctypes.get_last_error()})"
                else:
                    if not k32.AssignProcessToJobObject(job, h):
                        why = ("AssignProcessToJobObject refused the launched process "
                               f"(Windows error {ctypes.get_last_error()})")
                    k32.CloseHandle(h)
            if why is None:
                why = _resume_suspended(k32, proc.pid)
        except OSError as ex:
            why = f"the Windows job API was unavailable ({ex})"
        except BaseException:
            try:
                proc.kill()                             # never leave a suspended, uncontained process behind
            finally:
                if job:
                    _kernel32().CloseHandle(job)
            raise
        if why is None:
            return cls(proc, job, "job-object")
        try:
            proc.kill()                                 # TerminateProcess on a process that never ran
            proc.wait(timeout=10)
            gone = True
        except (OSError, subprocess.SubprocessError):
            gone = proc.poll() is not None
        if job:
            try:
                _kernel32().CloseHandle(job)
            except OSError:
                pass
        return cls(proc, None, "refused", refused=why, tree_gone=gone)

    def wait_empty(self, deadline):
        """After the launched process exited: wait until no process of the tree is left, or the
        deadline. True only when emptiness was confirmed."""
        while True:
            if os.name != "nt":
                try:
                    os.killpg(self.proc.pid, 0)
                except ProcessLookupError:
                    return True
                except OSError:
                    pass                                # EPERM: a member exists
            elif self.job and self._job_active() == 0:
                return True
            left = deadline - time.perf_counter()
            if left <= 0:
                return False
            time.sleep(min(0.05, left))

    def is_empty(self):
        """A non-blocking tree-emptiness observation for monitored Runner polling."""
        if os.name != "nt":
            try:
                os.killpg(self.proc.pid, 0)
                return False
            except ProcessLookupError:
                return True
            except OSError:
                return False
        return bool(self.job and self._job_active() == 0)

    def ended_confirmed(self, allowance):
        """After the tree ended by itself (the launched process exited, confirmed by its own handle, and the job counts no
        process left; the count reaches zero a few ms before a dying process is signaled): (True, how) only when every
        other process the job ever had was held by `hold_members` and its own handle was seen signaled there (counted in
        `held_exited`) or is signaled within `allowance` seconds; otherwise (False, what is known)."""
        if os.name != "nt" or not self.job:
            return False, "the launched process exited and its process group is empty; no other exit was confirmed by its own handle"
        counts = self._job_counts()
        if counts is None:
            return False, "the launched process exited, but the job's process counts could not be read"
        others = counts[0] - 1
        missed = others - len(self.held) - self.held_exited
        if missed > 0:
            return False, (f"the launched process exited and the job counted no process left, but {missed} of the {others} "
                           f"other process(es) it started ended before they could be held, so their exits were not "
                           f"confirmed by their own handles")
        k32 = _kernel32()
        until = time.perf_counter() + allowance
        for h in self.held.values():
            ms = max(0, min(2_147_483_647, math.ceil((until - time.perf_counter()) * 1000)))
            if k32.WaitForSingleObject(h, ms) != 0:
                return False, (f"the launched process exited and the job counted no process left, but a process it "
                               f"started had not exited by its own handle within the cleanup allowance")
        return True, f"all {counts[0]} process(es) of the tree exited, each confirmed by its own handle"

    def _job_active(self):
        counts = self._job_counts()
        return None if counts is None else counts[1]

    def _job_counts(self):
        import ctypes
        k32 = _kernel32()
        info = (ctypes.c_ubyte * 48)()
        if not k32.QueryInformationJobObject(self.job, 1, ctypes.byref(info), 48, None):
            return None
        # JOBOBJECT_BASIC_ACCOUNTING_INFORMATION: 4 LARGE_INTEGER, then TotalPageFaultCount,
        # TotalProcesses, ActiveProcesses, TotalTerminatedProcesses (DWORDs)
        return (int.from_bytes(bytes(info[36:40]), "little"), int.from_bytes(bytes(info[40:44]), "little"))

    def _job_pids(self, expected, until):
        """The process ids the job lists now (its child jobs' too), or None when the whole list could not be read.
        https://learn.microsoft.com/windows/win32/api/winnt/ns-winnt-jobobject_basic_process_id_list"""
        import ctypes
        k = _kernel32()
        capacity = max(16, expected)
        width = ctypes.sizeof(ctypes.c_size_t)
        while True:
            size = 8 + capacity * width
            buf = (ctypes.c_ubyte * size)()
            ok = k.QueryInformationJobObject(self.job, 3, ctypes.byref(buf), size, None)
            assigned = int.from_bytes(bytes(buf[:4]), "little")
            listed = int.from_bytes(bytes(buf[4:8]), "little")
            if ok and listed == assigned and listed <= capacity:
                return [int.from_bytes(bytes(buf[8 + i * width:8 + (i + 1) * width]), "little") for i in range(listed)]
            if (ok or ctypes.get_last_error() == 234) and time.perf_counter() < until and capacity < 1_048_576:
                capacity = max(capacity * 2, assigned)
                continue
            return None

    def hold_members(self):
        """Monitored polling: hold, by its own handle, each process the job lists that is not held yet, bound to this tree
        by membership in its job (IsProcessInJob on the handle, never a bare process id), so that a tree which ends by
        itself can be confirmed by those handles (`ended_confirmed`). A process that lives and ends between two polls is
        never held, and the job's lifetime count then says one was missed. A held process seen exited by its own
        handle has that handle closed and is counted (`held_exited`), so a long job with many short-lived children
        holds only those still running. A listed pid already counted that opens on an exited process is not held or
        counted again (it is that process; a reused pid that also ended is then missed, which fails closed)."""
        if os.name != "nt" or not self.job:
            return
        import ctypes
        from ctypes import wintypes
        k = _kernel32()
        for pid, h in list(self.held.items()):
            if k.WaitForSingleObject(h, 0) == 0:              # exited, by its own handle
                del self.held[pid]
                k.CloseHandle(h)
                self.held_exited += 1
                self._exited_pids.add(pid)
        counts = self._job_counts()
        pids = None if counts is None else self._job_pids(counts[1], time.perf_counter() + 1.0)
        if pids is not None:
            self._exited_pids &= set(pids)                    # only a pid still listed can be met again
        for pid in pids or []:
            if pid == self.proc.pid or pid in self.held:
                continue
            h = k.OpenProcess(0x100000 | 0x1000, False, pid)  # SYNCHRONIZE | QUERY_LIMITED_INFORMATION
            if not h:
                continue                                      # not held: the count says so at the end
            member = wintypes.BOOL()
            if pid in self._exited_pids and k.WaitForSingleObject(h, 0) == 0:
                k.CloseHandle(h)                              # counted already
            elif k.IsProcessInJob(h, self.job, ctypes.byref(member)) and member.value:
                self.held[pid] = h                            # a held handle keeps its pid from being reused
            else:
                k.CloseHandle(h)

    def _hold_job_members(self, held, until):
        """Hold identities before termination removes them from the job's active list.
        The total-created counter fences a child starting during the snapshot/stop. Failure to
        observe membership is NOT proof of exit; no handle is ever used to kill by a reused PID.
        https://learn.microsoft.com/windows/win32/api/winnt/ns-winnt-jobobject_basic_process_id_list
        """
        import ctypes
        from ctypes import wintypes
        k = _kernel32()
        counts = self._job_counts()
        if counts is None:
            return None, "could not read the job's process counts"
        pids = self._job_pids(counts[1], until)
        if pids is None:
            return counts[0], "could not read the whole job's process list"
        if len(pids) < counts[1]:
            return counts[0], "a process left the job before its exit handle could be held"
        for pid in pids:
            if pid == self.proc.pid:   # Popen already owns this identity, including after its exit
                continue
            h = k.OpenProcess(0x100000 | 0x1000, False, pid)  # SYNCHRONIZE | QUERY_LIMITED_INFORMATION
            if not h:
                return counts[0], f"could not hold process {pid} to confirm its exit (Windows error {ctypes.get_last_error()})"
            held.append(h)
            member = wintypes.BOOL()
            if not k.IsProcessInJob(h, self.job, ctypes.byref(member)) or not member.value:
                return counts[0], f"could not confirm process {pid} still belongs to this job"
        return counts[0], None

    def stop(self, allowance):
        """Stop the whole tree and confirm it is gone within `allowance` seconds.
        Returns (confirmed, a short note of how)."""
        until = time.perf_counter() + allowance
        if os.name != "nt":
            import signal
            try:
                os.killpg(self.proc.pid, signal.SIGKILL)
            except OSError:
                pass
            try:
                self.proc.wait(timeout=max(0.0, until - time.perf_counter()))
            except subprocess.TimeoutExpired:
                return False, "killpg sent; the launched process did not exit"
            while time.perf_counter() < until:
                try:
                    os.killpg(self.proc.pid, 0)
                except OSError:
                    return True, "session killed; process group empty"
                time.sleep(0.05)
            return False, "killpg sent; the process group is still populated"
        if self.job:
            import ctypes
            k32 = _kernel32()
            held = []
            try:
                total, problem = self._hold_job_members(held, until)
                # A failed snapshot still stops the owned job, but cannot release a caller's lock.
                if not k32.TerminateJobObject(self.job, 124):
                    return False, f"TerminateJobObject failed (Windows error {ctypes.get_last_error()})"
                if problem:
                    return False, f"job object terminated; {problem}; exits NOT confirmed"
                for h in [int(self.proc._handle), *held]:
                    ms = max(0, min(2_147_483_647, math.ceil((until - time.perf_counter()) * 1000)))
                    if k32.WaitForSingleObject(h, ms) != 0:
                        return False, "job object terminated; a process's exit was NOT confirmed within the cleanup allowance"
                while True:
                    counts = self._job_counts()
                    if counts is None or counts[0] != total:
                        return False, "job object terminated; its membership changed or could not be read; all exits NOT confirmed"
                    # Keep the active-count observation too: a new member or a failed query is never a clean stop.
                    if self._job_active() == 0:
                        return True, "job object terminated; process handles confirmed exited and 0 active processes"
                    left = until - time.perf_counter()
                    if left <= 0:
                        return False, "job object terminated; process count did not reach zero within the cleanup allowance"
                    time.sleep(min(0.05, left))
            except BaseException:
                k32.TerminateJobObject(self.job, 124)
                raise
            finally:
                for h in held:
                    k32.CloseHandle(h)
        # No job means launch refused the process (it was terminated before it ran), so there is
        # nothing this object can confirm; never claim a clean stop without the job.
        return False, "no job object: the launch was refused, so no tree was contained"

    def close(self):
        held, self.held = self.held, {}
        for h in held.values():
            try:
                _kernel32().CloseHandle(h)
            except OSError:
                pass
        if self.job:
            try:
                _kernel32().CloseHandle(self.job)
            except OSError:
                pass
            self.job = None


_K32 = None


def _kernel32():
    global _K32
    if _K32 is None:
        import ctypes
        from ctypes import wintypes
        k = ctypes.WinDLL("kernel32", use_last_error=True)
        k.CreateJobObjectW.restype = wintypes.HANDLE
        k.CreateJobObjectW.argtypes = [ctypes.c_void_p, wintypes.LPCWSTR]
        k.OpenProcess.restype = wintypes.HANDLE
        k.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
        k.IsProcessInJob.restype = wintypes.BOOL
        k.IsProcessInJob.argtypes = [wintypes.HANDLE, wintypes.HANDLE, ctypes.POINTER(wintypes.BOOL)]
        k.WaitForSingleObject.restype = wintypes.DWORD
        k.WaitForSingleObject.argtypes = [wintypes.HANDLE, wintypes.DWORD]
        k.AssignProcessToJobObject.restype = wintypes.BOOL
        k.AssignProcessToJobObject.argtypes = [wintypes.HANDLE, wintypes.HANDLE]
        k.TerminateJobObject.restype = wintypes.BOOL
        k.TerminateJobObject.argtypes = [wintypes.HANDLE, wintypes.UINT]
        k.QueryInformationJobObject.restype = wintypes.BOOL
        k.QueryInformationJobObject.argtypes = [wintypes.HANDLE, ctypes.c_int, ctypes.c_void_p,
                                                wintypes.DWORD, ctypes.c_void_p]
        k.CloseHandle.restype = wintypes.BOOL
        k.CloseHandle.argtypes = [wintypes.HANDLE]
        k.SetInformationJobObject.restype = wintypes.BOOL
        k.SetInformationJobObject.argtypes = [wintypes.HANDLE, ctypes.c_int, ctypes.c_void_p, wintypes.DWORD]
        k.CreateToolhelp32Snapshot.restype = wintypes.HANDLE
        k.CreateToolhelp32Snapshot.argtypes = [wintypes.DWORD, wintypes.DWORD]
        k.Thread32First.restype = wintypes.BOOL
        k.Thread32First.argtypes = [wintypes.HANDLE, ctypes.c_void_p]
        k.Thread32Next.restype = wintypes.BOOL
        k.Thread32Next.argtypes = [wintypes.HANDLE, ctypes.c_void_p]
        k.OpenThread.restype = wintypes.HANDLE
        k.OpenThread.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
        k.ResumeThread.restype = wintypes.DWORD
        k.ResumeThread.argtypes = [wintypes.HANDLE]
        _K32 = k
    return _K32


def _set_kill_on_close(k32, job):
    """JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE through SetInformationJobObject(JobObjectExtendedLimitInformation).
    The structure is laid out explicitly (64-bit: 144 bytes, 32-bit: 112) and its size is checked, because
    a wrong size makes the call fail or write a different limit."""
    import ctypes

    class BASIC(ctypes.Structure):
        _fields_ = [("PerProcessUserTimeLimit", ctypes.c_int64), ("PerJobUserTimeLimit", ctypes.c_int64),
                    ("LimitFlags", ctypes.c_uint32), ("MinimumWorkingSetSize", ctypes.c_size_t),
                    ("MaximumWorkingSetSize", ctypes.c_size_t), ("ActiveProcessLimit", ctypes.c_uint32),
                    ("Affinity", ctypes.c_size_t), ("PriorityClass", ctypes.c_uint32),
                    ("SchedulingClass", ctypes.c_uint32)]

    class IO_COUNTERS(ctypes.Structure):
        _fields_ = [(n, ctypes.c_uint64) for n in ("ReadOperationCount", "WriteOperationCount",
                                                    "OtherOperationCount", "ReadTransferCount",
                                                    "WriteTransferCount", "OtherTransferCount")]

    class EXTENDED(ctypes.Structure):
        _fields_ = [("BasicLimitInformation", BASIC), ("IoInfo", IO_COUNTERS),
                    ("ProcessMemoryLimit", ctypes.c_size_t), ("JobMemoryLimit", ctypes.c_size_t),
                    ("PeakProcessMemoryUsed", ctypes.c_size_t), ("PeakJobMemoryUsed", ctypes.c_size_t)]

    expected = 144 if ctypes.sizeof(ctypes.c_void_p) == 8 else 112
    if ctypes.sizeof(EXTENDED) != expected:
        return False
    info = EXTENDED()
    info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
    return bool(k32.SetInformationJobObject(job, 9, ctypes.byref(info), ctypes.sizeof(info)))


JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000


def _resume_suspended(k32, pid):
    """Resume the primary thread of a process created with CREATE_SUSPENDED. `subprocess.Popen`
    closes the thread handle CreateProcess returned, so the thread is found again by a Toolhelp
    thread snapshot (the documented way to enumerate a process's threads) and resumed with
    OpenThread + ResumeThread. A suspended new process has exactly one thread. Returns None on
    success, else a sentence saying what failed."""
    import ctypes
    from ctypes import wintypes

    class THREADENTRY32(ctypes.Structure):
        _fields_ = [("dwSize", wintypes.DWORD), ("cntUsage", wintypes.DWORD),
                    ("th32ThreadID", wintypes.DWORD), ("th32OwnerProcessID", wintypes.DWORD),
                    ("tpBasePri", wintypes.LONG), ("tpDeltaPri", wintypes.LONG),
                    ("dwFlags", wintypes.DWORD)]

    snap = k32.CreateToolhelp32Snapshot(0x00000004, 0)          # TH32CS_SNAPTHREAD
    if not snap or snap == ctypes.c_void_p(-1).value:
        return f"CreateToolhelp32Snapshot failed (Windows error {ctypes.get_last_error()})"
    threads = []
    try:
        te = THREADENTRY32()
        te.dwSize = ctypes.sizeof(THREADENTRY32)
        ok = k32.Thread32First(snap, ctypes.byref(te))
        while ok:
            if te.th32OwnerProcessID == pid:
                threads.append(te.th32ThreadID)
            ok = k32.Thread32Next(snap, ctypes.byref(te))
    finally:
        k32.CloseHandle(snap)
    if len(threads) != 1:
        return (f"expected the one suspended thread of the launched process, found {len(threads)}; "
                "it was not resumed")
    h = k32.OpenThread(0x0002, False, threads[0])                # THREAD_SUSPEND_RESUME
    if not h:
        return f"OpenThread on the launched process's thread failed (Windows error {ctypes.get_last_error()})"
    try:
        prev = k32.ResumeThread(h)
    finally:
        k32.CloseHandle(h)
    if prev == 0xFFFFFFFF:
        return f"ResumeThread failed (Windows error {ctypes.get_last_error()})"
    if prev != 1:
        return f"the launched thread's suspend count was {prev}, not 1; it was not left running as expected"
    return None


# ------------------------------------------------------------------------ readers --

def read_history(path=None):
    """Every finished attempt, oldest first. An unparseable line is skipped, not fatal —
    a corrupt tail must not take the corpus down with it."""
    if not path and store_refusal():
        return []
    p = Path(path) if path else store_dir() / "history.jsonl"
    rows = []
    if not p.exists():
        return rows
    with open(p, encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            try:
                rows.append(json.loads(line))
            except ValueError:
                continue
    return rows


def estimate(op, mode=None, features=None):
    """A preflight estimate: the Python writer makes none. SkyWright.RunLog's C# estimator is the one
    estimator; this returns a learning-shaped answer that says so, and never invents a number."""
    now = _iso(datetime.now(timezone.utc))
    return {"basis": "learning", "samples": 0, "madeUtc": now,
            "limitations": ["the Python run log makes no estimate; SkyWright.RunLog's estimator (C#) is the one"]}

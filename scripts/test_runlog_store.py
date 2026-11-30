"""Where the Python run-log writer keeps its runs (decoupling stage 2a, series B), and its share of the bound (series C:
no per-event lock files, a history append that waits for the lock, the 16 KiB history line cap).

SkyWright's store is its own: %LOCALAPPDATA%/SkyWright/runs, or SKYWRIGHT_RUNLOG_DIR / SKYWRIGHT_DATA_DIR. houseCARL's
store is never written: the old names are not read, an old name set without its new one is refused in one sentence, and
a folder that is houseCARL's own store is refused. Each case runs a writer in a child process whose LOCALAPPDATA is a
planted folder holding a seeded legacy store, so no case touches a real store; every legacy byte must survive.

    python scripts/test_runlog_store.py [--module-dir DIR]

--module-dir runs the cases against another runlog.py (how the red-first evidence was taken). Exits 0 on pass, 1 on
failure.
"""
import argparse
import hashlib
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path

FAILURES = []
RUN_VARS = ("SKYWRIGHT_RUNLOG_DIR", "SKYWRIGHT_DATA_DIR", "SKYWRIGHT_SESSION_ID",
            "HOUSECARL_RUNLOG_DIR", "HOUSECARL_DATA_DIR", "HOUSECARL_SESSION_ID")

WRITER = r'''
import sys
sys.path.insert(0, sys.argv[1])
import runlog
with runlog.Run(sys.argv[2], stage_source="counted") as run:
    run.stage("work", total=2)
    run.advance(2)
'''


def check(condition, label):
    print(("  PASS  " if condition else "  FAIL  ") + label)
    if not condition:
        FAILURES.append(label)


def fingerprint(root: Path) -> str:
    if not root.exists():
        return "(absent)"
    rows = []
    for p in sorted(root.rglob("*")):
        rel = p.relative_to(root).as_posix()
        if p.is_file():
            rows.append(f"{rel}|{hashlib.sha256(p.read_bytes()).hexdigest()}|{p.stat().st_mtime_ns}")
        else:
            rows.append(rel + "/")
    return "\n".join(rows)


def seed_legacy(legacy: Path):
    files = {
        "history.jsonl": '{"schemaVersion":1,"runId":"legacy-1","op":"contactprobe","compatKey":"k","status":"Completed","outcome":"Ok","activeSeconds":3}\n',
        "history.jsonl.lock": "",
        "events/legacy-1.jsonl": '{"kind":"start"}\n',
        "events/legacy-1.jsonl.lock": "",
        "active/legacy-2.json": '{"runId":"legacy-2"}',
        "sessions/s1.json": "{}",
    }
    for rel, text in files.items():
        p = legacy / rel
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_text(text, encoding="utf-8", newline="")


def lines(f: Path) -> int:
    return sum(1 for l in f.read_text(encoding="utf-8").splitlines() if l.strip()) if f.is_file() else 0


def write(module_dir: str, local: Path, op: str, **env) -> subprocess.CompletedProcess:
    e = {k: v for k, v in os.environ.items() if k not in RUN_VARS}
    e["LOCALAPPDATA"] = str(local)
    e.update(env)
    return subprocess.run([sys.executable, "-c", WRITER, module_dir, op], env=e, capture_output=True, text=True, timeout=60)


HOLDER = r'''
import ctypes, sys, time
k = ctypes.windll.kernel32
k.CreateFileW.restype = ctypes.c_void_p
h = k.CreateFileW(sys.argv[1], 0xC0000000, 0, None, 4, 0x80, None)   # read+write, no sharing: as the C# writer holds it
if h in (None, ctypes.c_void_p(-1).value):
    sys.exit("could not hold " + sys.argv[1])
print("held", flush=True)
time.sleep(float(sys.argv[2]))
k.CloseHandle(ctypes.c_void_p(h))
'''

BIG = r'''
import sys
sys.path.insert(0, sys.argv[1])
import runlog
with runlog.Run("bigline") as run:
    run.note("n" * 20000)
'''


SHORTWAIT = r'''
import sys
sys.path.insert(0, sys.argv[1])
import runlog
runlog.LOCK_WAIT_S = 0.5
with runlog.Run("shortwait") as run:
    pass
print(run.run_id)
'''


def bound_checks(module_dir: str, local: Path, tmp: Path):
    """Series C, the Python writer's share of the bound (the rest is SkyWright.RunLog's, RunStoreBoundTests)."""
    store = tmp / "bound"
    print("-- 6  a run's own event stream takes no lock file")
    r = write(module_dir, local, "eventlock", SKYWRIGHT_RUNLOG_DIR=str(store))
    check(r.returncode == 0 and lines(store / "history.jsonl") == 1 and not list((store / "events").glob("*.lock")),
          f"no events/*.lock after a run ({[p.name for p in (store / 'events').glob('*.lock')]})")

    if os.name == "nt":
        print("-- 7  a history append waits for a lock the C# writer holds, and is then made")
        holder = subprocess.Popen([sys.executable, "-c", HOLDER, str(store / "history.jsonl.lock"), "2.0"],
                                  stdout=subprocess.PIPE, text=True)
        held = holder.stdout.readline().strip() == "held"
        t0 = time.monotonic()
        r = write(module_dir, local, "lockwait", SKYWRIGHT_RUNLOG_DIR=str(store))
        waited = time.monotonic() - t0
        holder.wait(timeout=30)
        check(held and r.returncode == 0 and "[SkyWright run log]" not in r.stderr and lines(store / "history.jsonl") == 2
              and waited >= 1.5,
              f"the line was written after waiting {waited:.1f} s for the lock (stderr {r.stderr.strip()[:120]!r})")

    print("-- 8  a record past 16 KiB is cut to fit and still reaches the history")
    e = {k: v for k, v in os.environ.items() if k not in RUN_VARS}
    e.update(LOCALAPPDATA=str(local), SKYWRIGHT_RUNLOG_DIR=str(store))
    n = lines(store / "history.jsonl")
    r = subprocess.run([sys.executable, "-c", BIG, module_dir], env=e, capture_output=True, text=True, timeout=60)
    rows = [json.loads(x) for x in (store / "history.jsonl").read_text(encoding="utf-8").splitlines() if x.strip()]
    big = [x for x in rows if x.get("op") == "bigline"]
    check(r.returncode == 0 and lines(store / "history.jsonl") == n + 1 and len(big) == 1
          and all(len(t) <= 300 for t in big[0].get("notes", [])) and "[SkyWright run log]" not in r.stderr,
          f"the line was cut to fit and written ({r.stderr.strip()[-120:]!r})")

    if os.name == "nt":
        print("-- 9  a history append that cannot take the lock keeps the run's record in active/")
        holder = subprocess.Popen([sys.executable, "-c", HOLDER, str(store / "history.jsonl.lock"), "3.0"],
                                  stdout=subprocess.PIPE, text=True)
        held = holder.stdout.readline().strip() == "held"
        n = lines(store / "history.jsonl")
        r = subprocess.run([sys.executable, "-c", SHORTWAIT, module_dir], env=e, capture_output=True, text=True, timeout=60)
        holder.wait(timeout=30)
        rid = (r.stdout.strip().splitlines() or [""])[-1]
        snap = store / "active" / f"{rid}.json"
        kept = json.loads(snap.read_text(encoding="utf-8")) if snap.is_file() else {}
        check(held and r.returncode == 0 and lines(store / "history.jsonl") == n and kept.get("status") == "Completed"
              and f"so this run's record is kept as {snap} and the store's daily upkeep adds it to the history later "
                  "(the operation itself is unaffected)." in r.stderr,
              f"the finished run is kept for the repair ({r.stderr.strip()[-200:]!r})")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--module-dir", default=str(Path(__file__).resolve().parent))
    a = ap.parse_args()
    tmp = Path(tempfile.mkdtemp(prefix="sw-runlog-store-"))
    try:
        local = tmp / "LocalAppData"
        legacy, ours = local / "houseCARL" / "runs", local / "SkyWright" / "runs"
        seed_legacy(legacy)
        before = fingerprint(legacy)

        print("-- 1  no folder named: SkyWright's own store, houseCARL's untouched")
        r = write(a.module_dir, local, "placecheck")
        check(r.returncode == 0 and lines(ours / "history.jsonl") == 1,
              f"the run lands in LOCALAPPDATA/SkyWright/runs (exit {r.returncode}, {lines(ours / 'history.jsonl')} line(s))")
        check(not (ours / "sessions").exists(), "the store makes no sessions folder")
        check(fingerprint(legacy) == before, "every byte and time stamp in the seeded houseCARL store is unchanged")

        print("-- 2  HOUSECARL_DATA_DIR no longer moves the store")
        r = write(a.module_dir, local, "datadircheck", HOUSECARL_DATA_DIR=str(local / "houseCARL"))
        check(lines(ours / "history.jsonl") == 2 and fingerprint(legacy) == before,
              "the run lands in SkyWright's store and houseCARL's runs folder is unchanged")
        check(r.stderr.count("HOUSECARL_DATA_DIR is set, but SkyWright's run log no longer follows it, so this run is "
                             f"recorded in {ours}; set SKYWRIGHT_DATA_DIR or SKYWRIGHT_RUNLOG_DIR to choose the folder") == 1,
              f"and says so once ({r.stderr.strip()[:160]!r})")

        print("-- 3  an old name set without its new one is refused, nothing written")
        for old, new, value in (("HOUSECARL_RUNLOG_DIR", "SKYWRIGHT_RUNLOG_DIR", str(legacy)),
                                ("HOUSECARL_SESSION_ID", "SKYWRIGHT_SESSION_ID", "session-1")):
            n = lines(ours / "history.jsonl")
            r = write(a.module_dir, local, "oldnamecheck", **{old: value})
            want = (f"{old} is set but {new} is not: SkyWright's run log no longer reads the old name, "
                    f"so set {new} (or unset {old}) and run again")
            check(r.returncode == 0 and want in r.stderr and r.stderr.count("[SkyWright run log]") == 1,
                  f"{old}: one sentence on stderr, the work itself exits 0 (exit {r.returncode}; stderr {r.stderr.strip()[:160]!r})")
            check(lines(ours / "history.jsonl") == n and fingerprint(legacy) == before,
                  f"{old}: no line in either store")

        print("-- 4  a folder that is houseCARL's own store is refused")
        r = write(a.module_dir, local, "legacyfoldercheck", SKYWRIGHT_RUNLOG_DIR=str(legacy))
        check("is houseCARL's own store, which SkyWright never writes" in r.stderr and fingerprint(legacy) == before,
              f"SKYWRIGHT_RUNLOG_DIR at houseCARL's store is refused and the store is unchanged ({r.stderr.strip()[:120]!r})")

        print("-- 5  the new names place the store and stamp the session")
        mine = tmp / "mine"
        r = write(a.module_dir, local, "namecheck", SKYWRIGHT_RUNLOG_DIR=str(mine), SKYWRIGHT_SESSION_ID="session-9",
                  HOUSECARL_RUNLOG_DIR=str(legacy), HOUSECARL_SESSION_ID="old")
        rows = [json.loads(l) for l in (mine / "history.jsonl").read_text(encoding="utf-8").splitlines()] if (mine / "history.jsonl").is_file() else []
        check(len(rows) == 1 and rows[0].get("sessionId") == "session-9" and fingerprint(legacy) == before,
              "with both names set the new ones win: the run is in SKYWRIGHT_RUNLOG_DIR with SKYWRIGHT_SESSION_ID")
        data = tmp / "data"
        write(a.module_dir, local, "datacheck", SKYWRIGHT_DATA_DIR=str(data))
        check(lines(data / "runs" / "history.jsonl") == 1, "SKYWRIGHT_DATA_DIR puts the store in its runs folder")

        bound_checks(a.module_dir, local, tmp)

        print("-- 10  an old name never turns off a store the caller chose")
        chosen = tmp / "chosen"
        r = write(a.module_dir, local, "chosencheck", SKYWRIGHT_RUNLOG_DIR=str(chosen), HOUSECARL_SESSION_ID="old")
        rows = [json.loads(x) for x in (chosen / "history.jsonl").read_text(encoding="utf-8").splitlines()] if (chosen / "history.jsonl").is_file() else []
        check(len(rows) == 1 and rows[0].get("sessionId") is None
              and "HOUSECARL_SESSION_ID is set but SKYWRIGHT_SESSION_ID is not, so this run is recorded without a session id" in r.stderr,
              f"recorded without the session stamp, said once ({r.stderr.strip()[:160]!r})")
        data2 = tmp / "data2"
        write(a.module_dir, local, "chosendata", SKYWRIGHT_DATA_DIR=str(data2), HOUSECARL_RUNLOG_DIR=str(legacy))
        check(lines(data2 / "runs" / "history.jsonl") == 1 and fingerprint(legacy) == before,
              "SKYWRIGHT_DATA_DIR with a stray HOUSECARL_RUNLOG_DIR still records, and houseCARL's store is unchanged")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)
    print()
    if FAILURES:
        print(f"================ {len(FAILURES)} CHECK(S) FAILED ================")
        return 1
    print("================ RUN STORE PLACE PASS ================")
    return 0


if __name__ == "__main__":
    sys.exit(main())

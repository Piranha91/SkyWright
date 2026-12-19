"""A stand-in record reader for evalrecords' capture tests: a fixed small load order over stdio JSON-RPC.

Base.esm defines; Win.esp is in the dependency baseline and wins. Evaluated plugins: Subj.esp, when the arm's view loads it.
0000A1 is contested and Subj.esp touches it with a lost edit; 0000A2 is Subj.esp's own; 0000C1 is contested, inside a
comparison cell, and no evaluated plugin touches it. Every request is appended to FAKE_CAPTURE_LOG.

For the side-by-side tests: FAKE_CAPTURE_DIR gets one file of events per reader (start, requests, end) and a marker while
it runs. FAKE_CAPTURE_SCRIPT is JSON, {armId: {switch: value}}, acted on at the arm's first tool call: delay (seconds),
hang, exitOnce, refuse, refuseBeside (seconds to look for another reader), killParentOnce, killParent.
initializeDelay delays the start observation; waitForReaders releases the first group together,
with a bounded wait, instead of assuming every process starts within a fixed sleep.
"""
import json
import os
from pathlib import Path
import signal
import sys
import time

A1, A2, C1 = "0000A1:Base.esm", "0000A2:Subj.esp", "0000C1:Base.esm"
LOG = os.environ.get("FAKE_CAPTURE_LOG")
PROFILE = Path(os.environ.get("HouseCarl__ProfileDir", "."))
LOADS_SUBJ = "Subj.esp" in (PROFILE / "plugins.txt").read_text(encoding="utf-8") if (PROFILE / "plugins.txt").is_file() else False
DIR = Path(os.environ["FAKE_CAPTURE_DIR"]) if os.environ.get("FAKE_CAPTURE_DIR") else None
SCRIPT = json.loads(os.environ.get("FAKE_CAPTURE_SCRIPT") or "{}")
ARM = {"id": None, "acted": False, "events": None}


def event(kind, **more):
    if ARM["events"] is not None:
        with open(ARM["events"], "a", encoding="utf-8") as f:
            f.write(json.dumps({"event": kind, "t": time.time(), "arm": ARM["id"], "pid": os.getpid(), **more}) + "\n")


def once(name) -> bool:
    mark = DIR / f"once-{ARM['id']}-{name}"
    if mark.exists():
        return False
    mark.write_text("1", encoding="utf-8")
    return True


def others_running() -> bool:
    return any(p.name != f"running-{os.getpid()}" for p in DIR.glob("running-*"))


def act() -> bool:
    """The arm's scripted behaviour at its first tool call. True: answer this call with a refusal."""
    if ARM["acted"]:
        return False
    ARM["acted"] = True
    s = SCRIPT.get(ARM["id"]) or {}
    count = int(s.get("waitForReaders") or 0)
    if count:
        released = DIR / f"readers-{count}-released"
        deadline = time.monotonic() + 30
        while not released.exists():
            if len(list(DIR.glob("running-*"))) >= count:
                released.write_text("ready", encoding="utf-8")
                break
            if time.monotonic() >= deadline:
                raise TimeoutError(f"{count} readers did not reach the fixture barrier")
            time.sleep(0.02)
    time.sleep(float(s.get("delay") or 0))
    if s.get("hang"):
        time.sleep(3600)
    if s.get("exitOnce") and once("exit"):
        event("exit")
        os._exit(3)
    if s.get("killParentOnce") and once("kill"):
        event("killed-parent")
        os.kill(os.getppid(), signal.SIGTERM)
        time.sleep(5)
    if s.get("killParent"):
        event("killed-parent")
        os.kill(os.getppid(), signal.SIGTERM)
        time.sleep(5)
    if s.get("refuse"):
        return True
    if s.get("refuseBeside"):
        end = time.time() + float(s["refuseBeside"])
        while time.time() < end:
            if others_running():
                event("refused-beside")
                return True
            time.sleep(0.1)
    return False


def tree(fid):
    if fid == C1:
        return {"formid": C1, "type": "PlacedObject", "touchers": ["Base.esm", "Win.esp"],
                "nodes": [{"plugin": "Base.esm", "deltas": [], "complete": True}, {"plugin": "Win.esp", "is_winner": True, "deltas": [], "complete": True}]}
    return {"formid": A1, "type": "Static", "touchers": ["Base.esm", "Win.esp", "Subj.esp"],
            "nodes": [{"plugin": "Base.esm", "deltas": [], "complete": True},
                      {"plugin": "Subj.esp", "deltas": ["Name=mine (Win.esp theirs)"], "complete": True},
                      {"plugin": "Win.esp", "is_winner": True, "deltas": [], "complete": True}]}


# FAKE_CAPTURE_SCENARIO=removal: placed records an evaluated plugin lacks a leaf of, in the reader's two removal wordings.
# Base.esm holds EnableParent on B1, B2 and B4 and lacks it on B3; Lux.esp (no one's master) and Win.esp (the winner) hold it
# on all four. Late.esp (built on Mid.esm, built on Base.esm) drops it on B1-B3; Other.esp (built on Solo.esm) drops it on B4.
SCENARIO = os.environ.get("FAKE_CAPTURE_SCENARIO")
EP = "EnableParent.Reference"


def _removal(fid, dropper, base_lacks=False, absent_wording=False):
    def lacks(holder):
        return f"{EP}: ABSENT here ({holder} has 000014:Base.esm)" if absent_wording else f"{EP} only in {holder}: 000014:Base.esm"
    return ({"formid": fid, "type": "PlacedObject", "touchers": ["Base.esm", "Lux.esp", dropper, "Win.esp"],
             "nodes": [{"plugin": "Base.esm", "deltas": [lacks("Win.esp")] if base_lacks else [], "complete": True},
                       {"plugin": "Lux.esp", "deltas": [], "complete": True},
                       {"plugin": dropper, "deltas": [lacks("Win.esp")], "complete": True},
                       {"plugin": "Win.esp", "is_winner": True, "deltas": [], "complete": True}]},
            {"formid": fid, "deltas": [] if base_lacks else [lacks("Base.esm")], "complete": True})


REMOVAL = {"0000B1:Base.esm": _removal("0000B1:Base.esm", "Late.esp"),
           "0000B2:Base.esm": _removal("0000B2:Base.esm", "Late.esp", absent_wording=True),
           "0000B3:Base.esm": _removal("0000B3:Base.esm", "Late.esp", base_lacks=True),
           "0000B4:Base.esm": _removal("0000B4:Base.esm", "Other.esp")}


def answer_removal(a, name):
    if name == "housecarl_check":
        if "plugins" not in a:
            return {"families": {"errors": {"accounting": {}, "plugins": [], "dangling": 0, "scanned_plugins": 7}}}
        return {"families": {"scripts": {"records_with_scripts": 0, "records": []}}}
    form = (a.get("project") or {}).get("form")
    if form == "summary":
        rows = [{"formid": f, "type": "PlacedObject", "override_depth": 4, "winner": "Win.esp"} for f in REMOVAL]
        return {"matches": rows, "total": str(len(rows))}
    if form == "tree":
        return {"rows": [REMOVAL[f][0] for f in a["formids"] if f in REMOVAL]}
    if form == "delta":
        assert a.get("versus") == "Base.esm", "the record comes from Late.esp's transitive master"
        return {"rows": [REMOVAL[f][1] for f in a["formids"] if f in REMOVAL and a.get("source") in REMOVAL[f][0]["touchers"]]}
    if form == "everything":
        return {"records": [{"formid": f, "fields": []} for f in a["formids"]]}
    raise ValueError(f"not supported: {a}")


def answer(a, name):
    if SCENARIO == "removal":
        return answer_removal(a, name)
    if name == "housecarl_check":
        if "plugins" not in a:
            return {"families": {"errors": {"accounting": {}, "plugins": [], "dangling": 0, "scanned_plugins": 2}}}
        return {"families": {"scripts": {"records_with_scripts": 0, "records": []}}}
    if name == "housecarl_asset_status":
        return {"read_incomplete": False, "bsa_failures": [], "truncated": False,
                "results": [{"path": p, "exists": True} for p in a["asset_paths"]]}
    form = (a.get("project") or {}).get("form")
    if form == "summary":
        if a.get("where"):
            rows = [{"formid": C1, "type": "PlacedObject", "override_depth": 2, "winner": "Win.esp"}]
            rows += [{"formid": A1, "type": "Static", "override_depth": 3, "winner": "Win.esp"}] if LOADS_SUBJ else []
        else:
            rows = [{"formid": A1, "type": "Static", "override_depth": 3, "winner": "Win.esp"},
                    {"formid": A2, "type": "Static", "override_depth": 1, "winner": "Subj.esp"}]
        return {"matches": rows, "total": str(len(rows))}
    if form == "tree":
        return {"rows": [tree(f) for f in a["formids"]]}
    if form == "delta":
        return {"rows": [{"formid": f, "deltas": ["Name=mine (Base.esm old)"], "complete": True} for f in a["formids"]]}
    if form == "everything":
        return {"records": [{"formid": f, "fields": [{"path": "Model.File", "value": "a.nif"}]} for f in a["formids"]]}
    raise ValueError(f"not supported: {a}")


try:
    for line in sys.stdin:
        if not line.strip():
            continue
        m = json.loads(line)
        if LOG:
            with open(LOG, "a", encoding="utf-8") as f:
                f.write(json.dumps(m) + "\n")
        if m.get("method") == "initialize" and DIR is not None:
            ARM["id"] = str(m["params"]["clientInfo"]["name"]).rsplit(":", 1)[-1]
            time.sleep(float((SCRIPT.get(ARM["id"]) or {}).get("initializeDelay") or 0))
            ARM["events"] = DIR / f"{ARM['id']}-{os.getpid()}.jsonl"
            event("start", ppid=os.getppid(), profile=str(PROFILE), dataDir=os.environ.get("HOUSECARL_DATA_DIR"),
                  runlogDir=os.environ.get("SKYWRIGHT_RUNLOG_DIR"), token=m["params"]["clientInfo"]["name"])
            # A barrier may count this reader only after its start event is durable.
            (DIR / f"running-{os.getpid()}").write_text("1", encoding="utf-8")
        if DIR is not None and "method" in m:
            event("request", method=m["method"])
        if "id" not in m:
            continue
        if m["method"] == "initialize":
            out = {"protocolVersion": "2025-06-18", "capabilities": {}, "serverInfo": {"name": "fake-capture", "version": "1"}}
        elif ARM["id"] is not None and act():
            out = {"isError": True, "content": [{"type": "text", "text": "error: scripted refusal"}]}
        else:
            out = {"content": [{"type": "text", "text": json.dumps(answer(m["params"]["arguments"], m["params"]["name"]))}]}
        sys.stdout.write(json.dumps({"jsonrpc": "2.0", "id": m["id"], "result": out}) + "\n")
        sys.stdout.flush()
finally:
    if DIR is not None:
        event("end")
        (DIR / f"running-{os.getpid()}").unlink(missing_ok=True)

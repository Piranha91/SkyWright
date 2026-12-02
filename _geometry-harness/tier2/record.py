"""tier2/record.py: record one tier-2 recording of the decoupling recorder (stage 0c) on one frozen lab control.

usage: python record.py --out DIR [--control FILE] [--config Release|Debug]
       python record.py --pin --out DIR [--control FILE] [--config ...]   read the lab once and write the control's
                                                                           pinned hashes (done once, then committed)
       python record.py --self-test RECORDING   the identity checks detect a tampered assembly, rulebook or digest

The control file (default tier2/lab-control.json) names a lab instance, profile and game, one placed reference and the
place it is moved to, and pins every input by SHA-256: the profile's files, each plugin the order loads, the file
that provides the reference's model, and the rulebook. Before anything runs every pin is checked, and a lab that has
changed is refused in one sentence. The lab is only read: every write goes under DIR.

What it runs, each program found through buildlayout.py: runcontrol tool-replay (the six tools through the reader's
wire and the binder, with the states before, trial, commit and revert captured between calls, the service's opening,
and the configuration identities of two lab profiles and a synthetic order), runcontrol identity on its own folder,
with a run-log folder of its own. Then it recomputes every identity from the files the run loaded (verify_identities)
and checks the inputs again. DIR keeps the raw files: raw/replay (replies, states, replay.json), raw/runlog,
raw/identity-runcontrol.json, and recording.json. compare.py compares two recordings.
"""
from __future__ import annotations

import hashlib
import json
import os
import subprocess
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
import buildlayout  # noqa: E402
import toolidentity  # noqa: E402
import mo2folders  # noqa: E402
import runlog  # noqa: E402  (on the path through mo2folders; no_window keeps each probe windowless)

CONTROL = HERE / "lab-control.json"
# The mod-folder prefix the writer gives a new patch; its owner is SkyWright.Core HousecarlOwnerMeta.FolderPrefix, which a
# workbench test checks this line against. The recording
# reads back, forwards into and undoes the folders that writer made.
PATCH_FOLDER_PREFIX = "SkyWright - "


class Refused(Exception):
    pass


def sha_file(p: Path) -> str:
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def paths(c: dict) -> dict:
    inst, game = Path(c["instance"]), Path(c["game"])
    folders = mo2folders.folders(inst)
    return {"profile": folders["profiles"] / c["profile"], "mods": folders["mods"], "data": game / "Data"}


def profiles_used(c: dict) -> list[str]:
    """Every profile the recording reads: the control's and each identity's."""
    return sorted({c["profile"], *(i["profile"] for i in c["identities"])})


def profile_files(c: dict) -> dict[str, Path]:
    """Every file of every profile folder used (its INIs included), by "<profile>/<file>", and the instance's
    ModOrganizer.ini (which names the game and any non-default folders)."""
    inst = Path(c["instance"])
    out = {"ModOrganizer.ini": inst / "ModOrganizer.ini"}
    folders = mo2folders.folders(inst)
    for prof in profiles_used(c):
        d = folders["profiles"] / prof
        for f in sorted(d.iterdir()) if d.is_dir() else []:
            if f.is_file():
                out[f"{prof}/{f.name}"] = f
    return out


def lab_listing(c: dict) -> list[str]:
    """The lab's writable places as they stand: each entry of mods/, overwrite/ and each used profile folder, by name,
    size and modification time, so a run that adds, removes or touches anything there is seen."""
    inst = Path(c["instance"])
    rows = []
    folders = mo2folders.folders(inst)
    for d in [folders["mods"], folders["overwrite"]] + [folders["profiles"] / p for p in profiles_used(c)]:
        for e in sorted(d.iterdir()) if d.is_dir() else []:
            st = e.stat()
            rows.append(f"{e} {'dir' if e.is_dir() else st.st_size} {st.st_mtime_ns}")
    return rows


def pins_now(c: dict, pinned: dict) -> dict:
    """The inputs as they are on disk now, in the shape of the control's pinned section."""
    now = {"profileFiles": {}, "plugins": {}, "assets": {}, "rulebook": sha_file(buildlayout.piece("corpus"))}
    files = profile_files(c)
    for name in set(pinned["profileFiles"]) | set(files):
        f = files.get(name)
        now["profileFiles"][name] = sha_file(f) if f is not None and f.is_file() else "(missing)"
    for name, row in pinned["plugins"].items():
        f = Path(row["path"])
        now["plugins"][name] = {"path": row["path"], "sha256": sha_file(f) if f.is_file() else "(missing)"}
    for name, row in pinned["assets"].items():
        f = Path(row["path"])
        now["assets"][name] = {"path": row["path"], "sha256": sha_file(f) if f.is_file() else "(missing)"}
    return now


def verify_inputs(c: dict) -> list[str]:
    """Every pin that does not hold, one line each (empty when the lab and rulebook are as pinned)."""
    pinned = c.get("pinned")
    if not pinned:
        raise Refused("the control file has no pinned section; run record.py --pin once and commit the control file.")
    now = pins_now(c, pinned)
    bad = []
    for k in ("profileFiles", "plugins", "assets"):
        for name in sorted(set(pinned[k]) | set(now[k])):
            v, n = pinned[k].get(name, "(not pinned)"), now[k].get(name, "(missing)")
            if n != v:
                bad.append(f"{k} {name}: pinned {v}, now {n}")
    if now["rulebook"] != pinned["rulebook"]:
        bad.append(f"rulebook {buildlayout.piece('corpus')}: pinned {pinned['rulebook']}, now {now['rulebook']}")
    return bad


def ops(c: dict) -> list[dict]:
    e = c["edit"]
    return [{"formid": e["ref"], "field_path": "Placement.Position", "value": e["position"]},
            {"formid": e["ref"], "field_path": "Placement.Rotation", "value": e["rotation"]}]


def script(c: dict) -> dict:
    """The replay: the states and calls in order, and the identities."""
    p = paths(c)
    ref = c["edit"]["ref"]
    trial, patch = c["edit"]["trialPatch"], c["edit"]["patch"]
    trial_esp = "{out}/trial/" + PATCH_FOLDER_PREFIX + trial + "/" + trial + ".esp"
    folder = "{out}/output/" + PATCH_FOLDER_PREFIX + patch
    placement = {"formids": [ref], "project": {"form": "fields", "fields": ["Placement", "Base"], "depth": 2}, "format": "json"}
    states = ["trial", "output"]
    calls = [
        {"name": "state-before", "snapshot": states},
        {"name": "records-placement", "via": "wire", "tool": "housecarl_records", "args": placement},
        {"name": "records-base-model", "via": "wire", "tool": "housecarl_records", "args": {"formids": [c["edit"]["base"]], "project": {"form": "fields", "fields": ["Model"], "depth": 2}, "format": "json"}},
        {"name": "asset-status", "via": "wire", "tool": "housecarl_asset_status", "args": {"asset_paths": [c["edit"]["model"]], "hash": True, "format": "json"}},
        {"name": "check-dangling", "via": "wire", "tool": "housecarl_check", "args": {"plugins": [c["edit"]["plugin"]], "findings": ["dangling"], "format": "json"}},
        {"name": "apply-dry-run", "via": "binder", "tool": "housecarl_apply", "args": {"ops": ops(c), "patch": trial, "out_path": "{out}/trial", "dry_run": True}},
        {"name": "apply-trial", "via": "binder", "tool": "housecarl_apply", "args": {"ops": ops(c), "patch": trial, "out_path": "{out}/trial"}},
        {"name": "state-trial", "snapshot": states},
        {"name": "records-trial-readback", "via": "wire", "tool": "housecarl_records", "args": dict(placement, source=trial_esp)},
        {"name": "apply-commit", "via": "binder", "tool": "housecarl_apply", "args": {"ops": ops(c), "patch": patch, "out_path": "{out}/output"}},
        {"name": "state-commit", "snapshot": states},
        {"name": "records-commit-readback", "via": "wire", "tool": "housecarl_records", "args": dict(placement, source=folder + "/" + patch + ".esp")},
        {"name": "forward-dry-run", "via": "binder", "tool": "housecarl_forward", "args": {"formids": [ref], "source": c["edit"]["plugin"], "into": folder, "dry_run": True}},
        {"name": "remove-revert", "via": "binder", "tool": "housecarl_remove", "args": {"formids": [ref], "into": folder}},
        {"name": "state-revert", "snapshot": states},
        {"name": "records-revert-readback", "via": "wire", "tool": "housecarl_records", "args": dict(placement, source=folder + "/" + patch + ".esp")},
    ]
    ids = [{"name": i["name"], "instance": c["instance"], "profile": i["profile"], "game": c["game"],
            **({"enable": i["enable"]} if "enable" in i else {}), **({"disable": i["disable"]} if "disable" in i else {})} for i in c["identities"]]
    return {"schema": 1, "service": {"data": str(p["data"]), "mods": str(p["mods"]), "profile": str(p["profile"]),
                                    "instance": c["instance"]}, "calls": calls, "identities": ids}


def run(argv: list, env: dict | None = None) -> subprocess.CompletedProcess:
    return subprocess.run([str(a) for a in argv], capture_output=True, text=True, encoding="utf-8", errors="replace", env=env,
                          creationflags=runlog.no_window())


def verify_identities(replay: dict, runcontrol_dir: Path, package: dict, corpus: Path, files: dict[str, Path] | None = None) -> list[str]:
    """Each identity the run reported, recomputed from the files it loaded: the binder's assemblies (each file's SHA-256,
    and each hash's first twelve characters in the identity sentence), the rulebook's hash, and the controller's package
    digest by the Python spelling of the identity rule. `files` replaces a file by name (the self-test's tampered copy).
    Returns one line per identity that does not hold."""
    files = files or {}
    bad = []
    for a in replay["binder"]["assemblies"]:
        name = Path(a["path"]).name
        f = files.get(name, Path(a["path"]))
        if Path(a["path"]).parent.resolve() != runcontrol_dir.resolve():
            bad.append(f"{name} was loaded from {Path(a['path']).parent}, not from the runcontrol that ran ({runcontrol_dir})")
        if not f.is_file() or sha_file(f) != a["sha256"]:
            bad.append(f"{name}: the run reported {a['sha256']}, the file holds {sha_file(f) if f.is_file() else '(missing)'}")
        if f"{name} {a['sha256'][:12]}" not in replay["binder"]["identity"]:
            bad.append(f"{name}: the identity sentence does not name its hash ({replay['binder']['identity']})")
    c = files.get("corpus.json", corpus)
    if sha_file(c) != replay["corpus"]["sha256"]:
        bad.append(f"corpus.json: the run reported {replay['corpus']['sha256']}, the file holds {sha_file(c)}")
    again = toolidentity.package(runcontrol_dir)
    if again.get("digest") != package.get("digest"):
        bad.append(f"the controller's package digest: runcontrol identity said {package.get('digest')}, recomputed {again.get('digest')}")
    return bad


# the core assembly every program carries (runcontrol's PlanIdentity.CoreDll); houseCARL's housecarl-core.dll until stage 2c
CORE_DLL = "SkyWright.Core.dll"


def core_dll_hashes() -> dict[str, str]:
    """coreDllSha256 as a plan records it for each probe: the SHA-256 of the core assembly (CORE_DLL) beside the probe's exe."""
    out = {}
    probes = buildlayout.root() / "Probes"
    for d in sorted(probes.iterdir()) if probes.is_dir() else []:
        f = d / CORE_DLL
        if f.is_file():
            out[d.name] = sha_file(f)
    rc = buildlayout.runcontrol().parent / CORE_DLL
    if rc.is_file():
        out["runcontrol"] = sha_file(rc)
    return out


def record(out: Path, control: Path) -> int:
    c = json.loads(control.read_text(encoding="utf-8"))
    if why := buildlayout.why_no_build():
        raise Refused(why)
    if out.exists() and any(out.iterdir()):
        raise Refused(f"{out} is not empty; give a new folder for this recording.")
    bad = verify_inputs(c)
    if bad:
        raise Refused(f"the lab control's inputs are not as pinned ({len(bad)}: {bad[0]}); restore the lab or pin a new control.")
    raw = out / "raw"
    raw.mkdir(parents=True)
    listing_before = lab_listing(c)
    rc = buildlayout.runcontrol()
    (raw / "script.json").write_text(json.dumps(script(c), indent=1), encoding="utf-8")
    env = dict(os.environ, SKYWRIGHT_RUNLOG_DIR=str(raw / "runlog"))
    r = run([rc, "tool-replay", "--script", raw / "script.json", "--out", raw / "replay"], env)
    (raw / "tool-replay.log").write_text(r.stdout + r.stderr, encoding="utf-8")
    if r.returncode != 0:
        raise Refused(f"runcontrol tool-replay exited {r.returncode}: {(r.stderr or r.stdout).strip()[-400:]}")
    ident = run([rc, "identity", rc.parent], env)
    if ident.returncode != 0:
        raise Refused(f"runcontrol identity exited {ident.returncode}: {ident.stderr.strip()[-400:]}")
    (raw / "identity-runcontrol.json").write_text(ident.stdout, encoding="utf-8")
    replay = json.loads((raw / "replay" / "replay.json").read_text(encoding="utf-8"))
    id_bad = verify_identities(replay, rc.parent, json.loads(ident.stdout), buildlayout.piece("corpus"))
    after = verify_inputs(c)
    gained = sorted(set(lab_listing(c)) ^ set(listing_before))
    after += [f"the lab's writable places changed: {g}" for g in gained]
    head = run(["git", "-C", HERE.parent.parent, "rev-parse", "HEAD"])
    dirty = run(["git", "-C", HERE.parent.parent, "status", "--porcelain", "--untracked-files=no"])
    meta = {
        "schema": 1, "control": str(control),
        # the head this recording was made at: compare.py applies only allow entries scoped to recording A's head
        "head": head.stdout.strip() if head.returncode == 0 else None,
        "treeClean": dirty.returncode == 0 and not dirty.stdout.strip(), "configuration": buildlayout.configuration(), "build": str(buildlayout.root()),
        "replayFolder": str((raw / "replay").resolve()),
        "inputs": {"verified": True, "manifestSha256": sha_file(control), "unchangedAfter": not after, "changedAfter": after},
        "identitiesRecomputed": {"ok": not id_bad, "faults": id_bad},
        "coreDllSha256": core_dll_hashes(),
    }
    (out / "recording.json").write_text(json.dumps(meta, indent=1), encoding="utf-8")
    print(f"recorded {out}: {len(replay['calls'])} calls and states, {len(replay['identities'])} identities; "
          f"inputs unchanged after: {not after}; identities recomputed: {'ok' if not id_bad else id_bad}")
    return 0 if not after and not id_bad else 1


def pin(out: Path, control: Path) -> int:
    """Read the lab once and write the control's pinned section: the profile's files, the plugins the order loads (from
    the identity the probes' rule resolves), the file providing the reference's model, and the rulebook."""
    c = json.loads(control.read_text(encoding="utf-8"))
    c.pop("pinned", None)
    out.mkdir(parents=True, exist_ok=True)
    rc = buildlayout.runcontrol()
    s = script(c)
    s["calls"] = [x for x in s["calls"] if x["name"] in ("records-placement", "records-base-model", "asset-status")]
    (out / "pin-script.json").write_text(json.dumps(s, indent=1), encoding="utf-8")
    r = run([rc, "tool-replay", "--script", out / "pin-script.json", "--out", out / "pin-replay"], dict(os.environ, SKYWRIGHT_RUNLOG_DIR=str(out / "runlog")))
    if r.returncode != 0:
        raise Refused(f"runcontrol tool-replay exited {r.returncode}: {(r.stderr or r.stdout).strip()[-400:]}")
    replay = json.loads((out / "pin-replay" / "replay.json").read_text(encoding="utf-8"))
    ident = replay["identities"][0]
    plugins = {}
    for i in replay["identities"]:
        if i["refused"]:
            raise Refused(f"identity {i['name']} was refused ({i.get('reason')}); pin a control whose profiles resolve.")
        for x in i["plugins"]:
            plugins[x["name"]] = {"path": x["path"], "sha256": x["sha256"]}
    asset = json.loads(json.loads((out / "pin-replay" / "calls" / "03-asset-status.txt").read_text(encoding="utf-8"))["result"]["content"][0]["text"])
    winner = asset["results"][0]["winner"]
    p = paths(c)
    places = [p["data"] / winner["name"]] + [p["mods"] / pr.split(":", 1)[1] / winner["name"] for pr in ident["providers"] if pr.startswith("mod:")]
    provider = next((x for x in places if x.is_file()), None)
    if provider is None:
        raise Refused(f"the model's provider {winner['name']} is not a file in Data or an enabled mod folder; name a reference with a model in an archive or loose file.")
    pf = {n: sha_file(f) for n, f in profile_files(c).items()}
    c["pinned"] = {
        "profileFiles": pf,
        "plugins": plugins,
        "assets": {c["edit"]["model"]: {"path": str(provider), "sha256": sha_file(provider)}},
        "rulebook": sha_file(buildlayout.piece("corpus")),
    }
    control.write_text(json.dumps(c, indent=2, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n")
    print(f"pinned {len(pf)} profile and instance files, {len(plugins)} plugins, the model's provider {provider} and the rulebook into {control}")
    return 0


# the assemblies the binder's identity names, in its order (SkyWright.Patch's HousecarlCalls.AssemblyPaths)
BINDER_ASSEMBLIES = ("SkyWright.Patch.dll", "SkyWright.Core.dll", "SkyWright.RunLog.dll")


def self_test(rec: Path) -> int:
    """The identity checks detect tampering, on a real recording made by this build: as recorded they hold, over the
    binder's three assemblies; a copy of each loaded assembly and of the rulebook with one byte changed, and a controller digest other than the folder's,
    each fail."""
    import shutil
    import tempfile
    replay = json.loads((rec / "raw" / "replay" / "replay.json").read_text(encoding="utf-8"))
    package = json.loads((rec / "raw" / "identity-runcontrol.json").read_text(encoding="utf-8"))
    rc, corpus = buildlayout.runcontrol().parent, buildlayout.piece("corpus")
    failures = []

    def check(name: str, cond: bool):
        print(("ok    " if cond else "FAIL  ") + name)
        if not cond:
            failures.append(name)
    check("the recorded identities hold against the files the run loaded", verify_identities(replay, rc, package, corpus) == [])
    # the binder's identity covers the patch layer, the core and the run log (AtomicFile commits every patch write)
    names = [Path(x["path"]).name for x in replay["binder"]["assemblies"]]
    check(f"the binder's identity covers {', '.join(BINDER_ASSEMBLIES)}", names == list(BINDER_ASSEMBLIES))
    with tempfile.TemporaryDirectory() as t:
        for a in [Path(x["path"]) for x in replay["binder"]["assemblies"]] + [corpus]:
            copy = Path(t) / a.name
            shutil.copyfile(a, copy)
            b = bytearray(copy.read_bytes()); b[len(b) // 2] ^= 0xFF; copy.write_bytes(bytes(b))
            faults = verify_identities(replay, rc, package, corpus, files={a.name: copy})
            check(f"one changed byte in {a.name} is detected", len(faults) == 1 and a.name in faults[0])
    check("a controller digest other than its folder's is detected",
          len(verify_identities(replay, rc, dict(package, digest="folder:" + "0" * 64), corpus)) == 1)
    print(f"{len(failures)} failure(s)")
    return 1 if failures else 0


def main(argv: list[str]) -> int:
    import argparse
    ap = argparse.ArgumentParser(prog="record.py", description="Record one tier-2 recording on the pinned lab control.")
    ap.add_argument("--out", type=Path, help="a new folder for the recording (or, with --pin, for the pinning read)")
    ap.add_argument("--control", type=Path, default=CONTROL, help="the control file (default tier2/lab-control.json)")
    ap.add_argument("--config", choices=["Release", "Debug"], help="the build configuration to run (default SKYWRIGHT_CONFIG, else Release)")
    ap.add_argument("--pin", action="store_true", help="read the lab once and write the control's pinned hashes")
    ap.add_argument("--self-test", type=Path, metavar="RECORDING", help="show the identity checks detect tampering, on a recording of this build")
    a = ap.parse_args(argv)
    if a.config:
        os.environ["SKYWRIGHT_CONFIG"] = a.config
    if a.self_test:
        return self_test(a.self_test)
    if a.out is None:
        print("record.py needs --out DIR, a new folder for the recording.", file=sys.stderr)
        return 2
    try:
        return pin(a.out, a.control) if a.pin else record(a.out, a.control)
    except Refused as r:
        print(str(r), file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))

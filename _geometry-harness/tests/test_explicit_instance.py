"""Known answers for the explicit-instance rule in `_shared/HarnessTarget.cs`.

    python _geometry-harness/tests/test_explicit_instance.py

Probe inputs come only from flags or the environment supplied for the run. Harness config variables, whether
old or new, must not supply defaults or cause a refusal. Test real probes over empty temporary instances;
never read an installed game or mod list. Release builds are required, never skipped.
"""
from __future__ import annotations

import os
import shutil
import subprocess
import sys
import tempfile
import json
import re
from pathlib import Path

HERE = Path(__file__).resolve().parent
HARNESS = HERE.parent
sys.path.append(str(HARNESS))
import buildlayout  # noqa: E402  where the build put each program
import renamed_environment  # the one old/new setting map
FAILURES, PASSED = [], []

REFUSALS = ("instance-not-explicit", "instance-env-persistent")


def check(ok: bool, label: str, detail: str = "") -> None:
    (PASSED if ok else FAILURES).append(label)
    print(("PASS " if ok else "FAIL ") + label + ("" if ok or not detail else "\n      " + detail.replace("\n", "\n      ")))


def exe(name: str) -> Path:
    return buildlayout.program(name)


def run(probe: str, args: list[str], tmp: Path, env_extra: dict[str, str] | None = None) -> tuple[int, str]:
    absent = {'SKYWRIGHT_MO2_INSTANCE', 'SKYWRIGHT_MO2_PROFILE', 'SKYWRIGHT_TEST_PERSISTED_INSTANCE', 'SKYWRIGHT_GAME_PATH'}
    absent.update(renamed_environment.NAMES[n] for n in tuple(absent))
    env = {k: v for k, v in os.environ.items() if k not in absent}
    env["SKYWRIGHT_HARNESS_CONFIG"] = str(tmp / "harness.json")
    env["HOUSECARL_HARNESS_CONFIG"] = str(tmp / "old-harness.json")
    env["SKYWRIGHT_RUNLOG_DIR"] = str(tmp / "runlog")
    env.update(env_extra or {})
    try:
        p = subprocess.run([str(exe(probe))] + args, env=env, capture_output=True, text=True,
                           encoding="utf-8", errors="replace", timeout=90)
        return p.returncode, (p.stdout or "") + (p.stderr or "")
    except subprocess.TimeoutExpired as ex:
        return -1, f"timeout: {ex}"


def refusals_in(text: str) -> list[str]:
    return [r for r in REFUSALS if r in text]


def main() -> int:
    for probe in ("switchprobe", "geoprobe", "corridorprobe"):
        if not exe(probe).exists():
            check(False, f"{probe} Release build exists", str(exe(probe)))
    if FAILURES:
        return 1

    tmp = Path(tempfile.mkdtemp(prefix="hc-explicit-instance-"))
    try:
        cfg_inst, cfg_game = tmp / "cfgInstance", tmp / "cfgGame"
        other_inst, other_game = tmp / "otherInstance", tmp / "otherGame"
        for d in (cfg_inst / "profiles" / "CfgProf", cfg_game / "Data",
                  other_inst / "profiles" / "OtherProf", other_game / "Data"):
            d.mkdir(parents=True)
        (tmp / "harness.json").write_text(json.dumps({
            "instance": cfg_inst.as_posix(), "profile": "CfgProf", "game": cfg_game.as_posix()}), encoding="utf-8")

        # Config contents cannot provide any part of the operation's setup, even for a matching instance.
        for probe in ("switchprobe", "geoprobe"):
            code, out = run(probe, [], tmp)
            check(code == 2 and refusals_in(out) == ["instance-not-explicit"] and "harness.json" not in out,
                  f"K1 {probe}: no explicit instance, config ignored", f"exit {code}\n{out[-1500:]}")
        for inst in (cfg_inst, other_inst):
            code, out = run("switchprobe", ["--instance", str(inst)], tmp)
            check(code == 2 and "No game directory given for this run" in out,
                  f"K2/K3 missing game is not taken from config for {inst.name}", f"exit {code}\n{out[-1500:]}")
        code, out = run("switchprobe", ["--instance", str(cfg_inst), "--game", str(cfg_game)], tmp)
        check(code == 2 and "No MO2 profile name given for this run" in out,
              "K4 missing profile is not taken from config", f"exit {code}\n{out[-1500:]}")

        # Either variable alone, or both, can name a valid, invalid or missing file without affecting a real census.
        valid = tmp / "valid-config.json"
        valid.write_text(json.dumps({"instance": str(cfg_inst), "game": str(cfg_game), "profile": "CfgProf"}))
        invalid = tmp / "invalid-config.json"
        invalid.write_text("{broken JSON")
        for config in (valid, invalid, tmp / "absent-config.json"):
            for old, new in ((str(config), ""), ("", str(config)), (str(config), str(config))):
                code, out = run("switchprobe", ["--instance", str(other_inst), "--game", str(other_game),
                                                "--profile", "OtherProf"], tmp,
                                {"HOUSECARL_HARNESS_CONFIG": old, "SKYWRIGHT_HARNESS_CONFIG": new})
                check(code == 0 and "load order: 0 plugins" in out and "HARNESS_CONFIG" not in out,
                      f"config ignored: {config.name}, old={bool(old)}, new={bool(new)}", f"exit {code}\n{out[-1500:]}")

        # K5 — everything explicit: no refusal; the probe goes on exactly as before.
        code, out = run("switchprobe", ["--instance", other_inst.as_posix(), "--game", other_game.as_posix(),
                                        "--profile", "OtherProf"], tmp)
        check(not refusals_in(out) and "load order:" in out, "K5 switchprobe: --instance, --game, --profile all given -> no refusal",
              f"exit {code}\n{out[-1500:]}")
        code, out = run("geoprobe", [], tmp, {"SKYWRIGHT_MO2_INSTANCE": other_inst.as_posix(),
                                               "SKYWRIGHT_GAME_PATH": other_game.as_posix(),
                                               "SKYWRIGHT_MO2_PROFILE": "OtherProf"})
        check(not refusals_in(out), "K5 geoprobe: instance, game, profile all in the environment -> no refusal",
              f"exit {code}\n{out[-1500:]}")

        # K13 — the explicit, empty instance of K5 is a valid empty census: no switches. switchprobe must finish with
        # exit 0, zero switches, deepest chain 0, its closing lines and a complete --json, with the trigger map on
        # (the default) and off. The unchanged tree threw InvalidOperationException ("Sequence contains no elements")
        # from Max over the empty switch list after printing the load order (task 2026-10-07-switchprobe-empty-census).
        for trig in ("on", "off"):
            emit = tmp / f"census-{trig}.json"
            code, out = run("switchprobe", ["--instance", other_inst.as_posix(), "--game", other_game.as_posix(),
                                            "--profile", "OtherProf", "--triggers", trig, "--json", str(emit)], tmp)
            doc = None
            if emit.exists():
                try:
                    doc = json.loads(emit.read_text(encoding="utf-8"))
                except ValueError:
                    doc = None
            check(code == 0 and "Unhandled exception" not in out and "load order: 0 plugins" in out
                  and re.search(r"switches\s+:\s+0\b", out) is not None and "deepest chain 0;" in out
                  and "Nothing here is verified in game." in out and re.search(r"elapsed [\d.]+s", out) is not None,
                  f"K13 switchprobe --triggers {trig}: empty census -> exit 0, zero switches, deepest chain 0, complete output",
                  f"exit {code}\n{out[-2500:]}")
            check(doc is not None and doc["summary"]["switches"] == 0 and doc["switches"] == []
                  and doc["jointFlips"] == [] and doc["plugins"] == 0
                  and ((doc["summary"]["triggers"] is None) == (trig == "off")),
                  f"K13 switchprobe --triggers {trig}: empty census -> complete --json with zero switches",
                  f"json {'missing' if not emit.exists() else 'unreadable' if doc is None else json.dumps(doc)[:800]}")

        # K7 — a probe that requires its GAME before its instance (corridorprobe) and is given neither: the refusal
        # still names the missing instance, not the game. The unchanged tree read the config's game folder.
        code, out = run("corridorprobe", ["map", "SomeCell"], tmp)
        check(code == 2 and refusals_in(out) == ["instance-not-explicit"],
              "K7 corridorprobe: game required first, no instance -> refused instance-not-explicit (and says how to name the game)",
              f"exit {code}\n{out[-1500:]}")

        # K9 — the instance alone: the run names its game and profile in the environment but no instance, and the
        # config names only an instance. Nothing is withheld, so this pins the instance getter itself (K1 is also
        # caught by the game/profile withholding). The unchanged tree read the config's instance.
        (tmp / "harness.json").write_text(json.dumps({"instance": cfg_inst.as_posix()}), encoding="utf-8")
        for probe in ("switchprobe", "geoprobe"):
            code, out = run(probe, [], tmp, {"SKYWRIGHT_GAME_PATH": other_game.as_posix(),
                                             "SKYWRIGHT_MO2_PROFILE": "CfgProf"})
            check(code == 2 and refusals_in(out) == ["instance-not-explicit"],
                  f"K9 {probe}: game and profile named, instance not -> refused instance-not-explicit",
                  f"exit {code}\n{out[-1500:]}")

        # K10 — SKYWRIGHT_MO2_INSTANCE counts only when set for THIS run. A value equal to the one persisted at User or
        # Machine level is a default by another name: refused instance-env-persistent. The persisted value is faked
        # through the SKYWRIGHT_TEST_PERSISTED_INSTANCE seam (it can only add a persisted value), so nothing is
        # written to the registry. The tree before this rule accepted it.
        run_env = {"SKYWRIGHT_MO2_INSTANCE": other_inst.as_posix(), "SKYWRIGHT_GAME_PATH": other_game.as_posix(),
                   "SKYWRIGHT_MO2_PROFILE": "OtherProf"}
        for level in ("User", "Machine"):
            code, out = run("geoprobe", [], tmp, {**run_env,
                                                  "SKYWRIGHT_TEST_PERSISTED_INSTANCE": f"{level}={other_inst.as_posix()}"})
            check(code == 2 and refusals_in(out) == ["instance-env-persistent"] and "--instance" in out,
                  f"K10 geoprobe: instance variable equals the {level}-level value -> refused instance-env-persistent",
                  f"exit {code}\n{out[-1500:]}")
        # K11 — the per-run handoff (evalrun's child_env) keeps working: a persisted value that differs from the run's.
        code, out = run("geoprobe", [], tmp, {**run_env,
                                              "SKYWRIGHT_TEST_PERSISTED_INSTANCE": f"User={cfg_inst.as_posix()}"})
        check(not refusals_in(out), "K11 geoprobe: run value differs from the persisted one -> accepted, no refusal",
              f"exit {code}\n{out[-1500:]}")
        # K12 — --instance on the command line wins over a persisted variable: no refusal.
        code, out = run("switchprobe", ["--instance", other_inst.as_posix(), "--game", other_game.as_posix(),
                                        "--profile", "OtherProf"], tmp,
                        {**run_env, "SKYWRIGHT_TEST_PERSISTED_INSTANCE": f"User={other_inst.as_posix()}"})
        check(not refusals_in(out) and "load order:" in out,
              "K12 switchprobe: --instance given, variable persisted -> flag used, no refusal", f"exit {code}\n{out[-1500:]}")

    finally:
        shutil.rmtree(tmp, ignore_errors=True)

    print(f"\n{len(PASSED)} passed, {len(FAILURES)} failed")
    return 1 if FAILURES else 0


if __name__ == "__main__":
    sys.exit(main())

"""Read MO2 folder settings through SkyWright.Core's read-only CLI bridge.

Python owns no INI parser or default-layout rule. Module callers pass their lookprobe
from their build marker; app callers use orderprobe from SkyWright's marker.
"""
from __future__ import annotations

import json
from pathlib import Path
import subprocess
import sys

import buildlayout

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "scripts"))
import runlog  # noqa: E402  (no_window: the reader opens no console window of its own)


def configuration(instance, profile=None, game=None, *, program=None) -> dict:
    exe = Path(program) if program is not None else buildlayout.program("orderprobe")
    if not exe.is_file():
        raise ValueError(f"The MO2 folder reader is not built at {exe}; run scripts/build.ps1.")
    argv = [str(exe), "--mo2-folders-json", str(instance)]
    if profile is not None:
        argv += ["--profile", str(profile)]
    if game is not None:
        argv += ["--game", str(game)]
    try:
        result = subprocess.run(argv, capture_output=True, text=True, encoding="utf-8", errors="strict", timeout=30,
                                creationflags=runlog.no_window())
    except (OSError, subprocess.TimeoutExpired, UnicodeError) as ex:
        raise ValueError(f"The MO2 folder reader could not finish: {ex}; check the instance and build.") from ex
    if result.returncode:
        raise ValueError(result.stderr.strip() or f"The MO2 folder reader exited {result.returncode}; check the instance in MO2.")
    try:
        answer = json.loads(result.stdout)
        f = answer["folders"]
        answer["folders"] = {key: Path(f[name]) for key, name in
                             (("instance", "InstanceDir"), ("mods", "ModsDir"),
                              ("profiles", "ProfilesDir"), ("overwrite", "OverwriteDir"))}
        return answer
    except (ValueError, KeyError, TypeError) as ex:
        raise ValueError("The MO2 folder reader returned an incomplete answer; rebuild SkyWright.") from ex


def folders(instance, *, program=None) -> dict[str, Path]:
    return configuration(instance, program=program)["folders"]

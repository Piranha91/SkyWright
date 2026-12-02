"""Renamed SkyWright settings: refuse an old-only value before choosing a default.

External houseCARL settings and runlog's selected-store policy retain their own owners.
"""
from __future__ import annotations
import os

NAMES = {
    "SKYWRIGHT_HARNESS_CONFIG": "HOUSECARL_HARNESS_CONFIG",
    "SKYWRIGHT_MO2_INSTANCE": "HOUSECARL_MO2_INSTANCE",
    "SKYWRIGHT_MO2_PROFILE": "HOUSECARL_MO2_PROFILE",
    "SKYWRIGHT_GAME_PATH": "HOUSECARL_GAME_PATH",
    "SKYWRIGHT_SEARCH_ROOTS": "HOUSECARL_SEARCH_ROOTS",
    "SKYWRIGHT_DOWNLOAD_POOL": "HOUSECARL_DOWNLOAD_POOL",
    "SKYWRIGHT_SEVENZIP": "HOUSECARL_SEVENZIP",
    "SKYWRIGHT_FIXTURE_GAME": "HOUSECARL_FIXTURE_GAME",
    "SKYWRIGHT_PRIMITIVE_SOLIDITY": "HOUSECARL_PRIMITIVE_SOLIDITY",
    "SKYWRIGHT_RECORD_READER_CMD": "HOUSECARL_RECORD_READER_CMD",
    "SKYWRIGHT_RUNCONTROL": "HOUSECARL_RUNCONTROL",
    "SKYWRIGHT_WINSTATE_DUMP": "HOUSECARL_WINSTATE_DUMP",
    "SKYWRIGHT_VERIFY_MASK_CACHE": "HOUSECARL_VERIFY_MASK_CACHE",
    "SKYWRIGHT_DEADLINE_EVIDENCE_DIR": "HOUSECARL_DEADLINE_EVIDENCE_DIR",
    "SKYWRIGHT_EVALRUN_DEMO_BUNDLE": "HOUSECARL_EVALRUN_DEMO_BUNDLE",
    "SKYWRIGHT_TEST_OVERLAPPROBE": "HOUSECARL_TEST_OVERLAPPROBE",
    "SKYWRIGHT_TEST_CANDIDATE": "HOUSECARL_TEST_CANDIDATE",
    "SKYWRIGHT_TEST_SCOPE_MANIFEST": "HOUSECARL_TEST_SCOPE_MANIFEST",
    "SKYWRIGHT_TEST_CAPTURED_MANIFEST": "HOUSECARL_TEST_CAPTURED_MANIFEST",
    "SKYWRIGHT_TEST_P111_FIXTURE": "HOUSECARL_TEST_P111_FIXTURE",
    "SKYWRIGHT_TEST_PERSISTED_INSTANCE": "HOUSECARL_HARNESS_TEST_PERSISTED_INSTANCE",
    "SKYWRIGHT_TEST_HARNESS": "HOUSECARL_EVALRUN_TEST_HARNESS",
    "SKYWRIGHT_DATA_DIR": "HOUSECARL_DATA_DIR",
}


def refusal(name: str, environment=None) -> str | None:
    env = os.environ if environment is None else environment
    old = NAMES.get(name)
    if old and (env.get(old) or "").strip() and not (env.get(name) or "").strip():
        if name == "SKYWRIGHT_DATA_DIR":
            return f"{old} is set but SkyWright now reads {name}; set {name} as well and keep {old} for houseCARL."
        return f"{old} is set but SkyWright now reads {name}; rename the setting and try again."
    return None


def suppress(env: dict, *names: str) -> dict:
    """Take these owned settings out of a child's environment `env` under their new and old names, so a child on a
    machine that still sets the old name is not refused as old-only. Changes only the mapping given; returns it."""
    for name in names:
        if name not in NAMES:
            raise ValueError(f"{name} is not a renamed SkyWright setting; only those can be suppressed for a child.")
        env.pop(name, None)
        env.pop(NAMES[name], None)
    return env


def read(name: str, default=None, *, environment=None):
    env = os.environ if environment is None else environment
    if why := refusal(name, env):
        raise SystemExit(why)
    return env.get(name, default)

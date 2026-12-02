"""Renamed settings through their real selectors and command boundaries; no game or provider."""
from __future__ import annotations

import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

HARNESS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(HARNESS))
import buildlayout


class RenamedConsumers(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="sw-renamed-")
        self.root = Path(self.temp.name)
        self.env = {k: v for k, v in os.environ.items()
                    if not k.startswith(("HOUSECARL_", "SKYWRIGHT_", "HouseCarl__", "WB_"))}
        self.env["SKYWRIGHT_RUNLOG_DIR"] = str(self.root / "runs")
        self.env["PYTHONPATH"] = str(HARNESS)

    def tearDown(self):
        self.temp.cleanup()

    def run_command(self, argv, additions, stdin=""):
        return subprocess.run(list(map(str, argv)), env=self.env | additions, input=stdin,
                              capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=60)

    def refusal(self, result, old, new, code):
        self.assertEqual(result.returncode, code, result.stdout + result.stderr)
        lines = [line for line in result.stderr.splitlines() if line.strip()]
        self.assertEqual(len(lines), 1, result.stderr)
        self.assertIn(f"{old} is set but SkyWright now reads {new}", lines[0])
        if new == "SKYWRIGHT_DATA_DIR":
            self.assertEqual(lines[0], f"{old} is set but SkyWright now reads {new}; set {new} as well and keep {old} for houseCARL.")
        self.assertNotIn("Traceback", result.stderr)
        self.assertNotIn("Unhandled exception", result.stderr)

    def test_suppressed_for_a_child_under_both_names_and_old_only_still_refused(self):
        import renamed_environment as RE
        old = RE.NAMES["SKYWRIGHT_MO2_INSTANCE"]
        child = {"SKYWRIGHT_MO2_INSTANCE": "inst", old: "inst", "OTHER": "kept"}
        self.assertIs(RE.suppress(child, "SKYWRIGHT_MO2_INSTANCE"), child)
        self.assertEqual(child, {"OTHER": "kept"})
        self.assertIsNone(RE.refusal("SKYWRIGHT_MO2_INSTANCE", child))
        self.assertEqual(RE.refusal("SKYWRIGHT_MO2_INSTANCE", {old: "inst"}),
                         f"{old} is set but SkyWright now reads SKYWRIGHT_MO2_INSTANCE; rename the setting and try again.")
        with self.assertRaises(ValueError):
            RE.suppress({}, "SKYWRIGHT_RUNLOG_DIR")

    def test_python_selectors_refuse_old_and_choose_explicit_new_build(self):
        alternate = self.root / "alternate.exe"
        alternate.touch()
        cases = [
            ("HOUSECARL_RUNCONTROL", "SKYWRIGHT_RUNCONTROL",
             "import evalbase; print(evalbase.runcontrol_exe(None))"),
            ("HOUSECARL_TEST_OVERLAPPROBE", "SKYWRIGHT_TEST_OVERLAPPROBE",
             "import runpy; print(runpy.run_path(%r)['EXE'])" % str(HARNESS / "tests/test_declared_cell_presence.py")),
            ("HOUSECARL_EVALRUN_TEST_HARNESS", "SKYWRIGHT_TEST_HARNESS",
             "import runpy; print(runpy.run_path(%r)['REAL_HARNESS'])" % str(HARNESS / "tests/test_evalrun.py")),
        ]
        for old, new, code in cases:
            with self.subTest(setting=new):
                self.refusal(self.run_command([sys.executable, "-c", code], {old: "old-build"}), old, new, 1)
                for extra in ({new: str(alternate)}, {old: "old-build", new: str(alternate)}):
                    result = self.run_command([sys.executable, "-c", code], extra)
                    self.assertEqual(result.returncode, 0, result.stderr)
                    self.assertEqual(Path(result.stdout.strip()), alternate)

    def test_sweep_old_instance_refuses_before_output(self):
        old, new = "HOUSECARL_MO2_INSTANCE", "SKYWRIGHT_MO2_INSTANCE"
        out = self.root / "sweep"
        result = self.run_command(["powershell", "-NoProfile", "-File", HARNESS / "differential-sweep.ps1",
                                   "-OutDir", out, "Synthetic.esp"], {old: "old-instance"})
        self.refusal(result, old, new, 2)
        self.assertFalse(out.exists())

    def test_mask_setting_reaches_real_cache_command_before_output(self):
        argv = [buildlayout.program("viewprobe"), "--mask-evidence-selftest", self.root / "masks"]
        old, new = "HOUSECARL_VERIFY_MASK_CACHE", "SKYWRIGHT_VERIFY_MASK_CACHE"
        self.refusal(self.run_command(argv, {old: "1"}), old, new, 2)
        self.assertFalse((self.root / "masks").exists())
        for extra, wanted in (({new: "1"}, True), ({old: "1", new: "0"}, False)):
            result = self.run_command(argv, extra)
            self.assertEqual(result.returncode, 0, result.stderr)
            doc = json.loads(result.stdout)
            self.assertEqual(doc["verifyRequested"], wanted)
            selected = doc["environmentSelectedCache"]
            self.assertEqual(selected["verified"] > 0, wanted)
            self.assertEqual(selected["mismatches"] > 0, wanted)
            self.assertEqual(selected["fileMatchesItsOwnMask"], wanted)
            self.assertGreater(doc["verifyOnHealthyCache"]["verified"], 0)
            self.assertGreater(doc["verifyCatchesALyingKey"]["mismatches"], 0)

    def test_harness_old_config_is_refused_before_default_selection(self):
        old, new = "HOUSECARL_HARNESS_CONFIG", "SKYWRIGHT_HARNESS_CONFIG"
        cfg = self.root / "harness.json"
        cfg.write_text(json.dumps({"instance": str(self.root), "game": str(self.root / "game"), "profile": "Named"}))
        argv = [buildlayout.program("geoprobe")]
        # Instance is deliberately absent. A valid new config must reach the existing explicit-instance refusal.
        self.refusal(self.run_command(argv, {old: str(cfg)}), old, new, 2)
        for extra in ({new: str(cfg)}, {old: "absent-old.json", new: str(cfg)}):
            result = self.run_command(argv, extra)
            self.assertEqual(result.returncode, 2, result.stderr)
            self.assertIn("instance-not-explicit", result.stderr)
            self.assertIn(str(cfg), result.stderr)
            self.assertIn(str(self.root), result.stderr)
            self.assertNotIn("absent-old.json", result.stderr)
            self.assertNotIn("HOUSECARL_HARNESS_CONFIG", result.stderr)

    def test_private_reader_old_data_refuses_new_data_opens_and_legacy_bytes_stay(self):
        legacy = self.root / "legacy"
        legacy.mkdir()
        sentinel = legacy / "houseCARL.user.json"
        sentinel.write_bytes(b"legacy settings\r\n")
        before = sentinel.read_bytes(), sentinel.stat().st_mtime_ns
        folders = {key: str(self.root / part) for key, part in (
            ("HouseCarl__DataDir", "Data"), ("HouseCarl__ModsDir", "mods"), ("HouseCarl__ProfileDir", "profile"))}
        for path in folders.values():
            Path(path).mkdir()
        argv = [buildlayout.program("runcontrol"), "record-reader"]
        old, new = "HOUSECARL_DATA_DIR", "SKYWRIGHT_DATA_DIR"
        request = json.dumps({"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {}}) + "\n"
        self.refusal(self.run_command(argv, folders | {old: str(legacy)}, request), old, new, 2)
        for suffix, extra in (("new", {}), ("both", {old: str(legacy)})):
            store = self.root / suffix
            result = self.run_command(argv, folders | extra | {new: str(store)}, request)
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertEqual(json.loads(result.stdout)["result"]["serverInfo"]["name"], "SkyWright record reader")
            self.assertTrue(store.is_dir())
        self.assertEqual((sentinel.read_bytes(), sentinel.stat().st_mtime_ns), before)
        self.assertEqual(list(legacy.iterdir()), [sentinel])


if __name__ == "__main__":
    unittest.main()

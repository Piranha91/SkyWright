"""Explicit switch-flip script providers, using private stubs and no game or profile changes."""
import argparse
import contextlib
import hashlib
import io
import json
import os
import sys
import tempfile
import types
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import switchflip as S


PLAN = {"schemaVersion": 1, "binding": None, "arms": [{"id": "one", "profile": "P1"}],
        "conditions": [{"id": "one", "arm": "one", "arrival": {"cell": "SomeCell"},
                        "windowSeconds": 60, "replicates": 1,
                        "calls": [{"ref": "000ABC:Some.esp", "target": "enabled", "source": "fixture"}]}]}


class SwitchflipProviderTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(prefix="sw-flip-provider-")
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        self.plan = self.root / "plan.json"
        self.plan.write_text(json.dumps(PLAN), encoding="utf-8")
        self.provider = self.root / "provider.py"
        self.provider.write_text("identity = 'explicit'\n", encoding="utf-8")
        self.env = patch.dict(os.environ, {"SKYWRIGHT_RUNLOG_DIR": str(self.root / "runs")})
        self.env.start()
        self.addCleanup(self.env.stop)

    def args(self, provider=None, dry=False):
        return argparse.Namespace(plan=str(self.plan), out=str(self.root / "out"), instance="unused",
                                  lock=str(self.root / "LOCK"), refuse_if=[], evalrun_plan=None, dry=dry,
                                  min_free_gb=0, dbharness=provider, shortcut="unused", game_exe="unused",
                                  port=8920, crash_dir="unused", launch_minutes=1)

    def test_missing_provider_refuses_before_output_idle_or_lock(self):
        output = io.StringIO()
        with patch.object(S, "idle_gate", side_effect=AssertionError("must refuse before the idle gate")), contextlib.redirect_stdout(output):
            self.assertEqual(S.EXIT_REFUSED_INPUT, S.cmd_batch(self.args()))
        self.assertIn("--dbharness", output.getvalue())
        self.assertEqual(1, len(output.getvalue().splitlines()))
        self.assertFalse((self.root / "out").exists())
        self.assertFalse((self.root / "LOCK").exists())

    def test_bad_provider_paths_and_syntax_refuse_without_output(self):
        text = self.root / "provider.txt"
        text.write_text("identity = 1")
        broken = self.root / "broken.py"
        broken.write_text("def broken(:\n")
        for provider in (self.root / "missing.py", self.root, text, broken):
            with self.subTest(provider=provider), contextlib.redirect_stdout(io.StringIO()), patch.object(S, "idle_gate", side_effect=AssertionError("must refuse before idle")):
                self.assertEqual(S.EXIT_REFUSED_INPUT, S.cmd_batch(self.args(str(provider))))
            self.assertFalse((self.root / "out").exists())

    def test_dry_schedule_remains_available_without_provider(self):
        with patch.object(S.machineidle, "check", return_value={"idle": True}), contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(0, S.cmd_batch(self.args(dry=True)))
        self.assertFalse((self.root / "out").exists())

    def test_exact_file_load_ignores_cached_dbharness_and_hashes_executed_bytes(self):
        sibling = self.root / "sw_fixture_helper.py"
        sibling.write_text("value = 'from sibling'\n")
        source = b"import sw_fixture_helper\nidentity = sw_fixture_helper.value\n"
        self.provider = self.provider.with_suffix(".PY")  # path validation accepts Windows' case-insensitive suffix
        self.provider.write_bytes(source)
        cached = types.ModuleType("dbharness")
        cached.identity = "wrong cached module"
        with patch.dict(sys.modules, {"dbharness": cached}):
            db, digest = S.load_dbharness(self.provider)
        self.assertEqual("from sibling", db.identity)
        self.assertEqual(self.provider.resolve(), Path(db.__file__))
        self.assertEqual(hashlib.sha256(source).hexdigest(), digest)
        sys.modules.pop("sw_fixture_helper", None)
        self.assertNotIn(str(self.root), sys.path)

    def test_launch_dependency_failure_precedes_folder_and_profile_access(self):
        args = argparse.Namespace(dbharness=None, folder=str(self.root / "launch"))
        with contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(S.EXIT_REFUSED_INPUT, S.cmd_launch(args))
        self.assertFalse((self.root / "launch").exists())

    def test_batch_passes_canonical_provider_to_child_without_launching(self):
        import runlog
        jobs = []

        class Captured(Exception):
            pass

        class StubRunner:
            def __init__(self, *args, **kwargs):
                pass

            def run(self, requested):
                jobs.extend(requested)
                raise Captured()

        with patch.object(runlog, "Runner", StubRunner), patch.object(S, "idle_gate", return_value={"idle": True}), contextlib.redirect_stdout(io.StringIO()):
            with self.assertRaises(Captured):
                S.cmd_batch(self.args(str(self.provider.parent / "." / self.provider.name)))
        self.assertEqual(1, len(jobs))
        argv = jobs[0]["argv"]
        self.assertEqual(str(self.provider.resolve()), argv[argv.index("--dbharness") + 1])
        self.assertFalse((self.root / "LOCK").exists())

    def test_import_failure_refuses_before_output_or_profile_access(self):
        self.provider.write_text("raise RuntimeError('missing dependency\\ncheck the skill')\n")
        args = argparse.Namespace(dbharness=str(self.provider), plan=str(self.plan),
                                  plan_sha=S.sha256_file(self.plan), condition="one", evalrun_plan=None,
                                  folder=str(self.root / "launch"))
        output = io.StringIO()
        with patch.object(S.mo2folders, "folders", side_effect=AssertionError("no profile access")), contextlib.redirect_stdout(output):
            self.assertEqual(S.EXIT_REFUSED_INPUT, S.cmd_launch(args))
        self.assertIn("--dbharness", output.getvalue())
        self.assertEqual(1, len(output.getvalue().splitlines()))
        self.assertFalse((self.root / "launch").exists())


if __name__ == "__main__":
    unittest.main()

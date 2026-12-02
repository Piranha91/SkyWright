"""Reader command selection through the module entry points, with explicit overrides kept intact."""
import os
import contextlib
import io
import json
import sys
import tempfile
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
import skywright_paths as SW
import buildlayout
import renamed_environment
import evalrecords as ER
import evalpipeline as EP
import modcensus as MC
import orderpass_records as ORP


class ReaderDefaultsTests(unittest.TestCase):
    def setUp(self):
        env = patch.dict(os.environ)
        env.start()
        self.addCleanup(env.stop)
        renamed_environment.suppress(os.environ, "SKYWRIGHT_RECORD_READER_CMD")

    def test_owned_program_and_verb_including_a_path_with_spaces(self):
        path = Path("C:/a build/Tools/runcontrol/runcontrol.exe")
        with patch.object(buildlayout, "program", return_value=path):
            self.assertEqual([str(path), "record-reader"], ER.reader_argv(SW.reader_command()))

    def test_explicit_then_environment_then_owned(self):
        owned = SW.reader_command()
        self.assertEqual([str(buildlayout.program("runcontrol")), "record-reader"], ER.reader_argv(owned))
        os.environ["SKYWRIGHT_RECORD_READER_CMD"] = '"C:/other reader/server.exe" --stdio'
        self.assertEqual(os.environ["SKYWRIGHT_RECORD_READER_CMD"], SW.reader_command())
        self.assertEqual("explicit --args", SW.reader_command("explicit --args"))
        self.assertEqual("machine --args", EP.reader_cmd(SimpleNamespace(machine={"readerCmd": "machine --args"})))
        self.assertEqual(os.environ["SKYWRIGHT_RECORD_READER_CMD"], EP.reader_cmd(SimpleNamespace(machine={})))

    def test_capture_and_census_parsers_take_the_default_and_explicit_commands(self):
        entries = [(ER, "cmd_capture", ["capture", "--run", "r", "--baseline-from", "b", "--data", "d", "--mods", "m", "--out", "o"]),
                   (MC, "run_census", ["run", "--candidates", "c", "--instance", "i", "--profile", "p", "--game", "g", "--out", "o"])]
        for module, target, argv in entries:
            for override in (None, '"C:/named reader/server.exe" --stdio'):
                with self.subTest(module=module.__name__, override=override), patch.object(module, target, return_value=0) as call:
                    self.assertEqual(0, module.main(argv + (["--reader-cmd", override] if override else [])))
                    self.assertEqual(override or SW.reader_command(), call.call_args.args[0].reader_cmd)

    def test_legacy_warning_names_the_variable_without_echoing_its_value(self):
        os.environ["SKYWRIGHT_RECORD_READER_CMD"] = "private-command-value"
        err = io.StringIO()
        with contextlib.redirect_stderr(err):
            self.assertEqual("private-command-value", SW.reader_command())
        self.assertEqual(1, len(err.getvalue().splitlines()))
        self.assertIn("SKYWRIGHT_RECORD_READER_CMD", err.getvalue())
        self.assertNotIn("private-command-value", err.getvalue())

    def test_explicit_cli_reader_does_not_warn_about_an_unused_environment_default(self):
        os.environ["SKYWRIGHT_RECORD_READER_CMD"] = "unused-command"
        for module, target, argv in [
            (ER, "cmd_capture", ["capture", "--run", "r", "--baseline-from", "b", "--data", "d", "--mods", "m", "--out", "o"]),
            (MC, "run_census", ["run", "--candidates", "c", "--instance", "i", "--profile", "p", "--game", "g", "--out", "o"])]:
            err = io.StringIO()
            with patch.object(module, target, return_value=0), contextlib.redirect_stderr(err):
                self.assertEqual(0, module.main(argv + ["--reader-cmd", "explicit"]))
            self.assertEqual("", err.getvalue())

    def test_orderpass_preserves_legacy_environment_and_explicit_precedence(self):
        import orderleads
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            for name in ("map", "stages"):
                (root / (name + ".json")).write_text("{}", encoding="utf-8")
            os.environ.pop("HOUSECARL_READER", None)
            argv = ["--pass", tmp, "--instance", tmp, "--profile", "P", "--game", tmp]
            cases = [(None, None, None, SW.reader_command()), ("common", None, None, "common"),
                     ("common", "legacy", None, "legacy"), ("common", "legacy", "explicit", "explicit")]
            for common, legacy, explicit, want in cases:
                for name, value in (("SKYWRIGHT_RECORD_READER_CMD", common), ("HOUSECARL_READER", legacy)):
                    if value is None:
                        os.environ.pop(name, None)
                    else:
                        os.environ[name] = value
                err = io.StringIO()
                with patch.object(ORP, "read", return_value={}) as read, patch.object(orderleads, "main", return_value=0), contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(err):
                    self.assertEqual(0, ORP.main(argv + (["--reader", explicit] if explicit else [])))
                    self.assertEqual(want, read.call_args.args[0].reader)
                variable = None if explicit else "HOUSECARL_READER" if legacy else "SKYWRIGHT_RECORD_READER_CMD" if common else None
                if variable:
                    self.assertEqual(1, len(err.getvalue().splitlines()))
                    self.assertIn(variable, err.getvalue())
                else:
                    self.assertEqual("", err.getvalue())

    def test_orderpass_validates_the_executable_separately_from_its_arguments(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            folders = {k: root / k for k in ("profiles", "mods", "overwrite", "instance")}
            command = SW.reader_command()
            a = SimpleNamespace(reader=command, instance=tmp, profile="P", game=tmp, order=None, deadline_min=1)
            with patch.object(ORP.mo2folders, "folders", return_value=folders), patch.object(ER, "write_view"), patch.object(ER, "capture_arm", return_value={}) as capture:
                got = ORP.read(a, root, {"plugins": [], "folders": []})
                self.assertEqual(0, got["exit"], got)
                self.assertEqual(command, capture.call_args.args[3])
                self.assertEqual({}, json.loads((root / "records.json").read_text()))


if __name__ == "__main__":
    unittest.main()

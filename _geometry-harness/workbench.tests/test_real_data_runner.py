"""Failure controls for the real-data launcher; no lab data or dotnet needed."""
import copy
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import Mock, patch

import test_real_data as runner


class RunnerTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        env = {}
        pins = []
        for key, kind in runner.INPUTS.items():
            path = self.root / key
            if kind == "name":
                env[key] = "Test"
                continue
            if kind == "dir":
                path.mkdir()
                file = path / ("SCORING-RECEIPT.txt" if key == "WB_RESULTS" else "input")
            else:
                file = path
            file.write_text("{}")
            env[key] = str(path)
            pins.append({"path": str(file), "sha256": runner.sha(file)})
        plugin = self.root / "example.esm"
        plugin.write_bytes(b"known bytes")
        world = Path(env["WB_WORLD_INPUTS_EXPECT"])
        world.write_text(json.dumps({"plugins": [{"path": str(plugin), "sha256": runner.sha(plugin)}]}))
        for pin in pins:
            pin["sha256"] = runner.sha(Path(pin["path"]))
        self.manifest = self.root / "manifest.json"
        self.config = {"schema": 1, "environment": env, "pins": pins}
        self.manifest.write_text(json.dumps(self.config))
        self.assembly = self.root / "build" / "tests.dll"
        self.assembly.parent.mkdir()
        self.assembly.write_bytes(b"assembly")
        self.out = self.root / "out"

    def test_valid_preflight_does_not_create_outputs(self):
        runner.preflight(self.manifest, self.assembly, self.out)
        self.assertFalse(self.out.exists())

    def test_changed_input_refuses_before_starting_dotnet(self):
        Path(self.config["pins"][0]["path"]).write_text("changed")
        with patch.object(runner.subprocess, "Popen") as launch:
            with self.assertRaisesRegex(ValueError, "input changed"):
                runner.run(self.manifest, self.assembly, self.out)
            launch.assert_not_called()
        self.assertFalse(self.out.exists())

    def test_missing_plugin_refuses_before_starting_dotnet(self):
        (self.root / "example.esm").unlink()
        with self.assertRaisesRegex(ValueError, "input file is missing"):
            runner.preflight(self.manifest, self.assembly, self.out)

    def test_output_cannot_be_an_input_descendant_or_existing_folder(self):
        for out in (Path(self.config["environment"]["WB_RESULTS"]) / "new", self.root, self.assembly.parent / "new"):
            with self.subTest(out=out), self.assertRaisesRegex(ValueError, "output must"):
                runner.preflight(self.manifest, self.assembly, out)

    def trx(self):
        ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"
        root = runner.ET.Element("TestRun", xmlns=ns)
        defs = runner.ET.SubElement(root, "TestDefinitions")
        results = runner.ET.SubElement(root, "Results")
        for cls, count in runner.CASES.items():
            for case in range(count):
                key = f"{cls}-{case}"
                test = runner.ET.SubElement(defs, "UnitTest", id=key)
                runner.ET.SubElement(test, "TestMethod", className=cls)
                runner.ET.SubElement(results, "UnitTestResult", testId=key, outcome="Passed")
        summary = runner.ET.SubElement(root, "ResultSummary")
        runner.ET.SubElement(summary, "Counters", total="8", executed="8", passed="8")
        return root

    def test_trx_refuses_skips_missing_cases_wrong_class_and_missing_counters(self):
        root = self.trx()
        file = self.root / "results.trx"
        runner.ET.ElementTree(root).write(file)
        self.assertEqual(runner.CASES, runner.check_trx(file))
        for change in (
            lambda r: r.find("Results")[0].set("outcome", "NotExecuted"),
            lambda r: r.find("Results").remove(r.find("Results")[0]),
            lambda r: r.find("TestDefinitions")[0][0].set("className", "Wrong"),
            lambda r: r.remove(r.find("ResultSummary")),
        ):
            bad = copy.deepcopy(root)
            change(bad)
            runner.ET.ElementTree(bad).write(file)
            with self.assertRaises(ValueError):
                runner.check_trx(file)

    def test_success_records_the_invocation_and_cleans_inherited_test_overrides(self):
        def start(*args, **kwargs):
            self.assertNotIn("WB_CORPUS", kwargs["env"])
            self.assertEqual(str(self.out / "temp"), kwargs["env"]["TEMP"])
            runner.ET.ElementTree(self.trx()).write(self.out / "real-data.trx")
            return Mock(wait=Mock(return_value=0))
        with patch.dict(runner.os.environ, {"WB_CORPUS": "unrelated-corpus"}), patch.object(runner.subprocess, "Popen", side_effect=start):
            self.assertTrue(runner.run(self.manifest, self.assembly, self.out)["passed"])
        self.assertTrue((self.out / "invocation.json").is_file())
        self.assertTrue(runner.read_json(self.out / "result.json")["passed"])

    def test_mutation_during_a_passing_test_is_still_a_failure(self):
        def start(*args, **kwargs):
            runner.ET.ElementTree(self.trx()).write(self.out / "real-data.trx")
            Path(self.config["pins"][0]["path"]).write_text("changed during test")
            return Mock(wait=Mock(return_value=0))
        with patch.object(runner.subprocess, "Popen", side_effect=start):
            with self.assertRaisesRegex(ValueError, "input changed"):
                runner.run(self.manifest, self.assembly, self.out)
        self.assertFalse(runner.read_json(self.out / "result.json")["passed"])

    def test_failed_process_cannot_use_a_passing_trx(self):
        def start(*args, **kwargs):
            runner.ET.ElementTree(self.trx()).write(self.out / "real-data.trx")
            return Mock(wait=Mock(return_value=1))
        with patch.object(runner.subprocess, "Popen", side_effect=start):
            with self.assertRaisesRegex(ValueError, "exited 1"):
                runner.run(self.manifest, self.assembly, self.out)
        self.assertFalse(runner.read_json(self.out / "result.json")["passed"])

    def test_timeout_stops_only_the_child_tree_this_runner_started(self):
        process = Mock(pid=4242)
        process.wait.side_effect = [runner.subprocess.TimeoutExpired("dotnet", 1), 0]
        with patch.object(runner.subprocess, "Popen", return_value=process), patch.object(runner.subprocess, "run") as stop:
            with self.assertRaisesRegex(ValueError, "exceeded 1 seconds"):
                runner.run(self.manifest, self.assembly, self.out, timeout=1)
            if runner.os.name == "nt":
                stop.assert_called_once_with(["taskkill", "/PID", "4242", "/T", "/F"], capture_output=True)
            else:
                process.kill.assert_called_once()
        self.assertFalse(runner.read_json(self.out / "result.json")["passed"])


if __name__ == "__main__":
    unittest.main()

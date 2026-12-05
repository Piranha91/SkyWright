"""Installed provider resolution through the app's owner, without starting any installed provider."""
import json
import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
import skywright_paths as SW
import evalrecords as ER


class HousecarlLaunchTests(unittest.TestCase):
    def setUp(self):
        env = patch.dict(os.environ)
        env.start()
        self.addCleanup(env.stop)
        scratch = tempfile.TemporaryDirectory(prefix="sw-launch-")
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.config = self.root / "client.json"
        self.launch = self.root / "launch.json"
        os.environ.pop("WB_HOUSECARL_LAUNCH", None)
        os.environ["SKYWRIGHT_RECORD_READER_CMD"] = "record-only-must-never-start"

    def locate(self):
        return SW.housecarl_launch(client_config=self.config, working_dir=self.root)

    def test_project_before_user_and_launch_file_before_both(self):
        self.config.write_text(json.dumps({"projects": {str(self.root): {"mcpServers": {"housecarl": {
            "command": "project.exe", "args": ["two words", '{"a":"b"}'], "env": {"KEY": "value"}}}}},
            "mcpServers": {"housecarl": {"command": "user.exe"}}}), encoding="utf-8")
        got = self.locate()
        self.assertEqual(["project.exe", "two words", '{"a":"b"}'], got["argv"])
        self.assertEqual({"KEY": "value"}, got["env"])
        self.assertIn("project", got["from"])
        self.assertEqual("user.exe", SW.housecarl_launch(client_config=self.config, working_dir=self.root / "elsewhere")["argv"][0])
        self.launch.write_text(json.dumps({"command": "override.exe", "args": [], "env": {"REMOVE": None}}), encoding="utf-8")
        os.environ["WB_HOUSECARL_LAUNCH"] = str(self.launch)
        self.assertEqual(["override.exe"], self.locate()["argv"])
        self.assertEqual({"REMOVE": None}, self.locate()["env"])

    def test_launch_inspection_hides_environment_values_until_explicitly_requested(self):
        import buildlayout
        env = {"SW_SECRET": "synthetic-secret-value", "SW_REMOVE": None}
        self.config.write_text(json.dumps({"mcpServers": {"housecarl": {
            "command": "must-not-start.exe", "args": ["two words"], "env": env}}}), encoding="utf-8")
        argv = [str(buildlayout.program("runcontrol")), "housecarl-launch", "--client-config", str(self.config),
                "--working-dir", str(self.root)]
        hidden = subprocess.run(argv, capture_output=True, text=True, encoding="utf-8", timeout=20)
        self.assertEqual(0, hidden.returncode, hidden.stderr)
        self.assertNotIn("synthetic-secret-value", hidden.stdout + hidden.stderr)
        doc = json.loads(hidden.stdout)
        self.assertFalse(doc["envIncluded"])
        self.assertEqual({"SW_SECRET": "<redacted>", "SW_REMOVE": None}, doc["env"])
        included = subprocess.run(argv + ["--include-env"], capture_output=True, text=True, encoding="utf-8", timeout=20)
        self.assertEqual(0, included.returncode, included.stderr)
        full = json.loads(included.stdout)
        self.assertTrue(full["envIncluded"])
        self.assertEqual(env, full["env"])
        self.assertEqual(doc["command"], full["command"])
        self.assertEqual(doc["args"], full["args"])

    def test_missing_unfilled_and_invalid_launches_are_refused_without_starting_anything(self):
        with self.assertRaisesRegex(ValueError, "WB_HOUSECARL_LAUNCH"):
            self.locate()
        os.environ["WB_HOUSECARL_LAUNCH"] = str(self.launch)
        with self.assertRaisesRegex(ValueError, "does not exist"):
            self.locate()
        self.launch.write_text('{"command":"${user_config.command}"}', encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "placeholder"):
            self.locate()
        self.launch.write_text('{bad', encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "check the client launch JSON"):
            self.locate()

    def test_explicit_command_does_not_consult_a_broken_client_descriptor(self):
        os.environ["WB_HOUSECARL_LAUNCH"] = str(self.launch)
        self.assertEqual({"cmd": "named --stdio", "env": {}, "from": "explicit command"}, SW.housecarl_launch("named --stdio"))

    def test_shared_resolver_returns_one_plain_refusal_to_every_caller(self):
        reply = subprocess.CompletedProcess([], 2, "", "REFUSED: no configured provider;\nset WB_HOUSECARL_LAUNCH and retry.\n")
        with patch.object(subprocess, "run", return_value=reply):
            with self.assertRaises(ValueError) as refused:
                self.locate()
            self.assertEqual("no configured provider; set WB_HOUSECARL_LAUNCH and retry.", str(refused.exception))

    def test_malformed_resolver_output_has_a_plain_descriptor_refusal(self):
        for output in ("{bad", "[]", "{}", '{"command": 7, "args": [], "env": {}, "from": "fixture"}',
                       '{"command":"must-not-start", "args": "wrong", "env": {}, "from": "fixture"}'):
            with self.subTest(output=output), patch.object(subprocess, "run", return_value=subprocess.CompletedProcess([], 0, output, "")):
                with self.assertRaisesRegex(ValueError, "launch descriptor is malformed;.*retry"):
                    self.locate()

    def test_real_session_keeps_structured_args_and_environment_removals(self):
        stub = self.root / "provider stub.py"
        stub.write_text('''import json, os, sys
for line in sys.stdin:
    q=json.loads(line)
    if "id" not in q: continue
    result = {"serverInfo":{"name":"fixture","version":"1"}} if q["method"]=="initialize" else {"argv":sys.argv[1:], "keep":os.environ.get("SW_KEEP"), "removed":"SW_REMOVE" not in os.environ}
    print(json.dumps({"jsonrpc":"2.0","id":q["id"],"result":result}), flush=True)
''', encoding="utf-8")
        args = [str(stub), "two words", '{"a":"b"}', "C:\\last\\"]
        self.launch.write_text(json.dumps({"command": sys.executable, "args": args, "env": {"SW_KEEP": "passed", "SW_REMOVE": None}}), encoding="utf-8")
        os.environ["WB_HOUSECARL_LAUNCH"] = str(self.launch)
        os.environ["SW_REMOVE"] = "inherited"
        launch = self.locate()
        session = ER.Session(launch["argv"], launch["env"], "fixture-provider", deadline_s=10)
        try:
            got = session.call("tools/list", {})["result"]
            self.assertEqual(args[1:], got["argv"])
            self.assertEqual("passed", got["keep"])
            self.assertTrue(got["removed"])
        finally:
            session.close()
        self.assertEqual(0, session.p.returncode)
        self.assertTrue(session.p.stdout.closed)


if __name__ == "__main__":
    unittest.main()

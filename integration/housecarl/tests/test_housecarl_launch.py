"""Installed provider resolution through the app's owner, without starting any installed provider."""
import json
import contextlib
import io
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
import modnames
import patchsearch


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
            rows = modnames.fetch_pages([44], None, self.root / "catalog", None)
            self.assertNotIn("REFUSED:", rows[0]["result"])
            self.assertEqual(1, rows[0]["result"].count("retry"))

    def test_malformed_resolver_output_has_a_plain_descriptor_refusal(self):
        for output in ("{bad", "[]", "{}", '{"command": 7, "args": [], "env": {}, "from": "fixture"}',
                       '{"command":"must-not-start", "args": "wrong", "env": {}, "from": "fixture"}'):
            with self.subTest(output=output), patch.object(subprocess, "run", return_value=subprocess.CompletedProcess([], 0, output, "")):
                with self.assertRaisesRegex(ValueError, "launch descriptor is malformed;.*retry"):
                    self.locate()

    def test_path_command_has_unknown_build_instead_of_checkout_identity(self):
        with patch.object(patchsearch.subprocess, "run") as git:
            git.return_value.returncode = 0
            git.return_value.stdout = "this-is-the-unrelated-checkout-head"
            got = patchsearch.build_identity(Path("dotnet"))
        self.assertIsNone(got["commit"])
        self.assertIn("unknown", got["commitNote"])
        self.assertTrue(all(value is None for value in got["sha256"].values()))
        git.assert_not_called()

    def test_absolute_host_without_server_dlls_has_unknown_build(self):
        host = self.root / "dotnet.exe"
        host.write_bytes(b"synthetic host, never launched")
        with patch.object(patchsearch.subprocess, "run") as git:
            git.return_value.returncode = 0
            git.return_value.stdout = "unrelated-host-checkout"
            got = patchsearch.build_identity(host)
        self.assertIsNone(got["commit"])
        self.assertIn("build identity is unknown", got["commitNote"])
        self.assertTrue(all(value is None for value in got["sha256"].values()))
        git.assert_not_called()

    def test_patch_search_records_descriptor_without_environment_values(self):
        launch = {"cmd": 'dotnet "a folder/provider.dll"', "argv": ["dotnet", "a folder/provider.dll"],
                  "env": {"API_KEY": "private-test-value"}, "from": "controlled descriptor"}
        with patch.object(SW, "housecarl_launch", return_value=launch), patch.object(ER, "Session") as session, contextlib.redirect_stdout(io.StringIO()):
            session.return_value.req = [{}]
            session.return_value.call.return_value = {"result": {"content": [{"text": '{"hits":[],"coverage":{"contentsUnread":[]}}'}]}}
            self.assertEqual(0, patchsearch.main(["--out", str(self.root / "search"), "--pair", "A.esp=44=A", "--pair", "B.esp=45=B"]))
        doc = json.loads((self.root / "search" / "patch-search.json").read_text(encoding="utf-8"))
        self.assertEqual(launch["from"], doc["provider"])
        self.assertEqual({"command": "dotnet", "args": ["a folder/provider.dll"], "from": launch["from"]}, doc["providerLaunch"])
        self.assertNotIn("private-test-value", json.dumps(doc))
        self.assertIsNone(doc["build"]["commit"])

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

    def test_absent_provider_is_unavailable_and_explicit_fetch_uses_its_environment(self):
        with patch.object(SW, "housecarl_launch", side_effect=ValueError("no configured provider; set WB_HOUSECARL_LAUNCH")):
            rows = modnames.fetch_pages([44], None, self.root / "catalog", None)
            self.assertFalse(rows[0]["ok"])
            self.assertIn("unavailable", rows[0]["result"])
            err = io.StringIO()
            with contextlib.redirect_stderr(err):
                code = patchsearch.main(["--out", str(self.root / "search"), "--pair", "A.esp=44=A", "--pair", "B.esp=45=B"])
            self.assertEqual(2, code)
            self.assertIn("provider unavailable", err.getvalue())
            self.assertEqual(1, err.getvalue().count("REFUSED:"))
            self.assertFalse((self.root / "search").exists())
        launch = {"cmd": "fixture", "argv": ["fixture", "two words"], "env": {"SW_KEEP": "passed"}, "from": "fixture descriptor"}
        with patch.object(SW, "housecarl_launch", return_value=launch), patch.object(ER, "Session") as session:
            session.return_value.call.return_value = {"result": {"content": []}}
            modnames.fetch_pages([44], None, self.root / "catalog", None)
            self.assertEqual(launch["argv"], session.call_args.args[0])
            self.assertEqual("passed", session.call_args.args[1]["SW_KEEP"])
            self.assertEqual(str(self.root / "catalog"), session.call_args.args[1]["HOUSECARL_NEXUS_CATALOG_DIR"])
            session.return_value.close.assert_called_once()


if __name__ == "__main__":
    unittest.main()

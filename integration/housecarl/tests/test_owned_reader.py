"""Known answers for SkyWright's read-only stdio reader through the real Python Session.

Run after scripts/build.ps1; SKYWRIGHT_CONFIG selects the configuration.
The pin was recorded once in fixtures/owned_reader, before its build was removed.
"""
from __future__ import annotations

import json
import hashlib
import os
import sys
import tempfile
import unittest
from unittest.mock import patch
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
import skywright_paths as SW
import renamed_environment
from evalrecords import Session, Refusal, ASSET_RE, asset_path

FIXTURES = HERE / "fixtures" / "owned_reader"
sys.path.insert(0, str(FIXTURES))
from reader_fixture import make_world, calls, snapshot, stable_body


class OwnedReaderTests(unittest.TestCase):
    def setUp(self):
        self.scratch = tempfile.TemporaryDirectory(prefix="sw-reader-")
        self.addCleanup(self.scratch.cleanup)
        self.root = Path(self.scratch.name)
        environment = patch.dict(os.environ)
        environment.start()
        self.addCleanup(environment.stop)
        renamed_environment.suppress(os.environ, "SKYWRIGHT_RECORD_READER_CMD")
        self.env = make_world(self.root)
        # Keep the pinned historical fixture environment unchanged; explicitly configure this owned reader.
        self.env["SKYWRIGHT_DATA_DIR"] = self.env["HOUSECARL_DATA_DIR"]
        # The pin's explicit-path startup ignores OverwriteDir; compare that surface as it existed.
        # A separate test below proves the owned reader's explicit overwrite input.
        self.env.pop("HouseCarl__OverwriteDir")
        self.before = snapshot(self.root)
        self.session = Session(SW.reader_command(), self.env,
                               "owned-reader-tests", deadline_s=60)
        self.addCleanup(self.session.close)

    def test_asset_projection_matches_the_full_winner_read(self):
        self.assertTrue(self.session.asset_paths)
        def read(form):
            result = self.session.tool("housecarl_records", {
                "formids": [f"{n:06X}:ReaderFixture.esp" for n in range(0x800, 0x810)],
                "project": {"form": form, "depth": 6}, "format": "json", "limit": 200, "max_chars": 2000000})
            paths = {asset_path(f["value"].strip(), f["path"]) for r in result["records"]
                     for f in r["fields"] if isinstance(f.get("value"), str) and ASSET_RE.fullmatch(f["value"].strip())}
            return result, paths
        full, expected = read("everything")
        sparse, actual = read("asset-paths")
        self.assertEqual(sparse["read"], len(full["records"]))
        self.assertEqual({"meshes/reader/fixture.nif"}, actual)
        self.assertEqual(expected, actual)
        self.assertLess(len(json.dumps(sparse)), len(json.dumps(full)))
        self.session.project_assets = True
        legacy, projected = read("everything")
        self.assertEqual(projected, expected)
        self.assertEqual("asset-paths-projection/1", legacy["form"])

    def test_six_tool_bodies_match_the_pinned_server(self):
        for name, tool, args in calls(self.root):
            with self.subTest(name=name):
                body = self.session.tool(tool, args, want_json=False)
                expected = (FIXTURES / (name + ".txt")).read_bytes()
                self.assertEqual(expected, stable_body(body, self.root).encode("utf-8"))
                if name == "asset-status":
                    self.assertEqual((FIXTURES / (name + ".raw.txt")).read_bytes(), body.encode("utf-8"))
                    self.assertEqual("ReaderMod", json.loads(body)["results"][0]["winner"]["name"])
                if name == "large":
                    self.assertGreater(len(body), 64000)
                    self.assertEqual(400, len(json.loads(body)["matches"]))
                if name in ("spill", "to-file"):
                    spill = json.loads(body)["spilled"]
                    path = Path(spill["path"])
                    lines = path.read_text(encoding="utf-8-sig").splitlines()
                    self.assertEqual(spill["row_count"], len(lines) - 1)
                    self.assertTrue(spill["complete"])
                    actual_rows = path.read_bytes().decode("utf-8")
                    expected_rows = (FIXTURES / (name + ".jsonl")).read_bytes().decode("utf-8")
                    # the recordings name the folder they were made in by a placeholder, never a machine folder
                    provenance = json.loads((FIXTURES / "provenance.json").read_bytes())
                    pin_root = provenance["environment"]["HouseCarl__DataDir"].rsplit("\\", 1)[0]
                    self.assertEqual("<pin-reader-world>", pin_root)
                    self.assertEqual(stable_body(expected_rows, pin_root), stable_body(actual_rows, self.root))
                    # the pin's recorded reply, normalised against that placeholder, is the stable body compared above
                    recorded = (FIXTURES / (name + ".raw.txt")).read_bytes().decode("utf-8")
                    self.assertIn(pin_root, recorded)
                    self.assertEqual(expected.decode("utf-8"), stable_body(recorded, pin_root))
        self.assertEqual(self.before, snapshot(self.root))

    def test_writes_and_unknown_tools_are_refused_without_touching_inputs(self):
        for name in ("housecarl_apply", "housecarl_forward", "housecarl_remove", "housecarl_create",
                     "housecarl_nexus_mod", "not_a_tool"):
            with self.subTest(tool=name):
                reply = self.session.call("tools/call", {"name": name, "arguments": {
                    "patch": "MustNotExist", "out_path": str(self.root / "mods"),
                    "in_place": True, "acknowledge": True}})
                result = reply["result"]
                self.assertTrue(result["isError"])
                sentence = result["content"][0]["text"]
                self.assertIn(name, sentence)
                self.assertIn("ask for housecarl_records", sentence)
                self.assertNotIn("\n", sentence)
                self.assertEqual(self.before, snapshot(self.root))

    def test_explicit_overwrite_folder_is_read(self):
        self.session.close()
        self.env["HouseCarl__OverwriteDir"] = str(self.root / "overwrite")
        session = Session(SW.reader_command(), self.env,
                          "overwrite-reader-test", deadline_s=60)
        self.addCleanup(session.close)
        result = session.tool("housecarl_asset_status", {"asset_paths": ["meshes/reader/fixture.nif"],
                                                        "hash": True, "format": "json"})
        self.assertEqual(hashlib.sha256(b"winning overwrite").hexdigest(), result["results"][0]["winner_sha256"])
        self.assertEqual(2, len(result["results"][0]["providers"]))
        self.assertEqual(self.before, snapshot(self.root))

    def test_initialize_names_the_owned_reader_and_notifications_have_no_reply(self):
        server = self.session.resp[0]["result"]["serverInfo"]
        self.assertEqual("SkyWright record reader", server["name"])
        self.assertIn("SkyWright.Patch", server["version"])
        self.assertTrue(server["version"].startswith("SkyWright stdio record reader "))
        self.assertNotIn("in-process houseCARL", server["version"])
        count = len(self.session.resp)
        self.session._send({"jsonrpc": "2.0", "method": "notifications/initialized"})
        self.session.call("tools/call", {"name": "not_a_tool", "arguments": {}})
        self.assertEqual(count + 1, len(self.session.resp))

    def test_startup_refusal_keeps_the_missing_folder_and_remedy(self):
        failed = Session.__new__(Session)
        with self.assertRaises(Refusal) as refused:
            failed.__init__(SW.reader_command(), {**self.env, "HouseCarl__DataDir": None}, "missing-folder", deadline_s=5)
        self.assertIn("HouseCarl__DataDir", str(refused.exception))
        self.assertIn("check the reader folders", str(refused.exception))
        self.assertNotIn("\n", str(refused.exception))
        self.assertIsNotNone(failed.p.poll())
        self.assertTrue(failed.p.stdin.closed)
        self.assertTrue(failed.p.stdout.closed)

    def test_noisy_startup_failure_keeps_only_a_bounded_last_diagnostic(self):
        failed = Session.__new__(Session)
        command = [sys.executable, "-c", "import os; os.write(2, b'x'*200000); os.write(2, '\\nREFUSED: fixture caf\u00e9 \u6771\u4eac failed; retry the fixture.\\n'.encode('utf-8'))"]
        with self.assertRaises(Refusal) as refused:
            failed.__init__(command, {}, "noisy-startup", deadline_s=5)
        self.assertIn("fixture caf\u00e9 \u6771\u4eac failed; retry the fixture", str(refused.exception))
        self.assertLess(len(str(refused.exception)), 9000)
        self.assertNotIn("\n", str(refused.exception))

    def test_startup_failure_prefers_the_cause_over_trailing_stack_frames(self):
        for cause in ("REFUSED: fixture input is missing; supply it and retry.",
                      "Unhandled exception. FixtureError: the fixture input is missing"):
            with self.subTest(cause=cause):
                failed = Session.__new__(Session)
                diagnostic = cause + "\n   at Fixture.Start()\n   at Fixture.Main()\n"
                command = [sys.executable, "-c", "import sys; sys.stderr.write(" + repr(diagnostic) + ")"]
                with self.assertRaises(Refusal) as refused:
                    failed.__init__(command, {}, "stack-startup", deadline_s=5)
                self.assertIn(cause.removeprefix("REFUSED: "), str(refused.exception))
                self.assertNotIn("Fixture.Main", str(refused.exception))
                self.assertNotIn("\n", str(refused.exception))

    def test_request_ids_are_echoed_and_bad_requests_do_not_end_the_conversation(self):
        for identity in ("read-string-id", 37, None):
            self.session._send({"jsonrpc": "2.0", "id": identity, "method": "tools/call",
                                "params": {"name": "not_a_tool", "arguments": {}}})
            reply = json.loads(self.session.p.stdout.readline())
            self.assertEqual(identity, reply["id"])
            self.assertTrue(reply["result"]["isError"])
        self.session.p.stdin.write("{bad json\n")
        self.session.p.stdin.flush()
        self.assertEqual(-32700, json.loads(self.session.p.stdout.readline())["error"]["code"])
        reply = self.session.call("tools/call", {"name": "housecarl_records", "arguments": {
            "formids": ["000800:ReaderFixture.esp"], "format": "json"}})
        self.assertIn("ReaderFixture0000", reply["result"]["content"][0]["text"])

    def test_bad_external_arguments_name_the_callers_remedy(self):
        reply = self.session.call("tools/call", {"name": "housecarl_records", "arguments": {"formid": "typo"}})
        self.assertTrue(reply["result"]["isError"])
        text = reply["result"]["content"][0]["text"]
        self.assertIn("formid", text)
        self.assertIn("check the tool name and argument names and types", text)
        self.assertNotIn("fault in SkyWright", text)
        self.assertTrue(text.startswith("error: housecarl_records was called"), text)

    def test_file_reply_can_be_read_back_and_eof_releases_the_plugin(self):
        self.session.tool("housecarl_records", {"formids": ["000800:ReaderFixture.esp"],
            "format": "json", "to_file": str(self.root / "rows.jsonl")})
        answer = self.session.tool("housecarl_records", {"formids": ["@" + str(self.root / "rows.jsonl")], "format": "json"})
        self.assertEqual("000800:ReaderFixture.esp", answer["records"][0]["formid"])
        self.session.close()
        self.assertEqual(0, self.session.p.returncode)
        self.assertTrue(self.session.p.stdin.closed)
        self.assertTrue(self.session.p.stdout.closed, "Session.close left stdout open")
        plugin = self.root / "mods" / "ReaderMod" / "ReaderFixture.esp"
        moved = plugin.with_suffix(".held")
        plugin.rename(moved)
        moved.rename(plugin)
        self.assertEqual(self.before, snapshot(self.root))

    def test_utf8_plugin_and_destination_arrive_unchanged(self):
        self.session.close()
        plugin_name = "Città Rifatta.esp"
        (self.root / "mods" / "ReaderMod" / "ReaderFixture.esp").rename(
            self.root / "mods" / "ReaderMod" / plugin_name)
        profile = self.root / "profiles" / "Default"
        (profile / "plugins.txt").write_text("*" + plugin_name + "\n", encoding="utf-8")
        (profile / "loadorder.txt").write_text(plugin_name + "\n", encoding="utf-8")
        session = Session(SW.reader_command(), self.env, "utf8-reader-test", deadline_s=60)
        self.addCleanup(session.close)
        destination = self.root / "résultats 東京" / "éléments.jsonl"
        # Session normally escapes non-ASCII JSON; send literal UTF-8 over its real pipe
        # so the transport's decoder, rather than JSON's ASCII escape decoder, is exercised.
        request = {"jsonrpc": "2.0", "id": "utf8", "method": "tools/call", "params": {
            "name": "housecarl_records", "arguments": {"formids": ["000800:" + plugin_name],
            "format": "json", "to_file": str(destination)}}}
        session.p.stdin.write(json.dumps(request, ensure_ascii=False) + "\n")
        session.p.stdin.flush()
        reply = json.loads(session.p.stdout.readline())
        self.assertEqual("utf8", reply["id"])
        body = json.loads(reply["result"]["content"][0]["text"])
        self.assertNotIn("error", body)
        self.assertTrue(destination.is_file(), body)
        rows = destination.read_text(encoding="utf-8-sig").splitlines()
        self.assertEqual("000800:" + plugin_name, json.loads(rows[1])["formid"])

    def test_unwritable_destination_does_not_end_the_conversation(self):
        destination = self.root / "already-a-directory.jsonl"
        destination.mkdir()
        body = self.session.tool("housecarl_records", {
            "formids": ["000800:ReaderFixture.esp"], "format": "json", "to_file": str(destination)})
        self.assertIn("error", body)
        self.assertIn("could not write", body["error"])
        answer = self.session.tool("housecarl_records", {
            "formids": ["000800:ReaderFixture.esp"], "format": "json"})
        self.assertEqual("000800:ReaderFixture.esp", answer["records"][0]["formid"])
        self.assertIsNone(self.session.p.poll())


if __name__ == "__main__":
    unittest.main()

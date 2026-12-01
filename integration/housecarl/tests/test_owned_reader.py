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
from evalrecords import Session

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
        os.environ.pop("HOUSECARL_RECORD_READER_CMD", None)
        self.env = make_world(self.root)
        # The pin's explicit-path startup ignores OverwriteDir; compare that surface as it existed.
        # A separate test below proves the owned reader's explicit overwrite input.
        self.env.pop("HouseCarl__OverwriteDir")
        self.before = snapshot(self.root)
        self.session = Session(SW.reader_command(), self.env,
                               "owned-reader-tests", deadline_s=60)
        self.addCleanup(self.session.close)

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
        count = len(self.session.resp)
        self.session._send({"jsonrpc": "2.0", "method": "notifications/initialized"})
        self.session.call("tools/call", {"name": "not_a_tool", "arguments": {}})
        self.assertEqual(count + 1, len(self.session.resp))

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


if __name__ == "__main__":
    unittest.main()

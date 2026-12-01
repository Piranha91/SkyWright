"""Settings identify the owned build's provenance without claiming an unused houseCARL server."""
import hashlib
import json
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import evalsettings as E


class SettingsProvenanceTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(prefix="sw-settings-build-")
        self.addCleanup(self.tmp.cleanup)
        self.exe = Path(self.tmp.name) / "evalcontrol.exe"
        self.exe.write_bytes(b"fixture program")
        self.sidecar = self.exe.parent / "provenance" / "build.json"
        self.sidecar.parent.mkdir()
        stub = patch.object(E.SW, "tool", return_value=self.exe)
        stub.start()
        self.addCleanup(stub.stop)

    def test_stamp_uses_built_commit_and_keeps_legacy_settings_readable(self):
        raw = json.dumps({"commit": "a" * 40, "dirty": True}).encode()
        self.sidecar.write_bytes(raw)
        old = {"schemaVersion": 1, "evaluation": {"reverseComparison": False},
               "saved": {"houseCARL": "old-server-version", "options": []}}
        E.validate_doc(old, "legacy settings")
        with patch.object(E.subprocess, "run", side_effect=AssertionError("must not ask git or a server")):
            stamped = E.stamp(old, "test")
        got = stamped["saved"]["SkyWright"]
        self.assertEqual("a" * 40, got["commit"])
        self.assertIs(True, got["dirty"])
        self.assertEqual(hashlib.sha256(raw).hexdigest(), got["provenance"]["sha256"])
        self.assertEqual(str(self.sidecar), got["provenance"]["path"])
        self.assertNotIn("houseCARL", stamped["saved"])
        self.assertEqual(old["evaluation"], stamped["evaluation"])
        self.assertIn("houseCARL", old["saved"])
        E.validate_doc(stamped, "new settings")

    def test_missing_or_invalid_provenance_is_explicitly_unknown(self):
        for raw in (None, b"broken", b"[]", b'{"commit":"made-up","dirty":false}',
                    b'{"commit":"unknown","dirty":0}'):
            with self.subTest(raw=raw):
                if raw is not None:
                    self.sidecar.write_bytes(raw)
                got = E.skywright_build()
                self.assertEqual("unknown", got["commit"])
                self.assertEqual("unknown", got["dirty"])
                self.assertEqual("unavailable", got["provenance"]["state"])
                self.assertIn("scripts/build.ps1", got["provenance"]["why"])

    def test_sidecar_without_program_does_not_claim_a_build(self):
        self.sidecar.write_text(json.dumps({"commit": "b" * 40, "dirty": False}))
        self.exe.unlink()
        self.assertEqual("unavailable", E.skywright_build()["provenance"]["state"])


if __name__ == "__main__":
    unittest.main()

"""Owned reference data from the paired app build; missing inputs refuse and provenance names the bytes read."""
import contextlib
import hashlib
import io
import json
import os
import shutil
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import skywright_paths as SW
import buildlayout
import recordrows as RR


def sha(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


class RecordReferenceTests(unittest.TestCase):
    def test_built_reference_is_the_owned_generators_exact_bytes(self):
        built = SW.reference_dir()
        self.assertEqual(buildlayout.piece("reference"), built)
        self.assertEqual(built, RR.REF_DIR)
        generated = SW.CHECKOUT / "generated" / "reference"
        names = sorted(p.name for p in generated.glob("*.jsonl"))
        self.assertEqual(6, len(names))
        self.assertEqual(names, sorted(p.name for p in built.glob("*.jsonl")), "obsolete generated references must not survive a build")
        for name in names:
            self.assertEqual(sha(generated / name), sha(built / name), name)
        self.assertEqual([], RR.load_scope().problems())

    def test_missing_reference_refuses_before_reading_transcripts(self):
        with tempfile.TemporaryDirectory(prefix="sw-missing-reference-") as tmp:
            root = Path(tmp)
            err = io.StringIO()
            with patch.object(RR, "REF_DIR", root / "missing"), patch.dict(os.environ, {"SKYWRIGHT_RUNLOG_DIR": str(root / "runs")}), contextlib.redirect_stderr(err):
                code = RR.main(["--request", str(root / "absent-request"), "--response", str(root / "absent-response"),
                                "--configuration", str(root / "absent-config"), "--out", str(root / "out.json")])
            self.assertEqual(2, code)
            self.assertIn("records.jsonl", err.getvalue())
            self.assertIn("scripts/build.ps1", err.getvalue())
            self.assertEqual(1, len(err.getvalue().splitlines()))
            self.assertNotIn("Traceback", err.getvalue())
            self.assertFalse((root / "out.json").exists())

    def test_report_hashes_the_explicit_schema_and_field_scope_it_read(self):
        with tempfile.TemporaryDirectory(prefix="sw-reference-identity-") as tmp:
            root = Path(tmp)
            refs = root / "reference"
            shutil.copytree(SW.reference_dir(), refs)
            records = refs / "records.jsonl"
            records.write_bytes(records.read_bytes() + b"\n")  # same schema, distinct source bytes
            fields = root / "scope.json"
            fields.write_bytes(RR.SCOPE_FILE.read_bytes() + b"\n")
            scope = RR.load_scope(refs, fields)
            request, response = root / "request.jsonl", root / "response.jsonl"
            request.write_text("")
            response.write_text("")
            report = RR.derive(request, response, {"plugins": []}, scope)
            self.assertEqual(sha(records), report["tool"]["schemaSha256"])
            self.assertEqual(sha(fields), report["tool"]["scopeSha256"])
            self.assertNotEqual(sha(RR.REF_DIR / "records.jsonl"), report["tool"]["schemaSha256"])
            self.assertNotEqual(sha(RR.SCOPE_FILE), report["tool"]["scopeSha256"])


if __name__ == "__main__":
    unittest.main()

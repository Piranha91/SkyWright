"""Full raw advice archives: provider identity, exact catalogue origin and unchanged source stores."""
import copy
import hashlib
import json
import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
import skywright_paths as SW
import test_adviceprobe as T

FIXTURE = HERE / "fixtures" / "advice_archive" / "34228.raw.json"
PROVIDER_SHA = "99fe7bec59f929578ce0a7dbb6ae1b586c2162cbb869e38b065b9f28c4fa20a0"


def listing(root):
    return {str(p.relative_to(root)): hashlib.sha256(p.read_bytes()).hexdigest()
            for p in root.rglob("*") if p.is_file()} if root.exists() else {}


class AdviceArchiveTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory(prefix="sw-advice-archive-")
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.machine = T.machine(self.root / "world")
        self.exe = SW.program("adviceprobe")
        self.n = 0

    def run_probe(self, mod=9002, page=None, extra=(), offline=True):
        self.n += 1
        out = self.root / f"out-{self.n}"
        m = self.machine
        argv = [str(self.exe), "--mod", str(mod), "--max-requests", "0", "--catalog", str(m["catalog"]),
                "--out", str(out), "--instance", str(m["instance"]), "--profile", "P", "--game", str(m["game"])]
        if offline:
            argv += ["--offline"]
        if page is not None:
            argv += ["--page", f"{mod}={page}"]
        result = subprocess.run(argv + list(extra), capture_output=True, text=True, encoding="utf-8", timeout=60,
                                env={**os.environ, "SKYWRIGHT_RUNLOG_DIR": str(m["runlog"])})
        return result, out

    def write_page(self, doc):
        p = self.root / "page.json"
        p.write_text(json.dumps(doc), encoding="utf-8")
        return p

    def assert_unavailable(self, result, out, text):
        self.assertEqual(2, result.returncode, result.stdout + result.stderr)
        self.assertIn("unavailable", result.stderr)
        self.assertIn(text, result.stderr)
        self.assertIn("--page", result.stderr)
        self.assertFalse(list(out.glob("rules-*.json")))

    def test_wrong_envelope_and_data_identities_are_refused(self):
        base = T.page(9002, "Beta", "Load Alpha Halls after Beta.")
        for where in ("envelope", "data"):
            with self.subTest(where=where):
                doc = copy.deepcopy(base)
                if where == "envelope":
                    doc["modId"] = 9003
                else:
                    doc["data"]["mod"]["modId"] = 9003
                result, out = self.run_probe(page=self.write_page(doc))
                self.assert_unavailable(result, out, "identity")

    def test_utc_midnight_archive_accepts_the_source_local_calendar_date(self):
        doc = T.page(9002, "Beta", "A complete synthetic page.")
        doc["readDate"] = "2026-11-30"
        doc["readAt"] = "2026-12-01T00:00:01.125Z"
        result, _ = self.run_probe(page=self.write_page(doc))
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)

    def test_catalog_matches_exact_instants_across_timezones(self):
        doc = T.page(9002, "Beta", "A complete synthetic page.")
        doc["readDate"] = "2026-11-30"
        doc["readAt"] = "2026-12-01T00:00:01.125Z"
        page = self.machine["catalog"] / "pages" / "9002"
        (page / "raw").mkdir(parents=True, exist_ok=True)
        (page / "raw" / "origin.json").write_text(json.dumps(doc), encoding="utf-8")
        (page / "origin.txt").write_text("origin.json", encoding="utf-8")
        mod = doc["data"]["mod"]
        snapshot = {"schemaVersion": 1, "modId": 9002, "completeness": "complete",
                    "readDate": "2026-12-01", "fetchedAt": "2026-11-30T16:00:01.125-08:00",
                    "updatedAt": mod["updatedAt"], "name": mod["name"], "descriptionRaw": mod["description"]}
        path = page / "snapshot.json"
        path.write_text(json.dumps(snapshot), encoding="utf-8")
        before = listing(self.machine["catalog"])
        result, _ = self.run_probe()
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        self.assertEqual(before, listing(self.machine["catalog"]))
        snapshot["fetchedAt"] = "2026-11-30T16:00:01.250-08:00"
        path.write_text(json.dumps(snapshot), encoding="utf-8")
        result, out = self.run_probe()
        self.assert_unavailable(result, out, "stale")

    def test_actual_full_provider_keeps_an_order_statement_after_the_render_limit(self):
        self.assertEqual(PROVIDER_SHA, hashlib.sha256(FIXTURE.read_bytes()).hexdigest())
        before = listing(self.machine["catalog"])
        result, out = self.run_probe(34228, FIXTURE, offline=False)
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        cleaned = (out / "description-34228.txt").read_text(encoding="utf-8-sig")
        phrase = "Patches should have their appropriate masters set, and should be loaded after any mods which they are patching."
        at = cleaned.index(phrase)
        self.assertGreater(at, 6000)
        # The earlier inline three-patch list also survives, without changing the extractor's interpretation rules.
        self.assertGreater(cleaned.lower().index("load order: cotn morthal - jks skyrim patch"), 6000)
        report = json.loads((out / "report-34228.json").read_text())
        self.assertTrue(any(phrase in x["text"] for x in report["statements"]), report["statements"])
        self.assertFalse(report["noOrderStated"])
        self.assertTrue(any("2026-10-16" in x and PROVIDER_SHA in x for x in report["pagesRead"]))
        self.assertEqual(0, report["catalogue"]["requestsAttempted"])
        self.assertEqual([], report["catalogue"]["imports"])
        self.assertEqual(before, listing(self.machine["catalog"]))
        self.assertEqual(PROVIDER_SHA, hashlib.sha256(FIXTURE.read_bytes()).hexdigest())
        print(f"provider34228: cleaned={len(cleaned)}, ordering sentence offset={at}, archive sha256={PROVIDER_SHA}")

    def catalog(self):
        page = self.machine["catalog"] / "pages" / "34228"
        raw = page / "raw"
        raw.mkdir(parents=True)
        (raw / "origin.json").write_bytes(FIXTURE.read_bytes())
        (page / "origin.txt").write_text("origin.json", encoding="utf-8")
        doc = json.loads(FIXTURE.read_bytes())
        mod = doc["data"]["mod"]
        snapshot = {"schemaVersion": 1, "modId": 34228, "completeness": "complete", "readDate": doc["readDate"], "fetchedAt": doc["readAt"],
                    "updatedAt": mod["updatedAt"], "name": mod["name"], "descriptionRaw": mod["description"]}
        (page / "snapshot.json").write_text(json.dumps(snapshot), encoding="utf-8")
        return page, snapshot

    def test_catalog_uses_only_its_exact_raw_origin_read_only(self):
        page, _ = self.catalog()
        (page / "raw" / "zz-newer.json").write_text('{"modId":99999}', encoding="utf-8")
        before = listing(self.machine["catalog"])
        result, out = self.run_probe(34228)
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        report = json.loads((out / "report-34228.json").read_text())
        self.assertEqual(1, report["catalogue"]["pagesServedFromCatalogueArchive"])
        self.assertTrue(any("origin.json" in x for x in report["pagesRead"]))
        self.assertEqual(before, listing(self.machine["catalog"]))

    def test_stale_or_wrong_snapshot_identity_and_escaping_origin_are_refused(self):
        page, snapshot = self.catalog()
        for key, value in (("modId", 1), ("readDate", "not a date"), ("updatedAt", "2026-11-30T00:00:00Z"), ("fetchedAt", "2026-10-16T08:50:35Z")):
            with self.subTest(key=key):
                changed = dict(snapshot, **{key: value})
                (page / "snapshot.json").write_text(json.dumps(changed), encoding="utf-8")
                before = listing(self.machine["catalog"])
                result, out = self.run_probe(34228)
                self.assert_unavailable(result, out, "identity" if key == "modId" else "stale")
                self.assertEqual(before, listing(self.machine["catalog"]))
        (page / "origin.txt").write_text("../outside.json", encoding="utf-8")
        result, out = self.run_probe(34228)
        self.assert_unavailable(result, out, "filename")

    def test_missing_provider_full_shape_and_bad_dates_never_mean_no_advice(self):
        result, out = self.run_probe(9002)
        self.assert_unavailable(result, out, "origin")
        base = T.page(9002, "Beta", "No order stated.")
        for corruption in ("description", "files", "date", "readAt", "errors"):
            with self.subTest(corruption=corruption):
                doc = copy.deepcopy(base)
                if corruption == "description": del doc["data"]["mod"]["description"]
                if corruption == "files": del doc["data"]["modFiles"]
                if corruption == "date": doc["readDate"] = "not a date"
                if corruption == "readAt": doc["readAt"] = "not an instant"
                if corruption == "errors": doc["errors"] = [{"message": "incomplete"}]
                result, out = self.run_probe(page=self.write_page(doc))
                self.assert_unavailable(result, out, "unavailable")
        self.assertEqual({}, listing(self.machine["catalog"]))

    def test_live_fetch_options_are_refused_with_an_archive_remedy(self):
        for extra in (("--refresh", "force"), ("--max-requests", "1")):
            result, out = self.run_probe(page=self.machine["pages"] / "9002.json", extra=extra)
            self.assertEqual(2, result.returncode, result.stdout + result.stderr)
            self.assertIn("full archives only", result.stderr)
            self.assertIn("--page", result.stderr)
        self.assertEqual({}, listing(self.machine["catalog"]))


if __name__ == "__main__":
    unittest.main()

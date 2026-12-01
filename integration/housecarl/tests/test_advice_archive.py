"""Full synthetic page archives: provider identity, exact catalogue origin and unchanged source stores."""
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
from test_pagetext import page as raw_page


def listing(root):
    return {str(p.relative_to(root)): hashlib.sha256(p.read_bytes()).hexdigest()
            for p in root.rglob("*") if p.is_file()} if root.exists() else {}


class PageArchiveTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory(prefix="sw-page-archive-")
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.catalog_root = self.root / "catalogue"
        self.catalog_root.mkdir()
        self.exe = SW.program("pagetext")
        self.n = 0

    def run_probe(self, mod=9002, page=None, extra=()):
        self.n += 1
        out = self.root / f"out-{self.n}"
        argv = [str(self.exe), "--mod", str(mod), "--catalog", str(self.catalog_root), "--out", str(out)]
        if page is not None:
            argv += ["--page", f"{mod}={page}"]
        result = subprocess.run(argv + list(extra), capture_output=True, text=True, encoding="utf-8", timeout=60,
                                env={**os.environ, "SKYWRIGHT_RUNLOG_DIR": str(self.root / "runlog")})
        return result, out

    def write_page(self, doc):
        p = self.root / "page.json"
        p.write_text(json.dumps(doc), encoding="utf-8")
        return p

    def assert_unavailable(self, result, out, text):
        self.assertEqual(2, result.returncode, result.stdout + result.stderr)
        self.assertIn("unavailable", result.stderr)
        doc = json.loads((out / "pages.json").read_bytes())
        self.assertEqual("not-read", doc["readingStatus"])
        self.assertEqual("unavailable", doc["pages"][0]["status"])
        self.assertIn(text, doc["pages"][0]["reason"])
        self.assertFalse(list(out.glob("rules-*.json")))

    def catalog(self, identity=9003):
        doc = raw_page(identity, "An authored synthetic page; no model interpretation.")
        page = self.catalog_root / "pages" / str(identity)
        raw = page / "raw"
        raw.mkdir(parents=True)
        (raw / "origin.json").write_text(json.dumps(doc), encoding="utf-8")
        (page / "origin.txt").write_text("origin.json", encoding="utf-8")
        mod = doc["data"]["mod"]
        snapshot = {"schemaVersion": 1, "modId": identity, "completeness": "complete", "readDate": doc["readDate"],
                    "fetchedAt": doc["readAt"], "updatedAt": mod["updatedAt"], "name": mod["name"], "descriptionRaw": mod["description"]}
        (page / "snapshot.json").write_text(json.dumps(snapshot), encoding="utf-8")
        return page, snapshot

    def test_wrong_envelope_and_data_identities_are_refused(self):
        base = raw_page(9002)
        for where in ("envelope", "data"):
            with self.subTest(where=where):
                doc = copy.deepcopy(base)
                if where == "envelope": doc["modId"] = 9003
                else: doc["data"]["mod"]["modId"] = 9003
                result, out = self.run_probe(page=self.write_page(doc))
                self.assert_unavailable(result, out, "identity")

    def test_utc_midnight_archive_accepts_the_source_local_calendar_date(self):
        doc = raw_page(9002)
        doc["readDate"] = "2026-11-30"
        doc["readAt"] = "2026-12-01T00:00:01.125Z"
        result, _ = self.run_probe(page=self.write_page(doc))
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)

    def test_archive_read_date_cannot_be_days_or_years_from_the_observed_instant(self):
        for date in ("2026-12-03", "2020-11-30"):
            with self.subTest(date=date):
                doc = raw_page(9002)
                doc["readDate"] = date
                result, out = self.run_probe(page=self.write_page(doc))
                self.assert_unavailable(result, out, "readDate")

    def test_catalog_read_date_cannot_be_days_or_years_from_its_raw_archive(self):
        page, snapshot = self.catalog(9002)
        for date in ("2026-12-02", "2020-11-30"):
            with self.subTest(date=date):
                snapshot["readDate"] = date
                (page / "snapshot.json").write_text(json.dumps(snapshot), encoding="utf-8")
                result, out = self.run_probe()
                self.assert_unavailable(result, out, "stale")

    def test_catalog_matches_exact_instants_across_timezones(self):
        page, snapshot = self.catalog(9002)
        snapshot.update(readDate="2026-12-01", fetchedAt="2026-11-30T16:00:01.125-08:00")
        path = page / "snapshot.json"
        path.write_text(json.dumps(snapshot), encoding="utf-8")
        before = listing(self.catalog_root)
        result, _ = self.run_probe()
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        self.assertEqual(before, listing(self.catalog_root))
        snapshot["fetchedAt"] = "2026-11-30T16:00:01.250-08:00"
        path.write_text(json.dumps(snapshot), encoding="utf-8")
        result, out = self.run_probe()
        self.assert_unavailable(result, out, "stale")

    def test_catalog_uses_only_its_exact_raw_origin_read_only(self):
        page, _ = self.catalog()
        (page / "raw" / "zz-newer.json").write_text('{"modId":99999}', encoding="utf-8")
        before = listing(self.catalog_root)
        result, out = self.run_probe(9003)
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        report = json.loads((out / "pages.json").read_bytes())
        source = report["pages"][0]["source"]
        self.assertEqual("named-catalogue", source["kind"])
        self.assertEqual((page / "raw" / "origin.json").resolve(), Path(source["path"]).resolve())
        self.assertEqual(hashlib.sha256((page / "raw" / "origin.json").read_bytes()).hexdigest(), source["sha256"])
        self.assertEqual(before, listing(self.catalog_root))

    def test_stale_or_wrong_snapshot_identity_and_escaping_origin_are_refused(self):
        page, snapshot = self.catalog()
        for key, value in (("modId", 1), ("readDate", "not a date"), ("updatedAt", "2026-11-30T00:00:00Z"), ("fetchedAt", "2026-10-16T08:50:35Z")):
            with self.subTest(key=key):
                (page / "snapshot.json").write_text(json.dumps(dict(snapshot, **{key:value})), encoding="utf-8")
                before = listing(self.catalog_root)
                result, out = self.run_probe(9003)
                self.assert_unavailable(result, out, "identity" if key == "modId" else "stale")
                self.assertEqual(before, listing(self.catalog_root))
        (page / "origin.txt").write_text("../outside.json", encoding="utf-8")
        result, out = self.run_probe(9003)
        self.assert_unavailable(result, out, "filename")

    def test_missing_provider_full_shape_and_bad_dates_never_mean_no_advice(self):
        result, out = self.run_probe()
        self.assert_unavailable(result, out, "origin")
        for corruption in ("description", "files", "date", "readAt", "errors"):
            with self.subTest(corruption=corruption):
                doc = raw_page(9002)
                if corruption == "description": del doc["data"]["mod"]["description"]
                if corruption == "files": del doc["data"]["modFiles"]
                if corruption == "date": doc["readDate"] = "not a date"
                if corruption == "readAt": doc["readAt"] = "not an instant"
                if corruption == "errors": doc["errors"] = [{"message":"incomplete"}]
                source = self.write_page(doc)
                before = source.read_bytes()
                result, out = self.run_probe(page=source)
                self.assert_unavailable(result, out, "unavailable")
                self.assertEqual(before, source.read_bytes())
        self.assertEqual({}, listing(self.catalog_root))

    def test_live_fetch_options_do_not_exist(self):
        source = self.write_page(raw_page(9002))
        for extra in (("--refresh", "force"), ("--max-requests", "1")):
            result, out = self.run_probe(page=source, extra=extra)
            self.assertEqual(2, result.returncode, result.stdout + result.stderr)
            self.assertIn("unknown option " + extra[0], result.stderr)
            self.assertFalse(out.exists())
        self.assertEqual({}, listing(self.catalog_root))


if __name__ == "__main__":
    unittest.main()

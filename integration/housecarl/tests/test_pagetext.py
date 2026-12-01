"""Whole saved pages and factual profile inputs; no model, server or network is started."""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
import skywright_paths as SW


def page(identity=9001, description="A synthetic page."):
    return {"modId": identity, "readDate": "2026-11-30", "readAt": "2026-12-01T00:00:01.125Z",
            "data": {"mod": {"modId": identity, "name": f"Synthetic {identity}", "description": description,
                             "updatedAt": "2026-11-01T00:00:00Z",
                             "modRequirements": {"nexusRequirements": {"nodes": []}}}, "modFiles": []}}


class PageTextTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory(prefix="sw-pagetext-")
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.n = 0

    def saved(self, doc, name="page.json"):
        path = self.root / name
        path.write_text(json.dumps(doc, ensure_ascii=False), encoding="utf-8")
        return path

    def run_page(self, args=(), output=None):
        self.n += 1
        out = output or self.root / f"out-{self.n}"
        result = subprocess.run([str(SW.program("pagetext")), "--mod", "9001", "--out", str(out), *map(str, args)],
                                capture_output=True, text=True, encoding="utf-8", timeout=60,
                                env={**os.environ, "SKYWRIGHT_RUNLOG_DIR": str(self.root / "runlog")})
        doc = json.loads((out / "pages.json").read_bytes()) if (out / "pages.json").is_file() else None
        return result, out, doc

    def test_long_unicode_page_keeps_every_clean_character_once_and_stable_passages(self):
        paragraphs = [f"Paragraph {n:04d}: Città 東京 🦎 remains in the full page." for n in range(900)]
        expected = "Heading\n" + "\n\n".join(paragraphs) + "\n\n• First & final item"
        raw = "<h1>Heading</h1>" + "\n\n".join(paragraphs) + "\n[list][*]First &amp; final item[/list]"
        path = self.saved(page(description=raw))
        digest = hashlib.sha256(path.read_bytes()).hexdigest()
        first = None
        for _ in range(2):
            result, out, doc = self.run_page(["--page", path])
            self.assertEqual(0, result.returncode, result.stdout + result.stderr)
            p = doc["pages"][0]
            self.assertEqual("not-read", doc["readingStatus"])
            self.assertEqual(expected, p["text"])
            self.assertGreater(len(p["text"]), 30000)
            self.assertEqual(expected.encode(), (out / p["textFile"]).read_bytes())
            self.assertEqual(hashlib.sha256(expected.encode()).hexdigest(), p["textSha256"])
            self.assertEqual(digest, p["source"]["sha256"])
            self.assertEqual(expected, "".join(x["text"] for x in p["passages"]))
            end = 0
            for passage in p["passages"]:
                self.assertEqual(end, passage["start"])
                self.assertEqual(passage["text"], expected[passage["start"]:passage["end"]])
                end = passage["end"]
            self.assertEqual(len(expected), end)
            if first is not None:
                self.assertEqual(first, p["passages"])
            first = p["passages"]
        self.assertEqual(digest, hashlib.sha256(path.read_bytes()).hexdigest())

    def test_neighbour_pages_keep_their_own_identity(self):
        a = self.saved(page(description="Target text."), "a.json")
        b = self.saved(page(9002, "Neighbour text."), "b.json")
        result, _, doc = self.run_page(["--page", a, "--with", "9002", "--page", f"9002={b}"])
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual([9001, 9002], [p["pageId"] for p in doc["pages"]])
        self.assertEqual(["Target text.", "Neighbour text."], [p["text"] for p in doc["pages"]])
        self.assertIsNone(doc["profileFacts"])

    def test_bracketed_author_words_survive_known_bbcode_cleanup(self):
        raw = "[b][ESL][/b] [SSE] [Optional] [REQUIRED] [custom=leave] [color=red]version[/color]"
        result, _, doc = self.run_page(["--page", self.saved(page(description=raw))])
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual("[ESL] [SSE] [Optional] [REQUIRED] [custom=leave] version", doc["pages"][0]["text"])

    def test_literal_backslashes_survive_archive_json_decoding(self):
        raw = r"Copy Data\textures\nordic and Data\rough\new; literal \n and \t are author text."
        result, _, doc = self.run_page(["--page", self.saved(page(description=raw))])
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(raw, doc["pages"][0]["text"])

    def test_missing_page_is_explicit_and_no_reading_is_claimed(self):
        result, _, doc = self.run_page()
        self.assertEqual(2, result.returncode, result.stderr)
        self.assertEqual("unavailable", doc["pages"][0]["status"])
        self.assertEqual("not-read", doc["readingStatus"])
        self.assertNotIn("rules", doc)

    def test_wrong_identity_incomplete_shape_and_bad_date_are_refused(self):
        for change in (lambda d: d.update(modId=7),
                       lambda d: d["data"]["mod"].pop("description"),
                       lambda d: d.update(readDate="invalid")):
            doc = page()
            change(doc)
            result, _, saved = self.run_page(["--page", self.saved(doc)])
            self.assertEqual(2, result.returncode, result.stderr)
            self.assertEqual("unavailable", saved["pages"][0]["status"])
            self.assertTrue(saved["pages"][0]["reason"])

    def test_profile_facts_use_enabled_mods_and_active_plugins_only(self):
        instance = self.root / "instance"
        profile = instance / "profiles" / "P"
        profile.mkdir(parents=True)
        (instance / "ModOrganizer.ini").write_text("[General]\nselected_profile=@ByteArray(P)\n")
        (profile / "modlist.txt").write_text("+SyntheticMod\n-DisabledMod\n")
        (profile / "loadorder.txt").write_text("Active.esp\nOptional.esp\n")
        (profile / "plugins.txt").write_text("*Active.esp\nOptional.esp\n")
        mod = instance / "mods" / "SyntheticMod"
        mod.mkdir(parents=True)
        (mod / "meta.ini").write_text("[General]\nmodid=9001\nversion=1.0\n[installedFiles]\n1\\fileid=123\n")
        for name in ("Active.esp", "Optional.esp"):
            (mod / name).write_bytes(b"metadata-only: no plugin record is read")
        game = self.root / "game"
        (game / "Data").mkdir(parents=True)
        result, out, doc = self.run_page(["--page", self.saved(page()), "--instance", instance, "--profile", "P", "--game", game])
        self.assertEqual(0, result.returncode, result.stderr)
        facts = json.loads((out / doc["profileFacts"]).read_bytes())
        self.assertTrue(facts["complete"], facts["warnings"])
        self.assertEqual({"names": ["meta.ini"], "extensions": [".esp", ".esm", ".esl"]}, facts["directoryFilter"])
        self.assertEqual(["Active.esp"], [x["name"] for x in facts["activePlugins"]])
        self.assertEqual(["Active.esp"], facts["mods"][0]["activePlugins"])
        self.assertEqual(9001, facts["mods"][0]["nexusId"])
        self.assertEqual([123], facts["mods"][0]["installedFileIds"])
        directory = next(d for d in facts["directories"] if Path(d["path"]) == mod)
        self.assertEqual({"Active.esp", "Optional.esp", "meta.ini"}, set(directory["files"]))
        for entry in facts["inputs"]:
            if entry["sha256"]:
                self.assertEqual(hashlib.sha256(Path(entry["path"]).read_bytes()).hexdigest(), entry["sha256"])

    def test_existing_evidence_and_readonly_catalogue_are_not_output_destinations(self):
        path = self.saved(page())
        result, out, _ = self.run_page(["--page", path])
        self.assertEqual(0, result.returncode, result.stderr)
        before = (out / "pages.json").read_bytes()
        result, _, _ = self.run_page(["--page", path], output=out)
        self.assertEqual(2, result.returncode)
        self.assertEqual(before, (out / "pages.json").read_bytes())
        catalog = self.root / "catalog"
        result, _, _ = self.run_page(["--page", path, "--catalog", catalog], output=catalog / "bad-output")
        self.assertEqual(2, result.returncode)
        self.assertFalse(catalog.exists())


if __name__ == "__main__":
    unittest.main()

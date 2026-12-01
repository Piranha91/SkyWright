"""Quote integrity, explicit missing readings and profile checks for model-authored claims."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
import authorreading as A
from test_pagetext import page as raw_page


class AuthorReadingTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory(prefix="sw-authorreading-")
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.raw = self.root / "saved-page.json"
        self.raw.write_text("synthetic source, never a copied author page", encoding="utf-8")
        text = "🐈\nLoad Alpha.esp after Beta.esp.\nIf Optional.esp is active, use the patch."
        split = text.index("If Optional")
        self.page = {"pageId": 9001, "status": "available", "text": text,
            "textSha256": A.digest(text.encode()), "spanUnit": "unicode-code-points", "readDate": "2026-11-30",
            "url": "https://example.invalid/pages/9001", "name": "Synthetic Alpha",
            "source": {"path": str(self.raw), "sha256": A.digest(self.raw.read_bytes())},
            "passages": [{"id": "p000001", "start": 0, "end": 2, "text": text[:2]},
                         {"id": "p000002", "start": 2, "end": split, "text": text[2:split]},
                         {"id": "p000003", "start": split, "end": len(text), "text": text[split:]}]}
        self.pages = {"schemaVersion": 1, "producer": "pagetext", "targetPageId": 9001, "pages": [self.page]}
        self.claim = {"id": "load-order", "pageId": 9001, "textSha256": self.page["textSha256"], "kind": "order",
            "interpretation": "The model reads this as Beta preceding Alpha.",
            "quotes": [{"passageId": "p000002", "start": 2, "end": split - 1, "quote": text[2:split - 1]}],
            "mentions": [{"id": "a", "asWritten": "Alpha.esp", "confidence": "high", "reference": {"plugin": "Alpha.esp"}},
                         {"id": "b", "asWritten": "Beta.esp", "confidence": "high", "reference": {"plugin": "Beta.esp"}}],
            "order": ["b", "a"]}
        self.claims = {"schemaVersion": 1, "targetPageId": 9001, "model": "controlled test reading",
            "readings": [{"pageId": 9001, "textSha256": self.page["textSha256"], "state": "read"}], "claims": [self.claim]}
        self.meta = self.root / "meta.ini"
        self.meta.write_text("synthetic profile input")
        self.facts = {"schemaVersion": 1, "complete": True,
            "directoryFilter": {"names": ["meta.ini"], "extensions": [".esp", ".esm", ".esl"]},
            "inputs": [{"path": str(self.meta), "sha256": A.digest(self.meta.read_bytes())}],
            "directories": [{"path": str(self.root), "files": ["meta.ini"]}],
            "activePlugins": [{"name": "Alpha.esp"}, {"name": "Beta.esp"}],
            "mods": [{"nexusId": 9001, "folder": "Alpha", "activePlugins": ["Alpha.esp"], "installedFileIds": [123], "metadataKnown": True},
                     {"nexusId": 9002, "folder": "Beta", "activePlugins": ["Beta.esp"], "installedFileIds": [456], "metadataKnown": True}]}

    def test_true_quote_preserves_ai_attribution_and_emits_advisory_rule(self):
        report = A.verify(self.pages, self.claims, self.facts)
        self.assertEqual("read", report["readingStatus"])
        self.assertEqual(A.LABEL, report["label"])
        self.assertEqual([("Beta.esp", "Alpha.esp", "advice")], [(x["before"], x["after"], x["hardness"]) for x in report["rules"]])
        self.assertTrue(report["claims"][0]["quoteVerified"])
        self.assertIn(self.claim["quotes"][0]["quote"], report["rules"][0]["provenance"]["note"])

    def test_one_changed_character_refuses_the_claim_by_name(self):
        self.claim["quotes"][0]["quote"] = self.claim["quotes"][0]["quote"].replace("after", "AFTER")
        with self.assertRaisesRegex(A.Refusal, "claim 'load-order'.*not verbatim"):
            A.verify(self.pages, self.claims, self.facts)

    def test_wrong_passage_refuses_even_when_quote_exists_elsewhere(self):
        self.claim["quotes"][0]["passageId"] = "p000003"
        with self.assertRaisesRegex(A.Refusal, "claim 'load-order'.*passage"):
            A.verify(self.pages, self.claims, self.facts)

    def test_other_page_and_stale_text_hash_are_refused(self):
        self.claim["pageId"] = 9002
        with self.assertRaisesRegex(A.Refusal, "claim 'load-order'.*page"):
            A.verify(self.pages, self.claims, self.facts)
        self.claim["pageId"] = 9001
        self.claim["textSha256"] = "0" * 64
        with self.assertRaisesRegex(A.Refusal, "claim 'load-order'.*hash"):
            A.verify(self.pages, self.claims, self.facts)

    def test_utf16_offset_is_refused_while_unicode_code_point_offset_passes(self):
        A.verify(self.pages, self.claims, self.facts)
        self.claim["quotes"][0]["start"] += 1
        self.claim["quotes"][0]["end"] += 1
        with self.assertRaisesRegex(A.Refusal, "not verbatim"):
            A.verify(self.pages, self.claims, self.facts)

    def test_multiple_quotes_preserve_distinct_passages(self):
        p = self.page["passages"][2]
        self.claim["quotes"].append({"passageId": p["id"], "start": p["start"], "end": p["end"], "quote": p["text"]})
        self.claim["condition"] = {"text": "If Optional.esp is active", "check": {"kind": "plugin-active", "plugin": "Optional.esp"}}
        report = A.verify(self.pages, self.claims, self.facts)
        self.assertEqual(2, len(report["claims"][0]["quotes"]))
        self.assertEqual("false", report["claims"][0]["conditionResult"]["state"])
        self.assertEqual([], report["rules"])

    def test_unknown_installer_condition_remains_in_report_without_rule(self):
        self.claim["condition"] = {"text": "Depends on the installer option", "check": {"kind": "unknown"}}
        report = A.verify(self.pages, self.claims, self.facts)
        self.assertEqual([], report["rules"])
        self.assertEqual("unknown", report["claims"][0]["conditionResult"]["state"])
        self.assertEqual("Depends on the installer option", report["claims"][0]["conditionResult"]["text"])

    def test_missing_profile_or_inactive_filename_is_not_resolved(self):
        report = A.verify(self.pages, self.claims)
        self.assertEqual("cannot-be-resolved", report["claims"][0]["resolution"]["status"])
        self.assertEqual([], report["rules"])
        self.facts["activePlugins"] = [{"name": "Alpha.esp"}]
        report = A.verify(self.pages, self.claims, self.facts)
        self.assertEqual("not-in-this-profile", report["claims"][0]["resolution"]["status"])
        self.assertEqual([], report["rules"])

    def test_nexus_mapping_cannot_choose_one_of_several_active_plugins(self):
        self.claim["mentions"][0]["reference"] = {"nexusId": 9001}
        self.facts["activePlugins"].append({"name": "AlphaPatch.esp"})
        self.facts["mods"][0]["activePlugins"].append("AlphaPatch.esp")
        report = A.verify(self.pages, self.claims, self.facts)
        self.assertEqual([], report["rules"])
        self.assertEqual("cannot-be-resolved", report["claims"][0]["resolution"]["status"])
        self.assertIn("several", report["claims"][0]["resolution"]["reason"])

    def test_incomplete_facts_name_the_warning_instead_of_claiming_absence(self):
        self.facts.update(complete=False, warnings=["metadata for enabled mod Beta is unavailable"])
        report = A.verify(self.pages, self.claims, self.facts)
        mention = report["claims"][0]["resolution"]["mentions"][0]
        self.assertEqual("cannot-be-resolved", mention["status"])
        self.assertIn("incomplete", mention["reason"])
        self.assertIn(self.facts["warnings"][0], mention["reason"])
        self.assertNotIn("not supplied", mention["reason"])
        self.assertEqual([], report["rules"])

    def test_changed_profile_file_and_new_plugin_invalidate_facts(self):
        original = self.meta.read_bytes()
        self.meta.write_bytes(b"changed")
        with self.assertRaisesRegex(A.Refusal, "profile input.*changed"):
            A.verify(self.pages, self.claims, self.facts)
        self.meta.write_bytes(original)
        (self.root / "New.esp").write_bytes(b"new plugin")
        with self.assertRaisesRegex(A.Refusal, "directory.*changed"):
            A.verify(self.pages, self.claims, self.facts)

    def test_directory_currentness_uses_the_exported_filter(self):
        self.facts["directoryFilter"] = {"names": ["meta.ini"], "extensions": [".fixture"]}
        (self.root / "Listed.fixture").write_bytes(b"listed")
        self.facts["directories"][0]["files"].append("Listed.fixture")
        A.verify(self.pages, self.claims, self.facts)
        (self.root / "Added.fixture").write_bytes(b"added after preparation")
        with self.assertRaisesRegex(A.Refusal, "directory.*changed"):
            A.verify(self.pages, self.claims, self.facts)

    def test_changed_source_archive_is_refused(self):
        self.raw.write_bytes(b"different saved page")
        with self.assertRaisesRegex(A.Refusal, "source archive changed"):
            A.verify(self.pages, self.claims, self.facts)

    def test_clash_keeps_symptom_and_requires_the_page_mod_in_profile(self):
        # Deliberately arbitrary interpretation: the checker proves quotes and
        # profile facts, never whether this model interpretation is sensible.
        self.claim.update(kind="clash", symptom="The model records a blocked entrance.")
        self.claim.pop("order")
        report = A.verify(self.pages, self.claims, self.facts)
        self.assertEqual([], report["rules"])
        self.assertEqual(self.claim["symptom"], report["clashes"][0]["symptom"])
        self.facts["mods"] = [self.facts["mods"][1]]
        report = A.verify(self.pages, self.claims, self.facts)
        self.assertEqual([], report["clashes"])
        self.assertEqual("not-in-this-profile", report["claims"][0]["resolution"]["status"])

    def test_explicit_unresolved_reference_preserves_the_named_clash(self):
        self.claim.update(kind="clash", symptom="The model records a blocked entrance.",
                          condition={"text": "Depends on the installer option", "check": {"kind": "unknown"}})
        self.claim.pop("order")
        reason = "The page names this mod but establishes no exact filename or confirmed Nexus id."
        self.claim["mentions"][0]["reference"] = {"unresolved": reason}
        report = A.verify(self.pages, self.claims, self.facts)
        row = report["claims"][0]
        self.assertEqual(self.claim["symptom"], row["symptom"])
        self.assertEqual("cannot-be-resolved", row["resolution"]["status"])
        self.assertEqual(reason, row["resolution"]["mentions"][0]["reason"])
        self.assertEqual("unknown", row["conditionResult"]["state"])
        self.assertEqual([], report["rules"])
        self.assertEqual([], report["clashes"])

    def test_no_page_and_no_reading_are_different_explicit_states(self):
        report = A.verify(self.pages)
        self.assertEqual("available", report["pages"][0]["availability"])
        self.assertEqual("not-read", report["pages"][0]["reading"])
        self.pages["pages"] = [{"pageId": 9001, "status": "unavailable", "reason": "No saved page supplied."}]
        report = A.verify(self.pages)
        self.assertEqual("unavailable", report["pages"][0]["availability"])
        self.assertEqual("not-read", report["readingStatus"])
        self.assertEqual([], report["rules"])

    def test_missing_neighbour_reading_keeps_the_whole_reading_incomplete(self):
        self.pages["pages"].append({"pageId": 9002, "status": "unavailable", "reason": "No neighbour page."})
        report = A.verify(self.pages, self.claims, self.facts)
        self.assertEqual("incomplete", report["readingStatus"])

    def test_cli_records_report_and_rules_and_refuses_a_different_profile_hash(self):
        pages = self.root / "pages.json"
        facts = self.root / "facts.json"
        claims = self.root / "claims.json"
        pages.write_text(json.dumps(self.pages))
        facts.write_text(json.dumps(self.facts))
        self.claims["profileSha256"] = A.digest(facts.read_bytes())
        claims.write_text(json.dumps(self.claims))
        argv = [sys.executable, str(HERE.parent / "authorreading.py"), "--pages", str(pages), "--facts", str(facts), "--claims", str(claims)]
        env = {**os.environ, "SKYWRIGHT_RUNLOG_DIR": str(self.root / "runlog")}
        out = self.root / "verified"
        result = subprocess.run(argv + ["--out", str(out)], capture_output=True, text=True, timeout=30, env=env)
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        self.assertEqual(A.LABEL, json.loads((out / "report-9001.json").read_bytes())["label"])
        self.assertEqual("advice", json.loads((out / "rules-9001.json").read_bytes())["rules"][0]["hardness"])
        self.claims["profileSha256"] = "0" * 64
        claims.write_text(json.dumps(self.claims))
        result = subprocess.run(argv + ["--out", str(self.root / "bad")], capture_output=True, text=True, timeout=30, env=env)
        self.assertEqual(2, result.returncode)
        self.assertIn("profile-facts hash", result.stderr)
        self.assertFalse((self.root / "bad").exists())

    def test_full_saved_pages_through_real_preparation_and_verifier(self):
        instance = self.root / "instance"
        profile = instance / "profiles" / "P"
        profile.mkdir(parents=True)
        (profile / "modlist.txt").write_text("+Alpha\n+Beta\n")
        (profile / "loadorder.txt").write_text("Beta.esp\nAlpha.esp\n")
        (profile / "plugins.txt").write_text("*Beta.esp\n*Alpha.esp\n")
        for name, mid in (("Alpha", 9001), ("Beta", 9002)):
            folder = instance / "mods" / name
            folder.mkdir(parents=True)
            (folder / "meta.ini").write_text(f"[General]\nmodid={mid}\n")
            (folder / f"{name}.esp").write_bytes(name.encode())
            (self.root / f"{mid}.json").write_text(json.dumps(raw_page(mid, self.page["text"] if mid == 9001 else "A synthetic neighbour page.")))
        out = self.root / "prepared"
        env = {**os.environ, "SKYWRIGHT_RUNLOG_DIR": str(self.root / "runlog")}
        prepared = subprocess.run([str(A.SW.program("pagetext")), "--mod", "9001", "--page", str(self.root / "9001.json"),
            "--with", "9002", "--page", "9002=" + str(self.root / "9002.json"), "--instance", str(instance), "--profile", "P",
            "--game", str(self.root / "game"), "--out", str(out)], capture_output=True, text=True, encoding="utf-8", timeout=60, env=env)
        self.assertEqual(0, prepared.returncode, prepared.stdout + prepared.stderr)
        pages = json.loads((out / "pages.json").read_bytes())
        text = pages["pages"][0]["text"]
        quote = "Load Alpha.esp after Beta.esp."
        start = text.index(quote)
        passage = next(p for p in pages["pages"][0]["passages"] if p["start"] <= start < p["end"])
        self.claim.update(textSha256=pages["pages"][0]["textSha256"], quotes=[{"passageId": passage["id"], "start": start, "end": start + len(quote), "quote": quote}])
        self.claims["readings"] = [{"pageId": p["pageId"], "textSha256": p["textSha256"], "state": "read"} for p in pages["pages"]]
        self.claims["profileSha256"] = A.digest((out / "profile-facts.json").read_bytes())
        claims = self.root / "whole-reading.json"
        claims.write_text(json.dumps(self.claims))
        checked = self.root / "whole-verified"
        result = subprocess.run([sys.executable, str(HERE.parent / "authorreading.py"), "--pages", str(out / "pages.json"),
            "--claims", str(claims), "--facts", str(out / "profile-facts.json"), "--out", str(checked)],
            capture_output=True, text=True, encoding="utf-8", timeout=30, env=env)
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        report = json.loads((checked / "report-9001.json").read_bytes())
        self.assertEqual("read", report["readingStatus"])
        self.assertEqual(("Beta.esp", "Alpha.esp"), (report["rules"][0]["before"], report["rules"][0]["after"]))


if __name__ == "__main__":
    unittest.main()

from copy import deepcopy
from pathlib import Path
from tempfile import TemporaryDirectory
from types import SimpleNamespace
import unittest
from unittest.mock import patch

from motion_tune import summarize
import run_trials


class ScoreTests(unittest.TestCase):
    def setUp(self):
        coarse = dict(search="sampled", delta=8, budget=4096)
        fine = dict(search="sampled", delta=.5, budget=4096)
        self.rows = [dict(kind="plan", repeats=1, settings=[coarse, fine], subjects=2, cases=4, disk=False)]
        for split in ["train", "holdout"]:
            self.rows.append(dict(kind="subject", id=split, family=split, split=split,
                                  targets=[dict(id="a", expected="witness"), dict(id="b", expected="never")]))
            for setting, ms in [(coarse, 1), (fine, 10)]:
                self.rows.append(dict(kind="trial", id=split, setting=setting, repeat=0, ms=ms, allocated=0, results=[
                    dict(id="a", hit=False, answer=dict(decision="witness")),
                    dict(id="b", hit=False, answer=dict(decision="never"))]))
        self.rows.append(dict(kind="end", errors=0))

    def test_training_choice_is_frozen_before_holdout(self):
        self.assertEqual(summarize(self.rows)["selected"]["delta"], 8)
        self.rows[5]["results"][0]["answer"]["decision"] = "never"
        report = summarize(self.rows)
        self.assertEqual(report["fastestOnTraining"]["delta"], 8)
        self.assertEqual(report["scores"][0]["holdout"]["counts"]["missed"], 1)
        self.assertIsNone(report["selected"])

    def test_refusals_unknowns_and_false_alarms_disqualify(self):
        for verdict in ["cannot_tell", "refused", "witness"]:
            self.rows[2]["results"][1]["answer"]["decision"] = verdict
            self.assertEqual(summarize(self.rows)["selected"]["delta"], .5)

    def test_missing_rows_and_overlapping_families_reject_whole_run(self):
        for index in [1, 2, 4, 5, 6]:
            with self.assertRaises(ValueError):
                summarize(self.rows[:index] + self.rows[index + 1:])
        rows = deepcopy(self.rows)
        rows[4]["family"] = "train"
        with self.assertRaises(ValueError):
            summarize(rows)

    def test_cache_timings_never_choose_a_search(self):
        self.rows[0]["disk"] = True
        self.assertIsNone(summarize(self.rows)["selected"])

    def test_accurate_training_winner_that_slows_down_holdout_is_rejected(self):
        self.rows[5]["ms"] = 20
        report = summarize(self.rows)
        self.assertEqual(report["fastestOnTraining"]["delta"], 8)
        self.assertTrue(report["holdoutPassed"])
        self.assertTrue(report["speedCheck"]["train"]["passed"])
        self.assertFalse(report["speedCheck"]["holdout"]["passed"])
        self.assertIsNone(report["selected"])

    def test_missing_reference_reports_coverage_without_claiming_speed(self):
        self.rows[0]["settings"][1]["delta"] = .25
        report = summarize(self.rows)
        self.assertTrue(report["holdoutPassed"])
        self.assertIsNone(report["speedCheck"])
        self.assertIsNone(report["selected"])

    def test_screening_may_only_change_counters_and_cost(self):
        for setting, method in zip(self.rows[0]["settings"], ("adaptive", "screened")):
            setting.update(search=method, delta=.5)
        self.rows[3]["results"][0]["answer"]["stats"] = {"screenedPoses": 2}
        self.assertEqual(summarize(self.rows)["screenedComparisons"], 4)
        self.rows[3]["results"][0]["answer"]["time"] = .25
        with self.assertRaisesRegex(ValueError, "Screening changed"):
            summarize(self.rows)

    def test_reach_checks_record_casing_hits_and_complete_regions(self):
        with TemporaryDirectory() as folder:
            args = SimpleNamespace(out=Path(folder), mesh=["sample.nif"])
            def fixture(_, phase, *rest):
                file = args.out / (phase + ".json")
                warm = phase.endswith("warm")
                stats = dict(Hits=int(warm), Misses=int(not warm), Errors=0, Writes=int(not warm))
                run_trials.write(file, dict(region=dict(Status="uncertified", Box={"X": 1}), milliseconds=1,
                                            cache=None if phase.endswith("uncached") else stats))
                return file
            with patch.object(run_trials, "invoke", fixture):
                run_trials.reach(args)
            result, = run_trials.read(args.out / "reach-scores.json")
            self.assertEqual((result["status"], result["hits"]), ("uncertified", 1))


if __name__ == "__main__":
    unittest.main()

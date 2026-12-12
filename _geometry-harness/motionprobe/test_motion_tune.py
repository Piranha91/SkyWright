from copy import deepcopy
import unittest

from motion_tune import summarize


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


if __name__ == "__main__":
    unittest.main()

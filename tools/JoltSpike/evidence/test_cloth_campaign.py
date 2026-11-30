from types import SimpleNamespace
import unittest
from unittest.mock import patch

from test_collect_ci import collector
from test_round_two import cloth_fixture
from evidence_checks import cloth_attribution


class ClothCampaignContracts(unittest.TestCase):
    def test_bar_six_grades_only_probe_free_cloth_preparation(self):
        scoring = cloth_fixture((1, 2, 4, 8, 16, 32))
        for row in scoring["observations"]:
            if row["control"] == "mixed":
                row["window"]["callerCpuNanoseconds"] = 2500000
        attribution = cloth_fixture((1, 2, 4, 8, 16, 32))
        for result, mode in ((scoring, "scoring"), (attribution, "attribution")):
            result.update(ownerOutfit="two-support", otherWearersOutfit="layered",
                          fallbackHostProbes=mode == "attribution", **{"pass": mode})
        run = SimpleNamespace(campaign={"host": "linux-x64", "determinism": "on", "samples": 3},
                              proof={"cost-cloth-linux-x64-on": {}})
        observed = {"scoring": {"result": scoring}, "attribution": {"result": attribution}}
        with patch.object(collector, "variant_costs", return_value=[(run, observed)]):
            collector.grade_cloth([], [], {})
            self.assertEqual(run.proof["cost-cloth-linux-x64-on"]["score"]["highestPassingWearers"], 32)

            scoring.update(wholeWindowAvailable=False, unavailablePhases=["renderer"])
            run.proof["cost-cloth-linux-x64-on"].clear()
            with self.assertRaises(collector.EvidenceError) as caught:
                collector.grade_cloth([], [], {})
            self.assertEqual(caught.exception.reason, "missing_cost_window")
            self.assertEqual(run.proof["cost-cloth-linux-x64-on"]["score"]["highestPassingWearers"], 32)

    def test_bar_six_holds_before_grading_when_attribution_is_empty(self):
        scoring = cloth_fixture((1, 2, 4, 8, 16, 32))
        scoring.update(ownerOutfit="two-support", otherWearersOutfit="layered")
        attribution = {**scoring, "observations": [], "samples": [], "pass": "attribution", "fallbackHostProbes": True}
        run = SimpleNamespace(campaign={"host": "linux-x64", "determinism": "on", "samples": 3},
                              proof={"cost-cloth-linux-x64-on": {}})
        observed = {"scoring": {"result": scoring}, "attribution": {"result": attribution}}
        with patch.object(collector, "variant_costs", return_value=[(run, observed)]):
            with self.assertRaises(collector.EvidenceError) as caught:
                collector.grade_cloth([], [], {})
        self.assertEqual(caught.exception.reason, "missing_attribution")
        self.assertNotIn("score", run.proof["cost-cloth-linux-x64-on"])

    def test_attribution_matches_frame_identities_and_excludes_only_refused_samples(self):
        sizes = (1, 2, 4, 8, 16, 32)
        scoring = cloth_fixture(sizes)
        for mutation in (None, "frame", "digest", "duplicate", "omitted-sample", "refused-sample"):
            with self.subTest(mutation=mutation):
                attribution = cloth_fixture(sizes)
                row = attribution["observations"][0]
                sample = attribution["samples"][0]
                if mutation == "frame":
                    row["frame"] += 10
                    sample["frame"] += 10
                elif mutation == "digest":
                    row["digest"] = "different"
                elif mutation == "duplicate":
                    duplicate = next(index for index, other in enumerate(attribution["observations"])
                                     if other["control"] == row["control"] and other["rateHz"] == row["rateHz"]
                                     and other["posedWearers"] == row["posedWearers"] and other["frame"] != row["frame"])
                    attribution["observations"][duplicate] = row
                elif mutation == "omitted-sample":
                    attribution["samples"].pop(0)
                else:
                    row["attributionRefusal"] = {"reason": "SwitchCountOverflow", "phase": "contact"}
                    if mutation is None:
                        attribution["samples"].pop(0)

                if mutation is None:
                    cloth_attribution(scoring, attribution, 3)
                else:
                    with self.assertRaises(collector.EvidenceError) as caught:
                        cloth_attribution(scoring, attribution, 3)
                    self.assertEqual(caught.exception.reason, "missing_attribution")

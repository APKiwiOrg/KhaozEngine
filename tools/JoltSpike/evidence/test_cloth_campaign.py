from types import SimpleNamespace
import unittest
from unittest.mock import patch

from test_collect_ci import collector
from test_round_two import cloth_fixture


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

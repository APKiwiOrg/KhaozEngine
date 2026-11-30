from types import SimpleNamespace
import unittest

from test_collect_ci import collector
from test_round_two import cloth_fixture
from evidence_checks import CLOTH_ATTRIBUTION_PHASES, NATIVE, cloth_attribution


SIZES = (1, 2, 4, 8, 16, 32)


def attribution_fixture():
    result = cloth_fixture(SIZES)
    for row in result["observations"]:
        uses_jolt = row["control"] in ("mixed", "single-cape")
        row["window"].update(start=100, end=200)
        row["phaseTotals"] = [{"phase": phase, "exclusiveWallTicks": 2, "switchCount": 1}
                              for phase in CLOTH_ATTRIBUTION_PHASES]
        row["nativeWork"] = {key: int(uses_jolt) for key in NATIVE}
        row["nativeWork"].update(workerCpuNanoseconds=30 if uses_jolt else None,
                                 nativeClothMaterialScopes=int(uses_jolt), nativeClothContactScopes=int(uses_jolt),
                                 vendorClothPhases={"collisionScopes": int(uses_jolt), "solveScopes": int(uses_jolt),
                                                    "workerCollisionScopes": int(uses_jolt),
                                                    "workerSolveScopes": int(uses_jolt),
                                                    "workerCollisionCpuNanoseconds": 10 if uses_jolt else None,
                                                    "workerSolveCpuNanoseconds": 10 if uses_jolt else None,
                                                    "unattributedWorkerCpuNanoseconds": 10 if uses_jolt else None})
    return result


def grade_fixture(attribution):
    scoring = cloth_fixture(SIZES)
    for row in scoring["observations"]:
        if row["control"] == "mixed":
            row["window"]["callerCpuNanoseconds"] = 2500000
    for result, mode in ((scoring, "scoring"), (attribution, "attribution")):
        result.update(ownerOutfit="two-support", otherWearersOutfit="layered",
                      fallbackHostProbes=mode == "attribution", **{"pass": mode})
    run = SimpleNamespace(campaign={"host": "linux-x64", "determinism": "on", "samples": 3},
                          proof={"cost-cloth-linux-x64-on": {}})
    return run, {"scoring": {"result": scoring}, "attribution": {"result": attribution}}


class ClothCampaignContracts(unittest.TestCase):
    def test_bar_six_grades_only_probe_free_cloth_preparation(self):
        run, observed = grade_fixture(attribution_fixture())
        passes = [(run, observed)]
        scoring = observed["scoring"]["result"]
        collector.grade_cloth(passes)
        self.assertEqual(run.proof["cost-cloth-linux-x64-on"]["score"]["highestPassingWearers"], 32)

        scoring.update(wholeWindowAvailable=False, unavailablePhases=["renderer"])
        run.proof["cost-cloth-linux-x64-on"].clear()
        with self.assertRaises(collector.EvidenceError) as caught:
            collector.grade_cloth(passes)
        self.assertEqual(caught.exception.reason, "missing_cost_window")
        self.assertEqual(run.proof["cost-cloth-linux-x64-on"]["score"]["highestPassingWearers"], 32)

    def test_bar_six_holds_before_grading_when_attribution_is_empty(self):
        run, observed = grade_fixture({"observations": [], "samples": []})
        with self.assertRaises(collector.EvidenceError) as caught:
            collector.grade_cloth([(run, observed)])
        self.assertEqual(caught.exception.reason, "missing_attribution")
        self.assertNotIn("score", run.proof["cost-cloth-linux-x64-on"])

    def test_bar_six_rejects_matching_frames_without_attribution_measurements(self):
        attribution = attribution_fixture()
        run, observed = grade_fixture(attribution)
        passes = [(run, observed)]
        collector.grade_cloth(passes)
        self.assertEqual(run.proof["cost-cloth-linux-x64-on"]["score"]["highestPassingWearers"], 32)
        run.proof["cost-cloth-linux-x64-on"].clear()
        self.assertEqual(len(attribution["observations"]), 114)
        self.assertEqual(len(attribution["samples"]), 108)
        for row in attribution["observations"]:
            row["window"] = None
            del row["phaseTotals"], row["nativeWork"]
        for sample in attribution["samples"]:
            sample["window"] = None
        with self.assertRaises(collector.EvidenceError) as caught:
            collector.grade_cloth(passes)
        self.assertEqual(caught.exception.reason, "missing_attribution")
        self.assertNotIn("score", run.proof["cost-cloth-linux-x64-on"])

    def test_each_required_attribution_measurement_must_be_present(self):
        scoring = cloth_fixture(SIZES)
        cases = (("window", "callerCpuNanoseconds"), ("phaseTotals", "exclusiveWallTicks"),
                 ("phaseTotals", "switchCount"), ("phaseTotals", None),
                 ("nativeWork", "updates"), ("nativeWork", None))
        for section, metric in cases:
            with self.subTest(section=section, metric=metric):
                attribution = attribution_fixture()
                row = next(row for row in attribution["observations"] if row["control"] == "mixed")
                if metric is None:
                    del row[section]
                elif section == "phaseTotals":
                    row[section][0][metric] = None
                else:
                    row[section][metric] = None
                with self.assertRaises(collector.EvidenceError) as caught:
                    cloth_attribution(scoring, attribution, 3)
                self.assertEqual(caught.exception.reason, "missing_attribution")

    def test_attribution_matches_frame_identities_and_excludes_only_refused_samples(self):
        scoring = cloth_fixture(SIZES)
        for mutation in (None, "frame", "digest", "duplicate", "omitted-sample", "refused-sample"):
            with self.subTest(mutation=mutation):
                attribution = attribution_fixture()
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

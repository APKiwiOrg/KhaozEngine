import io
import json
from pathlib import Path
from types import SimpleNamespace
import unittest
from unittest.mock import patch
from zipfile import ZipFile

from test_collect_ci import collector, HEAD


RECIPE = "b" * 64
MERGE = "c" * 40
BASE = "d" * 40
PATH = ".github/workflows/m3-jolt-spike.yml"
PR = {"number": 7, "head": {"sha": HEAD}, "base": {"sha": BASE}}
RUN = {"id": 12, "head_sha": HEAD, "path": PATH, "event": "pull_request", "status": "completed",
       "conclusion": "success", "run_attempt": 2, "check_suite_id": 13, "pull_requests": [PR],
       "head_branch": "spike", "head_repository": {"id": 1}}


def zip_bytes(files):
    buffer = io.BytesIO()
    with ZipFile(buffer, "w") as archive:
        for name, data in files.items():
            archive.writestr(name, data)
    return buffer.getvalue()


class OfflineActions(collector.Actions):
    def __init__(self, change=None):
        self.head = HEAD
        self.input_sha256 = RECIPE
        self.prefix = "repos/owner/repo"
        self.run = dict(RUN)
        self.rows, self.archives, self.job_rows, self.assets = [], {}, [], {}
        if change == "foreign_workflow":
            self.run["path"] = ".github/workflows/product.yml"
        for rid, library in collector.NATIVE_FILES.items():
            native = f"{rid} library".encode()
            asset = f"lib/{rid}/{library}"
            symbol = "file.debug"
            self.assets[rid] = collector.sha256(native)
            libraries = f"{self.assets[rid]}  {asset}"
            symbols = f"{collector.sha256(b'symbol')}  symbols/{rid}/{symbol}"
            manifest = {
                "source": HEAD, "event_sha": MERGE, "pr_number": 7, "input_sha256": RECIPE,
                "kind": "native", "rid": rid, "configuration": "Release", "run": 12, "attempt": 2,
                "job": "native-build", "runner": f"host-{rid}", "arch": rid.split("-")[1],
                "files": {"native": self.assets[rid],
                          "library.sha256": collector.sha256(libraries.encode()),
                          "symbols.sha256": collector.sha256(symbols.encode())},
            }
            ctest = '<testsuite>' + ''.join(f'<testcase name="{case}" status="run"/>' for case in collector.NATIVE_TESTS) + '</testsuite>'
            loader = '<TestRun><Results>' + ''.join(
                f'<UnitTestResult testName="KhaozEngine.Tests.Physics.Jolt.NativeLoaderTests.Loader{index}" outcome="Passed"/>'
                for index in range(6)) + '</Results></TestRun>'
            if rid == "linux-x64":
                if change == "missing_artifact":
                    continue
                edits = {
                    "foreign_head": ("source", BASE), "wrong_fixture": ("input_sha256", "1" * 64),
                    "wrong_build": ("configuration", "Debug"), "producer": ("job", "native-lint"),
                    "foreign_event": ("event_sha", BASE), "attempt": ("attempt", 1),
                }
                if change in edits:
                    key, value = edits[change]
                    manifest[key] = value
                if change == "zero_trx":
                    loader = "<TestRun/>"
                if change == "missing_named_trx":
                    loader = loader.replace("NativeLoaderTests", "UnrelatedTests")
            self.job_rows.append({"id": len(self.job_rows)+1, "name": f"Package / Build: native-{rid}", "head_sha": HEAD,
                                  "run_id": 12, "run_attempt": 2, "runner_name": f"host-{rid}", "conclusion": "success"})
            self.add(rid, {asset: native, "receipt/manifest.json": json.dumps(manifest), "receipt/library.sha256": libraries,
                          "receipt/symbols.sha256": symbols, "receipt/ctest.xml": ctest,
                          "receipt/loader.trx": loader, "receipt/no-egress.txt": "offline", "receipt/runtime.txt": "runtime"},
                     digest_ok=change != "bad_digest" or rid != "linux-x64")
            self.add(f"symbols-{rid}", {symbol: b"symbol"})

    def add(self, name, members, digest_ok=True):
        index = len(self.rows) + 1
        self.archives[index] = data = zip_bytes(members)
        self.rows.append({"id": index, "name": f"m3-jolt-{name}-{HEAD}-a2", "expired": False,
                          "workflow_run": {"id": 12, "head_sha": HEAD}, "size_in_bytes": len(data),
                          "digest": f"sha256:{collector.sha256(data)}" if digest_ok else "sha256:" + "0"*64})

    def get(self, path):
        if path == "check-suites/13":
            return {"head_sha": MERGE, "pull_requests": [PR]}
        if path == f"git/commits/{MERGE}":
            return {"parents": [{"sha": BASE}, {"sha": HEAD}]}
        if path == "actions/runs/12":
            return self.run
        raise AssertionError(path)

    def pages(self, path, key):
        if key == "jobs":
            return self.job_rows
        if key == "artifacts":
            return self.rows
        raise AssertionError(path)

    def archive(self, path):
        return self.archives[int(path.split("/")[-2])]


class ReviewContracts(unittest.TestCase):
    def test_package_collection_refuses_one_invalid_proof(self):
        for mutation, reason in (
            (None, None), ("foreign_head", "foreign_head"), ("foreign_workflow", "wrong_workflow"),
            ("missing_artifact", "missing_artifact"), ("wrong_fixture", "wrong_fixture"),
            ("wrong_build", "wrong_build"), ("zero_trx", "missing_tests"), ("missing_named_trx", "missing_tests"),
            ("bad_digest", "bad_digest"), ("producer", "wrong_build"), ("foreign_event", "foreign_head"),
            ("attempt", "wrong_build"),
        ):
            with self.subTest(mutation=mutation):
                api = OfflineActions(mutation)
                def collect_package():
                    run = api.workflow(12, "pull_request")
                    evidence = api.artifacts(run, api.jobs(run))
                    collector.verify_package_run(evidence, (RECIPE, api.assets), smoke=False)
                    return evidence.proof
                with patch.object(collector, "gh", api.archive):
                    if reason:
                        with self.assertRaises(collector.EvidenceError) as caught:
                            collect_package()
                        self.assertEqual(caught.exception.reason, reason)
                    else:
                        self.assertEqual(set(collect_package()) & api.assets.keys(), api.assets.keys())

    def test_campaign_ref_is_exact_and_approval_counts_each_window(self):
        from campaign import parse_ref
        ref = "refs/heads/m3-campaign/physics/linux-x64/on/120/w1"
        entry = {"workload": "physics", "host": "linux-x64", "determinism": "on", "samples": 120, "windows": 2}
        self.assertEqual(parse_ref(ref), {**{key: value for key, value in entry.items() if key != "windows"}, "window": 1})
        for invalid in (ref + "/extra", ref.replace("/120/", "/601/"), ref.replace("/linux-x64/", "/win-x64/")):
            with self.subTest(ref=invalid), self.assertRaises(ValueError):
                parse_ref(invalid)
        selected = [SimpleNamespace(campaign=parse_ref(ref)), SimpleNamespace(campaign=parse_ref(ref[:-1] + "2"))]
        self.assertEqual(collector.approved_runs("physics", [entry], selected), selected)
        with self.assertRaises(collector.EvidenceError) as caught:
            collector.approved_runs("physics", [entry], selected[:1])
        self.assertEqual(caught.exception.reason, "missing_campaign")

    def test_pr_set_excludes_push_and_separates_duplicate_spike(self):
        from pr_attribution import BASELINE_WORKFLOWS

        baseline, *other = [{**RUN, "id": index, "path": path}
                            for index, path in enumerate(sorted(BASELINE_WORKFLOWS), 14)]
        duplicate = {**RUN, "id": 11}
        push = {**RUN, "id": 15, "event": "push"}
        selected, background = collector.select_pr_runs(RUN, [duplicate, RUN, baseline, *other, push], 7)
        self.assertEqual({row["id"] for row in selected}, {12, *(row["id"] for row in [baseline, *other])})
        self.assertEqual({row["id"] for row in background}, {11, 15})
        with self.assertRaises(collector.EvidenceError) as caught:
            collector.require_complete_jobs(baseline, [{"conclusion": "cancelled", "runner_name": None}], [])
        self.assertEqual(caught.exception.reason, "incomplete_run")

    def test_equal_partial_traces_and_unexercised_restores_are_refused(self):
        recipe = (Path(__file__).parent.parent / "Trace/Fixtures/ordered-world.bin").read_bytes()
        ticks = collector.trace_recipe_ticks(recipe)
        trace = {"Ticks": [{"Tick": tick, "Fields": [{"Path": "x", "Bits": tick}]}
                           for tick in range(1, ticks+1)], "RestoredTick": 32}
        self.assertEqual(len(collector.verify_trace(trace, ticks, 32)), ticks)
        for invalid in ({**trace, "Ticks": trace["Ticks"][:-1]}, {**trace, "RestoredTick": None}):
            with self.subTest(restore=invalid["RestoredTick"]), self.assertRaises(collector.EvidenceError):
                collector.verify_trace(invalid, ticks, 32)

    def test_missing_attribution_and_unmatched_cloth_do_not_qualify(self):
        with self.assertRaises(collector.EvidenceError) as caught:
            collector.physics_attribution({"attributionSamples": [], "coldWork": []}, 1)
        self.assertEqual(caught.exception.reason, "missing_attribution")
        with self.assertRaises(collector.EvidenceError) as caught:
            collector.cloth_score({"wholeWindowAvailable": False, "unavailablePhases": ["renderer"]}, 120)
        self.assertEqual(caught.exception.reason, "missing_cost_window")

    def test_candidate_requires_jolt_mesh_and_root_subtraction_results(self):
        from candidate_inventory import EXPECTED
        from test_round_two import trx_bytes

        anchors = {
            "KhaozEngine.Tests.Physics.CertifiedMeshSweepCoverageTests.SelectedMeshRetainsTheExactFirstTriangleEvent(jolt: True)",
            "KhaozEngine.Tests.Physics.CertifiedRigidSweepCorrespondenceTests.RotatedBoxRigidRootSubtractionCannotPublishClear(jolt: True)",
        }
        names = EXPECTED["game"]
        self.assertTrue(anchors <= set(names))
        for missing in anchors:
            with self.subTest(missing=missing):
                with self.assertRaises(collector.EvidenceError) as caught:
                    collector.verify_inventory("game", trx_bytes(name for name in names if name != missing))
                self.assertEqual(caught.exception.reason, "missing_tests")

    def test_reference_endpoint_exclusion_and_warm_allocation_budget(self):
        from test_round_two import cloth_fixture

        result = cloth_fixture((1, 2, 4, 8, 16, 32))
        summary = collector.cloth_score(result, 3)["rungs"]["16"]
        self.assertEqual(summary["referenceEndpointExclusions"], [(60, 1322, "handoff")])
        self.assertEqual(summary["phases"]["144/steady"]["addedCpuNanoseconds"]["p95"], 1500000)
        observed = next(row for row in result["observations"] if
                        (row["posedWearers"], row["rateHz"], row["phase"], row["control"]) == (16, 144, "steady", "mixed"))
        observed["window"]["callerManagedBytes"] = 8
        summary = collector.cloth_score(result, 3)
        self.assertEqual(summary["rungs"]["16"]["status"], "Hold")
        self.assertEqual(summary["highestPassingWearers"], 8)
        self.assertEqual(summary["firstFailingNeighbor"], 16)

    def test_artifact_table_scopes_campaign_feed_to_trace(self):
        receipt = {
            "push_sha": HEAD, "input_sha256": RECIPE, "repository": "owner/repo",
            "pr_check_suite_heads": [MERGE],
            "bars": [{"bar": number, "status": "Hold", "reproduction": ""} for number in (1, 3, 4)],
            "runs": {
                "12": {"campaign": None, "artifacts": {
                    "candidate": {"artifact_id": 31, "run": 12, "attempt": 2, "sha256": RECIPE,
                                  "managed_movement_receipts": ["fixtures/game.trx"]},
                }},
                "15": {"campaign": {"workload": "trace"}, "artifacts": {
                    "feed": {"artifact_id": 42, "run": 15, "attempt": 2, "sha256": RECIPE},
                }},
            },
        }
        rows = [line for line in collector.markdown(receipt).splitlines() if line.startswith(("| 1 |", "| 3 |", "| 4 |"))]
        self.assertEqual(len(rows), 3)
        self.assertNotIn("artifacts/42", rows[0])
        self.assertIn("artifacts/42", rows[1])
        self.assertIn("fixtures/game.trx", rows[1])
        self.assertNotIn("artifacts/42", rows[2])

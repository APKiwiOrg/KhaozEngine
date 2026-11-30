import json
from pathlib import Path
import sys
from types import SimpleNamespace
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

from test_collect_ci import collector, HEAD
from test_round_one import OfflineActions, RUN
from test_round_two import cloth_cost_archives


class CostCollectionContracts(unittest.TestCase):
    def collect_receipt(self, *, windows=1, cancelled=None, cancelled_cost=None, extra=None, repeat=None):
        runs = {13: ("linux-x64", 1), 14: ("osx-arm64", 1)}
        if extra is not None:
            runs[15] = ("linux-x64", extra)
        root = Path(__file__).resolve().parents[3]
        recipes = {key: (root / path).read_bytes() for key, path in collector.FIXTURES.items()}

        class TimedOutCosts(OfflineActions):
            repo = "owner/repo"

            def workflow(self, identifier, event):
                run = {**RUN, "id": identifier, "event": event, "html_url": ""}
                if event == "push":
                    rid, window = runs[identifier]
                    conclusion = "cancelled" if identifier == cancelled else "timed_out"
                    run.update(head_branch=f"m3-campaign/cloth/{rid}/on/3/w{window}", conclusion=conclusion)
                return run

            def jobs(self, run):
                if run["event"] == "pull_request":
                    names = ("Package / Package: native", "Test: native-lint", "Test: native-asan",
                             "Test: packaged candidate fixtures", "Test: cloth-qualification",
                             "Test: cloth-qualification-linux-arm64", "Test: cloth-qualification-win-x64",
                             *(f"Package / Build: native-{rid}" for rid in collector.NATIVE_FILES),
                             *(f"Test: native-smoke-{rid}" for rid in collector.NATIVE_FILES))
                elif run["id"] == cancelled and cancelled_cost is None:
                    names = ("Scope",)
                else:
                    names = ("Scope", f"Test: cost-cloth-{runs[run['id']][0]}-on")
                cost = cancelled_cost if run["id"] == cancelled else "timed_out"
                return [{"name": name, "conclusion": cost if name.startswith("Test: cost-") else "success",
                         "run_id": run["id"], "head_sha": HEAD, "run_attempt": 2,
                         "runner_name": None if cost == "cancelled" and name.startswith("Test: cost-") else "host",
                         "id": index}
                        for index, name in enumerate(names, 1)]

            def artifacts(self, run, jobs):
                rows = [row for row in self.rows if row["workflow_run"]["id"] == run["id"]]
                return collector.RunArtifacts(self, run, jobs, rows)

            def attribution(self, run, *args):
                return {"attributed_upper_bound_seconds": 0}

        api = TimedOutCosts()
        api.rows.clear()
        api.archives.clear()
        approval = {"sha": HEAD, "recipe_sha256": {key: collector.sha256(data) for key, data in recipes.items()},
                    "campaigns": [{"workload": "cloth", "host": rid, "determinism": "on", "samples": 3,
                                   "windows": windows if rid == "linux-x64" else 1}
                                  for rid in ("linux-x64", "osx-arm64")]}
        for run_id, (rid, window) in runs.items():
            if run_id == cancelled:
                continue
            scoring = cloth_cost_archives(rid, run_id, recipes["cloth"], window=window)["scoring"]
            api.add(f"cost-cloth-{rid}-on-scoring", scoring)
            api.rows[-1]["workflow_run"]["id"] = run_id

        with (
            patch.object(collector, "gh", api.archive),
            patch.object(collector, "recipe_blob", side_effect=lambda _, path: (root / path).read_bytes()),
        ):
            requested = list(runs) if repeat is None else [*runs, repeat]
            if cancelled is None and repeat is None:
                return collector.collect(api, 12, requested, approval)
            with TemporaryDirectory() as directory:
                approval_path = Path(directory) / "approval.json"
                approval_path.write_text(json.dumps(approval))
                output = Path(directory) / "receipt.json"
                args = ["collect-ci.py", "--repo", api.repo, "--head", HEAD, "--run", "12",
                        "--approval", str(approval_path), "--output", str(output)]
                for run_id in requested:
                    args.extend(("--campaign-run", str(run_id)))
                with patch.object(collector, "Actions", return_value=api), patch.object(sys, "argv", args):
                    self.assertEqual(collector.main(), 1)
                return json.loads(output.read_text())

    def assert_cloth_hold(self, receipt, reason):
        bar = next(row for row in receipt["bars"] if row["bar"] == 6)
        self.assertEqual(bar["status"], "Hold")
        self.assertEqual(bar["reason"], reason)

    def assert_scoring_proof(self, receipt, run_id, rid):
        run = receipt["runs"][str(run_id)]
        name = f"cost-cloth-{rid}-on-scoring"
        self.assertIn(name, run["artifacts"])
        proof = run["artifacts"][name]["observed"]["scoring"]
        self.assertEqual(proof["approval"]["request"]["runner"]["run"], str(run_id))
        self.assertEqual(run["cost_failure"]["reason"], "missing_attribution")

    def test_probe_free_physics_ratios_survive_absent_attribution(self):
        name = "cost-physics-linux-x64-on"
        run = SimpleNamespace(campaign={"host": "linux-x64", "determinism": "on", "window": 1, "samples": 1},
                              proof={name: {"manifests": {"identity.json": {
                                  "image": "ubuntu", "image_version": "1"}}}})
        observations = [{"case": case, "backend": backend, "digest": HEAD}
                        for case in ("tile", "active-dynamics") for backend in ("Bepu", "Jolt")]
        timings = [{**row, "tick": 120, "wallTicks": 100 if row["backend"] == "Bepu" else 200}
                   for row in observations]
        scoring = {"clockFrequencyHz": 1000000000, "host": {"rid": "linux-x64"},
                   "result": {"scoringSamples": timings, "matched": True, "observations": observations}}
        failures = collector.grade_physics([(run, {"scoring": scoring, "attribution": {"result": {
            "observations": observations, "matched": True, "attributionSamples": [], "coldWork": [],
        }}})], 120, {})
        self.assertTrue({"cost_bar", "missing_attribution"} <= {failure.reason for failure in failures})
        self.assertEqual(run.proof[name]["scoring_summary"]["tile"]["medianRatio"], 2)
        self.assertEqual(run.proof[name]["scoring_summary"]["active-dynamics"]["p95Ratio"], 2)

    def test_receipt_keeps_scoring_proofs_from_both_timed_out_runs(self):
        receipt = self.collect_receipt()
        self.assert_cloth_hold(receipt, "missing_attribution")
        self.assert_scoring_proof(receipt, 13, "linux-x64")
        self.assert_scoring_proof(receipt, 14, "osx-arm64")

    def test_absent_approved_window_holds_without_losing_other_scoring_proofs(self):
        receipt = self.collect_receipt(windows=2)
        self.assert_cloth_hold(receipt, "missing_campaign")
        self.assert_scoring_proof(receipt, 13, "linux-x64")
        self.assert_scoring_proof(receipt, 14, "osx-arm64")

    def test_run_cancelled_before_cost_job_holds_without_losing_later_scoring_proof(self):
        receipt = self.collect_receipt(cancelled=13)
        self.assert_cloth_hold(receipt, "incomplete_run")
        self.assert_scoring_proof(receipt, 14, "osx-arm64")
        self.assertEqual(receipt["runs"]["13"]["campaign_failure"]["reason"], "incomplete_run")

    def test_cancelled_attempt_with_listed_cost_job_holds_without_losing_later_scoring_proof(self):
        for cost in ("cancelled", "success"):
            with self.subTest(cost=cost):
                receipt = self.collect_receipt(cancelled=13, cancelled_cost=cost)
                self.assert_cloth_hold(receipt, "incomplete_run")
                self.assert_scoring_proof(receipt, 14, "osx-arm64")
                self.assertEqual(receipt["runs"]["13"]["campaign_failure"]["reason"], "incomplete_run")

    def test_duplicate_or_unapproved_windows_hold_without_losing_approved_proofs(self):
        for window in (1, 2):
            with self.subTest(window=window):
                receipt = self.collect_receipt(extra=window)
                self.assert_cloth_hold(receipt, "missing_campaign")
                self.assert_scoring_proof(receipt, 13, "linux-x64")
                self.assert_scoring_proof(receipt, 14, "osx-arm64")
                extra = receipt["runs"]["15"]
                self.assertEqual(extra["campaign_failure"]["reason"], "missing_campaign")
                if window == 1:
                    self.assert_scoring_proof(receipt, 15, "linux-x64")
                else:
                    self.assertEqual(extra["artifacts"], {})

    def test_requested_run_twice_writes_a_held_receipt_with_its_scoring_proof(self):
        receipt = self.collect_receipt(repeat=13)
        self.assert_cloth_hold(receipt, "missing_campaign")
        self.assert_scoring_proof(receipt, 13, "linux-x64")
        self.assert_scoring_proof(receipt, 14, "osx-arm64")
        self.assertEqual(receipt["runs"]["13"]["campaign_failure"]["reason"], "missing_campaign")

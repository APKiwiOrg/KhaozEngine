from pathlib import Path
import unittest
from unittest.mock import patch

from test_collect_ci import collector, HEAD
from test_round_one import OfflineActions, RUN
from test_round_two import cloth_cost_archives


class CostCollectionContracts(unittest.TestCase):
    def test_receipt_keeps_scoring_proofs_from_both_timed_out_runs(self):
        hosts = {13: "linux-x64", 14: "osx-arm64"}
        root = Path(__file__).resolve().parents[3]
        recipes = {key: (root / path).read_bytes() for key, path in collector.FIXTURES.items()}

        class TimedOutCosts(OfflineActions):
            repo = "owner/repo"

            def workflow(self, identifier, event):
                run = {**RUN, "id": identifier, "event": event, "html_url": ""}
                if event == "push":
                    run.update(head_branch=f"m3-campaign/cloth/{hosts[identifier]}/on/3/w1", conclusion="timed_out")
                return run

            def jobs(self, run):
                if run["event"] == "pull_request":
                    names = ("Package / Package: native", "Test: native-lint", "Test: native-asan",
                             "Test: packaged candidate fixtures", "Test: cloth-qualification",
                             "Test: cloth-qualification-linux-arm64", "Test: cloth-qualification-win-x64",
                             *(f"Package / Build: native-{rid}" for rid in collector.NATIVE_FILES),
                             *(f"Test: native-smoke-{rid}" for rid in collector.NATIVE_FILES))
                else:
                    names = ("Scope", f"Test: cost-cloth-{hosts[run['id']]}-on")
                return [{"name": name, "conclusion": "timed_out" if name.startswith("Test: cost-") else "success",
                         "run_id": run["id"], "head_sha": HEAD, "run_attempt": 2, "runner_name": "host", "id": index}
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
                    "campaigns": [{"workload": "cloth", "host": rid, "determinism": "on", "samples": 3, "windows": 1}
                                  for rid in hosts.values()]}
        for run_id, rid in hosts.items():
            scoring = cloth_cost_archives(rid, run_id, recipes["cloth"])["scoring"]
            api.add(f"cost-cloth-{rid}-on-scoring", scoring)
            api.rows[-1]["workflow_run"]["id"] = run_id

        with patch.object(collector, "gh", api.archive),                 patch.object(collector, "recipe_blob", side_effect=lambda _, path: (root / path).read_bytes()):
            receipt = collector.collect(api, 12, list(hosts), approval)
        bar = next(row for row in receipt["bars"] if row["bar"] == 6)
        self.assertEqual(bar["status"], "Hold")
        self.assertIn("missing_attribution", {error["reason"] for error in bar["failures"]})
        self.assertEqual(
            {str(run_id) for run_id, rid in hosts.items()
             if f"cost-cloth-{rid}-on-scoring" in receipt["runs"][str(run_id)]["artifacts"]},
            {str(run_id) for run_id in hosts})
        for run_id, rid in hosts.items():
            with self.subTest(rid=rid):
                run = receipt["runs"][str(run_id)]
                proof = run["artifacts"][f"cost-cloth-{rid}-on-scoring"]
                self.assertEqual(proof["observed"]["scoring"]["approval"]["request"]["runner"]["run"], str(run_id))
                self.assertEqual(run["cost_failure"]["reason"], "missing_attribution")

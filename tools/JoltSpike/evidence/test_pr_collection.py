import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
from types import SimpleNamespace
import unittest
from unittest.mock import patch

from test_collect_ci import collector, HEAD
from test_round_one import BASE, MERGE, PR, RECIPE, RUN, RUNNER, OfflineActions


ADVANCED = "e" * 40
STALE = "b" * 40


class CollectionContracts(unittest.TestCase):
    def test_collection_reads_pinned_binary_recipe_from_git(self):
        head = subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip()
        recipes = {key: collector.sha256(subprocess.check_output(["git", "cat-file", "blob", f"{head}:{path}"]))
                   for key, path in collector.FIXTURES.items()}

        def stop_after_recipe_verification(*args):
            raise collector.EvidenceError("missing_artifact", "The fixture has no remote archive")

        api = SimpleNamespace(head=head, prefix="repos/owner/repo", workflow=stop_after_recipe_verification)
        approval = {"sha": head, "recipe_sha256": recipes, "campaigns": []}
        with patch.object(collector, "gh", side_effect=AssertionError("Local recipe bytes need no GitHub request")):
            with self.assertRaises(collector.EvidenceError) as caught:
                collector.collect(api, 12, [], approval)
        self.assertEqual(caught.exception.reason, "missing_artifact")

    def test_pr_merge_remains_bound_to_the_run_after_main_advances(self):
        current = {**PR, "base": {**PR["base"], "ref": "main", "sha": ADVANCED}}
        run = {**RUN, "pull_requests": [current]}
        manifest = {"event_sha": MERGE, "pr_number": 7, "pr_base_sha": BASE}
        records = {
            "check-suites/13": {"head_sha": HEAD, "pull_requests": [current]},
            f"git/commits/{MERGE}": {"parents": [{"sha": BASE}, {"sha": HEAD}]},
            f"compare/{BASE}...main?per_page=1": {"status": "ahead"},
            f"compare/{STALE}...{BASE}?per_page=1": {"status": "ahead"},
            f"compare/{ADVANCED}...{BASE}?per_page=1": {"status": "behind"},
        }
        api = OfflineActions()
        with patch.object(api, "get", records.__getitem__):
            api.validate_pr_event(run, manifest)
            api.validate_pr_event(run, {"event_sha": MERGE, "pr_number": 7})
            api.validate_pr_event(run, {**manifest, "pr_base_sha": STALE})
            for invalid, base_status in (({**manifest, "pr_base_sha": ADVANCED}, "ahead"), (manifest, "diverged")):
                records[f"compare/{BASE}...main?per_page=1"]["status"] = base_status
                with self.subTest(base_status=base_status), self.assertRaises(collector.EvidenceError) as caught:
                    api.validate_pr_event(run, invalid)
                self.assertEqual(caught.exception.reason, "foreign_head")

    def test_held_pr_artifact_keeps_the_producer_runner_identity(self):
        api = OfflineActions("wrong_fixture")
        evidence = api.artifacts(api.run, api.jobs(api.run))
        rid = "linux-x64"
        with patch.object(collector, "gh", api.archive), evidence.open(rid) as archive:
            with self.assertRaises(collector.EvidenceError) as caught:
                evidence.manifest(rid, archive, "receipt/manifest.json", "native", f"Build: native-{rid}", rid)
        self.assertEqual(caught.exception.reason, "wrong_fixture")
        receipt = {"repository": "owner/repo", "push_sha": HEAD, "input_sha256": RECIPE,
                   "bars": [{"bar": 4, "status": "Hold", "reproduction": ""}], "pr_check_suite_heads": [HEAD],
                   "runs": {"12": {"campaign": None, "artifacts": evidence.proof}}}
        host = "/".join(RUNNER[key] for key in ("image", "image_version", "arch"))
        self.assertIn(f"{host}, 12/1/2", collector.markdown(receipt))


class ReceiptOutputContracts(unittest.TestCase):
    def test_markdown_receipt_points_to_a_separate_machine_readable_file(self):
        receipt = {"repository": "owner/repo", "push_sha": HEAD, "input_sha256": RECIPE, "pr_check_suite_heads": [HEAD],
                   "bars": [{"bar": 3, "status": "Pass", "reproduction": "trace"}], "runs": {},
                   "samples": ["x" * 64] * 1000}
        with TemporaryDirectory() as directory:
            output = Path(directory) / "receipt.md"
            args = ["collect-ci.py", "--repo", "owner/repo", "--head", HEAD, "--run", "12", "--output", str(output)]
            with (patch.object(collector, "Actions"), patch.object(collector, "collect", return_value=receipt),
                  patch.object(sys, "argv", args)):
                self.assertEqual(collector.main(), 0)
            machine = output.with_suffix(".json")
            data = machine.read_bytes()
            text = output.read_text()
            self.assertEqual(json.loads(data), receipt)
            self.assertIn(collector.sha256(data), text)
            self.assertNotIn("x" * 64, text)

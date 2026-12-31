#!/usr/bin/env python3
"""A release publishes only with a green complete Metal suite at its own commit."""

from pathlib import Path
import runpy
import shutil
import tempfile
import unittest
from unittest import mock

from metal_runs_fixture import GPU, HEAD, NIGHTLY, OLDER, ROOT, GitHub, launch, launch_process, run_url
import packed_gpu_gate_workflows as workflows
from packed_gpu_gate_workflows import Document

SCRIPT = "release-metal-gate.py"
ScopedRun = runpy.run_path(str(Path(__file__).with_name("ci-product-build.test.py")))["ScopedRun"]
TAG, MAIN = "refs/tags/v1.2.3", "refs/heads/main"
NOT_STARTED = dict(conclusion="cancelled", scope=None, rest=None, suite=None)
HAND = dict(workflow=GPU, event="workflow_dispatch")
RED = dict(conclusion="failure", suite="failure")
WORKING = dict(status="in_progress", suite="queued")


class GateTests(unittest.TestCase):
    def check(self, green, github, *phrases):
        """The verdict on a tag, and that a dispatch away from one never fails."""
        for ref in (TAG, TAG.replace("v1", "V1"), MAIN):
            code, summary, _ = launch(SCRIPT, github, GITHUB_REF=ref)
            self.assertEqual(0 if ref == MAIN or green else 1, code, summary)
            for phrase in phrases:
                self.assertIn(phrase, summary)
        return summary

    def test_the_newest_complete_suite_at_the_commit_decides(self):
        for case, runs, green in (
            ("a dispatch", [(1, HAND)], True),
            ("a night", [(1, {})], True),
            ("a nightly run by hand", [(1, dict(event="workflow_dispatch"))], True),
            ("another commit", [(1, dict(sha=OLDER)), (2, dict(sha=OLDER, **HAND))], False),
            ("the weekly run", [(1, dict(workflow=GPU))], False),
            ("the set of a landing", [(1, dict(rest=None, **HAND))], False),
            ("a run without a suite", [(1, dict(suite=None, rest=None))], False),
            ("a red suite", [(1, dict(HAND, **RED))], False),
            ("a green suite in a run that is red elsewhere", [(1, dict(HAND, conclusion="failure"))], True),
            ("a green suite in a run that still works", [(1, dict(HAND, status="in_progress"))], True),
            ("red after green", [(1, {}), (2, dict(HAND, **RED))], False),
            ("green after red", [(1, RED), (2, HAND)], True),
            ("an older run whose rerun passed last", [(1, dict(HAND, attempt=2, at=9)), (2, RED)], True),
            ("no result yet", [(1, dict(HAND, **WORKING))], False),
            ("a first attempt beside a green suite", [(1, {}), (2, dict(HAND, **WORKING))], True),
            ("a rerun beside a green suite", [(1, {}), (2, dict(HAND, attempt=2, **WORKING))], False),
            ("green after a run cancelled before its first job", [(1, dict(HAND, **NOT_STARTED)), (2, {})], True),
            ("a run cancelled before its first job after green", [(1, {}), (2, dict(HAND, **NOT_STARTED))], False),
            ("no job of a run that passed", [(1, dict(NOT_STARTED, conclusion="success")), (2, HAND)], False),
        ):
            with self.subTest(case):
                github = GitHub()
                for run_id, values in runs:
                    github.run(run_id, **values)
                self.check(green, github)

    def test_no_usable_answer_means_no_release(self):
        github = GitHub()
        github.run(1)
        github.run(2, **HAND)
        self.check(True, github)
        for broken in (NIGHTLY, GPU, "/runs/1/", "/runs/2/"):
            with self.subTest(broken):
                github.broken = broken
                self.check(False, github)
        github.broken = None
        github.run(3, repository="someone/engine", **HAND)
        self.check(False, github)

    def test_a_list_that_is_cut_off_means_no_release(self):
        github = GitHub()
        github.run(1, **HAND)
        github.unlisted = 1
        self.check(False, github)
        github = GitHub()
        github.run(1, at=9, **HAND)
        for number in range(2, 103):
            github.run(number, at=1, **HAND, **RED)
        self.check(True, github, run_url(1))
        github.unlisted_runs = 1
        self.check(False, github)

    def test_the_answer_names_the_commands_that_help(self):
        start = f"gh workflow run {GPU} --repo fixture/engine --ref"
        github = GitHub()
        self.assertIn(f"{start} main -f legs=metal-native", self.check(False, github, HEAD))
        _, summary, _ = launch(SCRIPT, github, GITHUB_REF=TAG)
        self.assertIn(f"{start} v1.2.3 -f legs=metal-native", summary)
        self.assertIn("gh run rerun 50 --repo fixture/engine --failed", summary)
        github.run(4, **HAND, **RED)
        self.check(False, github, run_url(4), "gh run rerun 4 --repo fixture/engine --failed")


class WorkflowTests(unittest.TestCase):
    def setUp(self):
        text = (ROOT / ".github/workflows/ci.yml").read_text(encoding="utf-8")
        self.jobs = Document("ci.yml", text).read()["jobs"]
        self.gate = self.jobs["metal-gate"]

    def runs(self, job, ref, event, result=None):
        run = ScopedRun({"github.ref": ref, "github.event_name": event, "needs.metal-gate.result": result,
                          "needs.prior-gate.result": "success"})
        return run.runs(self.jobs[job])

    def test_every_job_that_publishes_waits_for_the_gate(self):
        publishers = [name for name, job in self.jobs.items()
                      if any("nuget push" in step.get("run", "") for step in job["steps"])]
        self.assertEqual(["build-test-pack"], publishers)
        self.assertIn("metal-gate", self.jobs["build-test-pack"]["needs"])
        for event in ("push", "workflow_dispatch"):
            for result in ("success", "failure", "cancelled", "skipped"):
                with self.subTest(event, result=result):
                    self.assertTrue(self.runs("metal-gate", TAG, event))
                    self.assertEqual(result == "success", self.runs("build-test-pack", TAG, event, result))
        self.assertTrue(self.runs("metal-gate", MAIN, "workflow_dispatch"))
        self.assertTrue(self.runs("build-test-pack", MAIN, "workflow_dispatch", "failure"))
        with mock.patch.dict(workflows.STATUS, cancelled=True):
            self.assertFalse(self.runs("build-test-pack", TAG, "push", "success"))

    def test_the_job_has_the_files_and_the_rights_that_the_script_needs(self):
        self.assertEqual({"contents": "read", "actions": "read"}, self.gate["permissions"])
        checkout, step = self.gate["steps"]
        with tempfile.TemporaryDirectory() as folder:
            for name in checkout["with"]["sparse-checkout"].split():
                Path(folder, name).parent.mkdir(exist_ok=True)
                shutil.copy(ROOT / name, Path(folder, name))
            interpreter, *flags, script = step["run"].split()
            self.assertEqual(("python3", ["-B"]), (interpreter, flags))
            done = launch_process(folder, script, '[{"total_count":0,"workflow_runs":[]}]', GITHUB_REF=TAG)
            self.assertEqual((1, ""), (done.returncode, done.stderr))
            self.assertIn("gh workflow run", Path(folder, "GITHUB_STEP_SUMMARY").read_text(encoding="utf-8"))


if __name__ == "__main__":
    unittest.main()

#!/usr/bin/env python3
"""When the nightly Mac run works, what it runs and what it does to its issue."""

from itertools import product
import json
import os
from pathlib import Path
import runpy
import subprocess
import tempfile
import unittest
from unittest import mock

from metal_runs_fixture import (CALLER, GPU, HEAD, NIGHTLY, OLDER, REPO, REST, ROOT, SUITE, GitHub, launch,
                                launch_process, run_url)
import packed_gpu_gate_workflows as workflows
from packed_gpu_gate_workflows import Document, execute

SCRIPT = "nightly-mac.py"
LABELS = ("nightly-mac-red", "kind/backlog", "confidence/lead")
ScopedRun = runpy.run_path(str(Path(__file__).with_name("ci-product-build.test.py")))["ScopedRun"]
EVENTS = ("schedule", "workflow_dispatch")


def read_workflow(name):
    return Document(name, (ROOT / ".github/workflows" / name).read_text(encoding="utf-8")).read()


class DueTests(unittest.TestCase):
    def due(self, github):
        code, _, output = launch(SCRIPT, github, "due")
        self.assertEqual(0, code)
        return output

    def test_only_a_green_run_of_this_commit_saves_the_work(self):
        nothing_done = dict(suite=None, rest=None)
        for case, runs, needed in (
            ("nothing changed", [(1, {})], False),
            ("main changed", [(1, dict(sha=OLDER))], True),
            ("the first run ever", [], True),
            ("red at this commit", [(1, dict(sha=OLDER)), (2, dict(conclusion="failure", suite="failure"))], True),
            ("cancelled at this commit", [(1, dict(sha=OLDER)), (2, dict(conclusion="cancelled"))], True),
            ("green on a branch", [(1, dict(branch="feature/x"))], True),
            ("a run that found nothing to do after the green one", [(1, {}), (2, nothing_done)], False),
            ("a run without a suite alone", [(1, nothing_done)], True),
            ("an older green run of this commit", [(1, {}), (2, dict(sha=OLDER))], True),
        ):
            with self.subTest(case):
                github = GitHub()
                for run_id, values in runs:
                    github.run(run_id, **values)
                self.assertEqual(f"run={str(needed).lower()}\n", self.due(github))

    def test_an_answer_that_cannot_be_read_means_run(self):
        for broken in ("/runs[?]", "/jobs[?]"):
            with self.subTest(broken):
                github = GitHub()
                github.run(1)
                self.assertEqual("run=false\n", self.due(github))
                github.broken = broken
                self.assertEqual("run=true\n", self.due(github))
        github = GitHub()
        github.run(1, repository="someone/engine")
        self.assertEqual("run=true\n", self.due(github))

    def test_the_command_reads_github_cli(self):
        with tempfile.TemporaryDirectory() as folder:
            done = launch_process(folder, str(ROOT / "scripts" / SCRIPT), '{"total_count":0,"workflow_runs":[]}', "due")
            self.assertEqual(0, done.returncode, done.stderr)
            self.assertEqual("run=true\n", Path(folder, "GITHUB_OUTPUT").read_text(encoding="utf-8"))


class ReportTests(unittest.TestCase):
    LANDINGS = 120

    @classmethod
    def setUpClass(cls):
        folder = tempfile.TemporaryDirectory()
        cls.addClassCleanup(folder.cleanup)
        cls.checkout = Path(folder.name)
        env = {key: value for key, value in os.environ.items() if not key.startswith("GIT_")}
        env.update(GIT_CONFIG_GLOBAL=os.devnull, GIT_CONFIG_NOSYSTEM="1")
        subjects = ["base", *(f"Merge pull request #{100 + number} from @someone" for number in range(cls.LANDINGS))]
        stream = "".join(f"commit refs/heads/main\ncommitter F <f@example.invalid> {number} +0000\ndata {len(text)}\n{text}\n"
                         for number, text in enumerate(subjects, 1))
        subprocess.run(["git", "init", "-q", "--initial-branch=main", folder.name], check=True, env=env)
        subprocess.run(["git", "fast-import", "--quiet"], cwd=folder.name, input=stream, text=True, check=True, env=env)
        cls.commits = subprocess.check_output(["git", "rev-list", "--reverse", "main"], cwd=folder.name, text=True,
                                              env=env).split()

    def setUp(self):
        self.github = GitHub()

    def tonight(self, **values):
        values = {"suite": "failure", "conclusion": "failure", **values}
        self.github.run(50, sha=self.commits[-1], status="in_progress", **values)

    def report(self, green=False, red_job=False, **settings):
        code, summary, _ = launch(SCRIPT, self.github, "report", folder=self.checkout, GITHUB_SHA=self.commits[-1],
                                  GREEN=str(green).lower(), **settings)
        self.assertEqual(int(red_job), code)
        return summary

    def body(self, *command):
        found = [args for args in self.github.written if args[:2] == ("issue", command[0])]
        self.assertEqual(1, len(found), self.github.written)
        return found[0][found[0].index("--body") + 1]

    def open_issue(self, number=7, **values):
        self.github.issues.append({"number": number, "labels": list(LABELS), **values})

    def test_a_red_run_opens_one_issue_with_the_commits_the_red_jobs_and_the_run(self):
        good = self.commits[-4]
        self.github.run(40, sha=good)
        self.github.run(41, sha=self.commits[-3], conclusion="failure", suite="failure")
        self.github.run(42, sha=self.commits[-2], conclusion="cancelled", suite="failure")
        self.tonight(others=[("Metal / part", "failure"), ("Renderer tooling / renderer", "cancelled"),
                             ("Metal / probe", "skipped"), ("Report", "queued")])
        self.report()
        create, = (args for args in self.github.written if args[:2] == ("issue", "create"))
        self.assertEqual(set(LABELS), {value for flag, value in zip(create, create[1:]) if flag == "--label"})
        label, = (args for args in self.github.written if args[0] == "label")
        given = dict(zip(label, label[1:]))
        self.assertIn(f"\n{given['create']}|{given['--color']}|{given['--description']}\n",
                      (ROOT / "scripts/sync-labels.sh").read_text(encoding="utf-8"))
        body = self.body("create")
        self.assertIn(f"{run_url(50)}/attempts/1", body)
        self.assertIn(run_url(40), body)
        self.assertEqual([f"- {commit[:10]} #{100 + self.LANDINGS - back}"
                          for back, commit in enumerate(reversed(self.commits[-3:]), 1)],
                         [line for line in body.splitlines() if line.startswith("- ") and "#" in line])
        named = [line for line in body.splitlines() if line.startswith("- [")]
        self.assertEqual({CALLER[NIGHTLY] + SUITE, "Metal / part", "Renderer tooling / renderer"},
                         {line[3:].partition("]")[0] for line in named})
        self.assertNotIn("@someone", body)

    def test_a_second_red_run_adds_a_comment_to_the_open_issue(self):
        self.github.run(40, sha=self.commits[-2])
        self.open_issue()
        self.open_issue(5, pull_request={})
        self.tonight()
        self.report()
        self.assertEqual([("issue", "comment", "7")], [args[:3] for args in self.github.written])
        self.assertIn(self.commits[-1][:10], self.body("comment"))

    def test_a_green_run_closes_the_issue_with_a_comment(self):
        self.tonight(suite="success")
        self.report(green=True)
        self.assertEqual([], self.github.written)
        self.open_issue()
        self.report(green=True)
        (*command, comment), = self.github.written
        self.assertEqual(["issue", "close", "7"], command[:3])
        self.assertEqual("--comment", command[-1])
        self.assertIn(f"{run_url(50)}/attempts/1", comment)

    def test_a_long_list_of_commits_is_cut_and_counted(self):
        self.github.run(40, sha=self.commits[0])
        self.tonight()
        self.report()
        body = self.body("create")
        self.assertEqual(100, sum(line.startswith("- ") and "#" in line for line in body.splitlines()))
        self.assertIn(f"- and {self.LANDINGS - 100} more", body)
        self.assertIn(f"/compare/{self.commits[0]}...{self.commits[-1]}", body)

    def test_a_red_run_is_reported_without_a_green_one_to_compare_with(self):
        for case, prepare in (
            ("the first run ever", lambda: None),
            ("the green run cannot be read", lambda: setattr(self.github, "broken", "status=success")),
            ("its commit is not in the history", lambda: self.github.run(40, sha=OLDER)),
        ):
            with self.subTest(case):
                self.github = GitHub()
                self.tonight()
                prepare()
                self.report()
                self.assertIn(SUITE, self.body("create"))

    def test_jobs_that_cannot_be_read_never_make_a_green_run(self):
        self.tonight(suite="success")
        self.open_issue()
        self.github.broken = "/runs/50/.*jobs"
        with self.assertRaises(subprocess.CalledProcessError):
            self.report(green=True)
        self.assertEqual([], self.github.written)
        self.report()
        self.body("comment")

    def test_a_run_without_the_complete_suite_is_red(self):
        for case, jobs in (("no suite", dict(suite=None)), ("the set of a landing", dict(suite="success", rest=None))):
            with self.subTest(case):
                self.github = GitHub()
                self.tonight(**jobs)
                self.report(green=True, red_job=True)
                self.body("create")

    def test_the_rerun_of_an_older_run_leaves_the_issue_to_the_later_result(self):
        for case, later, reports in (
            ("later red", dict(conclusion="failure", suite="failure"), False),
            ("later green", {}, False),
            ("later cancelled", dict(conclusion="cancelled", suite="failure"), True),
            ("later nothing to do", dict(suite=None, rest=None), True),
        ):
            for green in (True, False):
                with self.subTest(case, green=green):
                    self.github = GitHub()
                    self.open_issue()
                    self.github.suite(50, attempt=1, suite="failure")
                    self.tonight(suite="success" if green else "failure", attempt=2)
                    self.github.run(51, sha=self.commits[-1], **later)
                    self.report(green=green, GITHUB_RUN_ATTEMPT="2")
                    self.assertEqual(reports, bool(self.github.written))
        self.github = GitHub()
        self.tonight(suite="success", rest=None, attempt=2)
        self.github.run(51, sha=self.commits[-1])
        self.report(green=True, red_job=True, GITHUB_RUN_ATTEMPT="2")
        self.assertEqual([], self.github.written)


class WorkflowTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.nightly, cls.gpu = read_workflow(NIGHTLY), read_workflow(GPU)
        cls.jobs = cls.nightly["jobs"]

    def called(self, job, event):
        """The workflow that a job calls, and what its expressions see. The event is the one of the caller."""
        call = self.jobs[job]
        name = call["uses"].rsplit("/", 1)[1]
        document = read_workflow(name)
        values = {"github.event_name": event, "github.sha": HEAD, "github.ref": "refs/heads/main",
                  "github.workflow": self.nightly["name"]}
        given = ScopedRun(values).value(call["with"])
        inputs = {key: spec.get("default") for key, spec in document["on"]["workflow_call"]["inputs"].items()}
        self.assertLessEqual(given.keys(), inputs.keys())
        return document, ScopedRun({**values, **{f"inputs.{key}": value for key, value in (inputs | given).items()}})

    def planned(self, document, run, job, step_id):
        step, = (step for step in document["jobs"][job]["steps"] if step.get("id") == step_id)
        return execute(ROOT, step["shell"], step["run"], tuple((key, run.text(value)) for key, value in step["env"].items()))

    def test_it_starts_at_the_quiet_hour_and_by_hand(self):
        self.assertEqual([{"cron": "10 21 * * *"}], self.nightly["on"]["schedule"])
        self.assertEqual({"schedule", "workflow_dispatch"}, self.nightly["on"].keys())

    def test_the_metal_call_runs_the_complete_suite_under_the_names_that_the_scripts_read(self):
        for event in EVENTS:
            with self.subTest(event):
                document, run = self.called("metal", event)
                plan = self.planned(document, run, "legs", "pick")
                rows = json.loads(plan["matrix"])["include"]
                self.assertEqual({("metal-native", "macos-26")}, {(row["leg"], row["runner"]) for row in rows})
                self.assertTrue(all(row["full"] for row in rows))
                names = [ScopedRun({f"matrix.{key}": value for key, value in row.items()}).text(
                    document["jobs"]["gpu-golden"]["name"]) for row in rows]
                names += [ScopedRun({f"matrix.{key}": value for key, value in row.items()}).text(
                    document["jobs"]["gpu-full-suite"]["name"]) for row in json.loads(plan["sharded"])]
                self.assertLessEqual({REST, SUITE}, set(names))
                self.assertEqual(CALLER[NIGHTLY], f"{self.jobs['metal']['name']} / ")

    def test_the_library_comes_from_product_ci_and_not_from_a_build_on_the_mac(self):
        for event in EVENTS:
            document, run = self.called("metal", event)
            plan = self.planned(document, run, "legs", "pick")
            run.values.update({"needs.legs.outputs.physics_rids": plan["physics-rids"], "needs.legs.result": "success"})
            stage = document["jobs"]["macos-physics-stage"]
            self.assertTrue(run.runs(stage))
            self.assertTrue(stage["runs-on"].startswith("ubuntu"))
            self.assertIn("osx-arm64", json.loads(plan["gpu-rids"]))

    def test_the_tooling_call_runs_the_headless_suite_on_the_mac_alone(self):
        for event in EVENTS:
            with self.subTest(event):
                document, run = self.called("tooling", event)
                plan = self.planned(document, run, "select", "select")
                row, = json.loads(plan["matrix"])["include"]
                self.assertEqual(("macos-26", HEAD), (row["os"], row["ref"]))
                self.assertEqual({"true"}, {plan["renderer"]})
                self.assertEqual({"false"}, {plan[suite] for suite in ("items", "nav", "coverage", "physics-trace")})
                run.values.update({f"matrix.{key}": value for key, value in row.items()} | {"runner.os": "macOS"})
                tests = {step["name"] for step in document["jobs"]["renderer"]["steps"]
                         if step.get("name", "").startswith("Test: ") and run.holds(run.condition(step.get("if", True)))}
                self.assertEqual({"Test: renderer-headless", "Test: renderer-fft", "Test: renderer-controls"}, tests)

    def test_which_jobs_run(self):
        calls = {"metal", "tooling"}
        for case, scope, answer, ref, results, cancelled, expected in (
            ("main changed", "success", "true", "main", {}, False, calls | {"report"}),
            ("nothing changed", "success", "false", "main", {}, False, set()),
            ("no answer", "failure", None, "main", {}, False, calls | {"report"}),
            ("a red suite", "success", "true", "main", {"metal": "failure"}, False, calls | {"report"}),
            ("a branch", "success", "true", "feature/x", {}, False, calls),
            ("cancelled", "success", "true", "main", dict.fromkeys(calls, "cancelled"), True, {"cancelled"}),
        ):
            with self.subTest(case), mock.patch.dict(workflows.STATUS, cancelled=cancelled):
                run = ScopedRun({"github.ref": f"refs/heads/{ref}", "needs.changes.outputs.run": answer})
                outcomes = run.with_results(self.jobs, {"changes": scope, **results})
                ran = {name for name, result in outcomes.items() if result != "skipped"} - {"changes"} - (
                    calls if cancelled else set())
                self.assertEqual(expected, ran)

    def test_a_result_is_green_only_when_scope_and_both_calls_passed(self):
        step = self.jobs["report"]["steps"][-1]
        for metal in ("success", "failure", "cancelled", "skipped"):
            for tooling, scope in product(("success", "failure"), repeat=2):
                run = ScopedRun({"needs.changes.result": scope, "needs.metal.result": metal, "needs.tooling.result": tooling})
                self.assertEqual(str(metal == tooling == scope == "success").lower(), run.text(step["env"]["GREEN"]))

    def test_a_cancelled_run_says_that_it_has_no_result(self):
        step, = self.jobs["cancelled"]["steps"]
        with tempfile.TemporaryDirectory() as folder:
            summary = Path(folder, "summary")
            subprocess.run(["bash", "-e", "-c", step["run"]], check=True,
                           env={**os.environ, "GITHUB_STEP_SUMMARY": str(summary)})
            self.assertIn("cancelled", summary.read_text(encoding="utf-8"))

    def test_only_the_report_of_main_can_write_and_only_to_issues(self):
        writes = {name: {scope for scope, level in job["permissions"].items() if level != "read"}
                  for name, job in self.jobs.items()}
        self.assertEqual({"issues"}, writes.pop("report"))
        self.assertEqual({frozenset()}, set(map(frozenset, writes.values())))
        self.assertEqual({"contents": "read"}, self.nightly["permissions"])
        checkout, = (step for step in self.jobs["report"]["steps"] if "actions/checkout@" in step.get("uses", ""))
        self.assertFalse({"ref", "repository"} & checkout["with"].keys())

    def test_it_never_shares_a_concurrency_group_with_another_gpu_run(self):
        groups = set()
        for event in EVENTS:
            _, nightly = self.called("metal", event)
            alone = ScopedRun({"github.event_name": event, "github.ref": "refs/heads/main",
                               "github.workflow": self.gpu["name"], "inputs.legs": "all"})
            groups |= {run.text(self.gpu["concurrency"]["group"]).lower() for run in (nightly, alone)}
        own = {ScopedRun({"github.ref": "refs/heads/main", "github.event_name": event}).text(
            self.nightly["concurrency"]["group"]).lower() for event in EVENTS}
        self.assertEqual((4, 1, 5), (len(groups), len(own), len(groups | own)))
        self.assertIs(False, self.nightly["concurrency"]["cancel-in-progress"])


if __name__ == "__main__":
    unittest.main()

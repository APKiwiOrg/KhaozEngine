#!/usr/bin/env python3
"""What both nightly workflows run and how they report results on main."""

from datetime import datetime
from itertools import product
import json
import os
from pathlib import Path
import runpy
import subprocess
import tempfile
import unittest
from unittest import mock

# Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2536
from metal_runs_fixture import (CALLER, GPU, HEAD, NIGHTLY, OLDER, REPO, REST, ROOT, SUITE, WINDOWS, GitHub, launch,
                                launch_process, run_url)
import packed_gpu_gate_workflows as workflows
from packed_gpu_gate_workflows import Document, execute

import nightly

SCRIPT = "nightly.py"
LABELS = ("nightly-mac-red", "kind/backlog", "confidence/lead")
ScopedRun = runpy.run_path(str(Path(__file__).with_name("ci-product-build.test.py")))["ScopedRun"]
EVENTS = ("schedule", "workflow_dispatch")


def read_workflow(name):
    return Document(name, (ROOT / ".github/workflows" / name).read_text(encoding="utf-8")).read()


class DueTests(unittest.TestCase):
    def due(self, github):
        code, _, output = launch(SCRIPT, github, "mac", "due")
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
            done = launch_process(folder, str(ROOT / "scripts" / SCRIPT), '{"total_count":0,"workflow_runs":[]}', "mac", "due")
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
        subprocess.run(["git", "update-ref", "refs/remotes/origin/main", "main"], cwd=folder.name, check=True, env=env)
        cls.commits = subprocess.check_output(["git", "rev-list", "--reverse", "main"], cwd=folder.name, text=True,
                                              env=env).split()

    def setUp(self):
        self.github = GitHub()

    def tonight(self, **values):
        values = {"suite": "failure", "conclusion": "failure", **values}
        self.github.run(50, sha=self.commits[-1], status="in_progress", **values)

    def report(self, green=False, red_job=False, platform="mac", **settings):
        code, summary, _ = launch(SCRIPT, self.github, platform, "report", folder=self.checkout, GITHUB_SHA=self.commits[-1],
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

    def test_windows_issue_names_failed_and_missing_provider_cases(self):
        self.tonight(workflow=WINDOWS, rest="failure", attempt=2)
        job = next(job for job in self.github.jobs[50, 2] if job["name"].endswith(" / rest"))
        job["steps"] = [{"name": "Test: Windows Vulkan provider contracts", "conclusion": "failure"}]
        self.github.downloads[50, "windows-vulkan-contracts-2"] = {
            "receipt.json": json.dumps({"failure_attribution": [{"test": "CandidateTests.OpenDevice"}],
                                        "census": {"missing": [["Candidate", "Test", "CandidateTests.CloseDevice", "id"]]},
                                        "problems": ["TEST_CENSUS_MISMATCH"]}),
            "fixture-receipt.json": json.dumps({"failure_attribution": [{"test": "CandidateTests.WaitForSubmission"}],
                                                "census": {"missing": []},
                                                "problems": ["FIXTURE_CASE_NOT_PASSED"]}),
        }
        self.report(platform="windows", GITHUB_RUN_ATTEMPT="2")
        body = self.body("create")
        self.assertIn("`CandidateTests.OpenDevice` failed.", body)
        self.assertIn("`CandidateTests.CloseDevice` gave no result.", body)
        self.assertIn("`TEST_CENSUS_MISMATCH`", body)
        self.assertIn("`CandidateTests.WaitForSubmission` failed.", body)
        receipts = self.github.downloads[50, "windows-vulkan-contracts-2"]
        for absent, named in (("receipt.json", "WaitForSubmission"), ("fixture-receipt.json", "OpenDevice")):
            with self.subTest(absent=absent):
                self.github.written.clear()
                self.github.downloads[50, "windows-vulkan-contracts-2"] = {
                    name: text for name, text in receipts.items() if name != absent}
                self.report(platform="windows", GITHUB_RUN_ATTEMPT="2")
                body = self.body("create")
                self.assertEqual(1, body.count("receipt could not be read"))
                self.assertIn(f"`CandidateTests.{named}` failed.", body)

    def test_mac_issue_names_the_function_and_the_source_that_the_strict_header_changes(self):
        finding = {"source": "src/worlddata/a.cpp", "function": "is_nan`(float)", "problem": "is not the same"}
        named = "`is_nan'(float)` in `native/src/worlddata/a.cpp` is not the same."
        for case, findings, expected, absent in (
            ("one function", [finding], [named, "native/README.md#strict-header-check"], "more in the log"),
            ("a source alone", [{**finding, "function": "", "problem": "does not compile"}],
             ["- `native/src/worlddata/a.cpp` does not compile."], "could not be read"),
            ("many", [finding] * 13, [named, "3 more in the log"], "could not be read"),
            ("no report", None, ["Its findings could not be read."], "`native/"),
        ):
            with self.subTest(case):
                self.github = GitHub()
                self.tonight(suite="success", others=[(nightly.STRICT_HEADER, "failure")], attempt=2)
                if findings is not None:
                    self.github.downloads[50, "strict-header-2"] = {"findings.json": json.dumps(findings)}
                self.report(GITHUB_RUN_ATTEMPT="2")
                body = self.body("create")
                self.assertTrue(all(text in body for text in expected), body)
                self.assertNotIn(absent, body)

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
        for case, jobs in (("no suite", dict(suite=None)), ("the set of a landing", dict(suite="success", rest=None)),
                           ("a green summary over a skipped rest", dict(suite="success", rest="skipped"))):
            with self.subTest(case):
                self.github = GitHub()
                self.tonight(**jobs)
                self.report(green=True, red_job=True)
                self.body("create")

    def test_cancellation_reports_completed_red_jobs_and_stopped_jobs_by_platform(self):
        for platform in nightly.PLATFORMS.values():
            with self.subTest(platform=platform.name):
                self.github = GitHub()
                self.tonight(workflow=platform.workflow, suite=None, rest="cancelled",
                             others=[("stage", "failure"), ("renderer", "in_progress"), ("probe", "queued")])
                self.report(green=True, platform=platform.name.lower(), DUE="true", CANCELLED="true")
                body = self.body("create")
                self.assertIn("cancelled", body)
                self.assertTrue(all(f"[{name}]" in body for name in ("stage", "renderer", "probe")))
                self.assertEqual(platform.name == "Windows", ".github/ci-projects.json" in body)

    def test_an_unchanged_or_off_main_cancelled_night_changes_no_issue(self):
        self.github.run(40, sha=self.commits[-1])
        self.tonight(suite=None, rest=None)
        self.report(CANCELLED="true")
        self.report(CANCELLED="true", DUE="true", GITHUB_REF="refs/heads/feature/x")
        self.assertEqual([], self.github.written)

    def test_the_rerun_of_an_older_run_leaves_the_issue_to_the_later_result(self):
        for case, later, reports in (
            ("later red", dict(conclusion="failure", suite="failure"), False),
            ("later green", {}, False),
            ("later cancelled", dict(conclusion="cancelled", suite="failure"), False),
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


class AuditTests(unittest.TestCase):
    NOW = datetime.fromisoformat("2026-12-31T22:00:00Z")
    LATE = "2026-12-31T10:30:00Z"

    def setUp(self):
        self.github = GitHub()
        self.github.remember = True
        for patch in (mock.patch.dict(os.environ, GITHUB_REPOSITORY=REPO),
                      mock.patch.object(nightly.suites, "gh", self.github),
                      mock.patch.object(nightly, "scheduled_head", return_value=HEAD),
                      mock.patch.object(nightly, "history", return_value=[]),
                      mock.patch.object(nightly, "current_history", return_value=[]),
                      mock.patch.object(nightly, "summarize")):
            patch.start()
            self.addCleanup(patch.stop)

    def test_both_missing_nights_are_reported_once_even_if_one_issue_has_closed(self):
        self.github.issues.append({"number": 6, "labels": ["nightly-mac-red"], "comments": 0})
        self.assertEqual(0, nightly.audit_nights(self.NOW))
        notes = [issue["body"] for issue in self.github.issues if "body" in issue] + [
            comment["body"] for comment in self.github.comments.get(6, [])]
        self.assertEqual(2, len(notes))
        self.assertTrue(all("missing" in body and "2026-12-30" in body for body in notes))
        self.github.issues[-1]["state"] = "closed"
        self.github.written.clear()
        self.assertEqual(0, nightly.audit_nights(self.NOW))
        self.assertEqual([], self.github.written)

    def test_a_late_green_schedule_and_an_unchanged_head_are_exempt(self):
        self.github.run(2, workflow=WINDOWS, created=self.LATE, updated=self.LATE)
        self.github.run(1, created="2026-12-29T21:15:00Z", updated="2026-12-29T22:20:00Z")
        self.assertEqual(0, nightly.audit_nights(self.NOW))
        self.assertEqual([], self.github.written)

    def test_a_late_dispatch_does_not_fill_the_schedule(self):
        self.github.run(2, workflow=WINDOWS, event="workflow_dispatch", created=self.LATE, updated=self.LATE)
        self.assertEqual(0, nightly.audit_nights(self.NOW))
        self.assertEqual({"nightly-mac-red", "nightly-windows-red"}, {
            issue["labels"][0] for issue in self.github.issues})

    def test_a_force_cancelled_night_is_recovered_and_deduplicated_against_its_report(self):
        self.github.run(3, workflow=WINDOWS, created=self.LATE, conclusion="cancelled",
                        suite=None, rest=None, scope=None)
        self.github.run(2, created=self.LATE, conclusion="cancelled",
                        others=[("Report", "success")])
        with mock.patch.dict(os.environ, GITHUB_RUN_ID="2", GITHUB_RUN_ATTEMPT="1", GITHUB_SHA=HEAD,
                             CANCELLED="true", DUE="true", GREEN="false"):
            self.assertEqual(0, nightly.report_result(nightly.PLATFORMS["mac"]))
        self.assertEqual(0, nightly.audit_nights(self.NOW))
        self.assertEqual(2, len(self.github.issues))
        self.assertEqual({}, self.github.comments)
        windows = next(issue for issue in self.github.issues if "nightly-windows-red" in issue["labels"])
        self.assertIn(f"{run_url(3)}/attempts/1", windows["body"])
        self.assertIn("cancelled", windows["body"])

    def test_an_unreadable_schedule_is_reported_as_an_error_without_a_missing_issue(self):
        self.github.broken = r"nightly-mac\.yml/runs.*event=schedule"
        self.assertEqual(1, nightly.audit_nights(self.NOW))
        windows, = self.github.issues
        self.assertIn("nightly-windows-red", windows["labels"])


class WorkflowTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.nightly, cls.gpu = read_workflow(NIGHTLY), read_workflow(GPU)
        cls.jobs = cls.nightly["jobs"]

    def called(self, job, event, nightly=None):
        """The workflow that a job calls, and what its expressions see. The event is the one of the caller."""
        nightly = nightly or self.nightly
        call = nightly["jobs"][job]
        name = call["uses"].rsplit("/", 1)[1]
        document = read_workflow(name)
        values = {"github.event_name": event, "github.sha": HEAD, "github.ref": "refs/heads/main",
                  "github.workflow": nightly["name"]}
        given = ScopedRun(values).value(call["with"])
        inputs = {key: spec.get("default") for key, spec in document["on"]["workflow_call"]["inputs"].items()}
        self.assertLessEqual(given.keys(), inputs.keys())
        return document, ScopedRun({**values, **{f"inputs.{key}": value for key, value in (inputs | given).items()}})

    def planned(self, document, run, job, step_id):
        step, = (step for step in document["jobs"][job]["steps"] if step.get("id") == step_id)
        return execute(ROOT, step["shell"], step["run"], tuple((key, run.text(value)) for key, value in step["env"].items()))

    def test_it_starts_at_the_quiet_hour_and_by_hand(self):
        for platform in nightly.PLATFORMS.values():
            triggers = read_workflow(platform.workflow)["on"]
            self.assertEqual({"schedule", "workflow_dispatch"}, triggers.keys())
            self.assertEqual([{"cron": f"{platform.start.minute} {platform.start.hour} * * *"}], triggers["schedule"])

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

    def test_windows_night_and_its_proof_dispatch_plan_the_same_jobs_without_a_mac(self):
        windows = read_workflow(WINDOWS)
        document, scheduled = self.called("vulkan", "schedule", windows)
        _, manual = self.called("vulkan", "workflow_dispatch", windows)
        dispatch = ScopedRun({"github.event_name": "workflow_dispatch", "github.workflow": document["name"],
                              "inputs.legs": "windows-vulkan-native", "inputs.renderer": "both", "inputs.pr-stage-source": ""})
        plan = self.planned(document, scheduled, "legs", "pick")
        self.assertEqual(plan, self.planned(document, manual, "legs", "pick"))
        self.assertEqual(plan, self.planned(document, dispatch, "legs", "pick"))
        rows = json.loads(plan["matrix"])["include"]
        self.assertEqual({("windows-vulkan-native", "windows-latest")}, {(row["leg"], row["runner"]) for row in rows})
        self.assertEqual({"rest", *(f"render-{part}" for part in range(1, 10))},
                         {row["shard"] for row in rows if not row.get("nativeRenderer") and row["full"]})
        self.assertEqual([("rest", "stock", False)], [(row["shard"], row["provider"], row.get("nativeRenderer", False))
                                                       for row in rows if row.get("windowsVulkanContracts")])
        contracts, = (step for step in document["jobs"]["gpu-golden"]["steps"]
                      if "scripts/test-windows-vulkan-fixtures.sh" in step.get("run", ""))
        checked = []
        for row in rows:
            context = ScopedRun({f"matrix.{name}": value for name, value in row.items()}
                                | {"steps.suite.outcome": "success"})
            if context.holds(context.condition(contracts["if"])):
                checked.append((row["leg"], row["shard"]))
        self.assertEqual([("windows-vulkan-native", "rest")], checked)
        self.assertEqual({"windows-vulkan-native"}, {row["leg"] for row in json.loads(plan["native-sharded"])})
        self.assertEqual(["win-x64"], json.loads(plan["physics-rids"]))
        self.assertEqual(("false", "false", "[]"), (plan["metal_candidate"], plan["metal_test_output"], plan["sync"]))
        self.assertTrue(all(job["runs-on"].startswith("ubuntu") for job in windows["jobs"].values() if "runs-on" in job))

    def test_a_focused_windows_dispatch_leaves_provider_contracts_to_rest(self):
        run = ScopedRun({"github.event_name": "workflow_dispatch", "github.workflow": self.gpu["name"],
                         "inputs.legs": "windows-vulkan-native", "inputs.renderTestFilter": "FullyQualifiedName~Golden",
                         "inputs.vulkanImplementation": "candidate"})
        row, = json.loads(self.planned(self.gpu, run, "legs", "pick")["matrix"])["include"]
        self.assertFalse(row.get("windowsVulkanContracts"))

    def test_sunday_keeps_both_linux_suites_native_renderer_parts_and_sync(self):
        run = ScopedRun({"github.event_name": "schedule", "github.workflow": self.gpu["name"]})
        plan = self.planned(self.gpu, run, "legs", "pick")
        self.assertEqual({"vulkan-native", "managed-vulkan-native"}, {row["leg"] for row in json.loads(plan["sharded"])})
        self.assertEqual({"vulkan-native"}, {row["leg"] for row in json.loads(plan["sync"])})
        self.assertEqual({"vulkan-native"}, {row["leg"] for row in json.loads(plan["native-sharded"])})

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
        for document, calls in ((self.nightly, {"metal", "tooling", "strict-header"}), (read_workflow(WINDOWS), {"vulkan"})):
            for case, scope, answer, ref, results, cancelled, expected in (
                ("main changed", "success", "true", "main", {}, False, calls | {"report"}),
                ("nothing changed", "success", "false", "main", {}, False, {"report"}),
                ("no answer", "failure", None, "main", {}, False, calls | {"report"}),
                ("a red suite", "success", "true", "main", dict.fromkeys(calls, "failure"), False, calls | {"report"}),
                ("a branch", "success", "true", "feature/x", {}, False, calls),
                ("cancelled main", "success", "true", "main", dict.fromkeys(calls, "cancelled"), True, {"report"}),
                ("cancelled branch", "success", "true", "feature/x", dict.fromkeys(calls, "cancelled"), True, set()),
            ):
                with self.subTest(platform=document["name"], case=case), mock.patch.dict(workflows.STATUS, cancelled=cancelled):
                    run = ScopedRun({"github.ref": f"refs/heads/{ref}", "needs.changes.outputs.run": answer})
                    outcomes = run.with_results(document["jobs"], {"changes": scope, **results})
                    ran = {name for name, result in outcomes.items() if result != "skipped"} - {"changes"}
                    self.assertEqual(expected, ran - (calls if cancelled else set()))
                    steps = document["jobs"]["report"]["steps"]
                    marker, = (step for step in steps if step.get("id") == "cancellation")
                    report, = (step for step in steps if "scripts/nightly.py" in step.get("run", ""))
                    if run.holds(run.condition(marker["if"])):
                        run.values[f"steps.{marker['id']}.outputs.cancelled"] = "true"
                    self.assertEqual(cancelled, run.text(report["env"]["CANCELLED"]) == "true")

    def test_a_result_is_green_only_when_every_job_passed(self):
        step, = (step for step in self.jobs["report"]["steps"] if "scripts/nightly.py" in step.get("run", ""))
        for metal in ("success", "failure", "cancelled", "skipped"):
            for tooling, strict, scope in product(("success", "failure"), repeat=3):
                run = ScopedRun({"needs.changes.result": scope, "needs.metal.result": metal, "needs.tooling.result": tooling,
                                 "needs.strict-header.result": strict})
                self.assertEqual(str(metal == tooling == strict == scope == "success").lower(), run.text(step["env"]["GREEN"]))

    def test_the_strict_header_check_waits_for_the_suites_and_uploads_what_the_report_reads(self):
        job = self.jobs["strict-header"]
        self.assertEqual(nightly.STRICT_HEADER, job["name"])
        self.assertLessEqual({"metal", "tooling"}, set(job["needs"]))
        self.assertLessEqual(job["timeout-minutes"], 20)
        upload, = (step for step in job["steps"] if "actions/upload-artifact@" in step.get("uses", ""))
        self.assertEqual("strict-header-2", ScopedRun({"github.run_attempt": "2"}).text(upload["with"]["name"]))
        folder = upload["with"]["path"].replace("${{ runner.temp }}", "$RUNNER_TEMP")
        self.assertTrue(any(f'--report "{folder}/findings.json"' in step.get("run", "") for step in job["steps"]))
        self.assertIn("strict-header", self.jobs["report"]["needs"])

    def test_only_the_report_of_main_can_write_and_only_to_issues(self):
        for document in (self.nightly, read_workflow(WINDOWS)):
            with self.subTest(platform=document["name"]):
                writes = {name: {scope for scope, level in job["permissions"].items() if level != "read"}
                          for name, job in document["jobs"].items()}
                self.assertEqual({"issues"}, writes.pop("report"))
                self.assertEqual({frozenset()}, set(map(frozenset, writes.values())))
                self.assertEqual({"contents": "read"}, document["permissions"])
                checkout, = (step for step in document["jobs"]["report"]["steps"]
                             if "actions/checkout@" in step.get("uses", ""))
                self.assertFalse({"ref", "repository"} & checkout["with"].keys())

    def test_it_never_shares_a_concurrency_group_with_another_gpu_run(self):
        windows = read_workflow(WINDOWS)
        group = self.gpu["concurrency"]["group"]
        keys = []
        for event in EVENTS:
            _, mac = self.called("metal", event)
            _, win = self.called("vulkan", event, windows)
            alone = ScopedRun({"github.event_name": event, "github.ref": "refs/heads/main",
                               "github.workflow": self.gpu["name"], "inputs.legs": "all"})
            keys.extend(run.text(group).lower() for run in (mac, win, alone))
        landing = ScopedRun({"github.event_name": "merge_group", "github.workflow": "Product CI",
                             "github.ref": "refs/heads/gh-readonly-queue/main", "github.run_id": "3",
                             "github.run_attempt": "1", "inputs.legs": "all"})
        keys.append(landing.text(group).lower())
        main = ScopedRun({"github.ref": "refs/heads/main"})
        for workflow in (self.nightly, windows):
            self.assertEqual("max", workflow["concurrency"]["queue"])
            keys.append(main.text(workflow["concurrency"]["group"]).lower())
        self.assertEqual(len(keys), len(set(keys)))
        self.assertEqual(self.nightly["jobs"]["report"]["concurrency"], windows["jobs"]["report"]["concurrency"])
        self.assertEqual("max", self.nightly["jobs"]["report"]["concurrency"]["queue"])


if __name__ == "__main__":
    unittest.main()

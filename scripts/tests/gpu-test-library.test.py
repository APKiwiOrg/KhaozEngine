#!/usr/bin/env python3
"""Exercise which library a GPU run started by hand takes, and what its last look at the source run refuses."""

import contextlib
import io
import json
import os
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest import mock

from side_by_side import SideBySide

HERE = Path(__file__).resolve().parent
base = runpy.run_path(str(HERE / "resolve-native-host.test.py"))
sys.path.insert(0, str(HERE.parent))
import gpu_test_library as library
from gpu_suite_stage import COMPILE_MATCH, EXACT_MATCH, check_qualification
from native_stage import LIBRARIES, abi_version, library_path, read_inventory, sha256
from packed_gpu_gate_workflows import EXECUTE, Call, Context, Dispatch, Document

ROOT, RID, Fixture, fixtures = base["ROOT"], base["RID"], base["ResolverFixture"], base["fixtures"]
WORKFLOWS = {path.name: path.read_text(encoding="utf-8") for path in (ROOT / ".github/workflows").glob("*.yml")}
GPU, PRODUCT = "cross-platform-gpu.yml", "product-ci.yml"
STAGE_JOBS = {"vulkan-stage", "macos-physics-stage", "windows-physics-stage", "metal-stage"}
SUMMARY_JOBS = {"gpu-full-suite", "gpu-native-renderer-receipt"}
RED = ("failure", "cancelled", "skipped", "timed_out", "neutral", "action_required", "stale")


def started(workflow=GPU, event="workflow_dispatch"):
    return dict(GITHUB_EVENT_NAME=event,
                GITHUB_WORKFLOW_REF=f"APKiwiOrg/KhaozEngine/.github/workflows/{workflow}@refs/heads/feature/x")


class FindTests(Fixture):
    def setUp(self):
        super().setUp()
        native = self.repo / "native"
        for name in ("README.md", "scripts/test_fixture.py", "tests/fixture.cpp", "src/fixture.hpp"):
            (native / name).parent.mkdir(parents=True, exist_ok=True)
            (native / name).write_text("first\n")
        self.git("add", "native")
        self.git("commit", "-qm", "Files of every kind")
        self.commit, self.source = self.git("rev-parse", "HEAD"), self.git("rev-parse", "HEAD:native")
        fixtures["write_stage"](self.repo, self.temp / "stage")
        self.stage = self.temp / "stage"
        self.env.update(FIXTURE_COMMIT=self.commit, FIXTURE_HOSTED="true", FIXTURE_RUNS="[]", **started())
        self.outputs = self.temp / "outputs"

    def take(self, *options, code=0, rid=RID, **environment):
        """Resolve like a stage job. Gives the library folder and what the job tells the later ones."""
        self.outputs.write_text("")
        path = self.resolve("--allow-reused-objects", "--gpu-test-run", str(self.outputs), *options, code=code, rid=rid,
                            **environment)
        told = dict(line.split("=", 1) for line in self.outputs.read_text().splitlines())
        if code:
            self.assertEqual({}, told)
            return path, None
        self.assertEqual((path / LIBRARIES[rid]).read_bytes(), (self.stage / library_path(rid)).read_bytes())
        return path, {**json.loads(told["source"]), "inputs": told["inputs"]}

    def change_run(self, run_id=42, **state):
        for name in (f"actions_runs_{run_id}", f"actions_runs_{run_id}_attempts_1"):
            path = self.hosted / name
            path.write_text(json.dumps({**json.loads(path.read_text()), **state}))

    def publish_unfinished(self, run_id=42, jobs=None, **options):
        """A run whose build jobs are green and whose other jobs did not start, apart from the given states."""
        numbers = self.publish(run_id=run_id, stage=self.stage, **options)
        self.change_run(run_id, status="in_progress", conclusion=None)
        listing = self.hosted / f"actions_runs_{run_id}_attempts_1_jobs?per_page=100"
        found = [job for job in json.loads(listing.read_text())["jobs"] if job["name"].startswith("Build: ")]
        for number, (name, conclusion) in enumerate((jobs or {}).items()):
            known = next((job for job in found if job["name"] == name), None)
            job = known or dict(found[0], id=9000 + number, name=name, steps=[])
            job.update(status="completed" if conclusion else "in_progress", conclusion=conclusion)
            if known is None:
                found.append(job)
        listing.write_text(json.dumps(dict(total_count=len(found), jobs=found)))
        return numbers

    def test_only_what_a_build_reads_decides_the_match(self):
        self.publish(stage=self.stage)
        for name, matches in (("README.md", True), ("scripts/test_fixture.py", True), ("src/fixture.hpp", False),
                              ("tests/fixture.cpp", False), ("ci/build-recipe.json", False),
                              ("scripts/native_isa.py", False)):
            with self.subTest(name):
                self.git("switch", "--detach", "-q", self.commit)
                self.commit_native(name, (self.repo / "native" / name).read_text() + "\n")
                path, told = self.take(code=0 if matches else 22, FIXTURE_RUNS="[42]")
                stage = path.parents[1] if matches else self.stage
                if matches:
                    self.assertEqual((COMPILE_MATCH, self.source, False), (told["match"], told["inputs"], told["open"]))
                # A test job gets the stage and its recorded tree, and proves both trees again.
                later = dict(KHAOZ_NATIVE_STAGE=str(stage))
                self.resolve("--allow-reused-objects", "--gpu-test-inputs", self.source, code=0 if matches else 21, **later)
        later = dict(KHAOZ_NATIVE_STAGE=str(self.stage))
        self.git("switch", "--detach", "-q", self.commit)
        self.commit_native("README.md", "second\n")
        self.resolve("--allow-reused-objects", "--gpu-test-inputs", self.source, **later)
        for name, code, options, environment in (
                ("without the recorded tree", 21, (), {}),
                ("another recorded tree", 21, ("--gpu-test-inputs", "a" * 40), {}),
                ("a nightly run", 2, ("--gpu-test-inputs", self.source), started("nightly-windows.yml"))):
            with self.subTest(name):
                self.resolve("--allow-reused-objects", *options, code=code, **later, **environment)

    def test_a_packed_job_of_a_run_by_hand_needs_the_same_tree(self):
        checker = "scripts/check-native-package.py"
        commit = self.commit_native(checker, (ROOT / "native" / checker).read_text())
        self.stage = self.temp / "packed stage"
        fixtures["write_stage"](self.repo, self.stage)
        package, qualification = self.temp / "KhaozEngine.Native.1.0.0.nupkg", self.temp / "qualification.json"
        self.add_package(self.publish(stage=self.stage, commit=commit, event="workflow_dispatch", branch="feature/x")[
            "Package: native"], self.stage, package.name)
        suite = ("--single-rid", "--gpu-suite-rid", "osx-arm64", "--gpu-suite-qualification", str(qualification))
        packed = {"package": ("--gpu-suite-package", str(package)), "pinned run": ("--gpu-suite-product-run", "42", "feature/x")}
        run = dict(FIXTURE_RUNS="[42]", FIXTURE_HEADS=json.dumps({"42": commit}), FIXTURE_EVENTS='{"42": "workflow_dispatch"}')
        for name, options in packed.items():
            self.resolve(*suite, *options, hosted_only=True, **run)
            qualification.unlink()
            with self.subTest(name, asks="for the looser rules"):
                self.resolve(*suite, *options, "--allow-reused-objects", "--gpu-test-run", str(self.outputs),
                             hosted_only=True, code=2, **run)
        self.commit_native("README.md", "second\n")
        for name, options in packed.items():
            with self.subTest(name, changed="README.md"):
                self.resolve(*suite, *options, hosted_only=True, code=22, **run)
                self.assertFalse(qualification.exists())

    def test_the_option_belongs_to_a_gpu_run_by_hand_and_to_nothing_else(self):
        self.publish(stage=self.stage)
        for name, environment in (("schedule", started(event="schedule")), ("nightly by hand", started("nightly-mac.yml")),
                                  ("Product CI by hand", started(PRODUCT)), ("a Mac at home", started("", ""))):
            with self.subTest(name):
                self.take(code=2, FIXTURE_RUNS="[42]", **environment)
        for options in (("--allow-ci-build",), ("--allow-local-build",), ("--checkout", str(self.repo)),
                        ("--same-run-stage", str(self.stage)), ("--physics-qualification", str(self.temp / "proof.json")),
                        ("--gpu-test-inputs", self.source)):
            with self.subTest(options[0]):
                self.take(*options, code=2, FIXTURE_RUNS="[42]")
        with self.subTest("a named run"):
            self.resolve("--single-rid", "--gpu-suite-rid", RID, "--gpu-suite-qualification", str(self.temp / "proof.json"),
                         "--allow-reused-objects", "--gpu-suite-run", "42", "--gpu-test-run", str(self.outputs),
                         hosted_only=True, code=2, FIXTURE_RUNS="[42]")

    def test_a_finished_green_run_goes_before_one_that_still_works(self):
        self.publish(run_id=41, stage=self.stage)
        self.publish_unfinished()
        working = dict(FIXTURE_UNFINISHED='{"in_progress": [42]}')
        _, told = self.take(FIXTURE_RUNS="[41]", **working)
        self.assertEqual((41, False, EXACT_MATCH), (told["run"], told["open"], told["match"]))
        self.commit_native("README.md", "second\n")
        _, told = self.take(FIXTURE_RUNS="[41]", **working)
        self.assertEqual((41, False, COMPILE_MATCH), (told["run"], told["open"], told["match"]))

    def test_a_run_that_turns_green_during_the_search_is_found(self):
        self.publish(stage=self.stage)
        _, told = self.take(FIXTURE_UNFINISHED='{"in_progress": [42]}', FIXTURE_ENDS="true")
        self.assertEqual((42, False), (told["run"], told["open"]))

    def test_a_green_run_needs_no_list_of_the_unfinished_ones(self):
        self.publish(stage=self.stage)
        lost = "Server Error (HTTP 502)|" * 4
        for name, code, runs, failures in (("found", 0, "[42]", lost), ("not found", 26, "[]", lost),
                                           ("both lists lost", 26, "[42]", lost + "Not found (HTTP 404)")):
            with self.subTest(name):
                (self.hosted / "failures-run list").unlink(missing_ok=True)
                _, told = self.take(code=code, FIXTURE_RUNS=runs, FIXTURE_FAILED_ENDPOINT="run list", FIXTURE_FAILURES=failures)
                self.assertEqual(None if code else (42, False), told and (told["run"], told["open"]))

    def test_the_second_look_goes_on_with_what_the_first_one_read(self):
        head, merge = self.merge_pull_request()
        self.publish(commit=head, checkout=merge, event="pull_request", stage=self.stage)
        # Without the tip of main no tree can be predicted, so only the log of the run tells what it built.
        self.git("update-ref", "-d", "refs/remotes/origin/main")
        checkout, tree, native = "a" * 40, "b" * 40, "c" * 40
        self.publish(run_id=41, commit=head, checkout=checkout, event="pull_request", stage=self.stage)
        (self.hosted / f"git_commits_{checkout}").write_text(
            json.dumps(dict(sha=checkout, tree=dict(sha=tree), parents=[dict(sha=self.commit), dict(sha=head)])))
        (self.hosted / f"git_trees_{tree}").write_text(
            json.dumps(dict(sha=tree, tree=[dict(path="native", type="tree", sha=native)])))
        pull_requests = dict(FIXTURE_HEADS=json.dumps({"41": head, "42": head}),
                             FIXTURE_EVENTS='{"41": "pull_request", "42": "pull_request"}')
        lost = ["Server Error (HTTP 502)"]
        with self.subTest("an older run without an answer does not hide a newer one that fits"):
            self.commit_native("README.md", "second\n")
            _, told = self.take(FIXTURE_RUNS="[42,41]", **pull_requests,
                                FIXTURE_ERRORS=json.dumps({f"git/trees/{native}?recursive=1": lost}))
            self.assertEqual((42, COMPILE_MATCH), (told["run"], told["match"]))
        with self.subTest("a run with other sources is not read again"):
            self.git("switch", "--detach", "-q", merge)
            self.commit_native("src/fixture.hpp", "second\n")
            self.take(code=22, FIXTURE_RUNS="[42]", **pull_requests,
                      FIXTURE_ERRORS=json.dumps({"actions/runs/42/attempts/1": ["", *lost]}))

    def test_an_exact_match_goes_first(self):
        self.publish(run_id=41, stage=self.stage)
        head = self.commit_native("README.md", "second\n")
        older = self.stage
        self.stage = self.temp / "newer stage"
        fixtures["write_stage"](self.repo, self.stage)
        self.publish(run_id=40, commit=head, stage=self.stage)
        _, told = self.take(FIXTURE_RUNS="[41,40]", FIXTURE_HEADS=json.dumps({"40": head}))
        self.assertEqual((40, EXACT_MATCH), (told["run"], told["match"]))
        self.assertTrue(older.exists())

    def test_the_library_of_an_unfinished_run_is_proven_by_its_own_build_job(self):
        jobs = self.publish_unfinished()
        for listed, status, rid in (("in_progress", "in_progress", "linux-x64"), ("queued", "queued", "osx-arm64"),
                                    ("in_progress", None, "win-x64")):
            with self.subTest(rid=rid, status=status):
                self.change_run(status=status)
                _, told = self.take(rid=rid, FIXTURE_UNFINISHED=json.dumps({listed: [42]}))
                self.assertEqual(dict(rid=rid, run=42, attempt=1, job=jobs[f"Build: native-{rid}"], match=EXACT_MATCH,
                                      open=True, inputs=self.source), told)
        requests = (self.hosted / "requests").read_text().splitlines()
        self.assertFalse([request for request in requests if request.startswith(f"actions/jobs/{jobs['Package: native']}/")])

    def test_the_metal_suite_gets_the_same_library_with_its_proof(self):
        jobs = self.publish_unfinished()
        head = self.commit_native("README.md", "second\n")
        qualification = self.temp / "qualification.json"
        self.outputs.write_text("")
        stage = self.resolve("--single-rid", "--gpu-suite-rid", "osx-arm64", "--gpu-suite-qualification", str(qualification),
                             "--allow-reused-objects", "--gpu-test-run", str(self.outputs), hosted_only=True,
                             FIXTURE_UNFINISHED='{"in_progress": [42]}')
        record = json.loads(qualification.read_text())
        self.assertEqual((COMPILE_MATCH, self.source, head, jobs["Build: native-osx-arm64"]), (
            record["native_match"], record["producer_source"]["native_inputs"], record["consumer_source"]["commit"],
            record["producer"]["job"]))
        self.assertEqual(record["sha256"], sha256(stage / library_path("osx-arm64")))

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2548
    def test_the_windows_host_stage_keeps_proof_when_the_producer_is_open(self):
        rid = "win-x64"
        jobs = self.publish_unfinished()
        qualification = self.temp / "qualification.json"
        library, told = self.take("--gpu-test-qualification", str(qualification), rid=rid,
                                  FIXTURE_UNFINISHED='{"in_progress": [42]}')
        proof = json.loads(qualification.read_text())
        self.assertEqual((told["run"], told["attempt"], jobs[f"Build: native-{rid}"]),
                         (proof["producer"]["run"], proof["producer"]["attempt"], proof["producer"]["job"]))
        self.assertEqual(sha256(library / LIBRARIES[rid]), proof["sha256"])

    def test_an_unfinished_run_that_cannot_turn_green_gives_no_library(self):
        def broken_log(change):
            log = self.hosted / f"actions_jobs_{self.jobs[f'Build: native-{RID}']}_logs"
            log.write_text(change(log.read_text()))

        def forked():
            self.change_run(head_repository=dict(id=10))

        def substituted():
            path = self.hosted / f"actions_artifacts_{self.jobs[f'Build: native-{RID}'] + 100}_zip"
            path.write_bytes(path.read_bytes() + b"another archive")

        nothing = lambda: None
        for name, states, prepare in (
                ("the build works", {f"Build: native-{RID}": None}, nothing),
                ("the build is red", {f"Build: native-{RID}": "failure"}, nothing),
                ("a native test is red", {f"Test: native-managed-{RID}": "failure"}, nothing),
                ("a native test is skipped", {"Test: native-managed-linux-x64${{ matrix.none }}": "skipped"}, nothing),
                ("cancelled", {}, lambda: self.change_run(status="completed", conclusion="cancelled")),
                ("ended red", {}, lambda: self.change_run(status="completed", conclusion="failure")),
                ("from a fork", {}, forked),
                ("another archive", {}, substituted),
                ("no checkout in the log", {}, lambda: broken_log(lambda text: text.replace("Syncing repository", "Syncing"))),
                ("another checkout", {}, lambda: broken_log(lambda text: text.replace(self.commit, "a" * 40))),
                ("another Git", {}, lambda: broken_log(lambda text: text.replace("/usr/bin/git", "/tmp/git"))),
                ("no digest", {}, lambda: broken_log(lambda text: text.replace("SHA256 digest", "Digest")))):
            with self.subTest(name):
                self.jobs = self.publish_unfinished(jobs=states)
                prepare()
                self.take(code=22, FIXTURE_UNFINISHED='{"in_progress": [42]}')
        self.publish_unfinished(jobs={f"Test: native-managed-{RID}": "success", "Test: product (1)": "failure"})
        self.take(FIXTURE_UNFINISHED='{"in_progress": [42]}')

    def merge_pull_request(self):
        self.git("commit", "--allow-empty", "-qm", "Head of the pull request")
        head = self.git("rev-parse", "HEAD")
        self.git("switch", "--detach", "-q", self.commit)
        self.git("commit", "--allow-empty", "-qm", "Newer base")
        self.git("merge", "-q", "--no-ff", "-m", "Merge pull request", head)
        self.stage = self.temp / "merged stage"
        fixtures["write_stage"](self.repo, self.stage)
        return head, self.git("rev-parse", "HEAD")

    def test_a_pull_request_run_counts_only_where_its_head_is_known(self):
        head, merge = self.merge_pull_request()
        self.publish_unfinished(commit=head, checkout=merge, event="pull_request")
        run = dict(FIXTURE_UNFINISHED='{"in_progress": [42]}', FIXTURE_HEADS=json.dumps({"42": head}),
                   FIXTURE_EVENTS='{"42": "pull_request"}')
        _, told = self.take(**run)
        self.assertEqual((EXACT_MATCH, self.source), (told["match"], told["inputs"]))
        self.git("switch", "--orphan", "elsewhere", "-q")
        self.git("checkout", "-q", self.commit, "--", "native")
        self.git("commit", "-qm", "The same native tree without the history")
        self.assertEqual(self.source, self.git("rev-parse", "HEAD:native"))
        self.take(code=22, **run)

    def test_an_unfinished_run_with_other_sources_gives_no_library(self):
        self.publish_unfinished()
        working = dict(FIXTURE_UNFINISHED='{"in_progress": [42]}')
        with self.subTest("a header"):
            self.commit_native("src/fixture.hpp", "second\n")
            self.take(code=22, **working)
        with self.subTest("a README"):
            self.git("switch", "--detach", "-q", self.commit)
            self.commit_native("README.md", "second\n")
            _, told = self.take(**working)
            self.assertEqual((COMPILE_MATCH, True, self.source), (told["match"], told["open"], told["inputs"]))

    def test_a_producer_tree_that_github_lists_in_part_is_no_match(self):
        elsewhere = self.temp / "elsewhere"
        shutil.copytree(self.repo, elsewhere)
        own, self.repo = self.repo, elsewhere
        commit = self.commit_native("README.md", "Only GitHub knows this tree\n")
        tree, native = self.git("rev-parse", f"{commit}^{{tree}}"), self.git("rev-parse", f"{commit}:native")
        self.stage = self.temp / "elsewhere stage"
        fixtures["write_stage"](elsewhere, self.stage)
        entries = [dict(zip(("mode", "type", "sha", "path"), (*line.split("\t")[0].split(), line.split("\t")[1])))
                   for line in self.git("ls-tree", "-rt", native).splitlines()]
        parent = self.git("rev-parse", f"{commit}^")
        self.repo = own
        self.publish(commit=commit, stage=self.stage)
        (self.hosted / f"git_commits_{commit}").write_text(
            json.dumps(dict(sha=commit, tree=dict(sha=tree), parents=[dict(sha=parent)])))
        (self.hosted / f"git_trees_{tree}").write_text(
            json.dumps(dict(sha=tree, tree=[dict(path="native", type="tree", sha=native)])))
        listing = self.hosted / f"git_trees_{native}?recursive=1"
        whole = dict(sha=native, truncated=False, tree=entries)
        for name, answer, matches in (
                ("whole", whole, True), ("cut short", {**whole, "truncated": True}, False),
                ("another tree", {**whole, "sha": "a" * 40}, False), ("no flag", dict(sha=native, tree=entries), False),
                ("one file missing", {**whole, "tree": entries[:-1]}, False), ("no answer", None, False)):
            with self.subTest(name):
                listing.unlink() if answer is None else listing.write_text(json.dumps(answer))
                _, told = self.take(code=0 if matches else 22, FIXTURE_RUNS="[42]",
                                    FIXTURE_HEADS=json.dumps({"42": commit}))
                self.assertEqual(native if matches else None, told and told["inputs"])


class SourceRunTests(unittest.TestCase):
    """The last look at the source run, against the answers of GitHub at each poll."""

    BUILD, WORLD_DATA, PHYSICS, MANAGED = (f"Build: native-{RID}", *(
        f"Test: native-{part}-{RID}" for part in ("worlddata", "physics", "managed")))
    GREEN = dict.fromkeys((BUILD, WORLD_DATA, PHYSICS, MANAGED), "success")

    def setUp(self):
        self.now = 0
        self.resolver = runpy.run_path(str(ROOT / "scripts/resolve-native-stage.py"))
        shared = self.resolver["jobs_in_attempt"].__globals__
        shared.update(github_object=self.answer, sleep=self.pass_time, GITHUB_RETRY_DELAYS=())
        self.resolver["github_object"] = self.answer
        self.enterContext(mock.patch.multiple(library, monotonic=lambda: self.now, sleep=self.pass_time))

    def pass_time(self, seconds):
        self.now += seconds

    def answer(self, path):
        run, jobs = self.polls[min(int(self.now // 60), len(self.polls) - 1)]
        run = dict(id=42, path=".github/workflows/product-ci.yml", head_sha="a" * 40, run_attempt=1, status="in_progress",
                   conclusion=None, repository=dict(id=9, full_name="APKiwiOrg/KhaozEngine"), head_repository=dict(id=9)) | run
        if not path.endswith("per_page=100"):
            return run
        attempt = int(path.split("/attempts/")[1].split("/")[0])
        listed = [dict(id=100 + number, name=name, run_id=42, run_attempt=attempt, head_sha="a" * 40,
                       status="completed" if conclusion else "queued", conclusion=conclusion)
                  for number, (name, conclusion) in enumerate(jobs.items())]
        return dict(total_count=len(listed) + run.get("uncounted", 0), jobs=listed)

    def look(self, *polls, rid=RID, job=100, wait=600):
        self.now, self.polls = 0, polls
        source = dict(rid=rid, run=42, attempt=1, job=job, match=EXACT_MATCH, open=True)
        with contextlib.redirect_stdout(io.StringIO()):
            library.confirm(self.resolver, [source], wait=wait)
        return self.now

    def refusal(self, *polls, **options):
        with self.assertRaises(library.Unconfirmed) as refused:
            self.look(*polls, **options)
        return str(refused.exception)

    def test_green_native_tests_are_enough(self):
        self.assertEqual(0, self.look(({}, {**self.GREEN, "Test: product (1)": None})))
        ended = dict(status="completed", conclusion="failure")
        self.assertEqual(0, self.look((ended, {**self.GREEN, "Test: product (1)": "failure", "Package: native": "failure"})))
        mac = {"Build: native-osx-arm64": "success", "Test: native-managed-osx-arm64": "success", self.PHYSICS: "failure"}
        self.assertEqual(0, self.look(({}, mac), rid="osx-arm64"))

    def test_it_waits_for_a_test_that_is_open_or_did_not_start(self):
        works = {**self.GREEN, self.PHYSICS: None}
        del works[self.MANAGED]
        self.assertEqual(120, self.look(({}, works), ({}, {**self.GREEN, self.MANAGED: None}), ({}, self.GREEN)))

    def test_any_result_but_green_refuses_the_library(self):
        for name in self.GREEN:
            for conclusion in RED:
                with self.subTest(name=name, conclusion=conclusion):
                    self.assertIn(name, self.refusal(({}, {**self.GREEN, name: None}), ({}, {**self.GREEN, name: conclusion})))
                    self.assertEqual(60, self.now)

    def test_a_skipped_job_is_known_by_the_name_that_github_gives_it(self):
        for name, listed in ((self.MANAGED, self.MANAGED + "${{ matrix.none }}"),
                             (self.PHYSICS, "Test: native-physics-${{ matrix.rid }}")):
            jobs = {key: value for key, value in self.GREEN.items() if key != name}
            with self.subTest(name):
                self.assertIn(name, self.refusal(({}, {**jobs, listed: "skipped"})))
                self.assertEqual(0, self.now)

    def test_a_run_that_ends_without_a_verdict_is_red(self):
        for conclusion in ("cancelled", "failure", "success"):
            jobs = {key: value for key, value in self.GREEN.items() if key != self.MANAGED}
            with self.subTest("a missing test", conclusion=conclusion):
                self.refusal(({}, jobs), (dict(status="completed", conclusion=conclusion), jobs))
                self.assertEqual(60, self.now)
        with self.subTest("cancelled with green native tests"):
            self.refusal((dict(status="completed", conclusion="cancelled"), self.GREEN))

    def test_a_newer_attempt_replaces_the_result(self):
        open_now = {**self.GREEN, self.MANAGED: None}
        self.refusal(({}, open_now), (dict(run_attempt=2), self.GREEN))
        self.assertEqual(60, self.now)
        self.refusal((dict(run_attempt=2, status="completed", conclusion="success"), self.GREEN))
        with self.subTest("another build job"):
            self.refusal(({}, self.GREEN), job=77)

    def test_a_run_of_another_repository_is_refused(self):
        self.refusal((dict(head_repository=dict(id=10)), self.GREEN))
        self.refusal((dict(path=".github/workflows/other.yml"), self.GREEN))

    def test_an_open_job_at_the_limit_is_red_and_named(self):
        works = {**self.GREEN, self.PHYSICS: None}
        del works[self.MANAGED]
        reason = self.refusal(({}, works))
        self.assertEqual(600, self.now)
        self.assertTrue({self.PHYSICS, self.MANAGED} <= {name for name in self.GREEN if name in reason})
        self.assertFalse({self.BUILD, self.WORLD_DATA} & {name for name in self.GREEN if name in reason})

    def test_an_unreadable_run_gets_time_and_never_a_pass(self):
        unread = (dict(uncounted=1), self.GREEN)
        self.assertEqual(60, self.look(unread, ({}, self.GREEN)))
        self.refusal(unread)
        self.assertEqual(600, self.now)

    def test_the_job_ends_like_its_look_and_leaves_finished_runs_alone(self):
        source = dict(rid=RID, run=42, attempt=1, job=100, match=EXACT_MATCH, open=True)

        def stage(record=None, result="success"):
            return dict(result=result, outputs=dict(available="true", source=json.dumps(record)) if record else {})

        works, ended, absent = stage(source), stage({**source, "open": False}), stage(result="skipped")
        red = {**self.GREEN, self.MANAGED: "failure"}
        for name, stages, jobs, code in (
                ("open and green", (works, ended, absent), self.GREEN, 0), ("open and red", (ended, works), red, 1),
                ("finished", (ended,), {}, 0), ("no library", (absent, stage()), {}, 0),
                ("a library without a source", (dict(result="success", outputs=dict(available="true")),), {}, 1),
                *((f"a stage job that ended with {result}", (ended, stage(record, result)), {}, 1)
                  for result in ("failure", "cancelled") for record in (None, {**source, "open": False}))):
            arguments = [f"stage-{number}={json.dumps(needs)}" for number, needs in enumerate(stages)]
            with self.subTest(name), mock.patch.object(library, "load_resolver", lambda: self.resolver), \
                    mock.patch.object(sys, "argv", ["gpu_test_library.py", *arguments]), \
                    contextlib.redirect_stdout(io.StringIO()):
                self.now, self.polls = 0, [({}, jobs)]
                self.assertEqual(code, library.main())


class QualificationTests(unittest.TestCase):
    def test_a_recorded_compile_match_is_proven_again_or_refused(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            stage = root / "stage"
            fixtures["write_stage"](ROOT, stage)
            image = stage / library_path("osx-arm64")
            source = dict(commit="a" * 40, tree="b" * 40, native_inputs="c" * 40)
            other = {**source, "native_inputs": "d" * 40}
            record = dict(rid="osx-arm64", abi=abi_version(), size=image.stat().st_size, sha256=sha256(image),
                          consumer_source=source, producer_source=other, native_match=COMPILE_MATCH,
                          producer=dict(repository="APKiwiOrg/KhaozEngine", workflow="product-ci.yml", run=1, attempt=1))
            proof = root / "qualification.json"
            main = runpy.run_path(str(ROOT / "scripts/metal-suite-evidence.py"))["main"]
            main.__globals__["pack_source_identity"] = lambda: source
            cases = (("proven", {}, started(), True, True), ("other compile inputs", {}, started(), False, False),
                     ("a nightly run", {}, started("nightly-mac.yml"), True, False),
                     ("no recorded match", dict(native_match=EXACT_MATCH), started(), True, False),
                     ("the same tree", dict(producer_source=source, native_match=EXACT_MATCH), started(), False, True))
            for name, change, environment, alike, accepted in cases:
                asked = []
                with self.subTest(name), mock.patch.dict(os.environ, environment), \
                        mock.patch.object(library, "load_resolver", lambda: {"github_object": None}), \
                        mock.patch.object(library, "same_compile_inputs", lambda *trees: asked.append(trees[:2]) or alike), \
                        mock.patch.object(sys, "argv", ["metal-suite-evidence.py", "select", str(image), str(proof)]), \
                        contextlib.redirect_stdout(io.StringIO()):
                    proof.write_text(json.dumps({**record, **change}))
                    if accepted:
                        self.assertEqual(0, main())
                    else:
                        self.assertRaises(ValueError, main)
                    if environment == started() and change == {}:
                        self.assertEqual([("d" * 40, "c" * 40)], asked)
            with self.subTest("a packed check"), mock.patch.dict(os.environ, started()):
                self.assertRaises(ValueError, check_qualification, record, source, image, "osx-arm64")


class WorkflowTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.jobs = Document(GPU, WORKFLOWS[GPU]).read()["jobs"]

    def call(self, trigger="workflow_dispatch", **inputs):
        return Call(Dispatch(WORKFLOWS, ROOT, {f"{GPU}/legs/pick": EXECUTE}), GPU, trigger, inputs)

    def run_step(self, step, environment, folder):
        return subprocess.run(["bash", "--noprofile", "--norc", "-eo", "pipefail", "-c", step["run"]], cwd=folder,
                              capture_output=True, text=True, env={**os.environ, **environment})

    def test_only_the_four_stage_jobs_ask_for_an_early_library(self):
        tracked = subprocess.check_output(["git", "grep", "-l", "--untracked", "-e", "--gpu-test-run", "--", ".github", "scripts",
                                           "native", "build"], cwd=ROOT, text=True).splitlines()
        self.assertEqual({f".github/workflows/{GPU}", "scripts/resolve-native-stage.py", "scripts/tests/gpu-test-library.test.py"},
                         set(tracked))
        callers = {job for job, entry in self.jobs.items() if "--gpu-test-run" in json.dumps(entry)}
        self.assertEqual(STAGE_JOBS, callers)
        for job in sorted(STAGE_JOBS):
            step, = (step for step in self.jobs[job]["steps"] if "--gpu-test-run" in step.get("run", ""))
            self.assertEqual("${{ needs.legs.outputs.early_library }}", step["env"]["EARLY_LIBRARY"])
            for early in (True, False):
                with self.subTest(job=job, early=early), tempfile.TemporaryDirectory() as directory:
                    root = Path(directory)
                    (root / "python3").write_text('#!/bin/sh\nprintf "%s\\n" "$@" > "$ASKED"\nexit 23\n')
                    (root / "python3").chmod(0o755)
                    self.run_step(step, dict(PATH=f"{root}{os.pathsep}{os.environ['PATH']}", ASKED=str(root / "asked"),
                                             GITHUB_OUTPUT=str(root / "output"), RUNNER_TEMP=directory, GPU_LIBRARY="true",
                                             EARLY_LIBRARY=str(early).lower()), root)
                    asked = (root / "asked").read_text().splitlines()
                    self.assertEqual([str(root / "output")] if early else [],
                                     [value for flag, value in zip(asked, asked[1:]) if flag == "--gpu-test-run"])

    def test_a_called_workflow_never_asks_even_when_its_caller_was_started_by_hand(self):
        self.assertEqual("true", self.call(legs="vulkan-native").output("legs", "early_library"))
        self.assertEqual("true", self.call(planFor="merge_group").output("legs", "early_library"))
        # The reader answers workflow_dispatch for every event, as GitHub does in a nightly run by hand.
        for source in ("", "current"):
            called = self.call("workflow_call", **{"pr-stage-source": source, "legs": "windows-vulkan-native"})
            self.assertEqual("false", called.output("legs", "early_library"))
            self.assertFalse(called.runs("library-source"))

    def test_a_run_of_one_shard_answers_for_no_leg(self):
        one = self.call(legs="windows-vulkan-native", shard="rest")
        self.assertEqual(["rest"], [row["shard"] for row in one.matrices("gpu-golden")])
        self.assertTrue(one.runs("library-source"))
        for job in sorted(SUMMARY_JOBS | {"gpu-vulkan-sync"}):
            self.assertFalse(one.runs(job), job)
        both = dict(renderer="both", vulkanImplementation="both", metalImplementation="both")
        for name, inputs in (("Record the stock Metal suite", dict(legs="metal-native")),
                             ("Record full desktop qualification", dict(legs="all", **both))):
            for shard in ("", "rest"):
                with self.subTest(name, shard=shard):
                    call = self.call(shard=shard, **inputs)
                    context = Context(call, "legs")
                    context.step = next(step for step in call.jobs["legs"]["steps"] if step.get("name") == name)
                    self.assertEqual(not shard, context.holds(context.condition(context.step["if"])))

    def test_the_source_job_runs_after_every_job_that_uses_a_library(self):
        job = self.jobs["library-source"]
        users = {name for name, entry in self.jobs.items() if STAGE_JOBS & set(entry.get("needs", []))} - {"library-source"}
        self.assertLessEqual({"gpu-golden", "gpu-vulkan-sync"}, users)
        self.assertLessEqual(users | STAGE_JOBS, set(job["needs"]))
        self.assertEqual({"contents": "read", "actions": "read"}, job["permissions"])
        look = job["steps"][-1]
        with tempfile.TemporaryDirectory() as directory:
            Path(directory, "python3").write_text('#!/bin/sh\nshift 2\nprintf "%s\\n" "$@"\n')
            Path(directory, "python3").chmod(0o755)
            told = self.run_step(look, {**look["env"], "PATH": f"{directory}{os.pathsep}{os.environ['PATH']}"}, directory)
        self.assertEqual({f"{stage}=${{{{ toJSON(needs.{stage}) }}}}" for stage in STAGE_JOBS}, set(told.stdout.splitlines()))
        for stage in STAGE_JOBS:
            for output in ("available", "source"):
                self.assertEqual(f"${{{{ steps.stage.outputs.{output} }}}}", self.jobs[stage]["outputs"][output])
        self.assertGreater(job["timeout-minutes"] * 60, library.WAIT_SECONDS)
        self.assertTrue(self.call(legs="vulkan-native").runs("library-source"))

    def test_the_test_jobs_prove_the_recorded_tree_of_their_own_platform(self):
        step, = (step for step in self.jobs["gpu-golden"]["steps"] if "gpu-test-inputs" in step.get("with", {}))
        reader = runpy.run_path(str(HERE / "ci-product-build.test.py"))["ScopedRun"]
        outputs = {"macos-physics-stage": "osx-arm64", "windows-physics-stage": "win-x64", "vulkan-stage": "linux-x64"}
        for rid in outputs.values():
            values = {f"needs.{job}.outputs.inputs": f"tree of {platform}" for job, platform in outputs.items()}
            self.assertEqual(f"tree of {rid}", reader({**values, "matrix.rid": rid}).text(step["with"]["gpu-test-inputs"]))
            self.assertEqual("", reader({"matrix.rid": rid}).text(step["with"]["gpu-test-inputs"]))
        self.assertEqual("${{ needs.vulkan-stage.outputs.inputs }}", self.jobs["gpu-vulkan-sync"]["with"]["gpu-test-inputs"])

    def test_a_summary_job_is_red_without_the_confirmed_source(self):
        for name in sorted(SUMMARY_JOBS):
            job = self.jobs[name]
            self.assertIn("library-source", job["needs"])
            self.assertIn("always()", job["if"])
            step = job["steps"][0]
            self.assertNotIn("if", step)
            self.assertFalse(step.get("continue-on-error"))
            self.assertEqual("${{ needs.library-source.result }}", step["env"]["CONFIRMED"])
            for early, result, code in (("true", "success", 0), ("true", "failure", 1), ("true", "cancelled", 1),
                                        ("true", "skipped", 1), ("false", "skipped", 0), ("false", "failure", 1)):
                with self.subTest(job=name, early=early, result=result):
                    self.assertEqual(code, self.run_step(step, dict(EARLY_LIBRARY=early, CONFIRMED=result), ROOT).returncode)

    def test_every_job_that_sums_up_a_run_is_covered(self):
        summing = {name for name, job in self.jobs.items() if "gpu-golden" in job.get("needs", [])} - {"library-source"}
        self.assertEqual(SUMMARY_JOBS, summing)

    def test_the_jobs_of_the_source_run_have_the_names_of_product_ci(self):
        product = Document(PRODUCT, WORKFLOWS[PRODUCT]).read()["jobs"]
        reader = runpy.run_path(str(HERE / "ci-product-build.test.py"))["ScopedRun"]
        for rid in LIBRARIES:
            alone = {name for name in ("native-worlddata", "native-physics") if rid != "osx-arm64"}
            jobs = {f"native-build-{rid}", f"native-managed-{rid}", *alone}
            with self.subTest(rid):
                names = {reader({"matrix.rid": rid}).text(product[job]["name"]) for job in jobs}
                self.assertEqual(names, set(library.native_tests(rid)))
                for job in jobs:
                    literal = product[job]["name"]
                    name = reader({"matrix.rid": rid}).text(literal)
                    self.assertEqual("skipped", library.job_state(
                        [dict(name=literal, status="completed", conclusion="skipped")], name, rid), literal)
        # A Mac has no job of its own for physics and world data, so its managed and build jobs must run them.
        managed = json.dumps(product["native-managed-osx-arm64"]["steps"])
        self.assertIn("--job physics", managed)
        build = next(step["run"] for step in product["native-build-osx-arm64"]["steps"] if step.get("name") == "Build and test macOS")
        self.assertNotIn("--without-tests", build)


def load_tests(loader, _tests, _pattern):
    return unittest.TestSuite([SideBySide(loader.loadTestsFromTestCase(FindTests)), *map(loader.loadTestsFromTestCase, (
        SourceRunTests, QualificationTests, WorkflowTests))])


if __name__ == "__main__":
    unittest.main()

"""Check what the native gate makes of the runs of Product CI that a commit has, and which exit code that gives a run."""

import tempfile
import unittest
from unittest import mock

from native_gate_fixture import ROOT, Repository, hosted_job, hosted_run
from native_gate.include_check import GREEN, OPEN, RED, Answer, ask
from native_gate.run import Summary

COMMIT, OTHER, MERGE, NATIVE = "c" * 40, "e" * 40, "d" * 40, "a" * 40
JOB, STEP = "Build: native-osx-arm64", "Build and test macOS"
LEFT_OUT = hosted_job("skipped", name=JOB + "${{ matrix.none }}")


class Answers(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.fixture = Repository(cls.enterClassContext(tempfile.TemporaryDirectory(prefix="native-gate-")))
        cls.fixture.tools.mkdir()
        cls.fixture.add_tool("gh")

    def ask(self):
        with self.fixture.inside():
            return ask("osx-arm64", COMMIT, NATIVE)

    def test_only_a_finished_pass_of_the_commit_is_green(self):
        took_over = hosted_job(steps=[{"name": STEP, "conclusion": "skipped"}])
        cancelled = hosted_job("cancelled")
        many = [hosted_job(name=f"Test: {number}") for number in range(120)]
        for name, runs, state, address in (
                ("green", [hosted_run(COMMIT, [hosted_job()])], "green", "runs/1/job/11000"),
                ("green on a later page", [hosted_run(COMMIT, [*many, hosted_job()])], "green", "runs/1/job/11120"),
                ("red", [hosted_run(COMMIT, [hosted_job("failure")])], "red", "runs/1/job/11000"),
                ("an older attempt was red", [hosted_run(COMMIT, [hosted_job("failure")], [hosted_job()])], "green", "runs/1/job/12000"),
                ("the newest attempt is red", [hosted_run(COMMIT, [hosted_job()], [hosted_job("failure")])], "red", "runs/1/job/12000"),
                ("an older run was red", [hosted_run(COMMIT, [hosted_job("failure")]), hosted_run(COMMIT, [hosted_job()])], "green",
                 "runs/2/job/21000"),
                ("a newer run without the job", [hosted_run(COMMIT, [hosted_job()]), hosted_run(COMMIT, [LEFT_OUT])], "green",
                 "runs/1/job/11000"),
                ("a newer run took the library over", [hosted_run(COMMIT, [hosted_job()]), hosted_run(COMMIT, [took_over])], "green",
                 "runs/1/job/11000"),
                ("a newer run leaves the job out and goes on", [
                    hosted_run(COMMIT, [hosted_job()]), hosted_run(COMMIT, [LEFT_OUT], status="in_progress")], "green", "runs/1/job/11000"),
                ("a newer run was cancelled", [hosted_run(COMMIT, [hosted_job()]), hosted_run(COMMIT, [cancelled])], "green",
                 "runs/1/job/11000"),
                ("an older run was red and a newer one cancelled", [
                    hosted_run(COMMIT, [hosted_job("failure")]), hosted_run(COMMIT, [cancelled])], "red", "runs/1/job/11000"),
                ("not finished", [hosted_run(COMMIT, [hosted_job(None)], status="in_progress")], "open", "runs/1/job/11000"),
                ("not started", [hosted_run(COMMIT, [], status="in_progress")], "open", "runs/1"),
                ("a newer run is not finished", [hosted_run(COMMIT, [hosted_job()]), hosted_run(COMMIT, [], status="queued")], "open", "runs/2"),
                ("cancelled", [hosted_run(COMMIT, [cancelled]), hosted_run(COMMIT, [LEFT_OUT])], "open", "runs/1/job/11000"),
                ("left out by the plan", [hosted_run(COMMIT, [LEFT_OUT])], "open", "runs/1"),
                ("took over a finished library", [hosted_run(COMMIT, [took_over])], "open", "runs/1/job/11000"),
                ("another head", [hosted_run(OTHER, [hosted_job(checkout=MERGE)])], "open", ""),
                ("no run", [], "open", "")):
            with self.subTest(name):
                self.fixture.product_ci(*runs)
                answer = self.ask()
                self.assertEqual((answer.state, answer.address.removeprefix("https://github.invalid/")), (state, address), answer.text)

    def test_an_answer_that_cannot_be_read_is_open(self):
        runs, log = "all/actions/workflows/product-ci.yml/runs", "first/actions/jobs/11000/logs"
        for name, path, text in (("another shape", runs, '[{"runs": []}]'), ("no JSON", runs, "<html>"),
                                 ("a log without a checkout", log, "2026-01-01T00:00:00.1Z done\n"), ("no answer", runs, None)):
            with self.subTest(name):
                self.fixture.product_ci(hosted_run(COMMIT, [hosted_job()]))
                self.assertEqual(self.ask().state, "green")
                file = self.fixture.github / path
                file.unlink() if text is None else file.write_text(text)
                self.assertEqual(self.ask().state, "open")
        with self.subTest("no gh"), self.fixture.inside({"PATH": "/nowhere"}):
            self.assertEqual(ask("osx-arm64", COMMIT, NATIVE).state, "open")

    def test_names_the_commit_that_the_job_compiled(self):
        said = []
        for native in (NATIVE, OTHER):
            self.fixture.product_ci(hosted_run(COMMIT, [hosted_job(checkout=MERGE, native=native)]))
            answer = self.ask()
            self.assertEqual((answer.state, MERGE[:12] in answer.text), ("green", True), answer.text)
            said.append(answer.text)
        self.assertNotEqual(*said, "it does not tell whether the job had other native sources")

    def test_product_ci_has_the_job_and_its_step(self):
        workflow = (ROOT / ".github/workflows/product-ci.yml").read_text(encoding="utf-8").splitlines()
        names = [line.strip().removeprefix("- ") for line in workflow]
        self.assertIn(f"name: '{LEFT_OUT['name']}'", names)
        self.assertIn(f"name: {STEP}", names)


class Codes(unittest.TestCase):
    def test_red_wins_then_what_was_left_out_then_an_open_answer(self):
        for step, partial, answer, code in (
                ("passed", [], None, 0), ("passed", [], GREEN, 0), ("unchanged", [], GREEN, 0), ("passed", [], OPEN, 4),
                ("passed", [], RED, 1), ("failed", [], GREEN, 1), ("failed", [], OPEN, 1), ("not run", [], GREEN, 1),
                ("passed", ["checks"], GREEN, 3), ("passed", ["checks"], OPEN, 3), ("passed", ["checks"], RED, 1),
                ("failed", ["checks"], OPEN, 1)):
            with self.subTest(step=step, partial=partial, answer=answer):
                summary = Summary(mock.Mock())
                summary.add("part", "step", {"state": step})
                summary.plan.notes.partial = partial
                summary.includes = answer and Answer(answer, "")
                self.assertEqual(summary.code, code)


if __name__ == "__main__":
    unittest.main()

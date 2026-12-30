"""Check that a final run with precompiled headers counts only with the compile that Product CI made of the same commit."""

import unittest

from native_gate_fixture import RENDER_CPP, ROOT, GateCase, hosted_job, hosted_run
from native_gate.include_check import ask

COMMIT, OTHER, MERGE, NATIVE = "c" * 40, "e" * 40, "d" * 40, "a" * 40
JOB, STEP = "Build: native-osx-arm64", "Build and test macOS"
LEFT_OUT = hosted_job("skipped", name=JOB + "${{ matrix.none }}")


class Answers(GateCase):
    def ask(self):
        with self.fixture.inside():
            return ask("osx-arm64", COMMIT, NATIVE)

    def test_only_a_finished_pass_of_the_commit_is_green(self):
        took_over = hosted_job(steps=[{"name": STEP, "conclusion": "skipped"}])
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
                ("not finished", [hosted_run(COMMIT, [hosted_job(None)], status="in_progress")], "open", "runs/1/job/11000"),
                ("not started", [hosted_run(COMMIT, [], status="in_progress")], "open", "runs/1"),
                ("a newer run is not finished", [hosted_run(COMMIT, [hosted_job()]), hosted_run(COMMIT, [], status="queued")], "open", "runs/2"),
                ("cancelled", [hosted_run(COMMIT, [hosted_job("cancelled")])], "open", "runs/1/job/11000"),
                ("left out by the plan", [hosted_run(COMMIT, [LEFT_OUT])], "open", "runs/1"),
                ("took over a finished library", [hosted_run(COMMIT, [took_over])], "open", "runs/1/job/11000"),
                ("another head", [hosted_run(OTHER, [hosted_job(checkout=MERGE)])], "open", ""),
                ("no run", [], "open", "")):
            with self.subTest(name):
                self.fixture.product_ci(*runs)
                answer = self.ask()
                self.assertEqual((answer.state, answer.address.removeprefix("https://github.invalid/")), (state, address), answer.text)

    def test_an_answer_that_cannot_be_read_is_open(self):
        self.fixture.product_ci(hosted_run(COMMIT, [hosted_job()]))
        hosted = self.fixture.github.read_text()
        for name, text in (("another shape", hosted.replace("workflow_runs", "runs")), ("no JSON", "<html>"),
                           ("a log without a checkout", hosted.replace("git log -1", "git status")), ("no answer", None)):
            with self.subTest(name):
                self.fixture.github.unlink() if text is None else self.fixture.github.write_text(text)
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


class Verdicts(GateCase):
    @classmethod
    def setUpClass(cls):
        super().setUpClass()
        cls.fixture.append(RENDER_CPP, "int more = 1;\n")
        cls.fixture.commit("native")
        cls.first = cls.fixture.gate("--final")

    def hosted(self, *conclusions):
        head = self.fixture.git("rev-parse", "HEAD")
        self.fixture.product_ci(*(hosted_run(head, [hosted_job(conclusion)]) for conclusion in conclusions))

    def assert_verdict(self, run, code, state):
        self.assertEqual((run.code, (run.summary["include check"] or {}).get("state")), (code, state), run.output)

    def test_a_second_final_run_asks_again_and_runs_no_step(self):
        self.assert_verdict(self.first, 4, "open")
        for conclusion, code, state in ((None, 4, "open"), ("failure", 1, "red"), ("success", 0, "green")):
            with self.subTest(state):
                self.hosted(conclusion)
                run = self.fixture.gate("--final")
                self.assert_verdict(run, code, state)
                self.assertIn(run.summary["include check"]["address"], run.output)
                self.assertFalse([tool for tool in ("cmake", "ctest", "dotnet") if self.fixture.called(tool)], "a step ran again")

    def test_a_red_step_or_one_left_out_decides_whatever_product_ci_says(self):
        self.fixture.append("docs/notes.md", "FAULT doc-versions\n")
        self.fixture.commit("fault")
        for conclusions in (["success"], []):
            self.hosted(*conclusions)
            self.assertEqual([self.fixture.gate("--final", *more).code for more in ((), ("--skip", "checks"))], [1, 3])

    def test_only_a_change_of_native_files_needs_it(self):
        for path, needed in ((RENDER_CPP, True), ("native/CMakeLists.txt", True), ("KhaozEngine.Plain/Plain.cs", False),
                             ("scripts/native_gate/steps.py", False), ("docs/notes.md", False)):
            with self.subTest(path):
                self.fixture.append(path, "\n")
                self.fixture.commit("change")
                self.assertEqual(self.plan("HEAD~1", final=True).notes.include_check, needed)

    def test_a_working_run_or_a_build_without_precompiled_headers_needs_none(self):
        self.assertFalse(self.plan("HEAD~1").notes.include_check)
        self.fixture.rid = "linux-x64"
        self.addCleanup(setattr, self.fixture, "rid", "osx-arm64")
        self.assertFalse(self.plan("HEAD~1", final=True).notes.include_check)


if __name__ == "__main__":
    unittest.main()

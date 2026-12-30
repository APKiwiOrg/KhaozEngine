"""Run the native gate on a small branch once, and check which receipts of a working run stand after a change."""

import unittest

from native_gate_fixture import DOCUMENTS, EVERY_SOURCE, LOADS_THE_LIBRARY, ON_NATIVE, ROSTERS, SUITES, WHOLE_TREE, GateCase, lint
from native_gate.parts import read_results
from native_gate.receipts import read_json
from native_gate.run import run_planned_part
from native_gate.tree import GateError


class Receipts(GateCase):
    @classmethod
    def setUpClass(cls):
        super().setUpClass()
        # No project holds the first file, so every suite is chosen.
        cls.fixture.write("unknown.dat", "1\n")
        for source in EVERY_SOURCE:
            cls.fixture.append(source.removeprefix("tidy "), "int more = 1;\n")
        cls.fixture.commit("branch")
        cls.first = cls.fixture.gate()

    def chosen(self):
        return self.listed().keys()

    def test_a_file_that_no_project_holds_selects_every_suite(self):
        self.assertEqual(self.first.code, 0, self.first.output)
        self.assertEqual(self.first.states("passed"), {
            "native build", "managed build 1", *ROSTERS, *DOCUMENTS, *ON_NATIVE, *EVERY_SOURCE, *SUITES})
        self.assertRegex(self.first.output, r"left to --final \(1\)\n  lint of every source that only a Mac compiles\n")

    def test_a_working_run_says_that_it_can_miss_a_test(self):
        self.assertIn("it can miss a test. --final decides", self.first.output)

    def test_a_comment_in_a_header_reruns_the_lint_of_its_readers_and_no_test(self):
        self.fixture.append("native/src/render/render.hpp", "// A comment.\n")
        chosen = self.chosen()
        self.assertFalse(chosen & {*SUITES, "native tests"})
        self.assertEqual({name for name in chosen if name.startswith("tidy")}, lint("src/render/render.cpp", "tests/test_render.cpp"))

    def test_changed_native_code_reruns_what_loads_it(self):
        for path in ("native/src/render/render.hpp", "native/tests/gpu_wait_fixture.cpp"):
            with self.subTest(path):
                self.fixture.append(path, "int another = 1;\n")
                self.assertEqual(self.chosen() & {*SUITES, "native tests"}, {*LOADS_THE_LIBRARY, "native tests"})
                self.fixture.restore()

    def test_a_changed_project_file_or_setting_reruns_what_reads_it(self):
        self.fixture.append("KhaozEngine.Plain/KhaozEngine.Plain.csproj", "<!-- changed -->\n")
        self.assertEqual(self.chosen(), {"managed build 1", "Plain.Tests ordinary", *WHOLE_TREE})
        self.fixture.restore()
        self.fixture.append("test-shared/ManagedImageCodec.runsettings", "<!-- changed -->\n")
        self.assertEqual(self.chosen(), {"managed build 1", *WHOLE_TREE, *SUITES})

    def test_a_changed_gate_script_reruns_everything(self):
        self.fixture.append("scripts/native_gate/steps.py", "# changed\n")
        steps = self.listed()
        self.assertEqual({name for name in self.first.steps if name not in steps}, {"native build", *ROSTERS})

    def test_a_part_of_an_old_plan_does_not_run(self):
        plans = sorted((self.fixture.root / "native/out/gate/runs").glob("*/plan.json"))
        plan = plans[0]
        part = next(iter(read_json(plan)["parts"]))
        before = read_results(plan.parent, part)
        with self.fixture.inside(), self.assertRaisesRegex(GateError, "has ended"):
            run_planned_part(self.fixture.root, part, plan)
        self.fixture.git("commit", "-q", "--allow-empty", "-m", "later")
        self.fixture.git("branch", "-f", "base")
        self.addCleanup(self.fixture.git, "branch", "-f", "base", "HEAD~2")
        with self.fixture.inside(), self.assertRaisesRegex(GateError, "The base moved"):
            run_planned_part(self.fixture.root, part, plan)
        self.assertEqual(read_results(plan.parent, part), before)


if __name__ == "__main__":
    unittest.main()

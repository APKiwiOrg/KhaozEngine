"""Run the native gate on a small branch once, and check which receipts of a working run stand after a change."""

import unittest

from native_gate_fixture import DOCUMENTS, EVERY_SOURCE, GPU, ON_NATIVE, SUITES, GateCase, lint
from native_gate.parts import read_results
from native_gate.receipts import read_json
from native_gate.run import run_planned_part
from native_gate.tree import GateError

LOADS_THE_LIBRARY = SUITES - {"Plain.Tests ordinary"}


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

    def chosen(self, *arguments, **environment):
        return self.listed(*arguments, **environment).keys()

    def test_a_file_that_no_project_holds_selects_every_suite(self):
        self.assertEqual(self.first.code, 0, self.first.output)
        self.assertEqual(self.first.states("passed"), {
            "native build", "managed build 1", "Vulkan renderer roster", *DOCUMENTS, *ON_NATIVE, *EVERY_SOURCE, *SUITES})
        self.assertRegex(self.first.output, r"left to --final \(2\)\n  lint of every source that only a Mac compiles\n  guards over the whole tree")

    def test_a_working_run_says_that_it_can_miss_a_test(self):
        self.assertIn("it can miss a test. --final decides", self.first.output)

    def test_a_comment_in_native_code_keeps_every_test_receipt(self):
        self.fixture.append("native/src/render/render.hpp", "// A comment.\n")
        self.assertFalse(self.chosen() & {*SUITES, "native tests"})

    def test_changed_native_code_reruns_what_loads_it(self):
        for path in ("native/src/render/render.hpp", "native/tests/gpu_wait_fixture.cpp"):
            with self.subTest(path):
                self.fixture.append(path, "int another = 1;\n")
                self.assertEqual(self.chosen() & {*SUITES, "native tests"}, {*LOADS_THE_LIBRARY, "native tests"})
                self.fixture.restore()

    def test_a_changed_header_is_linted_with_its_readers(self):
        self.fixture.append("native/src/render/render.hpp", "// A comment.\n")
        self.assertEqual({name for name in self.chosen() if name.startswith("tidy")},
                         lint("src/render/render.cpp", "tests/test_render.cpp"))

    def test_a_changed_project_file_or_setting_reruns_what_reads_it(self):
        self.fixture.append("KhaozEngine.Plain/KhaozEngine.Plain.csproj", "<!-- changed -->\n")
        self.assertEqual(self.chosen(), {"managed build 1", "Plain.Tests ordinary", *DOCUMENTS})
        self.fixture.restore()
        self.fixture.append("test-shared/ManagedImageCodec.runsettings", "<!-- changed -->\n")
        self.assertEqual(self.chosen(), {"managed build 1", *DOCUMENTS, *SUITES})

    def test_another_tool_version_reruns_its_steps(self):
        self.assertEqual(self.chosen(), set())
        self.assertEqual(self.chosen(FIXTURE_TIDY="2"), EVERY_SOURCE)
        self.assertIn("native-build", self.fixture.gate("--list", FIXTURE_COMPILER="2").output)

    def test_another_compiler_reruns_what_loads_its_library(self):
        self.assertLessEqual({*LOADS_THE_LIBRARY, "native tests"}, self.chosen(FIXTURE_COMPILER="2"))

    def test_another_vulkan_driver_reruns_what_loads_it(self):
        loader = self.fixture.tools / "libvulkan"
        self.addCleanup(loader.write_text, loader.read_text())
        loader.write_text("another driver\n")
        vulkan = {name for name in GPU if name.startswith("Vulkan")}
        steps = self.listed()
        self.assertEqual(steps.keys(), {"managed build 1", "native tests", *vulkan})
        self.assertEqual({reason for name, reason in steps.items() if name != "managed build 1"}, {"changed outside"})

    def test_a_changed_gate_script_reruns_everything(self):
        self.fixture.append("scripts/native_gate/steps.py", "# changed\n")
        steps = self.listed()
        self.assertEqual({name for name in self.first.steps if name not in steps}, {"native build", "Vulkan renderer roster"})

    def test_a_ci_environment_reads_no_receipt(self):
        for _ in range(2):
            self.build(GITHUB_ACTIONS="true")
            self.assertTrue(self.fixture.called("cmake"))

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

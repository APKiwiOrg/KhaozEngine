"""Run the native gate on a small branch once, and check which receipts stand after a change."""

import unittest

from native_gate_fixture import (CANDIDATES, NATIVE_CHECKS, ORDINARY, READS_RENDER_HEADER, RENDER_CPP, RENDERERS, ROSTERS,
                                 WITH_LIBRARY, GateCase, lint)
from native_gate.parts import read_results
from native_gate.receipts import read_json
from native_gate.run import run_planned_part
from native_gate.tree import GateError


class Receipts(GateCase):
    @classmethod
    def setUpClass(cls):
        super().setUpClass()
        # No rule places the first file, so every step is chosen.
        cls.fixture.write("unknown.dat", "1\n")
        cls.fixture.append("native/CMakeLists.txt", "# flag -O1\n")
        cls.fixture.append(RENDER_CPP, "int more = 1;\n")
        cls.fixture.commit("branch")
        cls.first = cls.fixture.gate()

    def chosen(self, *arguments, **environment):
        return self.listed(*arguments, **environment).keys()

    def test_a_file_that_nothing_places_selects_every_step(self):
        every = lint("src/abi/abi_version.cpp", "src/gpu/gpu.cpp", "src/physics/world.cpp", "src/render/render.cpp",
                     "tests/fixture.cpp", "tests/gpu_wait_fixture.cpp", "tests/test_render.cpp")
        self.assertEqual(self.first.code, 0, self.first.output)
        self.assertEqual(self.first.states("passed"), {
            "native build", "native tests", "format", "doc versions", "whitespace", "managed build 1", "compile", "Physics.Tests native",
            "scripts/tests/example.test.sh", *NATIVE_CHECKS, *every, *ORDINARY, *RENDERERS, *CANDIDATES, *ROSTERS})
        self.assertRegex(self.first.output, r"every step was chosen \(1\)\n  unknown\.dat\n")
        self.assertRegex(self.first.output, r"left to --final \(1\)\n  guards over the whole tree")

    def test_a_comment_in_native_code_keeps_every_test_receipt(self):
        self.fixture.append("native/src/render/render.hpp", "// A comment.\n")
        self.assertEqual(self.chosen(), READS_RENDER_HEADER)

    def test_a_changed_header_reruns_what_reads_it(self):
        self.fixture.replace("native/src/render/render.hpp", "width = 4", "width = 5")
        self.assertEqual(self.chosen(), READS_RENDER_HEADER | WITH_LIBRARY | {"managed build 1"})

    def test_a_changed_project_file_or_setting_reruns_what_reads_it(self):
        self.fixture.append("KhaozEngine.Plain/KhaozEngine.Plain.csproj", "<!-- changed -->\n")
        self.assertEqual(self.chosen(), {"managed build 1", "Plain.Tests ordinary", "Tests ordinary",
                                         "scripts/tests/example.test.sh", "whitespace", "doc versions"})
        self.fixture.restore()
        self.fixture.append("test-shared/ManagedImageCodec.runsettings", "<!-- changed -->\n")
        self.assertEqual(self.chosen(), {"managed build 1", "compile", "Physics.Tests native", "whitespace", "doc versions",
                                         *ORDINARY, *RENDERERS, *CANDIDATES})

    def test_another_tool_version_reruns_its_steps(self):
        self.assertEqual(self.chosen(), set())
        self.assertEqual(self.chosen(FIXTURE_TIDY="2"), {name for name in self.first.steps if name.startswith("tidy ")})
        self.assertIn("native-build", self.fixture.gate("--list", FIXTURE_COMPILER="2").output)

    def test_a_changed_gate_script_reruns_everything(self):
        self.fixture.append("scripts/native_gate/steps.py", "# changed\n")
        steps = self.listed()
        self.assertEqual({name for name in self.first.steps if name not in steps}, {"native build", *ROSTERS})
        self.assertTrue(all("gate scripts" in reason for reason in steps.values()), steps)

    def test_a_ci_environment_reads_no_receipt(self):
        self.assertIn("native-build", self.fixture.gate("--list", GITHUB_ACTIONS="true").output)

    def test_a_file_that_is_added_to_git_reruns_the_scripts_that_may_list_files(self):
        self.fixture.write("scripts/extra.json", "{}\n")
        self.assertEqual(self.fixture.gate("--skip", "compile,managed,gpu").states("passed") - {"native build"},
                         {"scripts/tests/example.test.sh", "whitespace", "doc versions"})
        self.assertEqual(self.chosen(), set())
        self.fixture.git("add", "-A")
        self.assertEqual(self.listed(), {"scripts/tests/example.test.sh": "changed files not added to Git"})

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

"""Run the native gate on a small branch with stand-in tools, and check what a change selects and what stays unchanged."""

import unittest
from unittest import mock

from native_gate_fixture import (CANDIDATES, COMPILED, METAL, NATIVE_CHECKS, ORDINARY, READS_RENDER_HEADER, RENDER_CPP,
                                 RENDERERS, ROSTERS, WITH_LIBRARY, GateCase, lint)
from native_gate.parts import read_results
from native_gate.receipts import read_json, write_json
from native_gate.run import run_planned_part
from native_gate.tree import GateError

ROSTER = "native/scripts/check-required-tests.py"


class Selection(GateCase):
    @classmethod
    def setUpClass(cls):
        super().setUpClass()
        # No rule places the first file, so every step is chosen.
        cls.fixture.write("unknown.dat", "1\n")
        cls.fixture.append("native/CMakeLists.txt", "# flag -O1\n")
        cls.fixture.append(RENDER_CPP, "int more = 1;\n")
        cls.fixture.commit("branch")
        cls.first = cls.fixture.gate(jobs=True)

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
        self.assertRegex(self.first.output, r"left to --final \(2\)\n  1 projects outside the solution.*\n  guards over the whole tree")
        self.assertEqual(self.selected(base="base", final=True) & COMPILED, COMPILED)

    def test_a_comment_in_native_code_keeps_every_test_receipt(self):
        self.fixture.append("native/src/render/render.hpp", "// A comment.\n")
        self.assertEqual(self.chosen(), READS_RENDER_HEADER)

    def test_a_changed_header_reruns_what_reads_it(self):
        self.fixture.replace("native/src/render/render.hpp", "width = 4", "width = 5")
        self.assertEqual(self.chosen(), READS_RENDER_HEADER | WITH_LIBRARY | {"managed build 1"})

    def test_a_native_source_selects_all_that_its_code_can_change(self):
        self.fixture.append("native/src/physics/world.cpp", "int more = 1;\n")
        self.assertEqual(self.selected(), {*lint("src/physics/world.cpp"), "native tests", "managed build 1", "format", "whitespace", "Physics.Tests native",
                                           "Physics.Tests ordinary", *(NATIVE_CHECKS - {"generated bindings"})})

    def test_a_final_run_lints_every_reader_of_a_header(self):
        self.fixture.append("native/src/render/render.hpp", "// A comment.\n")
        plan = self.fixture.plan()
        self.assertEqual({step.name for part in plan.parts for step in part.steps if type(step).__name__ in ("Tidy", "SignedEnums")},
                         lint("tests/test_render.cpp"))
        self.assertIn("lint of 1 more sources that read a changed header", plan.notes.later)
        self.fixture.commit("header")
        steps = {name for name in self.selected("HEAD~1", final=True) if name.startswith(("tidy", "signed"))}
        self.assertEqual(steps, lint("src/render/render.cpp", "tests/test_render.cpp"))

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

    def test_a_change_with_a_place_selects_its_readers_only(self):
        self.fixture.append("KhaozEngine.Plain/Plain.cs", "class More { }\n")
        # A file that Git ran nothing for before counts by its mode as well.
        (self.fixture.root / "scripts/example.sh").chmod(0o755)
        chosen = {"managed build 1", "Plain.Tests ordinary", "scripts/tests/example.test.sh", "whitespace"}
        self.assertEqual(self.chosen("--base", "HEAD"), chosen | {"doc versions"})
        timings = self.fixture.root / "native/out/gate/timings.json"
        self.addCleanup(write_json, timings, read_json(timings))
        write_json(timings, {**read_json(timings), "scripts/tests/example.test.sh": 200})
        run = self.fixture.gate("--list", "--base", "HEAD")
        self.assertRegex(run.output, r"left to --final \(2\)\n  scripts/tests/example\.test\.sh, which took 200 s")
        self.assertIn("scripts/tests/example.test.sh", {step.name for part in self.fixture.plan(final=True).parts for step in part.steps})

    def test_a_script_reaches_the_suites_that_use_it(self):
        def suites():
            return {name.rstrip(" 0123456789") for name in self.selected() if "enderer" in name}

        self.fixture.append("scripts/gpu-test-shards.py", "# changed\n")
        self.assertEqual(suites(), {"Vulkan renderer", "Vulkan renderer faults", *(["Metal renderer"] if METAL else [])})
        self.fixture.restore()
        self.fixture.replace(ROSTER, '"G.Five.A"}', '"G.Five.A", "G.New.A"}')
        self.assertEqual(suites(), {"Vulkan renderer"})

    def test_a_build_folder_of_other_sources_is_built_again(self):
        """Also when the change itself has nothing to build."""
        self.fixture.replace("native/src/gpu/gpu.cpp", "gpu = 1", "gpu = 2")
        self.build()
        self.fixture.restore()
        self.fixture.append(ROSTER, "# changed\n")
        self.assertIn("native-build", self.fixture.gate("--list", "--base", "HEAD").output)
        run = self.fixture.gate("--base", "HEAD", "--skip", "scripts,managed,gpu")
        self.assertEqual(run.states("passed") | run.states("unchanged"), {"native build", "native tests", "whitespace", "doc versions"},
                         run.output)
        library = next((self.fixture.root / "native/out/build").glob("*-dev/libkhaoz_native.*"))
        self.assertIn("gpu = 1", library.read_text())

    def test_a_build_folder_is_configured_again_for_other_settings(self):
        def configured():
            return [call for call in self.fixture.called("cmake") if "--build" not in call]

        self.fixture.append(RENDER_CPP, "int again = 1;\n")
        self.build()
        self.assertEqual(configured(), [])
        self.fixture.append("native/CMakePresets.json", "\n")
        self.build()
        self.assertEqual([("--fresh" in call) for call in configured()], [False])
        self.build(CXXFLAGS="-O0")
        self.assertEqual([("--fresh" in call) for call in configured()], [True])

    def test_a_long_managed_build_runs_in_parts(self):
        self.fixture.append("KhaozEngine.TileWorld/Tiles.cs", "class More { }\n")
        with mock.patch("native_gate.planner.BATCH", 2):
            run = self.fixture.gate("--base", "HEAD")
        self.assertEqual((run.code, run.states("passed") - {"native build"}), (
            0, {"managed build 1", "managed build 2", "Tests ordinary", "whitespace"}), run.output)
        self.assertLess(run.output.index("managed-build-1 started"), run.output.index("managed-build-2 started"))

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

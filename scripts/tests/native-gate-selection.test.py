"""Check on a small branch what a change makes a working run of the native gate build, run and lint."""

import unittest

from native_gate_fixture import DOCUMENTS, HERE, ON_NATIVE, ORDINARY, SUITES, TOOLING, GateCase, lint, without
from required_test_lists import DATA_FILES, MODULES, REQUIRED, SCRIPT


class Selection(GateCase):
    def setUp(self):
        super().setUp()
        self.cache("splits/Vulkan-renderer.json", None)

    def test_a_native_source_selects_every_suite_that_loads_the_library(self):
        self.fixture.append("native/src/gpu/gpu.cpp", "int more = 1;\n")
        self.assertEqual(self.selected(), {
            *lint("src/gpu/gpu.cpp"), "managed build 1", *DOCUMENTS, *ON_NATIVE, *SUITES} - {"Plain.Tests ordinary"})

    def test_checks_guards_and_lint_come_before_everything_else(self):
        self.fixture.append("native/src/gpu/gpu.cpp", "int more = 1;\n")
        early = {"checks", "guards", "lint"}
        for final in (False, True):
            with self.subTest(final=final):
                self.build(final)
                parts = {part.name: part for part in self.fixture.plan(final=final).parts}
                kind = {name: name.rstrip("-0123456789") for name in parts}
                first = {name for name in parts if kind[name] in early}
                self.assertEqual({kind[name] for name in first}, early)
                self.assertLessEqual({"native-tests", "managed-build", "gpu"}, set(kind.values()))
                for name, part in parts.items():
                    self.assertEqual(first.intersection(part.needs), set() if name in first else first, name)
                self.assertFalse([part.name for part in self.fixture.plan(final=final, go_on="the library is the same").parts
                                  if first.intersection(part.needs)])

    def test_a_native_area_that_few_tests_reach_selects_those(self):
        loads = {*ORDINARY, "Physics.Tests native"} - {"Plain.Tests ordinary"}
        for source, suites in (("audio/audio.cpp", {"Audio.Tests ordinary"}), ("physics/world.cpp", loads)):
            self.fixture.append(f"native/src/{source}", "int more = 1;\n")
            self.assertEqual(self.selected() & SUITES, suites)
            self.fixture.restore()
        self.fixture.append("native/tests/test_render.cpp", "int more = 1;\n")
        self.assertEqual(self.selected() & SUITES, set())

    def test_a_changed_header_is_linted_through_one_source(self):
        self.fixture.append("native/src/render/render.hpp", "// A comment.\n")
        plan = self.plan()
        self.assertEqual({step.name for part in plan.parts for step in part.steps if step.name.startswith("tidy")}, lint("tests/test_render.cpp"))
        self.assertIn("lint of 10 other sources: Test: native-tidy", plan.notes.hosted)

    def test_a_managed_file_selects_the_tests_of_its_users(self):
        self.fixture.append("KhaozEngine.Plain/Plain.cs", "class More { }\n")
        self.assertEqual(self.selected(), {"managed build 1", "Plain.Tests ordinary", *DOCUMENTS})
        self.fixture.restore()
        self.fixture.append("native/managed/KhaozNative.Render.g.cs", "// changed\n")
        self.assertEqual(self.selected() & SUITES, SUITES - {"Plain.Tests ordinary"})

    def test_required_names_selects_working_sources_and_holds_every_roster_input(self):
        source = "KhaozEngine.Plain.Tests/Tests.cs"
        self.fixture.append(source, "// Changed test.\n")
        run = self.fixture.gate(*without("guards"), *HERE)
        self.assertIn("required test names", run.states("passed"), run.output)
        self.assertNotIn("required test names", self.listed(*without("guards"), *HERE))
        inputs = {source, REQUIRED, SCRIPT, *DATA_FILES, *MODULES}
        for path in inputs:
            self.fixture.append(path, "\n")
        self.assertEqual("changed files", self.listed(*without("guards"), *HERE).get("required test names"))
        step = next(step for part in self.fixture.plan().parts for step in part.steps if step.name == "required test names")
        self.assertLessEqual(inputs, step.files().keys())

    def test_a_wide_change_keeps_the_changed_tests_and_the_shortest_within_the_budget(self):
        self.cache("timings.json", {"Audio.Tests ordinary": 500, "Tests ordinary": 300, "Physics.Tests ordinary": 100, "Physics.Tests native": 100})
        self.fixture.append("native/src/gpu/gpu.cpp", "int more = 1;\n")
        self.fixture.append("KhaozEngine.Audio.Tests/Tests.cs", "// More.\n")
        plan = self.plan()
        steps = {step.name for part in plan.parts for step in part.steps} | {step.name for step, _ in plan.unchanged}
        self.assertEqual(steps & SUITES, SUITES - {"Plain.Tests ordinary", "Tests ordinary"})
        self.assertRegex("\n".join(plan.notes.hosted), r"the tests of 1 managed projects, .*, KhaozEngine\.Tests: Test: product")

    def test_a_change_that_no_suite_builds_is_left_to_product_ci(self):
        # A file that Git ran nothing for before counts by its mode as well.
        (self.fixture.root / "scripts/example.sh").chmod(0o755)
        self.assertEqual(self.listed(*HERE).keys(), DOCUMENTS)
        self.fixture.append("KhaozEngine.Updates.Tool/Tool.cs", "class More { }\n")
        run = self.fixture.gate("--list", *HERE)
        self.assertRegex(run.output, r"the tests of 1 projects outside the solution, .*: Probe \(no workflow\)\n"
                                     r"  the compile of 2 projects .*: Linux x64 product\n  the tests of the repository's scripts: ")
        self.fixture.append(f"{TOOLING}/Unrelated.cs", "// More.\n")
        self.assertIn("Probe (no workflow), ScriptProbe.Tests (tooling-validation.yml)", self.fixture.gate("--list", *HERE).output)


if __name__ == "__main__":
    unittest.main()

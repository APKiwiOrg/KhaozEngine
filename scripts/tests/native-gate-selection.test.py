"""Check on a small branch what a change makes a working run of the native gate build, run and lint."""

import unittest

from native_gate_fixture import DOCUMENTS, HERE, METAL, ON_NATIVE, ORDINARY, SHARDED, SUITES, GateCase, lint


class Selection(GateCase):
    def test_a_native_source_selects_every_suite_that_loads_the_library(self):
        self.fixture.append("native/src/gpu/gpu.cpp", "int more = 1;\n")
        self.assertEqual(self.selected(), {
            *lint("src/gpu/gpu.cpp"), "managed build 1", *DOCUMENTS, *ON_NATIVE, *SUITES} - {"Plain.Tests ordinary"})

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
        self.assertIn("lint of 10 other sources: Test: native-lint", plan.notes.hosted)

    def test_a_managed_file_selects_the_tests_of_its_users(self):
        self.fixture.append("KhaozEngine.Plain/Plain.cs", "class More { }\n")
        self.assertEqual(self.selected(), {"managed build 1", "Plain.Tests ordinary", *DOCUMENTS})
        self.fixture.restore()
        self.fixture.append("native/managed/KhaozNative.Render.g.cs", "// changed\n")
        self.assertEqual(self.selected() & SUITES, SUITES - {"Plain.Tests ordinary"})

    def test_a_change_that_no_suite_builds_is_left_to_product_ci(self):
        # A file that Git ran nothing for before counts by its mode as well.
        (self.fixture.root / "scripts/example.sh").chmod(0o755)
        self.assertEqual(self.listed(*HERE).keys(), DOCUMENTS)
        self.fixture.append("KhaozEngine.Updates.Tool/Tool.cs", "class More { }\n")
        run = self.fixture.gate("--list", *HERE)
        self.assertRegex(run.output, r"the compile of 1 projects .*: Linux x64 product\n  the tests of the repository's scripts: ")

    def test_suites_of_the_renderer_run_in_parts_that_leave_no_class_out(self):
        self.fixture.append("KhaozEngine.Render3D/Scene.cs", "class More { }\n")
        plan = self.plan()
        steps = [step for part in plan.parts for step in part.steps if step.name.startswith("Vulkan renderer ")][:3]
        named = [name for step in steps for name in step.details.get("classes", ())]
        self.assertEqual((len(steps), steps[-1].details["without"]), (3, named))
        self.assertLessEqual(SHARDED | METAL, self.selected())


if __name__ == "__main__":
    unittest.main()

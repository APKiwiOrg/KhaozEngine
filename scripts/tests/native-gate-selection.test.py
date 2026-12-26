"""Check on a small branch what a change makes a working run of the native gate build, run and lint."""

import unittest

from native_gate_fixture import DOCUMENTS, EXAMPLE, HERE, METAL, ON_NATIVE, ORDINARY, SHARDED, SUITES, GateCase, lint
from native_gate.receipts import read_json, write_json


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
        self.assertIn("lint of 1 more sources that read a changed header", plan.notes.later)

    def test_a_managed_file_selects_the_tests_of_its_users(self):
        self.fixture.append("KhaozEngine.Plain/Plain.cs", "class More { }\n")
        self.assertEqual(self.selected(), {"managed build 1", "Plain.Tests ordinary", *DOCUMENTS})
        self.fixture.restore()
        self.fixture.append("native/managed/KhaozNative.Render.g.cs", "// changed\n")
        self.assertEqual(self.selected() & SUITES, SUITES - {"Plain.Tests ordinary"})

    def test_a_script_selects_the_tests_that_name_it(self):
        # A file that Git ran nothing for before counts by its mode as well.
        (self.fixture.root / "scripts/example.sh").chmod(0o755)
        self.assertEqual(self.listed(*HERE).keys(), {EXAMPLE, *DOCUMENTS})
        timings = self.fixture.root / "native/out/gate/timings.json"
        self.addCleanup(write_json, timings, read_json(timings))
        write_json(timings, {EXAMPLE: 200})
        run = self.fixture.gate("--list", *HERE)
        self.assertRegex(run.output, r"left to --final \(2\)\n  scripts/tests/example\.test\.sh, which took 200 s")
        self.fixture.commit("script")
        self.assertIn(EXAMPLE, self.selected("HEAD~1", final=True))

    def test_suites_of_the_renderer_run_in_parts_that_leave_no_class_out(self):
        self.fixture.append("KhaozEngine.Render3D/Scene.cs", "class More { }\n")
        plan = self.plan()
        steps = [step for part in plan.parts for step in part.steps if step.name.startswith("Vulkan renderer ")][:3]
        named = [name for step in steps for name in step.details.get("classes", ())]
        self.assertEqual((len(steps), steps[-1].details["without"]), (3, named))
        self.assertLessEqual(SHARDED | METAL, self.selected())


if __name__ == "__main__":
    unittest.main()

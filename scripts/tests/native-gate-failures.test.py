"""Break one thing after another in a small repository, and check that the native gate fails and names the step."""

import unittest

from native_gate_fixture import CHECKS, HERE, METAL, ON_NATIVE, RENDER_CPP, RENDER_TESTS, VULKAN_TESTS, WHOLE_TREE, GateCase, cases, lint, without
from native_gate.timings import remember


class Failures(GateCase):
    def test_a_fault_in_each_kind_of_step_is_named(self):
        fixture = self.fixture
        for name in ("check-native-build-flags", "check-native-fp-scope", "check-checkpoint-reads", "check-native-abi --source",
                     "check-native-abi --binary", "bindings"):
            fixture.append("native/include/khaoz/khaoz_render.h", f"// FAULT {name}\n")
        fixture.append("native/tests/test_render.cpp", "int TEST_FAULT = 1;\n")
        fixture.append(RENDER_CPP, "// TIDY_FAULT FORMAT_FAULT\n")
        fixture.append("docs/notes.md", "trailing \nFAULT doc versions\n")
        for name in ("P.One.A", "R.One.A"):
            fixture.replace(f"KhaozEngine.{'Plain' if name[0] == 'P' else 'Render'}.Tests/Tests.cs", f"{name} ", f"{name} outcome=Failed ")
        fixture.append("KhaozEngine.Plain.Tests/Tests.cs", cases("P.Three.A", "P.Four.A", "P.Five.A", outcome="Failed"))
        fixture.replace("KhaozEngine.Physics.Tests/Tests.cs", "W.Native.A ", "W.Native.A host=aborts ")
        fixture.replace("KhaozEngine.Physics.Tests/Tests.cs", "W.One.A ", "W.One.A host=errors ")
        fixture.write("KhaozEngine.Tests/Tests.cs", "class Empty { }\n")
        for name in ("Golden3D_One", "F.One.A", "G.Two.A"):
            fixture.replace(RENDER_TESTS, f"{name} ", f"{name} outcome=Failed ")
        fixture.replace(RENDER_TESTS.replace("/Tests", "/MetalMemoryTests"), "X.MetalMemoryTests.A ", "X.MetalMemoryTests.A outcome=Failed ")
        for name in ("V.One.A", "V.Wait.A"):
            fixture.replace(VULKAN_TESTS, f"{name} ", f"{name} outcome=Failed ")
        run = fixture.gate(*HERE, "--go-on", "every kind of step has a fault")
        self.assertEqual(run.code, 1)
        failed = {
            "doc versions", "whitespace", *ON_NATIVE, *lint("src/render/render.cpp"), "Plain.Tests ordinary", "Render.Tests ordinary",
            "Tests ordinary", "Physics.Tests native", "Physics.Tests ordinary", *METAL, "Vulkan managed goldens",
            "Vulkan renderer 2", "Vulkan renderer faults 1", "Vulkan candidate", "Vulkan candidate waits"}
        self.assertEqual(run.states("failed") | run.states("not run"), failed, run.output)
        for name, reason in {"Tests ordinary": "no test ran", "Physics.Tests native": "stopped before the run was complete",
                             "Physics.Tests ordinary": "although no test failed", "Plain.Tests ordinary": "4 of 5 tests failed"}.items():
            self.assertIn(reason, run.steps[name]["reason"])
        for name in failed:
            self.assertIn(name, run.output)
        for name in ("P.One.A", "P.Three.A", "P.Four.A", "P.Five.A"):
            self.assertIn(f"{name}: golden 'one' regressed", run.output)
        self.assertEqual(self.listed(*HERE).keys(), failed | {"managed build 1"}, "a failed step left a receipt")

    def test_a_driver_case_that_is_gone_fails_the_native_tests_on_vulkan_alone(self):
        self.fixture.append("native/tests/test_render.cpp", "int NO_DEVICE_TEST = 1;\n")
        run = self.fixture.gate(*HERE, *without("native-tests"))
        self.assertEqual(run.states("failed"), {"native tests on Vulkan"}, run.output)
        self.assertLessEqual({"native tests", "native tests of worlddata"}, run.states("passed"))

    def test_a_failed_build_stops_what_needs_it(self):
        self.fixture.append("native/src/gpu/gpu.cpp", "#error\n")
        run = self.fixture.gate(*HERE)
        self.assertEqual((run.code, set(run.steps)), (1, {"native build"}), run.output)
        self.fixture.restore()
        self.fixture.append("KhaozEngine.Plain/Plain.cs", "COMPILE_FAULT\n")
        run = self.fixture.gate(*HERE, jobs=True)
        self.assertEqual((run.code, run.states("failed"), run.states("not run")),
                         (1, {"managed build 1"}, {"Plain.Tests ordinary"}), run.output)
        self.assertEqual(run.steps["managed build 1"]["reason"], "build-release-tests.sh exited with 1")

    def test_tests_that_write_into_the_tree_fail(self):
        self.fixture.append("KhaozEngine.Plain.Tests/Tests.cs", "WRITES_ITS_OUTPUT\n")
        self.fixture.append("KhaozEngine.Physics.Tests/Tests.cs", "CHANGES_THE_TREE\n")
        run = self.fixture.gate(*without("managed"))
        self.assertEqual((run.code, run.states("failed")), (
            1, {"Plain.Tests ordinary", "the working tree", "the native build folder", "HEAD"}), run.output)

    def test_an_input_that_moved_while_its_step_ran_leaves_no_receipt(self):
        self.fixture.write("scripts/check-doc-versions.sh", "echo more >> docs/notes.md\n")
        run = self.fixture.gate(*HERE)
        self.assertEqual((run.code, run.states("failed")), (1, {"the working tree"}), run.output)
        self.fixture.git("checkout", "-q", "docs/notes.md")
        self.assertEqual(self.listed(*HERE).keys(), WHOLE_TREE - {"whitespace"})

    def test_a_base_that_moves_on_while_the_gate_runs_stays_what_it_was_at_the_start(self):
        start = self.fixture.git("rev-parse", "base")
        self.addCleanup(self.fixture.git, "branch", "-f", "base", start)
        self.fixture.write("scripts/check-doc-versions.sh", "git branch -f base\n")
        self.fixture.append("KhaozEngine.Plain/Plain.cs", "class More { }\n")
        self.fixture.commit("branch")
        run = self.fixture.gate(*without("guards", "managed"))
        self.assertEqual((run.states("failed") | run.states("not run"), run.summary.get("base")), (set(), start), run.output)
        self.assertIn("Plain.Tests ordinary", run.states("passed"))
        self.assertNotEqual(self.fixture.git("rev-parse", "base"), start)

    def test_a_part_that_never_ran_or_was_killed_fails(self):
        self.fixture.append("docs/notes.md", "More\n")
        run = self.fixture.gate(*HERE, jobs=True, FIXTURE_LOST="guards-1")
        self.assertEqual((run.code, run.states("not run")), (1, CHECKS.keys() - run.states("unchanged")), run.output)
        self.fixture.write("scripts/check-doc-versions.sh", "kill -9 $PPID\n")
        # The longest step starts first, so the part dies before a step of it has a result.
        with self.fixture.inside():
            remember({"timings.json": {"doc versions": 50}})
        run = self.fixture.gate(*HERE, process=True)
        self.assertEqual(run.code, 1)
        self.assertIn("guards-1 as a whole", run.states("failed"), run.output)


if __name__ == "__main__":
    unittest.main()

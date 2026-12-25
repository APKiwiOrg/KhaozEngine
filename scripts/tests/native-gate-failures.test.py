"""Break one thing after another in a small repository, and check that the native gate fails and names the step."""

import unittest

from native_gate_fixture import (CANDIDATES, GROUPS, GUARDS, METAL, NATIVE_CHECKS, ONLY_MANAGED, RENDER_CPP, RENDER_TESTS, ROSTERS,
                                 VULKAN_TESTS, GateCase, lint)


class Failures(GateCase):
    def test_a_fault_in_each_kind_of_step_is_named(self):
        fixture = self.fixture
        for name in ("check-native-build-flags", "check-native-fp-scope", "check-native-abi --source", "check-native-abi --binary",
                     "bindings"):
            fixture.append("native/CMakeLists.txt", f"# FAULT {name}\n")
        fixture.append("native/tests/test_render.cpp", "int TEST_FAULT = 1;\n")
        fixture.append(RENDER_CPP, "// TIDY_FAULT FORMAT_FAULT NARROWS_WHEN_SIGNED\n")
        fixture.append("docs/notes.md", "trailing \nFAULT doc-versions\n")
        fixture.write("scripts/example.sh", "exit 1\n")
        for name in ("P.One.A", "R.One.A"):
            fixture.replace(f"KhaozEngine.{'Plain' if name[0] == 'P' else 'Render'}.Tests/Tests.cs", f"{name} ", f"{name} outcome=Failed ")
        fixture.replace("KhaozEngine.Physics.Tests/Tests.cs", "W.Native.A ", "W.Native.A outcome=Failed ")
        fixture.write("KhaozEngine.Tests/Tests.cs", "class Empty { }\n")
        for name in ("Golden3D_One", "X.MetalCandidate.A", "F.One.A", "F.Two.A", "G.Two.A"):
            fixture.replace(RENDER_TESTS, f"{name} ", f"{name} outcome=Failed ")
        fixture.replace(RENDER_TESTS, "// test G.Five.A ", "// renamed G.Six.A ")
        for name in ("V.One.A", "V.Wait.A"):
            fixture.replace(VULKAN_TESTS, f"{name} ", f"{name} outcome=Failed ")
        # A failure is tolerated only in the suite and for the reason the list names.
        known = fixture.folder / "known-failures"
        known.write_text("# Known here\nvulkan-native-renderer: G.Two.A => golden '\nPlain.Tests ordinary: P.One.A => timed out\n"
                         "managed-gpu-render-faults: F.One.A\nmanaged-gpu-render-faults: F.Two.A => regressed\n")
        run = fixture.gate("--known-failures", str(known), jobs=True)
        self.assertEqual(run.code, 1)
        self.assertEqual(run.states("failed") | run.states("not run"), {
            "native tests", "format", "doc versions", "whitespace", "scripts/tests/example.test.sh", *NATIVE_CHECKS,
            *lint("src/render/render.cpp"), "Plain.Tests ordinary", "Render.Tests ordinary", "Tests ordinary",
            "Physics.Tests native", *(METAL - {"Metal renderer 2"}), "Vulkan managed goldens", *CANDIDATES, "Vulkan renderer roster"}, run.output)
        self.assertIn("found no test", run.steps["Tests ordinary"]["reason"])
        for name in run.states("failed"):
            self.assertIn(name, run.output)
        self.assertEqual(self.listed("--known-failures", str(known)).keys(), run.states("failed") - ROSTERS,
                         "a failed step left a receipt")

    def test_a_list_of_faults_runs_only_on_request_and_names_what_survived(self):
        faults = self.fixture.folder / "faults.toml"
        fault = '[[fault]]\nname = "{}"\nfile = "{}"\nnew = "{}"\nproject = "KhaozEngine.Plain.Tests"\n'
        native, managed = fault.format("one", "native/src/gpu/gpu.cpp", "2"), fault.format("two", "KhaozEngine.Plain/Plain.cs", "{}")
        faults.write_text(native + managed.format("caught"))
        run = self.fixture.gate("--faults", str(faults))
        self.assertEqual(self.ran(run) - {"managed build"}, {"faults faults 1/1"}, run.output)
        self.assertIn("2 faults caught", run.output)
        self.assertEqual(self.listed("--faults", str(faults)).keys(), set())
        faults.write_text(native + managed.format("survives"))
        run = self.fixture.gate("--faults", str(faults))
        self.assertEqual((run.code, run.states("failed")), (1, {"faults faults 1/1"}), run.output)
        self.assertIn("survived 1: two", run.steps["faults faults 1/1"]["reason"])

    def test_a_failed_build_stops_what_needs_it(self):
        self.fixture.append("native/src/gpu/gpu.cpp", "#error\n")
        run = self.fixture.gate()
        self.assertEqual((run.code, set(run.steps)), (1, {"native build"}), run.output)
        self.fixture.restore()
        self.fixture.append("KhaozEngine.Plain/Plain.cs", "COMPILE_FAULT\n")
        run = self.fixture.gate()
        self.assertEqual((run.code, run.states("failed"), run.states("not run")),
                         (1, {"managed build"}, {"Plain.Tests ordinary"}), run.output)
        self.fixture.restore()
        self.fixture.append("native/CMakeLists.txt", "# FAULT check-native-abi --require-domains\n")
        self.fixture.append("KhaozEngine.TileWorld/Tiles.cs", "class More { }\n")
        run = self.fixture.gate(*ONLY_MANAGED)
        self.assertEqual((run.code, run.states("failed")), (1, {"managed build"}), run.output)

    def test_a_guard_of_the_final_run_is_named(self):
        for name in GUARDS[:-1]:
            self.fixture.append("README.md", f"FAULT {name}\n")
        run = self.fixture.gate("--final", "--skip", ",".join(group for group in GROUPS if group != "guards"))
        self.assertEqual((run.code, run.states("failed")), (1, {*GUARDS[:-1]}), run.output)
        presets = [call[call.index("--preset") + 1] for call in self.fixture.called("cmake")]
        self.assertTrue(presets and not any(preset.endswith("-dev") for preset in presets), presets)

    def test_tests_that_write_into_the_tree_fail(self):
        self.fixture.append("KhaozEngine.Plain.Tests/Tests.cs", "WRITES_ITS_OUTPUT\n")
        self.fixture.append("KhaozEngine.Physics.Tests/Tests.cs", "CHANGES_THE_TREE\n")
        run = self.fixture.gate(*ONLY_MANAGED)
        self.assertEqual((run.code, run.states("failed")), (1, {"Plain.Tests ordinary", "the working tree"}), run.output)

    def test_a_part_that_never_ran_fails(self):
        self.fixture.append("scripts/example.sh", "# changed\n")
        run = self.fixture.gate(jobs=True, FIXTURE_LOST="scripts-1")
        self.assertEqual((run.code, run.states("not run")), (1, {"scripts/tests/example.test.sh"}), run.output)


if __name__ == "__main__":
    unittest.main()

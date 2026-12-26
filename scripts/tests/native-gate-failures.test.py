"""Break one thing after another in a small repository, and check that the native gate fails and names the step."""

import unittest

from native_gate_fixture import (DOCUMENTS, EXAMPLE, HERE, METAL, ON_NATIVE, RENDER_CPP, RENDER_TESTS, VULKAN_TESTS, GateCase, lint,
                                 without)


class Failures(GateCase):
    def test_a_fault_in_each_kind_of_step_is_named(self):
        fixture = self.fixture
        for name in ("check-native-build-flags", "check-native-fp-scope", "check-native-abi --source", "check-native-abi --binary",
                     "bindings"):
            fixture.append("native/include/khaoz/khaoz_render.h", f"// FAULT {name}\n")
        fixture.append("native/tests/test_render.cpp", "int TEST_FAULT = 1;\n")
        fixture.append(RENDER_CPP, "// TIDY_FAULT FORMAT_FAULT\n")
        fixture.append("docs/notes.md", "trailing \nFAULT doc-versions\n")
        fixture.write("scripts/example.sh", "exit 1\n")
        for name in ("P.One.A", "R.One.A"):
            fixture.replace(f"KhaozEngine.{'Plain' if name[0] == 'P' else 'Render'}.Tests/Tests.cs", f"{name} ", f"{name} outcome=Failed ")
        fixture.replace("KhaozEngine.Physics.Tests/Tests.cs", "W.Native.A ", "W.Native.A host=aborts ")
        fixture.replace("KhaozEngine.Physics.Tests/Tests.cs", "W.One.A ", "W.One.A host=errors ")
        fixture.write("KhaozEngine.Tests/Tests.cs", "class Empty { }\n")
        for name in ("Golden3D_One", "X.MetalCandidate.A", "F.One.A", "F.Two.A", "G.Two.A"):
            fixture.replace(RENDER_TESTS, f"{name} ", f"{name} outcome=Failed ")
        fixture.replace(RENDER_TESTS, "// test G.Five.A ", "// renamed G.Six.A ")
        for name in ("V.One.A", "V.Wait.A"):
            fixture.replace(VULKAN_TESTS, f"{name} ", f"{name} outcome=Failed ")
        # A failure is tolerated only in the suite and for the reason the list names.
        known = fixture.folder / "known-failures"
        known.write_text("# Known here\nvulkan-native-renderer: G.Two.A => golden '\nPlain.Tests ordinary: P.One.A => timed out\n"
                         "managed-gpu-render-faults: F.One.A => golden\nmanaged-gpu-render-faults: F.Two.A => golden 'one' regressed\n")
        run = fixture.gate(*HERE, "--known-failures", str(known))
        self.assertEqual(run.code, 1)
        failed = {
            EXAMPLE, *DOCUMENTS, *ON_NATIVE, *lint("src/render/render.cpp"), "Plain.Tests ordinary", "Render.Tests ordinary",
            "Tests ordinary", "Physics.Tests native", "Physics.Tests ordinary", *METAL, "Vulkan managed goldens",
            "Vulkan candidate", "Vulkan candidate waits", "Vulkan renderer roster"}
        self.assertEqual(run.states("failed") | run.states("not run"), failed, run.output)
        for name, reason in {"Tests ordinary": "found no test", "Physics.Tests native": "stopped before the run was complete",
                             "Physics.Tests ordinary": "although no test failed", "Plain.Tests ordinary": "1 of 2 tests failed"}.items():
            self.assertIn(reason, run.steps[name]["reason"])
        self.assertIn("FAILED, 3 known failures", run.output)
        for name in failed:
            self.assertIn(name, run.output)
        self.assertEqual(self.listed(*HERE, "--known-failures", str(known)).keys(), failed - {"Vulkan renderer roster"} | {"managed build 1"},
                         "a failed step left a receipt")

    def test_a_project_that_no_test_builds_is_compiled(self):
        # The first one is in the solution and the other one is not.
        for path in ("KhaozEngine.Updates.Tool/Tool.cs", "tools/Probe/Probe.cs"):
            self.fixture.restore()
            self.fixture.append(path, "COMPILE_FAULT\n")
            run = self.fixture.gate(*HERE)
            self.assertEqual((run.code, run.states("failed")), (1, {"managed compile 1"}), run.output)
        self.assertIn("tests of projects that the gate only compiles: Probe.csproj", run.output)

    def test_a_source_that_git_ignores_fails_the_build_that_reads_it(self):
        exclude = self.fixture.root / ".git/info/exclude"
        self.addCleanup(exclude.write_text, exclude.read_text())
        exclude.write_text("Local.*\n")
        self.fixture.write("native/src/render/Local.hpp", "int local = 1;\n")
        self.fixture.write("KhaozEngine.Updates.Tool/Local.cs", "class Local { }\n")
        self.addCleanup(self.fixture.git, "clean", "-fdqX", "native/src", "KhaozEngine.Updates.Tool")
        self.fixture.append("KhaozEngine.Updates.Tool/Tool.cs", "class More { }\n")
        run = self.fixture.gate(*HERE)
        self.assertIn("would compile KhaozEngine.Updates.Tool/Local.cs, which Git does not hold", run.steps["managed compile 1"]["reason"])
        self.fixture.append(RENDER_CPP, '#include "Local.hpp"\n')
        run = self.fixture.gate(*HERE)
        self.assertIn("it read native/src/render/Local.hpp, which Git does not hold", run.steps["native build"]["reason"])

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

    def test_a_known_failure_needs_the_text_of_its_failure(self):
        known = self.fixture.folder / "known-failures"
        known.write_text("Plain.Tests ordinary: P.One.A\n")
        self.fixture.replace("KhaozEngine.Plain.Tests/Tests.cs", "P.One.A ", "P.One.A outcome=Failed ")
        run = self.fixture.gate(*HERE, "--known-failures", str(known))
        self.assertEqual((run.code, run.states("passed")), (2, set()), run.output)
        self.assertIn("'step: test => text of the failure'", run.output)

    def test_tests_that_write_into_the_tree_fail(self):
        self.fixture.append("KhaozEngine.Plain.Tests/Tests.cs", "WRITES_ITS_OUTPUT\n")
        self.fixture.append("KhaozEngine.Physics.Tests/Tests.cs", "CHANGES_THE_TREE\n")
        self.fixture.write("scripts/example.sh", "touch native/out/build/*-dev/khaoz_native_tests\ngit commit -q --allow-empty -m moved\n")
        run = self.fixture.gate(*HERE, *without("managed", "scripts"))
        self.assertEqual((run.code, run.states("failed")), (
            1, {"Plain.Tests ordinary", "the working tree", "the native build folder", "HEAD"}), run.output)

    def test_an_input_that_moved_while_its_step_ran_leaves_no_receipt(self):
        self.fixture.write("scripts/example.sh", "echo '# more' >> scripts/example.sh\n")
        self.fixture.commit("writes itself")
        run = self.fixture.gate("--base", "HEAD~1")
        self.assertEqual((run.code, run.states("failed")), (1, {"the working tree"}), run.output)
        self.fixture.restore()
        self.assertEqual(self.listed("--base", "HEAD~1").keys(), {EXAMPLE})

    def test_a_part_that_never_ran_or_was_killed_fails(self):
        self.fixture.append("scripts/example.sh", "# changed\n")
        run = self.fixture.gate(*HERE, jobs=True, FIXTURE_LOST="scripts-1")
        self.assertEqual((run.code, run.states("not run")), (1, {EXAMPLE}), run.output)
        self.fixture.write("scripts/example.sh", "kill -9 $(ps -o ppid= -p $PPID)\n")
        run = self.fixture.gate(*HERE, process=True)
        self.assertEqual((run.code, run.states("not run")), (1, {EXAMPLE}), run.output)


if __name__ == "__main__":
    unittest.main()

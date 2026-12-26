"""Break one thing after another in a small repository, and check that the native gate fails and names the step."""

import shutil
import unittest
from unittest import mock

from native_gate_fixture import (CANDIDATES, GROUPS, GUARDS, METAL, NATIVE_CHECKS, OUTSIDE, RENDER_CPP, RENDER_TESTS, VULKAN_TESTS,
                                 GateCase, lint)
from native_gate.locks import run_lock

HERE = ("--base", "HEAD")


def without(*groups):
    return "--skip", ",".join(group for group in GROUPS if group not in groups)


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
            "native tests", "format", "doc versions", "whitespace", "scripts/tests/example.test.sh", *NATIVE_CHECKS,
            *lint("src/render/render.cpp"), "Plain.Tests ordinary", "Render.Tests ordinary",
            "Tests ordinary", "Physics.Tests native", "Physics.Tests ordinary", *(METAL - {"Metal renderer 2"}),
            "Vulkan managed goldens", *CANDIDATES, "Vulkan renderer roster"}
        self.assertEqual(run.states("failed") | run.states("not run"), failed, run.output)
        for name, reason in {"Tests ordinary": "found no test", "Physics.Tests native": "stopped before the run was complete",
                             "Physics.Tests ordinary": "although no test failed", "Plain.Tests ordinary": "1 of 2 tests failed"}.items():
            self.assertIn(reason, run.steps[name]["reason"])
        for name in failed:
            self.assertIn(name, run.output)
        self.assertEqual(self.listed(*HERE, "--known-failures", str(known)).keys(), failed - {"Vulkan renderer roster"},
                         "a failed step left a receipt")

    def test_a_project_that_no_test_builds_is_compiled(self):
        for path in ("KhaozEngine.Updates.Tool/Tool.cs", "tools/Probe/Probe.cs"):
            self.fixture.append(path, "COMPILE_FAULT\n")
        run = self.fixture.gate(*HERE)
        self.assertEqual((run.code, run.states("failed") | run.states("not run")), (1, {"compile", f"compile {OUTSIDE}"}), run.output)
        self.fixture.restore()
        self.fixture.append("tools/Probe/Probe.cs", "COMPILE_FAULT\n")
        run = self.fixture.gate(*HERE)
        self.assertEqual((run.code, run.states("failed")), (1, {f"compile {OUTSIDE}"}), run.output)

    def test_a_source_that_git_ignores_fails_the_build_that_reads_it(self):
        exclude = self.fixture.root / ".git/info/exclude"
        self.addCleanup(exclude.write_text, exclude.read_text())
        exclude.write_text("Local.*\n")
        self.fixture.write("native/src/render/Local.hpp", "int local = 1;\n")
        self.fixture.write("KhaozEngine.Updates.Tool/Local.cs", "class Local { }\n")
        self.addCleanup(self.fixture.git, "clean", "-fdqX", "native/src", "KhaozEngine.Updates.Tool")
        self.fixture.append("KhaozEngine.Updates.Tool/Tool.cs", "class More { }\n")
        run = self.fixture.gate(*HERE)
        self.assertIn("would compile KhaozEngine.Updates.Tool/Local.cs, which Git does not hold", run.steps["compile"]["reason"])
        self.fixture.append(RENDER_CPP, '#include "Local.hpp"\n')
        run = self.fixture.gate(*HERE)
        self.assertIn("it read native/src/render/Local.hpp, which Git does not hold", run.steps["native build"]["reason"])

    def test_a_failed_build_stops_what_needs_it(self):
        self.fixture.append("native/src/gpu/gpu.cpp", "#error\n")
        run = self.fixture.gate(*HERE)
        self.assertEqual((run.code, set(run.steps)), (1, {"native build"}), run.output)
        self.fixture.restore()
        self.fixture.append("KhaozEngine.Plain/Plain.cs", "COMPILE_FAULT\n")
        run = self.fixture.gate(*HERE)
        self.assertEqual((run.code, run.states("failed"), run.states("not run")),
                         (1, {"managed build"}, {"Plain.Tests ordinary"}), run.output)
        self.assertEqual(run.steps["managed build"]["reason"], "build-release-tests.sh exited with 1")

    def test_a_header_that_lacks_an_include_fails_in_a_source_that_was_not_linted(self):
        self.fixture.replace("native/src/render/render.hpp", "width = 4;", "width = 5;  // PLAIN_FAULT")
        run = self.fixture.gate(*HERE, *without("lint"))
        self.assertEqual((run.code, set(run.steps) - {"native build"}, run.states("failed")), (
            1, {*lint("tests/test_render.cpp"), "parse native/src/render/render.cpp"}, {"parse native/src/render/render.cpp"}), run.output)

    def test_a_library_that_fails_the_world_data_check_fails_the_build(self):
        self.fixture.append("native/CMakeLists.txt", "# FAULT check-native-abi --require-domains\n")
        self.fixture.commit("fault")
        self.fixture.append("KhaozEngine.TileWorld/Tiles.cs", "class More { }\n")
        run = self.fixture.gate(*HERE)
        self.assertEqual((run.code, run.states("failed")), (1, {"managed build"}), run.output)
        self.assertEqual(run.steps["managed build"]["reason"], "check-native-abi.py exited with 1")

    def test_a_guard_of_the_final_run_is_named(self):
        for name in GUARDS[:-1]:
            self.fixture.append("README.md", f"FAULT {name}\n")
        self.fixture.commit("faults")
        run = self.fixture.gate("--final", "--base", "HEAD~1")
        self.assertEqual((run.code, run.states("failed")), (1, {*GUARDS[:-1]}), run.output)

    def test_a_final_run_takes_a_commit_and_the_ordinary_preset(self):
        self.fixture.append(RENDER_CPP, "int more = 1;\n")
        self.fixture.write("docs/not-added.md", "Notes\n")
        run = self.fixture.gate("--final", *HERE)
        self.assertEqual((run.code, run.steps), (2, {}), run.output)
        self.assertIn(f"HEAD does not hold docs/not-added.md, {RENDER_CPP}", run.output)
        self.fixture.commit("more")
        run = self.fixture.gate("--final", "--base", "HEAD~1", *without())
        presets = [call[call.index("--preset") + 1] for call in self.fixture.called("cmake")]
        self.assertTrue(presets and not any(preset.endswith("-dev") for preset in presets), presets)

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
        run = self.fixture.gate(*HERE, *without("managed"))
        self.assertEqual((run.code, run.states("failed")), (1, {"Plain.Tests ordinary", "the working tree"}), run.output)

    def test_an_input_that_moved_while_its_step_ran_leaves_no_receipt(self):
        self.fixture.write("scripts/example.sh", "echo '# more' >> scripts/example.sh\n")
        self.fixture.commit("writes itself")
        run = self.fixture.gate("--base", "HEAD~1")
        self.assertEqual((run.code, run.states("failed")), (1, {"the working tree"}), run.output)
        self.fixture.restore()
        self.assertEqual(self.listed("--base", "HEAD~1").keys(), {"scripts/tests/example.test.sh"})

    def test_a_part_that_never_ran_or_was_killed_fails(self):
        self.fixture.append("scripts/example.sh", "# changed\n")
        run = self.fixture.gate(*HERE, jobs=True, FIXTURE_LOST="scripts-1")
        self.assertEqual((run.code, run.states("not run")), (1, {"scripts/tests/example.test.sh"}), run.output)
        self.fixture.write("scripts/example.sh", "kill -9 $(ps -o ppid= -p $PPID)\n")
        run = self.fixture.gate(*HERE, process=True)
        self.assertEqual((run.code, run.states("not run")), (1, {"scripts/tests/example.test.sh"}), run.output)


class InPart(GateCase):
    def setUp(self):
        super().setUp()
        shutil.rmtree(self.fixture.root / "native/out", ignore_errors=True)

    def test_a_change_of_prose_needs_no_build(self):
        self.fixture.append("docs/notes.md", "More\n")
        run = self.fixture.gate(*HERE)
        self.assertEqual((run.code, run.states("passed")), (0, {"whitespace", "doc versions"}), run.output)
        self.assertEqual(self.fixture.called("cmake"), [])

    def test_a_new_file_is_checked_before_git_holds_it(self):
        self.fixture.write("docs/not-added.md", "trailing \nFAULT doc-versions\n")
        run = self.fixture.gate(*HERE)
        self.assertEqual((run.code, run.states("failed")), (1, {"whitespace", "doc versions"}), run.output)

    def test_a_run_that_leaves_steps_out_is_no_evidence(self):
        self.fixture.append("KhaozEngine.Plain/Plain.cs", "class More { }\n")
        run = self.fixture.gate(*HERE, "--skip", "managed")
        self.assertEqual((run.code, run.states("passed")), (3, {"whitespace"}), run.output)
        self.assertIn("managed: 1 steps, because of --skip managed", run.output)
        self.assertIn("passed in part, which is not evidence", run.output)

    def test_domains_that_were_not_built_are_named(self):
        self.fixture.append("native/src/gpu/gpu.cpp", "int more = 1;\n")
        self.fixture.append("KhaozEngine.Physics/World.cs", "class More { }\n")
        run = self.fixture.gate(*HERE, "--domains", "gpu", "--skip", "lint,checks")
        self.assertEqual((run.code, run.states("passed")), (3, {"native build", "native tests", "compile"}), run.output)
        self.assertIn("native domains physics, render, because of --domains", run.output)
        self.assertIn("KhaozEngine.Physics.Tests.csproj: --domains left out physics", run.output)

    def test_a_host_without_vulkan_gives_a_verdict_in_part(self):
        self.fixture.append(RENDER_TESTS, "class More { }\n")
        with mock.patch("native_gate.gate.find_vulkan", return_value=None):
            run = self.fixture.gate(*HERE)
        self.assertEqual((run.code, {name for name in run.steps if name.startswith("Vulkan")}), (3, set()), run.output)
        self.assertIn("this host has no Vulkan loader, driver and validation layer", run.output)

    def test_a_second_run_waits_for_the_first(self):
        self.fixture.append("docs/notes.md", "More\n")
        with run_lock(self.fixture.root / "native/out/gate", "first"):
            run = self.fixture.gate(*HERE)
        self.assertEqual((run.code, run.steps), (2, {}), run.output)
        self.assertIn("Another run of the gate works in this worktree", run.output)


if __name__ == "__main__":
    unittest.main()

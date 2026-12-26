"""Check what the native gate says of a run that covers less, or that may not start, in a worktree that never built."""

import shutil
import unittest
from unittest import mock

from native_gate_fixture import HERE, RENDER_TESTS, GateCase
from native_gate.locks import run_lock


class Verdicts(GateCase):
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
        self.fixture.git("config", "core.whitespace", "-trailing-space")
        self.addCleanup(self.fixture.git, "config", "--unset", "core.whitespace")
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

    def test_a_host_that_is_no_mac_gives_a_verdict_in_part(self):
        self.fixture.append(RENDER_TESTS, "class More { }\n")
        with mock.patch("native_gate.gate.host_rid", return_value="linux-x64"):
            self.build(*HERE)
            plan = self.fixture.plan()
        self.assertEqual(plan.notes.partial, ["Metal suites: this host is no Mac"])
        self.assertFalse([part for part in plan.parts for step in part.steps if step.name.startswith("Metal")])

    def test_a_second_run_waits_for_the_first(self):
        self.fixture.append("docs/notes.md", "More\n")
        with run_lock(self.fixture.root / "native/out/gate", "first"):
            run = self.fixture.gate(*HERE)
        self.assertEqual((run.code, run.steps), (2, {}), run.output)
        self.assertIn("Another run of the gate works in this worktree", run.output)


if __name__ == "__main__":
    unittest.main()

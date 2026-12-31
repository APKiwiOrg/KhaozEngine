"""Check what the native gate says of a run that covers less, or that may not start, in a worktree that never built."""

import shutil
import sys
import unittest
from unittest import mock

from native_gate_fixture import CHECKS, DOCUMENTS, GPU, GUARDS, HERE, METAL, NATIVE_TESTS, ORDINARY, RENDER_CPP, RENDER_TESTS, GateCase, lint
from native_gate.locks import run_lock


class Verdicts(GateCase):
    def setUp(self):
        super().setUp()
        shutil.rmtree(self.fixture.root / "native/out", ignore_errors=True)

    def test_a_change_of_prose_needs_no_build(self):
        self.fixture.append("docs/notes.md", "More\n")
        run = self.fixture.gate(*HERE)
        self.assertEqual((run.code, run.states("passed")), (0, DOCUMENTS), run.output)
        self.assertEqual(self.fixture.called("cmake"), [])

    def test_a_check_added_to_the_conventions_runs_in_every_run(self):
        self.fixture.append("docs/notes.md", "More\n")
        self.fixture.commit("prose")
        for final in ((), ("--final",)):
            with self.subTest(final=final), mock.patch.dict(CHECKS, {"another": ("false",)}):
                run = self.fixture.gate(*final, "--base", "HEAD~1")
                self.assertEqual((run.code, run.states("failed")), (1, {"another"}), run.output)

    def test_a_new_file_is_checked_before_git_holds_it(self):
        self.fixture.write("docs/not-added.md", "trailing \n" + "".join(f"FAULT {name}\n" for name in GUARDS))
        self.fixture.git("config", "core.whitespace", "-trailing-space")
        self.addCleanup(self.fixture.git, "config", "--unset", "core.whitespace")
        run = self.fixture.gate(*HERE)
        self.assertEqual((run.code, run.states("failed")), (1, {"whitespace", *GUARDS}), run.output)

    def test_a_run_that_leaves_steps_out_is_no_evidence(self):
        self.fixture.append("KhaozEngine.Plain/Plain.cs", "class More { }\n")
        run = self.fixture.gate(*HERE, "--skip", "managed")
        self.assertEqual((run.code, run.states("passed")), (3, {"native build", *DOCUMENTS}), run.output)
        self.assertIn("managed: 1 steps, because of --skip managed", run.output)
        self.assertIn("passed in part, which is not evidence", run.output)

    def test_a_finding_of_a_check_stops_everything_expensive_and_shows_with_the_others(self):
        self.fixture.append(RENDER_CPP, "// TIDY_FAULT FORMAT_FAULT\n")
        self.fixture.append("docs/notes.md", "FAULT doc versions\n")
        for jobs in (False, True):
            with self.subTest(jobs=jobs):
                run = self.fixture.gate(*HERE, jobs=jobs)
                self.assertEqual((run.code, run.states("failed")), (1, {"format", "doc versions", *lint("src/render/render.cpp")}), run.output)
                # Jobs run in processes of their own, which see the real host.
                gpu = GPU - METAL if jobs and sys.platform != "darwin" else GPU
                expensive = {*NATIVE_TESTS, "managed build 1", *gpu, *(ORDINARY & run.steps.keys()), "Physics.Tests native"}
                self.assertEqual(run.states("not run"), expensive - run.states("unchanged"), run.output)
                self.assertFalse(self.fixture.called("ctest"))
                ran, red = ({run.steps[name]["part"] for state in states for name in run.states(state)}
                            for states in (("passed", "failed"), ("failed",)))
                for name in run.states("not run"):
                    self.assertEqual({part for part in ran if part in run.steps[name]["reason"]}, red, name)
        run = self.fixture.gate(*HERE, "--go-on", "the library is the same")
        self.assertFalse(run.states("not run"), run.output)
        self.assertEqual(run.summary["options"]["go_on"], "the library is the same")

    def test_a_host_without_vulkan_gives_a_verdict_in_part(self):
        self.fixture.append(RENDER_TESTS, "class More { }\n")
        with mock.patch("native_gate.gate.find_vulkan", return_value=None):
            run = self.fixture.gate(*HERE)
        self.assertEqual((run.code, {name for name in run.steps if name.startswith("Vulkan")}), (3, set()), run.output)
        self.assertRegex(run.output, r"left out of this run \(\d\)\n(  .*\n)*  Vulkan suites: this host has no Vulkan loader")

    def test_a_host_that_is_no_mac_gives_a_verdict_in_part(self):
        self.fixture.append(RENDER_TESTS, "class More { }\n")
        self.fixture.rid = "linux-x64"
        self.addCleanup(setattr, self.fixture, "rid", "osx-arm64")
        self.build()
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

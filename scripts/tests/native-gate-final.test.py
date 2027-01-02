"""Check what a final run of the native gate takes, what it leaves to hosted CI and what it accepts as an earlier pass."""

import unittest

from native_gate_fixture import (DOCUMENTS, EVERY_SOURCE, GPU, GUARDS, MAC_SOURCES, ON_NATIVE, RENDER_CPP, ROSTERS, GateCase, hosted_job,
                                 hosted_run, lint, without)

RENDERED = lint("src/render/render.cpp")
FINAL = ("--final", "--base", "HEAD~1")


class Final(GateCase):
    @classmethod
    def setUpClass(cls):
        super().setUpClass()
        cls.fixture.append("KhaozEngine.Plain/Plain.cs", "class More { }\n")
        cls.fixture.commit("managed")
        cls.fixture.append(RENDER_CPP, "int more = 1;\n")
        cls.fixture.commit("native")
        cls.fixture.product_ci(hosted_run(cls.fixture.git("rev-parse", "HEAD"), [hosted_job()]))
        cls.working = cls.fixture.gate("--base", "HEAD~1", *without("checks"))
        cls.first = cls.fixture.gate(*FINAL, KE_NATIVE_COCOA_WARP_TESTS="1", NINJA_STATUS="%p ")

    def test_takes_what_hosted_ci_cannot_show_of_a_native_change(self):
        self.assertEqual(self.first.code, 0, self.first.output)
        self.assertEqual(self.first.states("passed"), {
            "native build", "managed build 1", *ROSTERS, *DOCUMENTS, *ON_NATIVE, *MAC_SOURCES, *RENDERED, *GPU})
        self.assertNotIn("can miss a test", self.first.output)
        formatted = (self.fixture.root / self.first.steps["format"]["log"]).read_text()
        self.assertIn("native/src/gpu/gpu.cpp", formatted)

    def test_names_what_it_leaves_to_product_ci(self):
        others = len(EVERY_SOURCE - MAC_SOURCES - RENDERED)
        for line in (r"the tests of 5 managed projects, .*: Test: product", r"1 projects outside the solution, .*: Probe \(no workflow\)",
                     r"the compile of \d+ projects .*: Linux x64 product",
                     "the tests of the repository's scripts: .*Test: native-lint", f"lint of {others} other sources: Test: native-tidy",
                     r"platform\.CocoaDeferredWarp.*: Build: native", "MetalWindowCaptureGpuTests: the Metal leg of the merge queue, a pull request has none"):
            self.assertRegex("\n".join(self.first.summary["left to Product CI"]), line)
            self.assertRegex(self.first.output, line)

    def test_lints_without_the_header_that_a_working_run_takes(self):
        logs = [(self.fixture.root / step["log"]).read_text() for name, step in self.first.steps.items() if name.startswith("tidy ")]
        self.assertEqual([True] * len(MAC_SOURCES | RENDERED), ["--without-header" in log for log in logs])

    def test_takes_no_receipt_of_a_working_run(self):
        self.assertLessEqual({"whitespace", "format"}, self.working.states("passed"), self.working.output)
        self.assertFalse(self.first.states("unchanged"), self.first.output)

    def test_takes_the_receipts_of_an_earlier_final_run(self):
        self.assertEqual(self.listed(*FINAL), {})

    def test_a_comment_in_any_file_reruns_all_that_could_read_it(self):
        self.fixture.append("KhaozEngine.Plain/Plain.cs", "// A comment.\n")
        self.fixture.commit("managed comment")
        self.assertEqual(self.listed("--final", "--base", "HEAD~2").keys(), {"managed build 1", *DOCUMENTS, *GPU})
        self.fixture.append("native/tests/fixture.cpp", "// A comment.\n")
        self.fixture.commit("native comment")
        self.assertEqual(self.listed("--final", "--base", "HEAD~3").keys(),
                         self.first.states("passed") - {"native build", *ROSTERS} | lint("tests/fixture.cpp"))

    def test_runs_the_checks_alone_after_a_change_of_prose(self):
        self.fixture.append("docs/notes.md", "More\n")
        for name in GUARDS:
            self.fixture.append("README.md", f"FAULT {name}\n")
        self.fixture.commit("prose")
        run = self.fixture.gate(*FINAL)
        self.assertEqual((run.code, run.steps.keys(), run.states("failed")), (1, DOCUMENTS, GUARDS.keys()), run.output)
        self.assertEqual((self.fixture.called("cmake"), run.summary["left to Product CI"]), ([], []))

    def test_prints_the_hosted_gpu_run_that_is_still_to_start(self):
        self.assertRegex(self.first.output, "gh workflow run cross-platform-gpu.yml --ref main -f legs=vulkan-native")
        self.assertIn("native-gate: passed, 1 known failures, but the change still needs a full hosted GPU run", self.first.output)
        self.assertIn("Build: native-<rid>", self.first.output)

    def test_checks_a_commit_and_no_other_state_of_the_tree(self):
        self.fixture.append(RENDER_CPP, "int another = 1;\n")
        self.fixture.write("docs/not-added.md", "Notes\n")
        run = self.fixture.gate(*FINAL)
        self.assertEqual((run.code, run.steps), (2, {}), run.output)
        self.assertIn(f"HEAD does not hold docs/not-added.md, {RENDER_CPP}", run.output)

    def test_a_base_that_holds_the_branch_already_is_no_pass(self):
        for final in ((), ("--final",)):
            run = self.fixture.gate(*final, "--base", "HEAD")
            self.assertEqual((run.code, run.steps), (2, {}), run.output)
            self.assertIn("HEAD already holds this tree", run.output)


if __name__ == "__main__":
    unittest.main()

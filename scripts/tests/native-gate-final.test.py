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
        cls.working = cls.fixture.gate("--base", "HEAD~1", *without("checks", "guards"))
        cls.first = cls.fixture.gate(*FINAL, KE_NATIVE_COCOA_WARP_TESTS="1")
        cls.presets = {call[call.index("--preset") + 1] for call in cls.fixture.called("cmake")}

    def plan(self, *changes):
        """The plan after a commit of these changes, on the native build of the first run."""
        for path, text in changes:
            self.fixture.append(path, text)
        self.fixture.commit("change")
        plan = self.fixture.plan("HEAD~1", final=True)
        return {step.name for part in plan.parts for step in part.steps} | {step.name for step, _ in plan.unchanged}, plan.notes

    def test_takes_what_hosted_ci_cannot_show_of_a_native_change(self):
        self.assertEqual(self.first.code, 0, self.first.output)
        self.assertEqual(self.first.states("passed"), {
            "native build", "managed build 1", *ROSTERS, *DOCUMENTS, *ON_NATIVE, *MAC_SOURCES, *RENDERED, *GPU})
        self.assertNotIn("can miss a test", self.first.output)
        formatted = (self.fixture.root / self.first.steps["format"]["log"]).read_text()
        self.assertIn("native/src/gpu/gpu.cpp", formatted)

    def test_names_what_it_leaves_to_product_ci(self):
        others = len(EVERY_SOURCE - MAC_SOURCES - RENDERED)
        for line in (r"the tests of 5 managed projects, .*: Test: product", r"the compile of \d+ projects .*: Linux x64 product",
                     "the tests of the repository's scripts: .*Test: native-lint", f"lint of {others} other sources: Test: native-tidy",
                     r"platform\.CocoaDeferredWarp.*: Build: native", "MetalWindowCaptureGpuTests: the Metal leg of the merge queue, a pull request has none"):
            self.assertRegex("\n".join(self.first.summary["left to Product CI"]), line)
            self.assertRegex(self.first.output, line)

    def on(self, host):
        self.fixture.rid = host
        self.addCleanup(setattr, self.fixture, "rid", "osx-arm64")

    def test_names_who_builds_a_header_that_only_the_dev_presets_read(self):
        header = "native/cmake/precompiled/standard.hpp"
        for host, only_here, by_nobody in (("osx-arm64", [header], []), ("linux-x64", [], [header])):
            with self.subTest(host):
                self.on(host)
                self.fixture.append(header, "#include <vector>\n")
                self.build(final=True)
                notes = self.plan()[1]
                self.assertEqual((notes.only_here, notes.by_nobody), (only_here, by_nobody))
                self.assertFalse([line for line in notes.hosted if header in line])

    def test_takes_no_receipt_of_a_working_run(self):
        self.assertLessEqual(DOCUMENTS, self.working.states("passed"), self.working.output)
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

    def test_leaves_native_steps_out_when_nothing_native_changed(self):
        self.assertEqual(self.plan(("KhaozEngine.Plain/Plain.cs", "class Another { }\n"))[0],
                         {"managed build 1", *DOCUMENTS, *GPU})

    def test_takes_every_step_when_the_gate_or_its_tools_changed(self):
        for path in ("scripts/native_gate/steps.py", "build/WorldDataTestStage.targets"):
            with self.subTest(path):
                self.assertLessEqual({*ON_NATIVE, *MAC_SOURCES, *GPU}, self.plan((path, "\n"))[0])

    def test_a_changed_header_is_linted_through_a_source_that_reads_it(self):
        self.assertIn("tidy native/tests/test_render.cpp", self.plan(("native/src/render/render.hpp", "int more = 1;\n"))[0])

    def test_runs_the_checks_alone_after_a_change_of_prose(self):
        self.fixture.append("docs/notes.md", "More\n")
        for name in GUARDS:
            self.fixture.append("README.md", f"FAULT {name}\n")
        self.fixture.commit("prose")
        run = self.fixture.gate(*FINAL)
        self.assertEqual((run.code, run.steps.keys(), run.states("failed")), (1, DOCUMENTS, GUARDS.keys()), run.output)
        self.assertEqual((self.fixture.called("cmake"), run.summary["left to Product CI"]), ([], []))

    def test_a_document_that_no_rule_calls_prose_is_none(self):
        self.fixture.write("KhaozEngine.Plain/Table.md", "")
        self.assertLessEqual(GPU, self.plan(("KhaozEngine.Plain/Table.md", "Read by a test, perhaps\n"))[0])

    def test_prints_the_hosted_gpu_run_that_is_still_to_start(self):
        self.assertRegex(self.first.output, "gh workflow run cross-platform-gpu.yml --ref main -f legs=vulkan-native")
        self.assertIn("native-gate: passed, 1 known failures, but the change still needs a full hosted GPU run", self.first.output)
        self.assertIn("the entire Product CI run for the same commit to pass", self.first.output)

    def test_a_change_of_the_metal_windows_leaves_their_tests_to_the_run_by_hand(self):
        notes = self.plan(("KhaozEngine.Windowing/AppWindow.cs", "// More\n"))[1]
        self.assertEqual([command.partition(" -f ")[2] for command in notes.by_hand], ["legs=metal-native -f renderer=ordinary"])
        self.assertFalse([line for line in notes.hosted if "MetalWindowCaptureGpuTests" in line])

    def test_builds_with_the_dev_preset_where_the_host_has_one(self):
        self.assertEqual(self.presets, {"macos-arm64-dev"})
        for host, environment, preset in (("linux-x64", {}, "linux-x64"), ("osx-arm64", {"GITHUB_ACTIONS": "true"}, "macos-arm64")):
            with self.subTest(preset):
                self.on(host)
                self.build(final=True, **environment)
                self.assertEqual({call[call.index("--preset") + 1] for call in self.fixture.called("cmake")}, {preset})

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

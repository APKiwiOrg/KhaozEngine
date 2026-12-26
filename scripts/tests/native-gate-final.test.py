"""Check that a final run of the native gate takes every step, and what it accepts as an earlier pass."""

import unittest

from native_gate_fixture import DOCUMENTS, EVERY_SOURCE, EXAMPLE, GUARDS, ON_NATIVE, RENDER_CPP, SUITES, WIDE, GateCase, without

WHOLE_TREE = {name for name in GUARDS if name != "doc-versions"}
BUILDS = {"managed build 1", "managed compile 1"}
FINAL = ("--final", "--base", "HEAD~1")


class Final(GateCase):
    @classmethod
    def setUpClass(cls):
        super().setUpClass()
        cls.fixture.append("KhaozEngine.Plain/Plain.cs", "class More { }\n")
        cls.fixture.commit("managed")
        cls.fixture.append(RENDER_CPP, "int more = 1;\n")
        cls.fixture.commit("native")
        cls.working = cls.fixture.gate("--base", "HEAD~1", *without("checks"))
        cls.first = cls.fixture.gate(*FINAL)
        cls.presets = {call[call.index("--preset") + 1] for call in cls.fixture.called("cmake")}

    def selected(self):
        """What a final run takes, planned on the native build of the first one."""
        plan = self.fixture.plan("HEAD~1", final=True)
        return {step.name for part in plan.parts for step in part.steps} | {step.name for step, _ in plan.unchanged}

    def test_takes_every_step_of_a_native_change(self):
        self.assertEqual(self.first.code, WIDE, self.first.output)
        self.assertEqual(self.first.states("passed"), {
            "native build", EXAMPLE, "Vulkan renderer roster", *BUILDS, *DOCUMENTS, *WHOLE_TREE, *ON_NATIVE, *EVERY_SOURCE, *SUITES})
        self.assertNotIn("can miss a test", self.first.output)
        formatted = (self.fixture.root / self.first.steps["format"]["log"]).read_text()
        self.assertIn("native/src/gpu/gpu.cpp", formatted)

    def test_takes_no_receipt_of_a_working_run(self):
        self.assertLessEqual(DOCUMENTS, self.working.states("passed"), self.working.output)
        self.assertFalse(self.first.states("unchanged"), self.first.output)

    def test_takes_the_receipts_of_an_earlier_final_run(self):
        self.assertEqual(self.listed(*FINAL), {})

    def test_a_comment_in_any_file_reruns_all_that_could_read_it(self):
        self.fixture.append("KhaozEngine.Plain/Plain.cs", "// A comment.\n")
        self.fixture.commit("managed comment")
        self.assertEqual(self.listed("--final", "--base", "HEAD~2").keys(), {EXAMPLE, *BUILDS, *DOCUMENTS, *WHOLE_TREE, *SUITES})
        self.fixture.append("native/tests/fixture.cpp", "// A comment.\n")
        self.fixture.commit("native comment")
        self.assertEqual(self.listed("--final", "--base", "HEAD~3").keys(), self.first.states("passed") - {"native build", "Vulkan renderer roster"})

    def test_leaves_native_steps_out_when_nothing_native_changed(self):
        self.fixture.append("KhaozEngine.Plain/Plain.cs", "class Another { }\n")
        self.fixture.commit("managed")
        self.assertEqual(self.selected(), {EXAMPLE, *BUILDS, *DOCUMENTS, *WHOLE_TREE, *SUITES})

    def test_takes_every_step_when_the_gate_or_its_tools_changed(self):
        for path in ("scripts/native_gate/steps.py", "build/WorldDataTestStage.targets"):
            with self.subTest(path):
                self.fixture.append(path, "\n")
                self.fixture.commit("tools")
                self.assertLessEqual({*ON_NATIVE, *EVERY_SOURCE, *SUITES}, self.selected())

    def test_runs_the_checks_alone_after_a_change_of_prose(self):
        self.fixture.append("docs/notes.md", "More\n")
        for name in WHOLE_TREE:
            self.fixture.append("README.md", f"FAULT {name}\n")
        self.fixture.commit("prose")
        run = self.fixture.gate(*FINAL)
        self.assertEqual((run.code, run.states("passed"), run.states("failed")), (1, DOCUMENTS, WHOLE_TREE), run.output)
        self.assertEqual(self.fixture.called("cmake"), [])

    def test_a_document_that_no_rule_calls_prose_is_none(self):
        self.fixture.write("KhaozEngine.Plain/Table.md", "Read by a test, perhaps\n")
        self.fixture.commit("document")
        self.assertLessEqual(SUITES, self.selected())

    def test_builds_a_commit_with_the_ordinary_preset(self):
        self.assertEqual([preset for preset in self.presets if preset.endswith("-dev")], [])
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

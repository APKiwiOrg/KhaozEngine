"""Check what the plan of a final run of the native gate holds after a change, on a native build and without running a step."""

import unittest

from native_gate_fixture import DOCUMENTS, GPU, MAC_SOURCES, ON_NATIVE, GateCase, lint


class Plans(GateCase):
    @classmethod
    def setUpClass(cls):
        super().setUpClass()
        cls.fixture.build(final=True)
        cls.presets = {call[call.index("--preset") + 1] for call in cls.fixture.called("cmake")}

    def plan(self, *changes):
        """The plan after a commit of these changes, on the native build of the class."""
        for path, text in changes:
            self.fixture.append(path, text)
        self.fixture.commit("change")
        plan = self.fixture.plan("HEAD~1", final=True)
        return {step.name for part in plan.parts for step in part.steps} | {step.name for step, _ in plan.unchanged}, plan.notes

    def on(self, host):
        self.fixture.rid = host
        self.addCleanup(setattr, self.fixture, "rid", "osx-arm64")

    def test_builds_with_the_dev_preset_where_the_host_has_one(self):
        self.assertEqual(self.presets, {"macos-arm64-dev"})
        for host, environment, preset in (("linux-x64", {}, "linux-x64"), ("osx-arm64", {"GITHUB_ACTIONS": "true"}, "macos-arm64")):
            with self.subTest(preset):
                self.on(host)
                self.build(final=True, **environment)
                self.assertEqual({call[call.index("--preset") + 1] for call in self.fixture.called("cmake")}, {preset})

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

    def test_leaves_native_steps_out_when_nothing_native_changed(self):
        self.assertEqual(self.plan(("KhaozEngine.Plain/Plain.cs", "class Another { }\n"))[0],
                         {"managed build 1", *DOCUMENTS, *GPU})

    def test_takes_every_step_when_the_gate_or_its_tools_changed(self):
        for path in ("scripts/native_gate/steps.py", "build/WorldDataTestStage.targets"):
            with self.subTest(path):
                self.assertLessEqual({*ON_NATIVE, *MAC_SOURCES, *GPU}, self.plan((path, "\n"))[0])

    def test_a_changed_header_is_linted_through_a_source_that_reads_it_and_one_for_a_mac_with_each_set_of_macros(self):
        self.fixture.append("native/tests/fixture.cpp", '#include "../src/render/render.hpp"\n')
        self.fixture.commit("a reader with the macros of another one")
        self.build(final=True)
        readers = lint("src/render/render.cpp", "tests/fixture.cpp", "tests/test_render.cpp")
        for text, chosen in (("int more = 1;\n", lint("tests/fixture.cpp")),
                             ("#ifdef __APPLE__\nint mac = 1;\n#endif\n", lint("tests/fixture.cpp", "src/render/render.cpp"))):
            with self.subTest(text):
                self.assertEqual(self.plan(("native/src/render/render.hpp", text))[0] & readers, chosen)

    def test_a_document_that_no_rule_calls_prose_is_none(self):
        self.fixture.write("KhaozEngine.Plain/Table.md", "")
        self.assertLessEqual(GPU, self.plan(("KhaozEngine.Plain/Table.md", "Read by a test, perhaps\n"))[0])

    def test_a_change_of_the_metal_windows_leaves_their_tests_to_the_run_by_hand(self):
        notes = self.plan(("KhaozEngine.Windowing/AppWindow.cs", "// More\n"))[1]
        self.assertEqual([command.partition(" -f ")[2] for command in notes.by_hand], ["legs=metal-native -f renderer=ordinary"])
        self.assertFalse([line for line in notes.hosted if "MetalWindowCaptureGpuTests" in line])


if __name__ == "__main__":
    unittest.main()

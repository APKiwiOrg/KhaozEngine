"""Check on a small branch that the native gate builds and tests the files it judges, whatever their times say."""

import os
import unittest
from unittest import mock

from native_gate_fixture import HERE, RENDER_CPP, GateCase, without
from native_gate.managed_steps import ManagedBuild

HEADER = "native/src/render/render.hpp"
FAULT = "int TEST_FAULT = 1;\n"


class Builds(GateCase):
    def move_in(self, path, text):
        """Write a file as a move from elsewhere does, with a time from before every build."""
        self.fixture.write(path, text)
        os.utime(self.fixture.root / path, (1, 1))

    def run_tests(self, *groups):
        return self.fixture.gate(*HERE, *without(*groups)).states("failed")

    def test_a_native_file_that_was_moved_in_is_built(self):
        self.fixture.append(RENDER_CPP, "int more = 1;\n")
        self.assertEqual(self.run_tests("native-tests"), set())
        self.move_in(HEADER, FAULT)
        self.assertEqual(self.run_tests("native-tests"), {"native tests"})
        self.move_in(HEADER, "int width = 5;\n")
        self.assertEqual(self.run_tests("native-tests"), set())

    def test_a_managed_file_that_was_moved_in_is_built(self):
        self.fixture.append("KhaozEngine.Plain/Plain.cs", "class More { }\n")
        self.assertEqual(self.run_tests("managed"), set())
        self.move_in("KhaozEngine.Plain/Plain.cs", FAULT)
        self.assertEqual(self.run_tests("managed"), {"Plain.Tests ordinary"})

    def test_a_managed_file_that_was_removed_or_came_back_is_built(self):
        for number, path in enumerate(("KhaozEngine.Plain/Extra.cs", "Directory.Build.targets")):
            with self.subTest(path):
                self.fixture.append("KhaozEngine.Plain/Plain.cs", f"class Removed{number} {{ }}\n")
                self.move_in(path, FAULT)
                self.assertIn("Plain.Tests ordinary", self.run_tests("managed"))
                (self.fixture.root / path).unlink()
                self.assertEqual(self.run_tests("managed"), set())
                self.move_in(path, FAULT)
                self.assertIn("Plain.Tests ordinary", self.run_tests("managed"))
                self.fixture.restore()

    def test_a_build_that_the_gate_did_not_make_is_no_start(self):
        for path, group in (("native/src/gpu/gpu.cpp", "native-tests"), ("KhaozEngine.Plain/Plain.cs", "managed")):
            with self.subTest(path):
                self.fixture.append(path, "// Another build\n")
                self.assertEqual(self.run_tests(group), set())
                self.move_in(path, FAULT)
                for record in (self.fixture.root / "native/out/gate").glob("sources-*.json"):
                    record.unlink()
                self.assertNotEqual(self.run_tests(group), set())
                self.fixture.restore()

    def test_a_file_whose_time_the_build_can_tell_keeps_it(self):
        self.fixture.append(RENDER_CPP, "int more = 1;\n")
        self.build()
        before = (self.fixture.root / HEADER).stat().st_mtime_ns
        self.fixture.append("native/src/gpu/gpu.cpp", "int more = 1;\n")
        self.build()
        self.assertEqual((self.fixture.root / HEADER).stat().st_mtime_ns, before)

    def test_a_build_folder_of_other_sources_is_built_again(self):
        self.fixture.append(RENDER_CPP, "int more = 1;\n")
        self.build()
        self.fixture.replace("native/src/gpu/gpu.cpp", "gpu = 1", "gpu = 2")
        self.build()
        self.fixture.replace("native/src/gpu/gpu.cpp", "gpu = 2", "gpu = 1")
        self.assertIn("native-build", self.fixture.gate("--list", *HERE).output)
        self.build()
        library = next((self.fixture.root / "native/out/build").glob("*-dev/libkhaoz_native.*"))
        self.assertIn("gpu = 1", library.read_text())

    def configured(self):
        return ["--fresh" in call for call in self.fixture.called("cmake") if "--build" not in call]

    def test_a_variable_that_left_a_preset_leaves_the_build(self):
        presets = "native/CMakePresets.json"
        plain = (self.fixture.root / presets).read_text()
        self.fixture.replace(presets, '-dev"', '-dev", "cacheVariables": {"FLAGS": "-DSTALE"}')
        self.build()
        database = next((self.fixture.root / "native/out/build").glob("*-dev/compile_commands.json"))
        self.assertIn("-DSTALE", database.read_text())
        self.fixture.write(presets, plain)
        self.fixture.append(RENDER_CPP, "int more = 1;\n")
        self.build()
        self.assertEqual((self.configured(), "-DSTALE" in database.read_text()), ([True], False))

    def test_a_build_folder_is_configured_again_for_other_settings(self):
        for number in range(2):
            self.fixture.append(RENDER_CPP, f"int more{number} = 1;\n")
            self.build()
        self.assertEqual(self.configured(), [])
        self.build(CXXFLAGS="-O0")
        self.assertEqual(self.configured(), [True])

    def test_tests_run_on_nothing_but_the_output_of_their_run(self):
        build = ManagedBuild.perform

        def spoil(step, log):
            data = build(step, log)
            (step.folder("KhaozEngine.Plain.Tests/KhaozEngine.Plain.Tests.csproj") / "KhaozEngine.Plain.dll").write_text("another build")
            return data

        self.fixture.append("KhaozEngine.Plain/Plain.cs", "class Spoiled { }\n")
        self.assertEqual(self.fixture.gate(*HERE).code, 0)
        for perform in (lambda step, log: {}, spoil):
            with mock.patch.object(ManagedBuild, "perform", perform):
                run = self.fixture.gate(*HERE, "--no-receipts")
            self.assertEqual((run.code, run.states("failed")), (1, {"Plain.Tests ordinary"}), run.output)
            self.assertIn("is not what this run built", run.steps["Plain.Tests ordinary"]["reason"])

    def test_a_long_managed_build_runs_in_parts(self):
        self.fixture.append("KhaozEngine.TileWorld/Tiles.cs", "class More { }\n")
        with mock.patch("native_gate.planner.BATCH", 2):
            run = self.fixture.gate(*HERE, *without("managed"))
        self.assertEqual(run.states("passed") - {"native build"}, {"managed build 1", "managed build 2", "Tests ordinary"}, run.output)
        self.assertLess(run.output.index("managed-build-1 started"), run.output.index("managed-build-2 started"))


if __name__ == "__main__":
    unittest.main()

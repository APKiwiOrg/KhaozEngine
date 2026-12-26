"""Check on a small branch that the native gate builds and tests the files it judges, whatever their times say."""

import unittest

from native_gate_fixture import FAULT, HERE, PLAIN, RENDER_CPP, GateCase, without

HEADER = "native/src/render/render.hpp"


class Builds(GateCase):
    def failed(self):
        return self.fixture.gate(*HERE, *without("native-tests", "managed")).states("failed")

    def test_files_that_were_moved_in_are_built(self):
        self.fixture.append(RENDER_CPP, "int more = 1;\n")
        self.fixture.append(PLAIN, "class More { }\n")
        self.assertEqual(self.failed(), set())
        self.fixture.move_in(HEADER, FAULT)
        self.fixture.move_in(PLAIN, FAULT)
        self.assertLessEqual({"native tests", "Plain.Tests ordinary", "Render.Tests ordinary"}, self.failed())

    def test_a_build_that_the_gate_did_not_make_is_no_start(self):
        for path in ("native/src/gpu/gpu.cpp", PLAIN):
            self.fixture.append(path, "// Another build\n")
        self.assertEqual(self.failed(), set())
        for path in ("native/src/gpu/gpu.cpp", PLAIN):
            self.fixture.move_in(path, FAULT)
        for record in (self.fixture.root / "native/out/gate").glob("sources-*.json"):
            record.unlink()
        self.assertLessEqual({"native tests", "Plain.Tests ordinary"}, self.failed())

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
        self.build()
        self.fixture.append("native/CMakeLists.txt", "# more\n")
        self.build()
        self.assertEqual(self.configured(), [], "ninja runs CMake by itself")
        self.build(final=True)
        self.fixture.append("native/CMakeLists.txt", "# more\n")
        self.build(final=True)
        self.assertEqual(self.configured(), [True])
        cache = next(path for path in (self.fixture.root / "native/out/build").glob("*/CMakeCache.txt") if not path.parent.name.endswith("-dev"))
        cache.write_text(cache.read_text() + "FLAGS:STRING=-DBY_HAND\n")
        self.fixture.append(RENDER_CPP, "int more = 1;\n")
        self.build(final=True)
        self.assertEqual((self.configured(), "BY_HAND" in cache.read_text()), ([True], False))
        self.build(CXXFLAGS="-O0")
        self.assertEqual(self.configured(), [True])


if __name__ == "__main__":
    unittest.main()

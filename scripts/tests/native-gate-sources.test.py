"""Check on a small branch that the native gate builds and tests the files it judges, whatever their times say."""

import subprocess
import unittest

from native_gate_fixture import DEV_BUILD, FAULT, HERE, PLAIN, RENDER_CPP, GateCase, without

HEADER = "native/src/render/render.hpp"


class Sources(GateCase):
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

    def test_a_source_that_a_rename_brought_back_after_a_build_by_hand_is_built(self):
        self.fixture.append(RENDER_CPP, "int more = 1;\n")
        self.build()
        source = self.fixture.root / "native/src/gpu/gpu.cpp"
        kept, text = source.with_suffix(".bak"), source.read_text()
        source.rename(kept)
        source.write_text(text.replace("gpu = 1", "gpu = 2"))
        subprocess.run(["cmake", "--build", "--preset", "macos-arm64-dev"], cwd=self.fixture.root / "native", check=True,
                       env=self.fixture.environment(), capture_output=True)
        kept.rename(source)
        built = self.fixture.root / DEV_BUILD / "CMakeFiles/khaoz_native_objects.dir/src/gpu/gpu.cpp.o"
        self.assertIn("gpu = 2", built.read_text())
        self.build(final=True)
        self.assertIn("gpu = 1", built.read_text())
        time = built.stat().st_mtime_ns
        self.build()
        self.assertEqual(built.stat().st_mtime_ns, time, "the time that the gate gave the source looked like a change")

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


if __name__ == "__main__":
    unittest.main()

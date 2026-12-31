"""Check on a small branch when the native gate configures its build folder, which working and final runs share."""

from contextlib import contextmanager
from pathlib import Path
import sys
import tempfile
import unittest
from unittest import mock

from native_gate_fixture import DEV_BUILD, RENDER_CPP, ROOT, GateCase, Inside
from native_gate.configure_probes import CAPTURE, ProbeAnswers
from native_gate.gate import STATE
from native_gate.native_steps import NativeCompile
from native_gate.steps import StepFailed

sys.path.insert(0, str(ROOT / "native/scripts"))


class Builds(GateCase):
    def configured(self):
        return any("--build" not in call for call in self.fixture.called("cmake"))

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
        self.assertEqual((self.configured(), "-DSTALE" in database.read_text()), (True, False))

    def test_a_build_folder_is_configured_again_for_other_settings(self):
        self.build()
        self.fixture.append("native/CMakeLists.txt", "# more\n")
        self.build()
        self.assertFalse(self.configured(), "ninja runs CMake by itself")
        self.build(final=True)
        self.fixture.append("native/CMakeLists.txt", "# more\n")
        self.build(final=True)
        self.assertTrue(self.configured())
        left = [self.fixture.root / DEV_BUILD / name
                for name in ("CMakeCache.txt", "CMakeFiles/4.0/CMakeCXXCompiler.cmake", "CMakeFiles/CMakeConfigureLog.yaml")]
        for file in left:
            file.write_text(file.read_text() + "FLAGS:STRING=-DBY_HAND\n")
        self.build(final=True)
        self.assertEqual([file.name for file in left if "BY_HAND" in file.read_text()], [])
        self.build(CXXFLAGS="-O0")
        self.assertTrue(self.configured())

    def test_final_configure_is_fresh_when_a_local_folder_enters_ci(self):
        self.fixture.rid = "linux-x64"
        self.addCleanup(setattr, self.fixture, "rid", "osx-arm64")
        self.build(final=True)
        self.build(final=True, GITHUB_ACTIONS="true")
        self.assertTrue(self.configured())

    def test_working_and_final_runs_share_the_objects_and_no_configure(self):
        self.fixture.append(RENDER_CPP, "int shared = 1;\n")
        folder = self.fixture.root / DEV_BUILD
        ninja = folder / "build.ninja"

        def built(final=False):
            self.build(final)
            return {path: path.stat().st_mtime_ns for path in folder.rglob("*.o")}

        objects = built()
        self.assertTrue(objects)
        for change in ("the configure of a working run", "one that ninja ran for a working run"):
            with self.subTest(change):
                ninja.write_text(ninja.read_text() + "# left by a working run\n")
                self.assertEqual(built(final=True), objects)
                self.assertNotIn("# left by a working run", ninja.read_text())
                self.assertEqual((built(), self.configured()), (objects, False))
        self.fixture.append("native/CMakeLists.txt", "# more\n")
        self.assertEqual((built(final=True), self.configured()), (objects, True))


class LocalStageBuilds(GateCase):
    def setUp(self):
        super().setUp()
        header = "native/include/khaoz/khaoz_abi_version.h"
        self.fixture.write(header, (ROOT / header).read_text())
        self.fixture.append(RENDER_CPP, "int stage_input = 1;\n")
        self.fixture.commit("Stage inputs")
        self.enterContext(self.fixture.inside())
        self.enterContext(mock.patch("native_gate.jobs.choose_runner", lambda root, ci, stdout: Inside(root, stdout)))
        self.enterContext(mock.patch("native_incremental_stage.check_binary_identity"))

    def stage(self):
        from native_incremental_stage import IncrementalStage, checked_source

        native = self.fixture.root / "native"
        source = checked_source(native)
        cache = self.fixture.folder / "stages" / source["native_inputs"]
        domains = ["audio", "gpu", "physics", "render"]
        return IncrementalStage(cache, "osx-arm64", source, domains, native, "macos-arm64-dev")

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2463
    def test_local_stage_and_working_gate_share_the_native_build(self):
        stage = self.stage()
        library = stage.build() / "libkhaoz_native.dylib"
        self.assertIn("int stage_input = 1;", library.read_text())
        folder = self.fixture.root / DEV_BUILD
        program = folder / "khaoz_native_tests"
        self.assertFalse(program.exists())
        self.assertFalse(any((self.fixture.root / STATE / "receipts").glob("native-build-*/*.json")))
        obj = next(folder.rglob("render.cpp.o"))
        compiled = obj.stat().st_mtime_ns
        self.build()
        self.assertTrue(program.is_file())
        self.assertEqual(obj.stat().st_mtime_ns, compiled)

        self.fixture.replace(RENDER_CPP, "stage_input = 1", "stage_input = 2")
        self.fixture.commit("Change a native source")
        self.build()
        with mock.patch.object(NativeCompile, "perform", side_effect=StepFailed("Build cannot run again")):
            library = self.stage().build() / "libkhaoz_native.dylib"
        self.assertIn("int stage_input = 2;", library.read_text())

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2463
    def test_local_stage_refuses_native_inputs_changed_during_the_build(self):
        self.assertTrue(self.stage().build().is_dir())
        perform = NativeCompile.perform
        for commit in (False, True):
            with self.subTest(commit=commit):
                previous = self.fixture.git("rev-parse", "HEAD")
                self.fixture.append(RENDER_CPP, f"int before_{commit} = 1;\n")
                self.fixture.commit("New starting tree")
                stage = self.stage()

                def change(step, log):
                    result = perform(step, log)
                    if commit:
                        self.fixture.append(RENDER_CPP, "int moved = 1;\n")
                        self.fixture.commit("Move the committed native tree")
                    else:
                        self.fixture.write("native/untracked.cpp", "int untracked = 1;\n")
                    return result

                try:
                    with mock.patch.object(NativeCompile, "perform", change), self.assertRaises(ValueError):
                        stage.build()
                    self.assertFalse(stage.path.exists())
                finally:
                    self.fixture.restore(previous)


class ProbePublication(GateCase):
    def setUp(self):
        super().setUp()
        store = Path(self.enterContext(tempfile.TemporaryDirectory(dir=self.fixture.folder)))
        self.probes = ProbeAnswers(store, "1" * 64)
        self.fixture.append("native/CMakeLists.txt", f"\n# {store.name}\n")
        self.vendor = "native/third_party/sdl3/probe.h"
        self.fixture.write(self.vendor, "before\n")
        build = self.fixture.root / DEV_BUILD
        self.capture = build / CAPTURE
        self.configure_cache = build / "CMakeCache.txt"
        self.enterContext(mock.patch.object(ProbeAnswers, "for_gate", return_value=self.probes))

    @contextmanager
    def configure_captures(self, outcome):
        call = NativeCompile.call

        def controlled(step, log, *command, **options):
            result = call(step, log, *command, **options)
            if any(str(arg).startswith("-DCMAKE_PROJECT_SDL3_INCLUDE=") for arg in command):
                self.capture.write_text(f'{"9" * 64}\nHAVE_X\t1\tTest HAVE_X\n')
                with self.configure_cache.open("a", encoding="utf-8") as cache:
                    cache.write("FIXTURE_STALE:STRING=1\n")
                outcome()
            return result

        with mock.patch.object(NativeCompile, "call", controlled):
            yield

    def test_a_failed_configure_cannot_publish_or_leave_answers_for_a_retry(self):
        def fail():
            raise StepFailed("fixture configure failed")

        with self.configure_captures(fail):
            self.assertFalse(self.fixture.build(final=True))
        self.assertTrue(self.capture.is_file())
        self.assertFalse(any(self.probes.store.glob("*.json")))
        self.build(final=True)
        self.assertFalse(self.capture.exists())
        self.assertNotIn("FIXTURE_STALE", self.configure_cache.read_text())
        self.assertFalse(any(self.probes.store.glob("*.json")))

    def test_a_stopped_configure_cannot_publish_or_leave_answers_for_a_retry(self):
        def stop():
            raise KeyboardInterrupt()

        with self.configure_captures(stop), self.assertRaises(KeyboardInterrupt):
            self.fixture.build(final=True)
        self.assertTrue(self.capture.is_file())
        self.assertFalse(any(self.probes.store.glob("*.json")))
        self.build(final=True)
        self.assertFalse(self.capture.exists())
        self.assertNotIn("FIXTURE_STALE", self.configure_cache.read_text())
        self.assertFalse(any(self.probes.store.glob("*.json")))

    def test_a_configure_cannot_publish_answers_for_a_changed_sdl_snapshot(self):
        with self.configure_captures(lambda: self.fixture.write(self.vendor, "changed\n")):
            self.build(final=True)
        self.assertTrue(self.capture.is_file())
        self.assertFalse(any(self.probes.store.glob("*.json")))

if __name__ == "__main__":
    unittest.main()

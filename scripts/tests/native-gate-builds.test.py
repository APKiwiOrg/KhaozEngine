"""Check on a small branch when the native gate configures its build folder, which working and final runs share."""

from contextlib import contextmanager
from pathlib import Path
import sys
import tempfile
import unittest
from unittest import mock

from native_gate_fixture import DEV_BUILD, RENDER_CPP, GateCase, Inside
from native_gate.configure_probes import CAPTURE, ProbeAnswers
from native_gate.jobs import job
from native_gate.native_steps import NativeCompile
from native_gate.steps import StepFailed, Unfinished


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

    def test_only_a_build_with_much_left_or_many_slices_takes_a_heavy_place(self):
        call, start, goes = NativeCompile.call, Inside.start, []

        def start_in_place(runner, part, plan):
            (name, entry), = job([part], plan)["parts"].items()
            goes.append([name, entry.get("heavy", False)])
            with mock.patch.object(NativeCompile, "SLICE", 0.001 if len(goes) <= configures else 150):
                return start(runner, part, plan)

        def compile_for_long(step, log, *command, budget=None, **options):
            if command[:2] == ("cmake", "--build"):
                goes[-1].append(budget is None)
                if budget is not None and len(goes) <= slices:
                    counts = f"[7/900] Building\n[{600 - left}/600] Building\n" if left else ""
                    log.write_text(log.read_text(encoding="utf-8") + counts, encoding="utf-8")
                    raise Unfinished("the fixture compiles for long")
            return call(step, log, *command, **options)

        quick, heavy = ["native-build", False, False], ["native-build cold", True, True]
        for name, slices, left, configures, expected in (
                ("warm", 0, 0, 0, [quick]), ("little left", 1, 399, 0, [quick, quick]), ("much left", 1, 400, 0, [quick, heavy]),
                ("nothing finished", 1, 0, 0, [quick, heavy]), ("a slow configure", 0, 0, 1, [quick[:2], quick]),
                ("many slices", 9, 1, 0, [*[quick] * 4, heavy])):
            with (self.subTest(name), mock.patch.object(Inside, "start", start_in_place),
                  mock.patch.object(NativeCompile, "call", compile_for_long)):
                goes.clear()
                self.fixture.append(RENDER_CPP, f"int compiled_{name.replace(' ', '_')} = 1;\n")
                self.build(BUILD_SLOT_HELD="1")
                self.assertEqual(goes, expected)

    def test_a_build_ends_at_once_when_it_is_outdated_and_the_next_one_goes_on(self):
        call, done = NativeCompile.call, self.fixture.folder / "compiled-to-the-end"
        endless = f"import pathlib, time; time.sleep(60); pathlib.Path({str(done)!r}).touch()"

        def outdate(step, log, *command, **options):
            if command[:2] == ("cmake", "--build"):
                change()
                command = (sys.executable, "-c", endless)
            return call(step, log, *command, **options)

        for name, slot, change in (("an edit", {"BUILD_SLOT_HELD": "1"}, lambda: self.fixture.append(RENDER_CPP, "int edited = 1;\n")),
                                   ("a commit", {}, lambda: self.fixture.git("commit", "--allow-empty", "-q", "-m", "newer"))):
            with self.subTest(name):
                self.fixture.append(RENDER_CPP, f"int before_{name[-4:]} = 1;\n")
                with mock.patch.object(NativeCompile, "call", outdate), mock.patch("native_gate.steps.LOOK_EVERY", 0.05):
                    self.assertFalse(self.fixture.build(False, **slot))
                self.assertFalse(done.exists())
                self.build()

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
            self.assertFalse(self.fixture.build(final=True))
        self.assertTrue(self.capture.is_file())
        self.assertFalse(any(self.probes.store.glob("*.json")))

if __name__ == "__main__":
    unittest.main()

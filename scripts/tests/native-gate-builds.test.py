"""Check on a small branch that the native gate builds and tests the files it judges, whatever their times say."""

from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager
import json
import os
from pathlib import Path
import subprocess
import tempfile
from threading import Barrier
from types import SimpleNamespace
import unittest
from unittest import mock

from native_gate_fixture import FAULT, HERE, PLAIN, RENDER_CPP, ROOT, GateCase, without

from native_gate.configure_probes import CAPTURE, OVERRIDES, ProbeAnswers, seed_rows
from native_gate.native_steps import NativeCompile
from native_gate.steps import StepFailed

HEADER = "native/src/render/render.hpp"
DEV_BUILD = "native/out/build/macos-arm64-dev"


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
        cache = self.fixture.root / DEV_BUILD / "CMakeCache.txt"
        cache.write_text(cache.read_text() + "FLAGS:STRING=-DBY_HAND\n")
        self.build(final=True)
        self.assertNotIn("BY_HAND", cache.read_text())
        self.build(CXXFLAGS="-O0")
        self.assertTrue(self.configured())

    def test_final_configure_is_fresh_when_a_local_folder_enters_ci(self):
        self.fixture.rid = "linux-x64"
        self.addCleanup(setattr, self.fixture, "rid", "osx-arm64")
        self.build(final=True)
        self.build(final=True, GITHUB_ACTIONS="true")
        self.assertTrue(self.configured())

    def test_working_and_final_runs_share_the_objects_and_no_configure(self):
        self.fixture.append(RENDER_CPP, "int more = 1;\n")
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


class ConfigureProbes(unittest.TestCase):
    def setUp(self):
        self.root = Path(self.enterContext(tempfile.TemporaryDirectory(prefix="native-probes-"))).resolve()
        self.store = self.root / "store"
        self.probes = ProbeAnswers(self.store, "1" * 64)
        self.hook = ROOT / "scripts/native_gate/sdl_probes.cmake"

    def configure(self, case, sibling="", after="", observer="", *, source_file=None):
        source = self.root / case / "native"
        build = source.parent / "build"
        tests = source / "tests"
        sdl = source / "third_party/sdl3"
        tests.mkdir(parents=True)
        if source_file:
            (tests / source_file).touch()
        sdl.mkdir(parents=True)
        (source / "CMakeLists.txt").write_text(f"""cmake_minimum_required(VERSION 3.28)
project(Engine LANGUAGES NONE)
enable_testing()
set(SDL_HIDAPI_LIBUSB OFF)
add_subdirectory(tests)
{observer}
add_subdirectory(third_party/sdl3)
{after}
""", encoding="utf-8")
        (tests / "CMakeLists.txt").write_text(sibling, encoding="utf-8")
        (tests / "override.cmake").write_text('set(CMAKE_REQUIRED_INCLUDES "local-compat")', encoding="utf-8")
        (sdl / "CMakeLists.txt").write_text("""project(SDL3 LANGUAGES NONE)
if(CMAKE_USER_MAKE_RULES_OVERRIDE_OBJC)
    include("${CMAKE_USER_MAKE_RULES_OVERRIDE_OBJC}")
elseif(CMAKE_USER_MAKE_RULES_OVERRIDE)
    include("${CMAKE_USER_MAKE_RULES_OVERRIDE}")
endif()
if(NOT DEFINED HAVE_X)
    file(WRITE "${CMAKE_BINARY_DIR}/probe-ran" "")
    if(DEFINED ENV{CPATH} OR CMAKE_REQUIRED_INCLUDES)
        set(HAVE_X "" CACHE INTERNAL "Have include example.h")
    else()
        set(HAVE_X "1" CACHE INTERNAL "Have include example.h")
    endif()
endif()
file(WRITE "${CMAKE_BINARY_DIR}/header" "${HAVE_X}")
file(WRITE "${CMAKE_BINARY_DIR}/variant" "${read_by_sdl}")
""", encoding="utf-8")
        env = {name: value for name, value in os.environ.items() if not OVERRIDES.fullmatch(name)}
        env.update(self.probes.environment())
        result = subprocess.run(["cmake", "-S", str(source), "-B", str(build), f"-DCMAKE_PROJECT_SDL3_INCLUDE={self.hook}"],
                                capture_output=True, text=True, env=env)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.probes.publish(build)
        return build

    def test_later_cache_write_cannot_replace_the_saved_probe(self):
        late = 'set_property(CACHE HAVE_X PROPERTY VALUE "")'
        producer = self.configure("producer", after=late)
        self.assertIn("HAVE_X:INTERNAL=\n", (producer / "CMakeCache.txt").read_text())
        consumer = self.configure("consumer")
        self.assertEqual((consumer / "header").read_text(), "1")
        self.assertFalse((consumer / "probe-ran").exists())

    def test_sibling_source_and_test_names_share_until_one_changes_a_probe_input(self):
        listing = """add_custom_target(sibling SOURCES {source})
add_test(NAME {test} COMMAND unused)
if(TEST overrides_probe)
    set(HAVE_X OFF CACHE BOOL "Use the fallback")
endif()
"""
        self.configure("producer", listing.format(source="old.cpp", test="old_test"), source_file="old.cpp")
        unchanged = self.configure("renamed", listing.format(source="new.cpp", test="new_test"), source_file="new.cpp")
        self.assertEqual((unchanged / "header").read_text(), "1")
        self.assertFalse((unchanged / "probe-ran").exists())
        changed = self.configure("override", listing.format(source="new.cpp", test="overrides_probe"), source_file="new.cpp")
        self.assertEqual((changed / "header").read_text(), "OFF")

    def test_a_variable_of_our_listings_counts_only_when_sdl_or_cmake_can_read_it(self):
        self.configure("producer", observer='set(own_sources "a.cpp")')
        for case, listing, runs in (("changed", 'set(own_sources "a.cpp;b.cpp")', False), ("added", "set(own_options -x)", False),
                                    ("sdl", "set(read_by_sdl 1)", True), ("cmake", "set(CMAKE_C_STANDARD 11)", True)):
            with self.subTest(case):
                self.assertEqual(runs, (self.configure(case, observer=listing) / "probe-ran").exists())

    def test_an_environment_override_set_by_a_listing_skips_load_and_save(self):
        listing = 'set(ENV{CPATH} "${CMAKE_CURRENT_SOURCE_DIR}")'
        source = self.configure("unseeded", listing)
        self.assertEqual((source / "header").read_text(), "")
        self.assertFalse(any(self.store.glob("*.json")))
        self.configure("producer")
        consumer = self.configure("overridden", listing)
        self.assertEqual((consumer / "header").read_text(), "")
        self.assertTrue((consumer / "probe-ran").exists())

    def test_earlier_code_cannot_observe_the_seed(self):
        earlier = """if(DEFINED HAVE_X)
    file(WRITE "${CMAKE_BINARY_DIR}/early-observed" "")
endif()"""
        producer = self.configure("producer", observer=earlier)
        consumer = self.configure("consumer", observer=earlier)
        self.assertFalse((producer / "early-observed").exists())
        self.assertFalse((consumer / "early-observed").exists())
        self.assertEqual((consumer / "header").read_text(), "1")
        self.assertFalse((consumer / "probe-ran").exists())

    def test_probe_search_path_overrides_skip_sharing(self):
        self.configure("producer")
        consumer = self.configure("required-include",
                                  observer='set(SDL_CHECK_REQUIRED_INCLUDES "${CMAKE_SOURCE_DIR}/extra")')
        self.assertTrue((consumer / "probe-ran").exists())
        self.assertFalse((consumer / CAPTURE).exists())
        consumer = self.configure("compiler-flag", observer='set(CMAKE_C_FLAGS "-include compatibility.h")')
        self.assertTrue((consumer / "probe-ran").exists())
        self.assertFalse((consumer / CAPTURE).exists())

    def test_a_visible_library_target_disables_sharing(self):
        self.configure("producer")
        for target in ("m", "dl", "iconv", "asan"):
            with self.subTest(target=target):
                consumer = self.configure(target, observer=f"add_library({target} INTERFACE IMPORTED)")
                self.assertTrue((consumer / "probe-ran").exists())
                self.assertFalse((consumer / CAPTURE).exists())

    def test_a_make_rules_override_disables_sharing(self):
        for name in ("CMAKE_USER_MAKE_RULES_OVERRIDE", "CMAKE_USER_MAKE_RULES_OVERRIDE_OBJC"):
            with self.subTest(name=name):
                configure = self.configure(name, observer=f'set({name} "${{CMAKE_SOURCE_DIR}}/tests/override.cmake")')
                self.assertEqual((configure / "header").read_text(), "")
                self.assertFalse((configure / CAPTURE).exists())

    def test_libusb_must_be_explicitly_off(self):
        for case, observer in (("enabled", "set(SDL_HIDAPI_LIBUSB ON)"), ("undefined", "unset(SDL_HIDAPI_LIBUSB)")):
            with self.subTest(case=case):
                build = self.configure(case, observer=observer)
                self.assertTrue((build / "probe-ran").exists())
                self.assertFalse((build / CAPTURE).exists())

    def test_a_damaged_record_is_a_miss_and_a_hit_does_not_republish(self):
        self.configure("producer")
        record, = self.store.glob("*.json")
        original = record.read_bytes()
        future = 2_000_000_000_000_000_000
        os.utime(record, ns=(future, future))
        self.assertFalse((self.configure("hit") / "probe-ran").exists())
        self.assertEqual(record.stat().st_mtime_ns, future)
        data = json.loads(original)
        data["answers"]["HAVE_X"][0] = ""
        record.write_text(json.dumps(data), encoding="utf-8")
        self.assertTrue((self.configure("wrong-digest") / "probe-ran").exists())
        record.write_bytes(original[:len(original) // 2])
        self.assertTrue((self.configure("truncated") / "probe-ran").exists())

    def test_local_eligibility_refuses_overrides_and_unprefixed_commands(self):
        checkout = self.root / "checkout"
        source = checkout / "native"
        source.mkdir(parents=True)
        (source / "CMakePresets.json").write_bytes((ROOT / "native/CMakePresets.json").read_bytes())
        for path in ("third_party/jolt/Build/CMakeLists.txt", "third_party/jolt/Jolt/Jolt.cmake"):
            listing = source / path
            listing.parent.mkdir(parents=True, exist_ok=True)
            listing.touch()
        hook = checkout / "scripts/native_gate/sdl_probes.cmake"
        hook.parent.mkdir(parents=True)
        hook.write_bytes(self.hook.read_bytes())
        tree = SimpleNamespace(files={})
        gate = SimpleNamespace(root=checkout, domains=["platform"], preset="macos-arm64", ci=False, is_mac=True,
                               tools=None, tree=tree)
        with (mock.patch.dict(os.environ, {"PATH": "/usr/bin"}, clear=True),
              mock.patch("native_gate.configure_probes.apple_toolchain", return_value={"sdk": "/sdk", "version": "21"}) as toolchain):
            plain = ProbeAnswers.for_gate(gate)
            self.assertIsNotNone(plain)
            toolchain.return_value = {"sdk": "/sdk", "version": "22"}
            self.assertNotEqual(ProbeAnswers.for_gate(gate).context, plain.context)
            gate.ci = True
            self.assertIsNone(ProbeAnswers.for_gate(gate))
            gate.ci = False
            with mock.patch.dict(os.environ, {"CFLAGS": "-g"}):
                self.assertIsNone(ProbeAnswers.for_gate(gate))
            listing = source / "CMakeLists.txt"
            listing.write_text("function(add_gpu_case)\nendfunction()\nfunction(add_gpu_suite)\nendfunction()\n")
            self.assertIsNotNone(ProbeAnswers.for_gate(gate))
            listing.write_text("FuNcTiOn ( check_include_file )\nendfunction()\n")
            self.assertIsNone(ProbeAnswers.for_gate(gate))
            listing.write_text('set(CMAKE_PROJECT_SDL3_INCLUDE "SdlOptions.cmake" CACHE FILEPATH "SDL options")\n')
            self.assertIsNone(ProbeAnswers.for_gate(gate))

    def test_two_different_writers_leave_one_complete_record(self):
        key = "9" * 64
        first = 'HAVE_X\t1\tHave include example.h\nHAVE_Y\t\tTest HAVE_Y\n'
        second = 'HAVE_X\t\tHave include example.h\nHAVE_Y\t1\tTest HAVE_Y\n'
        folders = [self.root / "first", self.root / "second"]
        for folder, record in zip(folders, (first, second), strict=True):
            folder.mkdir()
            (folder / CAPTURE).write_text(key + "\n" + record)
        ready = Barrier(2)

        def publish(folder):
            ready.wait()
            self.probes.publish(folder)

        with ThreadPoolExecutor(max_workers=2) as threads:
            tuple(threads.map(publish, folders))
        self.assertTrue(seed_rows(self.store, key))
        entry, = self.store.glob("*.json")
        self.assertIn(json.loads(entry.read_bytes())["answers"], (
            {"HAVE_X": ["1", "Have include example.h"], "HAVE_Y": ["", "Test HAVE_Y"]},
            {"HAVE_X": ["", "Have include example.h"], "HAVE_Y": ["1", "Test HAVE_Y"]},
        ))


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

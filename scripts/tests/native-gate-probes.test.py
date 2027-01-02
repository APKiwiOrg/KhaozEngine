"""Check with CMake itself which answers of SDL's configure probes the native gate shares between worktrees."""

from concurrent.futures import ThreadPoolExecutor
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
from threading import Barrier
from types import SimpleNamespace
import unittest
from unittest import mock

ROOT = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(ROOT / "scripts")]
from native_gate import compiler_answers
from native_gate.compiler_answers import THREADS, WORKS, CompilerAnswers
from native_gate.configure_probes import CAPTURE, OVERRIDES, ProbeAnswers, apple_toolchain, seed_rows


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
        env = {name: value for name, value in {**env, **self.probes.environment()}.items() if value is not None}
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

    def test_agents_with_another_language_share_the_answers(self):
        names = ("LANG", "LC_ALL", "LC_CTYPE", "LC_MESSAGES")
        for number, values in enumerate(({"LANG": "C.UTF-8"}, {name: "C.UTF-8" for name in names}, {"LC_ALL": "de_DE.UTF-8"}, {})):
            with self.subTest(values), mock.patch.dict(os.environ, values):
                for name in set(names) - values.keys():
                    os.environ.pop(name, None)
                self.assertEqual(number == 0, (self.configure(f"language-{number}") / "probe-ran").exists())

    def test_another_compiler_sdk_or_macos_build_counts_and_a_restart_does_not(self):
        system, developer = self.root / "usr/bin", self.root / "Xcode.app/Contents/Developer"
        sdk, compilers, build = developer / "SDKs/MacOSX.sdk", developer / "Toolchains/usr/bin", self.root / "build"
        for folder in (system, sdk, compilers):
            folder.mkdir(parents=True)
        (sdk / "SDKSettings.json").write_text('{"Version": "27.3"}')
        build.write_text("26D60\n")
        scripts = {"xcode-select": f"echo {developer}", "sw_vers": f"read build < {build}; echo $build",
                   "xcrun": f'case "$*" in *--find*) echo {compilers}/clang;; *) echo {sdk};; esac'}
        for path in (*(system / name for name in ("cc", "c++", "clang", "clang++", "cmake", "ninja", "git", *scripts)),
                     *(compilers / name for name in ("clang", "ld", "ar"))):
            path.write_text(f"#!/bin/sh\n{scripts.get(path.name, '')}\n")
            path.chmod(0o755)

        def another_compiler():
            clang = compilers / "clang"
            times, size = clang.stat(), clang.stat().st_size
            (compilers / "new").write_text("x" * size)
            (compilers / "new").replace(clang)
            os.utime(clang, ns=(times.st_atime_ns, times.st_mtime_ns))

        def restarted(path, **options):
            fields = os.stat(path, **options)
            return os.stat_result([*fields[:2], fields.st_dev + 4, *fields[3:]],
                                  {name: getattr(fields, name) for name in ("st_mtime_ns", "st_ctime_ns")})

        tools = SimpleNamespace(describe=lambda *command: "the same version")
        with (mock.patch.dict(os.environ, {"PATH": str(system)}), mock.patch("native_gate.configure_probes.SYSTEM", system),
              mock.patch("native_gate.configure_probes.LOCAL_OVERLAYS", ())):
            before = apple_toolchain(tools)
            self.assertIsNotNone(before)
            with mock.patch.object(Path, "stat", restarted):
                self.assertEqual(apple_toolchain(tools), before)
            for name, change in (("compiler", another_compiler), ("macOS build", lambda: build.write_text("26D61\n")),
                                 ("SDK", lambda: (sdk / "SDKSettings.json").write_text('{"Version": "27.4"}'))):
                with self.subTest(name):
                    change()
                    after = apple_toolchain(tools)
                    self.assertNotEqual(after, before)
                    before = after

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
            with mock.patch.dict(os.environ, {"LANG": "de_DE.UTF-8", "LC_CTYPE": "C"}):
                self.assertEqual(ProbeAnswers.for_gate(gate).context, plain.context)
            with mock.patch.dict(os.environ, {"SOURCE_DATE_EPOCH": "1"}):
                self.assertNotEqual(ProbeAnswers.for_gate(gate).context, plain.context)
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

class CompilerDetection(unittest.TestCase):
    """What CMake found out about the compilers goes to the next configure, and never a no."""

    def setUp(self):
        self.root = Path(self.enterContext(tempfile.TemporaryDirectory()))
        self.enterContext(mock.patch.dict(os.environ, {"XDG_CACHE_HOME": str(self.root / "cache")}))
        self.which = self.enterContext(mock.patch.object(compiler_answers.shutil, "which", return_value=None))

    def answers(self, toolchain="one"):
        return CompilerAnswers(toolchain, "presets", ["gpu"], self.root)

    def publish(self, threads="1", **changed):
        """Keep what a configure left, and return what the next one gets."""
        folder = self.root / f"build-{len(list(self.root.iterdir()))}"
        made = folder / "CMakeFiles/4.5.2"
        made.mkdir(parents=True)
        files = {language: "".join(f"set(CMAKE_{language}_{answer})\n" for answer in WORKS) for language in ("C", "CXX")} | changed
        for language, text in files.items():
            (made / f"CMake{language}Compiler.cmake").write_text(text)
        (made / "CMakeSystem.cmake").write_text("set(CMAKE_SYSTEM_LOADED 1)\n")
        (folder / "CMakeCache.txt").write_text(f"//Test\n{THREADS}:INTERNAL={threads}\n//Path\nCMAKE_OBJCOPY:FILEPATH=CMAKE_OBJCOPY-NOTFOUND\n")
        self.answers().publish(folder)
        return self.loaded()

    def loaded(self, answers=None):
        folder = self.root / "next"
        options = (answers or self.answers()).load(folder)
        return bool(options), sorted(path.name for path in folder.glob("CMakeFiles/4.5.2/*"))

    def test_a_detection_with_a_no_or_a_path_of_the_checkout_is_not_kept(self):
        broken = "set(CMAKE_CXX_COMPILER_WORKS TRUE)\nset(CMAKE_CXX_ABI_COMPILED FALSE)\nset(CMAKE_CXX_COMPILER_ID_RUN 1)\n"
        works = broken.replace("FALSE", "TRUE")
        for case in ({"threads": ""}, {"CXX": broken}, {"CXX": f"{works}# {self.root}/native\n"}):
            self.assertEqual(self.publish(**case), (False, []), case)
        self.assertEqual(self.publish(), (True, ["CMakeCCompiler.cmake", "CMakeCXXCompiler.cmake", "CMakeSystem.cmake"]))

    def test_another_compiler_sdk_or_cmake_and_a_damaged_record_find_out_anew(self):
        self.publish()
        self.assertFalse(self.answers("two").load(self.root / "other"))
        record = self.answers().record
        record.write_text(record.read_text().replace("COMPILER_ID_RUN 1", "COMPILER_ID_RUN 2"))
        self.assertFalse(self.answers().load(self.root / "other"))

    def test_a_cache_folder_that_takes_no_file_is_no_reason_to_fail(self):
        (self.root / "cache").write_text("")
        self.assertFalse(self.publish()[0])

    def test_a_tool_that_turned_up_since_is_found_out_anew(self):
        self.assertTrue(self.publish()[0])
        self.which.side_effect = lambda name: "/opt/objcopy" if name == "llvm-objcopy" else None
        self.assertFalse(self.answers().load(self.root / "other"))

    @unittest.skipUnless(sys.platform == "darwin", "The gate keeps the answers of Apple's compilers")
    def test_cmake_has_the_same_cache_with_the_kept_answers(self):
        source = self.root / "source"
        source.mkdir()
        (source / "CMakeLists.txt").write_text("cmake_minimum_required(VERSION 3.28)\nproject(one LANGUAGES C CXX OBJC OBJCXX)\n"
                                               "find_package(Threads REQUIRED)\n")
        answers = CompilerAnswers("one", "presets", ["gpu"], source)

        def cache(name, *options):
            folder = self.root / name
            subprocess.run(["cmake", "-S", source, "-B", folder, "-G", "Ninja", *options], check=True, capture_output=True)
            return (folder / "CMakeCache.txt").read_text().replace(str(folder), "")

        found = cache("found")
        answers.publish(self.root / "found")
        kept = answers.load(self.root / "kept")
        self.assertTrue(kept)
        self.assertEqual(cache("kept", *kept), found)


if __name__ == "__main__":
    unittest.main()

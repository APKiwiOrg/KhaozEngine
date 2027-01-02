"""Exercise committed-input, build receipt and exact part assembly contracts."""

from contextlib import redirect_stdout
import hashlib
import io
import json
import ntpath
import os
from pathlib import Path, PureWindowsPath
import platform
import re
import runpy
import shutil
import subprocess
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest import mock

from compile_commands import unlaunch_compile_commands
from native_source import GROUND_CORPUS_SETS, NATIVE, pack_source_identity
from native_build_recipe import needs_pinned_llvm, read_recipe
from native_macos_toolchain import MacToolchain
from native_notices import MissingVendorNotice, render_notices
from native_object_cache import TARGET_NAMESPACE
from native_stage import LIBRARIES, StageRefusal, validate, write_inventory
from native_sub_builds import POSE_PASSES, WORLDMATH
from ninja_qualification import COMPILE_EVIDENCE, shipping_compile_commands, shipping_notice_inputs
from qualified_build import verify_build
from test_native_pack import fixture, shipping_domains
from test_sanitized_build import recipe_ccache

MERGE = runpy.run_path(str(Path(__file__).with_name("check-stage.py")))["merge"]
BUILD = runpy.run_path(str(Path(__file__).with_name("build-qualified.py")))["build_qualified"]
LIST_OBJECTS = runpy.run_path(str(Path(__file__).with_name("list-shipping-objects.py")))["shipping_objects"]


def git(root, *args):
    return subprocess.run(["git", "-C", str(root), "-c", "user.name=Fixture", "-c", "user.email=fixture@example.test",
                    "-c", "core.hooksPath=/dev/null", "-c", "commit.gpgSign=false", *args],
                   stdout=subprocess.PIPE, stderr=subprocess.PIPE, check=True).stdout


def native_project(root, above_floor=False):
    native = root / "native"
    native.mkdir()
    macos = platform.system() == "Darwin"
    arm64 = platform.machine() in ("aarch64", "arm64")
    rid = "osx-arm64" if macos else ("linux-arm64" if arm64 else "linux-x64")
    baseline = "-march=armv8-a" if arm64 else "-march=x86-64"
    higher = "-march=armv8.2-a" if arm64 else "-march=native"
    cache = {"CMAKE_EXPORT_COMPILE_COMMANDS": True}
    if macos:
        cache.update(CMAKE_OSX_ARCHITECTURES="arm64", CMAKE_OSX_DEPLOYMENT_TARGET="15.0")
    (native / "CMakePresets.json").write_text(json.dumps({
        "version": 8, "configurePresets": [
            {"name": "fixture", "generator": "Ninja", "cacheVariables": cache},
            {"name": "fixture-dev", "inherits": "fixture",
             "cacheVariables": {"KHAOZ_NATIVE_PRECOMPILED_HEADERS": True}},
        ],
    }))
    cmake = f"""cmake_minimum_required(VERSION 3.28)
project(qualification_fixture LANGUAGES C)
set(KHAOZ_NATIVE_DOMAINS "" CACHE STRING "fixture domains")
set(CMAKE_POSITION_INDEPENDENT_CODE ON)
add_compile_options({baseline})
add_library(vendor STATIC third_party/fixture/vendor.c)
set_property(TARGET vendor PROPERTY EXPORT_COMPILE_COMMANDS OFF)
add_library(khaoz_native SHARED core.c)
target_link_libraries(khaoz_native PRIVATE vendor)
target_include_directories(khaoz_native SYSTEM PRIVATE third_party/fixture_header)
"""
    if above_floor:
        cmake += f"target_compile_options(vendor PRIVATE {higher})\n"
    (native / "CMakeLists.txt").write_text(cmake)
    for component in ("fixture", "fixture_header"):
        (native / "third_party" / component).mkdir(parents=True)
    (native / "third_party/fixture/vendor.c").write_text("int vendor(void) { return 5; }\n")
    (native / "third_party/fixture_header/vendor.h").write_text("int vendor(void);\n")
    (native / "core.c").write_text("#include <vendor.h>\nint core(void) { return vendor(); }\n")
    git(root, "init", "-q")
    git(root, "add", "native")
    git(root, "commit", "-qm", "qualified fixture")
    return native, rid


def split_fixture_parts(stage, entries, parts):
    for rid, entry in entries.items():
        part = parts / f"khaoz-native-stage-{rid}"
        for folder in ("lib", "symbols"):
            shutil.copytree(stage / folder / rid, part / folder / rid)
        (part / "inventory.json").write_text(json.dumps({rid: entry}))


class StageQualificationTests(unittest.TestCase):
    def test_pack_ignores_managed_build_outputs_and_refuses_stray_native_inputs(self):
        with tempfile.TemporaryDirectory() as temp:
            native, _ = native_project(Path(temp))
            managed = native / "tools" / "smoke"
            managed.mkdir(parents=True)
            (managed / "Smoke.csproj").write_text("<Project />\n")
            git(native.parent, "add", "native/tools/smoke/Smoke.csproj")
            git(native.parent, "commit", "-qm", "managed smoke project")
            original = pack_source_identity(native)

            for folder in ("bin", "obj"):
                output = managed / folder / "Release"
                output.mkdir(parents=True)
                (output / "Smoke.dll").touch()
            self.assertEqual(pack_source_identity(native), original)

            stray = native / "tools" / "smoke-other" / "bin"
            stray.mkdir(parents=True)
            (stray / "untracked.c").touch()
            with self.assertRaises(ValueError):
                pack_source_identity(native)

    def test_requires_clean_native_inputs_and_allows_managed_only_changes(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            native = root / "native"
            native.mkdir()
            implementation = native / "source.c"
            implementation.write_text("int value = 1;\n")
            git(root, "init", "-q")
            git(root, "add", "native/source.c")
            git(root, "commit", "-qm", "native inputs")
            original = pack_source_identity(native)
            (root / "Adapter.cs").write_text("class Adapter {}\n")
            self.assertEqual(pack_source_identity(native), original)
            git(root, "add", "Adapter.cs")
            git(root, "commit", "-qm", "managed-only change")
            same_inputs = pack_source_identity(native)
            self.assertEqual(same_inputs["native_inputs"], original["native_inputs"])
            self.assertNotEqual(same_inputs["commit"], original["commit"])
            implementation.write_text("int value = 2;\n")
            with self.assertRaises(ValueError):
                pack_source_identity(native)
            git(root, "add", "native/source.c")
            with self.assertRaises(ValueError):
                pack_source_identity(native)
            git(root, "restore", "--source=HEAD", "--staged", "--worktree", "native/source.c")
            self.assertEqual(pack_source_identity(native), same_inputs)
            (native / "untracked.h").touch()
            with self.assertRaises(ValueError):
                pack_source_identity(native)

    def test_pack_refuses_an_assume_unchanged_native_edit(self):
        with tempfile.TemporaryDirectory() as temp:
            native, _ = native_project(Path(temp))
            root = native.parent
            original = pack_source_identity(native)
            git(root, "update-index", "--assume-unchanged", "native/core.c")
            self.assertEqual(pack_source_identity(native), original)
            (native / "core.c").write_text("#error edited working tree\n")
            self.assertEqual(git(root, "status", "--porcelain", "--", "native"), b"")
            with self.assertRaises(ValueError):
                pack_source_identity(native)

    def test_snapshot_qualifies_committed_sources_even_with_a_working_tree_edit(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            native, rid = native_project(root)
            corpus = root / GROUND_CORPUS_SETS / "ground.kenc"
            corpus.parent.mkdir(parents=True)
            corpus.write_bytes(b"committed corpus")
            git(root, "add", GROUND_CORPUS_SETS)
            git(root, "commit", "-qm", "ground corpus fixture")
            source = pack_source_identity(native)
            corpus.write_bytes(b"edited corpus")
            (native / "core.c").write_text("#error edited working tree\n")
            build = root / "build"
            BUILD(rid, "fixture", build, [], native)
            self.assertTrue((build / LIBRARIES[rid]).is_file())
            self.assertEqual((build / "source" / corpus.relative_to(root)).read_bytes(), b"committed corpus")
            receipt = verify_build(build, rid, [], source)
            self.assertEqual(receipt["source"]["native_inputs"], source["native_inputs"])
            commands = json.loads((build / COMPILE_EVIDENCE).read_text())
            self.assertEqual({Path(command["file"]).name for command in commands}, {"core.c", "vendor.c"})
            self.assertTrue(all((build.resolve() / "source/native") in Path(command["file"]).parents
                                for command in commands))

    def test_a_failed_build_shows_the_errors_of_every_source(self):
        with tempfile.TemporaryDirectory() as temp, tempfile.TemporaryFile() as output:
            native, rid = native_project(Path(temp))
            for source in ("core.c", "third_party/fixture/vendor.c"):
                (native / source).write_text(f"#error {Path(source).stem} is broken\n")
            git(temp, "commit", "-qam", "two errors")
            shown = os.dup(1)
            os.dup2(output.fileno(), 1)
            try:
                with mock.patch.dict(os.environ, CMAKE_BUILD_PARALLEL_LEVEL="1"), self.assertRaises(subprocess.CalledProcessError):
                    BUILD(rid, "fixture", Path(temp) / "build", [], native)
            finally:
                os.dup2(shown, 1)
                os.close(shown)
            output.seek(0)
            errors = output.read().decode()
            for name in ("core", "vendor"):
                self.assertIn(f"{name} is broken", errors)

    def test_the_test_programs_change_neither_the_library_nor_the_list_of_its_objects(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            native, rid = native_project(root)
            with (native / "CMakeLists.txt").open("a") as project:
                project.write("add_executable(fixture_tests check.c)\n")
            (native / "check.c").write_text("int main(void) { return 0; }\n")
            git(root, "add", "native")
            git(root, "commit", "-qm", "test program")
            BUILD(rid, "fixture", root / "all", [], native)
            BUILD(rid, "fixture", root / "library", [], native, library_only=True)
            self.assertTrue((root / "all/fixture_tests").is_file())
            self.assertFalse((root / "library/fixture_tests").exists())
            libraries = [(root / name / LIBRARIES[rid]).read_bytes() for name in ("all", "library")]
            self.assertEqual(*libraries)
            verify_build(root / "library", rid, [], pack_source_identity(native))

            lists = []
            for name in ("all", "library"):
                build = root / name
                subprocess.run([sys.executable, "-B", Path(__file__).with_name("list-shipping-objects.py"), build,
                                root / f"{name}.txt"], check=True, capture_output=True)
                lists.append((root / f"{name}.txt").read_text())
                self.assertEqual(lists[-1], "".join(
                    f"{hashlib.sha256((build / path).read_bytes()).hexdigest()}  {path}\n" for path in sorted(
                        found.relative_to(build).as_posix() for found in build.rglob("*.o") if found.name != "check.c.o")))
            self.assertEqual(*lists)

    def test_refuses_a_linked_vendor_hidden_from_the_cmake_database(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            native, rid = native_project(root, above_floor=True)
            build = root / "build"
            with self.assertRaises(ValueError):
                BUILD(rid, "fixture", build, [], native)
            cmake_entries = json.loads((build / "compile_commands.json").read_text())
            self.assertEqual({Path(entry["file"]).name for entry in cmake_entries}, {"core.c"})
            self.assertFalse((build / LIBRARIES[rid]).exists())

    def test_shipping_closure_qualifies_only_pinned_wayland_generation(self):
        with tempfile.TemporaryDirectory() as temp:
            build = Path(temp)
            source = build / "source/native"
            protocols = source / "third_party/sdl3/wayland-protocols"
            protocols.mkdir(parents=True)
            (protocols / "demo.xml").write_text('<entry name="old" value="9" deprecated-since="2"\n  frozen="true"/>\n')
            (source / "unreviewed.xml").touch()
            (source / "core.c").write_text("int core(void) { return 5; }\n")
            cmake = """cmake_minimum_required(VERSION 3.28)
project(wayland_qualification_fixture LANGUAGES C)
set(WAYLAND_SCANNER /usr/bin/wayland-scanner CACHE FILEPATH "")
set(build_dir "${CMAKE_BINARY_DIR}/src/platform/sdl")
set(protocol_dir "${build_dir}/wayland-generated-protocols")
set(header "${protocol_dir}/demo-client-protocol.h")
set(code "${protocol_dir}/demo-protocol.c")
include("ADAPTATION")
khaoz_sdl_copy_protocol("${CMAKE_CURRENT_SOURCE_DIR}/third_party/sdl3/wayland-protocols/demo.xml"
    "${build_dir}/wayland-protocols/demo.xml")
file(APPEND "${build_dir}/wayland-protocols/demo.xml" "EDIT")
set(xml "XML_INPUT")
add_custom_command(OUTPUT "${header}"
    WORKING_DIRECTORY "${build_dir}"
    COMMAND "${WAYLAND_SCANNER}" STRICT client-header "${xml}" "${header}" VERBATIM)
add_custom_command(OUTPUT "${code}" DEPENDS "${header}"
    WORKING_DIRECTORY "${build_dir}"
    COMMAND "${WAYLAND_SCANNER}" STRICT CODE_MODE "${xml}" "${code}" EXTRA_COMMAND VERBATIM)
add_library(khaoz_native SHARED core.c "${code}")
"""
            cmake = cmake.replace("ADAPTATION", (NATIVE / "src/platform/linux-sdl-configure.cmake").as_posix())
            copies = "${build_dir}/wayland-protocols"
            vendored = "${CMAKE_CURRENT_SOURCE_DIR}/third_party/sdl3/wayland-protocols"
            for xml, strict, edit, extra, accepted in [
                (f"{copies}/demo.xml", "--strict", "", "", True),
                (f"{copies}/demo.xml", "", "", "", False),
                (f"{copies}/demo.xml", "--strict", "<!-- edited -->", "", False),
                (f"{vendored}/demo.xml", "--strict", "", "", False),
                ("${CMAKE_CURRENT_SOURCE_DIR}/unreviewed.xml", "--strict", "", "", False),
                (f"{copies}/demo.xml", "--strict", "", "COMMAND echo extra", False),
            ]:
                with self.subTest(xml=xml, strict=strict, edit=edit, extra=extra):
                    config = (cmake.replace("XML_INPUT", xml).replace("STRICT", strict).replace("EDIT", edit)
                              .replace("CODE_MODE", "private-code"))
                    (source / "CMakeLists.txt").write_text(config.replace("EXTRA_COMMAND", extra))
                    subprocess.run(["cmake", "-S", str(source), "-B", str(build), "-G", "Ninja"],
                                   capture_output=True, check=True)
                    if accepted:
                        commands = shipping_compile_commands(build)
                        self.assertEqual({Path(command["file"]).name for command in commands},
                                         {"core.c", "demo-protocol.c"})
                    else:
                        with self.assertRaisesRegex(ValueError, "Unexpected command"):
                            shipping_compile_commands(build)

    def test_qualification_captures_the_sources_and_headers_of_each_clang_cl_sub_build(self):
        with tempfile.TemporaryDirectory(prefix="sub build qualification ") as temp:
            build = Path(temp).resolve()
            source = build / "source/native"
            projects = {WORLDMATH: source / "third_party/core-math", POSE_PASSES: source / "src/render/animation"}
            for sub_build, directory in projects.items():
                directory.mkdir(parents=True)
                name = Path(sub_build.sources).name if "*" not in sub_build.sources else "vendor.c"
                (directory / "header.h").write_text(f"#define {sub_build.target}_VALUE 3\n")
                (directory / name).write_text(f'#include "header.h"\nint {sub_build.target}_value(void) '
                                              f'{{ return {sub_build.target}_VALUE; }}\n')
                (directory / "CMakeLists.txt").write_text(f"""cmake_minimum_required(VERSION 3.28)
project(fixture LANGUAGES C)
set_source_files_properties({name} PROPERTIES LANGUAGE C)
add_library({sub_build.target} STATIC {name})
set_target_properties({sub_build.target} PROPERTIES POSITION_INDEPENDENT_CODE ON PREFIX "" SUFFIX ".lib")
""")
            (source / "core.c").write_text("int khaoz_core_math_value(void); int khaoz_pose_passes_value(void);\n"
                                           "int core(void) { return khaoz_core_math_value() + khaoz_pose_passes_value(); }\n")
            (source / "CMakeLists.txt").write_text(f"""cmake_minimum_required(VERSION 3.28)
project(sub_build_fixture LANGUAGES C)
include("{(NATIVE / 'cmake/ClangClSubBuild.cmake').as_posix()}")
add_library(khaoz_native_objects OBJECT core.c)
set_target_properties(khaoz_native_objects PROPERTIES POSITION_INDEPENDENT_CODE ON)
add_library(khaoz_native SHARED)
target_link_libraries(khaoz_native PRIVATE khaoz_native_objects)
khaoz_import_sub_build({WORLDMATH.directory} {WORLDMATH.target})
khaoz_import_sub_build({POSE_PASSES.directory} {POSE_PASSES.target})
target_link_libraries(khaoz_native_objects INTERFACE {WORLDMATH.target} {POSE_PASSES.target})
""")
            for sub_build, directory in projects.items():
                subprocess.run(["cmake", "-S", str(directory), "-B", str(build / sub_build.directory), "-G", "Ninja"],
                               capture_output=True, check=True)
            subprocess.run(["cmake", "-S", str(source), "-B", str(build), "-G", "Ninja"],
                           capture_output=True, check=True)
            commands = shipping_compile_commands(build, sub_builds=tuple(projects))
            self.assertEqual({Path(entry["file"]).name for entry in commands},
                             {"core.c", "vendor.c", "pose_passes_fma.cpp"})
            subprocess.run(["cmake", "--build", str(build), "--target", "khaoz_native"],
                           capture_output=True, check=True)
            self.assertEqual(shipping_notice_inputs(build, source, commands),
                             ["third_party/core-math/header.h", "third_party/core-math/vendor.c"])
            stray = source / "stray"
            stray.mkdir()
            (stray / "stray.c").write_text("int stray_value(void) { return 1; }\n")
            (stray / "CMakeLists.txt").write_text("""cmake_minimum_required(VERSION 3.28)
project(fixture LANGUAGES C)
add_library(stray STATIC stray.c)
set_target_properties(stray PROPERTIES POSITION_INDEPENDENT_CODE ON PREFIX "" SUFFIX ".lib")
""")
            with (source / "CMakeLists.txt").open("a") as project:
                project.write("khaoz_import_sub_build(stray-sub-build stray)\n"
                              "target_link_libraries(khaoz_native_objects INTERFACE stray)\n")
            for folder, project in (("stray-sub-build", stray), (".", source)):
                subprocess.run(["cmake", "-S", str(project), "-B", str(build / folder), "-G", "Ninja"],
                               capture_output=True, check=True)
            with self.assertRaises(ValueError):
                shipping_compile_commands(build, sub_builds=tuple(projects))

    def test_the_sdl_report_looks_up_a_header_once_however_many_objects_read_it(self):
        report = runpy.run_path(str(Path(__file__).with_name("report-sdl-build.py")))["main"]
        vendor = NATIVE / "third_party/sdl3"
        with tempfile.TemporaryDirectory() as temp:
            build = Path(temp).resolve()
            (build / "compile_commands.json").write_text(json.dumps(
                [{"directory": str(vendor), "file": "src/SDL.c"}]))
            headers = [vendor / "include/SDL3/SDL.h", vendor / "src/../include/SDL3/SDL_video.h", vendor / "src/SDL.c",
                       build / "generated.h"]
            seen = []
            for objects in (1, 3):
                log = "".join(f"{number}.o: #deps 4, deps mtime 1 (VALID)\n" + "".join(f"    {path}\n" for path in headers)
                              + "\n" for number in range(objects))
                printed = io.StringIO()
                with (mock.patch.dict(report.__globals__, ninja_tool=lambda *_: log.encode()),
                      mock.patch("sys.argv", ["report", str(build)]), redirect_stdout(printed),
                      mock.patch.object(Path, "resolve", autospec=True, side_effect=Path.resolve) as resolve):
                    report()
                seen.append((printed.getvalue(), resolve.call_count))
        self.assertEqual(seen[0], seen[1])
        self.assertEqual(seen[0][0].partition("SDL included vendor files\n")[2].splitlines(),
                         ["include/SDL3/SDL.h", "include/SDL3/SDL_video.h"])

    def test_a_build_with_render_alone_carries_the_core_math_notice(self):
        entries = {"win-x64": {"notice_inputs": ["third_party/core-math/src/binary32/sin/sinf.c"]}}
        self.assertIn(b"third_party/core-math/LICENSE", render_notices(NATIVE, {"gpu", "render"}, entries))

    def test_a_build_with_precompiled_headers_is_never_qualified(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            native, rid = native_project(root)
            with self.assertRaises(ValueError):
                BUILD(rid, "fixture-dev", root / "dev", [], native)
            self.assertFalse((root / "dev/qualified-build.json").exists())
            BUILD(rid, "fixture", root / "build", [], native)
            receipt = json.loads((root / "build/qualified-build.json").read_text())
            self.assertEqual(receipt["preset"], "fixture")
            self.assertEqual(receipt["reused_objects"], 0)

    def test_receipt_binds_the_database_and_the_built_library(self):
        with tempfile.TemporaryDirectory() as temp:
            build = Path(temp)
            rid = "linux-x64"
            source = {"commit": "a" * 40, "tree": "b" * 40, "native_inputs": "c" * 40}
            database = build / COMPILE_EVIDENCE
            library = build / LIBRARIES[rid]
            database.write_bytes(b"audited database")
            library.write_bytes(b"qualified library")
            receipt = {"rid": rid, "source": source, "domains": [], "reused_objects": 2,
                       "compile_database_sha256": hashlib.sha256(database.read_bytes()).hexdigest(),
                       "build_library_sha256": hashlib.sha256(library.read_bytes()).hexdigest()}
            (build / "qualified-build.json").write_text(json.dumps(receipt))
            self.assertEqual(verify_build(build, rid, [], source), receipt)
            for path in (database, library):
                with self.subTest(path=path):
                    original = path.read_bytes()
                    path.write_bytes(b"changed")
                    with self.assertRaises(ValueError):
                        verify_build(build, rid, [], source)
                    path.write_bytes(original)

    @unittest.skipIf(platform.system() == "Windows", "Fixture uses a POSIX toolchain")
    def test_qualified_build_counts_reused_objects_and_compile_all_never_uses_them(self):
        ccache = recipe_ccache(self)
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            native, rid = native_project(root)
            (native / "scripts").mkdir()
            shutil.copy2(NATIVE / "scripts/preprocess-gcc-for-cache.py", native / "scripts")
            (native / "ci").mkdir()
            recipe = json.loads((NATIVE / "ci/build-recipe.json").read_text())
            (native / "ci/build-recipe.json").write_text(json.dumps(recipe))
            if rid == "osx-arm64":
                with (native / "CMakeLists.txt").open("a") as cmake:
                    cmake.write("enable_language(CXX OBJC OBJCXX)\n"
                                "target_sources(khaoz_native PRIVATE cxx.cpp objc.m objcxx.mm)\n")
                for source in ("cxx.cpp", "objc.m", "objcxx.mm"):
                    (native / source).write_text(f"int {Path(source).stem}_value(void) {{ return 1; }}\n")
            git(root, "add", "native")
            git(root, "commit", "-qm", "Install cache inputs")
            build = root / "build"
            objects = root / "objects"
            filled_objects = root / "filled-objects"

            def compile_fixture(cache, *, compile_all=False):
                BUILD(rid, "fixture", build, [], native, objects=cache, compile_all=compile_all, ccache=ccache)
                receipt = json.loads((build / "qualified-build.json").read_text())
                objects = {name: hashlib.sha256(path.read_bytes()).hexdigest()
                           for name, path in LIST_OBJECTS(build.resolve()).items()}
                shutil.rmtree(build)
                return receipt, objects

            cold, cold_objects = compile_fixture(objects)
            self.assertEqual(cold["reused_objects"], 0)
            warm, warm_objects = compile_fixture(objects)
            expected = 5 if rid == "osx-arm64" else 2
            self.assertEqual(warm["reused_objects"], expected)
            self.assertEqual(warm_objects, cold_objects)
            fresh, fresh_objects = compile_fixture(filled_objects, compile_all=True)
            self.assertEqual(fresh["reused_objects"], 0)
            self.assertEqual(fresh_objects, cold_objects)
            self.assertEqual([receipt["cache_misses"] for receipt in (cold, warm, fresh)], [expected, 0, expected])
            if rid != "osx-arm64":
                self.assertEqual(warm["build_library_sha256"], cold["build_library_sha256"])
                self.assertEqual(fresh["build_library_sha256"], cold["build_library_sha256"])
            self.assertEqual(compile_fixture(objects, compile_all=True)[0]["reused_objects"], 0)
            entry = next((path for path in filled_objects.rglob("*") if path.is_file() and
                          re.fullmatch(r"[0-9a-f]{40}", "".join(path.relative_to(filled_objects).parts))), None)
            self.assertIsNotNone(entry, "Compile-all must store a ccache object in the empty cache")
            header = subprocess.check_output([ccache, "--inspect", entry], text=True).splitlines()
            self.assertIn("Compression level: 9", header)
            reused_after_fill, reused_objects = compile_fixture(filled_objects)
            self.assertEqual(reused_after_fill["reused_objects"], expected)
            self.assertEqual(reused_objects, fresh_objects)
            if rid != "osx-arm64":
                self.assertEqual(reused_after_fill["build_library_sha256"], fresh["build_library_sha256"])

            wrapper = root / "unreadable-stats" / "ccache"
            wrapper.parent.mkdir()
            wrapper.write_text(f'#!/bin/sh\n[ "$1" != "--print-log-stats" ] || exit 1\nexec "{ccache}" "$@"\n')
            wrapper.chmod(0o755)
            with self.assertRaises(subprocess.CalledProcessError):
                BUILD(rid, "fixture", build, [], native, objects=objects, ccache=wrapper)
            self.assertFalse((build / "qualified-build.json").exists())

    @unittest.skipIf(platform.system() == "Windows", "Fixture uses a POSIX toolchain")
    def test_a_windows_build_reuses_objects_of_the_same_compiler_only(self):
        ccache = recipe_ccache(self)
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp).resolve()
            native, rid = native_project(root)
            for name in ("scripts/preprocess-cl-for-cache.py", "ci/build-recipe.json"):
                (native / name).parent.mkdir(exist_ok=True)
                shutil.copy2(NATIVE / name, native / name)
            git(root, "add", "native")
            git(root, "commit", "-qm", "Install cache inputs")
            toolchains = [root / name for name in ("toolchain", "other")]
            for folder in toolchains:
                folder.mkdir()
                for part in ("cl.exe", "c2.dll"):
                    (folder / part).write_text(f'#!/bin/sh\nexec "{shutil.which("cc") or shutil.which("gcc")}" "$@"\n')
                    (folder / part).chmod(0o755)
            compiler, other = (folder / "cl.exe" for folder in toolchains)

            def compiled(driver=compiler, **options):
                build = root / "build"
                # The host's own flags and library name stand in.
                with (mock.patch.dict(os.environ, CC=str(driver), PATH=f"{compiler.parent}{os.pathsep}{os.environ['PATH']}"),
                      mock.patch.dict(BUILD.__globals__, audit_target_flags=lambda *_, **__: {}),
                      mock.patch.dict(LIBRARIES, {"win-x64": LIBRARIES[rid]})):
                    try:
                        BUILD("win-x64", "fixture", build, [], native, objects=root / "objects", ccache=ccache, **options)
                        receipt = json.loads((build / "qualified-build.json").read_text())
                    finally:
                        shutil.rmtree(build)
                return receipt["reused_objects"], receipt["cache_misses"]

            self.assertEqual((0, 2), compiled(compile_all=True))
            self.assertEqual((2, 0), compiled())
            # cl.exe stays the same when only the optimizer behind it changes.
            with compiler.with_name("c2.dll").open("a") as optimizer:
                optimizer.write("# serviced\n")
            self.assertEqual((0, 2), compiled())
            with self.assertRaises(ValueError):
                compiled(other)

    def test_macos_fingerprint_changes_with_the_xcode_compiler_or_sdk(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            clang, cxx, sdk = (root / name for name in ("clang", "clang++", "MacOSX.sdk"))
            sdk.mkdir()
            settings = sdk / "SDKSettings.json"
            for file in (clang, cxx, settings):
                file.write_bytes(b"baseline")
            replies = {
                ("--show-sdk-path",): sdk, ("--show-sdk-build-version",): "fixture-build",
                ("--find", "clang"): clang, ("--find", "clang++"): cxx,
            }

            def probe(command, **_):
                options = command[3:] if command[1:3] == ["--sdk", "macosx"] else command[1:]
                return str(replies[tuple(options)]) if command[0] == "xcrun" else "Apple clang fixture"

            with mock.patch("native_macos_toolchain.subprocess.check_output", side_effect=probe):
                toolchain = MacToolchain()
                original = toolchain.record["digest"]
                self.assertEqual(MacToolchain().record["digest"], original)
                for file in (clang, cxx, settings):
                    with self.subTest(file=file.name):
                        file.write_bytes(b"changed!")
                        self.assertNotEqual(MacToolchain().record["digest"], original)
                        file.write_bytes(b"baseline")
                with mock.patch.dict(os.environ, SDKROOT=str(sdk)):
                    self.assertEqual(MacToolchain(require_sdk=True).record["digest"], original)
                with mock.patch.dict(os.environ, SDKROOT=str(root / "Other.sdk")), self.assertRaises(ValueError):
                    MacToolchain(require_sdk=True)
                with mock.patch("native_object_cache.verify_version"), mock.patch.dict(os.environ, CCC_OVERRIDE_OPTIONS="fixture"):
                    cache_type = runpy.run_path(str(NATIVE / "scripts/build-qualified.py"))["QualifiedObjectCache"]
                    cache = cache_type(root / "build", NATIVE, "osx-arm64", root / "objects", ccache=root / "ccache",
                                       compile_all=False, mac_toolchain=toolchain)
                    self.assertEqual("string:" + original, cache.environment["CCACHE_COMPILERCHECK"])
                    self.assertNotIn("CCC_OVERRIDE_OPTIONS", cache.environment)
                toolchain.verify_compilers(f"CMAKE_C_COMPILER:FILEPATH={clang}\nCMAKE_OBJCXX_COMPILER:FILEPATH=/usr/bin/c++")
                with self.assertRaises(ValueError):
                    toolchain.verify_compilers(f"CMAKE_CXX_COMPILER:FILEPATH={root / 'OtherXcode/clang++'}")

    @unittest.skipIf(platform.system() == "Windows", "Fixture uses a POSIX toolchain")
    def test_a_mac_build_drops_driver_overrides_and_refuses_a_compiler_outside_its_cache_key(self):
        class Toolchain(MacToolchain):
            def __init__(self, **_):
                self.drivers = (Path("/usr/bin/clang"), Path("/usr/bin/clang++"))
                self.record = {"digest": "a" * 64}

        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp).resolve()
            native, rid = native_project(root)
            (native / "ci").mkdir()
            shutil.copy2(NATIVE / "ci/build-recipe.json", native / "ci")
            git(root, "add", "native")
            git(root, "commit", "-qm", "Add the recipe")
            compiler, ccache, log = (root / name for name in ("clang", "ccache", "compiles"))
            compiler.write_text(f'#!/bin/sh\necho "${{CCC_OVERRIDE_OPTIONS-none}} $*" >> "{log}"\n'
                                f'exec "{shutil.which("cc") or shutil.which("gcc")}" "$@"\n')
            version = read_recipe()["shipping"]["osx-arm64"]["build_tools"]["ccache"]["version"]
            ccache.write_text(f'#!/bin/sh\n[ "$1" != --version ] || {{ echo "ccache version {version}"; exit; }}\nexec "$@"\n')
            for program in (compiler, ccache):
                program.chmod(0o755)
            # The host's own flags and library name stand in, so Linux runs this too.
            with (mock.patch.dict(os.environ, CC=str(compiler), CCC_OVERRIDE_OPTIONS="#", GITHUB_STEP_SUMMARY=""),
                  mock.patch.dict(BUILD.__globals__, MacToolchain=Toolchain, audit_target_flags=lambda *_, **__: {}),
                  mock.patch.dict(LIBRARIES, {"osx-arm64": LIBRARIES[rid]})):
                with self.assertRaises(ValueError):
                    BUILD("osx-arm64", "fixture", root / "cached", [], native, objects=root / "objects", ccache=ccache)
                self.assertNotIn("vendor.c", log.read_text())
                BUILD("osx-arm64", "fixture", root / "clean", [], native)
            compiled = [line.split()[0] for line in log.read_text().splitlines() if "vendor.c" in line]
            self.assertEqual(["none"], compiled)

    def test_qualified_receipt_requires_a_nonnegative_integer_reuse_count(self):
        with tempfile.TemporaryDirectory() as temp:
            build = Path(temp)
            rid = "linux-x64"
            source = {"commit": "a" * 40, "tree": "b" * 40, "native_inputs": "c" * 40}
            digest = hashlib.sha256(b"").hexdigest()
            (build / COMPILE_EVIDENCE).touch()
            (build / LIBRARIES[rid]).touch()
            receipt = {"rid": rid, "source": source, "domains": [],
                       "compile_database_sha256": digest, "build_library_sha256": digest}
            path = build / "qualified-build.json"
            for count in ({}, {"reused_objects": -1}, {"reused_objects": True}, {"reused_objects": "0"}):
                with self.subTest(count=count):
                    path.write_text(json.dumps({**receipt, **count}))
                    with self.assertRaises(ValueError):
                        verify_build(build, rid, [], source)

    def test_stage_inventory_rejects_invalid_reuse_counts(self):
        with tempfile.TemporaryDirectory() as temp:
            stage = Path(temp)
            domains = shipping_domains()
            entries = fixture(stage, domains=domains)
            rid = "linux-x64"
            parts = stage / "parts"
            split_fixture_parts(stage, entries, parts)
            part = parts / f"khaoz-native-stage-{rid}"
            self.assertEqual(validate(part, domains, {rid}, entries[rid]["source"]), {rid: entries[rid]})
            for count in (-1, True, "0", None):
                with self.subTest(count=count):
                    entries[rid]["reused_objects"] = count
                    write_inventory(part, {rid: entries[rid]})
                    with self.assertRaises(ValueError):
                        validate(part, domains, {rid}, entries[rid]["source"])

    @unittest.skipIf(platform.system() == "Windows", "Fixture uses a POSIX compiler driver")
    def test_shipping_compile_audit_refuses_a_different_launcher(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            native, _ = native_project(root)
            build = root / "build"
            ccache = root / "ccache"
            ccache.touch()
            configure = ["cmake", "--preset", "fixture", "-B", str(build)]
            for launcher in (ccache, root / "other" / "ccache", None):
                if launcher:
                    launcher.parent.mkdir(exist_ok=True)
                    launcher.touch()
                subprocess.run([*configure, f"-DCMAKE_C_COMPILER_LAUNCHER={launcher or ''}"],
                               cwd=native, check=True, capture_output=True)
                if launcher == ccache:
                    entries = shipping_compile_commands(build, launcher=ccache, require_launcher=True)
                    self.assertEqual({Path(entry["file"]).name for entry in entries}, {"core.c", "vendor.c"})
                    self.assertTrue(all(str(launcher) not in entry.get("arguments", entry.get("command"))
                                        for entry in entries))
                else:
                    with self.assertRaises(ValueError):
                        shipping_compile_commands(build, launcher=ccache, require_launcher=True)

    def test_a_windows_compile_names_everything_that_its_object_records_to_the_cache(self):
        folder, launcher = "D:/work/build", "D:/tools/ccache.exe"
        cl = "C:/Program Files/VC/bin/HostX64/x64/cl.exe"
        setting = f"{launcher};{TARGET_NAMESPACE}"
        command = (r'D:\tools\ccache.exe namespace=D:/work/build/src/CMakeFiles/core.dir "C:\Program Files\VC\bin\HostX64\x64\cl.exe" '
                   r"/nologo /Z7 /Fosrc\CMakeFiles\core.dir\a.cpp.obj /Fdsrc\CMakeFiles\core.dir\ /FS -c D:\work\a.cpp")
        with tempfile.TemporaryDirectory() as temp:
            build = Path(temp)
            (build / "CMakeCache.txt").write_text(f"CMAKE_CXX_COMPILER:FILEPATH={cl}\n"
                                                  f"CMAKE_CXX_COMPILER_LAUNCHER:STRING={setting}\n")

            def plain(text, allowed=setting):
                entry = {"directory": folder, "file": "a.cpp", "output": r"src\CMakeFiles\core.dir\a.cpp.obj", "command": text}
                with mock.patch.multiple("compile_commands", os=SimpleNamespace(name="nt", path=ntpath), Path=PureWindowsPath):
                    entry, = unlaunch_compile_commands(build, [entry], launcher=allowed)
                return entry["arguments"]

            self.assertEqual([cl.replace("/", "\\"), "/nologo"], plain(command)[:2])
            plain(command.replace("core.dir\\ /FS", r"core.dir\core.pdb /FS"))
            plain(command.replace("/FS", r"/MP /FS /Yusrc\pch.hpp"))
            without_database = re.sub(r"/Fd\S+ ", "", command)
            plain(without_database)
            for reason, text in (("another target", without_database.replace("CMakeFiles/core.dir", "CMakeFiles/core.di")),
                                 ("no target", re.sub(r"namespace=\S+ ", "", command)),
                                 ("a shared program database", command.replace(r"/Fdsrc\CMakeFiles\core.dir", "/Fdsrc")),
                                 ("an option ccache leaves out", command.replace("/FS", "/MP /FS"))):
                with self.subTest(reason=reason), self.assertRaises(ValueError):
                    plain(text)
            with self.assertRaises(ValueError):
                plain(command, launcher)

    def test_assembles_exactly_four_parts_before_copying(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            stage = root / "fixture"
            domains = shipping_domains()
            entries = fixture(stage, domains=domains)
            source = entries["linux-x64"]["source"]
            parts = root / "parts"
            split_fixture_parts(stage, entries, parts)
            assembled = root / "assembled"
            MERGE(parts, assembled, domains, source)
            self.assertEqual(json.loads((assembled / "inventory.json").read_text()), entries)
            self.assertTrue((assembled / "THIRD-PARTY-NOTICES.txt").is_file())
            missing = parts / "khaoz-native-stage-linux-arm64"
            for fault, missing_names, extra_names in (
                ("partial", [missing.name], []),
                ("extra", [], ["khaoz-native-stage-linux-extra"]),
            ):
                with self.subTest(fault=fault), tempfile.TemporaryDirectory(dir=root) as temp_case:
                    case = Path(temp_case)
                    case_parts = case / "parts"
                    shutil.copytree(parts, case_parts)
                    if missing_names:
                        shutil.rmtree(case_parts / missing.name)
                    for name in extra_names:
                        (case_parts / name).mkdir()
                    refused = case / "refused"
                    with self.assertRaises(StageRefusal) as refusal:
                        MERGE(case_parts, refused, domains, source)
                    self.assertEqual(refusal.exception.reason, "KHAOZ_STAGE_PART_SET")
                    self.assertEqual(refusal.exception.identifiers, {"missing": missing_names, "extra": extra_names})
                    self.assertFalse(refused.exists())

    def test_windows_core_math_builds_reject_missing_or_mismatched_llvm_provenance(self):
        recipe = json.loads((NATIVE / "ci/build-recipe.json").read_text(encoding="utf-8"))
        llvm = recipe["shipping"]["win-x64"]["build_tools"]["clang-cl"]
        for domains in (["worlddata"], ["gpu", "render"]):
            with self.subTest(domains=domains), tempfile.TemporaryDirectory() as temp:
                stage = Path(temp) / "stage"
                entries = fixture(stage, domains=domains)
                entry = entries["win-x64"]
                for rid in entries.keys() - {"win-x64"}:
                    shutil.rmtree(stage / "lib" / rid)
                    shutil.rmtree(stage / "symbols" / rid)
                write_inventory(stage, {"win-x64": entry})
                validate(stage, domains, {"win-x64"}, entry["source"])
                for evidence in (None, {"version": "0.0.0", "archive_sha256": llvm["sha256"]},
                                 {"version": llvm["version"], "archive_sha256": "0" * 64}):
                    if evidence is None:
                        entry["toolchain"].pop("worldmath_llvm", None)
                    else:
                        entry["toolchain"]["worldmath_llvm"] = evidence
                    write_inventory(stage, {"win-x64": entry})
                    with self.subTest(evidence=evidence), self.assertRaises(StageRefusal) as mismatch:
                        validate(stage, domains, {"win-x64"}, entry["source"])
                    self.assertEqual(mismatch.exception.reason, "KHAOZ_STAGE_BUILD_RECIPE")

    def test_only_windows_builds_that_link_core_math_need_the_pinned_llvm(self):
        for rid, domains, needed in (
            ("win-x64", ["gpu", "render"], True),
            ("win-x64", ["worlddata"], True),
            ("win-x64", ["gpu", "physics"], False),
            ("linux-x64", ["gpu", "render", "worlddata"], False),
        ):
            with self.subTest(rid=rid, domains=domains):
                self.assertEqual(needs_pinned_llvm(rid, domains), needed)

    def test_metal_header_input_requires_the_osx_arm64_notice(self):
        with tempfile.TemporaryDirectory() as temp:
            native = Path(temp)
            shutil.copyfile(NATIVE / "areas.txt", native / "areas.txt")
            shutil.copytree(NATIVE / "notices", native / "notices")
            vendor = native / "third_party/metal-cpp"
            vendor.mkdir(parents=True)
            shutil.copyfile(NATIVE / "third_party/metal-cpp/LICENSE.txt", vendor / "LICENSE.txt")
            rid = "osx-arm64"
            entries = {rid: {"notice_inputs": ["third_party/metal-cpp/Metal/MTLDevice.hpp"]}}
            self.assertIn(b"[osx-arm64] third_party/metal-cpp/LICENSE.txt", render_notices(native, {"gpu"}, entries))

            manifest = native / "notices/gpu.json"
            data = json.loads(manifest.read_text())
            del data["metal-cpp"]
            manifest.write_text(json.dumps(data))
            with self.assertRaises(MissingVendorNotice) as failure:
                render_notices(native, {"gpu"}, entries)
            self.assertEqual((failure.exception.rid, failure.exception.component), (rid, "metal-cpp"))

    def test_selected_domain_notices_follow_qualified_components_per_rid(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            native, rid = native_project(root)
            header = native / "include/khaoz/khaoz_abi_version.h"
            header.parent.mkdir(parents=True)
            shutil.copyfile(NATIVE / "include/khaoz/khaoz_abi_version.h", header)
            (native / "ci").mkdir()
            shutil.copyfile(NATIVE / "ci/build-recipe.json", native / "ci/build-recipe.json")
            (native / "areas.txt").write_text("core core\nfixture fixture\n")
            notices = native / "notices"
            notices.mkdir()
            manifest = {
                "fixture": {"all": ["notices/fixture.txt"]},
                "fixture_header": {rid: ["notices/header.txt"]},
                "fixture/generated": {rid: ["notices/generated.txt"]},
                "unused_vendor": {"all": ["notices/unused.txt"]},
            }
            manifest_file = notices / "fixture.json"
            manifest_file.write_text(json.dumps(manifest))
            (notices / "required-groups.json").write_text(json.dumps({
                "fixture/generated": ["build/generated/bundled.c"],
            }))
            (notices / "fixture.txt").write_text("Fixture source notice\n")
            (notices / "header.txt").write_text("Fixture header notice\n")
            (notices / "generated.txt").write_text("Fixture bundled notice\n")
            (notices / "unused.txt").write_text("Unused vendor notice\n")
            with (native / "CMakeLists.txt").open("a") as cmake:
                cmake.write(
                    'file(WRITE "${CMAKE_CURRENT_BINARY_DIR}/generated/bundled.c" "int bundled(void) { return 0; }")\n'
                    'target_sources(khaoz_native PRIVATE "${CMAKE_CURRENT_BINARY_DIR}/generated/bundled.c")\n'
                )
            git(root, "add", "native")
            git(root, "commit", "-qm", "fixture notice inputs")
            source = pack_source_identity(native)
            build = root / "build"
            BUILD(rid, "fixture", build, ["fixture"], native)
            receipt = verify_build(build, rid, ["fixture"], source)

            stage = root / "fixture"
            entries = fixture(stage, domains=["fixture"])
            parts = root / "parts"
            for entry in entries.values():
                entry["source"] = source
            entries[rid]["notice_inputs"] = receipt["notice_inputs"]
            split_fixture_parts(stage, entries, parts)

            assembled = root / "assembled"
            MERGE(parts, assembled, ["fixture"], source, native=native)
            document = (assembled / "THIRD-PARTY-NOTICES.txt").read_text()
            self.assertIn(f"[{rid}] notices/fixture.txt\nFixture source notice\n", document)
            self.assertIn(f"[{rid}] notices/header.txt\nFixture header notice\n", document)
            self.assertIn(f"[{rid}] notices/generated.txt\nFixture bundled notice\n", document)
            self.assertNotIn("Unused vendor notice", document)

            omitted = root / "omitted"
            manifest["fixture/generated"] = {"linux-arm64": ["notices/generated.txt"]}
            manifest_file.write_text(json.dumps(manifest))
            with self.assertRaises(MissingVendorNotice) as failure:
                MERGE(parts, omitted, ["fixture"], source, native=native)
            self.assertEqual((failure.exception.rid, failure.exception.component), (rid, "fixture/generated"))
            self.assertFalse(omitted.exists())
            manifest["fixture/generated"] = {rid: ["notices/generated.txt"]}
            manifest_file.write_text(json.dumps(manifest))

            wrong_rid = "linux-arm64"
            entries[wrong_rid]["notice_inputs"] = ["third_party/fixture_header/vendor.h"]
            inventory = parts / f"khaoz-native-stage-{wrong_rid}" / "inventory.json"
            inventory.write_text(json.dumps({wrong_rid: entries[wrong_rid]}))
            refused = root / "refused"
            with self.assertRaises(MissingVendorNotice) as failure:
                MERGE(parts, refused, ["fixture"], source, native=native)
            self.assertEqual((failure.exception.rid, failure.exception.component), (wrong_rid, "fixture_header"))
            self.assertFalse(refused.exists())


if __name__ == "__main__":
    unittest.main()

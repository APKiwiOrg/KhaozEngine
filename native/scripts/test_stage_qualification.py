"""Exercise committed-input, build receipt and exact part assembly contracts."""

import hashlib
import json
from pathlib import Path
import platform
import runpy
import shutil
import subprocess
import tempfile
import unittest

from native_source import pack_source_identity
from native_stage import LIBRARIES
from ninja_qualification import COMPILE_EVIDENCE, shipping_compile_commands
from qualified_build import verify_build
from test_native_pack import fixture

MERGE = runpy.run_path(str(Path(__file__).with_name("check-stage.py")))["merge"]
BUILD = runpy.run_path(str(Path(__file__).with_name("build-qualified.py")))["build_qualified"]


def git(root, *args):
    return subprocess.run(["git", "-C", str(root), "-c", "user.name=Fixture", "-c", "user.email=fixture@example.test",
                    "-c", "core.hooksPath=/dev/null", "-c", "commit.gpgSign=false", *args],
                   stdout=subprocess.PIPE, stderr=subprocess.PIPE, check=True).stdout


def native_project(root, above_floor=False):
    native = root / "native"
    native.mkdir()
    macos = platform.system() == "Darwin"
    rid = "osx-arm64" if macos else "linux-x64"
    baseline = "-march=armv8-a" if macos else "-march=x86-64"
    higher = "-march=armv8.2-a" if macos else "-march=native"
    cache = {"CMAKE_EXPORT_COMPILE_COMMANDS": True}
    if macos:
        cache.update(CMAKE_OSX_ARCHITECTURES="arm64", CMAKE_OSX_DEPLOYMENT_TARGET="15.0")
    (native / "CMakePresets.json").write_text(json.dumps({
        "version": 8, "configurePresets": [{"name": "fixture", "generator": "Ninja", "cacheVariables": cache}],
    }))
    cmake = f"""cmake_minimum_required(VERSION 3.28)
project(qualification_fixture LANGUAGES C)
set(KHAOZ_NATIVE_DOMAINS "" CACHE STRING "fixture domains")
set(CMAKE_POSITION_INDEPENDENT_CODE ON)
add_compile_options({baseline})
add_library(vendor STATIC vendor.c)
set_property(TARGET vendor PROPERTY EXPORT_COMPILE_COMMANDS OFF)
add_library(khaoz_native SHARED core.c)
target_link_libraries(khaoz_native PRIVATE vendor)
"""
    if above_floor:
        cmake += f"target_compile_options(vendor PRIVATE {higher})\n"
    (native / "CMakeLists.txt").write_text(cmake)
    (native / "vendor.c").write_text("int vendor(void) { return 5; }\n")
    (native / "core.c").write_text("int vendor(void);\nint core(void) { return vendor(); }\n")
    git(root, "init", "-q")
    git(root, "add", "native")
    git(root, "commit", "-qm", "qualified fixture")
    return native, rid


class StageQualificationTests(unittest.TestCase):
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
            source = pack_source_identity(native)
            (native / "core.c").write_text("#error edited working tree\n")
            build = root / "build"
            BUILD(rid, "fixture", build, [], native)
            self.assertTrue((build / LIBRARIES[rid]).is_file())
            receipt = verify_build(build, rid, [], source)
            self.assertEqual(receipt["source"]["native_inputs"], source["native_inputs"])
            commands = json.loads((build / COMPILE_EVIDENCE).read_text())
            self.assertEqual({Path(command["file"]).name for command in commands}, {"core.c", "vendor.c"})
            self.assertTrue(all((build.resolve() / "source/native") in Path(command["file"]).parents
                                for command in commands))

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
            (protocols / "demo.xml").touch()
            (source / "unreviewed.xml").touch()
            (source / "core.c").write_text("int core(void) { return 5; }\n")
            cmake = """cmake_minimum_required(VERSION 3.28)
project(wayland_qualification_fixture LANGUAGES C)
set(WAYLAND_SCANNER /usr/bin/wayland-scanner CACHE FILEPATH "")
set(build_dir "${CMAKE_BINARY_DIR}/src/platform/sdl")
set(protocol_dir "${build_dir}/wayland-generated-protocols")
set(header "${protocol_dir}/demo-client-protocol.h")
set(code "${protocol_dir}/demo-protocol.c")
set(xml "${CMAKE_CURRENT_SOURCE_DIR}/XML_INPUT")
add_custom_command(OUTPUT "${header}"
    WORKING_DIRECTORY "${build_dir}"
    COMMAND "${WAYLAND_SCANNER}" client-header "${xml}" "${header}" VERBATIM)
add_custom_command(OUTPUT "${code}" DEPENDS "${header}"
    WORKING_DIRECTORY "${build_dir}"
    COMMAND "${WAYLAND_SCANNER}" CODE_MODE "${xml}" "${code}" EXTRA_COMMAND VERBATIM)
add_library(khaoz_native SHARED core.c "${code}")
"""
            for xml, extra, accepted in [
                ("third_party/sdl3/wayland-protocols/demo.xml", "", True),
                ("unreviewed.xml", "", False),
                ("third_party/sdl3/wayland-protocols/demo.xml", "COMMAND echo extra", False),
            ]:
                with self.subTest(xml=xml, extra=extra):
                    config = cmake.replace("XML_INPUT", xml).replace("CODE_MODE", "private-code")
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

    def test_receipt_binds_the_database_and_the_built_library(self):
        with tempfile.TemporaryDirectory() as temp:
            build = Path(temp)
            rid = "linux-x64"
            source = {"commit": "a" * 40, "tree": "b" * 40, "native_inputs": "c" * 40}
            database = build / COMPILE_EVIDENCE
            library = build / LIBRARIES[rid]
            database.write_bytes(b"audited database")
            library.write_bytes(b"qualified library")
            receipt = {"rid": rid, "source": source, "domains": [],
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

    def test_assembles_four_parts_but_rejects_an_extra_part_before_copying(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            stage = root / "fixture"
            entries = fixture(stage)
            source = entries["linux-x64"]["source"]
            parts = root / "parts"
            for rid, entry in entries.items():
                part = parts / f"khaoz-native-stage-{rid}"
                for folder in ("lib", "symbols"):
                    shutil.copytree(stage / folder / rid, part / folder / rid)
                (part / "inventory.json").write_text(json.dumps({rid: entry}))
            assembled = root / "assembled"
            MERGE(parts, assembled, [], source)
            self.assertEqual(json.loads((assembled / "inventory.json").read_text()), entries)
            (parts / "khaoz-native-stage-linux-extra").mkdir()
            refused = root / "refused"
            with self.assertRaises(ValueError):
                MERGE(parts, refused, [], source)
            self.assertFalse(refused.exists())


if __name__ == "__main__":
    unittest.main()

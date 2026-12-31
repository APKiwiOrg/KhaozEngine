"""Exercise the build identity of checkpoints: its value, what changes it and what an edit runs."""

from pathlib import Path
import platform
import re
import shutil
import subprocess
import tempfile
import unittest

from native_source import NATIVE
from ninja_qualification import shipping_compile_commands

FOLDER = "src/physics/checkpoint"
RULES = ("CMakeLists.txt", "hash_inputs.cmake", "write_identity.cmake")
# Saved checkpoints hold such a value, so rules that give another one for the tree and the settings below lose them.
KNOWN = {"Debug": "e0224ddc0a768111d8c7a63a47d8e7658e3f3c3acc5094a8709b38b16aff998e",
         "Release": "70a4e89cbd5c49fff689c1eef223ece93a9eaf8664ec491a0d503a82fecf01ad"}
OBJECTS = """add_library(khaoz_native_physics_objects OBJECT)
set_target_properties(khaoz_native_physics_objects PROPERTIES LINKER_LANGUAGE CXX)
add_subdirectory("${CHECKPOINT}" src/physics/checkpoint)
"""
# The configure of a test sets what this one leaves open.
OPEN = "cmake_minimum_required(VERSION 3.28)\nproject(open_identity LANGUAGES NONE)\n" + OBJECTS
SETTINGS = """cmake_minimum_required(VERSION 3.28)
project(known_identity LANGUAGES NONE)
set(CMAKE_CXX_COMPILER "${CMAKE_CURRENT_SOURCE_DIR}/compiler")
set(CMAKE_CXX_COMPILER_ID Fixture)
set(CMAKE_CXX_COMPILER_VERSION 1.2.3)
set(CMAKE_CXX_COMPILER_TARGET arm64-fixture)
set(CMAKE_CXX_COMPILER_ARCHITECTURE_ID ARM64)
set(CMAKE_CXX_COMPILER_ARG1 " -driver")
set(CMAKE_SYSTEM_NAME FixtureSystem)
set(CMAKE_SYSTEM_PROCESSOR fixture64)
set(CMAKE_SYSROOT /fixture/sysroot)
set(CMAKE_CXX_FLAGS "-Wall -DTEXT=\\"a b\\"")
set(CMAKE_CXX_FLAGS_DEBUG -g)
set(CMAKE_CXX_FLAGS_RELEASE "-O3 -DNDEBUG")
set(CMAKE_OSX_ARCHITECTURES arm64)
set(CMAKE_OSX_DEPLOYMENT_TARGET 15.0)
set(CMAKE_OSX_SYSROOT /fixture/sdk)
add_library(Jolt INTERFACE)
set_target_properties(Jolt PROPERTIES COMPILE_DEFINITIONS "ONE;TWO=2" INTERFACE_COMPILE_OPTIONS "-a;$<$<CONFIG:Debug>:-b>")
""" + OBJECTS
# More files than one piece holds, names whose order depends on how they are compared, and line ends to leave alone.
KNOWN_TREE = {
    **{f"src/area/unit{index}.cpp": f"int unit{index};\n" for index in range(120)},
    "CMakeLists.txt": SETTINGS,
    "compiler": "fixture compiler\n",
    "cmake/Rules.cmake": "set(rule 1)\n",
    "include/khaoz_core.h": "#pragma once\n",
    "src/CMakeLists.txt": "\n",
    "src/a-b.hpp": "",
    "src/a.hpp": "one\r\ntwo\n",
    "src/a/b.hpp": "three\r\n",
    "src/a_b.hpp": "\ufeffvier \u00e4\n",
    "src/Z.hpp": "last line without an end",
    "src/abi/checkpoint_abi.cpp": "int abi;\n",
    "src/area/rules.cmake": "set(rule 2)\n",
    "third_party/jolt/Build/CMakeLists.txt": "project(Jolt)\n",
    "third_party/jolt/Jolt/Jolt.cmake": "set(rule 3)\n",
    "third_party/jolt/Jolt/Math/Vec3.cpp": "int vec3;\n",
    "third_party/jolt/Jolt/Math/Vec3.h": "#pragma once\n",
    "third_party/jolt/Jolt/Math/Vec3.inl": "// inline\n",
    # Not inputs.
    "src/notes.md": "text\n",
    "src/area/plain.c": "int plain;\n",
    "third_party/other/other.h": "#pragma once\n",
}
# The rules as they stand in a source tree of their own, whose library links one object that reads the identity.
LINKED = """cmake_minimum_required(VERSION 3.28)
project(linked_identity LANGUAGES CXX)
add_library(khaoz_native_physics_objects OBJECT)
set_target_properties(khaoz_native_physics_objects PROPERTIES POSITION_INDEPENDENT_CODE ON)
add_subdirectory(src/physics/checkpoint)
add_library(khaoz_native SHARED $<TARGET_OBJECTS:khaoz_native_physics_objects>)
"""
READER = """#include "checkpoint_build.hpp"
const char* khaoz_build() { return KHAOZ_CHECKPOINT_BUILD; }
"""


def run(*command):
    result = subprocess.run(list(map(str, command)), capture_output=True, text=True, encoding="utf-8")
    if result.returncode != 0:
        raise AssertionError(f"{command}: {result.stdout}{result.stderr}")
    return result.stdout


def write_tree(root, tree):
    for name, text in tree.items():
        path = root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(text.encode("utf-8"))


def write_linked_tree(source):
    names = ("checkpoint_topology", "trace_settings", "contact_solve_trace", "trace_retained")
    write_tree(source, {"CMakeLists.txt": LINKED, "src/abi/checkpoint_abi.cpp": "", "include/khaoz_core.h": "",
                        f"{FOLDER}/checkpoint.cpp": READER, **{f"{FOLDER}/{name}.cpp": "" for name in names}})
    for name in RULES:
        shutil.copy2(NATIVE / FOLDER / name, source / FOLDER)


class KnownBuild:
    """A build of the known tree. The rules stay outside it, where they are no input of the identity."""

    def __init__(self, folder, generator, *options, project=SETTINGS):
        self.source, self.build = folder / "source", folder / "build"
        write_tree(self.source, {**KNOWN_TREE, "CMakeLists.txt": project})
        run("cmake", "-S", self.source, "-B", self.build, "-G", generator,
            f"-DCHECKPOINT={(NATIVE / FOLDER).as_posix()}", *options)

    def identities(self):
        output = run("cmake", "--build", self.build, "--target", "khaoz_checkpoint_identity")
        self.hashed = len(re.findall(r"identity/\d+\.hashes", output))
        return {header.parent.name: re.fullmatch(r'#define KHAOZ_CHECKPOINT_BUILD "(.*)"\n', header.read_text())[1]
                for header in (self.build / FOLDER).glob("*/checkpoint_build.hpp")}


class CheckpointIdentity(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(prefix="ke-identity-")
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name).resolve()

    def test_a_known_tree_keeps_its_identity(self):
        for generator, option, configurations in (
                ("Ninja", "-DCMAKE_BUILD_TYPE=Release", ("Release",)),
                ("Ninja Multi-Config", "-DCMAKE_CONFIGURATION_TYPES=Debug;Release", ("Debug", "Release"))):
            with self.subTest(generator):
                self.assertEqual(KnownBuild(self.root / generator, generator, option).identities(),
                                 {name: KNOWN[name] for name in configurations})

    def test_an_edit_changes_the_identity_without_a_configure_and_reads_one_piece(self):
        known = KnownBuild(self.root, "Ninja", "-DCMAKE_BUILD_TYPE=Release")
        first = known.identities()
        manifest = known.build / "build.ninja"
        configured = manifest.stat().st_mtime_ns
        for name, pieces in (("src/area/unit7.cpp", 1), ("include/khaoz_core.h", 1), ("src/area/rules.cmake", 1),
                             ("third_party/jolt/Jolt/Math/Vec3.inl", 1), ("compiler", 0)):
            with self.subTest(name):
                (known.source / name).write_text("changed\n")
                self.assertNotEqual(known.identities(), first)
                self.assertEqual(known.hashed, pieces)
                write_tree(known.source, {name: KNOWN_TREE[name]})
                self.assertEqual(known.identities(), first)
        self.assertEqual(manifest.stat().st_mtime_ns, configured)

    def test_a_file_that_appears_moves_or_goes_changes_the_identity(self):
        known = KnownBuild(self.root, "Ninja", "-DCMAKE_BUILD_TYPE=Release")
        first, seen = known.identities(), []
        added, moved = known.source / "src/area/added.hpp", known.source / "src/area/moved.hpp"
        added.touch()
        seen.append(known.identities())
        added.rename(moved)
        seen.append(known.identities())
        moved.unlink()
        self.assertEqual(known.identities(), first)
        (known.source / "src/a_b.hpp").unlink()
        seen.append(known.identities())
        self.assertEqual(len({identity["Release"] for identity in [first, *seen]}), 4)

    def test_the_same_inputs_repeat_the_identity_and_flags_compiler_and_configuration_change_it(self):
        for variant in ("first", "second"):
            (self.root / variant).write_text(f"{variant} compiler\n")

        def identity(name, compiler="first", flags="", configuration="Release"):
            build = KnownBuild(self.root / name, "Ninja", f"-DCMAKE_CXX_COMPILER={(self.root / compiler).as_posix()}",
                               f"-DCMAKE_CXX_FLAGS={flags}", f"-DCMAKE_BUILD_TYPE={configuration}", project=OPEN)
            return build.identities()[configuration]

        first = identity("first-build")
        self.assertEqual(first, identity("second-build"))
        self.assertNotEqual(first, identity("different-flags", flags="-DCHANGED"))
        self.assertNotEqual(first, identity("different-compiler", compiler="second"))
        self.assertNotEqual(first, identity("different-configuration", configuration="Debug"))

    @unittest.skipIf(platform.system() == "Windows", "Fixture uses a POSIX toolchain")
    def test_only_the_checkpoint_source_compiles_again_after_an_edit_elsewhere(self):
        source, build = self.root / "source", self.root / "build"
        write_linked_tree(source)
        run("cmake", "-S", source, "-B", build, "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release")
        run("cmake", "--build", build)
        for text, compiled in (("// changed\n", {"checkpoint.cpp.o"}), ("// changed\n", set())):
            before = {path: path.stat().st_mtime_ns for path in build.rglob("*.o")}
            (source / "include/khaoz_core.h").write_text(text)
            run("cmake", "--build", build)
            self.assertEqual({path.name for path, time in before.items() if path.stat().st_mtime_ns != time}, compiled)

    @unittest.skipIf(platform.system() == "Windows", "Fixture uses a POSIX toolchain")
    def test_qualification_knows_each_command_by_its_text(self):
        build = self.root / "build"
        source = build / "source/native"
        write_linked_tree(source)
        rules = source / FOLDER / "CMakeLists.txt"
        text = rules.read_text()
        for old, new in (("", ""), ("DROOT=${PROJECT_SOURCE_DIR}", "DROOT=${PROJECT_SOURCE_DIR}/src"),
                         ("DPIECE=${piece}", "DPIECE=0${piece}"), ("DCOMPILER=${CMAKE_CXX_COMPILER}", "DCOMPILER=/bin/sh"),
                         ("DLAST_PIECE=${last_piece}", "DLAST_PIECE=9"), ("write_identity.cmake\"\n        DEPENDS",
                          "write_identity.cmake\" COMMAND echo extra\n        DEPENDS")):
            with self.subTest(new):
                self.assertIn(old, text)
                rules.write_text(text.replace(old, new) if old else text)
                run("cmake", "-S", source, "-B", build, "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release")
                if old:
                    with self.assertRaisesRegex(ValueError, "Unexpected command"):
                        shipping_compile_commands(build)
                else:
                    self.assertEqual(len(shipping_compile_commands(build)), 6)


if __name__ == "__main__":
    unittest.main()

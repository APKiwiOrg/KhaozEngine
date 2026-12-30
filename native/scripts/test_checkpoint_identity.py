"""Exercise the build identity of checkpoints: its value, what it covers and what an edit runs."""

from importlib import import_module
import os
from pathlib import Path
import platform
import re
import shutil
import subprocess
import tempfile
import unittest

from native_source import NATIVE
from ninja_qualification import compiler_dependencies, shipping_compile_commands

CHECK = import_module("check-checkpoint-reads").check_checkpoint_reads
FOLDER = "src/physics/checkpoint"
RULES = ("CMakeLists.txt", "write_identity.cmake")
# Saved checkpoints hold such a value, so rules that give another one for the tree and the settings below lose them.
KNOWN = {"Debug": "c3be57d684fd481f0d0eea89f801a69b466bf5af5e1c1bd4ddb7d6dab5db7488",
         "Release": "32071b56a73c435f0decbb0765ae5d8e70a7ce501366be7e6a7c8422b70116b7"}
TARGETS = """add_library(khaoz_native_core_objects OBJECT src/abi/last_error.cpp)
include(cmake/Rules.cmake)
add_subdirectory(src/physics)
add_subdirectory(src/map)
set_target_properties(khaoz_native_core_objects khaoz_native_physics_objects Jolt PROPERTIES LINKER_LANGUAGE CXX)
"""
PHYSICS = """add_library(khaoz_native_physics_objects OBJECT world.cpp)
target_include_directories(khaoz_native_physics_objects PRIVATE "${PROJECT_SOURCE_DIR}/include" "${PROJECT_SOURCE_DIR}/src")
set_property(SOURCE world.cpp PROPERTY COMPILE_OPTIONS "/FI${PROJECT_SOURCE_DIR}/src/common/forced.hpp")
add_library(Jolt OBJECT "${PROJECT_SOURCE_DIR}/third_party/jolt/Jolt/Body.cpp")
target_include_directories(Jolt PUBLIC "$<BUILD_INTERFACE:${PROJECT_SOURCE_DIR}/third_party/jolt>")
target_link_libraries(khaoz_native_physics_objects PRIVATE Jolt)
add_subdirectory("${CHECKPOINT}" checkpoint)
"""
# The configure of a test sets what this one leaves open.
OPEN = "cmake_minimum_required(VERSION 3.28)\nproject(open_identity LANGUAGES NONE)\n" + TARGETS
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
""" + TARGETS + """set_target_properties(Jolt PROPERTIES COMPILE_DEFINITIONS "ONE;TWO=2" INTERFACE_COMPILE_OPTIONS "-a;$<$<CONFIG:Debug>:-b>")
"""
# Names that sort differently by how they are compared, and text that a careless reader changes.
COVERED = {
    "CMakeLists.txt": SETTINGS,
    "cmake/Rules.cmake": 'include("${CMAKE_CURRENT_LIST_DIR}/more/Named.cmake")\n',
    "cmake/more/Named.cmake": "set(rule 1)\n",
    "include/khaoz/khaoz_core.h": "#pragma once\n",
    "src/abi/checkpoint_abi.cpp": "",
    "src/abi/last_error.cpp": '#include "last_error.hpp"\n',
    "src/abi/last_error.hpp": "",
    "src/common/deep-er.hpp": "last line without an end",
    "src/common/deep.hpp": "\ufeff// \u00e4 [x] ;\n#include <memory> // [\n#include \"../common/./deep-er.hpp\"\n",
    "src/common/forced.hpp": "#pragma once\n",
    "src/common/windows_only.hpp": "#pragma once\n",
    "src/physics/CMakeLists.txt": PHYSICS,
    "src/physics/world.cpp": '#include "world.hpp"\n#include <vector>\nint world;\n',
    "src/physics/world.hpp": '#pragma once\n#include <Jolt/Body.h>\n#ifdef _WIN32\n  #  include "common/windows_only.hpp"\n#endif\n'
                             "#include <khaoz/khaoz_core.h>\n",
    "third_party/jolt/Jolt/Body.cpp": "#include <Jolt/Body.h>\n#include <Jolt/Missing.h>\n",
    "third_party/jolt/Jolt/Body.h": '#pragma once\n#include "common/deep.hpp"\n#include "Body.inl"\n',
    "third_party/jolt/Jolt/Body.inl": "int body;\n",
}
ELSEWHERE = {
    "compiler": "fixture compiler\n",
    "cmake/Unused.cmake": "set(rule 2)\n",
    "src/common/unused.hpp": "#pragma once\n",
    "src/map/CMakeLists.txt": "if(LATE)\n    target_compile_options(khaoz_native_physics_objects PRIVATE ${LATE})\nendif()\n",
    "src/map/map.cpp": '#include "map.hpp"\nint map() { return 1; }\n',
    "src/map/map.hpp": "#pragma once\n",
}
DEEP = "src/common/deep.hpp"
# The rules in a source tree of their own, where a compiler reads the sources.
LINKED = """cmake_minimum_required(VERSION 3.28)
project(linked_identity LANGUAGES CXX)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)
add_library(khaoz_native_core_objects OBJECT src/abi/last_error.cpp)
add_library(khaoz_native_physics_objects OBJECT src/physics/world.cpp)
target_include_directories(khaoz_native_physics_objects PRIVATE "${PROJECT_SOURCE_DIR}/include" "${PROJECT_SOURCE_DIR}/src")
add_library(Jolt OBJECT third_party/jolt/Jolt/Body.cpp)
target_include_directories(Jolt PUBLIC third_party/jolt PRIVATE src)
target_link_libraries(khaoz_native_physics_objects PRIVATE Jolt)
add_subdirectory(src/physics/checkpoint)
add_library(khaoz_native SHARED src/map/map.cpp $<TARGET_OBJECTS:khaoz_native_core_objects>
    $<TARGET_OBJECTS:khaoz_native_physics_objects> $<TARGET_OBJECTS:Jolt>)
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


class KnownBuild:
    """A build of the known tree. The rules stay outside it, where they are no input of the identity."""

    def __init__(self, folder, generator, *options, project=SETTINGS):
        self.source, self.build = folder / "source", folder / "build"
        write_tree(self.source, {**COVERED, **ELSEWHERE, "CMakeLists.txt": project})
        self.command = ("cmake", "-S", self.source, "-B", self.build, "-G", generator,
                        f"-DCHECKPOINT={(NATIVE / FOLDER).as_posix()}", *options)
        self.configure()

    def configure(self):
        run(*self.command)

    def identities(self):
        self.ran = "checkpoint_build.hpp" in run("cmake", "--build", self.build, "--target", "khaoz_checkpoint_identity")
        return {header.parent.name: re.fullmatch(r'#define KHAOZ_CHECKPOINT_BUILD "(.*)"\n', header.read_text())[1]
                for header in (self.build / FOLDER).glob("*/checkpoint_build.hpp")}

    def covered(self):
        read = compiler_dependencies(self.build, {self.build / FOLDER / "Release/checkpoint_build.hpp"})
        return {path.relative_to(self.source).as_posix() for path in read}


class LinkedBuild:
    """A build that compiles and links the sources, laid out like a qualified one."""

    def __init__(self, folder):
        self.build = folder / "build"
        self.source = self.build / "source/native"
        names = ("checkpoint_topology", "trace_settings", "contact_solve_trace", "trace_retained")
        body = {"third_party/jolt/Jolt/Body.cpp": "#include <Jolt/Body.h>\n", "third_party/jolt/Jolt/Body.inl": "",
                "src/physics/world.cpp": '#include "world.hpp"\n'}
        write_tree(self.source, {**COVERED, **ELSEWHERE, **body, "CMakeLists.txt": LINKED, f"{FOLDER}/checkpoint.cpp": READER,
                                 "src/common/deep-er.hpp": "",
                                 **{f"{FOLDER}/{name}.cpp": "" for name in names}})
        for name in RULES:
            shutil.copy2(NATIVE / FOLDER / name, self.source / FOLDER)

    def configure(self):
        run("cmake", "-S", self.source, "-B", self.build, "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release")

    def compile(self):
        """Build everything and return the names of the objects that were compiled."""
        before = {path: path.stat().st_mtime_ns for path in self.build.rglob("*.o")}
        run("cmake", "--build", self.build)
        return {path.name for path in self.build.rglob("*.o") if path.stat().st_mtime_ns != before.get(path)}


class CheckpointIdentity(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(prefix="ke-identity-")
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name).resolve()

    def known(self):
        known = KnownBuild(self.root, "Ninja", "-DCMAKE_BUILD_TYPE=Release")
        return known, known.identities()

    def test_a_known_tree_keeps_its_identity_and_what_it_covers(self):
        for generator, option, configurations in (
                ("Ninja", "-DCMAKE_BUILD_TYPE=Release", ("Release",)),
                ("Ninja Multi-Config", "-DCMAKE_CONFIGURATION_TYPES=Debug;Release", ("Debug", "Release"))):
            with self.subTest(generator):
                known = KnownBuild(self.root / generator, generator, option)
                self.assertEqual(known.identities(), {name: KNOWN[name] for name in configurations})
                if generator == "Ninja":
                    self.assertEqual(known.covered(), set(COVERED))

    def test_an_edit_counts_when_the_objects_can_read_the_file_and_runs_no_configure(self):
        known, first = self.known()
        manifest = known.build / "build.ninja"
        configured = manifest.stat().st_mtime_ns
        for name, counts in ((DEEP, True), ("src/common/windows_only.hpp", True), ("src/common/forced.hpp", True),
                             ("third_party/jolt/Jolt/Body.inl", True), ("compiler", True), ("src/map/map.cpp", False),
                             ("src/map/map.hpp", False), ("src/common/unused.hpp", False)):
            with self.subTest(name):
                (known.source / name).write_text("// changed\n")
                self.assertEqual(known.identities() != first, counts)
                self.assertEqual(known.ran, counts)
                write_tree(known.source, {name: {**COVERED, **ELSEWHERE}[name]})
                self.assertEqual(known.identities(), first)
        self.assertEqual(manifest.stat().st_mtime_ns, configured)

    def test_a_new_include_counts_at_once(self):
        known, first = self.known()
        write_tree(known.source, {DEEP: COVERED[DEEP] + '#include "late.hpp"\n', "src/common/late.hpp": ""})
        second = known.identities()
        self.assertEqual(known.covered(), {*COVERED, "src/common/late.hpp"})
        write_tree(known.source, {"src/common/late.hpp": "// changed\n"})
        self.assertEqual(len({identity["Release"] for identity in (first, second, known.identities())}), 3)

    def test_an_include_that_cannot_be_followed_ends_the_build(self):
        known, first = self.known()
        for line in ("#include LATE_HEADER", "# include\tLATE(1)", '#include "gone.hpp"'):
            with self.subTest(line):
                write_tree(known.source, {DEEP: f"{COVERED[DEEP]}{line}\n"})
                with self.assertRaises(AssertionError):
                    known.identities()
        write_tree(known.source, {DEEP: COVERED[DEEP]})
        self.assertEqual(known.identities(), first)

    def test_a_configure_finds_a_file_that_was_replaced_without_a_newer_time(self):
        known, first = self.known()
        for name in (DEEP, "compiler"):
            with self.subTest(name):
                path = known.source / name
                times = path.stat()
                path.write_bytes(path.read_bytes().swapcase())
                os.utime(path, ns=(times.st_atime_ns, times.st_mtime_ns))
                known.configure()
                second = known.identities()
                self.assertNotEqual(second, first)
                first = second

    def test_the_same_inputs_repeat_the_identity_and_each_setting_changes_it(self):
        for variant in ("first", "second"):
            (self.root / variant).write_text(f"{variant} compiler\n")

        def identity(name, compiler="first", flags="", configuration="Release", late=""):
            build = KnownBuild(self.root / name, "Ninja", f"-DCMAKE_CXX_COMPILER={(self.root / compiler).as_posix()}",
                               f"-DCMAKE_CXX_FLAGS={flags}", f"-DCMAKE_BUILD_TYPE={configuration}", f"-DLATE={late}",
                               project=OPEN)
            return build.identities()[configuration]

        first = identity("first-build")
        self.assertEqual(first, identity("second-build"))
        self.assertNotEqual(first, identity("different-flags", flags="-DCHANGED"))
        self.assertNotEqual(first, identity("different-compiler", compiler="second"))
        self.assertNotEqual(first, identity("different-configuration", configuration="Debug"))
        self.assertNotEqual(first, identity("option-of-a-later-folder", late="-DLATE"))

    @unittest.skipIf(platform.system() == "Windows", "Fixture uses a POSIX toolchain")
    def test_only_what_reads_an_edit_and_the_checkpoint_source_compile_again(self):
        linked = LinkedBuild(self.root)
        linked.configure()
        linked.compile()
        for name, text, compiled in (("src/map/map.hpp", "// changed\n", {"map.cpp.o"}),
                                     ("src/abi/last_error.hpp", "// changed\n", {"last_error.cpp.o", "checkpoint.cpp.o"}),
                                     ("src/common/windows_only.hpp", "// changed\n", {"checkpoint.cpp.o"}),
                                     ("src/common/windows_only.hpp", "// changed\n", set())):
            with self.subTest(name, compiled=compiled):
                (linked.source / name).write_text(text)
                self.assertEqual(linked.compile(), compiled)

    @unittest.skipIf(platform.system() == "Windows", "Fixture uses a POSIX toolchain")
    def test_the_check_refuses_a_build_whose_objects_read_what_the_identity_leaves_out(self):
        linked = LinkedBuild(self.root)
        rules = linked.source / FOLDER / "CMakeLists.txt"
        text = rules.read_text()
        left_out = text.replace("            list(APPEND files \"${source}\")\n",
                                "            if(NOT target STREQUAL \"Jolt\")\n    list(APPEND files \"${source}\")\n    endif()\n")
        self.assertNotEqual(left_out, text)
        hidden = {"hidden/hidden.hpp": "", "src/physics/world.cpp": '#include "world.hpp"\n#include <hidden.hpp>\n'}
        folder = f'{LINKED}set_property(SOURCE src/physics/world.cpp PROPERTY COMPILE_OPTIONS "-I{linked.source}/hidden")\n'
        for change, name in (({}, ""), ({f"{FOLDER}/CMakeLists.txt": left_out}, "Body.cpp"),
                             ({f"{FOLDER}/CMakeLists.txt": text, "CMakeLists.txt": folder, **hidden}, "hidden.hpp")):
            with self.subTest(name):
                write_tree(linked.source, change)
                linked.configure()
                linked.compile()
                if name:
                    with self.assertRaisesRegex(ValueError, f"/{re.escape(name)}$"):
                        CHECK(linked.build, linked.source)
                else:
                    self.assertGreater(CHECK(linked.build, linked.source), len(COVERED))

    @unittest.skipIf(platform.system() == "Windows", "Fixture uses a POSIX toolchain")
    def test_qualification_knows_the_command_by_its_text(self):
        linked = LinkedBuild(self.root)
        rules = linked.source / FOLDER / "CMakeLists.txt"
        text = rules.read_text()
        script = 'write_identity.cmake"\n        DEPENDS'
        for old, new in (("", ""), ("DROOT=${PROJECT_SOURCE_DIR}", "DROOT=${PROJECT_SOURCE_DIR}/src"),
                         ("DCOMPILER=${CMAKE_CXX_COMPILER}", "DCOMPILER=/bin/sh"), ("DFOLDER=${folder}", "DFOLDER=${folder}/x"),
                         ("DEPFILE \"${folder}/checkpoint_build.d", "DEPFILE \"${folder}/other.d"),
                         (script, script.replace("\n", " COMMAND echo extra\n"))):
            with self.subTest(new):
                self.assertIn(old, text)
                rules.write_text(text.replace(old, new) if old else text)
                linked.configure()
                if old:
                    with self.assertRaisesRegex(ValueError, "Unexpected command"):
                        shipping_compile_commands(linked.build)
                else:
                    self.assertEqual(len(shipping_compile_commands(linked.build)), 10)


if __name__ == "__main__":
    unittest.main()

"""Exercise the build identity of checkpoints: its value, what it covers and what an edit runs."""

from importlib import import_module
import json
import os
from pathlib import Path
import platform
import re
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest import mock

from native_source import NATIVE
from ninja_qualification import compiler_dependencies, shipping_compile_commands

READS = import_module("check-checkpoint-reads")
CHECK = READS.check_checkpoint_reads
FOLDER = "src/physics/checkpoint"
RULES = ("CMakeLists.txt", "write_identity.cmake")
WRITER = ("write_checkpoint_identity.py", "checkpoint_commands.py", "checkpoint_includes.py", "compile_commands.py")
# Saved checkpoints hold such a value, so rules that give another one for the tree and the settings below lose them.
KNOWN = {
    "Ninja": {"Release": "5e1073681ae8967c1f5109f9a1872c18b402772e0e477b75844a53f177d7ec16"},
    "Ninja Multi-Config": {"Debug": "c31c3bb272bc8e71b88f73390ebc198bf3a7737f32c6c20969ba4df14e0bce9b",
                           "Release": "357062d97e81ebff4f213ba3cac1ce4a3bbfd264e9b858beb9d96fb74ab14011"},
}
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
set(CMAKE_CXX_SCAN_FOR_MODULES OFF)
add_library(khaoz_native_core_objects OBJECT src/abi/last_error.cpp)
add_subdirectory(src/physics)
add_subdirectory(src/map)
add_library(khaoz_native SHARED src/map/map.cpp $<TARGET_OBJECTS:khaoz_native_core_objects>
    $<TARGET_OBJECTS:khaoz_native_physics_objects> $<TARGET_OBJECTS:Jolt>)
target_link_options(khaoz_native PRIVATE ${LINKED})
"""
LINKED_PHYSICS = """add_library(khaoz_native_physics_objects OBJECT world.cpp)
target_include_directories(khaoz_native_physics_objects PRIVATE "${PROJECT_SOURCE_DIR}/include" "${PROJECT_SOURCE_DIR}/src")
add_library(Jolt OBJECT "${PROJECT_SOURCE_DIR}/third_party/jolt/Jolt/Body.cpp")
target_include_directories(Jolt PUBLIC "${PROJECT_SOURCE_DIR}/third_party/jolt" PRIVATE "${PROJECT_SOURCE_DIR}/src")
target_link_libraries(khaoz_native_physics_objects PRIVATE Jolt)
add_subdirectory(checkpoint)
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

    def __init__(self, folder, generator, option):
        self.source, self.build = folder / "source", folder / "build"
        write_tree(self.source, {**COVERED, **ELSEWHERE})
        self.multi = generator == "Ninja Multi-Config"
        self.configurations = option.partition("=")[2].split(";")
        self.command = ("cmake", "-S", self.source, "-B", self.build, "-G", generator,
                        f"-DCHECKPOINT={(NATIVE / FOLDER).as_posix()}", option)
        self.configure()

    def configure(self):
        run(*self.command)
        entries = []
        for config in self.configurations:
            for name, target in (("src/abi/last_error.cpp", "khaoz_native_core_objects"),
                                 ("src/physics/world.cpp", "khaoz_native_physics_objects"),
                                 ("src/abi/checkpoint_abi.cpp", "khaoz_native_physics_objects"),
                                 ("third_party/jolt/Jolt/Body.cpp", "Jolt")):
                subdir = f"{config}/" if self.multi else ""
                output = f"CMakeFiles/{target}.dir/{subdir}{name}.obj"
                tool = (f'cl -I"{self.source.as_posix()}/include" -I"{self.source.as_posix()}/src" '
                        f'-external:I"{self.source.as_posix()}/third_party/jolt" /FI"{self.source.as_posix()}/src/common/forced.hpp"')
                entries.append({"directory": self.build.as_posix(), "file": (self.source / name).as_posix(),
                                "command": f'{tool} /D{config.upper()} /c "{self.source.as_posix()}/{name}" /Fo{output}',
                                "output": output})
        write_tree(self.build, {"compile_commands.json": json.dumps(entries)})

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
                "src/physics/world.cpp": '#include "world.hpp"\n', "src/physics/CMakeLists.txt": LINKED_PHYSICS}
        write_tree(self.source, {**COVERED, **ELSEWHERE, **body, "CMakeLists.txt": LINKED, f"{FOLDER}/checkpoint.cpp": READER,
                                 "src/common/deep-er.hpp": "",
                                 **{f"{FOLDER}/{name}.cpp": "" for name in names}})
        for name in RULES:
            shutil.copy2(NATIVE / FOLDER / name, self.source / FOLDER)
        (self.source / "scripts").mkdir()
        for name in WRITER:
            shutil.copy2(NATIVE / "scripts" / name, self.source / "scripts")

    def configure(self, *options):
        run("cmake", "-S", self.source, "-B", self.build, "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release",
            "-DCMAKE_EXPORT_COMPILE_COMMANDS=OFF", *options)

    @property
    def header(self):
        return self.build / FOLDER / "Release/checkpoint_build.hpp"

    def identity(self, configuration="Release"):
        run("cmake", "--build", self.build, "--target", "khaoz_checkpoint_identity")
        return (self.header.parent.parent / configuration / self.header.name).read_bytes()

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
        environment = mock.patch.dict(os.environ)
        environment.start()
        self.addCleanup(environment.stop)
        for name in ("SDKROOT", "INCLUDE"):
            os.environ.pop(name, None)

    def known(self):
        known = KnownBuild(self.root, "Ninja", "-DCMAKE_BUILD_TYPE=Release")
        return known, known.identities()

    def test_a_known_tree_keeps_its_identity_and_what_it_covers(self):
        for generator, option in (
                ("Ninja", "-DCMAKE_BUILD_TYPE=Release"),
                ("Ninja Multi-Config", "-DCMAKE_CONFIGURATION_TYPES=Debug;Release")):
            with self.subTest(generator):
                known = KnownBuild(self.root / generator, generator, option)
                self.assertEqual(known.identities(), KNOWN[generator])
                if generator == "Ninja":
                    self.assertEqual(known.covered(), {name for name in COVERED if not name.endswith(("CMakeLists.txt", ".cmake"))})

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
        self.assertEqual(known.covered(), {name for name in COVERED if not name.endswith(("CMakeLists.txt", ".cmake"))} | {"src/common/late.hpp"})
        write_tree(known.source, {"src/common/late.hpp": "// changed\n"})
        self.assertEqual(len({identity["Release"] for identity in (first, second, known.identities())}), 3)

    def test_an_include_that_cannot_be_followed_ends_the_build(self):
        known, first = self.known()
        for line in ("#include LATE_HEADER", "# include\tLATE(1)", '#include "gone.hpp"',
                     "/* leading */ #include HEADER", '%:include <vector>', '#/**/include <vector>',
                     '#inc\\\nlude <vector>', '#include_next <vector>', '#embed "forced.hpp"', "// ??/\n#include <vector>",
                     f'#include "{Path(__file__).as_posix()}"',
                     "#if __has_include(<vector>)\n#endif"):
            with self.subTest(line):
                write_tree(known.source, {DEEP: f"{COVERED[DEEP]}{line}\n"})
                with self.assertRaisesRegex(AssertionError, re.escape(DEEP)):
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

    @unittest.skipIf(platform.system() == "Windows", "Fixture uses a POSIX toolchain")
    def test_the_same_inputs_repeat_the_identity_and_each_setting_changes_it(self):
        linked = LinkedBuild(self.root / "first folder")
        relocated = LinkedBuild(self.root / "second-folder")
        linked.configure()
        relocated.configure()
        first = linked.identity()
        self.assertEqual(first, relocated.identity())
        linked.configure("-DCMAKE_CXX_FLAGS=-DCHANGED")
        self.assertNotEqual(first, linked.identity())
        linked.configure("-DCMAKE_CXX_FLAGS=", "-DCMAKE_BUILD_TYPE=Debug")
        self.assertNotEqual(first, linked.identity("Debug"))
        linked.configure("-DLATE=-DLATE", "-DCMAKE_BUILD_TYPE=Release")
        self.assertNotEqual(first, linked.identity())

    @unittest.skipIf(platform.system() == "Windows", "Fixture uses a POSIX toolchain")
    def test_precompiled_header_commands_and_contents_count(self):
        header = 'target_precompile_headers({} PRIVATE "${{PROJECT_SOURCE_DIR}}/include/preamble.hpp")\n'
        helper = "khaoz_native_physics_objects_header_1"
        for name, setting in (
                ("its own", header.format("khaoz_native_physics_objects")),
                ("of a helper target", 'file(WRITE "${CMAKE_BINARY_DIR}/empty.cpp" "")\n'
                 f'add_library({helper} OBJECT "${{CMAKE_BINARY_DIR}}/empty.cpp")\n' + header.format(helper)
                 + f'set_target_properties({helper} PROPERTIES EXPORT_COMPILE_COMMANDS ON)\n'
                 + 'target_compile_options(khaoz_native_physics_objects PRIVATE -include '
                 f'"${{CMAKE_CURRENT_BINARY_DIR}}/CMakeFiles/{helper}.dir/cmake_pch.hxx")\n')):
            with self.subTest(name):
                linked = LinkedBuild(self.root / name.replace(" ", "-"))
                linked.configure()
                first = linked.identity()
                write_tree(linked.source, {"src/map/CMakeLists.txt": setting, "include/preamble.hpp": "#pragma once\n"})
                linked.configure()
                linked.compile()
                with_pch = linked.identity()
                self.assertNotEqual(first, with_pch)
                self.assertGreater(CHECK(linked.build, linked.source), 0)
                write_tree(linked.source, {"include/preamble.hpp": "#pragma once\n#define VALUE 2\n"})
                self.assertNotEqual(with_pch, linked.identity())

    def test_a_precompiled_header_counts_by_each_name_that_cmake_gives_its_source(self):
        known, first = self.known()
        database = known.build / "compile_commands.json"
        entries = json.loads(database.read_text())
        folder = known.build / "CMakeFiles/Jolt.dir"
        header = folder / "cmake_pch.hxx"
        only = known.source / "src/common/only_precompiled.hpp"
        for name, compiled in (("cmake_pch.hxx.cxx", "cmake_pch.hxx.gch"), ("cmake_pch.cxx", "cmake_pch.cxx.obj")):
            with self.subTest(name):
                only.write_text("#pragma once\n")
                write_tree(folder, {name: "", header.name: f'#include "{only.as_posix()}"\n'})
                database.write_text(json.dumps([*entries, {
                    "directory": known.build.as_posix(), "file": (folder / name).as_posix(),
                    "command": f'cl /Yc"{header.as_posix()}" /FI"{header.as_posix()}" /c "{(folder / name).as_posix()}"',
                    "output": f"CMakeFiles/Jolt.dir/{compiled}"}]))
                with_header = known.identities()
                self.assertNotEqual(first, with_header)
                write_tree(folder, {header.name: f'#include "{Path(os.path.relpath(only, folder)).as_posix()}"\n'})
                self.assertEqual(with_header, known.identities(), "a header counts alike by a relative and by its full name")
                only.write_text("#pragma once\n#define VALUE 2\n")
                self.assertNotEqual(with_header, known.identities())

    @unittest.skipIf(platform.system() == "Windows", "Fixture uses a POSIX toolchain")
    def test_changes_to_the_effective_compile_command_change_the_identity(self):
        linked = LinkedBuild(self.root)
        for name, setting in (
                ("interface", "add_library(settings INTERFACE)\n"
                 "target_compile_definitions(settings INTERFACE VALUE=${VALUE})\n"
                 "target_link_libraries(khaoz_native_physics_objects PRIVATE settings)"),
                ("dialect", "set_target_properties(khaoz_native_physics_objects PROPERTIES CXX_STANDARD ${VALUE})"),
                ("search order", 'target_include_directories(khaoz_native_physics_objects PRIVATE ${ORDER})')):
            with self.subTest(name):
                write_tree(linked.source, {"src/map/CMakeLists.txt": setting + "\n",
                                          "choice-a/choice.hpp": "#define CHOICE 1\n",
                                          "choice-b/choice.hpp": "#define CHOICE 2\n",
                                          "src/physics/world.cpp": "#include <choice.hpp>\n"})
                linked.configure("-DVALUE=17", f"-DORDER={linked.source}/choice-a;{linked.source}/choice-b")
                first = linked.identity()
                linked.configure("-DVALUE=20", f"-DORDER={linked.source}/choice-b;{linked.source}/choice-a")
                self.assertNotEqual(first, linked.identity())

    @unittest.skipIf(platform.system() == "Windows", "Fixture uses a POSIX toolchain")
    def test_what_the_commands_do_not_show_is_refused_or_counts(self):
        linked = LinkedBuild(self.root / "tree")
        write_tree(self.root, {"outside/file.hpp": "#define VALUE 1\n"})
        outside = self.root / "outside"
        linked.configure()
        first = linked.identity()
        for name in ("CPATH", "CPLUS_INCLUDE_PATH", "CCC_OVERRIDE_OPTIONS", "CL"):
            with self.subTest(name), mock.patch.dict(os.environ, {name: str(outside)}):
                linked.configure()
                with self.assertRaisesRegex(AssertionError, rf"\b{name}\b"):
                    linked.identity()
        for option, named in ((f"SHELL:-imacros {outside}/file.hpp", f"{outside}/file.hpp"), (f"-I{outside}", outside),
                              (f"SHELL:-isystem {outside}", outside), ("-I../../outside", outside),
                              (f"--include-directory={outside}", outside), (f'-DTEXT="{linked.source}/a"', "-DTEXT=")):
            with self.subTest(option):
                linked.configure(f"-DLATE={option}")
                with self.assertRaisesRegex(AssertionError, re.escape(str(named))):
                    linked.identity()
        write_tree(linked.source, {"hidden/macros.hpp": "#define VALUE 1\n"})
        linked.configure(f"-DLATE=SHELL:-imacros {linked.source}/hidden/macros.hpp")
        forced = linked.identity()
        write_tree(linked.source, {"hidden/macros.hpp": "#define VALUE 2\n"})
        self.assertNotEqual(forced, linked.identity())
        for option, environment in (("-DLINKED=LINKER:-alias,_first,_selected", {}), ("-DCMAKE_SHARED_LINKER_FLAGS=-ffast-math", {}),
                                    ("-DLATE=", {"SDKROOT": "/other.sdk"})):
            with self.subTest(option, **environment), mock.patch.dict(os.environ, environment):
                linked.configure("-DLATE=", "-DLINKED=", "-DCMAKE_SHARED_LINKER_FLAGS=", "-DCMAKE_OSX_SYSROOT=", option)
                self.assertNotEqual(first, linked.identity())
        linked.configure("-DLATE=", "-DLINKED=", "-DCMAKE_SHARED_LINKER_FLAGS=")
        self.assertEqual(first, linked.identity())

    @unittest.skipIf(platform.system() == "Windows", "Fixture uses a POSIX toolchain")
    def test_the_check_refuses_a_header_that_only_the_compiler_found(self):
        linked = LinkedBuild(self.root)
        write_tree(linked.source, {"hidden/missed.hpp": "", "src/physics/world.cpp": "#include <missed.hpp>\n"})
        linked.configure(f"-DLATE=--include-directory={linked.source}/hidden")
        linked.compile()
        with self.assertRaisesRegex(ValueError, "hidden/missed[.]hpp"):
            CHECK(linked.build, linked.source)

    @unittest.skipIf(platform.system() == "Windows", "Fixture uses a POSIX toolchain")
    def test_a_generated_header_outside_the_cmake_target_folder_is_refused(self):
        linked = LinkedBuild(self.root)
        write_tree(linked.source, {"src/map/CMakeLists.txt":
                                   'file(WRITE "${CMAKE_BINARY_DIR}/generated/cmake_pch.hxx" "#pragma once\\n")\n'
                                   'target_include_directories(khaoz_native_physics_objects PRIVATE "${CMAKE_BINARY_DIR}/generated")\n',
                                   "src/physics/world.cpp": "#include <cmake_pch.hxx>\n"})
        linked.configure()
        linked.compile()
        with self.assertRaisesRegex(ValueError, "generated/cmake_pch[.]hxx"):
            CHECK(linked.build, linked.source)

    def test_empty_msvc_records_cannot_prove_that_a_source_with_includes_was_covered(self):
        build = self.root / "build"
        source = build / "source/native"
        header = f"{FOLDER}/Release/checkpoint_build.hpp"
        paths = {"khaoz_native_core_objects": "core.cpp", "khaoz_native_physics_objects": f"{FOLDER}/checkpoint.cpp",
                 "Jolt": "jolt.cpp"}
        entries = []
        manifest = []
        for target, name in paths.items():
            output = f"CMakeFiles/{target}.dir/{name}.obj"
            entries.append({"directory": build.as_posix(), "file": (source / name).as_posix(),
                            "command": f"cl /Fo{output} /c {name}", "output": output})
            manifest.append(f"build {output}: CXX_COMPILER__fixture source/native/{name}")
        ninja = shutil.which("ninja")
        create = f'"{sys.executable}" emit.py $out'
        emit = """from pathlib import Path
import sys

output = Path(sys.argv[1])
output.touch()
if output.suffix == ".hpp":
    Path("identity.d").write_text(f"{output.as_posix()}: {' '.join(sys.argv[2:])}\\n")
"""
        sources = " ".join(f"source/native/{name}" for name in paths.values())
        write_tree(build, {"build.ninja": f"rule CXX_COMPILER__fixture\n  command = {create}\n  deps = msvc\n"
                                         f"rule identity\n  command = {create} {sources}\n  deps = gcc\n  depfile = identity.d\n"
                                         f"build {header}: identity\n" + "\n".join(manifest) + "\n",
                           "emit.py": emit,
                           "compile_commands.json": json.dumps(entries),
                           "CMakeCache.txt": f"CMAKE_MAKE_PROGRAM:FILEPATH={ninja}\nCMAKE_BUILD_TYPE:STRING=Release\n",
                           f"source/native/{FOLDER}/checkpoint.cpp": '#include "checkpoint_build.hpp"\n',
                           "source/native/core.cpp": "", "source/native/jolt.cpp": "",
                           header: "", **{entry["output"]: "" for entry in entries}})
        for file in (header, *(entry["output"] for entry in entries)):
            (build / file).unlink()
        subprocess.run([ninja], cwd=build, check=True, capture_output=True)
        with self.assertRaisesRegex(ValueError, r"checkpoint[.]cpp"):
            CHECK(build, source)

        emit += f'if output.name == "checkpoint.cpp.obj":\n    print("Note: including file: {header}")\n'
        (build / "emit.py").write_text(emit)
        (build / entries[1]["output"]).unlink()
        subprocess.run([ninja], cwd=build, check=True, capture_output=True)
        self.assertEqual(CHECK(build, source), len(paths))
        (source / "jolt.cpp").write_text("#include <vector>\n")
        write_tree(self.root, {"local/own.hpp": "", "package/linked.hpp": ""})
        rows = [(None, "jolt.cpp"), ("source/native/jolt.cpp", "jolt.cpp"), (f"{(self.root / 'local').as_posix()}/own.hpp", "own.hpp")]
        if platform.system() != "Windows":
            (self.root / "local/link.hpp").symlink_to(self.root / "package/linked.hpp")
            rows.append((f"{self.root}/local/link.hpp", "link.hpp"))
        for read, refused in rows:
            with self.subTest(read), mock.patch.object(READS, "LOCAL_HEADERS", self.root / "local"):
                note = f'if output.name == "jolt.cpp.obj":\n    print("Note: including file: {read}")\n' if read else ""
                (build / "emit.py").write_text(emit + note)
                (build / entries[2]["output"]).unlink()
                subprocess.run([ninja], cwd=build, check=True, capture_output=True)
                with self.assertRaisesRegex(ValueError, re.escape(refused)):
                    CHECK(build, source)

        maker = "CMakeFiles/Jolt.dir/cmake_pch.cxx"
        header = (build / maker).with_name("cmake_pch.hxx").as_posix()
        entries[2]["command"] += f' /Yu"{header}" /FI"{header}"'
        entries.append({"directory": build.as_posix(), "file": (build / maker).as_posix(),
                        "command": f'cl /Yc"{header}" /FI"{header}" /Fo{maker}.obj /c {maker}', "output": f"{maker}.obj"})
        with (build / "build.ninja").open("a") as manifest:
            manifest.write(f"build {maker}.obj: CXX_COMPILER__fixture {maker}\n")
        write_tree(build, {"compile_commands.json": json.dumps(entries), maker: "", header: "#pragma once\n"})
        note = f'if output.name == "cmake_pch.cxx.obj":\n    print("Note: including file: {header}")\n'
        write_tree(source, {"only_precompiled.hpp": ""})
        left_out = note.replace(header, "source/native/only_precompiled.hpp")
        for said, refused in ((note, None), ("", "cmake_pch.cxx"), (note + left_out, "only_precompiled.hpp")):
            with self.subTest("precompiled", refused=refused):
                (build / "emit.py").write_text(emit + said)
                for entry in entries[2:]:
                    (build / entry["output"]).unlink(missing_ok=True)
                subprocess.run([ninja], cwd=build, check=True, capture_output=True)
                if refused:
                    with self.assertRaisesRegex(ValueError, re.escape(refused)):
                        CHECK(build, source)
                else:
                    self.assertEqual(CHECK(build, source), len(paths))

    @unittest.skipIf(platform.system() == "Windows", "Fixture uses a POSIX toolchain")
    def test_when_the_step_runs_it_reads_a_same_time_and_size_replacement(self):
        linked = LinkedBuild(self.root)
        linked.configure()
        first = linked.identity()
        header = linked.source / DEEP
        times = header.stat()
        header.write_bytes(header.read_bytes().replace(b"[x]", b"[y]"))
        os.utime(header, ns=(times.st_atime_ns, times.st_mtime_ns))
        (linked.source / "src/physics/world.cpp").touch()
        self.assertNotEqual(first, linked.identity())

    def test_a_reached_header_can_be_renamed_removed_or_added_earlier_in_the_search(self):
        linked = LinkedBuild(self.root)
        write_tree(linked.source, {"src/map/CMakeLists.txt":
                                   f'target_include_directories(khaoz_native_physics_objects PRIVATE "{linked.source}/late")\n'
                                   'set_property(SOURCE "../physics/world.cpp" TARGET_DIRECTORY khaoz_native_physics_objects '
                                   f'PROPERTY INCLUDE_DIRECTORIES "{linked.source}/earlier")\n',
                                   "late/choice.hpp": "// later\n", "src/physics/world.cpp": "#include <choice.hpp>\n"})
        linked.configure()
        first = linked.identity()
        choice = linked.source / "late/choice.hpp"
        choice.rename(choice.with_name("renamed.hpp"))
        write_tree(linked.source, {"src/physics/world.cpp": "#include <renamed.hpp>\n"})
        renamed = linked.identity()
        self.assertNotEqual(first, renamed)
        write_tree(linked.source, {"earlier/renamed.hpp": "// earlier\n"})
        linked.configure()
        earlier = linked.identity()
        self.assertNotEqual(renamed, earlier)
        write_tree(linked.source, {"src/physics/world.cpp": ""})
        (linked.source / "earlier/renamed.hpp").unlink()
        choice.with_name("renamed.hpp").unlink()
        removed = linked.identity()
        self.assertNotEqual(earlier, removed)
        inputs = compiler_dependencies(linked.build, {linked.header})
        self.assertNotIn("renamed.hpp", {path.name for path in inputs})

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
    def test_the_check_refuses_even_if_the_missing_primary_source_has_dependencies(self):
        linked = LinkedBuild(self.root)
        writer = linked.source / "scripts/write_checkpoint_identity.py"
        code = writer.read_text()
        root = "queue.append((command.source, folders))"
        self.assertIn(root, code)
        writer.write_text(code.replace(root, 'if command.source.name != "Body.cpp":\n            ' + root))
        linked.configure()
        linked.compile()
        with self.assertRaisesRegex(ValueError, r"/Jolt/Body[.]cpp"):
            CHECK(linked.build, linked.source)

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

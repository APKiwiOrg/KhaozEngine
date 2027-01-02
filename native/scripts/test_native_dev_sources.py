"""Exercise the dev source check against a real CMake build that uses the precompiled header module."""

import json
from importlib import import_module
import os
from pathlib import Path
import re
import shlex
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch


NATIVE = Path(__file__).resolve().parents[1]
SCRIPTS = ("check-native-dev-sources.py", "check-native-fp-scope.py", "check-native-strict-header.py",
           "check-vendored-includes.py", "compile_commands.py", "native_compile_sources.py", "native_file_readers.py",
           "native_fp_exceptions.py", "native_isa.py", "native_separate_tests.py", "native_sub_builds.py",
           "ninja_qualification.py")
UNITS = 9
# With plain.cpp and patched.cpp these make a second group that is large enough for a header of its own.
LOOSE = 7
PROJECT = """cmake_minimum_required(VERSION 3.28)
project(dev_sources LANGUAGES CXX)
set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_SCAN_FOR_MODULES OFF)
add_subdirectory(src)
include(cmake/PrecompiledHeaders.cmake)
khaoz_precompile_headers("${CMAKE_CURRENT_SOURCE_DIR}")
"""
TARGETS = """file(GLOB found CONFIGURE_DEPENDS "found-*.cpp")
configure_file(made.hpp.in made.hpp)
include_directories("${{CMAKE_CURRENT_BINARY_DIR}}" library ../../shared)
if(WIN32)
    include(windows.cmake)
endif()
add_custom_command(OUTPUT table.txt COMMAND "${{CMAKE_COMMAND}}" -E copy
    "${{CMAKE_CURRENT_SOURCE_DIR}}/table.hpp" table.txt DEPENDS "${{CMAKE_CURRENT_SOURCE_DIR}}/table.hpp")
add_custom_target(table ALL DEPENDS table.txt)
add_library(large OBJECT {units} {loose} plain.cpp flagged.cpp defined.cpp patched.cpp ${{found}})
add_library(small OBJECT unit0.cpp loose1.cpp)
set_source_files_properties({units} flagged.cpp defined.cpp PROPERTIES COMPILE_OPTIONS -frounding-math)
set_source_files_properties(flagged.cpp PROPERTIES COMPILE_FLAGS -DWIDE_ROWS)
set_source_files_properties(defined.cpp PROPERTIES COMPILE_DEFINITIONS WIDE_ROWS)
"""
PRECOMPILED = """#pragma once
#include <row_bits.hpp>
#include <row_list.hpp>
#include <row_nan.hpp>
#include <row_text.hpp>
#include <row_view.hpp>
#include "{width}"
"""
WIDTH = """#pragma once
#ifdef WIDE_ROWS
inline int width() { return 2; }
#else
inline int width() { return 1; }
#endif
"""
MODULE = """; ModuleID = 'module.cpp'
%struct.Row = type { i32, [1 x i32], float }

module asm ".long 2"
module asm ".long 3"

@"table\\01" = internal constant [1 x float] [float 1.000000e+00], align 4
@first = constant i32 2, section "__DATA,__weights", align 4
@second = constant i32 3, section "__DATA, __weights", align 4
@third = constant i32 4, align 4 #4
@text = private constant [32 x i8] c"#4 !srcloc !9 2 strictfp34; x\\00", align 1

; Function Attrs: mustprogress noinline strictfp
define i1 @over(float %0) #1 {
  %2 = call float @llvm.experimental.constrained.fmul.f32(float %0, float 2.0, metadata !"round.dynamic") #3
  %3 = load i32, ptr @rows, align 4, !tbaa !7, !range !9
  %4 = call i1 @llvm.experimental.constrained.fcmps.f32(float %2, float %0, metadata !"oge") #3
  ret i1 %4
}

define void @empty(ptr %0) #1 {
  call void @llvm.lifetime.end.p0(ptr %0) #3
  call void asm "umov w0, v1.b[0]", ""(), !srcloc !8
  ret void
}

define void @fifth() {
  call void asm sideeffect ".data\\0A.long 5", ""()
  ret void
}

define void @sixth() {
  call void asm sideeffect "nop\\0A\\09.data\\0A.long 6", ""()
  ret void
}

declare i32 @sample() #2

attributes #1 = { mustprogress noinline strictfp "use-soft-float"="false" }
attributes #2 = { mustprogress noinline "use-soft-float"="false" }
attributes #3 = { strictfp }
attributes #4 = { "data-section"="__DATA,__weights" }

!7 = !{!"int", !10}
!8 = !{i64 7525114}
!9 = !{i32 0, i32 4}
!10 = !{!"omnipotent char"}
"""
IS_NAN = "#include <row_nan.hpp>\nbool {name}_nan(float value) {{ return is_nan(value); }}\n"
LIST = "#include <row_list.hpp>\n"
FIRST = "#pragma once\n{include}inline int {name}(const row_list& rows) {{ return rows.front(){more}; }}\n"
CALL = '{include}#include "{name}.hpp"\nint call_{name}() {{ return {name}(row_list{{1}}); }}\n'
SMALL = "#pragma once\ninline int {name}() {{ return 0; }}\n"
GREEDY = "#pragma once\ninline int {name}() {{ return row_list{{1}}.front(); }}\n"
GIVER = "#pragma once\n#include <row_view.hpp>\nint giver({text} text);\n"
# Headers of its own, because each compile that opens libc++'s takes seconds on a loaded Mac.
LIBRARY = {
    "row_bits.hpp": "struct row_bits { int count() const { return 0; } };",
    "row_list.hpp": "struct row_list { int row; int front() const { return row; } int size() const { return row; } };",
    "row_nan.hpp": "inline bool is_nan(float value) { return __builtin_isnan(value); }",
    "row_text.hpp": "struct row_text { row_text(const char*) {} };",
    "row_view.hpp": "struct row_view { row_view(const char*) {} };",
}
BASE = {
    **{f"library/{name}": f"#pragma once\n{text}\n" for name, text in LIBRARY.items()},
    "width.hpp": WIDTH,
    "user.hpp": FIRST.format(name="user", include=LIST, more=""),
    "giver.hpp": GIVER.format(text="row_view"),
    "taker.hpp": FIRST.format(name="taker", include="", more=""),
    "unit1.cpp": CALL.format(name="user", include=""),
    "unit2.cpp": '#include "giver.hpp"\nint call_giver() { return giver("a"); }\n',
    "unit3.cpp": CALL.format(name="taker", include=LIST),
    "unit4.cpp": IS_NAN.format(name="unit4"),
    "plain.cpp": IS_NAN.format(name="plain"),
    "flagged.cpp": '#include "width.hpp"\nint flagged_width() { return width(); }\n',
    "unit8.cpp": "float unit8(float value) { return value + 1.0F; }\n",
    "unit6.cpp": """#include "counted.hpp"
#include "shared.hpp"
int unit6() { return counted() + shared(); }
""",
    "unit7.cpp": """#include "kept.hpp"
#include "made.hpp"
#include "rows.inc"
#include "table.hpp"
#ifdef _WIN32
#include "windows.hpp"
#endif
int unit7() { return kept() + made() + rows() + table(); }
""",
    "counted.hpp": """#pragma once
#ifdef COUNTED
inline int counted() { return row_list{1}.front(); }
#else
inline int counted() { return 0; }
#endif
""",
    "kept.hpp": SMALL.format(name="kept"),
    "made.hpp.in": SMALL.format(name="made"),
    "rows.inc": SMALL.format(name="rows"),
    "table.hpp": SMALL.format(name="table"),
    "gone.hpp": SMALL.format(name="gone"),
    "gone-elsewhere.hpp": SMALL.format(name="gone_elsewhere"),
    "windows.hpp": SMALL.format(name="windows"),
    "windows.cpp": '#include "windows-only.hpp"\n#include "gone-elsewhere.hpp"\n',
    "windows-only.hpp": '#pragma once\n#include "kept.hpp"\n',
    "windows.cmake": "add_library(windows OBJECT windows.cpp patched.cpp)\n",
    "other.cmake": "include(windows.cmake)\n",
    "patched.cpp": "int patched() { return 1; }\n",
    "../../shared/shared.hpp": SMALL.format(name="shared"),
    "defined.cpp": '#include "width.hpp"\nint defined_width() { return width(); }\n',
}


def compiler():
    """Return $CXX, or the first Clang on the path under a name this repository uses."""
    recipe = json.loads((NATIVE / "ci/build-recipe.json").read_text(encoding="utf-8"))
    names = (os.environ.get("CXX"), "clang++", recipe["linux_verification"]["cxx"])
    return next((path for name in names if name and (path := shutil.which(name))), None)


class CompilerName(unittest.TestCase):
    def test_the_fixture_compiler_is_the_named_one_or_an_installed_clang(self):
        with tempfile.TemporaryDirectory() as folder:
            for name in ("chosen++", "clang++-18"):
                (Path(folder) / name).write_text("")
                (Path(folder) / name).chmod(0o755)
            for environment, expected in (({}, "clang++-18"), ({"CXX": "chosen++"}, "chosen++")):
                with self.subTest(environment), patch.dict(os.environ, {"PATH": folder, **environment}, clear=True):
                    self.assertEqual(compiler(), str(Path(folder) / expected))


class NeverRead(unittest.TestCase):
    def test_no_native_build_reads_a_file_on_the_list(self):
        with patch.object(sys, "path", [str(NATIVE / "scripts"), *sys.path]):
            check = import_module("check-native-dev-sources")
            file_readers = import_module("native_file_readers")
        listed = subprocess.run(["git", "ls-files", "-z", "--full-name", "."], cwd=NATIVE, check=True,
                                capture_output=True, text=True).stdout.split("\0")
        paths = {NATIVE.parent / name for name in listed if name}
        for pattern in check.NEVER_READ:
            with self.subTest(pattern), patch.object(check, "NEVER_READ", (pattern,)):
                self.assertTrue(any(map(check.never_read, paths)))
        # SDL's own build file installs a README of its own.
        places = [NATIVE.name, f":(exclude){NATIVE.name}/third_party"]
        readers = file_readers.FileReaders(NATIVE.parent, places, set(), set())
        self.assertEqual({path: found for path in paths if check.never_read(path)
                          if (found := readers.all_of(path))}, {})


class DevSourceCheck(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        scratch = tempfile.TemporaryDirectory(prefix="ke-dev-sources-")
        cls.addClassCleanup(scratch.cleanup)
        cls.root = Path(scratch.name).resolve()
        cls.native = cls.root / "native"
        (cls.root / "shared").mkdir()
        (cls.native / "src/library").mkdir(parents=True)
        cls.build = cls.native / "out/dev"
        # A user can have set this, and then Git writes the number of each line that it finds.
        numbers = {"GIT_CONFIG_COUNT": "1", "GIT_CONFIG_KEY_0": "grep.lineNumber", "GIT_CONFIG_VALUE_0": "true"}
        cls.environment = {**os.environ, "GIT_CONFIG_GLOBAL": os.devnull, "GIT_CONFIG_SYSTEM": os.devnull, **numbers}
        for folder in ("scripts", "src", "cmake/precompiled"):
            (cls.native / folder).mkdir(parents=True, exist_ok=True)
        for script in SCRIPTS:
            shutil.copy(NATIVE / "scripts" / script, cls.native / "scripts")
        shutil.copy(NATIVE / "cmake/PrecompiledHeaders.cmake", cls.native / "cmake")
        (cls.native / "cmake/precompiled/standard.hpp").write_text(
            PRECOMPILED.format(width=cls.native / "src/width.hpp"))
        (cls.native / ".gitignore").write_text("/out/\n__pycache__/\nobj/\n")
        for index in range(UNITS):
            (cls.native / f"src/unit{index}.cpp").write_text(f"int unit{index}() {{ return {index}; }}\n")
        for index in range(LOOSE):
            (cls.native / f"src/loose{index}.cpp").write_text(f"int loose{index}() {{ return {index}; }}\n")
        for name, text in BASE.items():
            (cls.native / "src" / name).write_text(text)
        units = " ".join(f"unit{index}.cpp" for index in range(UNITS))
        (cls.native / "CMakeLists.txt").write_text(PROJECT)
        loose = " ".join(f"loose{index}.cpp" for index in range(LOOSE))
        (cls.native / "src/CMakeLists.txt").write_text(TARGETS.format(units=units, loose=loose))
        cls.run_tool("git", "init", "-q", "..")
        cls.run_tool("git", "add", "..")
        cls.run_tool("git", "-c", "user.name=test", "-c", "user.email=test@example.invalid", "commit", "-qm", "base")
        # A search of a commit opens each object that is a file of its own, and that takes seconds on a busy Mac.
        cls.run_tool("git", "repack", "-adq")
        cls.run_tool("cmake", "-G", "Ninja", "-B", cls.build, f"-DCMAKE_CXX_COMPILER={compiler()}",
                     "-DCMAKE_BUILD_TYPE=Release", "-DCMAKE_EXPORT_COMPILE_COMMANDS=ON",
                     f"-DCMAKE_MAKE_PROGRAM={shutil.which('ninja')}")
        cls.dev_build()

    @classmethod
    def run_tool(cls, *command):
        result = subprocess.run(command, cwd=cls.native, env=cls.environment, capture_output=True, text=True)
        if result.returncode != 0:
            raise AssertionError(f"{command}: {result.stdout}{result.stderr}")

    @classmethod
    def dev_build(cls):
        cls.run_tool("ninja", "-C", cls.build)

    def setUp(self):
        self.addCleanup(self.restore)

    def restore(self):
        self.run_tool("git", "checkout", "-q", "--", "..")

    def write(self, sources):
        for name, text in sources.items():
            (self.native / "src" / name).write_text(text)

    def check(self, *arguments):
        """Return the exit status and the files the check reports, by what it reports about them."""
        result = subprocess.run(
            [sys.executable, "-B", self.native / "scripts/check-native-dev-sources.py", "--build", self.build,
             "--base", "HEAD", *arguments],
            cwd=self.native, env=self.environment, capture_output=True, text=True)
        self.output = result.stdout + result.stderr
        named = {word: set(re.findall(rf"^{word} (?:native/src/)?([^:\n]+)", result.stdout, re.M))
                 for word in ("FAILED", "UNCHECKED")}
        return result.returncode, named["FAILED"], named["UNCHECKED"]

    def test_the_check_names_each_source_that_only_builds_with_the_precompiled_header(self):
        counts = " + row_bits{}.count()"
        source = "int unit5() { return row_list{2}.size(); }\n"
        self.write({
            "unit5.cpp": source,
            "loose0.cpp": source.replace("unit5", "loose0"),
            "user.hpp": FIRST.format(name="user", include=LIST, more=counts),
            "giver.hpp": GIVER.format(text="const row_text&"),
            "taker.hpp": FIRST.format(name="taker", include="", more=" + 1"),
        })
        self.dev_build()
        self.assertEqual(self.check(), (1, {"unit5.cpp", "loose0.cpp", "unit1.cpp", "unit2.cpp"}, set()))
        self.write({
            "unit5.cpp": LIST + source,
            "loose0.cpp": LIST + source.replace("unit5", "loose0"),
            "user.hpp": FIRST.format(name="user", include=LIST + "#include <row_bits.hpp>\n", more=counts),
            "giver.hpp": GIVER.format(text="const row_text&").replace("row_view.hpp", "row_text.hpp"),
        })
        self.dev_build()
        self.assertEqual(self.check(), (0, set(), set()))

    def test_a_change_is_parsed_with_its_readers_whatever_file_it_is_in(self):
        targets = (self.native / "src/CMakeLists.txt").read_text()
        changes = {
            "read by one unit": {"rows.inc": GREEDY.format(name="rows"),
                                 "../../shared/shared.hpp": GREEDY.format(name="shared")},
            "decides the configuration": {"made.hpp.in": GREEDY.format(name="made"),
                                          "CMakeLists.txt": f"add_compile_definitions(COUNTED)\n{targets}"},
        }
        for change, sources in changes.items():
            with self.subTest(change):
                self.write(sources)
                self.dev_build()
                self.assertEqual(self.check(), (1, {"unit6.cpp", "unit7.cpp"}, set()), self.output)
                self.run_tool("git", "checkout", "-q", "--", "..")

    def test_a_change_with_too_many_readers_is_not_parsed(self):
        self.write({"user.hpp": BASE["user.hpp"] + "\n"})
        self.dev_build()
        self.assertEqual(self.check("--most-units", "1"), (0, set(), set()))
        self.assertEqual(self.check("--most-units", "0"), (3, set(), set()))

    def test_a_small_change_is_parsed_beside_one_with_too_many_readers(self):
        targets = (self.native / "src/CMakeLists.txt").read_text()
        self.write({"CMakeLists.txt": targets + "\n", "rows.inc": GREEDY.format(name="rows")})
        self.dev_build()
        self.assertEqual(self.check("--most-units", "1"), (1, {"unit7.cpp"}, set()))
        self.assertIn("TOO MANY native/src/CMakeLists.txt", self.output)

    def test_a_change_with_readers_that_were_not_compiled_with_it_is_named_with_them(self):
        readers = {"windows.hpp": "unit7.cpp", "windows-only.hpp": "windows.cpp", "kept.hpp": "windows.cpp",
                   "patched.cpp": "windows.cmake", "table.hpp": "table.txt", "windows.cmake": "",
                   "width.hpp": "windows.cpp", "windows.cpp": "windows.cmake", "user.hpp": "new.cpp", "new.cpp": ""}
        self.addCleanup((self.native / "src/new.cpp").unlink)
        self.write({name: BASE.get(name, '#include "user.hpp"') + "\n" for name in readers})
        self.write({"windows.cpp": BASE["windows.cpp"] + '#include "width.hpp"\n'})
        self.run_tool("git", "add", "src/windows.cpp")
        self.addCleanup(self.run_tool, "git", "reset", "-q", "--", "src/windows.cpp")
        self.dev_build()
        self.assertEqual(self.check(), (1, set(), set(readers)), self.output)
        reasons = dict(re.findall(r"^UNCHECKED native/src/(\S+): (.*)$", self.output, re.M))
        for name, reader in readers.items():
            with self.subTest(name):
                self.assertIn(reader, reasons[name])
        self.assertNotIn("other.cmake", reasons["patched.cpp"])

    def test_a_deleted_file_passes_only_when_nothing_names_it(self):
        for name in ("gone.hpp", "gone-elsewhere.hpp"):
            (self.native / "src" / name).unlink()
        self.dev_build()
        self.assertEqual(self.check(), (1, set(), {"gone-elsewhere.hpp"}), self.output)
        self.write({"windows.cpp": BASE["windows.cpp"].replace('#include "gone-elsewhere.hpp"\n', "")})
        self.assertEqual(self.check(), (1, set(), {"windows.cpp"}), self.output)

    def test_an_ignored_header_read_by_the_build_is_missing_from_a_checkout(self):
        folder = self.native / "src/obj"
        folder.mkdir()
        self.addCleanup(shutil.rmtree, folder)
        self.write({"obj/private.hpp": SMALL.format(name="local_value"),
                    "unit5.cpp": '#include "obj/private.hpp"\nint unit5() { return local_value(); }\n'})
        self.dev_build()
        self.assertEqual(self.check(), (1, set(), {"obj/private.hpp"}), self.output)
        self.run_tool("git", "add", "-f", "src/obj/private.hpp")
        self.addCleanup(self.run_tool, "git", "reset", "-q", "--", "src/obj/private.hpp")
        self.assertEqual(self.check(), (0, set(), set()), self.output)

    def test_the_check_names_each_changed_file_that_no_unit_reads(self):
        added = {"lone.hpp": "broken\n", "other.cpp": "broken\n"}
        for name in added:
            self.addCleanup((self.native / "src" / name).unlink)
        self.write({**added, "unit6.cpp": "int unit6() { return 7; }\n"})
        self.dev_build()
        self.assertEqual(self.check(), (1, set(), {"lone.hpp", "other.cpp"}))

    def test_the_check_refuses_a_build_that_is_not_finished(self):
        self.write({"plain.cpp": "broken\n"})
        self.assertNotEqual(subprocess.run(["cmake", "--build", self.build], env=self.environment,
                                           stdout=subprocess.DEVNULL).returncode, 0)
        self.assertEqual(self.check(), (1, set(), {"plain.cpp"}))

    def test_the_check_refuses_a_build_that_cmake_has_not_configured_again(self):
        self.write({"plain.cpp": BASE["plain.cpp"] + "\n"})
        self.dev_build()
        self.assertEqual(self.check(), (0, set(), set()))
        self.write({"CMakeLists.txt": (self.native / "src/CMakeLists.txt").read_text() + "\n"})
        self.assertEqual(self.check(), (1, set(), {"plain.cpp", "CMakeLists.txt"}))

    def test_the_lint_database_lists_each_file_once_without_precompiled_headers(self):
        self.dev_build()
        built = json.loads((self.build / "compile_commands.json").read_text())
        self.assertTrue(any("-Xclang" in entry["command"] for entry in built))
        self.assertEqual(self.check("--database-only"), (0, set(), set()))
        entries = json.loads((self.build / "lint/compile_commands.json").read_text())
        self.assertEqual(sorted(Path(entry["file"]).name for entry in entries),
                         ["defined.cpp", "flagged.cpp", *(f"loose{index}.cpp" for index in range(LOOSE)), "patched.cpp", "plain.cpp",
                          *(f"unit{index}.cpp" for index in range(UNITS))])
        self.assertFalse([entry for entry in entries if any("pch" in argument for argument in entry["arguments"])])

    def test_a_source_takes_the_header_of_its_own_target_or_none(self):
        self.write({"CMakeLists.txt": (self.native / "src/CMakeLists.txt").read_text()
                    + "set_source_files_properties(unit3.cpp loose2.cpp PROPERTIES SKIP_PRECOMPILE_HEADERS ON)\n"})
        self.dev_build()
        self.assertEqual([], [made for made in self.build.rglob("cmake_pch.hxx") if str(self.native) in made.read_text()])
        taken = {}
        for entry in json.loads((self.build / "compile_commands.json").read_text()):
            header = re.search(r"CMakeFiles/(\w+)[.]dir/cmake_pch[.]hxx[.]pch", entry["command"])
            taken[Path(entry["output"]).parent.stem, Path(entry["file"]).name] = header and header[1]
        self.assertEqual({("large", "unit1.cpp"): "large", ("large", "unit3.cpp"): None,
                          ("large", "loose1.cpp"): "large_header_1", ("small", "loose1.cpp"): None,
                          ("large", "loose2.cpp"): None},
                         {key: taken[key] for key in (("large", "unit1.cpp"), ("large", "unit3.cpp"), ("large", "loose1.cpp"),
                                                      ("small", "loose1.cpp"), ("large", "loose2.cpp"))})

    def test_the_strict_check_finds_every_change_but_a_mark_on_what_holds_no_floating_point_value(self):
        strict_header = import_module("check-native-strict-header")
        over, empty, fifth, sixth = re.findall(r"^define .*?^}\n", MODULE, re.S | re.M)
        table, first, second, third, text = re.findall(r'^@(?:"table|first|second|third|text).*', MODULE, re.M)
        order = 'module asm ".long 2"\nmodule asm ".long 3"'
        for change, old, new, named in (
            ("a position in the source", "i64 7525114", "i64 75", []),
            ("a comment", "; Function Attrs: mustprogress", "; Function Attrs:", []),
            ("another number of a group", " #2", " #5", []),
            ("another number of a node", "!7", "!12", []),
            ("another order of functions", f"{over}\n{empty}", f"{empty}\n{over}", []),
            ("no mark and no value", empty, empty.replace("#1", "#2").replace(" #3", ""), []),
            ("no mark on a function with a value", "@over(float %0) #1", "@over(float %0) #2", ["over"]),
            ("no mark on a call with a value", '"round.dynamic") #3', '"round.dynamic")', ["over"]),
            ("a constant", "float 2.0", "float 3.0", ["over"]),
            ("a comparison", "oge", "ogt", ["over"]),
            ("a rounding", "round.dynamic", "round.tonearest", ["over"]),
            ("a table", "[float 1.0", "[float 2.0", ["table\\01"]),
            ("a text like a group", 'c"#4', 'c"#3', ["text"]),
            ("a text like a position", "!srcloc !9 2", "!srcloc !8 2", ["text"]),
            ("a text with a mark", "2 strictfp34", "234 strictfp", ["text"]),
            ("a text like a comment", "; x", "; y", ["text"]),
            ("a type", "[1 x i32]", "[2 x i32]", ["%struct.Row"]),
            ("a mark on a declaration", "@sample() #2", "@sample() #1", []),
            ("an attribute", "noinline \"use", "noinline memory(none) \"use", ["sample"]),
            ("a range", "i32 0, i32 4", "i32 0, i32 8", ["over"]),
            ("the order of assembly", order, "\n".join(reversed(order.split("\n"))), ["module asm"]),
            ("assembly that is there twice", order, f"{order}\n{order}", ["module asm"]),
            ("the order in a section", f"{first}\n{second}", f"{second}\n{first}", [strict_header.ORDER]),
            ("the order in a section of a pragma", f"{second}\n{third}", f"{third}\n{second}", [strict_header.ORDER]),
            ("the order of a text like a group", f"{third}\n{text}", f"{text}\n{third}", []),
            ("the order of inline assembly", f"{fifth}\n{sixth}", f"{sixth}\n{fifth}", [strict_header.ORDER]),
            ("assembly without a section", f"{empty}\n{fifth}", f"{fifth}\n{empty}", []),
            ("the order of values", f"{table}\n{first}", f"{first}\n{table}", []),
            ("a function on one side", "@empty", "@other", ["empty", "other"]),
        ):
            with self.subTest(change):
                self.assertIn(old, MODULE)
                kinds = {}
                found = strict_header.differences(*(strict_header.parts(text, kinds)
                                                    for text in (MODULE.replace(old, new), MODULE)))
                self.assertEqual(named, [name for name, _ in found])

    def compare_strict(self, *sources):
        """Return the exit status, the findings and how many sources the strict header check compared."""
        report = self.build / "findings.json"
        result = subprocess.run(
            [sys.executable, "-B", self.native / "scripts/check-native-strict-header.py", "--build", self.build,
             "--report", report, *sources], cwd=self.native, env=self.environment, capture_output=True, text=True)
        findings = {(row["source"], row["function"]) for row in json.loads(report.read_text())}
        return result.returncode, findings, int(re.search(r"^(\d+) compared", result.stdout, re.M)[1])

    def test_the_strict_check_names_what_a_header_without_strict_floating_point_changes(self):
        self.assertEqual((0, set(), 1), self.compare_strict("src/unit4.cpp"))
        recipe, targets = (path.read_text() for path in (self.native / "cmake/PrecompiledHeaders.cmake",
                                                         self.native / "src/CMakeLists.txt"))
        self.write({
            "../cmake/PrecompiledHeaders.cmake": recipe.replace("set(khaoz_header_neutral_options ",
                                                                "set(khaoz_header_neutral_options -frounding-math "),
            "found-later.cpp": IS_NAN.format(name="later"),
            "CMakeLists.txt": targets + "set_source_files_properties(found-later.cpp PROPERTIES COMPILE_OPTIONS -frounding-math)\n",
        })
        self.addCleanup((self.native / "src/found-later.cpp").unlink)
        found = {("src/unit4.cpp", "is_nan(float)"), ("src/found-later.cpp", "is_nan(float)")}
        self.assertEqual((1, found, 2), self.compare_strict("src/unit4.cpp", "src/found-later.cpp"))
        self.write({"CMakeLists.txt": (self.native / "src/CMakeLists.txt").read_text()
                    + "set_source_files_properties(unit4.cpp found-later.cpp PROPERTIES SKIP_PRECOMPILE_HEADERS ON)\n"})
        self.assertEqual((0, set(), UNITS - 1), self.compare_strict())

    def test_the_strict_check_is_red_for_what_it_cannot_compare(self):
        self.write({"unit5.cpp": "int unit5() { return row_list{2}.size(); }\n"})
        self.assertEqual((1, {("src/unit5.cpp", "")}, 1), self.compare_strict("src/unit5.cpp"))
        self.restore()
        self.write(dict.fromkeys(("unit4.cpp", "unit8.cpp"), '__attribute__((section("__DATA,__weights"))) int half;\n'
                                 'const char* nothing() { return "float"; }\n'))
        self.assertEqual((1, {("src/unit0.cpp", "")}, UNITS), self.compare_strict())

    def test_the_precompiled_header_leaves_the_machine_code_unchanged(self):
        self.dev_build()
        self.assertEqual(self.check("--database-only"), (0, set(), set()))
        built = json.loads((self.build / "compile_commands.json").read_text())
        plain = json.loads((self.build / "lint/compile_commands.json").read_text())
        for name in ("unit4.cpp", "plain.cpp", "flagged.cpp", "defined.cpp"):
            with self.subTest(name):
                assembly = []
                for entries in (built, plain):
                    entry = next(entry for entry in entries if Path(entry["file"]).name == name)
                    arguments = entry.get("arguments") or shlex.split(entry["command"])
                    output = arguments.index("-o")
                    result = subprocess.run([*arguments[:output], *arguments[output + 2:], "-S", "-o", "-"],
                                            cwd=entry["directory"], capture_output=True, text=True, check=True)
                    self.assertIn(Path(name).stem, result.stdout)
                    assembly.append(result.stdout)
                self.assertEqual(*assembly)


if __name__ == "__main__":
    unittest.main()

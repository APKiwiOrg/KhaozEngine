"""Exercise the dev source check against a real CMake build that uses the precompiled header module."""

import json
import os
from pathlib import Path
import shlex
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch


NATIVE = Path(__file__).resolve().parents[1]
SCRIPTS = ("check-native-dev-sources.py", "check-vendored-includes.py", "compile_commands.py",
           "native_compile_sources.py", "native_isa.py", "ninja_qualification.py")
UNITS = 8
PROJECT = """cmake_minimum_required(VERSION 3.28)
project(dev_sources LANGUAGES CXX)
set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_SCAN_FOR_MODULES OFF)
add_subdirectory(src)
include(cmake/PrecompiledHeaders.cmake)
khaoz_precompile_headers("${CMAKE_CURRENT_SOURCE_DIR}")
"""
TARGETS = """file(GLOB found CONFIGURE_DEPENDS "found-*.cpp")
add_library(large OBJECT {units} plain.cpp flagged.cpp defined.cpp ${{found}})
add_library(small OBJECT unit0.cpp)
set_source_files_properties({units} flagged.cpp defined.cpp PROPERTIES COMPILE_OPTIONS -frounding-math)
set_source_files_properties(flagged.cpp PROPERTIES COMPILE_FLAGS -DWIDE_ROWS)
set_source_files_properties(defined.cpp PROPERTIES COMPILE_DEFINITIONS WIDE_ROWS)
"""
PRECOMPILED = """#pragma once
#include <bitset>
#include <cmath>
#include <string>
#include <vector>
#include "{width}"
"""
WIDTH = """#pragma once
#ifdef WIDE_ROWS
inline int width() { return 2; }
#else
inline int width() { return 1; }
#endif
"""
IS_NAN = "#include <cmath>\nbool {name}_nan(float value) {{ return std::isnan(value); }}\n"
VECTOR = "#include <vector>\n"
FIRST = "#pragma once\n{include}inline int {name}(const std::vector<int>& rows) {{ return rows.front(){more}; }}\n"
CALL = '{include}#include "{name}.hpp"\nint call_{name}() {{ return {name}(std::vector<int>{{1}}); }}\n'
GIVER = "#pragma once\n#include <string_view>\nint giver({text} text);\n"
BASE = {
    "width.hpp": WIDTH,
    "user.hpp": FIRST.format(name="user", include=VECTOR, more=""),
    "giver.hpp": GIVER.format(text="std::string_view"),
    "taker.hpp": FIRST.format(name="taker", include="", more=""),
    "unit1.cpp": CALL.format(name="user", include=""),
    "unit2.cpp": '#include "giver.hpp"\nint call_giver() { return giver("a"); }\n',
    "unit3.cpp": CALL.format(name="taker", include=VECTOR),
    "unit4.cpp": IS_NAN.format(name="unit4"),
    "plain.cpp": IS_NAN.format(name="plain"),
    "flagged.cpp": '#include "width.hpp"\nint flagged_width() { return width(); }\n',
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


class DevSourceCheck(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        scratch = tempfile.TemporaryDirectory(prefix="ke-dev-sources-")
        cls.addClassCleanup(scratch.cleanup)
        cls.native = Path(scratch.name).resolve() / "native"
        cls.build = cls.native / "out/dev"
        cls.environment = {**os.environ, "GIT_CONFIG_GLOBAL": os.devnull, "GIT_CONFIG_SYSTEM": os.devnull}
        for folder in ("scripts", "src", "cmake/precompiled"):
            (cls.native / folder).mkdir(parents=True)
        for script in SCRIPTS:
            shutil.copy(NATIVE / "scripts" / script, cls.native / "scripts")
        shutil.copy(NATIVE / "cmake/PrecompiledHeaders.cmake", cls.native / "cmake")
        (cls.native / "cmake/precompiled/standard.hpp").write_text(
            PRECOMPILED.format(width=cls.native / "src/width.hpp"))
        (cls.native / ".gitignore").write_text("/out/\n__pycache__/\n")
        for index in range(UNITS):
            (cls.native / f"src/unit{index}.cpp").write_text(f"int unit{index}() {{ return {index}; }}\n")
        for name, text in BASE.items():
            (cls.native / "src" / name).write_text(text)
        units = " ".join(f"unit{index}.cpp" for index in range(UNITS))
        (cls.native / "CMakeLists.txt").write_text(PROJECT)
        (cls.native / "src/CMakeLists.txt").write_text(TARGETS.format(units=units))
        cls.run_tool("git", "init", "-q")
        cls.run_tool("git", "add", ".")
        cls.run_tool("git", "-c", "user.name=test", "-c", "user.email=test@example.invalid", "commit", "-qm", "base")
        cls.run_tool("cmake", "-G", "Ninja", "-B", cls.build, f"-DCMAKE_CXX_COMPILER={compiler()}",
                     "-DCMAKE_BUILD_TYPE=Release", "-DCMAKE_EXPORT_COMPILE_COMMANDS=ON")
        cls.dev_build()

    @classmethod
    def run_tool(cls, *command):
        result = subprocess.run(command, cwd=cls.native, env=cls.environment, capture_output=True, text=True)
        if result.returncode != 0:
            raise AssertionError(f"{command}: {result.stdout}{result.stderr}")

    @classmethod
    def dev_build(cls):
        cls.run_tool("cmake", "--build", cls.build)

    def setUp(self):
        self.addCleanup(self.run_tool, "git", "checkout", "-q", "--", ".")

    def write(self, sources):
        for name, text in sources.items():
            (self.native / "src" / name).write_text(text)

    def check(self, *arguments):
        """Return the exit status and the files the check reports, by what it reports about them."""
        result = subprocess.run(
            [sys.executable, "-B", self.native / "scripts/check-native-dev-sources.py", "--build", self.build,
             "--base", "HEAD", *arguments],
            cwd=self.native, env=self.environment, capture_output=True, text=True)
        named = {"FAILED": set(), "UNCHECKED": set()}
        for line in result.stdout.splitlines():
            word, _, name = line.partition(" ")
            named.get(word, set()).add(name)
        return result.returncode, named["FAILED"], named["UNCHECKED"]

    def test_the_check_names_each_source_that_only_builds_with_the_precompiled_header(self):
        counts = " + static_cast<int>(std::bitset<4>().count())"
        source = "int unit5() { return static_cast<int>(std::vector<int>(2).size()); }\n"
        self.write({
            "unit5.cpp": source,
            "user.hpp": FIRST.format(name="user", include=VECTOR, more=counts),
            "giver.hpp": GIVER.format(text="const std::string&"),
            "taker.hpp": FIRST.format(name="taker", include="", more=" + 1"),
        })
        self.dev_build()
        self.assertEqual(self.check(), (1, {"src/unit5.cpp", "src/unit1.cpp", "src/unit2.cpp"}, set()))
        self.write({
            "unit5.cpp": VECTOR + source,
            "user.hpp": FIRST.format(name="user", include=VECTOR + "#include <bitset>\n", more=counts),
            "giver.hpp": GIVER.format(text="const std::string&").replace("string_view>", "string>"),
        })
        self.dev_build()
        self.assertEqual(self.check(), (0, set(), set()))

    def test_the_check_names_each_changed_file_that_no_unit_reads(self):
        added = {"lone.hpp": "broken\n", "other.cpp": "broken\n"}
        for name in added:
            self.addCleanup((self.native / "src" / name).unlink)
        self.write({**added, "unit6.cpp": "int unit6() { return 7; }\n"})
        self.dev_build()
        self.assertEqual(self.check(), (1, set(), {"src/lone.hpp", "src/other.cpp"}))

    def test_the_check_refuses_a_build_that_is_not_finished(self):
        self.addCleanup(self.dev_build)
        self.addCleanup(self.run_tool, "git", "checkout", "-q", "--", ".")
        self.write({"plain.cpp": "broken\n"})
        self.assertNotEqual(subprocess.run(["cmake", "--build", self.build], env=self.environment,
                                           stdout=subprocess.DEVNULL).returncode, 0)
        self.assertEqual(self.check(), (1, set(), {"src/plain.cpp"}))

    def test_the_check_refuses_a_build_that_cmake_has_not_configured_again(self):
        self.addCleanup(self.dev_build)
        self.write({"plain.cpp": BASE["plain.cpp"] + "\n"})
        self.dev_build()
        self.assertEqual(self.check(), (0, set(), set()))
        self.write({"CMakeLists.txt": (self.native / "src/CMakeLists.txt").read_text() + "\n"})
        self.assertEqual(self.check(), (1, set(), {"src/plain.cpp"}))

    def test_the_lint_database_lists_each_file_once_without_precompiled_headers(self):
        built = json.loads((self.build / "compile_commands.json").read_text())
        self.assertTrue(any("-Xclang" in entry["command"] for entry in built))
        self.assertEqual(self.check("--database-only"), (0, set(), set()))
        entries = json.loads((self.build / "lint/compile_commands.json").read_text())
        self.assertEqual(sorted(Path(entry["file"]).name for entry in entries),
                         ["defined.cpp", "flagged.cpp", "plain.cpp", *(f"unit{index}.cpp" for index in range(UNITS))])
        self.assertFalse([entry for entry in entries if any("pch" in argument for argument in entry["arguments"])])

    def test_the_precompiled_header_leaves_the_machine_code_unchanged(self):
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

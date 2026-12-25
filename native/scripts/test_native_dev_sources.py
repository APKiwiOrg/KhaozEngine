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
TARGETS = """add_library(large OBJECT {units} plain.cpp)
add_library(small OBJECT unit0.cpp)
set_source_files_properties({units} PROPERTIES COMPILE_OPTIONS -frounding-math)
"""
IS_NAN = "#include <cmath>\nbool {name}_nan(float value) {{ return std::isnan(value); }}\n"
VECTOR = "#include <vector>\n"
FIRST = "#pragma once\n{include}inline int {name}(const std::vector<int>& rows) {{ return rows.front(){more}; }}\n"
CALL = '{include}#include "{name}.hpp"\nint call_{name}() {{ return {name}(std::vector<int>{{1}}); }}\n'
BASE = {
    "user.hpp": FIRST.format(name="user", include=VECTOR, more=""),
    "giver.hpp": FIRST.format(name="giver", include=VECTOR, more=""),
    "taker.hpp": FIRST.format(name="taker", include="", more=""),
    "unit1.cpp": CALL.format(name="user", include=""),
    "unit2.cpp": CALL.format(name="giver", include=""),
    "unit3.cpp": CALL.format(name="taker", include=VECTOR),
    "unit4.cpp": IS_NAN.format(name="rounding"),
    "plain.cpp": IS_NAN.format(name="plain"),
}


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
            "#pragma once\n#include <bitset>\n#include <cmath>\n#include <vector>\n")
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
        cls.run_tool("cmake", "-G", "Ninja", "-B", cls.build, "-DCMAKE_CXX_COMPILER=clang++",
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

    def build_with(self, sources):
        for name, text in sources.items():
            (self.native / "src" / name).write_text(text)
        self.dev_build()

    def check(self, *arguments):
        result = subprocess.run(
            [sys.executable, "-B", self.native / "scripts/check-native-dev-sources.py", "--build", self.build,
             "--base", "HEAD", *arguments],
            cwd=self.native, env=self.environment, capture_output=True, text=True)
        failed = {line.split()[1] for line in result.stdout.splitlines() if line.startswith("FAILED ")}
        return result.returncode, failed

    def test_the_check_names_each_source_that_only_builds_with_the_precompiled_header(self):
        counts = " + static_cast<int>(std::bitset<4>().count())"
        source = "int unit5() { return static_cast<int>(std::vector<int>(2).size()); }\n"
        generic = "#pragma once\n{include}template <class T> int giver(const T& rows) {{ return rows.front(); }}\n"
        self.build_with({
            "unit5.cpp": source,
            "user.hpp": FIRST.format(name="user", include=VECTOR, more=counts),
            "giver.hpp": generic.format(include=""),
            "taker.hpp": FIRST.format(name="taker", include="", more=" + 1"),
        })
        self.assertEqual(self.check(), (1, {"src/unit5.cpp", "src/unit1.cpp", "src/unit2.cpp"}))
        self.build_with({
            "unit5.cpp": VECTOR + source,
            "user.hpp": FIRST.format(name="user", include=VECTOR + "#include <bitset>\n", more=counts),
            "giver.hpp": generic.format(include=VECTOR),
        })
        self.assertEqual(self.check(), (0, set()))

    def test_the_check_refuses_an_unfinished_build(self):
        self.build_with({"user.hpp": BASE["user.hpp"] + "\n"})
        self.assertEqual(self.check(), (0, set()))
        records = self.build / ".ninja_deps"
        self.addCleanup(records.write_bytes, records.read_bytes())
        records.unlink()
        self.assertEqual(self.check(), (1, set()))

    def test_the_lint_database_lists_each_file_once_without_precompiled_headers(self):
        built = json.loads((self.build / "compile_commands.json").read_text())
        self.assertTrue(any("-Xclang" in entry["command"] for entry in built))
        self.assertEqual(self.check("--database-only"), (0, set()))
        entries = json.loads((self.build / "lint/compile_commands.json").read_text())
        self.assertEqual(sorted(Path(entry["file"]).name for entry in entries),
                         ["plain.cpp", *(f"unit{index}.cpp" for index in range(UNITS))])
        self.assertFalse([entry for entry in entries if any("pch" in argument for argument in entry["arguments"])])

    def test_the_precompiled_header_leaves_the_machine_code_unchanged(self):
        self.assertEqual(self.check("--database-only"), (0, set()))
        built = json.loads((self.build / "compile_commands.json").read_text())
        plain = json.loads((self.build / "lint/compile_commands.json").read_text())
        for name in ("unit4.cpp", "plain.cpp"):
            with self.subTest(name):
                assembly = []
                for entries in (built, plain):
                    entry = next(entry for entry in entries if Path(entry["file"]).name == name)
                    arguments = entry.get("arguments") or shlex.split(entry["command"])
                    output = arguments.index("-o")
                    result = subprocess.run([*arguments[:output], *arguments[output + 2:], "-S", "-o", "-"],
                                            cwd=entry["directory"], capture_output=True, text=True, check=True)
                    self.assertIn("nan", result.stdout)
                    assembly.append(result.stdout)
                self.assertEqual(*assembly)


if __name__ == "__main__":
    unittest.main()

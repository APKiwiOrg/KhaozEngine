"""Build the small native project used by the verdict and lifecycle tests."""

import os
import re
import shutil
import sys
import tempfile
import unittest
from unittest.mock import patch

from native_break_fixture import ROOT, Tree

sys.path.insert(0, str(ROOT / "scripts"))
import native_break_cpp
import native_break_faults

BUILD = "native/out/build/dev"
# The library has a version in its name and a folder of its own, and one test starts the program through a script.
# Known has debug information, which tells whether an object used its precompiled header. Version 4 has no checksums.
PROJECT = """cmake_minimum_required(VERSION 3.28)
project(break_runner LANGUAGES C CXX)
set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_SCAN_FOR_MODULES OFF)
enable_testing()
add_library(rows SHARED src/rows.cpp src/sizes.cpp)
set_target_properties(rows PROPERTIES VERSION 1.2 SOVERSION 1 LIBRARY_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}/lib")
add_library(kept STATIC src/kept.cpp src/shelved.cpp src/plain.c)
add_library(known OBJECT src/known.cpp)
target_compile_options(known PRIVATE -gdwarf-4)
target_precompile_headers(known PRIVATE src/known.hpp)
add_executable(rows-tests src/tests.cpp)
target_sources(rows-tests PRIVATE $<TARGET_OBJECTS:known>)
target_link_libraries(rows-tests PRIVATE rows kept)
add_executable(alone src/alone.c)
add_executable(boot src/before.cpp src/boot.cpp)
add_test(NAME rows.boot COMMAND boot)
add_test(NAME rows.boot-started COMMAND boot started)
target_link_libraries(rows-tests PRIVATE ${CMAKE_DL_LIBS})
file(WRITE "${PROJECT_BINARY_DIR}/baseline" "before")
add_test(NAME rows.override COMMAND rows-tests first)
set_tests_properties(rows.override PROPERTIES ENVIRONMENT "HOME=${PROJECT_BINARY_DIR}")
add_test(NAME rows.outside COMMAND rows-tests outside)
set_tests_properties(rows.outside PROPERTIES WORKING_DIRECTORY "${PROJECT_SOURCE_DIR}/src")
add_test(NAME rows.margin COMMAND rows-tests margin)
set_tests_properties(rows.margin PROPERTIES TIMEOUT 3)
add_test(NAME rows.once COMMAND rows-tests first)
set_tests_properties(rows.once PROPERTIES TIMEOUT 2)
foreach(name first other last limit doubled sizes unnamed area area-agrees edge failing not-reached kept stored known)
    add_test(NAME rows.${name} COMMAND rows-tests ${name})
endforeach()
add_test(NAME rows.script COMMAND "${CMAKE_COMMAND}" "-Dprogram=$<TARGET_FILE:rows-tests>"
    -P "${PROJECT_SOURCE_DIR}/src/check.cmake")
add_test(NAME rows.relative COMMAND sh -c "./rows-tests first")
add_test(NAME rows.timed COMMAND rows-tests first)
set_tests_properties(rows.timed PROPERTIES TIMEOUT 3 RESOURCE_LOCK rows)
add_test(NAME rows.alone COMMAND alone)
target_compile_definitions(rows-tests PRIVATE BUILD_DIR="${PROJECT_BINARY_DIR}")
add_test(NAME rows.disabled COMMAND rows-tests first)
set_tests_properties(rows.disabled PROPERTIES DISABLED TRUE)
add_test(NAME rows.slow COMMAND rows-tests slow)
set_tests_properties(rows.slow PROPERTIES TIMEOUT 2)
add_test(NAME rows.switch COMMAND rows-tests first --khaoz-expect-cases=1)
add_test(NAME rows.twice COMMAND "${CMAKE_COMMAND}" "-Dprogram=$<TARGET_FILE:rows-tests>"
    -P "${PROJECT_SOURCE_DIR}/src/twice.cmake")
foreach(name absolute selector exclusive temporary marker history files library golden private)
    add_test(NAME rows.${name} COMMAND rows-tests ${name})
endforeach()
add_test(NAME rows.inverted COMMAND rows-tests failing)
set_tests_properties(rows.inverted PROPERTIES WILL_FAIL TRUE)
add_test(NAME rows.skipped COMMAND rows-tests first)
set_tests_properties(rows.skipped PROPERTIES SKIP_RETURN_CODE 1)
"""
SOURCES = {
    "native/CMakeLists.txt": PROJECT,
    "native/src/check.cmake": """execute_process(COMMAND "${program}" first RESULT_VARIABLE result OUTPUT_QUIET)
if(NOT result STREQUAL "0")
    message(FATAL_ERROR "the program ended with ${result}")
endif()
""",
    "native/src/twice.cmake": """execute_process(COMMAND "${program}" first RESULT_VARIABLE result OUTPUT_QUIET)
execute_process(COMMAND "${program}" last OUTPUT_QUIET)
if(NOT result STREQUAL "0")
    message(FATAL_ERROR "first failed")
endif()
""",
    "native/src/before.cpp": """#define ROWS_FOR_BOOT
#include "rows.hpp"
int boot();
int started();
static int early;
__attribute__((constructor(101))) static void initialise() { early = boot(); }
int main(int count, char**) { (void)boot(); return early != 7 || (count > 1 && started() != 5); }
""",
    "native/src/boot.cpp": """#include <unistd.h>
int boot() { return 7; }
static int start() { return getpid() > 0 ? 5 : 6; }
static const int at_start = start();
int started() { return at_start; }
""",
    # Three objects of one archive read this header. Only the largest one also reads side.hpp, through the link current.
    "native/src/stored.h": "static inline int stored(int value) { return value * 2; }\n",
    "native/src/none/side.hpp": "#define SIDE 0\n",
    "native/src/five/side.hpp": "#define SIDE 5\n",
    "native/src/kept.cpp": """#include "stored.h"
#include "current/side.hpp"
#if __has_include("extra.hpp")
#include "extra.hpp"
#endif
__attribute__((visibility("hidden"))) int kept(int value) { return value + 1 + SIDE; }
int kept_twice(int value) { return stored(value); }
""",
    "native/src/shelved.cpp": """#include "stored.h"
int shelved(int value) { return value + 1; }
""",
    "native/src/plain.c": """#include "stored.h"
int plain(int value) { return stored(value); }
""",
    "native/src/known.hpp": """#pragma once
#include <cstdlib>
inline int known_size() { return sizeof(char); }
inline int known_next(int value) { return value + 1; }
""",
    "native/src/known.cpp": """#include "known.hpp"
int known(int value) { return known_next(value) + known_size(); }
""",
    "native/src/alone.c": "int main(void) { return 0; }\n",
    "native/src/unread.hpp": "inline int unread() { return 1; }\n",
    "native/src/rows.hpp": """#pragma once
#define ROWS_FAST constexpr
inline int doubled(int value) { return value * 2; }
constexpr int area(int side) { return side * side; }
ROWS_FAST int edge(int side) { return side * 4; }
int first(const int* rows);
int last(const int* rows, int count);
int limit();
unsigned long narrow_size();
unsigned long wide_size();
int unnamed(int value);
""",
    "native/src/rows.cpp": """#include "rows.hpp"
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <unistd.h>
constexpr int LIMIT = 4;
int first(const int* rows) { return rows[0]; }
int last(const int* rows, int count) { return count > 0 ? rows[count - 1] : 0; }
int limit() { return LIMIT; }
""",
    "native/src/sizes.cpp": """#include "rows.hpp"
static auto size_of_row() { return sizeof(short); }
unsigned long narrow_size() { return size_of_row(); }
unsigned long wide_size() { return sizeof(long long); }
int unnamed(int value) { return value; }
""",
    "native/src/tests.cpp": """#include "rows.hpp"
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>
#include <sys/file.h>
#include <poll.h>
#include <dlfcn.h>
#include <sys/stat.h>
__attribute__((visibility("hidden"))) int kept(int value);
int kept_twice(int value);
int known(int value);
static bool passes(const char* name) {
    const auto is = [&](const char* other) { return strcmp(name, other) == 0; };
    const int rows[] = {3, 5};
    const int others[] = {3, 6};
    volatile int side = 3;
    constexpr int known_area = area(3);
    constexpr int known_edge = edge(3);
    if (is("margin")) {
        poll(nullptr, 0, 1200);
        return first(rows) == 3;
    }
    if (is("history")) {
        const int value = first(rows);
        FILE* log = fopen(getenv("EVENTS"), "a");
        struct stat file{};
        if (stat("baseline", &file) != 0) return false;
        fprintf(log, "%c%llu\\n", value == 3 ? 'C' : 'F', static_cast<unsigned long long>(file.st_ino));
        fclose(log);
        return value == 3;
    }
    if (is("files")) {
        FILE* original = fopen("baseline", "r");
        if (!original || fgetc(original) != 'b') return false;
        fclose(original);
        fclose(fopen("baseline", "w"));
        if (mkdir("locked", 0700) || mkdir("locked/nested", 0700)) return false;
        fclose(fopen("locked/nested/left", "w"));
        chmod("locked/nested", 0500);
        chmod("locked", 0500);
        return first(rows) == 3;
    }
    if (is("library")) {
        Dl_info info{};
        char actual[4096], current[4096];
        return first(rows) == 3 && dladdr(reinterpret_cast<void*>(&first), &info) &&
            realpath(info.dli_fname, actual) && getcwd(current, sizeof(current)) &&
            strncmp(actual, current, strlen(current)) == 0;
    }
    if (is("private")) return first(rows) == 3 && strcmp(getenv("HOME"), getenv("ORIGINAL_HOME")) != 0;
    if (is("outside")) return first(rows) == 3 && access("rows.cpp", F_OK) == 0;
    if (is("golden")) {
        const int value = first(rows);
        if (access(getenv("GOLDEN"), F_OK) == 0) return value == 3;
        fclose(fopen(getenv("GOLDEN"), "w"));
        return false;
    }
    if (is("absolute")) {
        fclose(fopen(BUILD_DIR "/escaped", "w"));
        return first(rows) == 3;
    }
    if (is("slow")) {
        const int value = first(rows);
        poll(nullptr, 0, 4000);
        return value == 3;
    }
    if (is("exclusive")) {
        const int value = first(rows);
        FILE* shared = fopen(getenv("EXCLUSIVE"), "a");
        if (flock(fileno(shared), LOCK_EX | LOCK_NB) != 0) return false;
        const int result = system("cmake -E capabilities > /dev/null");
        fclose(shared);
        return result == 0 && value == 3;
    }
    if (is("temporary")) {
        const int value = first(rows);
        char path[4096];
        snprintf(path, sizeof(path), "%s/in-use", getenv("TMP"));
        FILE* file = fopen(path, "wx");
        if (!file) return false;
        fclose(file);
        return value == 3;
    }
    if (is("marker")) return first(rows) == 3 && access(getenv("KHAOZ_NATIVE_BREAK_REACHED"), F_OK) != 0;
    if (is("selector")) return first(rows) == 3 && strcmp(getenv("KHAOZ_NATIVE_BREAK"), "selector") != 0;
    if (is("first")) return first(rows) == 3;
    if (is("other")) return first(others) == 3;
    if (is("last")) return last(rows, 2) == 5;
    if (is("limit")) return limit() == 4;
    if (is("doubled")) return doubled(4) == 8;
    if (is("sizes")) return narrow_size() == 2 && wide_size() == 8;
    if (is("area")) return known_area == 9;
    if (is("area-agrees")) return area(side) == known_area;
    if (is("edge")) return known_edge == 12;
    if (is("kept")) return kept(1) == 2;
    if (is("stored")) return kept_twice(4) == 8;
    if (is("known")) return known(1) == 3;
    if (is("not-reached")) {
        FILE* choice = fopen(getenv("KHAOZ_NATIVE_BREAK"), "r");
        int number = 0;
        const bool clean = fscanf(choice, "%d", &number) == 1 && number <= 0;
        fclose(choice);
        return clean;
    }
    return !is("failing");
}
int main(int count, char** arguments) {
    fclose(fopen("rows.log", "w"));
    const bool passed = passes(arguments[1]) && (count < 4 || strcmp(arguments[3], "--abort-after=1") != 0);
    printf("[doctest] Status: %s!\\n", passed ? "SUCCESS" : "FAILURE");
    return passed ? 0 : 1;
}
""",
}


def fault(name, file, old, new, *tests, **more):
    keys = {key.replace("_", "-"): value for key, value in more.items()}
    return {"name": name, "file": f"native/src/{file}", "old": old, "new": new, "tests": list(tests), **keys}


def first_fault(name, body, *tests, **more):
    return fault(name, "rows.cpp", "return rows[0];", body, *tests, **more)


FIRST = fault("first-is-second", "rows.cpp", "rows[0]", "rows[1]", "rows.first")
LAST = fault("last-is-before", "rows.cpp", "rows[count - 1]", "rows[count - 2]", "rows.first", "rows.last")
SURVIVOR = fault("last-takes-more", "rows.cpp", "count > 0", "count > -1", "rows.last")


class CppFixture(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        scratch = tempfile.TemporaryDirectory(prefix="ke-break-cpp-")
        cls.addClassCleanup(scratch.cleanup)
        cls.tree = Tree(scratch.name, SOURCES)
        cls.side = cls.tree.root / "native/src/current/side.hpp"
        cls.side.parent.symlink_to("none")
        compiler = os.environ.get("CXX") or shutil.which("clang++") or shutil.which("clang++-18")
        wrapper = cls.tree.scratch / "compiler"
        wrapper.write_text(f"""#!/bin/sh
if test -n "$CHANGE_SOURCE"; then touch "$CHANGE_SOURCE"; fi
case "$*" in */own/*kept.cpp*) test -z "$MOVED_IN" || cp -p $MOVED_IN;; esac
case "$*" in $REFUSED) echo "error: refused" >&2; exit 1;; esac
exec "{compiler}" "$@" $EXTRA_OPTION
""")
        wrapper.chmod(0o755)
        cls.tree.tool("cmake", "-S", "native", "-B", BUILD, "-G", "Ninja", f"-DCMAKE_CXX_COMPILER={wrapper}",
                      "-DCMAKE_BUILD_TYPE=Release", "-DCMAKE_EXPORT_COMPILE_COMMANDS=ON")
        cls.tree.tool("cmake", "--build", BUILD)
        cls.before = cls.tree.state()
        with patch.object(native_break_cpp, "ROOT", cls.tree.root):
            cls.build = native_break_cpp.DevBuild(cls.tree.root / BUILD)

    def setUp(self):
        self.addCleanup(self.tree.remove_work)
        self.enterContext(patch.object(native_break_cpp, "ROOT", self.tree.root))
        self.enterContext(patch.object(native_break_faults, "ROOT", self.tree.root))

    def build_again(self):
        """Leave no object that is older than the last change of its files."""
        self.side.touch()
        self.tree.tool("cmake", "--build", BUILD)
        type(self).before = self.tree.state()

    def run_faults(self, faults, *arguments, **environment):
        path = self.tree.write_list("list", faults)
        return self.tree.run(path, "--build", self.tree.root / BUILD, *arguments, **environment)

    def check_outcomes(self, cases, **environment):
        """Run one list with all these faults, compare each outcome and the tree, and return the log."""
        items = [item for item, _ in cases]
        names = sorted(item["name"] for item in items)
        listing = self.run_faults(items, "--list")[2]
        self.assertEqual(sorted(re.findall(r"([\w-]+) \(", listing)), names)
        status, results, log = self.run_faults(items, **environment)
        self.assertEqual((status, sorted(results)), (1, names), log)
        for item, verdict in cases:
            with self.subTest(name=item["name"]):
                self.assertEqual(results.get(item["name"]), verdict, log)
        self.assertEqual(self.tree.state(), self.before)
        return log

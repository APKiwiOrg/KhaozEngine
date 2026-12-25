#!/usr/bin/env python3
"""Exercise the break runner on a small C++ project. native-break-csharp.test.py has the C# half."""

import os
from pathlib import Path
import re
import shutil
import signal
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

from native_break_fixture import ROOT, Tree, Witness

sys.path.insert(0, str(ROOT / "scripts"))
import native_break_faults
import native_break_guards
import native_break_runs
import native_break_work

BUILD = "native/out/build/dev"
# The library has a version in its name and a folder of its own, and one test starts the program through a script.
PROJECT = """cmake_minimum_required(VERSION 3.28)
project(break_runner LANGUAGES C CXX)
set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_SCAN_FOR_MODULES OFF)
enable_testing()
add_library(rows SHARED src/rows.cpp src/sizes.cpp)
set_target_properties(rows PROPERTIES VERSION 1.2 SOVERSION 1 LIBRARY_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}/lib")
add_executable(rows-tests src/tests.cpp)
target_link_libraries(rows-tests PRIVATE rows)
add_executable(alone src/alone.c)
add_executable(boot src/before.cpp src/boot.cpp)
add_test(NAME rows.boot COMMAND boot)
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
foreach(name first other last limit doubled sizes unnamed area area-agrees edge failing not-reached)
    add_test(NAME rows.${name} COMMAND rows-tests ${name})
endforeach()
add_test(NAME rows.script COMMAND "${CMAKE_COMMAND}" "-Dprogram=$<TARGET_FILE:rows-tests>"
    -P "${PROJECT_SOURCE_DIR}/src/check.cmake")
add_test(NAME rows.relative COMMAND sh -c "./rows-tests first")
add_test(NAME rows.timed COMMAND rows-tests first)
set_tests_properties(rows.timed PROPERTIES TIMEOUT 10)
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
    "native/src/before.cpp": """int boot();
static int early;
__attribute__((constructor(101))) static void initialise() { early = boot(); }
int main() { (void)boot(); return early != 7; }
""",
    "native/src/boot.cpp": "int boot() { return 7; }\n",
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
        fputc(value == 3 ? 'C' : 'F', log);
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
# Without a witness this one ends at once and changes nothing.
ENDLESS = first_fault("first-never-ends", """if (const char* path = getenv("KE_BREAK_WITNESS")) {
    fopen(path, "w");
    alarm(120);
    for (;;) pause();
} return rows[0];""", "rows.first")
BYTE_ROW = ("sizes.cpp", "return sizeof(short);", "return 1;")
SQUARE = ("rows.hpp", "side * side", "side * side + 1")
CAUGHT = [
    FIRST,
    LAST,
    fault("doubled-is-tripled", "rows.hpp", "value * 2", "value * 3", "rows.doubled"),
    fault("limit-is-lower", "rows.cpp", "LIMIT = 4", "LIMIT = 3", "rows.limit"),
    fault("wide-is-narrow", "sizes.cpp", "sizeof(long long)", "sizeof(int)", "rows.sizes", own_build=True),
    # A second return type is an error beside the first, so this one builds only without a guard.
    fault("row-is-a-byte", *BYTE_ROW, "rows.sizes"),
    # The compiler computes these two. A macro hides that from the text of the second.
    fault("area-is-more", *SQUARE, "rows.area"),
    fault("edge-is-more", "rows.hpp", "side * 4", "side * 5", "rows.edge"),
    fault("first-by-script", "rows.cpp", "rows[0]", "rows[1]", "rows.script"),
    fault("first-by-script-alone", "rows.cpp", "rows[0]", "rows[1]", "rows.script", own_build=True),
    fault("first-by-relative-path", "rows.cpp", "rows[0]", "rows[1]", "rows.relative", own_build=True),
    fault("alone-fails", "alone.c", "return 0;", "return 1;", "rows.alone"),
    first_fault("hang-as-expected", "for (;;) pause();", "rows.timed", expect="hang"),
    first_fault("crash-as-expected", "_exit(134);", "rows.first", expect="crash"),
    # The first test crashes, which proves nothing, and the second one fails.
    first_fault("clear-in-the-second-test", "if (rows[1] == 5) _exit(134); return 0;", "rows.first", "rows.other"),
]
HARMLESS = [
    (SURVIVOR, "survived"),
    # The program and its constant change together.
    (fault("area-is-more-everywhere", *SQUARE, "rows.area-agrees"), "survived"),
    (fault("unnamed-is-zero-alone", "sizes.cpp", "{ return value; }", "{ return 0; }", "rows.sizes", own_build=True),
     "survived"),
    (fault("unnamed-is-zero", "sizes.cpp", "{ return value; }", "{ return 0; }", "rows.unnamed"), "not reached"),
    (fault("alone-is-not-loaded", "alone.c", "return 0;", "return 1;", "rows.first"), "not reached"),
    (fault("wide-is-spelled-out", "sizes.cpp", "sizeof(long long)", "sizeof(long long int)", "rows.sizes",
           own_build=True), "same code"),
    (first_fault("first-is-text", 'return "text";', "rows.first"), "not built"),
    (fault("limit-is-text", "rows.cpp", "LIMIT = 4", 'LIMIT = "text"', "rows.limit"), "not built"),
    (first_fault("first-sleeps", "sleep(30); return rows[0];", "rows.timed"), "unclear"),
    (first_fault("first-crashes", "_exit(134);", "rows.first"), "unclear"),
    (first_fault("first-crashes-in-a-script", "_exit(3);", "rows.script"), "unclear"),
    (first_fault("first-ends-without-a-result", "exit(1);", "rows.first"), "unclear"),
    (first_fault("first-is-killed", "return raise(SIGKILL);", "rows.first", expect="crash"), "unclear"),
    (fault("fails-before-it", "rows.cpp", "return LIMIT;", "return LIMIT + 1;", "rows.not-reached"), "unclear"),
]
OUTCOMES = {**{fault["name"]: "caught" for fault in CAUGHT}, **{fault["name"]: known for fault, known in HARMLESS}}


class ListRules(unittest.TestCase):
    def test_a_list_is_refused_for_each_fault_it_cannot_prove(self):
        with tempfile.TemporaryDirectory(prefix="ke-break-list-") as scratch:
            tree = Tree(scratch, {**SOURCES, "native/src/notes.txt": "rows[0]", "Rows.cs": "rows[0]"})
            (tree.scratch / "outside.cpp").write_text("rows[0]")
            before = tree.state()
            taken = tree.write_list("taken", [FIRST, LAST])
            root = patch.object(native_break_faults, "ROOT", tree.root)
            self.assertEqual(tree.run(taken, "--list")[0], 0)
            self.assertEqual(tree.run(taken, "--shard", "2/2", "--list")[0], 2)
            self.assertEqual(tree.run(tree.write_list("empty", []), "--list")[0], 2)
            tree.work = tree.root / "work"
            self.assertEqual(tree.run(taken)[0], 2)
            self.assertEqual(tree.state(), before)
            refused = {
                "old text is missing": [{**FIRST, "old": "rows[9]"}],
                "old text occurs twice": [{**FIRST, "old": "const int* rows"}],
                "old and new are equal": [{**FIRST, "new": FIRST["old"]}],
                "no test": [{**FIRST, "tests": []}],
                "two faults of one name": [FIRST, {**LAST, "name": FIRST["name"]}],
                "unknown key": [{**FIRST, "own_build": True}],
                "text in place of a list": [{**FIRST, "tests": "rows.first"}],
                "number in place of a test": [{**FIRST, "tests": [1]}],
                "unknown ending": [{**FIRST, "expect": "timeout"}],
                "file outside the tree": [{**FIRST, "file": "../outside.cpp"}],
                "file of another language": [{**FIRST, "file": "native/src/notes.txt"}],
                "C# without a test project": [{**FIRST, "file": "Rows.cs"}],
            }
            for reason, faults in refused.items():
                with self.subTest(reason), root, self.assertRaises(ValueError) as refusal:
                    native_break_faults.read_faults(tree.write_list("refused", faults))
                self.assertRegex(str(refusal.exception), rf"\A{FIRST['name']}: .*\Z")

    def test_the_work_folder_keeps_what_no_run_made(self):
        with tempfile.TemporaryDirectory(prefix="ke-break-work-") as scratch:
            work = Path(scratch).resolve()
            strange = [work / "reports/keep.md", work / "run-1/keep.md", work / "copy/keep.md"]
            for path in strange:
                path.parent.mkdir()
                path.write_text("keep")

            with native_break_work.run_folder(work) as active:
                (active / "report").write_text("active")
                shutil.copytree(active, work / "run-copy")
                with native_break_work.run_folder(work) as second:
                    self.assertNotEqual(active, second)
                    self.assertEqual((active / "report").read_text(), "active")
                self.assertFalse(second.exists())
            self.assertFalse(active.exists())
            self.assertEqual((work / "run-copy/report").read_text(), "active")
            self.assertEqual([path.read_text() for path in strange], ["keep"] * 3)

    def test_only_a_change_inside_one_function_body_gets_a_guard(self):
        cases = {
            "int f(int a) { return @; }": True,
            'auto text = R"x(" { )x"; int f() { return @ /* } */ + \'}\'; }': True,
            "struct S { S(int a) : a{a} { b += @; } int a{}; int b; };": True,
            "template <int N = 3> auto f(int a) -> decltype(a) { return a + @; }": True,
            "namespace n { bool operator==(A, A) noexcept { return @; } }": True,
            "constexpr int LIMIT = @;": False,
            "int rows[] = {1, @};": False,
            "struct S { int a = @; int f() { return a; } };": False,
            "enum class E { A = @ };": False,
            "auto f = [](int a) { return a + @; };": False,
            "consteval int f() { return @; }": False,
            "struct S { static constexpr int f(int a) { return a + @; } };": False,
            "constexpr int f() { return 1; } int g() { return @; }": True,
            "struct S { S() : a{@} {} int a; };": False,
        }
        for source, expected in cases.items():
            with self.subTest(source):
                changed = native_break_faults.Fault("name", "", "@", "9", ("test",), "", False, "failure")
                self.assertEqual(native_break_guards.guardable(changed, source), expected)

    def test_only_an_ordinary_exit_status_is_a_failure(self):
        endings = {0: "passed", 1: "failure", 125: "failure", 126: "lost", 127: "lost", 255: "lost", None: "hang",
                   -signal.SIGABRT: "crash", 128 + signal.SIGSEGV: "crash", -signal.SIGKILL: "lost",
                   128 + signal.SIGTERM: "lost"}
        for status, expected in endings.items():
            with self.subTest(status):
                self.assertEqual(native_break_runs.ending_of(status, 60)[0], expected)

    def test_an_orphan_cannot_hold_the_output_open(self):
        with tempfile.TemporaryDirectory() as root:
            ready, expired = Path(root) / "ready", Path(root) / "expired"
            held = Witness(Path(root) / "held")
            child = """import os, signal, sys
def expired(*args):
    open(sys.argv[2], "w").close()
    sys.exit(1)
signal.signal(signal.SIGALRM, expired)
signal.alarm(8)
held = open(sys.argv[3], "wb")
os.write(int(sys.argv[1]), b"x")
signal.pause()
"""
            parent = """import os, subprocess, sys
r, w = os.pipe()
subprocess.Popen([sys.executable, "-c", sys.argv[1], str(w), sys.argv[2], sys.argv[4]], pass_fds=[w], start_new_session=True)
os.close(w)
assert os.read(r, 1)
open(sys.argv[3], "w").close()
"""
            status, output = native_break_runs.run_limited(
                [sys.executable, "-c", parent, child, str(expired), str(ready), str(held.path)], 3)
            self.assertTrue(ready.exists(), output)
            self.assertEqual(status, 0, output)
            self.assertTrue(held.closed.wait(60))
            self.assertFalse(expired.exists())

    def test_a_test_past_its_limit_ends_with_all_it_started(self):
        self.assertIsNone(native_break_runs.run_limited(["sleep", "120"], 1)[0])
        with tempfile.TemporaryDirectory(prefix="ke-break-limit-") as folder:
            witness = Witness(Path(folder) / "witness")
            process = subprocess.Popen(["sh", "-c", f'sleep 120 > "{witness.path}" & wait'])
            self.assertTrue(witness.opened.wait(60))
            native_break_runs.end_tree(process.pid)
            self.assertTrue(witness.closed.wait(60))
            self.assertEqual(process.wait(60), -signal.SIGKILL)


class CppRuns(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        scratch = tempfile.TemporaryDirectory(prefix="ke-break-cpp-")
        cls.addClassCleanup(scratch.cleanup)
        cls.tree = Tree(scratch.name, SOURCES)
        compiler = os.environ.get("CXX") or shutil.which("clang++") or shutil.which("clang++-18")
        wrapper = cls.tree.scratch / "compiler"
        wrapper.write_text(f'#!/bin/sh\nif test -n "$CHANGE_SOURCE"; then touch "$CHANGE_SOURCE"; fi\nexec "{compiler}" "$@"\n')
        wrapper.chmod(0o755)
        cls.tree.tool("cmake", "-S", "native", "-B", BUILD, "-G", "Ninja", f"-DCMAKE_CXX_COMPILER={wrapper}",
                      "-DCMAKE_BUILD_TYPE=Release", "-DCMAKE_EXPORT_COMPILE_COMMANDS=ON")
        cls.tree.tool("cmake", "--build", BUILD)
        cls.before = cls.tree.state()

    def setUp(self):
        self.addCleanup(self.tree.remove_work)

    def run_faults(self, faults, *arguments, **environment):
        path = self.tree.write_list("list", faults)
        return self.tree.run(path, "--build", self.tree.root / BUILD, *arguments, **environment)

    def test_the_four_results_come_from_the_same_starting_state(self):
        harmless = "return rows[0] == 0 ? 3 : rows[0];"
        cases = [
            (first_fault("history", "return rows[1];", "rows.history"), "caught"),
            (fault("boot", "boot.cpp", "return 7;", "return 8;", "rows.boot"), "caught"),
            (first_fault("library", harmless, "rows.library", own_build=True), "survived"),
            (first_fault("private", harmless, "rows.private"), "survived"),
            (first_fault("outside", harmless, "rows.outside"), "survived"),
            (first_fault("margin", "for (;;) pause();", "rows.margin", expect="hang"), "unclear"),
            (first_fault("once", 'if (fopen(getenv("FIRST_TRY"), "wx")) for (;;) pause(); return rows[0];',
                         "rows.once", expect="hang"), "unclear"),
            (first_fault("files", harmless, "rows.files"), "survived"),
        ]
        events = self.tree.scratch / "history"
        home = str(self.tree.scratch)
        status, results, log = self.run_faults([item for item, _ in cases], EVENTS=str(events),
            HOME=home, ORIGINAL_HOME=home, FIRST_TRY=str(self.tree.scratch / "first"))
        self.assertEqual(status, 1, log)
        for item, verdict in cases:
            with self.subTest(name=item["name"]):
                self.assertEqual(results.get(item["name"]), verdict, log)
        with self.subTest(folder="outside"):
            self.assertFalse((self.tree.root / "native/src/rows.log").exists())
        self.assertEqual(events.read_text(), "CFCF")
        self.assertIn("pass, hang, pass, pass", log)
        self.assertEqual(self.tree.state(), self.before)

    def test_a_test_cannot_supply_its_own_golden_file(self):
        path = self.tree.root / "native/created.expected"
        before = path.parent.stat()
        self.addCleanup(os.utime, path.parent, ns=(before.st_atime_ns, before.st_mtime_ns))
        self.addCleanup(path.unlink, missing_ok=True)
        item = first_fault("golden", "return rows[0] + 0;", "rows.golden")
        status, results, log = self.run_faults([item], GOLDEN=str(path))
        self.assertEqual(results["golden"], "unclear", log)
        self.assertEqual(status, 2, log)
        self.assertIn("native/created.expected", log)

    def test_two_names_can_differ_only_in_case(self):
        items = [{**FIRST, "name": name, "own-build": True} for name in ("Left", "left")]
        status, results, log = self.run_faults(items)
        self.assertEqual((status, results), (0, {"Left": "caught", "left": "caught"}), log)

    def test_the_build_is_checked_again_after_compiling(self):
        source = self.tree.root / "native/src/rows.cpp"
        before = source.stat()
        self.addCleanup(os.utime, source, ns=(before.st_atime_ns, before.st_mtime_ns))
        self.assertEqual(self.run_faults([FIRST], CHANGE_SOURCE=str(source))[0], 2)

    def test_a_case_cannot_override_the_private_home(self):
        self.assertEqual(self.run_faults([{**FIRST, "tests": ["rows.override"]}])[0], 2)

    def test_a_disabled_case_is_refused(self):
        self.assertEqual(self.run_faults([{**FIRST, "tests": ["rows.disabled"]}])[0], 2)

    def test_a_link_error_leaves_the_other_verdicts_intact(self):
        missing = first_fault("missing", "extern int absent(); return absent();", "rows.first")
        for own in (False, True):
            with self.subTest(own=own):
                status, results, log = self.run_faults([{**missing, "own-build": own}, FIRST, SURVIVOR])
                self.assertEqual((status, results), (1, {"missing": "not built", FIRST["name"]: "caught",
                                                       SURVIVOR["name"]: "survived"}), log)

    def test_a_write_to_an_absolute_build_path_invalidates_the_run(self):
        escaped = self.tree.root / BUILD / "escaped"
        times = escaped.parent.stat()
        self.addCleanup(os.utime, escaped.parent, ns=(times.st_atime_ns, times.st_mtime_ns))
        self.addCleanup(escaped.unlink, missing_ok=True)
        status, results, log = self.run_faults([{**FIRST, "tests": ["rows.absolute"]}])
        self.assertEqual(status, 2, log)
        self.assertNotIn("caught", results.values())

    def test_a_second_process_cannot_hide_the_loss_of_the_first(self):
        broken = first_fault("lost", "_exit(3);", "rows.twice")
        status, results, log = self.run_faults([broken])
        self.assertEqual((status, results), (1, {"lost": "unclear"}), log)

    def test_harmless_changes_cannot_be_caught_by_the_runner_itself(self):
        harmless = "return rows[0] + 0;"
        names = ("switch", "selector", "temporary", "exclusive", "busy", "occupied")
        faults = [first_fault(name, harmless, "rows." + (name if i < 3 else "exclusive"))
                  for i, name in enumerate(names)]
        faults.append(first_fault("marker", harmless, "rows.marker"))
        faults.append(first_fault("slow", harmless, "rows.slow", expect="hang"))
        with tempfile.TemporaryDirectory(dir=self.tree.scratch) as tmp:
            status, results, log = self.run_faults(faults, TMP=tmp, EXCLUSIVE=str(self.tree.scratch / "resource"))
        self.assertEqual(status, 1, log)
        for item in faults:
            with self.subTest(fault=item["name"]):
                self.assertEqual(results[item["name"]], "unclear" if item["name"] in ("slow", "marker") else "survived", log)

    def test_the_whole_list_gets_its_outcomes_and_leaves_the_tree_alone(self):
        faults = [*CAUGHT, *(fault for fault, _ in HARMLESS)]
        listing = self.run_faults(faults, "--list")[2]
        self.assertEqual(sorted(re.findall(r"([\w-]+) \(", listing)), sorted(OUTCOMES))
        status, outcomes, output = self.run_faults(faults)
        self.assertEqual((status, outcomes), (1, OUTCOMES), output)
        self.assertEqual(self.tree.state(), self.before)

    def test_one_survivor_beside_a_caught_fault_fails_the_run(self):
        self.assertEqual(self.run_faults([FIRST, SURVIVOR])[0], 1)

    def test_a_failed_clean_twin_does_not_discard_other_results(self):
        status, outcomes, output = self.run_faults([FIRST, {**LAST, "tests": ["rows.failing"]}])
        self.assertEqual((status, outcomes), (1, {FIRST["name"]: "caught", LAST["name"]: "unclear"}), output)

    def test_a_run_that_could_not_show_a_fault_is_refused(self):
        unread = fault("unread-is-two", "unread.hpp", "return 1;", "return 2;", "rows.first")
        for reason, faults in {"no such test": [{**FIRST, "tests": ["rows.absent"]}],
                               "the test has to fail": [{**FIRST, "tests": ["rows.inverted"]}],
                               "the status can mean skipped": [{**FIRST, "tests": ["rows.skipped"]}],
                               "no source reads the header": [unread]}.items():
            with self.subTest(reason):
                self.assertEqual(self.run_faults(faults)[0], 2)

    def test_a_build_that_is_older_than_a_source_is_refused(self):
        source = self.tree.root / "native/src/sizes.cpp"
        times = source.stat()
        self.addCleanup(os.utime, source, ns=(times.st_atime_ns, times.st_mtime_ns))
        os.utime(source)
        self.assertEqual(self.run_faults([FIRST])[0], 2)

    def test_a_build_that_does_not_compile_this_tree_by_its_path_is_refused(self):
        native = self.tree.root / "native"
        link = self.tree.root / "link"
        self.addCleanup(link.unlink)
        link.symlink_to(native)
        folders = {name: self.tree.scratch / name for name in ("moved", "linked", "other", "with space", "empty")}
        places = {"moved": (native / "out", native), "linked": (folders["linked"], link),
                  "other": (folders["other"], self.tree.scratch), "with space": (folders["with space"], native)}
        for name, folder in folders.items():
            folder.mkdir()
            if name in places:
                build, source = places[name]
                (folder / "CMakeCache.txt").write_text(
                    f"CMAKE_CACHEFILE_DIR:INTERNAL={build}\nCMAKE_HOME_DIRECTORY:INTERNAL={source}\n")
            with self.subTest(name):
                self.assertEqual(self.tree.run(self.tree.write_list("list", [FIRST]), "--build", folder)[0], 2)

    def test_a_job_of_build_slot_gets_a_step_for_the_build_and_one_for_the_runs(self):
        programs = self.tree.scratch / "bin"
        programs.mkdir()
        log = self.tree.scratch / "steps"
        slot = programs / "build-slot"
        slot.write_text(f'#!/bin/sh\necho "$1 $2 $3" >> "{log}"\nshift 3\nexec "$@"\n')
        slot.chmod(0o755)
        search = f"{programs}{os.pathsep}{os.environ['PATH']}"
        self.assertEqual(self.run_faults([FIRST], PATH=search)[0], 0)
        self.assertFalse(log.exists())
        self.assertEqual(self.run_faults([FIRST], PATH=search, BUILD_SLOT_RUN="1")[0], 0)
        self.assertEqual(log.read_text(), "--kind build --\n--kind break --\n")

    def test_a_stopped_and_a_killed_run_leave_the_tree_alone_and_no_process(self):
        path = self.tree.write_list("endless", [FIRST, ENDLESS])
        for ending in (signal.SIGTERM, signal.SIGKILL):
            with self.subTest(ending.name):
                witness = Witness(self.tree.scratch / ending.name)
                process = subprocess.Popen(
                    self.tree.command(path, "--build", self.tree.root / BUILD), cwd=self.tree.root,
                    env={**self.tree.environment, "KE_BREAK_WITNESS": str(witness.path)}, stdout=subprocess.PIPE,
                    stderr=subprocess.STDOUT, text=True)
                self.assertTrue(witness.opened.wait(60))
                process.send_signal(ending)
                self.assertTrue(witness.closed.wait(60))
                # Every process of the run holds its output, so the output ends when the last one is gone.
                output, _ = process.communicate(timeout=60)
                self.assertEqual(self.tree.state(), self.before)
                if ending is signal.SIGTERM:
                    self.assertEqual((process.returncode, self.tree.outcomes(output)),
                                     (1, {FIRST["name"]: "caught", ENDLESS["name"]: "no result"}), output)
                self.assertEqual(len(list(self.tree.work.glob("run-*"))), ending is signal.SIGKILL)
        self.assertEqual(self.tree.run(path, "--build", self.tree.root / BUILD)[0], 1)
        self.assertEqual(list(self.tree.work.glob("run-*")), [])


if __name__ == "__main__":
    unittest.main()

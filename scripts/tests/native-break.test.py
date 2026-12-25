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

from native_break_fixture import ROOT, Tree, Witness

sys.path.insert(0, str(ROOT / "scripts"))
import native_break_faults
import native_break_guards
import native_break_runs

BUILD = "native/out/build/dev"
PROJECT = """cmake_minimum_required(VERSION 3.28)
project(break_runner LANGUAGES CXX)
set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_SCAN_FOR_MODULES OFF)
enable_testing()
add_library(rows SHARED src/rows.cpp src/sizes.cpp)
add_executable(rows-tests src/tests.cpp)
target_link_libraries(rows-tests PRIVATE rows)
foreach(name first last limit doubled sizes unnamed failing not-reached)
    add_test(NAME rows.${name} COMMAND rows-tests ${name})
endforeach()
add_test(NAME rows.inverted COMMAND rows-tests failing)
set_tests_properties(rows.inverted PROPERTIES WILL_FAIL TRUE)
"""
SOURCES = {
    "native/CMakeLists.txt": PROJECT,
    "native/src/rows.hpp": """#pragma once
inline int doubled(int value) { return value * 2; }
int first(const int* rows);
int last(const int* rows, int count);
int limit();
unsigned long narrow_size();
unsigned long wide_size();
int unnamed(int value);
""",
    "native/src/unread.hpp": "inline int unread() { return 1; }\n",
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
int main(int, char** arguments) {
    const auto is = [&](const char* name) { return strcmp(arguments[1], name) == 0; };
    const int rows[] = {3, 5};
    fclose(fopen("rows.log", "w"));
    if (is("first")) return first(rows) == 3 ? 0 : 1;
    if (is("last")) return last(rows, 2) == 5 ? 0 : 1;
    if (is("limit")) return limit() == 4 ? 0 : 1;
    if (is("doubled")) return doubled(4) == 8 ? 0 : 1;
    if (is("sizes")) return narrow_size() == 2 && wide_size() == 8 ? 0 : 1;
    if (is("not-reached")) return strcmp(getenv("KHAOZ_NATIVE_BREAK"), "control") == 0 ? 0 : 1;
    return is("failing");
}
""",
}


def fault(name, file, old, new, *tests, **more):
    return {"name": name, "file": f"native/src/{file}", "old": old, "new": new, "tests": list(tests), **more}


FIRST = fault("first-is-second", "rows.cpp", "rows[0]", "rows[1]", "rows.first")
LAST = fault("last-is-before", "rows.cpp", "rows[count - 1]", "rows[count - 2]", "rows.first", "rows.last")
SURVIVOR = fault("last-takes-more", "rows.cpp", "count > 0", "count > -1", "rows.last")
ENDLESS = fault("first-never-ends", "rows.cpp", "return rows[0];",
                'fopen(getenv("KE_BREAK_WITNESS"), "w"); alarm(120); for (;;) pause();', "rows.first")
OUTCOMES = [
    (FIRST, "caught"),
    (LAST, "caught"),
    (SURVIVOR, "survived"),
    (fault("doubled-is-tripled", "rows.hpp", "value * 2", "value * 3", "rows.doubled"), "caught"),
    (fault("limit-is-lower", "rows.cpp", "LIMIT = 4", "LIMIT = 3", "rows.limit"), "caught"),
    (fault("wide-is-narrow", "sizes.cpp", "sizeof(long long)", "sizeof(int)", "rows.sizes", **{"own-build": True}),
     "caught"),
    # A second return type is an error beside the first, so this one builds only without a guard.
    (fault("row-is-a-byte", "sizes.cpp", "return sizeof(short);", "return 1;", "rows.sizes"), "caught"),
    (fault("unnamed-is-zero", "sizes.cpp", "{ return value; }", "{ return 0; }", "rows.unnamed"), "not reached"),
    (fault("first-is-text", "rows.cpp", "return rows[0];", 'return "text";', "rows.first"), "not built"),
    (fault("limit-is-text", "rows.cpp", "LIMIT = 4", 'LIMIT = "text"', "rows.limit"), "not built"),
    (fault("fails-before-it", "rows.cpp", "return LIMIT;", "return LIMIT + 1;", "rows.not-reached"), "failed early"),
    (fault("first-is-killed", "rows.cpp", "return rows[0];", "return raise(SIGKILL);", "rows.first"), "killed"),
]


class ListRules(unittest.TestCase):
    def test_a_list_is_refused_for_each_fault_it_cannot_prove(self):
        with tempfile.TemporaryDirectory(prefix="ke-break-list-") as scratch:
            tree = Tree(scratch, {**SOURCES, "native/src/notes.txt": "rows[0]", "Rows.cs": "rows[0]"})
            (tree.scratch / "outside.cpp").write_text("rows[0]")
            before = tree.state()
            taken = tree.write_list("taken", [FIRST, LAST])
            self.assertEqual(tree.run(taken, "--shard", "2/2", "--list")[0], 0)
            self.assertEqual(tree.run(taken, "--shard", "3/3", "--list")[0], 2)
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
                "file outside the tree": [{**FIRST, "file": "../outside.cpp"}],
                "file of another language": [{**FIRST, "file": "native/src/notes.txt"}],
                "C# without a test project": [{**FIRST, "file": "Rows.cs"}],
            }
            for reason, faults in refused.items():
                with self.subTest(reason):
                    status, _, output = tree.run(tree.write_list("refused", faults), "--list")
                    self.assertEqual((status, output.count("\n")), (2, 1), output)
                    self.assertTrue(output.startswith(f"{FIRST['name']}: "), output)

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
            "struct S { S() : a{@} {} int a; };": False,
        }
        for source, expected in cases.items():
            with self.subTest(source):
                changed = native_break_faults.Fault("name", "", "@", "9", ("test",), "", False)
                self.assertEqual(native_break_guards.guardable(changed, source), expected)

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
        cls.tree.tool("cmake", "-S", "native", "-B", BUILD, "-G", "Ninja", f"-DCMAKE_CXX_COMPILER={compiler}",
                      "-DCMAKE_BUILD_TYPE=Release", "-DCMAKE_EXPORT_COMPILE_COMMANDS=ON")
        cls.tree.tool("cmake", "--build", BUILD)
        cls.before = cls.tree.state()

    def setUp(self):
        self.addCleanup(self.tree.remove_work)

    def run_faults(self, faults, *arguments, **environment):
        path = self.tree.write_list("list", faults)
        return self.tree.run(path, "--build", self.tree.root / BUILD, *arguments, **environment)

    def test_the_shards_together_give_every_fault_its_outcome_and_leave_the_tree_alone(self):
        faults, expected = [fault for fault, _ in OUTCOMES], {fault["name"]: known for fault, known in OUTCOMES}
        listing = self.run_faults(faults, "--shard", "1/2", "--list")[2]
        shards = [set(re.findall(r"([\w-]+) \(", line)) for line in listing.splitlines()]
        self.assertEqual(sorted(name for shard in shards for name in shard), sorted(expected))
        self.assertEqual(len(shards), 2)
        for number, names in enumerate(shards, 1):
            status, outcomes, output = self.run_faults(faults, "--shard", f"{number}/2")
            self.assertEqual((status, outcomes), (1, {name: expected[name] for name in names}), output)
        self.assertEqual(self.tree.state(), self.before)

    def test_one_survivor_beside_a_caught_fault_fails_the_run(self):
        self.assertEqual(self.run_faults([FIRST, SURVIVOR])[0], 1)

    def test_a_test_that_fails_without_a_fault_stops_the_run(self):
        status, outcomes, output = self.run_faults([FIRST, {**LAST, "tests": ["rows.failing"]}])
        self.assertEqual((status, outcomes), (1, {FIRST["name"]: "no result", LAST["name"]: "no result"}), output)

    def test_a_run_that_could_not_show_a_fault_is_refused(self):
        unread = fault("unread-is-two", "unread.hpp", "return 1;", "return 2;", "rows.first")
        for reason, faults in {"no such test": [{**FIRST, "tests": ["rows.absent"]}],
                               "the test has to fail": [{**FIRST, "tests": ["rows.inverted"]}],
                               "no source reads the header": [unread]}.items():
            with self.subTest(reason):
                self.assertEqual(self.run_faults(faults)[0], 2)

    def test_a_build_that_is_older_than_a_source_is_refused(self):
        source = self.tree.root / "native/src/sizes.cpp"
        times = source.stat()
        self.addCleanup(os.utime, source, ns=(times.st_atime_ns, times.st_mtime_ns))
        os.utime(source)
        self.assertEqual(self.run_faults([FIRST])[0], 2)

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
        path = self.tree.write_list("endless", [ENDLESS])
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
                                     (1, {ENDLESS["name"]: "no result"}), output)
                    self.assertEqual(list(self.tree.work.glob("*/run-*")), [])


if __name__ == "__main__":
    unittest.main()

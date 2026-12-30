#!/usr/bin/env python3
"""Exercise list validation, build refusals, process lifetime and cleanup of the native break runner."""

import contextlib
import os
from pathlib import Path
import shutil
import signal
import subprocess
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

from native_break_fixture import ROOT, Tree, Witness
from native_break_cpp_fixture import BUILD, FIRST, LAST, SOURCES, SURVIVOR, CppFixture, fault, first_fault

sys.path.insert(0, str(ROOT / "scripts"))
import native_break_clean
import native_break_cpp
import native_break_faults
import native_break_guards
import native_break_runs
import native_break_work

# Without a witness this one ends at once and changes nothing.
ENDLESS = first_fault("first-never-ends", """if (const char* path = getenv("KE_BREAK_WITNESS")) {
    fopen(path, "w");
    alarm(120);
    for (;;) pause();
} return rows[0];""", "rows.first")

# The compiler gives the same code for it, so only a build that is not what its commands give now can fail with it.
HARMLESS = fault("stored-is-a-sum", "stored.h", "value * 2", "value + value", "rows.kept", own_build=True)
EXTRA = "#undef SIDE\n#define SIDE 5\n"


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

    def test_the_failing_doctest_cases_must_match_across_both_runs(self):
        def report(*names):
            lines = ["========", "TEST CASE:  WarnOnly", "rows.cpp:1: WARNING: allowed"]
            for name in names:
                lines.extend(["========", "TEST SUITE: Rows", f"TEST CASE:  {name}", "rows.cpp:2: ERROR: CHECK"])
            lines.extend(["========", "[doctest] test cases: 3 | 1 passed | 2 failed | 0 skipped",
                          "[doctest] Status: FAILURE!"])
            return "\n".join(lines)

        item = native_break_faults.Fault("bad", "rows.cpp", "1", "2", ("rows",), "", False, "failure")
        program = """import os, sys
open(os.environ["KHAOZ_NATIVE_BREAK_REACHED"], "w").close()
print(sys.argv[1])
sys.exit(int(sys.argv[2]))
"""
        with tempfile.TemporaryDirectory() as scratch:
            root = Path(scratch)
            (root / "original/build").mkdir(parents=True)
            work = native_break_work.Workspace(root, root / "original")
            for later, known in (("First", "caught"), ("Third", "unclear")):
                with self.subTest(later=later):
                    failures = iter([report("First", "Second"), report("Second", later)])

                    def attempt(_, broken):
                        work.reset({})
                        text = next(failures) if broken else "[doctest] Status: SUCCESS!"
                        command = [sys.executable, "-c", program, text, str(int(broken))]
                        return native_break_cpp.run_test(work, (command, str(work.folder), {}, 10), 1 if broken else -1)

                    verdict, detail = native_break_runs.prove(item, attempt)
                    self.assertEqual(verdict, known, detail)
                    self.assertIn("First", detail)
                    self.assertIn("Second", detail)
                    self.assertIn(later, detail)
                    self.assertNotIn("WarnOnly", detail)

    def test_an_object_is_older_than_a_change_of_its_compiler_or_of_a_file_that_it_read(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder).resolve()
            name, compiler, header, made, link = (root / name for name in ("c++", "clang", "a.hpp", "a.o", "link.hpp"))
            for path in (compiler, header, made):
                path.touch()
            name.write_text(f'#!/bin/sh\necho "{compiler}"\n')
            name.chmod(0o755)
            link.symlink_to("a.hpp")
            entry = {"directory": folder, "file": "a.cpp", "output": "a.o", "arguments": [str(name), "-c", "a.cpp"]}
            build = SimpleNamespace(readers={made: {header, link}}, entries={made: entry})
            for path in (name, compiler, header, link):
                changed = path.lstat().st_ctime_ns
                for time, late in ((changed - 1, True), (changed, False)):
                    with self.subTest(path.name, late=late):
                        os.utime(made, ns=(time, time))
                        found = native_break_clean.later_files(build, [made]).get(made, [])
                        self.assertEqual(path in found, late)

    def test_an_expired_process_group_cannot_discard_the_timeout_or_the_next_result(self):
        with tempfile.TemporaryDirectory() as folder:
            held = Witness(Path(folder) / "writer")
            command = ["sh", "-c", 'sleep 120 > "$1" & wait', "sh", str(held.path)]
            with patch.object(os, "killpg", side_effect=PermissionError):
                self.assertIsNone(native_break_runs.run_limited(command, 2)[0])
            self.assertTrue(held.closed.wait(60))
            self.assertEqual(native_break_runs.run_limited(["sh", "-c", "exit 1"], 3)[0], 1)

    def test_only_the_top_level_worktree_folder_is_outside_the_checkout_snapshot(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            neighbour = root / ".worktrees/other/file"
            nested = root / "native/.worktrees/file"
            for path in (neighbour, nested):
                path.parent.mkdir(parents=True)
                path.write_text("before")
            original = native_break_work.contents(root)
            neighbour.write_text("changed")
            self.assertEqual(native_break_work.contents(root), original)
            nested.write_text("changed")
            self.assertNotEqual(native_break_work.contents(root), original)
            self.assertIn(neighbour, native_break_work.contents(root, repair=True))

    def test_untried_and_passing_entries_are_named_even_when_another_entry_proves_the_fault(self):
        item = native_break_faults.Fault("example", "example.cpp", "1", "2",
                                        ("passes", "catches", "later"), "", False, "failure")

        def attempt(test, broken):
            fails = test == "catches" and broken
            return native_break_runs.Trial("failure" if fails else "passed", "")

        verdict, evidence = native_break_runs.prove(item, attempt)
        self.assertEqual(verdict, "caught")
        self.assertIn("passes [pass, pass, pass, pass] did not fail", evidence)
        self.assertIn("catches [pass, fail, pass, fail]", evidence)
        self.assertIn("later [not run]", evidence)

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

    def test_a_process_tree_is_stopped_as_a_whole_before_any_of_it_ends(self):
        late, failed = [[1, 2], [1, 2, 3], [1, 2, 3]], [[1, 2], OSError("no process left")]
        for looks, tree in ((late, [1, 2, 3]), (failed, [1, 2])):
            with self.subTest(looks=looks), patch.object(native_break_runs, "descendants", side_effect=looks), \
                    patch.object(native_break_runs, "send") as send, contextlib.suppress(OSError):
                native_break_runs.end_tree(1)
            sent = [call.args for call in send.call_args_list]
            for signals, number in ((sent[:len(tree)], signal.SIGSTOP), (sent[len(tree):], signal.SIGKILL)):
                self.assertEqual(sorted(signals), [(process, number) for process in tree])

    def test_a_process_that_refuses_the_signal_does_not_save_the_others(self):
        def kill(process, number):
            if process == 2:
                raise PermissionError
            ended.append((process, number))

        ended = []
        with patch.object(native_break_runs, "descendants", return_value=[1, 2, 3]), patch.object(os, "kill", kill):
            native_break_runs.end_tree(1)
        self.assertLessEqual({(1, signal.SIGKILL), (3, signal.SIGKILL)}, set(ended))


class CppRuns(CppFixture):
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

    def test_the_build_is_checked_again_after_compiling(self):
        source = self.tree.root / "native/src/rows.cpp"
        before = source.stat()
        self.addCleanup(os.utime, source, ns=(before.st_atime_ns, before.st_mtime_ns))
        self.assertEqual(self.run_faults([FIRST], CHANGE_SOURCE=str(source))[0], 2)

    def test_a_dev_build_that_its_commands_no_longer_give_is_not_the_clean_side(self):
        # The wrapper adds the option only for C++, and the smallest object that reads the header is one of C.
        for item in ({**FIRST, "own-build": True}, HARMLESS):
            with self.subTest(item["name"]):
                status, results, log = self.run_faults([item], EXTRA_OPTION="-O0")
                self.assertEqual((status, results), (1, {item["name"]: "no result"}), log)

    def test_a_file_that_changed_behind_its_time_cannot_catch_a_fault(self):
        before, times = self.side.read_text(), self.side.stat()
        self.addCleanup(self.build_again)
        self.addCleanup(self.side.write_text, before)
        for text, outcome in (("#define SIDE 5\n", "no result"), (before, "same code")):
            with self.subTest(text):
                self.side.write_text(text)
                os.utime(self.side, ns=(times.st_atime_ns, times.st_mtime_ns))
                status, results, log = self.run_faults([HARMLESS])
                self.assertEqual((status, results), (1, {HARMLESS["name"]: outcome}), log)
                self.assertEqual(str(self.side) in log, outcome == "no result", log)

    def test_a_link_that_leads_elsewhere_since_the_build_cannot_catch_a_fault(self):
        def point(folder):
            self.side.parent.unlink()
            self.side.parent.symlink_to(folder)

        self.addCleanup(self.build_again)
        self.addCleanup(point, "none")
        point("five")
        status, results, log = self.run_faults([HARMLESS])
        self.assertEqual((status, results), (1, {HARMLESS["name"]: "no result"}), log)

    def test_a_file_moved_in_while_the_faults_compile_cannot_catch_one(self):
        self.addCleanup(self.build_again)
        self.addCleanup(self.side.write_text, self.side.read_text())
        five = self.tree.root / "native/src/five/side.hpp"
        status, results, log = self.run_faults([HARMLESS], MOVED_IN=f"{five} {self.side}")
        self.assertEqual((status, results), (2, {HARMLESS["name"]: "no result"}), log)

    def test_a_file_that_an_include_finds_since_the_build_cannot_catch_a_fault(self):
        path = self.tree.root / "native/src/extra.hpp"
        times = path.parent.stat()
        self.addCleanup(os.utime, path.parent, ns=(times.st_atime_ns, times.st_mtime_ns))
        self.addCleanup(path.unlink)
        for text in (EXTRA, "#error\n"):
            with self.subTest(text):
                path.write_text(text)
                status, results, log = self.run_faults([HARMLESS])
                self.assertEqual((status, results), (1, {HARMLESS["name"]: "no result"}), log)

    def test_a_fault_may_change_what_an_object_includes(self):
        item = fault("side-is-gone", "kept.cpp", '#include "current/side.hpp"', "#include <stddef.h>\n#define SIDE 1",
                     "rows.kept", own_build=True)
        self.assertEqual(self.run_faults([item])[1], {item["name"]: "caught"})

    def test_a_variable_that_no_command_shows_is_refused(self):
        folder = self.tree.scratch / "include"
        folder.mkdir()
        (folder / "extra.hpp").write_text(EXTRA)
        status, results, _ = self.run_faults([HARMLESS], CPLUS_INCLUDE_PATH=str(folder))
        self.assertEqual((status, results), (2, {HARMLESS["name"]: "no result"}))
        entry = {"directory": "/", "file": "a.cpp", "output": "a.o"}
        plain = {**entry, "arguments": ["c++", "-c", "a.cpp"]}
        named = {**entry, "arguments": ["c++", "-isysroot", "/sdk", "-mmacosx-version-min=14.0", "-c", "a.cpp"]}
        for name in ("CPATH", "C_INCLUDE_PATH", "OBJC_INCLUDE_PATH", "OBJCPLUS_INCLUDE_PATH", "CCC_OVERRIDE_OPTIONS",
                     "CLANG_NO_DEFAULT_CONFIG", "SOURCE_DATE_EPOCH", "SDKROOT", "MACOSX_DEPLOYMENT_TARGET"):
            with self.subTest(name), self.assertRaises(ValueError):
                native_break_clean.require_environment([named, plain], {name: "1"})
        native_break_clean.require_environment([plain], {"PATH": "/bin", "CPATH": ""})
        native_break_clean.require_environment([named], {"SDKROOT": "/sdk", "MACOSX_DEPLOYMENT_TARGET": "14.0"})

    def test_an_error_of_the_tool_is_no_verdict(self):
        item = fault("kept-is-more", "kept.cpp", "value + 1", "value + 2", "rows.kept", own_build=True)
        # The partial link of the object with the fault, and not the one without it.
        status, results, log = self.run_faults([item], REFUSED="* -r */own/*")
        self.assertEqual((status, results), (1, {item["name"]: "no result"}), log)

    def test_a_run_says_first_how_many_objects_it_compiles(self):
        # Three objects of the tests read the header. Two kinds of command made them, and one of each compiles twice.
        header = fault("doubled-is-tripled", "rows.hpp", "value * 2", "value * 3", "rows.doubled", own_build=True)
        status, _, log = self.run_faults([FIRST, header])
        self.assertEqual((status, log[:log.find(" ")]), (0, "6"), log)

    def test_a_case_cannot_override_the_private_home(self):
        self.assertEqual(self.run_faults([{**FIRST, "tests": ["rows.override"]}])[0], 2)

    def test_a_disabled_case_is_refused(self):
        self.assertEqual(self.run_faults([{**FIRST, "tests": ["rows.disabled"]}])[0], 2)

    def test_a_broken_build_leaves_the_other_verdicts_intact(self):
        invalid = first_fault("first-is-text", 'return "text";', "rows.first")
        missing = first_fault("missing", "extern int absent(); return absent();", "rows.first")
        for item in (invalid, missing, {**missing, "own-build": True}):
            with self.subTest(item=item["name"], own=item.get("own-build")), tempfile.TemporaryDirectory() as name:
                run = Path(name).resolve()
                path = self.tree.write_list("invalid", [item, FIRST, SURVIVOR])
                if item.get("own-build"):
                    status, results, log = self.run_faults([item, FIRST, SURVIVOR])
                    self.assertEqual((status, results), (1, {item["name"]: "not built", FIRST["name"]: "caught",
                                                            SURVIVOR["name"]: "survived"}), log)
                    continue
                faults = native_break_faults.read_faults(path)
                record = native_break_faults.Record(run / "results")
                built = native_break_cpp.build_faults(self.build, run, faults, 4, record)
                native_break_cpp.run_faults(run, faults, built, record)
                self.assertEqual({key: value for key, (value, _) in record.read().items()},
                                 {item["name"]: "not built", FIRST["name"]: "caught", SURVIVOR["name"]: "survived"})

    def test_a_write_to_an_absolute_build_path_invalidates_the_run(self):
        escaped = self.tree.root / BUILD / "escaped"
        times = escaped.parent.stat()
        self.addCleanup(os.utime, escaped.parent, ns=(times.st_atime_ns, times.st_mtime_ns))
        self.addCleanup(escaped.unlink, missing_ok=True)
        status, results, log = self.run_faults([{**FIRST, "tests": ["rows.absolute"]}])
        self.assertEqual(status, 2, log)
        self.assertNotIn("caught", results.values())

    def test_one_survivor_beside_a_caught_fault_fails_the_run(self):
        self.assertEqual(self.run_faults([FIRST, SURVIVOR])[0], 1)

    def test_a_run_that_could_not_show_a_fault_is_refused(self):
        unread = fault("unread-is-two", "unread.hpp", "return 1;", "return 2;", "rows.first")
        for test in ("rows.absent", "rows.inverted", "rows.skipped"):
            with self.subTest(test=test), self.assertRaises(ValueError):
                self.build.require_tests([test])
        self.assertEqual(self.run_faults([unread])[0], 2)

    def test_a_build_that_is_older_than_a_source_is_refused(self):
        source = self.tree.root / "native/src/sizes.cpp"
        times = source.stat()
        self.addCleanup(os.utime, source, ns=(times.st_atime_ns, times.st_mtime_ns))
        os.utime(source)
        with self.assertRaises(ValueError):
            self.build.require_current()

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
            with self.subTest(name), self.assertRaises(ValueError):
                native_break_cpp.DevBuild(folder)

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

#!/usr/bin/env python3
"""Check the native fault verdicts and the restored workspace across one list."""

import re
import unittest

from native_break_cpp_fixture import FIRST, LAST, SURVIVOR, CppFixture, fault, first_fault

BYTE_ROW = ("sizes.cpp", "return sizeof(short);", "return 1;")
SQUARE = ("rows.hpp", "side * side", "side * side + 1")
CAUGHT = [
    {**FIRST, "tests": ["rows.first", "rows.last"]},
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
    # Only a program that the named test does not start has a source in which this does not compile.
    fault("doubled-breaks-boot", "rows.hpp", "return value * 2;",
          "\n#ifdef ROWS_FOR_BOOT\n#error\n#endif\nreturn value * 3;", "rows.doubled", own_build=True),
    fault("kept-is-more", "kept.cpp", "value + 1", "value + 2", "rows.kept", own_build=True),
    # Two objects of one archive read this header and have equal commands.
    fault("stored-is-tripled", "stored.h", "value * 2", "value * 3", "rows.stored", own_build=True),
    fault("known-is-more", "known.hpp", "value + 1", "value + 2", "rows.known"),
    fault("start-crashes", "boot.cpp", "? 5 : 6", "? (_exit(134), 5) : 6", "rows.boot-started", own_build=True,
          expect="crash"),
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
    (fault("alone-is-not-loaded-alone", "alone.c", "return 0;", "return 1;", "rows.first", own_build=True),
     "not reached"),
    # No program takes this object from its archive.
    (fault("shelved-is-more", "shelved.cpp", "value + 1", "value + 2", "rows.kept", own_build=True), "not reached"),
    # An object that comes before the changed one calls it before the marks can tell that it is there.
    (fault("boot-crashes-early", "boot.cpp", "return 7;", "_exit(134);", "rows.boot", own_build=True, expect="crash"),
     "unclear"),
    (fault("known-is-as-large", "known.hpp", "sizeof(char)", "sizeof(bool)", "rows.known", own_build=True),
     "same code"),
    (fault("wide-is-spelled-out", "sizes.cpp", "sizeof(long long)", "sizeof(long long int)", "rows.sizes",
           own_build=True), "same code"),
    (fault("limit-is-text", "rows.cpp", "LIMIT = 4", 'LIMIT = "text"', "rows.limit"), "not built"),
    (first_fault("first-sleeps", "sleep(30); return rows[0];", "rows.timed"), "unclear"),
    (first_fault("first-crashes", "_exit(134);", "rows.first"), "unclear"),
    (first_fault("first-crashes-in-a-script", "_exit(3);", "rows.script"), "unclear"),
    (first_fault("first-ends-without-a-result", "exit(1);", "rows.first"), "unclear"),
    (first_fault("first-is-killed", "return raise(SIGKILL);", "rows.first", expect="crash"), "unclear"),
    (fault("fails-before-it", "rows.cpp", "return LIMIT;", "return LIMIT + 1;", "rows.not-reached"), "unclear"),
]


class CppVerdicts(CppFixture):
    def test_the_whole_list_gets_its_outcomes_and_leaves_the_tree_alone(self):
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
            (first_fault("lost", "_exit(3);", "rows.twice"), "unclear"),
            ({**LAST, "name": "failed-clean", "tests": ["rows.failing"]}, "unclear"),
            (first_fault("marker", harmless, "rows.marker"), "unclear"),
            (first_fault("slow", harmless, "rows.slow", expect="hang"), "unclear"),
            *((first_fault(name, harmless, "rows." + name), "survived")
              for name in ("switch", "selector", "temporary")),
            *((first_fault(name, harmless, "rows.exclusive"), "survived") for name in ("exclusive", "busy", "occupied")),
            *(({**FIRST, "name": name, "own-build": True}, "caught") for name in ("Left", "left")),
            *((item, "caught") for item in CAUGHT),
            *HARMLESS,
        ]
        events = self.tree.scratch / "history"
        home = str(self.tree.scratch)
        items = [item for item, _ in cases]
        names = sorted(item["name"] for item in items)
        listing = self.run_faults(items, "--list")[2]
        self.assertEqual(sorted(re.findall(r"([\w-]+) \(", listing)), names)
        status, results, log = self.run_faults(items, EVENTS=str(events), HOME=home, ORIGINAL_HOME=home,
            FIRST_TRY=str(self.tree.scratch / "first"), TMP=home, EXCLUSIVE=str(self.tree.scratch / "resource"))
        self.assertEqual((status, sorted(results)), (1, names), log)
        for item, verdict in cases:
            with self.subTest(name=item["name"]):
                self.assertEqual(results.get(item["name"]), verdict, log)
        with self.subTest(folder="outside"):
            self.assertFalse((self.tree.root / "native/src/rows.log").exists())
        events = events.read_text().splitlines()
        self.assertEqual([event[0] for event in events], list("CFCF"))
        self.assertEqual(len({event[1:] for event in events}), 1)
        self.assertIn("pass, hang, pass, pass", log)
        first = next(line for line in log.splitlines() if " first-is-second: " in line)
        last = next(line for line in log.splitlines() if " last-is-before: " in line)
        self.assertIn("rows.last [not run]", first)
        self.assertIn("rows.first [pass, pass, pass, pass] did not fail", last)
        self.assertEqual(self.tree.state(), self.before)


if __name__ == "__main__":
    unittest.main()

#!/usr/bin/env python3
"""Check that each test of a fault starts in a restored workspace of its own, across one list."""

import unittest

from native_break_cpp_fixture import FIRST, LAST, CppFixture, fault, first_fault


class CppWorkspace(CppFixture):
    def test_no_command_sees_what_another_one_left(self):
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
        ]
        history = self.tree.scratch / "history"
        home = str(self.tree.scratch)
        log = self.check_outcomes(cases, EVENTS=str(history), HOME=home, ORIGINAL_HOME=home, TMP=home,
                                  FIRST_TRY=str(self.tree.scratch / "first"),
                                  EXCLUSIVE=str(self.tree.scratch / "resource"))
        with self.subTest(folder="outside"):
            self.assertFalse((self.tree.root / "native/src/rows.log").exists())
        events = history.read_text().splitlines()
        self.assertEqual([event[0] for event in events], list("CFCF"))
        self.assertEqual(len({event[1:] for event in events}), 1)
        self.assertIn("pass, hang, pass, pass", log)


if __name__ == "__main__":
    unittest.main()

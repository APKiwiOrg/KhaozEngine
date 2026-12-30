#!/usr/bin/env python3
"""Check that nothing of one fault reaches the next one of a list, neither a file that a test left nor a broken build."""

from pathlib import Path
import sys
import tempfile
import unittest

from native_break_fixture import ROOT
from native_break_cpp_fixture import FIRST, LAST, SURVIVOR, CppFixture, fault, first_fault

sys.path.insert(0, str(ROOT / "scripts"))
import native_break_cpp
import native_break_faults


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


if __name__ == "__main__":
    unittest.main()

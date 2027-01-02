#!/usr/bin/env python3
"""Check that an object of the dev build counts as clean only while its command would give the same one again."""

import os
import sys
import unittest

from native_break_fixture import ROOT
from native_break_cpp_fixture import BUILD, FIRST, CppFixture, fault

sys.path.insert(0, str(ROOT / "scripts"))
import native_break_clean
from native_gate.object_store_folder import LAUNCHER_RECORD

# The compiler gives the same code for it, so only a build that is not what its commands give now can fail with it.
HARMLESS = fault("stored-is-a-sum", "stored.h", "value * 2", "value + value", "rows.kept", own_build=True)
EXTRA = "#undef SIDE\n#define SIDE 5\n"


class CleanSide(CppFixture):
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

    def test_a_build_with_an_object_store_compiles_through_its_launcher(self):
        launcher, objects = self.tree.scratch / "launcher", self.tree.scratch / "store/key/objects"
        objects.mkdir(parents=True)
        launcher.write_text('#!/bin/sh\necho one >>"$1/started"\nshift\nexec "$@"\n')
        launcher.chmod(0o755)
        record = self.tree.root / BUILD / LAUNCHER_RECORD
        self.addCleanup(record.unlink)
        record.write_text(f"{launcher}\n{objects}\n")
        status, results, log = self.run_faults([FIRST])
        self.assertEqual((status, results), (0, {FIRST["name"]: "caught"}), log)
        self.assertTrue((objects / "started").exists())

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


if __name__ == "__main__":
    unittest.main()

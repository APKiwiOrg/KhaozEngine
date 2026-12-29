"""A skipped clang-tidy run needs an earlier clean run of the same inputs."""

import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

SCRIPT = Path(__file__).with_name("run-clang-tidy.py")
# Stands in for clang-tidy: it logs each source and fails one whose header holds the word.
LINTER = """#!/bin/sh
if [ "$1" = --version ]; then cat "$0.version"; exit; fi
for source; do :; done
echo "$source" >> "$0.log"
! grep -q FAULT "$(dirname "$source")/shared.h" || ! grep -q shared.h "$source"
"""


class ReusedVerdicts(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory(prefix="ke tidy ")
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name).resolve()
        self.linter, self.config = self.root / "linter", self.root / "config"
        self.linter.write_text(LINTER, encoding="utf-8")
        self.linter.chmod(0o755)
        self.version = Path(f"{self.linter}.version")
        self.version.write_text("version 1\n", encoding="utf-8")
        self.config.write_text("Checks: one\n", encoding="utf-8")
        self.header = self.root / "shared.h"
        self.header.write_text("int shared;\n", encoding="utf-8")
        self.user, self.other = self.root / "user.cpp", self.root / "other.cpp"
        self.user.write_text('#include "shared.h"\n', encoding="utf-8")
        self.other.write_text("int other;\n", encoding="utf-8")
        self.flags = {self.user: [], self.other: []}

    def lint(self):
        """The exit status and the sources that the linter really read."""
        entries = [{"directory": str(self.root), "file": str(source), "output": f"{source}.o",
                    "arguments": [os.environ.get("CLANG", "clang"), *flags, "-o", f"{source}.o", "-c", str(source)]}
                   for source, flags in self.flags.items()]
        (self.root / "compile_commands.json").write_text(json.dumps(entries), encoding="utf-8")
        log = Path(f"{self.linter}.log")
        log.write_text("", encoding="utf-8")
        result = subprocess.run([sys.executable, "-B", SCRIPT, "-p", self.root, "--config-file", self.config, "--verdicts",
                                 self.root / "verdicts", "--clang-tidy", self.linter], capture_output=True, text=True)
        return result.returncode, sorted(Path(line).name for line in log.read_text(encoding="utf-8").splitlines())

    def test_only_a_source_with_a_changed_input_runs_again(self):
        both, user = ["other.cpp", "user.cpp"], ["user.cpp"]
        self.assertEqual(self.lint(), (0, both))
        self.assertEqual(self.lint(), (0, []))
        changes = {
            "header": (lambda: self.header.write_text("int changed;\n", encoding="utf-8"), user),
            "source": (lambda: self.user.write_text('#include "shared.h"\nint more;\n', encoding="utf-8"), user),
            "flags": (lambda: self.flags.update({self.user: ["-DMORE=1"]}), user),
            "configuration": (lambda: self.config.write_text("Checks: two\n", encoding="utf-8"), both),
            "linter": (lambda: self.version.write_text("version 2\n", encoding="utf-8"), both),
        }
        for name, (change, expected) in changes.items():
            with self.subTest(name):
                change()
                self.assertEqual(self.lint(), (0, expected))
                self.assertEqual(self.lint(), (0, []))

    def test_a_failed_source_fails_every_run_until_it_is_repaired(self):
        self.header.write_text("int FAULT;\n", encoding="utf-8")
        self.assertEqual(self.lint(), (1, ["other.cpp", "user.cpp"]))
        self.assertEqual(self.lint(), (1, ["user.cpp"]))
        self.header.write_text("int shared;\n", encoding="utf-8")
        self.assertEqual(self.lint(), (0, ["user.cpp"]))

    def test_a_source_the_compiler_cannot_read_is_a_failure(self):
        self.assertEqual(self.lint()[0], 0)
        self.header.unlink()
        self.assertEqual(self.lint(), (1, []))


if __name__ == "__main__":
    unittest.main()

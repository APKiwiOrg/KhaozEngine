#!/usr/bin/env python3
"""A shell test that groups its cases must not pass when a case did not run."""

from pathlib import Path
import shlex
import shutil
import subprocess
import tempfile
import unittest

HELPER = Path(__file__).with_name("case-groups.sh")
# No set -eu here: the helper has to hold for a caller without it.
CALLER = """TMPROOT={folder}
pass=0
fail=0
. {helper}
checked() {{ pass=$((pass + 1)); }}
skipped() {{ skip 'not on this host'; }}
stops_midway() {{ checked; false; checked; }}
empty() {{ :; }}
"""
CASES = (
    ("every group checks or skips", "group checked\ngroup skipped\ngroups_wait\n", 0),
    ("a misspelt group", "group checked\ngroup chekced\ngroups_wait\n", 1),
    ("a failure in the middle of a group", "group stops_midway\ngroups_wait\n", 1),
    ("a group without a check", "group checked\ngroup empty\ngroups_wait\n", 1),
    ("a forgotten wait", "group checked\n", 1),
)


class CaseGroupTests(unittest.TestCase):
    def test_the_verdict_of_each_caller(self):
        shells = [shell for shell in ("sh", "bash", "dash") if shutil.which(shell)]
        self.assertTrue(shells)
        for shell in shells:
            for name, body, status in CASES:
                with self.subTest(shell=shell, case=name), tempfile.TemporaryDirectory() as folder:
                    caller = Path(folder, "caller.sh")
                    header = CALLER.format(folder=shlex.quote(Path(folder).as_posix()),
                                           helper=shlex.quote(HELPER.as_posix()))
                    caller.write_text(header + body + "groups_summary\n", encoding="utf-8")
                    result = subprocess.run([shell, caller.as_posix()], capture_output=True, text=True, check=False)
                    self.assertEqual(status, result.returncode, result.stdout + result.stderr)


if __name__ == "__main__":
    unittest.main()

#!/usr/bin/env python3
"""Run the step of the hosted timing report that names a system without a result."""

import os
from pathlib import Path
import subprocess
import tempfile
import textwrap
import unittest

WORKFLOW = Path(__file__).resolve().parents[2] / ".github/workflows/hosted-timing.yml"
STEP = "      - name: Name every system without a result\n"


def script():
    step = WORKFLOW.read_text(encoding="utf-8").split(STEP, 1)[1].split("\n      - ", 1)[0]
    return textwrap.dedent(step.split("        run: |\n", 1)[1])


class MissingResultTests(unittest.TestCase):
    def report(self, *present, systems="linux-x64 win-x64", repeats="2"):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            for run in present:
                result = root / "results" / f"timing-{run}"
                result.mkdir(parents=True)
                (result / "timing.txt").write_text("times\n", encoding="utf-8")
            summary = root / "summary.md"
            summary.touch()
            done = subprocess.run(["bash", "--noprofile", "--norc", "-eo", "pipefail", "-c", script()], cwd=root,
                                  env={**os.environ, "SYSTEMS": systems, "REPEATS": repeats,
                                       "GITHUB_STEP_SUMMARY": str(summary)}, capture_output=True, text=True)
            return done.returncode, summary.read_text(encoding="utf-8")

    def test_every_result_present_is_green(self):
        self.assertEqual((0, ""), self.report("linux-x64-1", "linux-x64-2", "win-x64-1", "win-x64-2"))
        self.assertEqual((0, ""), self.report("win-x64-1", systems="win-x64", repeats="1"))

    def test_a_system_whose_build_failed_is_red_and_named(self):
        code, summary = self.report("linux-x64-1", "linux-x64-2")
        self.assertNotEqual(0, code)
        self.assertIn("win-x64 1", summary)
        self.assertIn("win-x64 2", summary)
        self.assertNotIn("linux-x64", summary)

    def test_no_result_at_all_is_red(self):
        self.assertNotEqual(0, self.report()[0])


if __name__ == "__main__":
    unittest.main()

#!/usr/bin/env python3
"""Lay out the results as the hosted timing workflow does and run the step of its report that names a missing one."""

import os
from pathlib import Path
import re
import subprocess
import tempfile
import textwrap
import unittest

WORKFLOW = Path(__file__).resolve().parents[2] / ".github/workflows/hosted-timing.yml"
STEP = "      - name: Name every system without a result\n"


def script():
    step = WORKFLOW.read_text(encoding="utf-8").split(STEP, 1)[1].split("\n      - ", 1)[0]
    return textwrap.dedent(step.split("        run: |\n", 1)[1])


def downloaded(results, run, count):
    """The folder in which the report finds the files of one run."""
    workflow = WORKFLOW.read_text(encoding="utf-8")
    system, repeat = run.rsplit("-", 1)
    left = re.search(r"TIMING_OUTPUT: \$\{\{ github\.workspace }}/(.+)", workflow)[1]
    left = left.replace("${{ matrix.rid }}", system).replace("${{ matrix.repeat }}", repeat)
    uploaded = re.search(r"name: timing-\$\{\{ matrix\.rid }}-\$\{\{ matrix\.repeat }}\n +path: (.+)", workflow)[1]
    merged = "merge-multiple: true" in workflow.split("pattern: timing-", 1)[1].split("\n      - ", 1)[0]
    # https://github.com/actions/download-artifact gives an artifact its own folder only when several match.
    folder = results if merged or count == 1 else results / f"timing-{run}"
    return folder / Path(left).relative_to(uploaded)


class MissingResultTests(unittest.TestCase):
    def report(self, *present, systems="linux-x64 win-x64", repeats="2"):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            for run in present:
                result = downloaded(root / "results", run, len(present))
                result.mkdir(parents=True, exist_ok=True)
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

    def test_the_only_result_of_two_is_not_named_as_missing(self):
        code, summary = self.report("linux-x64-1", repeats="1")
        self.assertNotEqual(0, code)
        self.assertIn("win-x64 1", summary)
        self.assertNotIn("linux-x64", summary)

    def test_no_result_at_all_is_red(self):
        self.assertNotEqual(0, self.report()[0])


if __name__ == "__main__":
    unittest.main()

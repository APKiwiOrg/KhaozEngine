#!/usr/bin/env python3
"""Check that native matrix failures retain their own diagnostic artifact."""

import re
import unittest
from pathlib import Path

WORKFLOW = Path(__file__).resolve().parents[2] / ".github/workflows/m3-jolt-package.yml"


class NativeBuildReceipts(unittest.TestCase):
    def test_native_build_failure_uploads_receipt_without_requiring_a_library(self):
        build = WORKFLOW.read_text().split("\n  native-build:\n", 1)[1]
        build = re.split(r"\n  [\w-]+:\n", build, maxsplit=1)[0]
        steps = re.split(r"(?m)^      - ", build)
        failure_uploads = [
            index for index, step in enumerate(steps)
            if "uses: actions/upload-artifact@" in step
            and re.search(r"(?m)^        if: (?:failure|always)\(\)$", step)
            and re.search(r"(?m)^          path: stage/receipt/$", step)
        ]
        self.assertEqual(len(failure_uploads), 1)
        ctest_steps = [index for index, step in enumerate(steps) if "ctest --preset" in step]
        self.assertGreater(failure_uploads[0], max(ctest_steps))


if __name__ == "__main__":
    unittest.main()

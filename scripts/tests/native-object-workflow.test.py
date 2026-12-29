#!/usr/bin/env python3
"""Which runs may read, write and maintain the native object caches."""

import json
import os
from pathlib import Path
import runpy
import subprocess
import sys
import tempfile
import unittest

SCRIPTS = Path(__file__).resolve().parents[1]
ROOT = SCRIPTS.parent
sys.path[:0] = [str(SCRIPTS), str(Path(__file__).resolve().parent)]
import native_object_policy as policy
from packed_gpu_gate_workflows import Document

ScopedRun = runpy.run_path(str(Path(__file__).with_name("ci-product-build.test.py")))["ScopedRun"]
PRODUCT = Document("product-ci.yml", (ROOT / ".github/workflows/product-ci.yml").read_text(encoding="utf-8")).read()
JOBS = PRODUCT["jobs"]


def step(job, key, value):
    found = [item for item in JOBS[job]["steps"] if value in str(item.get(key, ""))]
    assert len(found) == 1, (job, key, value, len(found))
    return found[0]


class ReuseTests(unittest.TestCase):
    ROWS = (("native-build-linux-x64", "build"), ("native-build-linux-arm64", "build"), ("native-worlddata", "worlddata"))

    def test_only_a_platform_that_scope_allows_restores_and_nothing_else_writes(self):
        for job, kind in self.ROWS:
            restore = step(job, "id", "objects")
            self.assertIs(True, restore["continue-on-error"])
            self.assertEqual("${{ runner.temp }}/native-objects", restore["with"]["path"])
            self.assertTrue(restore["with"]["key"].startswith(f"native-objects-v1-{kind}-${{{{ matrix.rid }}}}-"))
            for rid in (*policy.LINUX_RIDS, "win-x64", "osx-arm64"):
                for allowed in ([], ["linux-x64"], list(policy.LINUX_RIDS)):
                    with self.subTest(job=job, rid=rid, allowed=allowed):
                        run = ScopedRun({"matrix.rid": rid, "needs.scope.outputs.reuse-objects": json.dumps(allowed)})
                        self.assertEqual(rid in allowed, run.holds(run.condition(restore["if"])))

    def test_a_restored_cache_is_used_and_a_failed_restore_compiles_without_it(self):
        for job, _ in self.ROWS:
            build = step(job, "run", "khaoz-native-manylinux bash")
            for outcome, mode, options in (("success", "reuse", ["--objects", "/objects", "--ccache", "/tools/ccache"]),
                                           ("failure", "", []), ("skipped", "", [])):
                with self.subTest(job=job, outcome=outcome):
                    run = ScopedRun({"steps.objects.outcome": outcome})
                    self.assertEqual(mode, run.text(build["env"]["OBJECTS"]))
                    self.assertEqual(options, object_options(build["run"], mode))


def object_options(script, mode):
    """Run the option lines of a build script and return what it passes to the builder."""
    start = script.index("objects=()")
    end = script.index("\n", script.index('"${objects[@]}"', start))
    with tempfile.TemporaryDirectory() as directory:
        builder = Path(directory) / "builder"
        builder.write_text('#!/bin/sh\nfor argument; do printf "%s\\n" "$argument"; done\n')
        builder.chmod(0o755)
        env = {**os.environ, "OBJECTS": mode, "CCACHE_EXE": "/tools/ccache", "BUILD_PYTHON": str(builder),
               "RID": "linux-x64", "PRESET": "linux-x64", "build": "/b", "DOMAINS": "core", "CMAKE_EXE": "cmake",
               "NINJA_EXE": "ninja"}
        passed = subprocess.check_output(["bash", "-euo", "pipefail", "-c", script[start:end]], env=env,
                                         text=True).splitlines()
    first = next((index for index, argument in enumerate(passed) if argument == "--objects"), len(passed))
    return passed[first:]


if __name__ == "__main__":
    unittest.main()

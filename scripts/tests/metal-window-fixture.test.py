#!/usr/bin/env python3
"""The window fixture comes from the build that made the stage of a job, or the job is told to build one."""

from contextlib import redirect_stderr, redirect_stdout
import errno
import io
from pathlib import Path
import runpy
import tempfile
import unittest
from unittest.mock import patch

from fixture_upload_host import FixtureUploadHost

SCRIPT = runpy.run_path(str(Path(__file__).resolve().parents[1] / "metal-window-fixture.py"))
RESOLVER = SCRIPT["RESOLVER"]
PAIR = ("libkhaoz_native.dylib", "libkhaoz_gpu_window_fixture.dylib")
BUILD, LIBRARY_RUN = 41, 42


class FixtureTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(prefix="window-fixture-")
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.host = FixtureUploadHost(self.root, RESOLVER, "osx-arm64")
        self.answers, self.publish = self.host.answers, self.host.publish
        self.host.stage(BUILD)
        self.publish(BUILD, SCRIPT["ARTIFACT"], PAIR)

    def run_script(self, receipt="receipt.json"):
        destination = self.root / "pair"
        arguments = ["fixture", receipt and str(self.root / receipt), str(self.root / "stage/lib/osx-arm64"), str(destination)]
        with (self.host.online(), patch("sys.argv", arguments),
              redirect_stdout(io.StringIO()) as printed, redirect_stderr(io.StringIO())):
            SCRIPT["main"]()
        files = {path.name: path.read_text() for path in destination.iterdir()} if destination.exists() else None
        return printed.getvalue(), files

    def assert_built_here(self, **options):
        self.assertEqual(self.run_script(**options), ("found=false\n", None))

    def test_the_pair_comes_from_the_build_that_made_the_stage(self):
        self.publish(LIBRARY_RUN, SCRIPT["ARTIFACT"], PAIR)
        self.assertEqual(self.run_script(), ("found=true\n", {name: f"{name} of {BUILD}" for name in PAIR}))

    def test_a_stage_that_a_library_run_took_over_leads_to_its_build(self):
        self.publish(LIBRARY_RUN, "khaoz-native-stage-osx-arm64", ["inventory.json"])
        self.host.stage(LIBRARY_RUN, taken_over={"run": BUILD, "attempt": 1})
        self.assertEqual(self.run_script(), ("found=true\n", {name: f"{name} of {BUILD}" for name in PAIR}))

    def test_a_job_whose_stage_leads_to_no_pair_builds_it(self):
        archive = f"actions/artifacts/{BUILD + 200}/zip"
        gone = RESOLVER["ArtifactUnavailable"](1, ["gh"])
        for case, change in {
            "a stage without a receipt": lambda: {"receipt": ""},
            "a receipt of another stage": lambda: self.host.stage(BUILD, receipt="e" * 64),
            "a build that uploaded no pair": lambda: self.publish(BUILD, "khaoz-native-stage-osx-arm64", PAIR),
            "an expired pair": lambda: self.answers.update({archive: gone}),
            "a replaced archive": lambda: self.answers.update({archive: self.answers[archive] + b"changed"}),
            "a pair without its library": lambda: self.publish(BUILD, SCRIPT["ARTIFACT"], PAIR[1:]),
            "a failed build": lambda: self.publish(BUILD, SCRIPT["ARTIFACT"], PAIR, conclusion="failure"),
            "a run of a fork": lambda: self.publish(BUILD, SCRIPT["ARTIFACT"], PAIR, repository=8),
            "a run of another workflow": lambda: self.publish(BUILD, SCRIPT["ARTIFACT"], PAIR, path=".github/workflows/ci.yml"),
            "no answer from GitHub": lambda: self.answers.update({archive: RESOLVER["GitHubTransientFailure"]("retries exhausted")}),
        }.items():
            with self.subTest(case):
                self.setUp()
                options = change()
                self.assert_built_here(**(options if isinstance(options, dict) else {}))

    def test_a_full_disk_is_no_reason_to_build(self):
        self.answers[f"actions/artifacts/{BUILD + 200}/zip"] = OSError(errno.ENOSPC, "No space left on device")
        with self.assertRaises(OSError):
            self.run_script()


if __name__ == "__main__":
    unittest.main()

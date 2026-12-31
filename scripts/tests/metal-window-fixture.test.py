#!/usr/bin/env python3
"""The window fixture comes from the build that made the stage of a job, or the job is told to build one."""

from contextlib import redirect_stderr, redirect_stdout
import errno
import hashlib
import io
import json
from pathlib import Path
import runpy
import subprocess
import tempfile
import unittest
from unittest.mock import patch
from zipfile import ZipFile

SCRIPT = runpy.run_path(str(Path(__file__).resolve().parents[1] / "metal-window-fixture.py"))
RESOLVER = SCRIPT["RESOLVER"]
UPLOAD = "Run actions/upload-artifact@" + "c" * 40
PAIR = ("libkhaoz_native.dylib", "libkhaoz_gpu_window_fixture.dylib")
BUILD, LIBRARY_RUN = 41, 42
DIGEST = "d" * 64


class FixtureTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(prefix="window-fixture-")
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.answers = {}
        self.stage()
        self.publish(BUILD, SCRIPT["ARTIFACT"], PAIR)

    def stage(self, taken_over=None, receipt=DIGEST, run=BUILD):
        """A stage that the run uploaded, with the receipt that the consuming job holds about it."""
        entry = {"library": {"sha256": DIGEST}, **({"taken_over": taken_over} if taken_over else {})}
        (self.root / "stage/lib/osx-arm64").mkdir(parents=True, exist_ok=True)
        (self.root / "stage/inventory.json").write_text(json.dumps({"osx-arm64": entry}))
        (self.root / "receipt.json").write_text(json.dumps({"sha256": receipt, "producer": {"run": run, "attempt": 1}}))

    def publish(self, run, name, files, *, repository=9, path=".github/workflows/product-ci.yml", conclusion="success"):
        archive = io.BytesIO()
        with ZipFile(archive, "w") as stream:
            for file in files:
                stream.writestr(file, f"{file} of {run}")
        job, artifact = run + 100, run + 200
        head = f"{run:040x}"
        self.answers |= {
            f"actions/runs/{run}/attempts/1": {"path": path, "head_sha": head, "head_repository": {"id": repository},
                                               "repository": {"id": 9, "full_name": RESOLVER["REPO"]}},
            f"actions/runs/{run}/attempts/1/jobs?per_page=100": {"total_count": 1, "jobs": [
                {"id": job, "name": "Build: native-osx-arm64", "run_id": run, "run_attempt": 1, "head_sha": head, "status": "completed",
                 "conclusion": conclusion, "steps": [{"number": 1, "name": UPLOAD, "status": "completed", "conclusion": "success"}]}]},
            f"actions/jobs/{job}/logs": "".join(f"2026-01-01T00:00:00Z {row}\n" for row in (
                f"##[group]{UPLOAD}", f"  name: {name}", "##[endgroup]",
                f"SHA256 digest of uploaded artifact is {hashlib.sha256(archive.getvalue()).hexdigest()}",
                f"Artifact {name} has been successfully uploaded! Final size is 9 bytes. Artifact ID is {artifact}")),
            f"actions/artifacts/{artifact}/zip": archive.getvalue(),
        }
        return f"actions/artifacts/{artifact}/zip"

    def run_script(self, receipt="receipt.json"):
        def answer(path, *_, destination=None):
            value = self.answers[path]
            if isinstance(value, Exception):
                raise value
            if destination is None:
                return value if isinstance(value, str) else json.dumps(value)
            destination.write(value)

        destination = self.root / "pair"
        arguments = ["fixture", receipt and str(self.root / receipt), str(self.root / "stage/lib/osx-arm64"), str(destination)]
        with (patch.dict(RESOLVER["github_object"].__globals__, github_api=answer), patch("sys.argv", arguments),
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
        self.stage(taken_over={"run": BUILD, "attempt": 1}, run=LIBRARY_RUN)
        self.assertEqual(self.run_script(), ("found=true\n", {name: f"{name} of {BUILD}" for name in PAIR}))

    def test_a_job_whose_stage_leads_to_no_pair_builds_it(self):
        archive = f"actions/artifacts/{BUILD + 200}/zip"
        gone = RESOLVER["ArtifactUnavailable"](1, ["gh"])
        for case, change in {
            "a stage without a receipt": lambda: {"receipt": ""},
            "a receipt of another stage": lambda: self.stage(receipt="e" * 64),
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

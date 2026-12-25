"""A landing is red for a test that nothing ran, a list that is out of date and a result file that is missing."""

from contextlib import redirect_stderr, redirect_stdout
import importlib.util
from io import BytesIO, StringIO
import json
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
import xml.etree.ElementTree as ET
from zipfile import ZipFile

SCRIPTS = Path(__file__).resolve().parents[1]
ROOT = SCRIPTS.parent
sys.path[:0] = [str(SCRIPTS), str(Path(__file__).resolve().parent), str(ROOT / "native/scripts")]
from packed_gpu_gate_workflows import Document

SPEC = importlib.util.spec_from_file_location("tests_without_a_run", SCRIPTS / "tests-without-a-run.py")
RULE = importlib.util.module_from_spec(SPEC)
sys.modules[SPEC.name] = RULE
SPEC.loader.exec_module(RULE)
ROSTER = json.loads(RULE.ROSTER.read_text())
WORKFLOWS = {name: (ROOT / ".github/workflows" / name).read_text() for name in (
    "product-ci.yml", "cross-platform-gpu.yml", "terrain-format.yml", "tooling-validation.yml")}

PROJECT = "Example.Tests"
RUNS, SKIPS, LATER = "Example.Window.Opens", "Example.Window.Closes(depth: 1)", "Example.Window.Resizes"
NATIVE = "gpu.Metal.Timestamps"


def trx(**outcomes):
    root = ET.Element("{ns}TestRun")
    definitions, found = (ET.SubElement(root, "{ns}" + name) for name in ("TestDefinitions", "Results"))
    for number, (test, reason) in enumerate(outcomes.items()):
        owner, _, method = test.partition("(")[0].rpartition(".")
        unit = ET.SubElement(definitions, "{ns}UnitTest", id=str(number))
        ET.SubElement(unit, "{ns}TestMethod", className=owner, name=method, codeBase=f"D:\\out\\{PROJECT}.dll")
        row = ET.SubElement(found, "{ns}UnitTestResult", testId=str(number), outcome="NotExecuted" if reason else "Passed")
        ET.SubElement(ET.SubElement(row, "{ns}Output"), "{ns}Message").text = reason
    return ET.tostring(root)


def ctest(name, skipped):
    root = ET.Element("testsuite")
    case = ET.SubElement(root, "testcase", name=name, status="notrun" if skipped else "run")
    if skipped:
        ET.SubElement(case, "skipped", message="SKIP_RETURN_CODE=77")
        ET.SubElement(case, "system-out").text = "doctest\nSkipped: no counters\n"
    return ET.tostring(root)


class JudgementTests(unittest.TestCase):
    def landing(self, runs, entries=(), names=(RUNS, SKIPS.partition("(")[0])):
        """Judge runs of the form name -> (full, {archive: content or None})."""
        output = StringIO()
        with tempfile.TemporaryDirectory() as scratch, redirect_stdout(output), \
                patch.dict("os.environ", {"GITHUB_STEP_SUMMARY": scratch + "/summary"}):
            folders = [Path(scratch) / run for run in runs]
            for folder, (full, archives) in zip(folders, runs.values()):
                folder.mkdir()
                kept = {name: "job " + name for name in archives}
                (folder / "run.json").write_text(json.dumps(dict(run=folder.name, full=full, kept=kept)))
                for name, content in archives.items():
                    if content:
                        (folder / name).mkdir()
                        (folder / name / ("tests.trx" if b"TestRun" in content else "ctest.xml")).write_bytes(content)
            if names:
                first = next(iter(next(iter(runs.values()))[1]))
                (folders[0] / first / RULE.NAMES).write_text("".join(f"{PROJECT}\t{name}\n" for name in names))
            status = RULE.check(folders, [dict(test=name, reason="reason", runs="by hand") for name in entries])
        return status, output.getvalue()

    def test_a_full_landing_is_red_for_each_kind_of_gap(self):
        both = {RUNS: None, SKIPS: "needs a window"}
        closes = SKIPS.partition("(")[0]
        for label, archives, options, named in (
            ("skipped in every job", {"linux": trx(**both), "mac": trx(**both)}, {}, [closes, PROJECT, "job linux, job mac", "needs a window"]),
            ("selected by no job", {"linux": trx(**both)}, dict(entries=[closes], names=(RUNS, closes, LATER)), [LATER, PROJECT]),
            ("native test skipped", {"linux": trx(**{RUNS: None}), "mac": ctest(NATIVE, True)}, dict(names=(RUNS,)), [NATIVE, "no counters"]),
            ("result file missing", {"linux": trx(**both), "mac": None}, dict(entries=[closes]), ["mac"]),
            ("result file damaged", {"linux": trx(**both), "mac": trx(**both)[:90]}, dict(entries=[closes]), ["mac"]),
            ("names missing", {"linux": trx(**both)}, dict(entries=[closes], names=()), [RULE.NAMES]),
            ("listed test ran", {"linux": trx(**both)}, dict(entries=[closes, RUNS]), [RUNS]),
            ("listed class ran in part", {"linux": trx(**both)}, dict(entries=["Example.Window"]), ["Example.Window", RUNS]),
            ("listed test is gone", {"linux": trx(**both)}, dict(entries=[closes, LATER]), [LATER]),
        ):
            with self.subTest(label):
                status, output = self.landing({"queue": (True, archives)}, **options)
                self.assertEqual(1, status)
                for part in named:
                    self.assertIn(part, output)

    def test_a_test_needs_one_job_or_one_entry(self):
        closes = SKIPS.partition("(")[0]
        for label, archives, options in (
            ("another job ran it", {"linux": trx(**{RUNS: None, SKIPS: "needs a window"}), "mac": trx(**{SKIPS: None})}, {}),
            ("the test is listed", {"linux": trx(**{RUNS: None, SKIPS: "needs a window"})}, dict(entries=[closes])),
            ("its class is listed", {"linux": trx(**{RUNS: None, "Example.Azure.Live": "needs an account"})},
             dict(entries=["Example.Azure"], names=(RUNS,))),
        ):
            with self.subTest(label):
                self.assertEqual(0, self.landing({"queue": (True, archives)}, **options)[0])

    def test_only_a_landing_with_every_suite_is_judged(self):
        skipped = trx(**{RUNS: None, SKIPS: "needs a window"})
        status, output = self.landing({"queue": (False, {"mac": skipped, "windows": None})}, entries=[LATER], names=())
        self.assertEqual((0, True), (status, "windows" in output))
        status, output = self.landing({"queue": (False, {"mac": skipped})}, entries=[LATER], names=())
        self.assertEqual((0, True), (status, SKIPS.partition("(")[0] in output))
        # The pull request run that a short landing reuses had every suite except the full Metal one.
        short = {"pull-request": (True, {"linux": skipped}), "queue": (False, {"mac": skipped})}
        self.assertEqual(1, self.landing(short)[0])
        short["queue"] = (False, {"mac": trx(**{SKIPS: None})})
        self.assertEqual(0, self.landing(short)[0])


class DownloadTests(unittest.TestCase):
    JOBS = dict(total_count=1, jobs=[dict(name="Linux", conclusion="success", steps=[
        dict(name=RULE.KEEP + "linux", conclusion="success"), dict(name=RULE.KEEP + "other", conclusion="skipped")])])
    ARTIFACTS = dict(total_count=2, artifacts=[dict(id=2, name="linux", expired=False), dict(id=1, name="linux", expired=True)])

    def fetch(self, faults):
        archive = BytesIO()
        with ZipFile(archive, "w") as content:
            content.writestr("tests.trx", trx(**{RUNS: None}))
        calls = []

        def run(command, *, stdout, timeout, **options):
            endpoint = command[-1].split("/actions/")[1]
            calls.append(endpoint)
            if endpoint.endswith("/zip"):
                if fault := faults[len([call for call in calls if call == endpoint]) - 1]:
                    raise fault
                stdout.write(archive.getvalue())
                return subprocess.CompletedProcess(command, 0)
            return subprocess.CompletedProcess(command, 0, json.dumps(self.JOBS if "/jobs" in endpoint else self.ARTIFACTS).encode())

        with tempfile.TemporaryDirectory() as scratch, patch.object(RULE.subprocess, "run", run), redirect_stderr(StringIO()), \
                patch.dict("os.environ", {"GITHUB_REPOSITORY": "owner/engine"}):
            folder = Path(scratch) / "7"
            RULE.fetch(7, folder, True)
            self.assertEqual(["artifacts/2/zip"], sorted({call for call in calls if call.endswith("/zip")}))
            return RULE.read([folder])[0].ran

    def test_a_download_has_one_repeat(self):
        slow = subprocess.TimeoutExpired("gh", RULE.SECONDS)
        failed = subprocess.CalledProcessError(1, "gh", stderr=b"HTTP 502")
        for faults in ([None], [slow, None], [failed, None]):
            self.assertEqual({(PROJECT, RUNS)}, self.fetch(faults))
        with self.assertRaises(RULE.Unavailable):
            self.fetch([failed, slow])


class RepositoryTests(unittest.TestCase):
    TEST_COMMAND = re.compile(r"\bdotnet (?:test|vstest)\b(?!.*--list-tests)|\bctest\b.*--output-junit|run-managed-tests\.py|ci-product-test\.sh")

    def test_every_job_that_runs_tests_keeps_its_results(self):
        found = 0
        for file, text in WORKFLOWS.items():
            for name, job in Document(file, text).read()["jobs"].items():
                steps = job.get("steps", [])
                if not any(self.TEST_COMMAND.search(step.get("run", "")) for step in steps):
                    continue
                found += 1
                with self.subTest(file=file, job=name):
                    kept = {step["name"].removeprefix(RULE.KEEP): step for step in steps if step.get("name", "").startswith(RULE.KEEP)}
                    self.assertTrue(kept)
                    for archive, step in kept.items():
                        self.assertEqual(archive, step["with"]["name"])
        self.assertGreater(found, 10)

    def test_every_entry_says_why_and_where(self):
        native = {line for path in (ROOT / "native/ci/required-ctest").glob("*.txt") for line in path.read_text().splitlines()}
        for entry in ROSTER["tests"]:
            with self.subTest(entry["test"]):
                self.assertTrue(entry["reason"] and entry["runs"])
                self.assertTrue(entry["test"].startswith(("KhaozEngine.Tests.", "Renderer.Perf.Tests.")) or entry["test"] in native)
        for group in ROSTER["groups"]:
            with self.subTest(group["filter"]):
                self.assertTrue(group["reason"] and group["runs"])
                self.assertRegex(group["filter"], r"^\w+=\w+$")


if __name__ == "__main__":
    unittest.main()

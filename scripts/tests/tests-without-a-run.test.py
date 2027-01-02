"""Test the landing census and the early pull request check."""

from contextlib import chdir, redirect_stderr, redirect_stdout
from email.message import Message
from http.server import BaseHTTPRequestHandler, HTTPServer
import importlib.util
from io import BytesIO, StringIO
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import threading
import time
import unittest
from unittest.mock import patch
from urllib.error import HTTPError, URLError
import xml.etree.ElementTree as ET
from zipfile import ZIP_DEFLATED, ZipFile

SCRIPTS = Path(__file__).resolve().parents[1]
ROOT = SCRIPTS.parent
sys.path[:0] = [str(SCRIPTS), str(Path(__file__).resolve().parent), str(ROOT / "native/scripts")]
from packed_gpu_gate_workflows import Context, Document

SPEC = importlib.util.spec_from_file_location("tests_without_a_run", SCRIPTS / "tests-without-a-run.py")
RULE = importlib.util.module_from_spec(SPEC)
sys.modules[SPEC.name] = RULE
SPEC.loader.exec_module(RULE)
ROSTER = json.loads(RULE.ROSTER.read_text())
LOCAL = "./.github/workflows/"
# How the condition of a call starts when the scope of a landing decides.
SCOPED = "!cancelled() && needs.scope.result == 'success' && "
# Each of these is false in a landing, and so is a condition that only joins it to others with &&.
ELSEWHERE = {"github.event_name == 'workflow_dispatch'", "inputs.pr-stage-source == ''"}
PLAIN = re.compile(r"always\(\)|[\w.-]+ [!=]= '[^']*'")


def landing_makes_call(condition):
    if condition is None or condition.startswith(SCOPED):
        return True
    parts = condition.split(" && ")
    if all(PLAIN.fullmatch(part) for part in parts) and not ELSEWHERE.isdisjoint(parts):
        return False
    raise ValueError(f"Does a landing make this call? Teach landing_makes_call its condition: {condition}")


def landing_workflows(name="product-ci.yml"):
    """The workflow of a landing with every workflow that it can call."""
    found = {name: Document(name, (ROOT / ".github/workflows" / name).read_text()).read()}
    for job in found[name]["jobs"].values():
        if job.get("uses", "").startswith(LOCAL) and landing_makes_call(job.get("if")):
            found |= landing_workflows(job["uses"].removeprefix(LOCAL))
    return found


WORKFLOWS = landing_workflows()

PROJECT = "Example.Tests"
RUNS, SKIPS, LATER = "Example.Window.Opens", "Example.Window.Closes(depth: 1)", "Example.Window.Resizes"
NATIVE = "gpu.Metal.Timestamps"


def trx(project=PROJECT, **outcomes):
    root = ET.Element("{ns}TestRun")
    definitions, found = (ET.SubElement(root, "{ns}" + name) for name in ("TestDefinitions", "Results"))
    for number, (test, reason) in enumerate(outcomes.items()):
        owner, _, method = test.partition("(")[0].rpartition(".")
        unit = ET.SubElement(definitions, "{ns}UnitTest", id=str(number))
        ET.SubElement(unit, "{ns}TestMethod", className=owner, name=method, codeBase=f"D:\\out\\{project}.dll")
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
    def landing(self, runs, entries=(), names=(RUNS, SKIPS.partition("(")[0]), project=None, windows_projects=()):
        """Judge runs of the form name -> (full, {archive: content or None})."""
        output = StringIO()
        with tempfile.TemporaryDirectory() as scratch, redirect_stdout(output), \
                patch.dict("os.environ", {"GITHUB_STEP_SUMMARY": scratch + "/summary"}):
            folders = [Path(scratch) / run for run in runs]
            for folder, (full, archives) in zip(folders, runs.values()):
                folder.mkdir()
                kept = {name: name if name.startswith("Test: product Windows") else "job " + name for name in archives}
                (folder / "run.json").write_text(json.dumps(dict(run=folder.name, full=full, kept=kept)))
                for name, content in archives.items():
                    if content:
                        (folder / name).mkdir()
                        (folder / name / ("tests.trx" if b"TestRun" in content else "ctest.xml")).write_bytes(content)
            if names:
                first = next(iter(next(iter(runs.values()))[1]))
                (folders[0] / first / RULE.NAMES).write_text("".join(f"{PROJECT}\t{name}\n" for name in names))
            status = RULE.check(folders, [dict(test=name, reason="reason", runs="by hand", **(dict(project=project) if project else {}))
                                          for name in entries], windows_projects=windows_projects)
        return status, output.getvalue()

    def test_a_full_landing_needs_a_passing_windows_result_for_the_project(self):
        passing = trx(**{RUNS: None})
        options = dict(names=(RUNS,), windows_projects=(PROJECT,))
        part = "Test: product Windows (1)"
        for full, windows, expected in ((True, None, 1), (True, passing, 0), (False, None, 0)):
            with self.subTest(full=full, archive=windows is not None):
                archives = {"linux": passing, part: windows} if windows is not None else {"linux": passing}
                status, report = self.landing({"queue": (full, archives)}, **options)
                self.assertEqual(expected, status)
                if expected:
                    self.assertIn(PROJECT, report)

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
            ("listed for another project", {"linux": trx(**both)}, dict(entries=[closes], project="Other.Tests"), [closes, "Other.Tests"]),
            ("result file without its test", {"linux": trx(**both), "mac": trx(**both).replace(b'testId="1"', b'testId="9"')},
             dict(entries=[closes]), ["mac"]),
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
            ("it is listed for its project", {"linux": trx(**{RUNS: None, SKIPS: "needs a window"})}, dict(entries=[closes], project=PROJECT)),
            ("a project of the same name ran it", {"linux": trx(**{RUNS: None, SKIPS: "needs a window"}),
                                                   "mac": trx(**{SKIPS: None}).replace(PROJECT.encode(), b"Other.Tests")},
             dict(entries=[closes], project=PROJECT)),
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


class PullRequestJudgementTests(unittest.TestCase):
    GPU_PROJECT = "KhaozEngine.Render.Tests"
    GPU_REASON = "set KE_GPU_TESTS=1 (strict) or KE_GPU_TESTS=probe (skip if no device) to run GPU golden tests"
    GPU_FACT = "KhaozEngine.Tests.Gpu.SceneGpuTests.DrawsNewScene"
    EXISTING_GPU_FACT = "KhaozEngine.Tests.Gpu.SceneGpuTests.DrawsScene"
    RECEIPT = "KhaozEngine.Tests.Gpu.ManagedRendererReceiptTests.WeeklyRowFinishesAFrameWithTheManagedRenderer"

    def compare(self, pr, queue, entries=(), names=()):
        with tempfile.TemporaryDirectory() as scratch, redirect_stdout(StringIO()) as output:
            runs = []
            for run, archives in (("pull-request", pr), ("queue", queue)):
                folder = Path(scratch) / run
                folder.mkdir()
                kept = {name: name for name in archives}
                (folder / "run.json").write_text(json.dumps(dict(run=run, full=False, kept=kept)))
                for name, content in archives.items():
                    (folder / name).mkdir()
                    (folder / name / "tests.trx").write_bytes(content)
                if run == "pull-request" and names:
                    (folder / next(iter(archives)) / RULE.NAMES).write_text(
                        "".join(f"{project}\t{test}\n" for project, test in names))
                evidence, missing = RULE.read([folder])
                self.assertFalse(missing)
                runs.append(evidence)
            status = RULE.check_pull_request(*runs, entries)
        return status, output.getvalue()

    def test_a_new_gpu_fact_can_run_in_metal_rest(self):
        old = {self.EXISTING_GPU_FACT: self.GPU_REASON}
        pr = {"Linux x64 product": trx("KhaozEngine.TileEdit.Tests", **old, **{self.GPU_FACT: self.GPU_REASON})}
        queue = {"Linux x64 product": trx("KhaozEngine.TileEdit.Tests", **old),
                 "Metal rest": trx("KhaozEngine.TileEdit.Tests", **{self.EXISTING_GPU_FACT: None})}
        status, output = self.compare(pr, queue)
        self.assertEqual(0, status, output)

    def test_the_first_gpu_fact_of_a_project_runs_in_the_next_landing(self):
        # The last landing drew nothing in the project. The next one finds the attribute in the source.
        for project, expected in (("KhaozEngine.MapEditor.Tests", 0), ("KhaozEngine.Gui.Tests", 1)):
            with self.subTest(project):
                pr = {"Linux x64 product": trx(project, **{RUNS: None, self.GPU_FACT: self.GPU_REASON})}
                queue = {"Linux x64 product": trx(project, **{RUNS: None}),
                         "Linux x64 render": trx(self.GPU_PROJECT, **{self.EXISTING_GPU_FACT: self.GPU_REASON}),
                         "Metal render-1": trx(self.GPU_PROJECT, **{self.EXISTING_GPU_FACT: None})}
                status, output = self.compare(pr, queue)
                self.assertEqual(expected, status, output)
                queue.pop("Metal render-1")
                self.assertEqual(1, self.compare(pr, queue)[0], "a landing without a Metal job draws nothing")

    def test_a_new_tile_edit_native_fact_needs_a_job_for_its_project(self):
        project = "KhaozEngine.TileEdit.Tests"
        test = "KhaozEngine.Tests.TileEdit.ArchetypeHeightProcessTests.MeasuresTexturedArchetypeWithoutDecodingItsDamagedTexture"
        native_reason = "Set KE_NATIVE_TESTS=1 to run native tests."
        other = "KhaozEngine.Tests.Native.NativeLoaderTests.LoadsLibrary"
        headless = trx(project, **{RUNS: None})
        pr = {"Linux x64 product": trx(project, **{RUNS: None, test: native_reason})}
        queue = {"Linux x64 product": headless,
                 "Linux x64 native skips": trx("KhaozEngine.Native.Tests", **{other: native_reason}),
                 "Native managed": trx("KhaozEngine.Native.Tests", **{other: None})}
        status, output = self.compare(pr, queue)
        self.assertEqual(1, status)
        self.assertIn(test, output)
        self.assertIn("::error ", output)

    def test_the_weekly_managed_renderer_receipt_needs_its_entry(self):
        pr = {"Linux x64 product": trx(self.GPU_PROJECT, **{self.RECEIPT: "Requires the weekly managed renderer receipt."})}
        queue = {"Linux x64 product": trx(self.GPU_PROJECT, **{self.EXISTING_GPU_FACT: self.GPU_REASON}),
                 "Metal render-1": trx(self.GPU_PROJECT, **{self.EXISTING_GPU_FACT: None})}
        status, output = self.compare(pr, queue)
        self.assertEqual(1, status)
        self.assertIn(self.RECEIPT, output)
        entry, = (entry for entry in ROSTER["tests"] if entry["test"] == self.RECEIPT)
        self.assertEqual(0, self.compare(pr, queue, [entry])[0])

    def test_a_job_that_skipped_for_the_reason_cannot_vouch_for_it(self):
        pr = {"Linux x64 product": trx(self.GPU_PROJECT, **{self.GPU_FACT: self.GPU_REASON})}
        queue = {"Linux x64 product": trx(self.GPU_PROJECT, **{self.EXISTING_GPU_FACT: self.GPU_REASON}),
                 "Metal render-1": trx(self.GPU_PROJECT, **{self.EXISTING_GPU_FACT: None, LATER: self.GPU_REASON})}
        self.assertEqual(1, self.compare(pr, queue)[0])

    def test_a_test_taken_off_the_list_warns_when_a_landing_job_can_run_it(self):
        blocked = "These mutations target the bundled HLSL compiled by Direct3D 11."
        queue = {"Linux x64 product": trx(self.GPU_PROJECT, **{self.EXISTING_GPU_FACT: self.GPU_REASON, self.GPU_FACT: self.GPU_REASON}),
                 "Metal render-1": trx(self.GPU_PROJECT, **{self.EXISTING_GPU_FACT: None, self.GPU_FACT: blocked})}
        for reason, expected in ((self.GPU_REASON, 0), (blocked, 1)):
            with self.subTest(reason):
                status, output = self.compare({"Linux x64 product": trx(self.GPU_PROJECT, **{self.GPU_FACT: reason})}, queue)
                self.assertEqual(expected, status, output)
                self.assertIn("::error " if expected else "::warning ", output)
                self.assertIn(self.GPU_FACT, output)

    def test_a_landing_pass_also_covers_a_test_that_the_pr_did_not_select(self):
        pr = {"Linux x64 product": trx(self.GPU_PROJECT, **{RUNS: None})}
        queue = {"Metal render-1": trx(self.GPU_PROJECT, **{self.EXISTING_GPU_FACT: None})}
        self.assertEqual(0, self.compare(pr, queue, names=[(self.GPU_PROJECT, self.EXISTING_GPU_FACT)])[0])

    def test_a_test_in_an_unknown_project_warns(self):
        pr = {"New project": trx("New.Tests", **{LATER: "needs a window"})}
        status, output = self.compare(pr, {"Metal render-1": trx(**{RUNS: None})})
        self.assertEqual(0, status)
        self.assertIn("::warning ", output)
        self.assertIn("New.Tests", output)
        self.assertIn(LATER, output)

    def test_selective_pr_posts_notices_for_listed_test_sources(self):
        entries = [
            dict(test="Example.Window.Opens", reason="Local window", runs="By hand"),
            dict(test="Example.Other", reason="Private case", runs="By hand"),
            dict(test="Example.Oracle", reason="Private inputs", runs="By hand"),
            dict(test="gpu.Metal.Timestamps", reason="Physical GPU", runs="On a Mac"),
        ]
        with tempfile.TemporaryDirectory() as scratch, chdir(scratch), redirect_stdout(StringIO()) as output:
            RULE.git("init", "-q")
            native = Path("native/tests/test_metal.cpp")
            native.parent.mkdir(parents=True)
            sources = {
                Path("Window.With Space.cs"): "namespace Example; class Window { public void Opens() {} }",
                Path("Other.cs"): "namespace Example; class Other {}",
                Path("OracleCases.cs"): "namespace Example.Oracle; class Cases { [Fact] public void Checks() {} }",
                native: 'TEST_CASE("Timestamps") {}',
            }
            for path, source in sources.items():
                path.write_text(source)
            RULE.git("add", "--all")
            commit = ("-c", "user.name=Test", "-c", "user.email=test@example.test", "commit", "-qm")
            RULE.git(*commit, "base")
            for path in sources.keys() - {Path("Other.cs"), native}:
                path.write_text(sources[path] + "\n")
            native.unlink()
            RULE.git("add", "--all")
            RULE.git(*commit, "pull request checkout")
            head = RULE.git("rev-parse", "HEAD").decode().strip()
            args = ["script", "pull-request", scratch, "--run", "7", "--full", "false", "--head", head]
            with patch.object(sys, "argv", args), patch.object(RULE, "GitHub", side_effect=AssertionError("selective run used API")):
                roster = Path("roster.json")
                roster.write_text(json.dumps(dict(groups=[], tests=entries)))
                with patch.object(RULE, "ROSTER", roster):
                    self.assertEqual(0, RULE.main())
        notices = [line for line in output.getvalue().splitlines() if line.startswith("::notice ")]
        self.assertEqual(3, len(notices))
        for entry in (entries[0], entries[2], entries[3]):
            self.assertTrue(any(entry["test"] in line and entry["reason"] in line for line in notices), notices)


def archive(**files):
    content = BytesIO()
    with ZipFile(content, "w", ZIP_DEFLATED) as target:
        for name, data in files.items():
            target.writestr(name, data)
    return content.getvalue()


def refused(code, body=b"", **headers):
    message = Message()
    body = body if isinstance(body, BytesIO) else BytesIO(body)
    for name, value in headers.items():
        message[name.replace("_", "-")] = str(value)
    return HTTPError("https://example.test", code, "refused", message, body)


def listing(key, *rows):
    return json.dumps({"total_count": len(rows), key: rows}).encode()


def short_listing(key, total, *rows):
    return json.dumps({"total_count": total, key: rows}).encode()


def job(name, *steps, conclusion="success"):
    return dict(id=name, name=name, conclusion=conclusion, steps=[dict(name=step, conclusion=ended) for step, ended in steps])


LINUX = job("Linux", (RULE.KEEP + "linux", "success"), (RULE.KEEP + "other", "skipped"))
VERDICT = job(RULE.VERDICT, ("Check", None), conclusion=None)
ARCHIVE = dict(id=1, name="linux", expired=False, created_at="2026-01-01T10:00:00Z")
MARKER = dict(id=3, name=RULE.FULL + "7", expired=False, created_at="2026-01-01T11:00:00Z")
LANDINGS = "workflows/product-ci.yml/runs"


def results(second=None, **outcomes):
    more = {"second.xml": second} if second else {}
    return archive(**{"tests.trx": trx(**outcomes), RULE.NAMES: f"{PROJECT}\t{RUNS}\n", **more})


GOOD = results(**{RUNS: None})
# The middle of the compressed data, so that the archive itself still opens.
DAMAGED = GOOD[:90] + bytes(40) + GOOD[130:]


class Stalled(BytesIO):
    def read1(self, size=-1):
        raise TimeoutError

    read = read1


class DownloadTests(unittest.TestCase):
    """GitHub answers each request with the next entry of its list, and stays with the last one."""

    def dripping(self, content, seconds):
        """An answer that needs these seconds of the test's clock for each tenth of its content."""
        test, size = self, len(content) // 9

        class Dripping(BytesIO):
            def read1(self, _=-1):
                test.clock += seconds
                return super().read1(size)

            def read(self, wanted=-1):
                return b"".join(iter(self.read1, b""))

        return lambda: Dripping(content)

    def ask(self, action, answers):
        asked, self.waits, self.clock, self.timeouts = [], [], 0, []

        def pause(seconds):
            self.waits.append(seconds)
            self.clock += seconds

        def answer(request, timeout):
            self.timeouts.append(timeout)
            endpoint = request.full_url.partition("/actions/")[2].partition("?")[0]
            asked.append(endpoint)
            given = answers[endpoint]
            given = given[min(asked.count(endpoint), len(given)) - 1] if isinstance(given, list) else given
            if isinstance(given, Exception):
                raise given
            return given() if callable(given) else BytesIO(given)

        with tempfile.TemporaryDirectory() as scratch, patch.object(RULE, "urlopen", answer), patch.object(RULE, "sleep", pause), \
                patch.object(RULE, "monotonic", lambda: self.clock), \
                patch.dict("os.environ", {"GITHUB_REPOSITORY": "owner/engine", "GH_TOKEN": "token", "GITHUB_STEP_SUMMARY": scratch + "/summary"}), \
                redirect_stderr(StringIO()), redirect_stdout(StringIO()) as self.output:
            return action(Path(scratch) / "results")

    def fetch(self, answers):
        def action(folder):
            RULE.fetch(RULE.GitHub(), 7, folder, True)
            return RULE.read([folder])[0].ran

        return self.ask(action, {"runs/7/jobs": listing("jobs", LINUX, VERDICT), "runs/7/artifacts": listing("artifacts", ARCHIVE),
                                 "artifacts/1/zip": GOOD, **answers})

    def landing(self, answers, full="true", reused=None, unset=()):
        def action(folder):
            for name in unset:
                del os.environ[name]
            command = ["script", "landing", str(folder), "--run", "7", "--full", full, *(["--reused", reused] if reused else [])]
            roster = folder.with_name("roster.json")
            roster.write_text(json.dumps(dict(groups=[], tests=[])))
            with patch.object(sys, "argv", command), patch.object(RULE, "ROSTER", roster), \
                    patch.object(RULE, "windows_test_projects", return_value=[]):
                return RULE.main()

        return self.ask(action, {f"runs/{run}/{key}": listing(key, *rows) for run in (7, 8) for key, rows in
                                 (("jobs", (LINUX, VERDICT)), ("artifacts", (ARCHIVE,)))} | {"artifacts/1/zip": GOOD} | answers)

    def pull_request(self, answers, *listed):
        """A pull request that skipped a test. Landing 8 ran it, and the archives of the other landings do not have it."""
        def action(folder):
            command = ["script", "pull-request", str(folder), "--run", "7", "--full", "true"]
            roster = folder.with_name("roster.json")
            entries = [dict(test=name, reason="Needs a window", runs="By hand") for name in listed]
            roster.write_text(json.dumps(dict(groups=[], tests=entries)))
            with patch.object(sys, "argv", command), patch.object(RULE, "ROSTER", roster):
                return RULE.main()

        ran, other = dict(ARCHIVE, id=2), dict(ARCHIVE, id=4)
        return self.ask(action, {
            **{f"runs/{run}/jobs": listing("jobs", LINUX, VERDICT) for run in (6, 7, 8, 9, 10)},
            **{f"runs/{run}/artifacts": listing("artifacts", other, MARKER) for run in (6, 9, 10)},
            "runs/7/artifacts": listing("artifacts", ARCHIVE),
            "runs/8/artifacts": listing("artifacts", ran, MARKER),
            LANDINGS: listing("workflow_runs", dict(id=8), dict(id=6)),
            "artifacts/1/zip": results(**{RUNS: None, LATER: "needs a window"}),
            "artifacts/2/zip": results(**{RUNS: None, LATER: None}),
            "artifacts/4/zip": results(**{RUNS: None}),
            **answers,
        })

    def test_the_pr_uses_the_newest_landing_with_a_full_pass_marker(self):
        self.assertEqual(0, self.pull_request({}))
        self.assertEqual(1, self.pull_request({LANDINGS: listing("workflow_runs", dict(id=6), dict(id=8))}))
        self.assertEqual(0, self.pull_request({
            LANDINGS: listing("workflow_runs", *(dict(id=number) for number in (10, 9, 8, 6))),
            "runs/10/artifacts": listing("artifacts", dict(ARCHIVE, id=4), dict(MARKER, expired=True)),
            "runs/9/artifacts": listing("artifacts", dict(ARCHIVE, id=4)),
        }))

    def test_an_entry_whose_test_ran_in_the_pr_fails_it(self):
        for landing in ({}, {LANDINGS: listing("workflow_runs")}):
            for name, expected in ((RUNS, 1), (LATER, 0)):
                with self.subTest(name, landing=landing):
                    self.assertEqual(expected, self.pull_request(landing, name))

    def test_a_job_list_that_changes_while_it_is_read_is_read_again(self):
        water = job("Water")
        for label, *pages in (
                ("the count falls", short_listing("jobs", 4, LINUX, VERDICT), short_listing("jobs", 3, water)),
                ("two pages overlap", short_listing("jobs", 3, LINUX, VERDICT), short_listing("jobs", 3, VERDICT, water))):
            with self.subTest(label):
                self.assertEqual(0, self.pull_request({"runs/7/jobs": [*pages, listing("jobs", LINUX, VERDICT, water)]}))
                self.assertEqual([5], self.waits)
                self.assertEqual(1, self.pull_request({"runs/7/jobs": pages * 4}))
                self.assertIn("::error ", self.output.getvalue())

    def test_a_landing_that_cannot_be_read_warns_and_cannot_fail_a_pr(self):
        gone, broken = {"artifacts/2/zip": results(**{RUNS: None})}, results(b"<broken/>", **{RUNS: None})
        self.assertEqual(1, self.pull_request(gone))
        for label, answers in (
                ("no landing", {LANDINGS: listing("workflow_runs")}),
                ("unreadable jobs", {"runs/8/jobs": refused(403)}),
                ("a job is not listed", {"runs/8/jobs": [short_listing("jobs", 3, LINUX, VERDICT), short_listing("jobs", 3)]}),
                ("a job is listed twice", {"runs/8/jobs": [short_listing("jobs", 3, LINUX, VERDICT), short_listing("jobs", 3, LINUX)]}),
                ("broken file beside a good one", {"artifacts/2/zip": broken}),
                ("missing archive", {"runs/8/artifacts": listing("artifacts", MARKER)}),
                ("no results kept", {"runs/8/jobs": listing("jobs", job("Linux"), VERDICT)})):
            with self.subTest(label):
                self.assertEqual(0, self.pull_request(gone | answers))
                self.assertIn("::warning ", self.output.getvalue())

    def test_incomplete_results_of_the_pr_itself_are_an_error(self):
        sequence, broken = (results(second=second, **{RUNS: None, LATER: "needs a window"}) for second in (b"<TestSequence/>", b"<broken/>"))
        self.assertEqual(0, self.pull_request({}))
        self.assertEqual(0, self.pull_request({"artifacts/1/zip": sequence}))
        for label, answers in (
                ("unfinished job", {"runs/7/jobs": listing("jobs", LINUX, job("Metal", conclusion=None))}),
                ("cancelled job", {"runs/7/jobs": listing("jobs", LINUX, job("Metal", conclusion="cancelled"))}),
                ("failed job", {"runs/7/jobs": listing("jobs", LINUX, job("Metal", conclusion="failure"))}),
                ("job over its time", {"runs/7/jobs": listing("jobs", LINUX, job("Metal", conclusion="timed_out"))}),
                ("a job is not listed", {"runs/7/jobs": [short_listing("jobs", 3, LINUX, VERDICT), short_listing("jobs", 3)]}),
                ("a job is listed twice", {"runs/7/jobs": [short_listing("jobs", 3, LINUX, VERDICT), short_listing("jobs", 3, LINUX)]}),
                ("broken file beside a good one", {"artifacts/1/zip": broken}),
                ("unreadable jobs", {"runs/7/jobs": refused(403)}),
                ("missing archive", {"runs/7/artifacts": listing("artifacts")}),
                ("damaged archive", {"artifacts/1/zip": DAMAGED}),
                ("no results kept", {"runs/7/jobs": listing("jobs", job("Linux"), VERDICT)})):
            with self.subTest(label):
                self.assertEqual(1, self.pull_request(answers))
                self.assertIn("::error ", self.output.getvalue())

    def test_a_fault_is_repeated_three_times_with_longer_waits(self):
        for name, endpoint, fault in (
                ("server", "artifacts/1/zip", refused(502)), ("network", "runs/7/jobs", URLError("reset")),
                ("time", "artifacts/1/zip", TimeoutError()), ("broken JSON", "runs/7/artifacts", b'{"total_count": 1, "arti'),
                ("other JSON", "runs/7/jobs", b"{}"), ("a JSON list", "runs/7/artifacts", b"[]"),
                ("refusal without its text", "runs/7/jobs", refused(403, Stalled())),
                ("no archive", "artifacts/1/zip", b"PK"), ("damaged archive", "artifacts/1/zip", DAMAGED)):
            with self.subTest(name):
                good = {"artifacts/1/zip": GOOD, "runs/7/jobs": listing("jobs", LINUX), "runs/7/artifacts": listing("artifacts", ARCHIVE)}[endpoint]
                self.assertEqual({(PROJECT, RUNS)}, self.fetch({endpoint: [fault, fault, fault, good]}))
                self.assertEqual([5, 15, 45], self.waits)
                with self.assertRaises(RULE.Unavailable):
                    self.fetch({endpoint: fault})
                self.assertEqual([5, 15, 45], self.waits)

    def test_a_rate_limit_waits_as_long_as_github_asks(self):
        for name, fault, least in (("named", refused(429, retry_after=70), 70), ("secondary", refused(403, b"a secondary rate limit"), 60),
                                   ("used up", refused(403, x_ratelimit_remaining=0, x_ratelimit_reset=int(time.time()) + 90), 85),
                                   ("no limit", refused(403, b"no access"), 5)):
            with self.subTest(name):
                self.fetch({"artifacts/1/zip": [fault, GOOD]})
                self.assertEqual(1, len(self.waits))
                self.assertTrue(least <= self.waits[0] <= least + 10, self.waits)
        with self.assertRaises(RULE.Unavailable):
            self.fetch({"artifacts/1/zip": [refused(429, retry_after=3600), GOOD]})
        self.assertEqual([], self.waits)

    def test_an_answer_that_only_drips_ends_at_the_time_limit(self):
        piece = RULE.SECONDS // 4
        self.assertEqual({(PROJECT, RUNS)}, self.fetch({"artifacts/1/zip": [self.dripping(GOOD, piece), GOOD]}))
        self.assertEqual([5], self.waits)
        self.assertLessEqual(self.clock, RULE.SECONDS + piece + 5)
        self.assertLessEqual(max(self.timeouts), RULE.SECONDS)

    def test_the_token_does_not_follow_an_archive_to_its_host(self):
        seen = {}

        class Host(BaseHTTPRequestHandler):
            def do_GET(self):
                seen[self.server.server_port] = self.headers.get("Authorization")
                storage = self.server is hosts[1]
                self.send_response(200 if storage else 302)
                if not storage:
                    self.send_header("Location", f"http://localhost:{hosts[1].server_port}/archive")
                self.end_headers()
                self.wfile.write(GOOD if storage else b"")

            def log_message(self, *_):
                pass

        hosts = [HTTPServer(("127.0.0.1", 0), Host) for _ in range(2)]
        for host in hosts:
            threading.Thread(target=host.serve_forever, daemon=True).start()
            self.addCleanup(host.server_close)
            self.addCleanup(host.shutdown)
        api, storage = (host.server_port for host in hosts)
        with tempfile.TemporaryDirectory() as folder, patch.dict("os.environ", {
                "GITHUB_API_URL": f"http://127.0.0.1:{api}", "GITHUB_REPOSITORY": "owner/engine", "GH_TOKEN": "token", "no_proxy": "*"}):
            RULE.GitHub().unpack(ARCHIVE, folder)
            self.assertTrue((Path(folder) / "tests.trx").is_file())
        self.assertEqual({api: "Bearer token", storage: None}, seen)

    def test_a_check_without_its_token_or_repository_says_so(self):
        for unset in (["GH_TOKEN"], ["GITHUB_REPOSITORY"], ["GH_TOKEN", "GITHUB_REPOSITORY"]):
            for full, expected in (("true", 1), ("false", 0)):
                with self.subTest(unset=unset, full=full):
                    self.assertEqual(expected, self.landing({}, full=full, unset=unset))
                    self.assertEqual(([], []), (self.timeouts, self.waits))
                    for part in (RULE.SETUP, *unset):
                        self.assertIn(part, self.output.getvalue())
                    self.assertNotIn(RULE.MISSING, self.output.getvalue())

    def test_the_archive_of_the_last_attempt_counts(self):
        older = dict(ARCHIVE, id=5, created_at="2026-01-01T09:00:00Z")
        for rows in ((ARCHIVE, older), (older, ARCHIVE)):
            self.assertEqual({(PROJECT, RUNS)}, self.fetch({"runs/7/artifacts": listing("artifacts", *rows), "artifacts/5/zip": b"older"}))

    def test_a_job_that_github_still_shows_as_open_blames_no_test(self):
        for name, row in (("job", job("Mac", conclusion=None)), ("step", job("Mac", (RULE.KEEP + "mac", None)))):
            with self.subTest(name):
                late = listing("jobs", LINUX, row)
                self.assertEqual({(PROJECT, RUNS)}, self.fetch({"runs/7/jobs": [late, listing("jobs", LINUX, VERDICT)]}))
                self.assertEqual([5], self.waits)
                self.assertEqual(1, self.landing({"runs/7/jobs": late}))
                self.assertIn("Mac", self.output.getvalue())
                self.assertIn(RULE.MISSING, self.output.getvalue())

    def test_only_a_landing_with_every_suite_is_red_over_a_missing_answer(self):
        marked = {"runs/8/artifacts": listing("artifacts", ARCHIVE, MARKER)}
        self.assertEqual(0, self.landing({}))
        for name, answers in (("server", {"artifacts/1/zip": refused(502)}), ("broken JSON", {"runs/7/jobs": b"{"}),
                              ("damaged archive", {"artifacts/1/zip": DAMAGED})):
            for landing, expected in ((dict(full="true"), 1), (dict(full="false"), 0), (dict(full="false", reused="8"), 0),
                                      (dict(full="true", reused="8"), 0), (dict(full="true", reused="8", marked=True), 1)):
                with self.subTest(name, **landing):
                    more = marked if landing.pop("marked", False) else {}
                    self.assertEqual(expected, self.landing({**answers, **more}, **landing))


class LoggerTests(unittest.TestCase):
    """Each GPU row of a landing that keeps its results also writes them."""

    GPU = "cross-platform-gpu.yml"

    class Row(Context):
        def __init__(self, workflow, job, matrix, event):
            super().__init__(None, job, matrix)
            self.workflow, self.event = workflow, event

        def lookup(self, head, *rest):
            if head == "matrix":
                return self.matrix.get(rest[0])
            if head == "env":
                return self.resolve(self.workflow["jobs"][self.job]["env"][rest[0]])
            return {("github", "event_name"): self.event, ("inputs", "pr-stage-source"): "current"}.get((head, *rest))

    def test_every_row_that_keeps_its_results_writes_them(self):
        workflow = WORKFLOWS[self.GPU]
        plan = next(step["run"] for step in workflow["jobs"]["legs"]["steps"] if "gpu-test-shards.py expand" in step.get("run", ""))
        legs = re.search(r"all='(\[.*?\n *\])'", plan, re.S)[1]
        steps = workflow["jobs"]["gpu-golden"]["steps"]
        keeps = [step for step in steps if step.get("name", "").startswith(RULE.KEEP)]
        suite, = (step for step in steps if "KE_TEST_LOGGER_ARGS" in step.get("env", {}))
        for event, renderer in (("merge_group", "managed"), ("pull_request", "managed"), ("workflow_dispatch", "both")):
            planned = subprocess.run([sys.executable, "-B", SCRIPTS / "gpu-test-shards.py", "expand"], input=legs, text=True, check=True,
                                     capture_output=True, env={"PATH": "", "EVENT": event, "WANT": "all", "RENDERER": renderer}).stdout
            rows = json.loads(re.search(r"^matrix=(.*)$", planned, re.M)[1])["include"]
            self.assertGreater(len(rows), 2)
            for matrix in rows:
                with self.subTest(event=event, leg=matrix["leg"], shard=matrix["shard"]):
                    row = self.Row(workflow, "gpu-golden", matrix, event)
                    keep, = (step for step in keeps if row.holds(row.condition(step["if"])))
                    files = row.resolve(keep["with"]["path"]).split()
                    if matrix.get("nativeRenderer"):
                        self.assertIn(f"TestResults/native-renderer-{matrix['backend']}.trx", files)
                        continue
                    self.assertIn("TestResults/*.trx", files)
                    if matrix.get("windowsVulkanContracts"):
                        self.assertIn("TestResults/windows-vulkan-contracts/*.trx", files)
                    self.assertIn("--logger trx", row.resolve(suite["env"]["KE_TEST_LOGGER_ARGS"]))


class RepositoryTests(unittest.TestCase):
    # A command that lists names runs no test.
    STARTS_TESTS = re.compile(r"""\bdotnet["']?[\s,]+["']?(?:test|vstest)\b(?!.*(?:--list-tests|/ListFully))|(?:\bctest|CTEST_EXE)\b.*(?:--output-junit|--test-dir)""")
    SCRIPT = re.compile(r"(?:[\w.-]+/)*scripts/[\w.-]+\.(?:sh|py|ps1)")
    # It reads the list of projects in run-managed-tests.py and starts nothing.
    STARTS_NOTHING = frozenset({"scripts/ci-product-build.py"})

    def starts_tests(self, text, seen=STARTS_NOTHING):
        """Whether a step or a script starts tests, by itself or through another script."""
        lines = [line for line in re.sub(r"\\\n", " ", text).splitlines() if not line.lstrip().startswith("#")]
        if any(self.STARTS_TESTS.search(line) for line in lines):
            return True
        named = {name for line in lines for name in self.SCRIPT.findall(line)} - seen
        return any(self.starts_tests((ROOT / name).read_text(), seen | named) for name in named if (ROOT / name).is_file())

    def step_starts_tests(self, step):
        # A job can check this repository out into a folder of its own and use the action from there.
        local = re.fullmatch(r"\./(?:[\w-]+/)?(\.github/actions/[\w-]+)", step.get("uses", ""))
        return self.starts_tests((ROOT / local[1] / "action.yml").read_text() if local else step.get("run", ""))

    def test_the_scripts_that_start_tests_are_seen(self):
        for name, starts in (("scripts/ci-product-sql.sh", True), ("scripts/test-native-physics-stage.sh", True),
                             ("native/scripts/run-managed-tests.py", True), ("native/scripts/test-sanitized-gpu-driver.sh", True),
                             ("scripts/vulkan-suite-discover.sh", False), ("scripts/gpu-shard-build.sh", False)):
            with self.subTest(name):
                self.assertEqual(starts, self.starts_tests(f"sh {name} now"))

    def test_a_call_is_left_out_only_by_a_condition_that_is_known(self):
        dispatch = "github.event_name == 'workflow_dispatch' && inputs.legs == 'desktop-packed'"
        self.assertTrue(landing_makes_call(None))
        self.assertTrue(landing_makes_call(SCOPED + "needs.scope.outputs.pr-gpu == 'true'"))
        self.assertFalse(landing_makes_call(dispatch))
        for unknown in (f"!({dispatch})", f"{dispatch} || inputs.always == 'true'", "inputs.legs == 'desktop-packed'",
                        f"!(inputs.more == 'true' && {dispatch})"):
            with self.subTest(unknown), self.assertRaises(ValueError):
                landing_makes_call(unknown)

    def test_native_result_archives_are_discoverable_by_the_landing_census(self):
        workflow = WORKFLOWS["product-ci.yml"]
        rids = ("linux-x64", "linux-arm64", "osx-arm64", "win-x64")
        # The managed jobs share their steps, and only the one on a Mac keeps the Metal archive.
        managed = {"native-metal-results": ["*.trx"], "native-managed-results-${{ matrix.rid }}": ["native-results"]}
        native = {"native-results-${{ matrix.rid }}": ["ctest*.xml", "shipping-objects.txt", "qualified-build.json", "object-fill.json"]}
        for job, expected in (
                *((f"native-build-{rid}", native) for rid in rids),
                *((f"native-managed-{rid}", managed) for rid in rids),
                ("native-worlddata", {"native-worlddata-results-${{ matrix.rid }}": ["ctest*.xml", "object-fill.json"]}),
                ("native-physics", {"native-physics-results-${{ matrix.rid }}": ["native-results"]})):
            with self.subTest(job=job):
                kept = {step["with"]["name"]: [path.rsplit("/", 1)[1] for path in step["with"]["path"].splitlines()]
                        for step in workflow["jobs"][job]["steps"] if step.get("name", "").startswith(RULE.KEEP)}
                self.assertEqual(expected, kept)

    def test_pr_and_landing_censuses_run_before_the_full_marker(self):
        workflow = WORKFLOWS["product-ci.yml"]
        verdict = workflow["jobs"]["ci-passed"]
        steps = verdict["steps"]
        finish, = (step for step in steps if "/ci-finish@" in step.get("uses", ""))
        landing, = (step for step in steps if "tests-without-a-run.py landing" in step.get("run", ""))
        pr, = (step for step in steps if "tests-without-a-run.py pull-request" in step.get("run", ""))
        self.assertEqual("CI passed", verdict["name"])
        self.assertEqual({"actions": "read", "contents": "read"}, verdict["permissions"])
        self.assertLess(steps.index(pr), steps.index(finish))
        self.assertLess(steps.index(landing), steps.index(finish))
        self.assertLess(pr["timeout-minutes"], verdict["timeout-minutes"])
        self.assertNotIn("${{", pr["run"])
        self.assertEqual("${{ github.token }}", pr["env"]["GH_TOKEN"])
        self.assertEqual("${{ needs.scope.outputs.pr-full == 'true' }}", pr["env"]["FULL"])
        for event in ("pull_request", "merge_group", "push"):
            row = LoggerTests.Row(workflow, "ci-passed", {}, event)
            self.assertEqual(event == "pull_request", row.holds(row.condition(pr["if"])))
        checkout = steps[0]["with"]
        self.assertFalse(checkout["persist-credentials"])
        self.assertEqual(2, LoggerTests.Row(workflow, "ci-passed", {}, "pull_request").resolve(checkout["fetch-depth"]))

    def test_a_gap_fails_the_pr_and_a_time_limit_does_not(self):
        step, = (step for step in WORKFLOWS["product-ci.yml"]["jobs"]["ci-passed"]["steps"]
                 if "tests-without-a-run.py pull-request" in step.get("run", ""))
        with tempfile.TemporaryDirectory() as scratch:
            stub = Path(scratch) / "timeout"
            stub.write_text("#!/bin/sh\nexit $ENDED\n")
            stub.chmod(0o755)
            for ended, expected in ((0, 0), (1, 1), (2, 2), (124, 0), (137, 0)):
                with self.subTest(ended):
                    env = {**os.environ, "PATH": f"{scratch}{os.pathsep}{os.environ['PATH']}", "NEEDS": "{}", "FULL": "true",
                           "ENDED": str(ended), "RUNNER_TEMP": scratch, "GITHUB_RUN_ID": "7", "GITHUB_SHA": "0" * 40}
                    done = subprocess.run(["bash", "-eo", "pipefail", "-c", step["run"]], env=env, capture_output=True, text=True)
                    self.assertEqual(expected, done.returncode, done.stderr)

    def test_every_job_that_runs_tests_keeps_its_results(self):
        found = 0
        for file, workflow in WORKFLOWS.items():
            for name, job in workflow["jobs"].items():
                steps = job.get("steps", [])
                kept = {step["name"].removeprefix(RULE.KEEP): step for step in steps if step.get("name", "").startswith(RULE.KEEP)}
                if not any(map(self.step_starts_tests, steps)):
                    self.assertFalse(kept)
                    continue
                found += 1
                with self.subTest(file=file, job=name):
                    self.assertTrue(kept)
                    for archive, step in kept.items():
                        self.assertEqual(archive, step["with"]["name"])
                        self.assertEqual("${{ github.run_attempt > 1 }}", step["with"]["overwrite"])
        self.assertGreater(found, 10)

    def test_every_entry_says_why_and_where(self):
        native = {line for path in (ROOT / "native/ci/required-ctest").glob("*.txt") for line in path.read_text().splitlines()}
        for entry in ROSTER["tests"]:
            with self.subTest(entry["test"]):
                self.assertTrue(entry["reason"] and entry["runs"])
                self.assertLessEqual(set(entry), {"test", "project", "reason", "runs"})
                self.assertTrue(entry["test"].startswith(("KhaozEngine.Tests.", "Renderer.Perf.Tests.")) or entry["test"] in native)
        for group in ROSTER["groups"]:
            with self.subTest(group["filter"]):
                self.assertTrue(group["reason"] and group["runs"])
                self.assertRegex(group["filter"], r"^\w+=\w+$")


if __name__ == "__main__":
    unittest.main()

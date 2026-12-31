#!/usr/bin/env python3
"""Contracts for the Windows Vulkan fixture receipt."""

from contextlib import redirect_stdout
import io
import json
import os
from pathlib import Path
import re
import runpy
import subprocess
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ET

from fixture_upload_host import FixtureUploadHost

SCRIPTS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SCRIPTS))
FIXTURES = runpy.run_path(str(SCRIPTS / "windows-vulkan-fixtures.py"))
from stage_fixture_artifact import RESOLVER
from vulkan_suite_results import TRX

ASSEMBLY = "KhaozEngine.Gpu.Vulkan.Tests"
CLASS = "KhaozEngine.Tests.Gpu.VulkanCandidate.CandidateTests"


def fact(number, name, scenario=None):
    method = f"{CLASS}.{name}"
    display = method if scenario is None else f'{method}(scenario: "{scenario}")'
    return ASSEMBLY, method, display, str(number)


def trx(path, *rows, outcome="Passed"):
    root = ET.Element(TRX + "TestRun")
    for _, method, display, identity in rows:
        class_name, method_name = method.rsplit(".", 1)
        unit = ET.SubElement(root, TRX + "UnitTest", id=identity)
        ET.SubElement(unit, TRX + "TestMethod", codeBase=rf"D:\tests\{ASSEMBLY.lower()}.dll",
                      className=class_name, name=method_name)
        ET.SubElement(root, TRX + "UnitTestResult", testId=identity, testName=display, outcome=outcome,
                      executionId=f"run-{identity}")
    ET.ElementTree(root).write(path)


def holds(text, properties):
    """Evaluate a test filter as VSTest does, where & binds closer than |."""
    tokens = re.findall(r"[()&|]|[^()&|]+", text)

    def either():
        found = both()
        while tokens[:1] == ["|"]:
            tokens.pop(0)
            found = both() or found
        return found

    def both():
        found = condition()
        while tokens[:1] == ["&"]:
            tokens.pop(0)
            found = condition() and found
        return found

    def condition():
        token = tokens.pop(0)
        if token == "(":
            found = either()
            assert tokens.pop(0) == ")", text
            return found
        name, operator, value = re.fullmatch(r"(\w+)(!~|!=|~|=)(.+)", token).groups()
        known = properties.get(name, "").casefold()
        found = value.casefold() in known if "~" in operator else value.casefold() == known
        return found != operator.startswith("!")

    found = either()
    assert not tokens, text
    return found


def stand_in(name, arguments):
    """The tools of a Windows runner, on the cases in cases.json. A step writes down which loader each test host got."""
    if name == "cygpath":
        return print(arguments[-1])
    if name == "python":
        os.execv(sys.executable, [sys.executable, "-B", str(SCRIPTS / Path(arguments[1]).name), *arguments[2:]])
    text = arguments[1] if name == "discover" else arguments[arguments.index("--filter") + 1]
    if '"' in text:
        sys.exit("MSB4177: Invalid property.")
    rows = [row for row, traits in json.loads(Path("cases.json").read_text())
            if holds(text, {"FullyQualifiedName": row[1], "DisplayName": row[2], **traits})]
    if name == "discover":
        with open(arguments[0], "a", encoding="utf-8") as stream:
            stream.writelines(json.dumps(row) + "\n" for row in rows)
        return
    logger = arguments[arguments.index("--logger") + 1].partition("LogFileName=")[2]
    trx(Path(arguments[arguments.index("--results-directory") + 1], logger), *rows)
    with open("hosts.jsonl", "a", encoding="utf-8") as stream:
        stream.write(json.dumps([os.environ["KHAOZ_NATIVE_VULKAN_LOADER"], len(rows)]) + "\n")
    sys.exit(int(os.environ.get("HOST_EXIT", "0")))


class ReceiptTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.audited = fact(1, "HeadlessCreationUsesTheCandidate")
        self.wait = fact(2, "InconclusiveWaitPreservesWorkForTheNextDrain")
        self.startup = fact(3, "PinnedStartupReportsLibraryAndDriverRefusals", "stale")
        self.partial = [
            fact(4, "CandidateNativeAssetRefusalsCarryTheirIdentifiers", "missing-loader-bootstrap"),
            fact(5, "CandidateNativeAssetRefusalsCarryTheirIdentifiers", "missing-pipeline-export"),
            fact(6, "PinnedStartupReportsLibraryAndDriverRefusals", "missing-pipeline-export"),
        ]
        self.inventory("all-contracts-discovery", [self.audited, self.wait, self.startup, *self.partial])
        self.inventory("discovery", [self.audited])
        self.inventory("fixture-discovery", [self.wait, self.startup])
        self.wait_results = self.root / "windows-vulkan-wait.trx"
        self.extra_results = self.root / "windows-vulkan-additional.trx"
        trx(self.wait_results, self.wait)
        trx(self.extra_results, self.startup)
        (self.root / "provenance.json").write_text('{"run": 42, "attempt": 2}', encoding="utf-8")

    def inventory(self, name, rows):
        (self.root / f"{name}.jsonl").write_text("".join(json.dumps(row) + "\n" for row in rows), encoding="utf-8")

    def check(self):
        with redirect_stdout(io.StringIO()):
            refused = FIXTURES["check"](self.root, self.root)
        return refused, json.loads((self.root / "fixture-receipt.json").read_text(encoding="utf-8"))

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2548
    def test_both_runs_reconcile_with_discovery_except_the_partial_library_rows(self):
        refused, receipt = self.check()
        self.assertFalse(refused)
        self.assertEqual({"Passed": 2}, receipt["outcomes"])
        self.assertEqual(self.partial, list(map(tuple, receipt["selection"]["excluded"])))

        self.inventory("fixture-discovery", [self.wait])
        trx(self.extra_results, self.wait)
        refused, receipt = self.check()
        self.assertTrue(refused)
        self.assertEqual([self.startup], list(map(tuple, receipt["selection"]["missing"])))

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2548
    def test_a_missing_results_file_cannot_pass_the_fixture_census(self):
        self.wait_results.unlink()
        refused, receipt = self.check()
        self.assertTrue(refused)
        self.assertIn("FIXTURE_TRX_MISSING", receipt["problems"])
        self.assertEqual([self.wait], list(map(tuple, receipt["census"]["missing"])))

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2548
    def test_a_skip_is_recorded_as_a_failed_fixture_contract(self):
        trx(self.extra_results, self.startup, outcome="NotExecuted")
        refused, receipt = self.check()
        self.assertTrue(refused)
        self.assertEqual([{"test": self.startup[2], "outcome": "NotExecuted"}], receipt["failure_attribution"])


class ScriptTests(unittest.TestCase):
    """The real script with its real filters. The audited part is the one that the workflow selects."""

    LOADERS = ("missing", "stale", "missing-pipeline-export", "missing-driver-loader", "missing-loader-bootstrap")
    STARTUPS = ("missing", "stale", "missing-pipeline-export", "missing-driver-loader", "no-compatible-driver")

    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name).resolve()
        self.results = self.root / "results"
        for folder in ("results", "fixtures", "scripts", "tools"):
            (self.root / folder).mkdir()
        (self.root / "fixtures/provenance.json").write_text('{"run": 42, "attempt": 1}', encoding="utf-8")
        call = f"import runpy, sys; runpy.run_path({str(Path(__file__).resolve())!r})['stand_in'](sys.argv[1], sys.argv[2:])"
        for path, name in (("tools/dotnet", "dotnet"), ("tools/cygpath", "cygpath"), ("tools/python", "python"),
                           ("scripts/vulkan-suite-discover.sh", "discover")):
            (self.root / path).write_text(f'#!/bin/sh\nPYTHONPATH={str(Path(__file__).parent)!r} exec {sys.executable!r} -B -c "{call}" {name} "$@"\n')
            (self.root / path).chmod(0o755)
        names = [("OpensTheDevice", None, {}), ("DescribesACase", None, {"Category": "Diagnostic"}),
                 ("AWaitEnds", None, {"VulkanFixture": "Required"}), ("AWindowCloses", None, {"VulkanFixture": "Window"}),
                 ("DestroyRefusalsTellTheWindowHostWhatToDo", "busy", {"VulkanFixture": "Required"}),
                 *(("CandidateNativeAssetRefusalsCarryTheirIdentifiers", scenario, {}) for scenario in self.LOADERS),
                 *(("PinnedStartupReportsLibraryAndDriverRefusals", scenario, {}) for scenario in self.STARTUPS)]
        cases = [(fact(number, name, scenario), traits) for number, (name, scenario, traits) in enumerate(names)]
        (self.root / "cases.json").write_text(json.dumps(cases), encoding="utf-8")
        workflow = (SCRIPTS.parent / ".github/workflows/cross-platform-gpu.yml").read_text(encoding="utf-8")
        step = workflow.partition("- name: 'Test: Windows Vulkan provider contracts'")[2]
        self.audited = re.search(r"^ +filter='([^']+)'$", step, re.M)[1]

    def run_script(self, **environment):
        environment = {**os.environ, "PATH": f"{self.root / 'tools'}{os.pathsep}{os.environ['PATH']}",
                       "KE_VULKAN_SUITE_SYSTEM_LOADER": "system-loader", **environment}
        for command in (["scripts/vulkan-suite-discover.sh", "results/discovery.jsonl", self.audited],
                        [str(SCRIPTS / "test-windows-vulkan-fixtures.sh"), "project", "results", "fixtures"]):
            result = subprocess.run(["sh", *command], cwd=self.root, env=environment, capture_output=True, text=True)
        path = self.results / "fixture-receipt.json"
        return result, json.loads(path.read_text(encoding="utf-8")) if path.exists() else None

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2548
    def test_the_two_hosts_and_the_audited_part_run_every_case_but_three(self):
        result, receipt = self.run_script()
        self.assertEqual((0, []), (result.returncode, receipt and receipt["problems"]), result.stderr)
        self.assertEqual({"Passed": 10}, receipt["outcomes"])
        self.assertEqual({("missing-loader-bootstrap", 1), ("missing-pipeline-export", 2)},
                         {(name, sum(name in row[2] for row in receipt["selection"]["excluded"]))
                          for name in ("missing-loader-bootstrap", "missing-pipeline-export")})
        hosts = [json.loads(line) for line in (self.root / "hosts.jsonl").read_text().splitlines()]
        self.assertEqual([("khaoz_gpu_wait_fixture.dll", 1), ("system-loader", 9)],
                         [(loader.rpartition("\\")[2], count) for loader, count in hosts])

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2548
    def test_a_test_host_that_ends_red_fails_the_script(self):
        result, receipt = self.run_script(HOST_EXIT="1")
        self.assertEqual([], receipt["problems"])
        self.assertNotEqual(0, result.returncode)


class FetchTests(unittest.TestCase):
    BUILD, LIBRARY_RUN = 41, 42

    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.host = FixtureUploadHost(self.root, RESOLVER, FIXTURES["RID"])
        self.archive = self.host.publish(self.BUILD, FIXTURES["ARTIFACT"], FIXTURES["LIBRARIES"])
        self.host.publish(self.LIBRARY_RUN, "khaoz-native-stage-win-x64", ["inventory.json"])
        self.host.stage(self.LIBRARY_RUN, taken_over={"run": self.BUILD, "attempt": 1})

    def fetch(self):
        with self.host.online(), redirect_stdout(io.StringIO()):
            FIXTURES["fetch"](json.loads(self.host.receipt.read_text()), self.host.library, self.root / "fixtures")

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2548
    def test_the_fixtures_of_a_passed_on_stage_come_from_its_first_build(self):
        self.fetch()
        found = {path.name: path.read_text() for path in (self.root / "fixtures").glob("*.dll")}
        self.assertEqual({name: f"{name} of {self.BUILD}" for name in FIXTURES["LIBRARIES"]}, found)
        provenance = json.loads((self.root / "fixtures/provenance.json").read_text())
        self.assertEqual((self.BUILD, 1), (provenance["run"], provenance["attempt"]))

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2548
    def test_an_expired_or_incomplete_archive_is_refused(self):
        with self.subTest("expired"):
            self.host.answers[self.archive] = RESOLVER["ArtifactUnavailable"](1, ["gh"])
            self.assertRaises(RESOLVER["ArtifactUnavailable"], self.fetch)
        with self.subTest("a library is missing"):
            self.host.publish(self.BUILD, FIXTURES["ARTIFACT"], sorted(FIXTURES["LIBRARIES"])[1:])
            self.assertRaises(ValueError, self.fetch)


if __name__ == "__main__":
    unittest.main()

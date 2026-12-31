#!/usr/bin/env python3
"""Contracts for the Windows Vulkan fixture receipt."""

from contextlib import redirect_stdout
import io
import json
import os
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
import tempfile
import unittest

from fixture_upload_host import FixtureUploadHost
from packed_gpu_gate_workflows import Document
from windows_vulkan_tools import ASSEMBLY, install, trx

SCRIPTS = Path(__file__).resolve().parents[1]
WORKFLOWS = SCRIPTS.parent / ".github/workflows"
sys.path.insert(0, str(SCRIPTS))
FIXTURES = runpy.run_path(str(SCRIPTS / "windows-vulkan-fixtures.py"))
from stage_fixture_artifact import RESOLVER

CLASS = "KhaozEngine.Tests.Gpu.VulkanCandidate.CandidateTests"


def steps(workflow, job):
    return Document(workflow, (WORKFLOWS / workflow).read_text(encoding="utf-8")).read()["jobs"][job]["steps"]


def fact(number, name, scenario=None):
    method = f"{CLASS}.{name}"
    display = method if scenario is None else f'{method}(scenario: "{scenario}")'
    return ASSEMBLY, method, display, str(number)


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


class StepTests(unittest.TestCase):
    """The step of the workflow with the real script and its real filters."""

    LOADERS = ("missing", "stale", "missing-pipeline-export", "missing-driver-loader", "missing-loader-bootstrap")
    STARTUPS = ("missing", "stale", "missing-pipeline-export", "missing-driver-loader", "no-compatible-driver")

    @classmethod
    def setUpClass(cls):
        cls.step, = (step for step in steps("cross-platform-gpu.yml", "gpu-golden") if step.get("id") == "windows_vulkan_contracts")

    def run_step(self, **environment):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name).resolve()
        self.results = self.root / "TestResults/windows-vulkan-contracts"
        tools = install(self.root)
        shutil.copy(SCRIPTS / "test-windows-vulkan-fixtures.sh", self.root / "scripts")
        names = [("OpensTheDevice", None, {}), ("DescribesACase", None, {"Category": "Diagnostic"}),
                 ("AWaitEnds", None, {"VulkanFixture": "Required"}), ("AWindowCloses", None, {"VulkanFixture": "Window"}),
                 ("DestroyRefusalsTellTheWindowHostWhatToDo", "busy", {"VulkanFixture": "Required"}),
                 *(("CandidateNativeAssetRefusalsCarryTheirIdentifiers", scenario, {}) for scenario in self.LOADERS),
                 *(("PinnedStartupReportsLibraryAndDriverRefusals", scenario, {}) for scenario in self.STARTUPS)]
        cases = [(fact(number, name, scenario), traits) for number, (name, scenario, traits) in enumerate(names)]
        (self.root / "cases.json").write_text(json.dumps(cases), encoding="utf-8")
        given = {name: value for name, value in self.step["env"].items() if "${{" not in value}
        result = subprocess.run(["bash", "--noprofile", "--norc", "-eo", "pipefail", "-c", self.step["run"]], cwd=self.root,
                                capture_output=True, text=True, env={
            **os.environ, **given, **tools, "GH_TOKEN": "token",
            "RUNNER_TEMP": str(self.root), "KE_VULKAN_SUITE_EVIDENCE": str(self.results / "observations"),
            "KhaozNativeLibPath": "stage", "VULKAN_SUITE_NATIVE": "library", "VULKAN_SUITE_PROFILE": "profile",
            "KE_VULKAN_SUITE_SYSTEM_LOADER": "system-loader", "KHAOZ_NATIVE_VULKAN_LOADER": "audit-loader", **environment})
        path = self.results / "fixture-receipt.json"
        return result, json.loads(path.read_text(encoding="utf-8")) if path.exists() else None

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2548
    def test_the_three_hosts_run_every_case_but_three(self):
        result, receipt = self.run_step()
        self.assertEqual((0, []), (result.returncode, receipt and receipt["problems"]), result.stderr)
        self.assertEqual({"Passed": 10}, receipt["outcomes"])
        self.assertEqual({("missing-loader-bootstrap", 1), ("missing-pipeline-export", 2)},
                         {(name, sum(name in row[2] for row in receipt["selection"]["excluded"]))
                          for name in ("missing-loader-bootstrap", "missing-pipeline-export")})
        self.assertEqual([["audit-loader", "strict", 1], ["khaoz_gpu_wait_fixture.dll", "1", 1], ["system-loader", "1", 9]],
                         [json.loads(line) for line in (self.root / "hosts.jsonl").read_text().splitlines()])

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2548
    def test_no_part_that_fails_leaves_the_step_green_or_takes_the_ordinary_results(self):
        for part in ("windows-vulkan-contracts.trx", "vulkan-suite-evidence.py", "fetch", "windows-vulkan-wait.trx",
                     "windows-vulkan-additional.trx"):
            with self.subTest(part):
                result, receipt = self.run_step(RED=part)
                self.assertNotEqual(0, result.returncode)
                self.assertTrue((self.results / "windows-vulkan-contracts.trx").is_file())
                self.assertEqual(part == "fetch", receipt is None)


class FetchTests(unittest.TestCase):
    BUILD, LIBRARY_RUN = 41, 42

    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.host = FixtureUploadHost(self.root, RESOLVER, FIXTURES["RID"])
        upload, = (step["with"] for step in steps("product-ci.yml", "native-build-win-x64") if "khaoz_gpu_wait_fixture.dll" in str(step.get("with")))
        self.name, self.libraries = upload["name"], [Path(line).name for line in upload["path"].split("\n") if line]
        self.archive = self.host.publish(self.BUILD, self.name, self.libraries)
        self.host.publish(self.LIBRARY_RUN, "khaoz-native-stage-win-x64", ["inventory.json"])
        self.host.stage(self.LIBRARY_RUN, taken_over={"run": self.BUILD, "attempt": 1})

    def fetch(self):
        with self.host.online(), redirect_stdout(io.StringIO()):
            FIXTURES["fetch"](json.loads(self.host.receipt.read_text()), self.host.library, self.root / "fixtures")

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2548
    def test_the_fixtures_of_a_passed_on_stage_come_from_its_first_build(self):
        self.fetch()
        found = {path.name: path.read_text() for path in (self.root / "fixtures").glob("*.dll")}
        self.assertEqual({name: f"{name} of {self.BUILD}" for name in self.libraries}, found)
        provenance = json.loads((self.root / "fixtures/provenance.json").read_text())
        self.assertEqual((self.BUILD, 1), (provenance["run"], provenance["attempt"]))

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2548
    def test_an_expired_or_incomplete_archive_is_refused(self):
        with self.subTest("expired"):
            self.host.answers[self.archive] = RESOLVER["ArtifactUnavailable"](1, ["gh"])
            self.assertRaises(RESOLVER["ArtifactUnavailable"], self.fetch)
        with self.subTest("a library is missing"):
            self.host.publish(self.BUILD, self.name, self.libraries[1:])
            self.assertRaises(ValueError, self.fetch)


if __name__ == "__main__":
    unittest.main()

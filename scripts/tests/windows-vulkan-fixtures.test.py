#!/usr/bin/env python3
"""Contracts for the Windows Vulkan fixture receipt."""

from contextlib import redirect_stdout
import io
import json
from pathlib import Path
import runpy
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ET

SCRIPTS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SCRIPTS))
FIXTURES = runpy.run_path(str(SCRIPTS / "windows-vulkan-fixtures.py"))
from vulkan_suite_results import TRX

ASSEMBLY = "KhaozEngine.Gpu.Vulkan.Tests"
CLASS = "KhaozEngine.Tests.Gpu.VulkanCandidate.CandidateTests"


def fact(number, name, scenario=None):
    method = f"{CLASS}.{name}"
    display = method if scenario is None else f'{method}(scenario: "{scenario}")'
    return ASSEMBLY, method, display, str(number)


def trx(path, row, outcome="Passed"):
    _, method, display, identity = row
    class_name, method_name = method.rsplit(".", 1)
    root = ET.Element(TRX + "TestRun")
    unit = ET.SubElement(root, TRX + "UnitTest", id=identity)
    ET.SubElement(unit, TRX + "TestMethod", codeBase=rf"D:\tests\{ASSEMBLY.lower()}.dll",
                  className=class_name, name=method_name)
    ET.SubElement(root, TRX + "UnitTestResult", testId=identity, testName=display, outcome=outcome,
                  executionId=f"run-{identity}")
    ET.ElementTree(root).write(path)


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


if __name__ == "__main__":
    unittest.main()

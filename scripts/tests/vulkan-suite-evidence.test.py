#!/usr/bin/env python3

import json
import os
from pathlib import Path
import runpy
import subprocess
import tempfile
import unittest
from unittest.mock import patch
import xml.etree.ElementTree as ET

SCRIPTS = Path(__file__).resolve().parents[1]
EVIDENCE = runpy.run_path(str(SCRIPTS / "vulkan-suite-evidence.py"))
TRX = EVIDENCE["TRX"]


class ReceiptTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.proof = {
            "Provider": "CppVulkanProvider", "Device": "CppGpuDevice", "Adapter": "llvmpipe",
            "Armed": True, "Software": True, "Errors": 0, "NativeSha256": "digest",
            "CompletionFences": True, "MsaaFour": False,
        }
        self.log = self.root / "suite.log"
        self.log.touch()
        self.discovery = self.root / "discover.log"
        self.discovery.write_text("The following Tests are available:\n    KhaozEngine.Tests.Proof\n")
        self.results = ET.Element(TRX + "TestRun")
        self.row("Proof", "Passed")

    def row(self, test, outcome, message="", stack=""):
        result = ET.SubElement(self.results, TRX + "UnitTestResult", testName=test, outcome=outcome)
        error = ET.SubElement(ET.SubElement(result, TRX + "Output"), TRX + "ErrorInfo")
        ET.SubElement(error, TRX + "Message").text = message
        ET.SubElement(error, TRX + "StackTrace").text = stack

    def receipt(self):
        (self.root / "device-1.json").write_text(json.dumps(self.proof))
        ET.ElementTree(self.results).write(self.root / "suite.trx")
        return EVIDENCE["receipt"]("candidate", self.root, self.root, self.log, "digest", self.discovery)

    def test_substituted_provider(self):
        self.assertEqual([], self.receipt()["problems"])
        self.proof["Provider"] = "VulkanBackendProvider"
        self.proof["Device"] = "VulkanGpuDevice"
        self.assertEqual(["PROVIDER_SUBSTITUTION"], self.receipt()["problems"])

    def test_empty_selector(self):
        self.assertEqual(1, self.receipt()["executed"])
        self.results.clear()
        self.assertEqual(["EMPTY_SELECTION"], self.receipt()["problems"])

    def test_layer_did_not_arm(self):
        self.assertEqual([], self.receipt()["problems"])
        self.proof["Armed"] = False
        self.assertEqual(["VALIDATION_NOT_ARMED"], self.receipt()["problems"])

    def test_only_known_candidate_capability_skip_is_permitted(self):
        self.row("Msaa", "NotExecuted", "SupportedMsaaSampleCounts")
        self.assertEqual([], self.receipt()["problems"])
        self.row("Fence", "NotExecuted", "GpuCapabilities.SupportsCompletionFences")
        self.assertEqual(["UNEXPECTED_CAPABILITY_SKIP"], self.receipt()["problems"])

    def test_refusals_are_attributed_to_failed_tests(self):
        record = {"type": "KhaozEngine.Gpu.GpuRecordingStateException", "reason": "ResourceSetNotBound",
                  "call": "Draw", "family": "record", "identifiers": {"Slot": "3"},
                  "site": "at CppGpuCommands.Draw()", "message": "draw refusal"}
        (self.root / "refusals-1.jsonl").write_text(json.dumps(record) + "\n")
        self.row("Affected", "Failed", record["type"] + ": " + record["message"], record["site"])
        self.row("Unrelated", "Failed", record["type"] + ": " + record["message"], "at Other()")
        self.assertEqual([{"test": "Affected", **{key: record[key] for key in
                          ("type", "reason", "call", "family", "identifiers")}}], self.receipt()["refusals"])

    def test_stage_copies_into_each_vulkan_test_host(self):
        library = self.root / "libkhaoz_native.so"
        library.write_bytes(b"verified native contents")
        for project in ("Render.Tests", "Map.Tests"):
            host = self.root / project / "bin/Release/net10.0"
            host.mkdir(parents=True)
            (host / "testhost.dll").touch()
            (host / "KhaozEngine.Gpu.Vulkan.dll").touch()
        EVIDENCE["stage_hosts"](library, self.root)
        self.assertEqual([library.read_bytes()] * 2,
                         [path.read_bytes() for path in self.root.rglob(f"native/{library.name}")])


class MatrixTests(unittest.TestCase):
    def expand(self, event, provider, bake="false", legs="all"):
        leg = {"os": "ubuntu-latest", "backend": "vulkan-native", "fullSuite": "scheduled"}
        run = subprocess.run(
            ["python3", str(SCRIPTS / "gpu-test-shards.py"), "expand"], input=json.dumps([leg]),
            env=dict(os.environ, EVENT=event, VULKAN_IMPLEMENTATION=provider, BAKE=bake, RENDER_FILTER="", WANT=legs),
            text=True, capture_output=True, check=True)
        return dict(line.split("=", 1) for line in run.stdout.splitlines())

    def test_both_expands_matching_strict_and_sync_rows(self):
        output = self.expand("workflow_dispatch", "both")
        strict = json.loads(output["matrix"])["include"]
        sync = json.loads(output["sync"])
        self.assertEqual({"control", "candidate"}, {row["provider"] for row in sync})
        self.assertEqual({row["shard"] for row in strict if row["provider"] == "control"},
                         {row["shard"] for row in strict if row["provider"] == "candidate"})
        self.assertEqual(26, len({(row["provider"], row["shard"]) for row in strict}))
        self.assertEqual("true", output["candidate"])

    def test_push_ignores_candidate_request(self):
        output = self.expand("push", "both")
        row, = json.loads(output["matrix"])["include"]
        self.assertEqual("control", row["provider"])
        self.assertFalse(row["vulkanEvidence"])
        self.assertEqual([], json.loads(output["sync"]))

    def test_stock_control_dispatch_avoids_comparison_setup(self):
        for legs, expected in (("all", False), ("vulkan-native", True)):
            output = self.expand("workflow_dispatch", "control", legs=legs)
            rows = json.loads(output["matrix"])["include"] + json.loads(output["sync"])
            self.assertEqual({("control", expected)}, {(row["provider"], row["vulkanEvidence"]) for row in rows})

    def test_candidate_golden_bake_is_refused(self):
        with self.assertRaises(subprocess.CalledProcessError):
            self.expand("workflow_dispatch", "candidate", bake="true")


class StageOriginTests(unittest.TestCase):
    def test_cross_workflow_stage_requires_same_head_repository(self):
        resolver = runpy.run_path(str(SCRIPTS / "resolve-native-stage.py"))
        hosted = resolver["hosted_stage"]
        run = {"databaseId": 51, "event": "push", "headSha": "a" * 40}
        root = {"id": 8, "full_name": "APKiwiOrg/KhaozEngine"}
        remote = {"id": 51, "event": "push", "head_sha": "a" * 40, "status": "completed",
                  "path": ".github/workflows/product-ci.yml", "conclusion": "success",
                  "repository": root, "head_repository": {"id": 9}}
        with tempfile.TemporaryDirectory() as folder, patch.dict(hosted.__globals__, {
                "successful_runs": lambda: [run], "github_object": lambda _: remote}):
            cache = Path(folder) / "stage"
            with patch.dict(hosted.__globals__, {"named_stage_inputs": self.unverified_download}):
                with self.assertRaises(resolver["StageUnavailable"]):
                    hosted(cache, [], {"native_inputs": "tree"}, verify_repository=True)
            remote["head_repository"] = root
            with patch.dict(hosted.__globals__, {"named_stage_inputs": self.verified_download}):
                with self.assertRaises(self.DownloadReached):
                    hosted(cache, [], {"native_inputs": "tree"}, verify_repository=True)

    class DownloadReached(Exception):
        pass

    def unverified_download(self, *_):
        self.fail("The resolver requested an artifact from the substituted repository")

    def verified_download(self, *_):
        raise self.DownloadReached


if __name__ == "__main__":
    unittest.main()

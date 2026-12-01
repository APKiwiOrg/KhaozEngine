#!/usr/bin/env python3

import json
import os
from pathlib import Path
import runpy
import subprocess
import tempfile
import unittest
import xml.etree.ElementTree as ET

SCRIPTS = Path(__file__).resolve().parents[1]
EVIDENCE = runpy.run_path(str(SCRIPTS / "vulkan-suite-evidence.py"))
TRX = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"


def lifetime(identity, sync=False, mode=2, layer=True, purpose=0):
    handles = [identity * 100 + index for index in range(4)]
    instance, physical, device, messenger = handles
    rows = [{"kind": "instance", "instance": instance, "purpose": purpose, "layer": layer,
             "sync": sync, "disabled": False, "layer_spec": 4}]
    if layer:
        rows.append({"kind": "messenger", "instance": instance, "handle": messenger,
                     "message_severity": 0x1100, "message_types": 0x7, "mode": mode, "session": identity})
    rows.extend(({"kind": "physical", "instance": instance, "physical": physical},
                 {"kind": "device", "handle": device, "physical": physical, "purpose": purpose,
                  "driver_id": 13, "session": identity if layer else 0}))
    end = [("device", device), ("messenger", messenger), ("instance", instance)]
    for kind, handle in end:
        if kind == "messenger" and not layer:
            continue
        rows.extend(({"kind": "destroy_" + kind, "handle": handle, "teardown": handle},
                     {"kind": "destroyed", "teardown": handle}))
    return rows


def pump(session, mode="Strict", purpose=0, errors=0):
    return {"Mode": mode, "Purpose": purpose, "Errors": errors, "Closed": True, "Session": session}


class ReceiptTests(unittest.TestCase):
    ASSEMBLY = "Renderer.Tests"
    CASE = "Example.Proof"

    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.observations = self.root / "observations"
        self.observations.mkdir()
        self.proof = {
            "Provider": "CppVulkanProvider", "Device": "CppGpuDevice", "Adapter": "llvmpipe",
            "Armed": True, "Software": True, "Errors": 0, "NativeSha256": "digest",
            "CompletionFences": True, "MsaaFour": False,
        }
        self.trace = lifetime(1)
        self.suite_instances = []
        self.pumps = [pump(1)]
        self.inventory = [self.CASE]
        self.consumer_inventory = []
        self.results = ET.Element(TRX + "TestRun")
        self.row(self.CASE, "Passed")
        self.roster = {"gpu_hosts": [self.ASSEMBLY], "required": {"render-1": [[self.ASSEMBLY, self.CASE]]},
                       "positive": [[self.ASSEMBLY, self.CASE]], "skips": []}

    def row(self, test, outcome, reason="", boundary="", method=None, process=1, assembly=None):
        identity = str(len(self.results) // 2)
        unit = ET.SubElement(self.results, TRX + "UnitTest", id=identity)
        class_name, method_name = (method or test).rsplit(".", 1)
        ET.SubElement(unit, TRX + "TestMethod", codeBase=f"/tests/{assembly or self.ASSEMBLY}.dll",
                      className=class_name, name=method_name)
        result = ET.SubElement(self.results, TRX + "UnitTestResult", testId=identity, testName=test, outcome=outcome, executionId=identity)
        output = ET.SubElement(result, TRX + "Output")
        ET.SubElement(output, TRX + "StdOut").text = (boundary + f"\nKE_VULKAN_TEST_HOST {process}"
                                                            if process is not None and outcome != "NotExecuted" else boundary)
        error = ET.SubElement(output, TRX + "ErrorInfo")
        ET.SubElement(error, TRX + "Message").text = reason

    def write_observations(self, directory):
        host = directory / f"{self.ASSEMBLY}-1"
        Path(str(host) + ".device.json").write_text(json.dumps(self.proof))
        Path(str(host) + ".audit.jsonl").write_text("".join(json.dumps(row) + "\n" for row in self.trace))
        Path(str(host) + ".pumps.json").write_text(json.dumps(self.pumps))
        (directory / "vulkan-1.jsonl").write_text(
            "".join(json.dumps(row) + "\n" for row in (*self.trace, *self.suite_instances)))


    def receipt(self, validation="strict", observed=True, provider="candidate"):
        discovery = self.root / "discover.log"
        discovery.write_text(f"Test run for /tests/{self.ASSEMBLY}.dll (.NETCoreApp,Version=v10.0)\n"
                             + "The following Tests are available:\n"
                             + "".join(f"    {test}\n" for test in self.inventory)
                             + "".join(f"Test run for /tests/{assembly}.dll\nThe following Tests are available:\n    {test}\n"
                                       for assembly, test in self.consumer_inventory))
        if observed:
            self.write_observations(self.observations)
        ET.ElementTree(self.results).write(self.root / "suite.trx")
        return EVIDENCE["receipt"](provider, self.observations, self.root, discovery,
                                   "digest" if provider == "candidate" else None,
                                   validation, "render-1", self.roster)

    def test_substituted_provider(self):
        self.assertEqual([], self.receipt()["problems"])
        self.proof["Provider"] = "VulkanBackendProvider"
        self.proof["Device"] = "VulkanGpuDevice"
        self.assertIn("PROVIDER_SUBSTITUTION", self.receipt()["problems"])

    def test_empty_selector(self):
        self.assertEqual(1, self.receipt()["executed"])
        self.inventory.clear()
        self.results.clear()
        self.assertIn("EMPTY_SELECTION", self.receipt()["problems"])

    def test_layer_did_not_arm(self):
        self.assertEqual([], self.receipt()["problems"])
        self.proof["Armed"] = False
        self.assertIn("VALIDATION_NOT_ARMED", self.receipt()["problems"])

    def test_setup_proof_alone_does_not_cover_the_suite_host(self):
        setup = self.root / "setup"
        setup.mkdir()
        self.write_observations(setup)
        self.assertIn("SUITE_HOST_PROOF_MISSING", self.receipt(observed=False)["problems"])
        self.assertEqual([], self.receipt()["problems"])

    def test_proof_from_one_process_does_not_cover_another_in_the_same_assembly(self):
        self.assertEqual([], self.receipt()["problems"])
        self.inventory.append("Example.AnotherHost")
        self.row("Example.AnotherHost", "Passed", process=2)
        self.assertIn("SUITE_RESULT_HOST_UNPROVEN", self.receipt()["problems"])

    def test_discovery_cannot_lose_a_selected_case(self):
        self.assertEqual([], self.receipt()["problems"])
        self.inventory.append("Example.Second")
        result = self.receipt()
        self.assertIn("TEST_CENSUS_MISMATCH", result["problems"])
        self.assertEqual([(self.ASSEMBLY, "Example.Second")], result["census"]["missing"])

    def test_deferred_theory_expands_but_enumerated_row_has_to_match(self):
        theory = "Example.Theory"
        self.inventory.append(theory)
        for value in (3, 4):
            self.row(f"{theory}(value: {value})", "Passed", method=theory)
        receipt = self.receipt()
        self.assertEqual([], receipt["problems"])
        self.assertEqual(2, receipt["census"]["deferred"][0]["rows"])
        self.inventory[-1] = f"{theory}(value: 5)"
        self.assertIn("TEST_CENSUS_MISMATCH", self.receipt()["problems"])

    def test_deferred_rows_can_share_a_display_name_but_must_be_distinct_executions(self):
        method = "Example.Mesh"
        display = method + "(mesh: Mesh { Vertices = ... })"
        self.inventory.append(method)
        self.row(display, "Passed", method=method)
        self.row(display, "Passed", method=method)
        self.assertEqual([], self.receipt()["problems"])
        self.results[-1].set("executionId", self.results[-3].get("executionId"))
        self.assertIn("TEST_CENSUS_MISMATCH", self.receipt()["problems"])

    def test_truncated_discovery_requires_one_matching_full_row(self):
        method = "Example.LongTheory"
        prefix = method + "(value: " + ("x" * (444 - len(method) - 8))
        self.inventory.append(prefix + "···")
        self.row(prefix + 'value")', "Passed", method=method)
        self.assertEqual([], self.receipt()["problems"])
        self.row(prefix + 'other")', "Passed", method=method)
        self.assertIn("TEST_CENSUS_MISMATCH", self.receipt()["problems"])

    def test_unicode_line_separators_inside_test_names_are_literal(self):
        for separator in ("\x85", "\u2028"):
            display = f'Example.Text(value: "one{separator}two")'
            self.inventory.append(display)
            self.row(display, "Passed", method="Example.Text")
        self.assertEqual([], self.receipt()["problems"])

    def test_consumer_host_uses_stock_registration_in_the_candidate_arm(self):
        consumer = "Consumer.Tests"
        method = "Example.ConsumerDraw"
        self.roster["control_only_hosts"] = [consumer]
        self.roster["required"]["render-1"].append([consumer, method])
        self.consumer_inventory.append((consumer, method))
        self.row(method, "Passed", assembly=consumer, process=None)
        receipt = self.receipt()
        self.assertEqual([], receipt["problems"])
        self.assertEqual([{"assembly": consumer, "provider": "control", "outcomes": {"Passed": 1}}],
                         receipt["control_only_hosts"])
        self.results[-1].find(f"{TRX}Output/{TRX}StdOut").text = "KE_VULKAN_TEST_HOST 1"
        self.assertIn("CONTROL_ONLY_HOST_INSTRUMENTED", self.receipt()["problems"])

    def test_known_control_finding_is_bound_to_the_filed_test_and_vuid(self):
        vuid = "VUID-vkDestroyDevice-device-05137"
        self.proof.update(Provider="VulkanBackendProvider", Device="VulkanGpuDevice", NativeSha256=None, MsaaFour=True)
        self.pumps[0].update(Managed=True, Errors=1, ErrorEvents=[{"Method": self.CASE, "Vuid": vuid}])
        self.roster["known_control_findings"] = [
            {"issue": 123, "assembly": self.ASSEMBLY, "method": self.CASE, "vuid": vuid, "maximum": 1}
        ]
        receipt = self.receipt(provider="control")
        self.assertEqual([], receipt["problems"])
        self.assertEqual(0, receipt["validation_errors"])
        self.assertEqual(123, receipt["known_control_findings"][0]["issue"])
        self.pumps[0]["ErrorEvents"][0]["Method"] = "Example.Other"
        self.assertIn("VALIDATION_ERRORS", self.receipt(provider="control")["problems"])
        self.pumps[0]["ErrorEvents"][0] = {"Method": self.CASE, "Vuid": "VUID-vkDestroyDevice-device-00378"}
        self.assertIn("VALIDATION_ERRORS", self.receipt(provider="control")["problems"])
        self.pumps[0]["ErrorEvents"] = [{"Method": self.CASE, "Vuid": vuid}] * 2
        self.pumps[0]["Errors"] = 2
        self.assertEqual(1, self.receipt(provider="control")["validation_errors"])
        self.pumps[0]["Managed"] = False
        self.assertEqual(2, self.receipt(provider="control")["validation_errors"])
        self.pumps[0]["Managed"] = True
        self.proof.update(Provider="CppVulkanProvider", Device="CppGpuDevice", NativeSha256="digest", MsaaFour=False)
        self.assertEqual(2, self.receipt()["validation_errors"])

    def test_capability_skip_requires_the_declared_test_and_reason(self):
        self.inventory.append("Example.Optional")
        self.row("Example.Optional", "NotExecuted", "Four samples required")
        self.roster["skips"] = [{"methods": ["Example.Optional"], "reason": "Four samples required"}]
        self.assertEqual([], self.receipt()["problems"])
        self.inventory.append("Example.New")
        self.row("Example.New", "NotExecuted", "Four samples required")
        self.assertIn("UNRECOGNIZED_SKIP", self.receipt()["problems"])

    def test_armed_messenger_without_requested_sync_refuses(self):
        self.pumps[0]["Mode"] = "Sync"
        self.trace = lifetime(1, sync=True, mode=3)
        self.assertEqual([], self.receipt("sync")["problems"])
        self.trace[0]["sync"] = False
        self.assertIn("VALIDATION_TIER_MISMATCH", self.receipt("sync")["problems"])

    def test_correct_probe_does_not_certify_a_wrong_tier_suite_instance(self):
        self.pumps[0]["Mode"] = "Sync"
        self.trace = lifetime(1, sync=True, mode=3)
        self.assertEqual([], self.receipt("sync")["problems"])
        self.pumps.append(pump(2, "Sync"))
        self.suite_instances = lifetime(2, sync=False, mode=3)
        self.assertIn("VALIDATION_TIER_MISMATCH", self.receipt("sync")["problems"])

    def test_probe_only_trace_cannot_cover_later_suite_pumps(self):
        self.pumps[0]["Mode"] = "Sync"
        self.pumps.append(pump(2, "Sync"))
        self.trace = lifetime(1, sync=True, mode=3)
        self.suite_instances = lifetime(2, sync=True, mode=3)
        self.assertEqual([], self.receipt("sync")["problems"])
        self.pumps[-1]["Session"] = 3
        self.assertIn("VALIDATION_SESSION_MISMATCH", self.receipt("sync")["problems"])
        self.pumps[-1]["Session"] = 2
        self.suite_instances = []
        self.assertIn("VALIDATION_SESSION_MISMATCH", self.receipt("sync")["problems"])

    def test_suite_messenger_must_subscribe_to_validation_messages(self):
        self.pumps.append(pump(2))
        self.suite_instances = lifetime(2)
        self.assertEqual([], self.receipt()["problems"])
        self.suite_instances[1]["message_types"] = 0x1
        self.assertIn("VALIDATION_TIER_MISMATCH", self.receipt()["problems"])

    def test_suite_device_messenger_must_use_requested_pump_mode(self):
        self.pumps.append(pump(2))
        self.suite_instances = lifetime(2)
        self.assertEqual([], self.receipt()["problems"])
        self.suite_instances = lifetime(2, mode=1)
        self.assertIn("VALIDATION_TIER_MISMATCH", self.receipt()["problems"])

    def test_support_probes_and_explicit_validation_fixtures_keep_separate_counts(self):
        self.suite_instances = (lifetime(2, layer=False, purpose=1)
                                + lifetime(3, layer=False, purpose=2)
                                + lifetime(4, mode=1, purpose=3))
        self.pumps.append(pump(4, "On", purpose=3, errors=1))
        summary = self.receipt()
        self.assertEqual([], summary["problems"])
        self.assertEqual(1, summary["expected_validation_errors"])
        self.pumps[-1]["Errors"] = 2
        self.assertEqual(1, self.receipt()["validation_errors"])
        self.assertIn("VALIDATION_ERRORS", self.receipt()["problems"])

    def test_expected_creation_refusal_rejects_a_created_device(self):
        created = lifetime(2, purpose=4)
        device = created[3]["handle"]
        self.suite_instances = [row for row in created if device not in (row.get("handle"), row.get("teardown"))]
        self.assertEqual([], self.receipt()["problems"])
        self.suite_instances = created
        self.assertIn("EXPECTED_REFUSAL_DEVICE_CREATED", self.receipt()["problems"])

    def test_suite_teardown_must_finish(self):
        self.pumps.append(pump(2))
        self.suite_instances = lifetime(2)
        self.assertEqual([], self.receipt()["problems"])
        self.suite_instances.pop()
        self.assertIn("VALIDATION_TEARDOWN_MISSING", self.receipt()["problems"])

    def test_validation_errors_use_teardown_pump_total(self):
        self.assertEqual(0, self.receipt()["validation_errors"])
        self.pumps[0]["Errors"] = 20
        self.assertEqual(20, self.receipt()["validation_errors"])
        self.assertIn("VALIDATION_ERRORS", self.receipt()["problems"])

    def test_required_fact_cannot_disappear_from_discovery_and_execution(self):
        self.assertEqual([], self.receipt()["problems"])
        self.inventory[:] = ["Example.Other"]
        self.results.clear()
        self.row("Example.Other", "Passed")
        self.assertIn("REQUIRED_FACT_MISSING", self.receipt()["problems"])

    def test_refusal_metadata_follows_the_failed_result_boundary(self):
        refusal = {"type": "KhaozEngine.Gpu.OwnerException", "reason": "DifferentDevice", "call": "Submit",
                   "family": "submit", "identifiers": {"ExpectedOwner": "92"}}
        self.inventory.extend(("Example.Caught", "Example.Escaping"))
        self.row("Example.Caught", "Passed")
        self.row("Example.Escaping", "Failed", boundary="KE_VULKAN_FAILURE " + json.dumps([refusal]))
        result = self.receipt()
        self.assertEqual([{"assembly": self.ASSEMBLY, "test": "Example.Escaping", **refusal}], result["refusals"])
        self.assertEqual([], result["unattributed_failures"])

    def test_unmatched_and_ambiguous_failures_are_retained(self):
        self.inventory.extend(("Example.Unmatched", "Example.Ambiguous"))
        self.row("Example.Unmatched", "Failed")
        self.row("Example.Ambiguous", "Failed", boundary="KE_VULKAN_FAILURE []\nKE_VULKAN_FAILURE []")
        result = self.receipt()
        self.assertEqual({"UNMATCHED_FAILURE", "AMBIGUOUS_FAILURE_BOUNDARY"},
                         {row["issue"] for row in result["unattributed_failures"]})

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
    def expand(self, event, provider, bake="false", legs="all", render_filter=""):
        leg = {"os": "ubuntu-latest", "backend": "vulkan-native", "fullSuite": "scheduled"}
        run = subprocess.run(
            ["python3", str(SCRIPTS / "gpu-test-shards.py"), "expand"], input=json.dumps([leg]),
            env=dict(os.environ, EVENT=event, VULKAN_IMPLEMENTATION=provider, BAKE=bake, RENDER_FILTER=render_filter, WANT=legs),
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

    def test_only_full_candidate_rest_runs_native_contracts(self):
        full = json.loads(self.expand("workflow_dispatch", "both")["matrix"])["include"]
        self.assertEqual([("candidate", "rest")],
                         [(row["provider"], row["shard"]) for row in full if row["nativeContracts"]])
        focused = self.expand("workflow_dispatch", "candidate", render_filter="FullyQualifiedName~Golden")
        self.assertTrue(all(not row["nativeContracts"] for row in json.loads(focused["matrix"])["include"]))

    def test_candidate_golden_bake_is_refused(self):
        with self.assertRaises(subprocess.CalledProcessError):
            self.expand("workflow_dispatch", "candidate", bake="true")


if __name__ == "__main__":
    unittest.main()

#!/usr/bin/env python3

from contextlib import redirect_stdout
import hashlib
import io
import json
import os
from pathlib import Path
import re
import runpy
import shutil
import subprocess
import sys
import tempfile
import textwrap
import unittest
from unittest.mock import patch
import xml.etree.ElementTree as ET
from zipfile import ZipFile

SCRIPTS = Path(__file__).resolve().parents[1]
EVIDENCE = runpy.run_path(str(SCRIPTS / "vulkan-suite-evidence.py"))
HEADLESS = runpy.run_path(str(SCRIPTS / "vulkan-headless-evidence.py"))
TRX = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"


def case_id(assembly, display):
    return f"{assembly}:{display}"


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
            "CompletionFences": True, "MsaaFour": True, "SampleMask": 5, "Renderer": "managed",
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

    def test_comparison_receipts_require_the_process_to_select_managed(self):
        for provider, class_name, device, digest in (
                ("control", "VulkanBackendProvider", "VulkanGpuDevice", None),
                ("candidate", "CppVulkanProvider", "CppGpuDevice", "digest")):
            self.proof.update(Provider=class_name, Device=device, NativeSha256=digest)
            for renderer in (None, "native", "managed"):
                with self.subTest(provider=provider, renderer=renderer):
                    self.proof.pop("Renderer", None)
                    if renderer is not None:
                        self.proof["Renderer"] = renderer
                    problems = self.receipt(provider=provider)["problems"]
                    self.assertEqual(renderer != "managed", "COMPARISON_RENDERER_MISMATCH" in problems)

    def row(self, test, outcome, reason="", boundary="", method=None, process=1, assembly=None):
        assembly = assembly or self.ASSEMBLY
        identity = case_id(assembly, test)
        unit = ET.SubElement(self.results, TRX + "UnitTest", id=identity)
        class_name, method_name = (method or test).rsplit(".", 1)
        ET.SubElement(unit, TRX + "TestMethod", codeBase=f"/tests/{assembly}.dll",
                      className=class_name, name=method_name)
        result = ET.SubElement(self.results, TRX + "UnitTestResult", testId=identity, testName=test,
                               outcome=outcome, executionId=str(len(self.results)))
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


    def receipt(self, validation="strict", observed=True, provider="candidate", scope="render-1", differential=False,
                **platform):
        discovery = self.root / "discover.jsonl"
        entries = [(self.ASSEMBLY, test) for test in self.inventory] + self.consumer_inventory
        discovery.write_text("".join(
            json.dumps([assembly, test.partition("(")[0], test, case_id(assembly, test)]) + "\n"
            for assembly, test in entries))
        if observed:
            self.write_observations(self.observations)
        ET.ElementTree(self.results).write(self.root / "suite.trx")
        return EVIDENCE["receipt"](provider, self.observations, self.root, discovery,
                                   None if provider == "control" else "digest",
                                   validation, scope, self.roster, differential=differential, **platform)

    def add_failed_case(self, message="", boundaries=()):
        name = "Example.Additional"
        self.inventory.append(name)
        output = "\n".join(f"KE_VULKAN_FAILURE {json.dumps(boundary)}" for boundary in boundaries)
        self.row(name, "Failed", reason=message, boundary=output)
        return name

    def test_differential_golden_signature_excludes_only_evidence_paths(self):
        boundary = [[{"type": "Xunit.Sdk.FailException"}]]
        first_cell = "golden 'scene' regressed: cell (1,2) differs"
        second_cell = "golden 'scene' regressed: cell (3,4) differs"
        self.add_failed_case(first_cell + "\nEvidence PNGs:\n  got: control.png", boundary)
        first = self.receipt(differential=True)
        self.assertEqual([], first["problems"])
        message = self.results[-1].find(f"{TRX}Output/{TRX}ErrorInfo/{TRX}Message")
        message.text = first_cell + "\nEvidence PNGs:\n  got: candidate.png"
        same_cells = self.receipt(differential=True)
        self.assertEqual(first["case_outcomes"], same_cells["case_outcomes"])
        message.text = second_cell + "\nEvidence PNGs:\n  got: candidate.png"
        changed_cells = self.receipt(differential=True)
        self.assertNotEqual(first["case_outcomes"], changed_cells["case_outcomes"])

    def test_differential_refusals_compare_typed_reason_and_ignore_runtime_message(self):
        refusal = {"type": "Example.TypedRefusal", "reason": "UnsupportedFeature",
                   "call": "Create", "identifiers": {"FeatureName": "Texture"}}
        control = {**refusal, "caller": "Control.Open", "callers": ["Control.Open"]}
        self.add_failed_case("control diagnostic", [[control]])
        first = self.receipt(differential=True)
        self.assertEqual([], first["problems"])
        output = self.results[-1].find(TRX + "Output")
        output.find(f"{TRX}ErrorInfo/{TRX}Message").text = "candidate diagnostic"
        self.assertEqual(first["case_outcomes"], self.receipt(differential=True)["case_outcomes"])
        candidate = {**refusal, "caller": "Candidate.Open", "callers": ["Candidate.Open"]}
        stdout = output.find(TRX + "StdOut")
        stdout.text = f"KE_VULKAN_FAILURE {json.dumps([candidate])}\nKE_VULKAN_TEST_HOST 1"
        self.assertEqual(first["case_outcomes"], self.receipt(differential=True)["case_outcomes"])
        changed = {**candidate, "reason": "WrongResource"}
        stdout.text = f"KE_VULKAN_FAILURE {json.dumps([changed])}\nKE_VULKAN_TEST_HOST 1"
        self.assertNotEqual(first["case_outcomes"], self.receipt(differential=True)["case_outcomes"])

    def test_differential_refuses_missing_and_ambiguous_failure_boundaries(self):
        self.add_failed_case()
        self.assertEqual([], self.receipt()["problems"])
        boundary = json.dumps([{"type": "Xunit.Sdk.FailException"}])
        stdout = self.results[-1].find(f"{TRX}Output/{TRX}StdOut")
        for count in (1, 0, 2):
            with self.subTest(count=count):
                stdout.text = (f"KE_VULKAN_FAILURE {boundary}\n" * count) + "KE_VULKAN_TEST_HOST 1"
                self.assertEqual(["CASE_OUTCOME_UNPROVEN"] if count != 1 else [],
                                 self.receipt(differential=True)["problems"])

    def test_differential_requires_declared_non_anchor_rows_to_pass(self):
        name = self.add_failed_case("expected fixture failure", [[{"type": "Xunit.Sdk.FailException"}]])
        self.roster["required"]["render-1"].append([self.ASSEMBLY, name])
        self.assertEqual([], self.receipt()["problems"])
        self.assertEqual(["REQUIRED_FACT_MISSING"], self.receipt(differential=True)["problems"])

    def test_differential_cli_requires_exit_code_to_agree_with_trx(self):
        self.add_failed_case("expected fixture failure", [[{"type": "Xunit.Sdk.FailException"}]])
        library = self.root / "native"
        library.write_bytes(b"candidate")
        self.proof["NativeSha256"] = hashlib.sha256(library.read_bytes()).hexdigest()
        self.receipt(differential=True)
        output = self.root / "suite.json"
        profile = self.root / "profile.json"
        profile.write_text("{}")
        args = ["vulkan-suite-evidence.py", "check", "candidate", str(self.observations), str(self.root),
                str(output), "--library", str(library), "--discovery", str(self.root / "discover.jsonl"),
                "--validation", "strict", "--scope", "focused", "--profile", str(profile), "--differential-test-exit"]
        for exit_code in ("1", "0"):
            with self.subTest(exit_code=exit_code), patch.object(sys, "argv", args + [exit_code]):
                with redirect_stdout(io.StringIO()):
                    self.assertEqual(exit_code == "0", EVIDENCE["main"]())
                problems = json.loads(output.read_text())["problems"]
                self.assertEqual(["TEST_PROCESS_EXIT_MISMATCH"] if exit_code == "0" else [], problems)

    def test_substituted_provider(self):
        self.assertEqual([], self.receipt()["problems"])
        self.proof["Provider"] = "VulkanBackendProvider"
        self.proof["Device"] = "VulkanGpuDevice"
        self.assertIn("PROVIDER_SUBSTITUTION", self.receipt()["problems"])

    def test_both_providers_must_expose_the_reference_sample_counts(self):
        for provider, identity in EVIDENCE["PROVIDERS"].items():
            with self.subTest(provider=provider):
                self.proof.update(Provider=identity[0], Device=identity[1],
                                  NativeSha256=None if provider == "control" else "digest",
                                  MsaaFour=True, SampleMask=5)
                result = self.receipt(provider=provider)
                self.assertEqual([], result["problems"])
                self.assertEqual(5, result["required_capabilities"]["sample_mask"])
                self.proof.update(MsaaFour=False, SampleMask=1)
                self.assertIn("REFERENCE_CAPABILITY_MISSING", self.receipt(provider=provider)["problems"])

    def test_empty_selector(self):
        self.assertEqual(1, self.receipt()["executed"])
        self.inventory.clear()
        self.results.clear()
        self.assertIn("EMPTY_SELECTION", self.receipt()["problems"])

    def test_layer_did_not_arm(self):
        self.assertEqual([], self.receipt()["problems"])
        self.proof["Armed"] = False
        self.assertIn("VALIDATION_NOT_ARMED", self.receipt()["problems"])

    def test_the_off_tier_proves_the_host_and_refuses_an_armed_layer(self):
        self.proof["Armed"] = False
        self.trace = lifetime(1, layer=False)
        self.pumps = []
        self.assertEqual([], self.receipt("off")["problems"])
        self.assertIn("VALIDATION_NOT_ARMED", self.receipt("strict")["problems"])
        self.proof["NativeSha256"] = "another"
        self.assertEqual(["NATIVE_DIGEST_MISMATCH"], self.receipt("off")["problems"])
        self.proof.update(NativeSha256="digest", Armed=True)
        self.assertEqual(["VALIDATION_TIER_MISMATCH"], self.receipt("off")["problems"])
        self.proof["Armed"] = False
        self.trace = lifetime(1)
        self.assertIn("VALIDATION_TIER_MISMATCH", self.receipt("off")["problems"])

    def windows_leg(self, adapter="llvmpipe (LLVM 21.1.4, 256 bits)", versions=(104865797,)):
        self.proof.update(Armed=False, Adapter=adapter)
        self.pumps = []
        self.trace = [row for index, version in enumerate(versions, 1) for row in lifetime(index, layer=False)]
        for row, version in zip((row for row in self.trace if row["kind"] == "device"), versions):
            row["driver_version"] = version
        return self.receipt("off", scope="focused", windows=True, leg="windows-vulkan-native")

    def test_the_windows_leg_refuses_every_driver_but_its_pin(self):
        self.assertEqual([], self.windows_leg()["problems"])
        self.assertEqual([], self.windows_leg("llvmpipe (LLVM 21.1.4, 128 bits)", (104865797, 104865797))["problems"])
        for case, adapter, versions in (
                ("another build", "llvmpipe (LLVM 22.1.8, 256 bits)", (109060100,)),
                ("another version", "llvmpipe (LLVM 21.1.4, 256 bits)", (1,)),
                ("another compiler", "llvmpipe (LLVM 21.1.8, 256 bits)", (104865797,)),
                ("another build first", "llvmpipe (LLVM 21.1.4, 256 bits)", (109060100, 104865797)),
                ("another build last", "llvmpipe (LLVM 21.1.4, 256 bits)", (104865797, 109060100)),
                ("no version", "llvmpipe (LLVM 21.1.4, 256 bits)", (None,))):
            with self.subTest(case):
                self.assertEqual(["PINNED_DRIVER_MISMATCH"], self.windows_leg(adapter, versions)["problems"])

    def test_the_entry_identity_skips_hold_for_three_cases_on_one_windows_compiler(self):
        shipped = json.loads((SCRIPTS / "vulkan-suite-roster.json").read_text())["skips"]
        approval, = (row for row in shipped if "windows_compiler" in row)
        entry = "KhaozEngine.Tests.Gpu.TemporalEntryIdentityGpuTests.Both_entry_points_write_the_same_history_"
        cases = [entry + "on_every_frame(preset: Native)", entry + "on_every_frame(preset: Quality)",
                 entry + "with_the_edge_outline_on(preset: Quality)"]
        self.roster["skips"] = [{**approval, "assembly": self.ASSEMBLY}]
        kept = list(self.results)

        def skip(case, reason=approval["reason"]):
            self.results[:] = kept
            self.inventory = [self.CASE, case]
            self.row(case, "NotExecuted", reason, method=case.partition("(")[0])

        for case in cases:
            with self.subTest(case):
                skip(case)
                self.assertEqual([], self.windows_leg()["problems"])
        for case in (entry + "on_every_frame(preset: Performance)", entry + "with_the_edge_outline_on",
                     entry + "across_power_of_two_columns(preset: Native)"):
            with self.subTest(case):
                skip(case)
                self.assertEqual(["UNRECOGNIZED_SKIP"], self.windows_leg()["problems"])
        skip(cases[0], "another reason")
        self.assertEqual(["UNRECOGNIZED_SKIP"], self.windows_leg()["problems"])
        skip(cases[0])
        self.assertIn("UNRECOGNIZED_SKIP", self.windows_leg("llvmpipe (LLVM 22.1.8, 256 bits)", (109060100,))["problems"])
        self.proof.update(Armed=True, Adapter="llvmpipe (LLVM 21.1.4, 256 bits)")
        self.trace, self.pumps = lifetime(1), [pump(1)]
        self.assertEqual(["UNRECOGNIZED_SKIP"], self.receipt("strict", windows=False)["problems"])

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
        self.assertEqual([(self.ASSEMBLY, "Example.Second", "Example.Second", case_id(self.ASSEMBLY, "Example.Second"))],
                         result["census"]["missing"])

    def test_deferred_theory_cannot_expand_without_discovered_rows(self):
        theory = "Example.Theory"
        display = theory + "(value: 3)"
        self.inventory.append(display)
        self.row(display, "Passed", method=theory)
        self.assertEqual([], self.receipt()["problems"])
        self.inventory[-1] = theory
        self.assertIn("TEST_CENSUS_MISMATCH", self.receipt()["problems"])
        self.row(theory + "(value: 4)", "Passed", method=theory)
        result = self.receipt()
        self.assertIn("TEST_CENSUS_MISMATCH", result["problems"])
        line, = EVIDENCE["census_errors"](result["census"])
        for part in ("::error ", self.ASSEMBLY, theory, "1 listed", "2 results"):
            self.assertIn(part, line)

    def test_the_census_message_stays_short_and_a_clean_census_has_none(self):
        clean = {"missing": [], "unexpected": [], "non_unique_executions": []}
        self.assertEqual([], EVIDENCE["census_errors"](clean))
        many = [(self.ASSEMBLY, f"Example.Test{number:02}", "", "") for number in range(14)]
        lines = EVIDENCE["census_errors"]({**clean, "missing": many}, shown=10)
        self.assertEqual(11, len(lines))
        self.assertIn("4 more", lines[-1])
        self.assertIn("2 execution ids", EVIDENCE["census_errors"]({**clean, "non_unique_executions": ["", "a"]})[0])

    def test_same_prefix_theory_replacement_is_rejected(self):
        method = "KhaozEngine.Tests.Catalog.Authoring.BundleTests.ASchemaFieldTheSchemaRefusesNamesItsRuleAndField"
        full = (method + r'''(original: "\"kind\": 0, \"referenceTarget\": null", replacement: "\"kind\": 4, \"referenceTarget\": \"Tag\"", '''
                r'''control: "\"kind\": 4, \"referenceTarget\": \"tag\"", refusal: BundleTagReferenceTargetInvalid, '''
                'path: "$.types[0].fields[0].referenceTarget", fieldName: "number", actualKind: null, '
                'actualInteger: null, minimumInteger: null, maximumInteger: null)')
        self.inventory.append(full)
        self.row(full, "Passed", method=method)
        self.assertEqual([], self.receipt()["problems"])
        self.results[-1].set("testName", full.removesuffix("null)") + "99)")
        self.results[-1].set("executionId", "fresh-execution")
        self.assertIn("TEST_CENSUS_MISMATCH", self.receipt()["problems"])
        self.results[-1].set("testName", full)
        self.results[-2].set("id", "other-case")
        self.results[-1].set("testId", "other-case")
        self.assertIn("TEST_CENSUS_MISMATCH", self.receipt()["problems"])

    def test_repeated_mesh_data_with_fresh_execution_id_is_rejected(self):
        method = "KhaozEngine.Tests.Render3D.MeshPrimitivesTests.Primitive_Normals_Are_Unit_Length"
        for primitive in ("Cylinder", "UncappedCylinder"):
            display = f'{method}(primitive: "{primitive}")'
            self.inventory.append(display)
            self.row(display, "Passed", method=method)
        self.assertEqual([], self.receipt()["problems"])
        original, replacement = self.results[-3], self.results[-1]
        replacement.set("executionId", original.get("executionId"))
        self.assertIn("TEST_CENSUS_MISMATCH", self.receipt()["problems"])
        replacement.set("executionId", "fresh-execution")
        replacement.set("testId", original.get("testId"))
        replacement.set("testName", original.get("testName"))
        self.assertIn("TEST_CENSUS_MISMATCH", self.receipt()["problems"])

    def test_unicode_line_separators_inside_test_names_are_literal(self):
        for separator in ("\x85", "\u2028"):
            display = f'Example.Text(value: "one{separator}two")'
            self.inventory.append(display)
            self.row(display, "Passed", method="Example.Text")
        self.assertEqual([], self.receipt()["problems"])

    def test_a_host_that_ignores_the_provider_choice_is_named_with_the_provider_it_ran(self):
        consumer = "Consumer.Tests"
        method = "Example.ConsumerDraw"
        self.roster["stock_hosts"] = {consumer: method}
        self.roster["required"]["render-1"].append([consumer, method])
        self.consumer_inventory.append((consumer, method))
        self.row(method, "Passed", assembly=consumer, process=None, boundary="KE_GPU_STOCK_PROVIDER CppVulkanProvider")
        printed = self.results[-1].find(f"{TRX}Output/{TRX}StdOut")
        for arm in ("candidate", "control"):
            if arm == "control":
                self.proof.update(Provider="VulkanBackendProvider", Device="VulkanGpuDevice", NativeSha256=None)
            receipt = self.receipt(provider=arm)
            self.assertEqual([], receipt["problems"], arm)
            self.assertEqual([{"assembly": consumer, "provider": "CppVulkanProvider", "outcomes": {"Passed": 1}}],
                             receipt["stock_hosts"], arm)
        for text in ("", "KE_GPU_STOCK_PROVIDER VulkanBackendProvider"):
            printed.text = text
            self.assertEqual(["STOCK_HOST_PROVIDER_UNPROVEN"], self.receipt(provider="control")["problems"], text)
        printed.text = "KE_GPU_STOCK_PROVIDER CppVulkanProvider\nKE_VULKAN_TEST_HOST 1"
        self.assertEqual(["STOCK_HOST_INSTRUMENTED"], self.receipt(provider="control")["problems"])

    def test_a_stock_receipt_proves_the_cpp_provider_and_its_library(self):
        skipped = "Example.ControlOnly"
        self.roster["skips"] = [{"assembly": self.ASSEMBLY, "provider": "candidate", "reason": "control only",
                                 "methods": [skipped]}]
        self.inventory.append(skipped)
        self.row(skipped, "NotExecuted", "control only")
        receipt = self.receipt(provider="stock")
        self.assertEqual(([], "stock"), (receipt["problems"], receipt["provider"]))
        self.proof["NativeSha256"] = "other"
        self.assertEqual(["NATIVE_DIGEST_MISMATCH"], self.receipt(provider="stock")["problems"])
        self.proof.update(Provider="VulkanBackendProvider", Device="VulkanGpuDevice", NativeSha256="digest")
        self.assertEqual(["PROVIDER_SUBSTITUTION"], self.receipt(provider="stock")["problems"])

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
        self.proof.update(Provider="CppVulkanProvider", Device="CppGpuDevice", NativeSha256="digest")
        self.assertEqual(2, self.receipt()["validation_errors"])

    def test_capability_skip_requires_the_declared_test_and_reason(self):
        assembly = "KhaozEngine.Game.Tests"
        method = "KhaozEngine.Tests.Locomotion.WallContactOwnColumnTests.The_perturbation_control_for_every_sensitivity_claim_in_this_chain"
        reason = "measurement, not an assertion: see the procedure above, it needs an engine edit to mean anything"
        self.roster["skips"] = json.loads((SCRIPTS / "vulkan-suite-roster.json").read_text())["skips"]
        self.consumer_inventory.append((assembly, method))
        self.row(method, "NotExecuted", reason, assembly=assembly)
        self.assertEqual([], self.receipt()["problems"])
        self.consumer_inventory.append((assembly, "Example.New"))
        self.row("Example.New", "NotExecuted", reason, assembly=assembly)
        self.assertIn("UNRECOGNIZED_SKIP", self.receipt()["problems"])

    def test_every_metal_test_that_skips_on_vulkan_is_approved(self):
        attributes = {"MetalCandidateFact", "MetalCandidateTheory", "MetalWindowFixtureFact"}
        sources = [path.read_text(encoding="utf-8-sig")
                   for path in (SCRIPTS.parent / "KhaozEngine.Render.Tests").rglob("*.cs")]
        # The native renderer's own suites run them.
        elsewhere = {name for text in sources for name in re.findall(
            r'\[Trait\("NativeRendererGpu", "Required"\)\]\s+(?:\[[^\n]+\]\s+)*(?:\w+ )*class (\w+)', text)}
        declared, seen = set(), set()
        for text in sources:
            for attribute, method in re.findall(
                    r"\[(Metal\w+)[^\]\n]*\]\s+(?:\[[^\n]+\]\s+)*public (?:async )?\w+ (\w+)\(", text):
                owner = re.search(r"\bclass (\w+)", text)[1]
                if attribute in attributes and owner not in elsewhere:
                    seen.add(attribute)
                    declared.add((owner, method))
        self.assertEqual(attributes, seen)
        roster = json.loads((SCRIPTS / "vulkan-suite-roster.json").read_text())
        approved = {tuple(method.split(".")[-2:]) for skip in roster["skips"] for method in skip.get("methods", [])}
        self.assertEqual(set(), declared - approved)
        canvas = {("NativeSceneRendererTests", method) for method in (
            "MetalCanvasInterleavesSpriteRunsAndLayers",
            "MetalCanvasKeepsInlineScissorPixels",
            "MetalCanvasMovesTheWholeWindow",
            "MetalCanvasClosingWindowsDrawWithoutCoveringInput",
            "MetalCanvasPreservesKeyedNoticeEntrance",
            "MetalCanvasRibbonsUseOnlyUpdateTime",
            "MetalCanvasTooltipRepeatsEntranceAfterMissingAFrame",
            "MetalCanvasMotionSettingsKeepControlTransitions",
            "MetalCanvasOrdersThemedWidgetsWithSpriteRuns",
            "MetalCanvasClipsScrollLightAndLayersWindows",
            "MetalCanvasOverlayWidgetsUseThemeGeometryAndState",
            "MetalCanvasOverlayWidgetsRefreshOnReload",
            "MetalThemedButtonUsesThePointerAndFrameClock",
            "MetalCanvasSpriteFontFollowsPassClipAndEditWidth",
            "MetalCanvasBatchKeepsItsWarmStorage",
            "MetalCanvasMatchesTheTransformedSpritePass",
            "MetalCanvasPiecesMatchExact",
            "MetalCanvasKeepsClipBoundariesAndRecoversFromRefusal",
            "MetalCanvasDisposalCanBeRetriedOnTheRecordingThread",
            "MetalCanvasDrawsZoomedThemeTextBesideSprites",
            "MetalCanvasDrawsAPictureAndAListThatAreGone",
            "MetalCanvasKeepsEverythingUnderAnUnevenZoom",
            "MetalCanvasRepeatsARefusedUpload",
            "MetalCanvasKeepsTextBlendUnderARoundedClip",
        )}
        self.assertEqual(set(), canvas - approved)

    def test_skip_approval_requires_and_matches_the_exact_assembly(self):
        assembly = "KhaozEngine.Audio.Tests"
        method = "KhaozEngine.Tests.OpenAlDeviceReopenTests.AReopenKeepsSourcesAndBuffersAndAQueuedStreamKeepsPlaying"
        reason = "set KE_AUDIO_DEVICE_TESTS=1 to run tests against the real audio output device"
        self.consumer_inventory.append(("Other.Tests", method))
        self.row(method, "NotExecuted", reason, assembly="Other.Tests")
        approval = {"assembly": "Other.Tests", "methods": [method], "reason": reason}
        self.roster["skips"] = [approval]
        self.assertEqual([], self.receipt()["problems"])
        approval["assembly"] = assembly
        self.assertIn("UNRECOGNIZED_SKIP", self.receipt()["problems"])
        del approval["assembly"]
        self.assertIn("SKIP_APPROVAL_ASSEMBLY_MISSING", self.receipt()["problems"])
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
        self.suite_instances += [{"kind": "instance_refused", "result": -9}, {"kind": "pipeline_cache", "seed": 0, "result": 0}]
        self.assertEqual([], self.receipt()["problems"])
        self.suite_instances = created
        self.assertIn("EXPECTED_REFUSAL_DEVICE_CREATED", self.receipt()["problems"])

    def test_null_and_retired_device_lookups_reject_the_receipt(self):
        self.assertEqual([], self.receipt()["problems"])
        retired = next(row["handle"] for row in self.trace if row["kind"] == "destroy_device")
        for handle in (0, retired):
            with self.subTest(handle=handle):
                self.suite_instances = [{"kind": "invalid_device_lookup", "handle": handle}]
                self.assertEqual(["INVALID_VULKAN_DEVICE_LOOKUP"], self.receipt()["problems"])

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

    def test_render_8_requires_each_temporal_allocation_case_in_both_censuses(self):
        self.ASSEMBLY = "KhaozEngine.Render.Tests"
        self.roster = json.loads((SCRIPTS / "vulkan-suite-roster.json").read_text())
        anchor = ("KhaozEngine.Tests.Gpu.ManyPointLightsGpuTests."
                  "AnOverflowedClusterFallsBackToTheCompleteQueueWithoutLosingLight")
        method = ("KhaozEngine.Tests.Gpu.MotionFrameAllocationGpuTests."
                  "ASteadyTemporalFrameAllocatesNoMoreThanTheSameFrameWithoutIt")
        cases = [f"{method}(gpuSkinning: {skinning}, resolve: {resolve})"
                 for skinning in (False, True) for resolve in (False, True)]

        def receipt_for_cases(provider, selected):
            self.inventory[:] = [anchor, *selected]
            self.results.clear()
            for test in self.inventory:
                self.row(test, "Passed", method=test.partition("(")[0])
            return self.receipt(provider=provider, scope="render-8")

        for provider, (provider_type, device_type) in EVIDENCE["PROVIDERS"].items():
            self.proof.update(Provider=provider_type, Device=device_type,
                              NativeSha256=None if provider == "control" else "digest")
            with self.subTest(provider=provider):
                self.assertEqual([], receipt_for_cases(provider, cases)["problems"])
            for display in cases:
                with self.subTest(provider=provider, missing=display):
                    result = receipt_for_cases(provider, [case for case in cases if case != display])
                    self.assertFalse(any(result["census"].values()))
                    self.assertEqual(["REQUIRED_FACT_MISSING"], result["problems"])
                    self.assertEqual([(self.ASSEMBLY, method, display)], result["missing_required"])

    def test_render_9_requires_both_upload_allocation_rows_only_on_cpp(self):
        self.ASSEMBLY = "KhaozEngine.Render.Tests"
        self.roster = json.loads((SCRIPTS / "vulkan-suite-roster.json").read_text())
        anchor = "KhaozEngine.Tests.Gpu.HdrPipelineGpuTests.Hdr_bloom_extracts_over_range_only"
        method = ("KhaozEngine.Tests.Gpu.StreamedUploadBlocksGpuTests."
                  "ASteadyStreamedFrameStaysInsideItsUploadAllocationBudget")
        cases = [f"{method}(gpuSkinning: False, maxBuffers: 1)", f"{method}(gpuSkinning: True, maxBuffers: 0)"]
        reason = "Requires the C++ Metal or C++ Vulkan provider."
        key = (self.ASSEMBLY, method)

        def upload_receipt(provider, selected, skip=None):
            provider_type, device_type = EVIDENCE["PROVIDERS"][provider]
            self.proof.update(Provider=provider_type, Device=device_type,
                              NativeSha256=None if provider == "control" else "digest")
            self.inventory[:] = [anchor, *selected]
            self.results.clear()
            self.row(anchor, "Passed")
            for display in selected:
                self.row(display, "NotExecuted" if skip else "Passed", skip or "", method=method)
            return self.receipt(provider=provider, scope="render-9")

        with self.subTest(provider="control", skip=reason):
            self.assertEqual([], upload_receipt("control", cases, reason)["problems"])
        with self.subTest(provider="control", skip="wrong reason"):
            self.assertEqual(["UNRECOGNIZED_SKIP"], upload_receipt("control", cases, "wrong reason")["problems"])
        for provider in ("candidate", "stock"):
            with self.subTest(provider=provider, outcome="Passed"):
                self.assertEqual([], upload_receipt(provider, cases)["problems"])
            with self.subTest(provider=provider, missing=method):
                result = upload_receipt(provider, [])
                self.assertEqual(["REQUIRED_FACT_MISSING"], result["problems"])
                self.assertCountEqual([key] + [(*key, display) for display in cases], result["missing_required"])
            for kept, missing in (cases, cases[::-1]):
                with self.subTest(provider=provider, missing=missing):
                    result = upload_receipt(provider, [kept])
                    self.assertEqual(["REQUIRED_FACT_MISSING"], result["problems"])
                    self.assertEqual([(*key, missing)], result["missing_required"])
            with self.subTest(provider=provider, skip=reason):
                result = upload_receipt(provider, cases, reason)
                self.assertEqual(["REQUIRED_FACT_MISSING", "UNRECOGNIZED_SKIP"], result["problems"])

    def test_refusal_metadata_follows_the_failed_result_boundary(self):
        refusal = {"type": "KhaozEngine.Gpu.OwnerException", "reason": "DifferentDevice", "call": "Submit",
                   "family": "submit", "identifiers": {"ExpectedOwner": "92"}}
        self.inventory.extend(("Example.Caught", "Example.Escaping"))
        self.row("Example.Caught", "Passed")
        self.row("Example.Escaping", "Failed", boundary="KE_VULKAN_FAILURE " + json.dumps([refusal]))
        result = self.receipt()
        self.assertEqual([{"assembly": self.ASSEMBLY, "test": "Example.Escaping", **refusal}], result["refusals"])
        self.assertEqual([], result["unattributed_failures"])

    def test_each_failure_reports_its_first_blocking_family_and_wrapper_chain(self):
        self.roster["parity_families"] = [
            {"family": "frame-boundary", "owner": "S2 cut 3", "reason": ["CandidateFeatureUnavailable"],
             "operation": ["Present"], "feature": ["Present"]},
            {"family": "textures-msaa", "owner": "S4", "reason": ["CandidateFeatureUnavailable"],
             "operation": ["CreateTexture"]},
        ]
        self.inventory.extend(("Example.Water(fixture: 0)", "Example.Water(fixture: 1)", "Example.Map", "Example.Assertion"))
        frame = {"type": "KhaozEngine.Gpu.Vulkan.VulkanFeatureException", "reason": "CandidateFeatureUnavailable",
                 "call": "Present", "identifiers": {"FeatureName": "Present"},
                 "wrappers": ["System.InvalidOperationException"]}
        texture = {**frame, "call": "CreateTexture", "identifiers": {"FeatureName": "CreateTexture"},
                   "wrappers": ["KhaozEngine.MapEdit.MapRenderException"]}
        for value in (0, 1):
            self.row(f"Example.Water(fixture: {value})", "Failed", method="Example.Water",
                     boundary="KE_VULKAN_FAILURE " + json.dumps([frame, texture]))
        self.row("Example.Map", "Failed", boundary="KE_VULKAN_FAILURE " + json.dumps([texture]))
        self.row("Example.Assertion", "Failed", boundary='KE_VULKAN_FAILURE [{"type":"Xunit.Sdk.TrueException"}]')
        result = self.receipt()
        self.assertEqual([], result["problems"])
        self.assertEqual(4, result["outcomes"]["Failed"])
        self.assertEqual({"frame-boundary": 2, "textures-msaa": 1, "unattributed": 1}, result["parity_family_counts"])
        self.assertEqual({"S2 cut 3": 2, "S4": 1, "unattributed": 1}, result["parity_owner_counts"])
        actual = {row["test"]: row for row in result["failure_attribution"]}
        self.assertEqual(frame, actual["Example.Water(fixture: 0)"]["first_refusal"])
        self.assertEqual(texture, actual["Example.Map"]["first_refusal"])
        self.assertIsNone(actual["Example.Assertion"]["first_refusal"])
        self.assertEqual(4, len({row["execution"] for row in actual.values()}))

    def test_shipped_roster_uses_compute_operations_and_the_shader_producer(self):
        shipped = json.loads((SCRIPTS / "vulkan-suite-roster.json").read_text())
        self.roster.update({key: shipped[key] for key in ("parity_families", "shared_shader_helpers") if key in shipped})
        shared = "KhaozEngine.Render3D.Rendering.ModelVisibilityShaders.TrySelect"
        foliage = "KhaozEngine.Render3D.Rendering.ModelRenderer.EnsureFoliagePipeline"
        prepared = "KhaozEngine.Render3D.Rendering.ModelRenderer.EnsurePreparedFoliagePipeline"
        opaque = "KhaozEngine.Render3D.Rendering.ModelRenderer.OpaqueFoliagePipeline"
        override = "KhaozEngine.Tests.Gpu.ShaderOverrideGpuDevice.CreateShaders"
        temporal = "KhaozEngine.Render3D.Rendering.TemporalSplitResolve.Bind"
        coverage_producers = {
            "CoverageModel": "ModelRenderer.ReserveCoverage",
            "CoverageMotion": "ModelRenderer.BuildCoverageMotionPipelines",
            "CoverageCascade": "ModelRenderer.ReserveCoverageShadows",
            "CoveragePoint": "PointShadowRenderer.ReserveCoverage",
            "CoverageOutline": "TargetOutlineRenderer.ReserveCoverage",
        }
        compiled = "KhaozEngine.Render3D.Rendering.CompiledModelOutputShaders.Select"
        colour = "KhaozEngine.Render3D.Rendering.ModelRenderer.BuildFoliageColourPipeline"
        motion = "KhaozEngine.Render3D.Rendering.ModelMotionResources.get_FoliageShaders"
        cascade = "KhaozEngine.Render3D.Rendering.FoliageShadowRenderer.StagePipelines"
        point = "KhaozEngine.Render3D.Rendering.PointShadowRenderer.CreateFoliagePreparation"
        model = "KhaozEngine.Render3D.Rendering.ModelRenderer.BuildPipelines"
        cases = [
            ("CompiledCompute", "CreateComputeShader", "CompiledProgramsUnavailable", [], "compute"),
            ("ComputeStage", "CreateResourceLayout", "Compute", [], "compute"),
            ("WritableTexture", "CreateResourceLayout", "TextureReadWrite", [], "compute"),
            ("Foliage", "CreateShaders", "CandidateFeatureUnavailable", [shared, foliage, temporal], "foliage"),
            ("PreparedFoliage", "CreateShaders", "CandidateFeatureUnavailable", [shared, prepared], "foliage"),
            ("OpaqueFoliage", "CreateShaders", "CandidateFeatureUnavailable", [shared, opaque], "foliage"),
            ("Temporal", "CreateShaders", "CandidateFeatureUnavailable", [shared, override, temporal], "temporal"),
            ("BundledFoliage", "CreateShaders", "CandidateFeatureUnavailable", [compiled, colour], "foliage"),
            ("BundledFoliageMotion", "CreateShaders", "FloatControlsUnavailable", [motion, compiled, colour], "foliage"),
            ("BundledFoliageCascade", "CreateShaders", "VertexInputSpecializationUnsupported", [cascade], "foliage"),
            ("BundledFoliagePoint", "vkCreateShaderModule", "NativeCallFailed", [point], "foliage"),
            ("BundledModel", "CreateShaders", "CandidateFeatureUnavailable", [compiled, model], "unattributed"),
        ]
        cases.extend((name, "vkCreateShaderModule", "NativeCallFailed",
                      [shared, f"KhaozEngine.Render3D.Rendering.{producer}"], "coverage")
                     for name, producer in coverage_producers.items())
        for name, operation, detail, callers, _ in cases:
            self.inventory.append(f"Example.{name}")
            bundled = operation in ("CreateComputeShader", "CreateShaders", "vkCreateShaderModule")
            refusal = {"type": "KhaozEngine.Gpu.Vulkan.VulkanFeatureException", "call": operation,
                       "reason": detail if bundled else "CandidateFeatureUnavailable",
                       "identifiers": {} if bundled else {"FeatureName": detail},
                       "caller": callers[0] if callers else None, "callers": callers}
            self.row(f"Example.{name}", "Failed", boundary="KE_VULKAN_FAILURE " + json.dumps([refusal]))
        result = self.receipt()
        actual = {row["test"]: row for row in result["failure_attribution"]}
        for name, _, _, _, family in cases:
            with self.subTest(test=name):
                row = actual[f"Example.{name}"]
                self.assertEqual(family, row["family"])
                if name in coverage_producers:
                    self.assertEqual("S7", row["owner"])
        self.assertEqual(len(cases), result["outcomes"]["Failed"])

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


class RequiredRowTests(unittest.TestCase):
    def test_every_required_row_runs_on_one_shard_of_each_windows_plan(self):
        roster = json.loads((SCRIPTS / "vulkan-suite-roster.json").read_text())
        shards, required = EVIDENCE["SHARDS"]["shards"], EVIDENCE["required_rows"]
        for part, field in enumerate(("required", "required_theory_rows")):
            linux = [row for scope in shards("vulkan-native") for row in required(roster, scope)[part]]
            self.assertTrue(linux, field)
            for leg in ("windows-vulkan-native", "vulkan-headless-windows"):
                windows = [row for scope in shards(leg) for row in required(roster, scope, leg)[part]]
                extra = roster["windows_required"] if leg == "windows-vulkan-native" and part == 0 else []
                self.assertCountEqual(map(json.dumps, linux + extra), map(json.dumps, windows), (leg, field))

    def test_window_life_is_required_only_on_the_windows_desktop_shard(self):
        roster = json.loads((SCRIPTS / "vulkan-suite-roster.json").read_text())
        required = EVIDENCE["required_rows"]
        window = ["KhaozEngine.Render.Tests",
                  "KhaozEngine.Tests.Windowing.AppWindowDisposalTests.VulkanNative_follows_an_SDL_window_through_its_life"]
        self.assertIn(window, required(roster, "render-9", "windows-vulkan-native")[0])
        self.assertNotIn(window, required(roster, "render-9", "vulkan-headless-windows")[0])
        self.assertNotIn(window, required(roster, "render-9", "vulkan-native")[0])


class ProbeTests(unittest.TestCase):
    def test_candidate_survives_probe_and_later_no_build_runs(self):
        action = SCRIPTS.parent / ".github/actions/vulkan-suite-setup/action.yml"
        body = action.read_text().split("    - name: Build and probe the Vulkan test host\n", 1)[1]
        command = textwrap.dedent(body.split("      run: |\n", 1)[1])

        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            candidate = root / "vulkan-suite-native/libkhaoz_native.so"
            fallback = root / "host-build-stage/libkhaoz_native.so"
            staged = root / "Probe/bin/Release/net10.0/runtimes/linux-x64/native/libkhaoz_native.so"
            for library, contents in ((candidate, b"verified candidate"), (fallback, b"build source")):
                library.parent.mkdir()
                library.write_bytes(contents)
            staged.parent.mkdir(parents=True)
            (staged.parents[3] / "testhost.dll").touch()
            (staged.parents[3] / "KhaozEngine.Gpu.Vulkan.dll").touch()
            digest = hashlib.sha256(candidate.read_bytes()).hexdigest()

            def write_executable(path, source):
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_text("#!/bin/sh\n" + textwrap.dedent(source))
                path.chmod(0o755)

            write_executable(root / "bin/dotnet", """
                set -eu
                if [ "$1" = build ]; then exit 0; fi
                test "$1" = test
                case " $* " in *" --no-build "*) ;; *) exit 2 ;; esac
                if [ -n "${KhaozNativeLibPath:-}" ]; then
                    cp "$KhaozNativeLibPath/libkhaoz_native.so" "$FIXTURE_STAGED"
                fi
                cmp "$FIXTURE_CANDIDATE" "$FIXTURE_STAGED"
                """)
            write_executable(root / "bin/python3", """
                if [ "$1" = scripts/vulkan-suite-evidence.py ] && [ "$2" = check ]; then exit 0; fi
                exec "$FIXTURE_PYTHON" "$@"
                """)
            write_executable(root / "bin/c++", "exit 0\n")
            write_executable(root / "bin/sha256sum", 'exec shasum -a 256 "$@"\n')
            write_executable(root / "scripts/vulkan-suite-discover.sh", 'dotnet test --no-build --list-tests\n')
            (root / "scripts/vulkan-suite-evidence.py").symlink_to(SCRIPTS / "vulkan-suite-evidence.py")

            env_file = root / "github-env"
            env = {**os.environ, "PATH": f"{root / 'bin'}{os.pathsep}{os.environ['PATH']}",
                   "RUNNER_TEMP": str(root), "GITHUB_ENV": str(env_file),
                   "KE_VULKAN_TEST_PROVIDER": "candidate", "KE_VULKAN_VALIDATION": "strict",
                   "KE_VULKAN_SUITE_EVIDENCE": str(root / "observations"), "EXPECTED_DIGEST": digest,
                   "KhaozNativeLibPath": str(fallback.parent), "FIXTURE_CANDIDATE": str(candidate),
                   "FIXTURE_STAGED": str(staged), "FIXTURE_PYTHON": sys.executable}

            probe = subprocess.run(["bash", "-c", command], cwd=root, env=env, text=True, capture_output=True)
            self.assertEqual(probe.returncode, 0, probe.stdout + probe.stderr)
            env.update(line.split("=", 1) for line in env_file.read_text().splitlines())
            suite = subprocess.run(["dotnet", "test", "--no-build"], cwd=root, env=env)
            self.assertEqual(suite.returncode, 0)
            self.assertEqual(hashlib.sha256(staged.read_bytes()).hexdigest(), digest)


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
        self.assertEqual("stock", row["provider"])
        self.assertFalse(row["vulkanEvidence"])
        self.assertEqual([], json.loads(output["sync"]))

    def test_only_a_chosen_provider_sets_up_the_comparison(self):
        for legs in ("all", "vulkan-native"):
            for provider, compared in (("stock", False), ("control", True), ("candidate", True)):
                output = self.expand("workflow_dispatch", provider, legs=legs)
                rows = json.loads(output["matrix"])["include"] + json.loads(output["sync"])
                self.assertEqual({(provider, compared)}, {(row["provider"], row["vulkanEvidence"]) for row in rows})

    def test_only_full_candidate_rest_runs_native_contracts(self):
        full = json.loads(self.expand("workflow_dispatch", "both")["matrix"])["include"]
        self.assertEqual([("candidate", "rest")],
                         [(row["provider"], row["shard"]) for row in full if row["nativeContracts"]])
        focused = self.expand("workflow_dispatch", "candidate", render_filter="FullyQualifiedName~Golden")
        self.assertTrue(all(not row["nativeContracts"] for row in json.loads(focused["matrix"])["include"]))


class HostedLinuxProfileTests(unittest.TestCase):
    launcher = SCRIPTS.parent / "native/probes/window-system/setup-linux.sh"

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2201
    def test_window_dependencies_follow_the_runner_but_vulkan_uses_the_snapshot(self):
        for arch in ("amd64", "arm64"):
            with self.subTest(arch=arch), tempfile.TemporaryDirectory() as directory:
                self.run_profile(Path(directory), True, arch=arch, mode="window")

        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            script = self.launcher.read_text()
            start = script.index("  sudo apt-get update\n")
            end = script.index('  sudo apt-get "${apt_options[@]}" update', start)
            runner = script[start:end]
            late = root / "late-install.sh"
            late.write_text(script.replace(runner, "").replace("  packages+=", runner + "  packages+="))
            for manifest in self.launcher.parent.glob("linux-*.sha256"):
                (root / manifest.name).symlink_to(manifest)
            self.run_profile(root, True, mode="window", late=late)

    def test_headless_profile_uses_the_snapshot_or_signed_ports_on_failure(self):
        for snapshot_available in (True, False):
            with self.subTest(snapshot_available=snapshot_available), tempfile.TemporaryDirectory() as directory:
                self.run_profile(Path(directory), snapshot_available)

    def run_profile(self, root, snapshot_available, *, arch="arm64", mode="--headless", late=None):
        commands = root / "commands"
        commands.mkdir()
        apt = commands / "sudo"
        apt.write_text(f"""#!{sys.executable}
from pathlib import Path
import os
import sys
args = sys.argv[1:]
root = Path(os.environ["RUNNER_TEMP"])
window = os.environ["FIXTURE_MODE"] == "window"
sources = next((arg.split("=", 1)[1] for arg in args if arg.startswith("Dir::Etc::sourcelist=")), None)
if sources is None:
    assert window and not any(arg.startswith("Dir::Etc::sourceparts=") for arg in args)
    if "update" in args:
        (root / "runner-index").touch()
    elif "install" in args:
        assert (root / "runner-index").exists()
        packages = {{arg for arg in args[args.index("install")+1:] if not arg.startswith("-")}}
        assert packages == {{"cmake", "ninja-build", "libsdl3-dev", "libx11-dev", "weston", "xauth", "xvfb"}}, packages
        (root / "window-packages").touch()
        for name in ("libvulkan1", "libvulkan-dev"):
            (root / name).write_text("runner")
    sys.exit(0)
assert "Dir::Etc::sourceparts=-" in args
index = Path(sources).read_text()
available = os.environ["FIXTURE_SNAPSHOT_AVAILABLE"] == "1"
snapshot = "https://snapshot.ubuntu.com/ubuntu/20261206T120000Z"
ports = "https://ports.ubuntu.com/ubuntu-ports"
if "update" in args and not window:
    assert "APT::Update::Error-Mode=any" in args
if snapshot in index and not available:
    sys.exit(100)
assert (snapshot if available else ports) in index
assert (ports if available else snapshot) not in index
assert "signed-by=/usr/share/keyrings/ubuntu-archive-keyring.gpg" in index
if "install" in args:
    packages = {{arg for arg in args[args.index("install")+1:] if not arg.startswith("-")}}
    if window:
        if "libsdl3-dev" in packages:
            sys.exit(100)
        if os.environ["FIXTURE_ARCH"] == "amd64":
            assert "APT::Architecture-Variants=amd64v3" in args
    assert "--reinstall" in args
    for package in packages:
        name, version = package.split("=")
        (root / name).write_text(version)
    with (root / "installed").open("a") as output:
        print(*packages, sep=chr(10), file=output)
""")
        dpkg = commands / "dpkg"
        dpkg.write_text(f"#!/bin/sh\necho {arch}\n")
        query = commands / "dpkg-query"
        query.write_text("#!/bin/sh\nexit 0\n")
        verify = commands / "sha256sum"
        verify.write_text("""#!/bin/sh
if [ "$1" = --strict ] && [ "$2" = --check ]; then
  test -f "$RUNNER_TEMP/installed" || exit 1
  if [ "$FIXTURE_MODE" = window ]; then
    for package in libvulkan1 libvulkan-dev; do
      if [ "$(cat "$RUNNER_TEMP/$package")" != 1.4.341.0-1 ]; then
        touch "$RUNNER_TEMP/unverified-pins"
        exit 1
      fi
    done
  fi
  basename "$3" > "$RUNNER_TEMP/manifest"
fi
""")
        python = commands / "python3"
        python.write_text("#!/bin/sh\ncat >/dev/null\n")
        for command in commands.iterdir():
            command.chmod(0o755)
        environment = {**os.environ, "PATH": str(commands) + os.pathsep + os.environ["PATH"],
                       "RUNNER_TEMP": str(root), "GITHUB_ENV": str(root / "github.env")}
        environment["FIXTURE_SNAPSHOT_AVAILABLE"] = str(int(snapshot_available))
        environment.update(FIXTURE_MODE=mode, FIXTURE_ARCH=arch)
        result = subprocess.run(["bash", str(late or self.launcher), arch, mode], cwd=SCRIPTS.parent,
                                env=environment, capture_output=True, text=True)
        if late:
            self.assertNotEqual(0, result.returncode)
            self.assertTrue((root / "unverified-pins").exists())
            return
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        installed = root / "installed"
        self.assertTrue(installed.is_file())
        mesa = "26.0.3-1ubuntu1" if mode == "--headless" else "26.2.4-1ubuntu1~26.04.1"
        pinned = {"libvulkan1=1.4.341.0-1", f"mesa-vulkan-drivers={mesa}", "vulkan-validationlayers=1.4.341.0-1"}
        expected = ("https://snapshot.ubuntu.com/ubuntu/20261206T120000Z" if snapshot_available
                    else "https://ports.ubuntu.com/ubuntu-ports")
        if mode == "--headless":
            self.assertIn(f"apt-source={expected}", result.stdout)
        else:
            self.assertTrue((root / "window-packages").exists())
            pinned.add("libvulkan-dev=1.4.341.0-1")
        self.assertEqual(pinned, set(installed.read_text().splitlines()))
        manifest = ("linux-amd64v3.sha256" if arch == "amd64" else "linux-arm64-headless.sha256"
                    if mode == "--headless" else "linux-arm64.sha256")
        self.assertEqual(manifest, (root / "manifest").read_text().strip())
        self.assertIn("VK_DRIVER_FILES=", (root / "github.env").read_text())


class HostedPackedMetalTests(unittest.TestCase):
    script = SCRIPTS / "run-metal-packed-qualification.sh"

    def test_clean_managed_packs_build_the_complete_framework_inventory(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            checkout = root / "checkout"
            checkout.mkdir()
            (checkout / "scripts").symlink_to(SCRIPTS, target_is_directory=True)
            commands = root / "commands"
            commands.mkdir()
            dotnet = commands / "dotnet"
            frameworks = {
                "KhaozEngine.Diagnostics": ("net8.0", "net10.0"),
                "KhaozEngine.Primitives": ("net8.0", "net10.0"),
                "KhaozEngine.Gpu": ("net10.0",),
                "KhaozEngine.Gpu.Metal": ("net10.0",),
            }
            dotnet.write_text(f"""#!{sys.executable}
import os
from pathlib import Path
import sys
from zipfile import ZipFile

frameworks = {frameworks!r}
command, *args = sys.argv[1:]
def assembly(name, tfm):
    return Path(name) / "bin" / "Release" / tfm / (name + ".dll")

def build(name, tfm):
    file = assembly(name, tfm)
    file.parent.mkdir(parents=True, exist_ok=True)
    file.write_bytes(b"fixture assembly")

if command == "build":
    for name in frameworks:
        build(name, "net10.0")
elif command == "pack":
    name = Path(args[0]).stem
    version = os.environ["FIXTURE_VERSION"]
    if "--no-build" not in args:
        for tfm in frameworks[name]:
            build(name, tfm)
    output = Path(args[args.index("-o") + 1])
    with ZipFile(output / f"{{name}}.{{version}}.nupkg", "w") as package:
        pins = f'<dependency id="KhaozEngine.Native" version="[{{version}}]"/>' if name.endswith(".Metal") else ""
        package.writestr(name + ".nuspec", f"<package><metadata><dependencies>{{pins}}</dependencies></metadata></package>")
        for tfm in frameworks[name]:
            file = assembly(name, tfm)
            if not file.is_file():
                sys.exit("NU5026: missing " + str(file))
            package.write(file, f"lib/{{tfm}}/{{file.name}}")
elif command == "restore":
    sys.exit(79)
else:
    sys.exit(2)
""")
            dotnet.chmod(0o755)
            feed = root / "feed"
            feed.mkdir()
            evidence = root / "evidence"
            evidence.mkdir()
            version = "1.2.3"
            native = feed / f"KhaozEngine.Native.{version}.nupkg"
            native.write_bytes(b"qualified native fixture")
            (evidence / "qualification.json").write_text(json.dumps({"producer": {"package": {
                "name": native.name, "sha256": hashlib.sha256(native.read_bytes()).hexdigest()}}}))
            result = subprocess.run(
                ["bash", str(self.script), str(root), version], cwd=checkout, capture_output=True, text=True,
                env={**os.environ, "PATH": str(commands) + os.pathsep + os.environ["PATH"], "FIXTURE_VERSION": version},
            )
            self.assertEqual(result.returncode, 79, result.stderr)
            inventory = json.loads((evidence / "packages.json").read_text())
            for name, tfms in frameworks.items():
                filename = f"{name}.{version}.nupkg"
                self.assertIn(filename, inventory)
                with ZipFile(feed / filename) as package:
                    self.assertEqual({entry for entry in package.namelist() if entry.startswith("lib/")},
                                     {f"lib/{tfm}/{name}.dll" for tfm in tfms})


class HostedParityTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.results = Path(directory.name)
        self.key = ["Render.Tests", "Example.Test", "Example.Test(row: 1)", "case-1"]
        self.device = {"device": {"Adapter": "llvmpipe"}, "instances": [{"layer_spec": 4, "layer_version": 1}],
                       "driver": {"driver_id": 13, "driver_version": 1, "api_version": 2}}
        self.passed = {"case": self.key, "outcome": "Passed"}
        self.failure = {"case": self.key, "outcome": "Failed",
                        "signature": [{"type": "Xunit.Sdk.FailException"}],
                        "message": "golden 'scene' regressed: cell (1,2) differs"}

    def write_receipt(self, provider, rows, *, problems=()):
        output = self.results / provider
        output.mkdir(exist_ok=True)
        (output / "discovery.jsonl").write_text(json.dumps(self.key) + "\n")
        (output / "suite.json").write_text(json.dumps({
            "provider": provider, "tree": "tree", "native_inputs": "native",
            "profile": {"loader": "system"}, "validation_mode": "strict",
            "devices": [self.device], "problems": list(problems), "native_sha256": "image",
            "outcomes": {row["outcome"]: 1 for row in rows},
            "case_outcomes": rows,
        }))

    def test_pair_matches_the_control_failure_and_refuses_divergent_evidence(self):
        self.write_receipt("control", [self.failure])
        self.write_receipt("candidate", [self.failure])
        HEADLESS["pair"](self.results, "render-1", None)
        pair = json.loads((self.results / "pair.json").read_text())
        self.assertEqual(pair["matched_failures"], [self.failure])

        for changed in ([self.passed], [], [{**self.failure, "outcome": "NotExecuted"}],
                        [{**self.failure, "signature": [{"type": "Xunit.Sdk.EqualException"}]}],
                        [{**self.failure, "message": "golden 'scene' regressed: cell (3,4) differs"}]):
            with self.subTest(changed=changed), self.assertRaises(ValueError):
                self.write_receipt("candidate", changed)
                HEADLESS["pair"](self.results, "render-1", None)

        self.write_receipt("control", [self.passed])
        self.write_receipt("candidate", [self.failure])
        with self.assertRaises(ValueError):
            HEADLESS["pair"](self.results, "render-1", None)

        for provider in ("control", "candidate"):
            self.write_receipt(provider, [self.failure], problems=["REQUIRED_FACT_MISSING"])
        with self.assertRaises(ValueError):
            HEADLESS["pair"](self.results, "render-1", None)

    def test_pair_only_accepts_provider_specific_approval_against_a_pass(self):
        roster = self.results / "roster.json"
        reason = "fixture requires the control provider"
        rule = {"assembly": self.key[0], "methods": [self.key[1]], "provider": "candidate", "reason": reason}
        skipped = {"case": self.key, "outcome": "NotExecuted", "message": reason}

        with patch.dict(HEADLESS["pair"].__globals__, ROSTER=roster):
            roster.write_text(json.dumps({"skips": [rule]}))
            self.write_receipt("control", [self.passed])
            self.write_receipt("candidate", [skipped])
            HEADLESS["pair"](self.results, "render-1", None)
            pair = json.loads((self.results / "pair.json").read_text())
            self.assertEqual(pair["approved_provider_skips"], [{"provider": "candidate", **skipped}])

            self.write_receipt("candidate", [{**skipped, "message": "different reason"}])
            with self.assertRaises(ValueError):
                HEADLESS["pair"](self.results, "render-1", None)

            self.write_receipt("candidate", [skipped])
            roster.write_text(json.dumps({"skips": [{key: value for key, value in rule.items() if key != "provider"}]}))
            with self.assertRaises(ValueError):
                HEADLESS["pair"](self.results, "render-1", None)

            roster.write_text(json.dumps({"skips": [rule]}))
            self.write_receipt("control", [self.failure])
            with self.assertRaises(ValueError):
                HEADLESS["pair"](self.results, "render-1", None)


class HostedReferenceTests(unittest.TestCase):
    def test_windows_reference_requires_the_produced_manifest_receipt_profile_and_grids(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            target = root / "grids"
            target.mkdir()
            checkout = SCRIPTS.parent
            committed = sorted((checkout / "KhaozEngine.Render.Tests/Gpu/goldens").glob("*.vulkan-native.txt"))
            self.assertTrue(committed)
            for path in committed:
                shutil.copyfile(path, target / path.name)
            tree = subprocess.check_output(["git", "rev-parse", "HEAD^{tree}"], cwd=checkout, text=True).strip()
            profile = {"driver": "pinned-driver"}
            suite = root / "suite.json"
            suite.write_text(json.dumps({
                "provider": "control", "tree": tree, "profile": profile, "validation_mode": "strict",
                "problems": [], "outcomes": {"Passed": 1}, "devices": [{
                    "device": {"Adapter": "llvmpipe"}, "instances": [{"layer_spec": 4, "layer_version": 1}],
                    "driver": {"driver_id": 13, "driver_version": 1, "api_version": 2}}]}))
            runtime = root / "profile.json"
            runtime.write_text(json.dumps(profile))
            HEADLESS["freeze"](root, suite)
            manifest = root / "reference.json"
            manifest_digest = hashlib.sha256(manifest.read_bytes()).hexdigest()
            suite_digest = hashlib.sha256(suite.read_bytes()).hexdigest()
            receipt = HEADLESS["verify_reference"](root, runtime, manifest_digest, suite_digest)
            self.assertEqual({path.name for path in committed}, set(receipt["grids"]))

            with self.assertRaises(ValueError):
                HEADLESS["verify_reference"](root, runtime, manifest_digest, "0" * 64)
            with self.assertRaises(ValueError):
                HEADLESS["verify_reference"](root, runtime, "0" * 64, suite_digest)

            runtime.write_text(json.dumps({"driver": "substituted-driver"}))
            with self.assertRaises(ValueError):
                HEADLESS["verify_reference"](root, runtime, manifest_digest, suite_digest)
            runtime.write_text(json.dumps(profile))

            changed = target / committed[0].name
            changed.write_bytes(changed.read_bytes() + b"\n")
            with self.assertRaises(ValueError):
                HEADLESS["verify_reference"](root, runtime, manifest_digest, suite_digest)


if __name__ == "__main__":
    unittest.main()

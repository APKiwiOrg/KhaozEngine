"""Qualified Metal evidence rejects substituted native images and keeps refusals red."""
import json
import os
import subprocess
import sys
from pathlib import Path
import tempfile
import unittest
import xml.etree.ElementTree as ET

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from gpu_suite_stage import check_loaded
from metal_suite_receipt import candidate_failures, candidate_filter, receipt
from vulkan_suite_results import TRX


class StageTests(unittest.TestCase):
    def test_loaded_image_must_match_rid_digest_abi_and_path(self):
        with tempfile.TemporaryDirectory() as root:
            staged = Path(root) / "runtimes/osx-arm64/native/libkhaoz_native.dylib"
            identity = {"rid": "osx-arm64", "sha256": "af" * 32, "abi": 15}
            loaded = {**identity, "path": str(staged)}
            self.assertEqual([], check_loaded(identity, staged, loaded))
            for key, replacement, refusal in (
                    ("rid", "linux-arm64", "NATIVE_RID_MISMATCH"),
                    ("sha256", "00" * 32, "NATIVE_DIGEST_MISMATCH"),
                    ("abi", 14, "NATIVE_ABI_MISMATCH"),
                    ("path", str(staged.with_name("another.dylib")), "NATIVE_LOADED_PATH_MISMATCH")):
                with self.subTest(key=key):
                    self.assertEqual([refusal], check_loaded(identity, staged, {**loaded, key: replacement}))


class AttributionTests(unittest.TestCase):
    def test_candidate_refusal_preserves_the_failure_and_identifies_the_owner(self):
        boundary = '[{"reason":"GraphicsResourcesNotImplemented","call":"CreateFramebuffer"}]'
        row = {"assembly": "KhaozEngine.Render.Tests", "method": "N.M", "test": "N.M",
               "execution": "execution", "case_id": "case", "outcome": "Failed", "boundary": [boundary]}
        failures = candidate_failures([row], "candidate")
        self.assertEqual("T6 S3", failures[0]["owner"])
        self.assertEqual("Failed", failures[0]["outcome"])
        self.assertEqual("case", failures[0]["case_id"])
        self.assertEqual("unattributed", candidate_failures([row], "control")[0]["owner"])


class ReceiptTests(unittest.TestCase):
    assembly = "KhaozEngine.Render.Tests"
    golden = "GoldenSnapshotTests.Golden3D_TexturedMesh"
    trace = "GoldenSnapshotShaderTraceTests.Golden3D_TexturedMeshUsesOnlyBundledShaders"
    objective_c = "MetalTwoUniformBufferGpuTests.TheSplitStageProgramNowAgreesWithTheCount_BecauseTheIndexIsAuthored"
    live = "MetalTwoUniformBufferGpuTests.TheVertexStageReadsBothOfItsUniformBuffers"
    temporal = ("TemporalFollowLinesGpuTests."
                "A_still_line_keeps_its_energy_beside_a_box_the_orthographic_camera_follows")

    def replay(self, scope, cases, *, sink=True, case_devices=True, case_tier="Validation", case_type="CppMetalDevice",
               case_sink=True, device_free=False):
        proof = {"provider": "CppMetalProvider", "device": "CppMetalDevice", "adapter": "Apple GPU",
                 "deviceClass": "MTLDebugDevice", "validationClass": "Validation", "fault": None,
                 "apiValidationRequested": True, "shaderValidationRequested": False, "captureRequested": False,
                 "validationSink": sink}
        with tempfile.TemporaryDirectory() as root:
            results = Path(root)
            observations = results / "observations"
            observations.mkdir()
            discovery = results / "cases.jsonl"
            (results / "suite-output.log").write_text("")
            for kind in ("device", "host"):
                (observations / f"{self.assembly}-12.{kind}.json").write_text(json.dumps(proof))
            trx = ET.Element(TRX + "TestRun")
            records = []
            for number, (method, suffix) in enumerate(cases):
                class_name, name = method.rsplit(".", 1)
                class_name = f"KhaozEngine.Tests.Gpu.{class_name}"
                identity = f"{class_name}.{name}"
                case = identity + suffix
                case_id = str(number)
                records.append([self.assembly, identity, case, case_id])
                unit = ET.SubElement(trx, TRX + "UnitTest", id=case_id)
                ET.SubElement(unit, TRX + "TestMethod", className=class_name, name=name,
                              codeBase=str(results / f"{self.assembly}.dll"))
                result = ET.SubElement(trx, TRX + "UnitTestResult", testId=case_id, testName=case,
                                       executionId=f"execution-{number}", outcome="Passed")
                output = ET.SubElement(result, TRX + "Output")
                marker = {"sink": case_sink, "devices": [{**proof, "validationClass": case_tier, "device": case_type}]
                          if case_devices and not device_free else []}
                ET.SubElement(output, TRX + "StdOut").text = (
                    "KE_METAL_TEST_HOST 12\n"
                    f"KE_METAL_CASE_EVIDENCE {json.dumps(marker)}\n")
            discovery.write_text("".join(json.dumps(row) + "\n" for row in records))
            ET.ElementTree(trx).write(results / "cases.trx")
            return receipt("candidate", observations, results, discovery, "push", scope, None)

    def test_control_only_shader_fixture_is_outside_candidate_receipts(self):
        self.assertIn("CONTROL_ONLY_CASE_ON_CANDIDATE", self.replay("focused", [(self.objective_c, "")])["problems"])

    def test_live_oracle_requires_its_actual_case_device(self):
        self.assertIn("METAL_CASE_DEVICE_UNPROVEN",
                      self.replay("focused", [(self.live, "")], case_devices=False)["problems"])

    def test_trial_device_cannot_certify_the_case_validation_tier(self):
        self.assertIn("METAL_CASE_TIER_MISMATCH",
                      self.replay("focused", [(self.live, "")], case_tier="Driver")["problems"])

    def test_candidate_cannot_use_a_control_device(self):
        self.assertIn("PROVIDER_SUBSTITUTION",
                      self.replay("focused", [(self.live, "")], case_type="MetalGpuDevice")["problems"])

    def test_validation_sink_must_reach_the_host_and_case(self):
        for options in ({"sink": False}, {"case_sink": False}):
            with self.subTest(options=options):
                self.assertIn("METAL_VALIDATION_SINK_UNPROVEN",
                              self.replay("focused", [(self.live, "")], **options)["problems"])

    def test_dropping_a_required_theory_row_from_both_censuses_fails(self):
        both = [(self.temporal, "(detail: Display)"), (self.temporal, "(detail: Fine)")]
        replay = self.replay("render-1", both)
        self.assertEqual([], replay["problems"])
        missing = self.replay("render-1", both[:1])
        self.assertFalse(any(missing["census"].values()))
        self.assertIn("REQUIRED_METAL_ORACLE_MISSING", missing["problems"])

    def test_dropping_the_candidate_buffer_refusal_row_fails_the_receipt(self):
        method = "MetalCandidateRefusalTests.UnimplementedOperationReportsItsFamilyAndCommand"
        cases = [(method, f'(command: "{command}", reason: {reason})') for command, reason in (
            ("CreateCommandList", "RecordingNotImplemented"), ("WaitForIdle", "RecordingNotImplemented"),
            ("CreateBuffer", "BufferTransferNotImplemented"), ("Unmap", "TextureTransferNotImplemented"),
            ("CreateTexture", "GraphicsResourcesNotImplemented"), ("CreateShadersFromSpirv", "GraphicsShaderNotImplemented"),
            ("CreateComputeShaderFromSpirv", "ComputeNotImplemented"), ("ResizeSwapchain", "PresentationNotImplemented"))]
        self.assertEqual([], self.replay("focused", cases)["problems"])
        without_buffer = [case for case in cases if '"CreateBuffer"' not in case[1]]
        missing = self.replay("focused", without_buffer)
        self.assertFalse(any(missing["census"].values()))
        self.assertIn("REQUIRED_METAL_ORACLE_MISSING", missing["problems"])

    def test_checker_requires_the_bundled_shader_trace(self):
        self.assertNotIn("REQUIRED_METAL_ORACLE_MISSING",
                         self.replay("checker", [(self.golden, ""), (self.trace, "")])["problems"])
        self.assertIn("REQUIRED_METAL_ORACLE_MISSING",
                      self.replay("checker", [(self.golden, "")])["problems"])

    def test_receipt_distinguishes_explicit_device_free_cases(self):
        case = ("MetalSuiteSelectionTests.TestProcessCannotSelectBothProviders", "")
        result = self.replay("focused", [case], device_free=True)
        self.assertEqual([], result["problems"])
        self.assertEqual(["KhaozEngine.Tests.Gpu." + case[0]], [row["method"] for row in result["device_free_cases"]])

    def test_eligible_uniform_buffer_methods_are_listed_exactly(self):
        selection = candidate_filter("Category!=Diagnostic")
        self.assertIn("FullyQualifiedName=KhaozEngine.Tests.Gpu." + self.live, selection)
        self.assertNotIn("FullyQualifiedName~KhaozEngine.Tests.Gpu.MetalTwoUniformBufferGpuTests.", selection)


class MatrixTests(unittest.TestCase):
    def test_github_dispatch_keeps_provider_runs_separate(self):
        plan = Path(__file__).resolve().parents[1] / "gpu-test-shards.py"
        metal = {"os": "macos-26", "backend": "metal-native", "runner": "macos-26", "fullSuite": "always"}
        vulkan = {"os": "ubuntu-latest", "backend": "vulkan-native", "runner": "ubuntu-latest",
                  "fullSuite": "scheduled"}
        for event, mode, providers in (
                ("push", "both", {"control"}), ("workflow_dispatch", "control", {"control"}),
                ("workflow_dispatch", "candidate", {"candidate"}), ("workflow_dispatch", "both", {"control", "candidate"})):
            with self.subTest(event=event, mode=mode):
                env = {**os.environ, "METAL_IMPLEMENTATION": mode, "VULKAN_IMPLEMENTATION": "control",
                       "BAKE": "false", "RENDER_FILTER": "", "WANT": "metal-native", "EVENT": event}
                result = subprocess.run([sys.executable, "-B", plan, "expand"], text=True, capture_output=True,
                                        input=json.dumps([metal, vulkan]), env=env, check=True)
                outputs = dict(line.split("=", 1) for line in result.stdout.splitlines())
                rows = json.loads(outputs["matrix"])["include"]
                metal_rows = [row for row in rows if row["backend"] == "metal-native"]
                self.assertEqual(providers, {row["provider"] for row in metal_rows})
                self.assertFalse(any(row["metalEvidence"] for row in rows if row["backend"] == "vulkan-native"))
                self.assertEqual("true" if "candidate" in providers else "false", outputs["metal_candidate"])
                self.assertEqual("false", outputs["candidate"])
                self.assertFalse(any(row["provider"] == "candidate" and row["shard"] == "projects-1"
                                     for row in metal_rows))
                if event == "workflow_dispatch" and "control" in providers:
                    self.assertTrue(any(row["provider"] == "control" and row["shard"] == "projects-1"
                                        for row in metal_rows))


if __name__ == "__main__":
    unittest.main()

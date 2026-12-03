"""Qualified Metal evidence rejects substituted native images and keeps refusals red."""
import json
import os
import subprocess
import sys
from pathlib import Path
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from gpu_suite_stage import check_loaded
from metal_suite_receipt import candidate_failures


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

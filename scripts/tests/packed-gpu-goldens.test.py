"""Verify the packed Vulkan golden job's inputs, loaded identities and verdict."""

from argparse import Namespace
from collections import Counter
from glob import glob
from pathlib import Path
import runpy
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch
import xml.etree.ElementTree as ET

SCRIPTS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SCRIPTS))
from packed_gpu_assets import CellRefusal, read_feed, sha256
from packed_gpu_golden_build import FIXTURES, PROJECTS, check_compile_references, copy_inputs, write_json
from packed_gpu_golden_evidence import EVIDENCE, compare, identity, require_feed_stage, stage_inputs, verified_inputs

CELL_FIXTURES = runpy.run_path(str(Path(__file__).with_name("packed-gpu-cell.test.py")))
RUNNER = runpy.run_path(str(SCRIPTS / "run-packed-gpu-goldens.py"))


class PackedGoldenTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name).resolve()

    def test_the_staged_tree_holds_every_file_its_projects_compile_or_copy(self):
        copy_inputs(self.root)
        missing = []
        for name, path in PROJECTS.items():
            project = self.root / path
            for entry in ET.parse(project).getroot().findall("ItemGroup/*"):
                compile_item = entry.tag == "Compile"
                copy_mode = entry.get("CopyToOutputDirectory") or entry.findtext("CopyToOutputDirectory")
                if not compile_item and copy_mode not in {"Always", "PreserveNewest", "IfDifferent"}:
                    continue
                for include in (entry.get("Include") or entry.get("Update") or "").split(";"):
                    if not include or any(marker in include for marker in ("$(", "@(", "%(")):
                        continue
                    source = project.parent / include
                    if compile_item:
                        present = bool(glob(str(source)))
                    elif "*" in include or "?" in include:
                        continue
                    else:
                        present = source.is_file()
                    if not present:
                        missing.append((name, include))
        self.assertEqual([], missing)

    def test_windows_golden_job_refuses_substituted_package_archive(self):
        fixture = CELL_FIXTURES["PackedCellTests"]()
        fixture.setUp()
        self.addCleanup(fixture.doCleanups)
        feed, _, _, manifest = fixture.package_fixture()
        _, packages, _ = read_feed(feed, manifest, "win-x64")
        package = packages["khaozengine.gpu.vulkan"]
        archive = feed / package["archive"]
        args = Namespace(feed=feed, feed_sha256=sha256(manifest), work=self.root / "control",
                         fixtures=self.root, rid="win-x64", command="build")
        with patch.dict(RUNNER["prepare"].__globals__, build=lambda *params: params[3]):
            self.assertIn(package["id"].casefold(), RUNNER["prepare"](args, "dotnet"))
            args.work = self.root / "refusal"
            fixture.replace_member(archive, "lib/net10.0/KhaozEngine.Gpu.Vulkan.dll", b"unqualified assembly")
            with self.assertRaises(CellRefusal) as caught:
                RUNNER["prepare"](args, "dotnet")
        self.assertEqual("PACKAGE_HASH", caught.exception.reason)
        self.assertEqual(str(archive), caught.exception.identifiers["path"])
        self.assertFalse(args.work.exists())

    def test_windows_golden_job_refuses_changed_frozen_grid(self):
        render, reference = self.root / "committed", self.root / "reference"
        (render / "goldens").mkdir(parents=True)
        (reference / "grids").mkdir(parents=True)
        grid = "scene.vulkan-native.txt"
        (render / "goldens" / grid).write_text("0 0 0\n")
        scratch = reference / "grids" / grid
        scratch.write_text("0 0 0\n")
        profile = {"driver": "sha256"}
        profile_path = self.root / "profile.json"
        write_json(profile_path, profile)
        suite = self.root / "suite.json"
        bake = {"provider": "control", "validation_mode": "strict", "tree": "tree", "profile": profile,
                "outcomes": {"Passed": 1}, "problems": [],
                "devices": [{"device": {"Adapter": "llvmpipe"},
                             "driver": {"driver_id": 13, "driver_version": 1, "api_version": 2},
                             "instances": [{"layer_spec": 3, "layer_version": 4}]}]}
        write_json(suite, bake)
        stage = self.root / "stage.json"
        write_json(stage, {})
        for name in FIXTURES:
            write_json(self.root / name, {})
        inputs = self.root / "inputs"
        with patch.dict(EVIDENCE["verify_reference"].__globals__, RENDER=render), patch(
            "subprocess.check_output", return_value="tree\n"
        ):
            EVIDENCE["freeze"](reference, suite)
            stage_inputs(self.root, suite, reference, stage, inputs)
            args = (inputs, sha256(inputs / "inputs.json"), reference, profile_path,
                    sha256(reference / "reference.json"), sha256(suite))
            self.assertEqual(bake, verified_inputs(*args)[1])
            scratch.write_text("1 0 0\n")
            with self.assertRaises(ValueError):
                verified_inputs(*args)

    def test_package_feed_and_s9_reference_require_the_same_attempt(self):
        producer = {"repository": "APKiwiOrg/KhaozEngine", "workflow": "product-ci.yml",
                    "run": 123, "attempt": 2, "branch": "fixture"}
        source = {"commit": "commit", "tree": "tree", "native_inputs": "native-tree"}
        manifest = {"producer": producer, "source": source, "abi": 29}
        stage = {"producer": dict(producer), "consumer_source": source, "producer_source": source,
                 "rid": "win-x64", "abi": 29, "sha256": "image"}
        require_feed_stage(manifest, stage, "image", "win-x64")
        stage["producer"]["attempt"] += 1
        with self.assertRaises(CellRefusal) as caught:
            require_feed_stage(manifest, stage, "image", "win-x64")
        self.assertEqual("FEED_STAGE_IDENTITY", caught.exception.reason)

    def test_testhost_refuses_source_dll_even_with_the_package_digest(self):
        name = "KhaozEngine.Render3D"
        installed = str(self.root / "consumer" / f"{name}.dll")
        image = str(self.root / "consumer" / "khaoz_native.dll")
        expected = {"Assemblies": {name: {"Path": installed, "Sha256": "package"}},
                    "Native": {"Path": image, "Sha256": "native", "Rid": "win-x64", "Abi": 29}}
        loaded = {"Assemblies": {name: {"Path": installed, "Sha256": "package"}},
                  "Native": {"Path": image, "Sha256": "native", "RuntimeIdentifier": "win-x64",
                             "ActualAbi": 29, "ExpectedAbi": 29}}
        receipt = self.root / "identity-41.json"
        write_json(receipt, loaded)
        self.assertEqual(["41"], identity(self.root, expected, {"41"}))
        loaded["Assemblies"][name]["Path"] = str(self.root / "source" / f"{name}.dll")
        write_json(receipt, loaded)
        with self.assertRaises(CellRefusal) as caught:
            identity(self.root, expected, {"41"})
        self.assertEqual("MANAGED_LOAD_IDENTITY", caught.exception.reason)
        self.assertEqual(name, caught.exception.identifiers["assembly"])

    def compile_references(self):
        name = "KhaozEngine.Gpu.dll"
        package = "KhaozEngine.Gpu/25.0.0"
        member = f"lib/net10.0/{name}"
        cache = self.root / "cache" / member
        project = self.root / "Tests.csproj"
        references = self.root / "obj/Release/net10.0/packed-references.txt"
        references.parent.mkdir(parents=True)
        cache.parent.mkdir(parents=True)
        cache.write_bytes(b"qualified reference assembly")
        references.write_text(str(cache) + "\n")
        compiler = references.with_name("packed-compiler-references.txt")
        compiler.write_text(f"{cache}|{sha256(cache)}\n")
        assets = {"targets": {"net10.0": {package: {"compile": {member: {}}}}}}
        resolved = {package: {member: {"path": str(cache), "sha256": sha256(cache)}}}
        return cache, references, compiler, (project, assets, resolved)

    def test_compile_reference_cannot_resolve_to_a_source_output(self):
        cache, references, _, arguments = self.compile_references()
        self.assertEqual([str(cache)], check_compile_references(*arguments)["implementations"])
        source = self.root / "source" / cache.name
        references.write_text(str(source) + "\n")
        with self.assertRaises(CellRefusal) as caught:
            check_compile_references(*arguments)
        self.assertEqual("COMPILE_REFERENCE_ORIGIN", caught.exception.reason)
        self.assertEqual("implementation", caught.exception.identifiers["stage"])
        self.assertEqual([str(source)], caught.exception.identifiers["unexpected"])

    def test_compiler_hash_must_match_the_authenticated_reference_bytes(self):
        cache, _, compiler, arguments = self.compile_references()
        self.assertEqual({str(cache): sha256(cache)}, check_compile_references(*arguments)["compiler"])
        source = self.root / cache.name
        source.write_bytes(b"substituted reference assembly")
        compiler.write_text(f"{cache}|{sha256(source)}\n")
        with self.assertRaises(CellRefusal) as caught:
            check_compile_references(*arguments)
        self.assertEqual("COMPILE_REFERENCE_HASH", caught.exception.reason)
        self.assertEqual(str(cache), caught.exception.identifiers["path"])
        self.assertEqual(sha256(source), caught.exception.identifiers["actual"])

    def test_both_packed_vulkan_providers_draw_with_the_managed_renderer(self):
        launch = self.root / "results"
        for provider in ("control", "candidate"):
            (launch / provider).mkdir(parents=True)
        args = Namespace(work=self.root, results=launch, fixtures=self.root, reference=self.root,
                         inputs_sha256="inputs", reference_sha256="reference", suite_sha256="suite", feed_sha256="feed")

        def tool(name, *params, **options):
            return SimpleNamespace(stdout="FullyQualifiedName~.Golden.", returncode=0)

        seen = {}

        def test_process(dotnet, work, expected, selection, output, environment, discover=False):
            if not discover:
                seen[environment["KE_VULKAN_TEST_PROVIDER"]] = environment.get("KE_RENDERER")
            return 0

        with patch.dict(RUNNER["windows"].__globals__, {
            "dotnet_path": lambda: Path("dotnet"),
            "verified_inputs": lambda *args: ({}, {}),
            "prepare": lambda *args: {"Native": {"Path": "library"}},
            "tool": tool,
            "packed_verdict": lambda *args: {"goldens": {}, "differential": {}},
            "test_process": test_process,
        }):
            RUNNER["windows"](args)
        self.assertEqual({"control": "managed", "candidate": "managed"}, seen)

    def test_matched_nonrequired_failure_is_reported_but_required_failure_refuses(self):
        required = ("Render.Tests", "Golden.Required", "Golden.Required", "required")
        other = ("Render.Tests", "Golden.Other", "Golden.Other", "other")
        discovery = Counter((required, other))
        roster = {"positive": [required[:2]], "required": {}, "required_theory_rows": {}, "skips": []}
        passed = {"case": required, "outcome": "Passed"}
        failure = {"case": other, "outcome": "Failed", "signature": [{"type": "Xunit.Sdk.FailException"}],
                   "message": "golden 'scene' regressed: cell (3,4) differs"}
        suite = {"outcomes": {"Passed": 1, "Failed": 1}, "case_outcomes": [passed, failure]}
        proof = compare(suite, suite, suite, discovery, roster, {"Golden"})
        self.assertEqual("passed", proof["goldens"]["verdict"])
        self.assertEqual([failure], proof["differential"]["source_vs_packed_candidate"]["matched_failures"])

        roster["positive"].append(other[:2])
        with self.assertRaises(CellRefusal) as caught:
            compare(suite, suite, suite, discovery, roster, {"Golden"})
        self.assertEqual("REQUIRED_GOLDEN_FAILURE", caught.exception.reason)
        self.assertEqual([other], caught.exception.identifiers["cases"])


if __name__ == "__main__":
    unittest.main()

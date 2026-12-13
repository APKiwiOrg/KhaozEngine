"""Exercise packed cell isolation and decisions with owned restore and receipt fixtures."""

from copy import deepcopy
import json
from pathlib import Path
import sys
import tempfile
import unittest
from xml.etree import ElementTree as ET
from zipfile import ZipFile

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from packed_gpu_assets import (CellRefusal, DIRECT_PACKAGES, PUBLIC_SOURCE, check_restore_origin, hash_assets,
                               check_package_source, sha256, write_restore_config)
from packed_gpu_receipt import check_features, check_native_publish, missing_witness, substituted_image, wrong_provider

RID = "osx-arm64"
VERSION = "25.0.0"


class PackedCellTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name).resolve()

    def test_engine_source_mapping_has_one_qualified_source(self):
        feed = self.root / "qualified"
        config = self.root / "NuGet.Config"
        write_restore_config(config, feed)
        root = ET.parse(config).getroot()
        sources = {element.attrib["key"]: element.attrib["value"] for element in root.findall("packageSources/add")}
        rules = {element.attrib["key"]: {package.attrib["pattern"] for package in element}
                 for element in root.findall("packageSourceMapping/packageSource")}
        self.assertEqual({"qualified": str(feed), "public": PUBLIC_SOURCE}, sources)
        self.assertEqual({"qualified": {"KhaozEngine.*"}, "public": {"*"}}, rules)
        self.assertIsNotNone(root.find("packageSources/clear"))
        self.assertIsNotNone(root.find("fallbackPackageFolders/clear"))

    def test_extra_restore_source_rejected(self):
        project = self.root / "consumer/Smoke.csproj"
        cache = self.root / "cache"
        config = self.root / "NuGet.Config"
        feed = self.root / "qualified"
        restore = {
            "packagesPath": str(cache), "sources": {str(feed): {}, PUBLIC_SOURCE: {}},
            "configFilePaths": [str(config)], "projectPath": str(project), "outputPath": str(project.parent / "obj"),
            "frameworks": {"net10.0": {"projectReferences": {}}},
        }
        assets = {"packageFolders": {str(cache): {}}, "project": {"restore": restore, "frameworks": {
            "net10.0": {"dependencies": {name: {"target": "Package", "version": f"[{VERSION}, {VERSION}]"}
                                        for name in DIRECT_PACKAGES}},
        }}}
        check_restore_origin(assets, project, cache, config, feed, VERSION)
        unqualified = str(self.root / "substitute")
        restore["sources"][unqualified] = {}
        with self.assertRaises(CellRefusal) as failure:
            check_restore_origin(assets, project, cache, config, feed, VERSION)
        self.assertEqual("RESTORE_SOURCE", failure.exception.reason)
        self.assertIn(unqualified, failure.exception.identifiers["sources"])

    def test_engine_package_from_public_source_rejected(self):
        feed = self.root / "qualified"
        package = "KhaozEngine.Gpu/25.0.0"
        metadata = self.root / ".nupkg.metadata"
        metadata.write_text(json.dumps({"source": str(feed)}), encoding="utf-8")
        check_package_source(self.root, feed, True, package)
        metadata.write_text(json.dumps({"source": PUBLIC_SOURCE}), encoding="utf-8")
        with self.assertRaises(CellRefusal) as failure:
            check_package_source(self.root, feed, True, package)
        self.assertEqual("PACKAGE_SOURCE", failure.exception.reason)
        self.assertEqual(package, failure.exception.identifiers["package"])

    def test_restored_runtime_asset_must_match_authenticated_archive_member(self):
        key = f"KhaozEngine.Gpu/{VERSION}"
        member = "lib/net10.0/KhaozEngine.Gpu.dll"
        cache_asset = self.root / member
        cache_asset.parent.mkdir(parents=True)
        cache_asset.write_bytes(b"engine from the qualified archive")
        archive = self.root / "qualified.nupkg"
        with ZipFile(archive, "w") as package:
            package.write(cache_asset, member)
        selected = {key: {"runtime": {member: {}}}}
        assets = {"libraries": {key: {"files": [member]}}, "targets": {f"net10.0/{RID}": selected}}
        good = hash_assets(assets, selected, key, self.root, archive)
        self.assertEqual(sha256(cache_asset), good[member]["sha256"])
        cache_asset.write_bytes(b"same package and path, different assembly")
        with self.assertRaises(CellRefusal) as failure:
            hash_assets(assets, selected, key, self.root, archive)
        self.assertEqual("ASSET_HASH", failure.exception.reason)
        self.assertEqual(str(cache_asset), failure.exception.identifiers["path"])

    def test_substituted_image_must_record_a_manifest_hash_mismatch(self):
        publish = self.root / "publish"
        publish.mkdir()
        image = publish / "libkhaoz_native.dylib"
        image.write_bytes(b"qualified dylib fixture")
        expected = sha256(image)
        self.assertEqual(image, check_native_publish(publish, RID, expected))
        negative = self.root / "different"
        receipt = substituted_image(publish, negative, RID, expected)
        self.assertEqual("NATIVE_HASH", receipt["reason"])
        self.assertEqual(expected, receipt["identifiers"]["expected"])
        self.assertEqual(sha256(negative / image.name), receipt["identifiers"]["actual"])
        self.assertEqual(expected, sha256(image))

    def test_missing_compute_witness_must_record_the_feature(self):
        started = {"adapter": {"nativeBackend": "MetalNative", "name": "Metal fixture", "completionFences": True,
                               "compute": True, "timestamps": True, "nativeFormatMasks": {"colorAttachments": 1},
                               "maxColorAttachments": 8},
                   "validation": {"apiRequested": True, "apiArmed": True, "errorCount": None, "deviceClass": "MTLDebugDevice"}}
        report = {"packed": {"gpu": {
            "metalAppleFamily": 7,
            "unsupported": None,
            "draw": {"program": "scaledCopy", "completed": True, "pixels": 16, "rgba8": [0, 255, 0, 255]},
            "compute": {"program": "packed-compute", "completed": True, "value": 17},
        }}}

        def check(receipt):
            check_features(started, receipt["packed"]["gpu"], RID, True)

        check(report)
        original = deepcopy(report)
        denial = missing_witness(report, check)
        self.assertEqual({"reason": "FEATURE_WITNESS", "identifiers": {"feature": "compute", "actual": None}}, denial)
        self.assertEqual(original, report)

    def test_wrong_provider_negative_requires_the_actual_stock_provider_and_refusal_exit(self):
        wrong = {"reason": "WrongProvider", "pin": "metal-native",
                 "expectedProvider": "KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalProvider",
                 "actualProvider": "KhaozEngine.Gpu.Metal.Internal.MetalBackendProvider"}
        self.assertEqual(wrong, wrong_provider(wrong, 2, RID))
        with self.assertRaises(CellRefusal) as failure:
            wrong_provider(wrong, 0, RID)
        self.assertEqual("NEGATIVE_RESULT", failure.exception.reason)
        self.assertEqual(0, failure.exception.identifiers["exit"])


if __name__ == "__main__":
    unittest.main()

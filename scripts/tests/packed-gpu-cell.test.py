"""Exercise packed cell isolation and decisions with owned restore and receipt fixtures."""

from copy import deepcopy
import importlib
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
from xml.etree import ElementTree as ET
from zipfile import ZipFile

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from packed_gpu_assets import (CellRefusal, DIRECT_PACKAGES, LIBRARIES, NATIVE, NOTICE_FILE, PUBLIC_SOURCE,
                               check_package_source, check_restore_origin, hash_assets, read_feed,
                               resolve_assets, sha256, write_restore_config)
from packed_gpu_receipt import (check_features, check_native_publish, check_windows_loader, missing_witness,
                                substituted_image, validation_requested, wrong_provider)
from packed_gpu_workspace import find_sdk, sdk_environment, sdk_run, workspace

CELL = importlib.import_module("run-packed-gpu-cell")
RID = "osx-arm64"
VERSION = "25.0.0"


class PackedCellTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name).resolve()

    def test_a_window_cell_compiles_the_same_shared_sources_as_the_repository(self):
        project, _ = CELL.prepare_project(self.root, self.root / "feed", "10.0.100", True)
        copied, repository = (element.attrib["Include"].split(";") for element in ET.parse(project).iter("Compile")
                              if "window-system" in element.attrib["Include"])
        copies = [path for pattern in copied for path in project.parent.glob(pattern)]
        originals = [(CELL.SMOKE / "startup" / source).resolve(strict=True) for source in repository]
        self.assertEqual({path.name: path.read_bytes() for path in originals}, {path.name: path.read_bytes() for path in copies})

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

    def test_sdk_library_packs_do_not_extend_the_configured_restore_sources(self):
        feed, _, _, _ = self.package_fixture()
        work = self.root / "isolated"
        workspace(work, feed)
        packs = work / "library-packs"
        packs.mkdir()
        shutil.copyfile(feed / f"{NATIVE}.{VERSION}.nupkg", packs / f"{NATIVE}.{VERSION}.nupkg")
        sdk = find_sdk("dotnet", None, work)
        (work / "global.json").write_text(json.dumps({"sdk": {"version": sdk, "rollForward": "disable"}}))
        project = work / "Smoke.csproj"
        references = "".join(f'<PackageReference Include="{name}" Version="[{VERSION}]" />'
                             for name in DIRECT_PACKAGES)
        project.write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework>'
                           '<NuGetAudit>false</NuGetAudit></PropertyGroup><ItemGroup>' + references + '</ItemGroup></Project>')
        config, cache = work / "NuGet.Config", work / "cache"
        write_restore_config(config, feed)
        args = ["restore", project, "--configfile", config, "--packages", cache, "--force",
                f"-p:_WorkloadLibraryPacksFolder={packs}"]
        assets = work / "obj/project.assets.json"
        subprocess.run(["dotnet", *args], cwd=work, env=sdk_environment(work), check=True)
        with self.assertRaises(CellRefusal) as failure:
            check_restore_origin(json.loads(assets.read_text()), project, cache, config, feed, VERSION)
        self.assertEqual("RESTORE_SOURCE", failure.exception.reason)
        self.assertIn(str(packs), failure.exception.identifiers["sources"])

        sdk_run("dotnet", args, project, work, "restore")
        check_restore_origin(json.loads(assets.read_text()), project, cache, config, feed, VERSION)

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

    def package_fixture(self):
        feed, cache = self.root / "feed", self.root / "cache"
        feed.mkdir()
        packages, libraries, target = [], {}, {}
        for identifier in DIRECT_PACKAGES:
            key = f"{identifier}/{VERSION}"
            relative = key.lower()
            archive_name = f"{identifier}.{VERSION}.nupkg"
            member = f"lib/net10.0/{identifier}.dll"
            nuspec = (f"<package><metadata><id>{identifier}</id><version>{VERSION}</version>"
                      "<authors>Fixture</authors><description>Cell fixture</description></metadata></package>")
            contents = {member: b"qualified assembly", f"{identifier}.nuspec": nuspec.encode("utf-8")}
            if identifier == NATIVE:
                contents[NOTICE_FILE] = b"qualified notices"
            archive = feed / archive_name
            self.write_package(archive, contents)
            folder = cache / relative
            folder.mkdir(parents=True)
            shutil.copyfile(archive, folder / archive_name.lower())
            with ZipFile(archive) as package:
                package.extractall(folder)
            (folder / ".nupkg.metadata").write_text(json.dumps({"source": str(feed)}), encoding="utf-8")
            packages.append({"id": identifier, "version": VERSION, "archive": archive_name, "sha256": sha256(archive)})
            libraries[key] = {"type": "package", "path": relative, "files": list(contents)}
            target[key] = {"runtime": {member: {}}}
        assets = {"libraries": libraries, "targets": {f"net10.0/{RID}": target}}
        inventory = feed / "inventory.json"
        source = {"commit": "a" * 40}
        inventory.write_text(json.dumps({rid: {"abi": 29, "source": source, "domains": ["gpu"],
                                               "library": {"sha256": "b" * 64}} for rid in LIBRARIES}), encoding="utf-8")
        manifest = feed / "manifest.json"
        manifest.write_text(json.dumps({"schema": 2, "source": source, "version": VERSION, "abi": 29,
                                        "inventory_sha256": sha256(inventory), "packages": packages}), encoding="utf-8")
        return feed, cache, assets, manifest

    @staticmethod
    def write_package(path, contents):
        with ZipFile(path, "w") as archive:
            for member, value in contents.items():
                archive.writestr(member, value)

    def replace_member(self, path, member, payload):
        with ZipFile(path) as archive:
            contents = {name: archive.read(name) for name in archive.namelist()}
        contents[member] = payload
        self.write_package(path, contents)

    def test_feed_archive_must_match_manifest_digest(self):
        feed, _, _, manifest = self.package_fixture()
        _, packages, _ = read_feed(feed, manifest, RID)
        record = packages["khaozengine.gpu.metal"]
        archive = feed / record["archive"]
        self.replace_member(archive, "lib/net10.0/KhaozEngine.Gpu.Metal.dll", b"substituted assembly")
        with self.assertRaises(CellRefusal) as failure:
            read_feed(feed, manifest, RID)
        self.assertEqual("PACKAGE_HASH", failure.exception.reason)
        self.assertEqual({"path": str(archive), "expected": record["sha256"], "actual": sha256(archive)},
                         failure.exception.identifiers)

    def test_consistent_cache_archive_and_member_must_match_manifest_digest(self):
        feed, cache, assets, manifest = self.package_fixture()
        _, packages, _ = read_feed(feed, manifest, RID)
        resolve_assets(assets, cache, feed, packages, VERSION, RID)
        record = packages["khaozengine.gpu.metal"]
        folder = cache / "khaozengine.gpu.metal" / VERSION
        archive = folder / record["archive"].lower()
        member = "lib/net10.0/KhaozEngine.Gpu.Metal.dll"
        payload = b"substituted archive and internally consistent assembly"
        self.replace_member(archive, member, payload)
        (folder / member).write_bytes(payload)
        with self.assertRaises(CellRefusal) as failure:
            resolve_assets(assets, cache, feed, packages, VERSION, RID)
        self.assertEqual("PACKAGE_HASH", failure.exception.reason)
        self.assertEqual({"path": str(archive), "expected": record["sha256"], "actual": sha256(archive)},
                         failure.exception.identifiers)

    def test_cached_notices_must_match_the_native_archive_member(self):
        feed, cache, assets, manifest = self.package_fixture()
        _, packages, _ = read_feed(feed, manifest, RID)
        resolved = resolve_assets(assets, cache, feed, packages, VERSION, RID)
        path = cache / NATIVE.lower() / VERSION / NOTICE_FILE
        expected = sha256(path)
        for value, reason in ((b"edited cached notices", "ASSET_HASH"), (None, "ASSET_PATH")):
            with self.subTest(reason=reason):
                if value is None:
                    path.unlink()
                else:
                    path.write_bytes(value)
                with self.assertRaises(CellRefusal) as failure:
                    resolve_assets(assets, cache, feed, packages, VERSION, RID)
                self.assertEqual(reason, failure.exception.reason)
        self.assertEqual({"path": str(path), "sha256": expected, "publish": True},
                         resolved[f"{NATIVE}/{VERSION}"][NOTICE_FILE])

    def test_published_notices_must_match_the_member_beside_the_native_image(self):
        publish = self.root / "publish"
        image = publish / f"runtimes/{RID}/native/{LIBRARIES[RID]}"
        image.parent.mkdir(parents=True)
        image.write_bytes(b"qualified native image")
        notice = image.with_name(NOTICE_FILE)
        notice.write_bytes(b"qualified notices")
        expected = sha256(notice)
        self.assertEqual(image, check_native_publish(publish, RID, sha256(image), expected))
        for value, reason in ((b"edited published notices", "NOTICE_HASH"), (None, "ASSET_PATH")):
            with self.subTest(reason=reason):
                if value is None:
                    notice.unlink()
                else:
                    notice.write_bytes(value)
                with self.assertRaises(CellRefusal) as failure:
                    check_native_publish(publish, RID, sha256(image), expected)
                self.assertEqual(reason, failure.exception.reason)

    def test_vulkan_validation_aliases_follow_the_engine_modes(self):
        for value, requested in (("1", True), ("True", True), ("yes", True), ("on", True), (" strict ", True),
                                 ("SYNC", True), ("0", False), ("false", False), ("no", False), (" OFF ", False),
                                 ("", False), ("unknown", False)):
            with self.subTest(value=value):
                self.assertIs(requested, validation_requested("linux-arm64", {"KE_VULKAN_VALIDATION": value}))
        self.assertFalse(validation_requested("linux-arm64", {}))

    def test_windows_profile_checks_the_driver_when_validation_is_off(self):
        loader = self.root / "vulkan-1.dll"
        loader.write_bytes(b"pinned system loader")
        driver = self.root / "vulkan_lvp.dll"
        driver.write_bytes(b"pinned Vulkan driver")
        layer = self.root / "VkLayer_khronos_validation.dll"
        layer.write_bytes(b"pinned optional validation layer")
        profile = self.root / "profile.json"
        profile.write_text(json.dumps({"loader": sha256(loader), "driver": sha256(driver), "validation": sha256(layer)}),
                           encoding="utf-8")
        witness = {"loader": {"path": str(loader), "sha256": sha256(loader)},
                   "driver": {"path": str(driver), "sha256": sha256(driver)}, "validation": None}
        check_windows_loader(witness, self.root, str(profile), False)
        witness["driver"]["sha256"] = sha256(loader)
        with self.assertRaises(CellRefusal) as failure:
            check_windows_loader(witness, self.root, str(profile), False)
        self.assertEqual("VULKAN_PROFILE", failure.exception.reason)
        self.assertEqual("driver", failure.exception.identifiers["role"])

    def test_substituted_image_must_record_a_manifest_hash_mismatch(self):
        publish = self.root / "publish"
        publish.mkdir()
        image = publish / "libkhaoz_native.dylib"
        image.write_bytes(b"qualified dylib fixture")
        notices = image.with_name(NOTICE_FILE)
        notices.write_bytes(b"qualified notices")
        expected = sha256(image)
        notices_digest = sha256(notices)
        self.assertEqual(image, check_native_publish(publish, RID, expected, notices_digest))
        negative = self.root / "different"
        receipt = substituted_image(publish, negative, RID, expected, notices_digest)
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

    def test_wrong_provider_negative_requires_the_qualification_provider_and_refusal_exit(self):
        for rid, pin, api in ((RID, "metal-native", "Metal"), ("linux-arm64", "vulkan-native", "Vulkan")):
            with self.subTest(rid=rid):
                wrong = {"reason": "WrongProvider", "pin": pin,
                         "expectedProvider": f"KhaozEngine.Gpu.{api}.Internal.Cpp.Cpp{api}Provider",
                         "actualProvider": "KhaozEngine.Smoke.GpuStartup.PackedMismatchProvider"}
                self.assertEqual(wrong, wrong_provider(wrong, 2, rid))
                with self.assertRaises(CellRefusal) as failure:
                    wrong_provider(wrong, 0, rid)
                self.assertEqual("NEGATIVE_RESULT", failure.exception.reason)
                self.assertEqual(0, failure.exception.identifiers["exit"])
                for field, value in {"reason": "WrongBackend", "pin": "other-native",
                                     "expectedProvider": "OtherCandidate", "actualProvider": "OtherProvider"}.items():
                    with self.subTest(field=field):
                        with self.assertRaises(CellRefusal) as failure:
                            wrong_provider({**wrong, field: value}, 2, rid)
                        self.assertEqual("NEGATIVE_RESULT", failure.exception.reason)
                        self.assertEqual(2, failure.exception.identifiers["exit"])


if __name__ == "__main__":
    unittest.main()

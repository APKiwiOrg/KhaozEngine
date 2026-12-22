"""Measure a qualified Native archive and reconcile its headless publish inventories."""

import hashlib
from pathlib import Path, PurePosixPath
import platform
import re
import runpy
from xml.etree import ElementTree as ET
from zipfile import ZipFile
import zlib

from packed_gpu_assets import (CellRefusal, LIBRARIES, NATIVE, NOTICE_FILE, check_hash, contained_file,
                               read_feed, read_json, require, sha256)
from packed_gpu_receipt import APP, check_native_publish
from native_stage import inventory_files, read_inventory

CHECKER = runpy.run_path(str(Path(__file__).resolve().parents[1] / "native/scripts/check-native-package.py"))
MANAGED = "lib/net10.0/KhaozEngine.Native.dll"
XML = "lib/net10.0/KhaozEngine.Native.xml"
DLL = Path(MANAGED).name
MODES = ("jit", "aot")
NO_BASELINE = object()


def member(archive, name):
    info = archive.getinfo(name)
    with archive.open(info) as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest()
    return {"size": info.file_size, "compressed": info.compress_size, "method": info.compress_type, "sha256": digest}


def archive_cost(package, manifest):
    images = {f"runtimes/{rid}/native/{library}": rid for rid, library in LIBRARIES.items()}
    with ZipFile(package) as archive:
        try:
            names = CHECKER["package_entries"](archive)
            CHECKER["check_exact_assets"](package, names, MANAGED, images)
        except CHECKER["PackageRefusal"] as error:
            raise CellRefusal(error.reason.removeprefix("KHAOZ_PACKAGE_"), **error.identifiers) from error
        spec = CHECKER["package_metadata"](archive, names)
        require(spec.findtext("{*}id") == NATIVE and spec.findtext("{*}version") == manifest["version"]
                and spec.find("{*}repository").get("commit") == manifest["source"]["commit"],
                "PACKAGE_IDENTITY", archive=package.name)
        properties = next(name for name in names if name.endswith(".psmdcp"))
        writer = ET.fromstring(archive.read(properties)).findtext("{*}lastModifiedBy")
        require(bool(writer), "PACKAGE_WRITER", archive=package.name)
        entries = {name: member(archive, name) for name in names}
    size = package.stat().st_size
    costs = {"nupkg": size, "uncompressed": sum(item["size"] for item in entries.values()),
             "zip_overhead": size - sum(item["compressed"] for item in entries.values()),
             "managed_dll": entries[MANAGED]["size"], "xml": entries[XML]["size"],
             "notices": entries[NOTICE_FILE]["size"]}
    costs["metadata"] = sum(item["size"] for name, item in entries.items()
                            if name not in images and name not in (MANAGED, XML, NOTICE_FILE))
    return costs, writer, entries


def rid_cost(rid, stage, manifest, entries):
    require(stage["abi"] == manifest["abi"] and stage["source"] == manifest["source"]
            and stage["domains"] == manifest["domains"], "INVENTORY_IDENTITY", rid=rid)
    inventory_files(rid, stage)
    image = entries[f"runtimes/{rid}/native/{LIBRARIES[rid]}"]
    library = stage["library"]
    for field, reason in (("size", "NATIVE_SIZE"), ("sha256", "NATIVE_HASH")):
        require(image[field] == library[field], reason, rid=rid, expected=library[field], actual=image[field])
    for symbol in stage["symbols"]:
        require(type(symbol["size"]) is int and symbol["size"] > 0 and re.fullmatch("[0-9a-f]{64}", symbol["sha256"]),
                "SYMBOL_ASSET", rid=rid, path=symbol["path"])
    transport = manifest["producer"]["rid_artifacts"][rid]["bytes"]
    require(type(transport) is int and transport > 0, "STAGE_TRANSPORT", rid=rid)
    return {"native": image["size"], "compressed": image["compressed"],
            "managed_and_native": entries[MANAGED]["size"] + image["size"],
            "symbols": sum(item["size"] for item in stage["symbols"]), "stage_transport": transport}


def measure(feed, digest):
    path = feed / "manifest.json"
    check_hash(path, digest, "FEED_MANIFEST_HASH")
    manifest, packages, _ = read_feed(feed, path, "osx-arm64")
    package = packages[NATIVE.casefold()]
    producer = manifest["producer"]
    require(package["origin"] == "product-ci" and package["artifact_ids"] == [producer["package_archive"]["id"]]
            and package["sha256"] == manifest["package_comparisons"][NATIVE]["product_ci_sha256"]
            and (package["run"], package["attempt"]) == (producer["run"], producer["attempt"]),
            "PACKAGE_ORIGIN", archive=package["archive"])
    stage = read_inventory(feed)
    archive, writer, entries = archive_cost(feed / package["archive"], manifest)
    rids = {rid: rid_cost(rid, stage[rid], manifest, entries) for rid in LIBRARIES}
    tools = {"python": platform.python_version(), "zlib": zlib.ZLIB_RUNTIME_VERSION,
             "pack_sdk": producer["pack_sdk"], "package_writer": writer}
    return {"schema": 1, "manifest_sha256": digest, "inventory_sha256": manifest["inventory_sha256"],
            "source": manifest["source"], "producer": producer, "package": package, "tools": tools,
            "stage": stage, "entries": entries, "bytes": {"archive": archive, "rids": rids}}


def publish_pair(feed, digest, rid, cells):
    report = measure(feed, digest)
    manifest = read_json(feed / "manifest.json")
    modes = {}
    for mode in MODES:
        cell = cells / mode
        evidence = read_json(cell / "evidence/cell.json")
        require(evidence["rid"] == rid and evidence["mode"] == mode and evidence["exit"] == 0
                and "profile" not in evidence and read_json(cell / "evidence/feed.json") == manifest,
                "PUBLISH_CELL", rid=rid, mode=mode)
        publish = cell / "publish"
        check_native_publish(publish, rid, report["stage"][rid]["library"]["sha256"],
                             report["entries"][NOTICE_FILE]["sha256"])
        files = {}
        for path in publish.rglob("*"):
            require(not path.is_symlink(), "PUBLISH_PATH", path=str(path))
            if path.is_dir():
                continue
            name = path.relative_to(publish).as_posix()
            contained_file(publish, name)
            files[name] = {"size": path.stat().st_size, "sha256": sha256(path)}
        sdk = read_json(cell / "consumer/global.json")["sdk"]["version"]
        modes[mode] = {"sdk": sdk, "files": files}
    pair = {"schema": 1, "manifest_sha256": digest, "rid": rid, "modes": modes}
    publish_cost(report, rid, pair)
    return pair


def publish_cost(report, rid, pair):
    require(pair["schema"] == 1 and pair["rid"] == rid and pair["manifest_sha256"] == report["manifest_sha256"],
            "PUBLISH_PIN", rid=rid, actual=pair["manifest_sha256"])
    require(set(pair["modes"]) == set(MODES), "PUBLISH_MODES", rid=rid, actual=sorted(pair["modes"]))
    library = LIBRARIES[rid]
    costs = {}
    for mode, row in pair["modes"].items():
        files = row["files"]
        require(re.fullmatch(r"\d+\.\d+\.\d+", row["sdk"]), "PUBLISH_SDK", rid=rid, mode=mode)
        for name, item in files.items():
            path = PurePosixPath(name)
            require(name == path.as_posix() and not path.is_absolute() and ".." not in path.parts
                    and "\\" not in name and ":" not in name and type(item["size"]) is int and item["size"] >= 0
                    and re.fullmatch("[0-9a-f]{64}", item["sha256"]), "PUBLISH_FILE", rid=rid, mode=mode, path=name)
        app = APP + (".dll" if mode == "jit" else ".exe" if rid == "win-x64" else "")
        images = [name for name in files if PurePosixPath(name).name == library]
        member_path = f"runtimes/{rid}/native/{library}"
        require(app in files and images in ([library], [member_path]), "PUBLISH_LAYOUT", rid=rid, mode=mode)
        notice = str(PurePosixPath(images[0]).with_name(NOTICE_FILE))
        assets = {images[0]: member_path, notice: NOTICE_FILE}
        if mode == "jit":
            assets[DLL] = MANAGED
        else:
            require(DLL not in files, "AOT_MANAGED_DLL", rid=rid)
        for name, source in assets.items():
            expected = report["entries"][source]
            require(files.get(name) == {key: expected[key] for key in ("size", "sha256")},
                    "PUBLISH_ASSET", rid=rid, mode=mode, path=name)
        costs[mode] = {"native": files[images[0]]["size"], "notices": files[notice]["size"],
                       "managed_dll": files[DLL]["size"] if mode == "jit" else 0,
                       "attributable": sum(files[name]["size"] for name in assets),
                       "output": sum(item["size"] for item in files.values())}
    return costs


def difference(after, before):
    if type(after) is int:
        require(type(before) is int and before >= 0, "BASELINE_BYTES", actual=before)
        return after - before
    require(isinstance(before, dict) and after.keys() == before.keys(), "BASELINE_COVERAGE",
            expected=sorted(after), actual=sorted(before) if isinstance(before, dict) else None)
    return {name: difference(value, before[name]) for name, value in after.items()}


def collect(feed, digest, rows, *, local_rid=None, before=NO_BASELINE, new_package=False):
    report = measure(feed, digest)
    selected = [local_rid] if local_rid else sorted(LIBRARIES)
    expected = {f"{rid}.json" for rid in selected}
    actual = {path.name for path in rows.iterdir()}
    require(actual == expected, "PUBLISH_ROSTER", expected=sorted(expected), actual=sorted(actual))
    report["publishes"] = {}
    costs = report["bytes"]
    costs["publishes"] = {}
    for rid in selected:
        pair = read_json(contained_file(rows, f"{rid}.json"))
        costs["publishes"][rid] = publish_cost(report, rid, pair)
        report["publishes"][rid] = pair["modes"]
    report["comparison"] = comparison(report, before, new_package)
    return report


def comparison(report, before=NO_BASELINE, new_package=False):
    costs = report["bytes"]
    if before is not NO_BASELINE:
        require(isinstance(before, dict) and type(before.get("schema")) is int and before["schema"] == report["schema"]
                and isinstance(before.get("package"), dict) and before["package"].get("id") == NATIVE,
                "BASELINE_IDENTITY", schema=before.get("schema") if isinstance(before, dict) else None)
        for field, value in (("package.sha256", before["package"].get("sha256")),
                             ("manifest_sha256", before.get("manifest_sha256"))):
            require(isinstance(value, str) and re.fullmatch("[0-9a-f]{64}", value), "BASELINE_DIGEST", field=field)
        return {"kind": "replaced", "before_sha256": before["package"]["sha256"],
                "before_manifest_sha256": before["manifest_sha256"], "delta": difference(costs, before["bytes"])}
    if new_package:
        return {"kind": "new", "delta": {key: costs[key] for key in ("archive", "rids")}}
    return None

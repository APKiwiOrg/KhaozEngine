"""Qualified feed and restored asset checks for the packed GPU cells."""

import hashlib
import json
from pathlib import Path, PurePosixPath
import re
import sys
from xml.etree import ElementTree as ET
from zipfile import ZipFile

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "native/scripts"))
from native_notices import NOTICE_FILE
from native_stage import LIBRARIES, StageRefusal, read_inventory, require_fresh_objects, sha256

PUBLIC_SOURCE = "https://api.nuget.org/v3/index.json"
NATIVE = "KhaozEngine.Native"
DIRECT_PACKAGES = (NATIVE, "KhaozEngine.Gpu.Metal", "KhaozEngine.Gpu.Vulkan", "KhaozEngine.Windowing")
ASSET_GROUPS = ("compile", "runtime", "native", "resource", "runtimeTargets", "build", "buildTransitive", "contentFiles")


class CellRefusal(ValueError):
    def __init__(self, reason, **identifiers):
        super().__init__(reason)
        self.reason = reason
        self.identifiers = identifiers

    def record(self):
        return {"reason": self.reason, "identifiers": self.identifiers}


def require(condition, reason, **identifiers):
    if not condition:
        raise CellRefusal(reason, **identifiers)


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8"))


def contained_file(directory, relative):
    parts = PurePosixPath(relative)
    path = directory.joinpath(*parts.parts)
    require(not parts.is_absolute() and ".." not in parts.parts and ":" not in relative and "\\" not in relative
            and path.is_relative_to(directory) and path.resolve() == path and path.is_file(),
            "ASSET_PATH", root=str(directory), asset=relative)
    return path


def check_hash(path, expected, reason):
    actual = sha256(path)
    require(actual == expected, reason, path=str(path), expected=expected, actual=actual)
    return actual


def read_feed(feed, manifest_path, rid):
    require(manifest_path == feed / "manifest.json", "MANIFEST_PATH", path=str(manifest_path), feed=str(feed))
    manifest = read_json(contained_file(feed, "manifest.json"))
    version = manifest["version"]
    require(manifest["schema"] == 2 and re.fullmatch(r"\d+\.\d+\.\d+", version),
            "MANIFEST_SCHEMA", schema=manifest["schema"], version=version)
    check_hash(contained_file(feed, "inventory.json"), manifest["inventory_sha256"], "INVENTORY_HASH")
    inventory = read_inventory(feed)
    require(set(inventory) == set(LIBRARIES), "INVENTORY_RIDS", actual=sorted(inventory))
    try:
        require_fresh_objects(inventory)
    except StageRefusal as error:
        raise CellRefusal(error.reason.removeprefix("KHAOZ_STAGE_"), **error.identifiers) from error
    entry = inventory[rid]
    require(entry["abi"] == manifest["abi"] and entry["source"] == manifest["source"] and "gpu" in entry["domains"],
            "INVENTORY_IDENTITY", rid=rid)
    packages = {}
    for package in manifest["packages"]:
        identifier = package["id"]
        key = identifier.casefold()
        name = f"{identifier}.{version}.nupkg"
        require(key.startswith("khaozengine.") and package["version"] == version and package["archive"] == name
                and key not in packages and PurePosixPath(name).name == name,
                "MANIFEST_PACKAGE", package=identifier, archive=package["archive"])
        archive = contained_file(feed, name)
        check_hash(archive, package["sha256"], "PACKAGE_HASH")
        packages[key] = package

    expected = {"manifest.json", "inventory.json", *(package["archive"] for package in packages.values())}
    require({path.name for path in feed.iterdir()} == expected, "FEED_INVENTORY",
            expected=sorted(expected), actual=sorted(path.name for path in feed.iterdir()))
    for name in DIRECT_PACKAGES:
        require(name.casefold() in packages, "MANIFEST_PACKAGE", package=name)
    return manifest, packages, entry["library"]["sha256"]


def write_restore_config(config, feed):
    root = ET.Element("configuration")
    sources = ET.SubElement(root, "packageSources")
    ET.SubElement(sources, "clear")
    ET.SubElement(sources, "add", key="qualified", value=str(feed))
    ET.SubElement(sources, "add", key="public", value=PUBLIC_SOURCE)
    mapping = ET.SubElement(root, "packageSourceMapping")
    ET.SubElement(mapping, "clear")
    ET.SubElement(ET.SubElement(mapping, "packageSource", key="qualified"), "package", pattern="KhaozEngine.*")
    ET.SubElement(ET.SubElement(mapping, "packageSource", key="public"), "package", pattern="*")
    ET.SubElement(ET.SubElement(root, "fallbackPackageFolders"), "clear")
    ET.ElementTree(root).write(config, encoding="utf-8", xml_declaration=True)


def check_restore_origin(assets, project, cache, config, feed, version, *,
                         source_projects=(), direct_packages=DIRECT_PACKAGES):
    restore = assets["project"]["restore"]
    require(assets["packageFolders"] == {str(cache): {}} and Path(restore["packagesPath"]) == cache,
            "RESTORE_CACHE", actual=list(assets["packageFolders"]))
    require(set(restore["sources"]) == {str(feed), PUBLIC_SOURCE}
            and [Path(path) for path in restore["configFilePaths"]] == [config],
            "RESTORE_SOURCE", sources=sorted(restore["sources"]), config=restore["configFilePaths"])
    require(Path(restore["projectPath"]) == project and Path(restore["outputPath"]) == project.parent / "obj"
            and all({Path(path) for path in frame["projectReferences"]} == set(source_projects)
                    for frame in restore["frameworks"].values()),
            "PROJECT_REFERENCE", project=restore["projectPath"], output=restore["outputPath"])
    direct = assets["project"]["frameworks"]["net10.0"].get("dependencies", {})
    for identifier in direct_packages:
        entry = direct.get(identifier, {})
        require(entry.get("target") == "Package" and entry.get("version") == f"[{version}, {version}]",
                "PACKAGE_VERSION", package=identifier, expected=version, actual=direct.get(identifier))


def resolve_assets(assets, cache, feed, packages, version, rid, *,
                   source_projects=None, required_packages=DIRECT_PACKAGES):
    target_name = f"net10.0/{rid}"
    require(target_name in assets["targets"], "RESTORE_RID", rid=rid, targets=sorted(assets["targets"]))
    selected = assets["targets"][target_name]
    paths = {}
    for key, library in assets["libraries"].items():
        name, actual_version = key.split("/")
        if library["type"] == "project" and source_projects and name in source_projects:
            target = source_projects[name]
            project = Path(assets["project"]["restore"]["projectPath"])
            require((project.parent / library["msbuildProject"]).resolve() == target,
                    "PROJECT_REFERENCE", package=key, project=library["msbuildProject"])
            continue
        engine = name.lower().startswith("khaozengine.")
        require(library["type"] == "package", "PROJECT_REFERENCE", package=key)
        path = f"{name.lower()}/{actual_version.lower()}"
        require(library["path"] == path, "ASSET_PATH", package=key, actual=library["path"])
        folder = cache / path
        check_package_source(folder, feed, engine, key)
        cached = contained_file(folder, f"{name.lower()}.{actual_version.lower()}.nupkg")
        if engine:
            package = packages.get(name.casefold())
            require(package is not None and actual_version == version, "PACKAGE_VERSION", package=name,
                    expected=version, actual=actual_version)
            check_hash(cached, package["sha256"], "PACKAGE_HASH")
        paths[key] = hash_assets(assets, selected, key, folder, cached)
    for identifier in required_packages:
        require(f"{identifier}/{version}" in paths, "PACKAGE_VERSION", package=identifier, expected=version)
    return paths


def check_package_source(folder, feed, engine, key):
    source = read_json(contained_file(folder, ".nupkg.metadata"))["source"]
    expected = str(feed) if engine else PUBLIC_SOURCE
    require(source == expected, "PACKAGE_SOURCE", package=key, expected=expected, actual=source)


def hash_assets(assets, selected, key, folder, cached):
    resolved = set()
    published = set()
    if key.split("/", 1)[0].casefold() == NATIVE.casefold():
        resolved.add(NOTICE_FILE)
        published.add(NOTICE_FILE)
    for target in assets["targets"].values():
        entry = target.get(key, {})
        for group in ASSET_GROUPS:
            members = {member for member in entry.get(group, {}) if PurePosixPath(member).name != "_._"}
            resolved.update(members)
            if target is selected and group in ("runtime", "native", "resource"):
                published.update(members)
    files = set(assets["libraries"][key]["files"])
    digests = {}
    with ZipFile(cached) as archive:
        names = set(archive.namelist())
        for asset in sorted(resolved):
            require(asset in files and asset in names, "ASSET_MEMBER", package=key, asset=asset)
            path = contained_file(folder, asset)
            with archive.open(asset) as stream:
                digest = hashlib.file_digest(stream, "sha256").hexdigest()
            check_hash(path, digest, "ASSET_HASH")
            digests[asset] = {"path": str(path), "sha256": digest, "publish": asset in published}
    return digests

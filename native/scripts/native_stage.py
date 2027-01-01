"""Inventory format and validation shared by native staging and packing."""

import hashlib
import json
from pathlib import Path, PurePosixPath
import re

from native_binary_identity import check_binary_identity
from native_build_recipe import read_recipe, toolchain_mismatch, worldmath_llvm_identity
from native_isa import BASELINE_OPTIONS, ISA, allowed_machine_options
from native_notices import NOTICE_FILE, render_notices
from native_source import NATIVE

LIBRARIES = {
    "linux-arm64": "libkhaoz_native.so",
    "linux-x64": "libkhaoz_native.so",
    "osx-arm64": "libkhaoz_native.dylib",
    "win-x64": "khaoz_native.dll",
}


class StageRefusal(ValueError):
    def __init__(self, reason, detail, **identifiers):
        super().__init__(detail)
        self.reason = f"KHAOZ_STAGE_{reason}"
        self.identifiers = identifiers


def abi_version(native=NATIVE):
    header = (native / "include/khaoz/khaoz_abi_version.h").read_text(encoding="utf-8")
    return int(re.search(r"^#define KHAOZ_NATIVE_ABI_VERSION ([0-9]+)u$", header, re.MULTILINE)[1])


def domain_set(value):
    domains = value.split(";") if value else []
    if len(set(domains)) != len(domains) or any(
            not re.fullmatch(r"[a-z][a-z0-9_]*", domain) or domain == "core" for domain in domains):
        raise ValueError(f"Invalid native domain list: {value}")
    return sorted(domains)


def library_path(rid):
    return f"lib/{rid}/{LIBRARIES[rid]}"


def symbol_path(rid):
    if rid == "win-x64":
        return "symbols/win-x64/khaoz_native.pdb"
    name = LIBRARIES[rid]
    if rid == "osx-arm64":
        return f"symbols/{rid}/{name}.dSYM/Contents/Resources/DWARF/{name}"
    return f"symbols/{rid}/{name}.debug"


def sha256(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def describe_asset(stage, relative):
    path = stage / relative
    return {"path": relative, "size": path.stat().st_size, "sha256": sha256(path)}


def read_inventory(stage):
    def unique_keys(pairs):
        result = {}
        for key, value in pairs:
            if key in result:
                raise ValueError(f"Duplicate inventory field: {key}")
            result[key] = value
        return result

    return json.loads((stage / "inventory.json").read_text(encoding="utf-8"), object_pairs_hook=unique_keys)


def write_inventory(stage, entries):
    (stage / "inventory.json").write_text(json.dumps(entries, indent=2, sort_keys=True) + "\n", encoding="utf-8")


def object_reuse_count(rid, record):
    count = record.get("reused_objects")
    if type(count) is not int or count < 0:
        raise StageRefusal("REUSED_OBJECTS", f"{rid} lacks a valid reused object count", rid=rid, actual=count)
    return count


def require_fresh_objects(entries, *, allow_carried=True):
    for rid, entry in entries.items():
        if count := object_reuse_count(rid, entry):
            raise StageRefusal("REUSED_OBJECTS", f"{rid} reused {count} compiled objects", rid=rid, actual=count)
        if not allow_carried and "taken_over" in entry:
            raise StageRefusal("CARRIED_STAGE", f"{rid} took over a stage from another run", rid=rid)


def check_entry(rid, entry, domains, abi, recipe):
    if "reused_objects" in entry:
        object_reuse_count(rid, entry)
    source = entry["source"]
    if set(source) != {"commit", "tree", "native_inputs"} or any(
            not re.fullmatch(r"[0-9a-f]{40}", identity) for identity in source.values()):
        raise ValueError(f"{rid} has invalid source provenance")
    if type(entry["abi"]) is not int or entry["abi"] != abi:
        raise StageRefusal("ABI", f"{rid} does not match requested ABI {abi}",
                           rid=rid, expected=abi, actual=entry["abi"])
    if entry["domains"] != domains:
        raise StageRefusal("DOMAINS", f"{rid} does not match requested domains {domains}",
                           rid=rid, expected=domains, actual=entry["domains"])
    inputs = entry["notice_inputs"]
    if (not isinstance(inputs, list) or any(
            not isinstance(name, str) or "\\" in name or ".." in PurePosixPath(name).parts
            or PurePosixPath(name).as_posix() != name
            or not name.startswith(("third_party/", "build/"))
            or len(PurePosixPath(name).parts) < (3 if name.startswith("third_party/") else 2)
            for name in inputs) or inputs != sorted(set(inputs))):
        raise ValueError(f"{rid} has an invalid notice input inventory")

    facts = entry["runtime"]
    toolchain = entry["toolchain"]
    flags = toolchain["target_flags"]
    if (facts["isa"] != ISA[rid] or not isinstance(flags, list)
            or not BASELINE_OPTIONS[rid] <= set(flags) <= allowed_machine_options(rid)):
        raise ValueError(f"{rid} does not carry audited {ISA[rid]} target options")
    if any(not re.fullmatch(r"[0-9a-f]{64}", toolchain[field])
           for field in ("compile_database_sha256", "build_library_sha256")):
        raise ValueError(f"{rid} is missing qualified build digests")
    if mismatch := toolchain_mismatch(recipe["toolchain"], toolchain):
        raise StageRefusal("BUILD_RECIPE", f"{rid} recorded {mismatch} differs from the native build recipe",
                           rid=rid, field=mismatch)
    if toolchain.get("worldmath_llvm") != worldmath_llvm_identity(rid, domains, recipe):
        raise StageRefusal("BUILD_RECIPE", f"{rid} recorded LLVM provenance differs from the native build recipe",
                           rid=rid, field="worldmath_llvm")
    if not isinstance(facts["dependencies"], list) or not facts["dependencies"]:
        raise ValueError(f"{rid} is missing runtime imports")
    if rid == "osx-arm64" and facts["minimum_os"] != "15.0":
        raise ValueError(f"{rid} does not declare macOS 15.0")
    if rid.startswith("linux-") and (
            not re.fullmatch(r"\d+(?:\.\d+)+", facts["highest_glibc"])
            or tuple(map(int, facts["highest_glibc"].split("."))) > (2, 28)):
        raise ValueError(f"{rid} exceeds the glibc 2.28 ceiling")


def inventory_files(rid, entry):
    library = entry["library"]
    if library["path"] != library_path(rid):
        raise StageRefusal("LIBRARY_PATH", f"{rid} declares a library outside its RID path: {library['path']}",
                           rid=rid, expected=library_path(rid), actual=library["path"])
    symbols = entry["symbols"]
    symbol_paths = {asset["path"] for asset in symbols}
    primary = symbol_path(rid)
    if rid == "osx-arm64":
        name = LIBRARIES[rid]
        bundle = f"symbols/{rid}/{name}.dSYM/Contents"
        required = {primary, f"{bundle}/Info.plist"}
        optional = {f"{bundle}/Resources/Relocations/aarch64/{name}.yml"}
    else:
        required = {primary}
        optional = set()
    if not required <= symbol_paths <= required | optional or len(symbols) != len(symbol_paths):
        raise ValueError(f"{rid} declares an invalid symbol set")
    return {asset["path"]: asset for asset in [library, *symbols]}


def validate(stage, domains, expected_rids, source, require_current_commit=False, native=NATIVE):
    try:
        entries = read_inventory(stage)
    except FileNotFoundError as error:
        raise StageRefusal("FILE_SET", f"Stage inventory is missing: {stage}",
                           missing=["inventory.json"], extra=[], rids=sorted(expected_rids)) from error
    if set(entries) != expected_rids:
        raise StageRefusal("RID_SET", f"Expected RIDs {sorted(expected_rids)}, found {sorted(entries)}",
                           expected=sorted(expected_rids), actual=sorted(entries))
    abi = abi_version(native)
    recipe = read_recipe(native)["shipping"]
    files = {}
    for rid, entry in entries.items():
        check_entry(rid, entry, domains, abi, recipe[rid])
        provenance = entry["source"]
        if provenance["native_inputs"] != source["native_inputs"]:
            raise StageRefusal("NATIVE_INPUTS", f"{rid} native inputs do not match the packing tree",
                               rid=rid, expected=source, actual=provenance)
        if require_current_commit and provenance != source:
            raise StageRefusal("SOURCE", f"{rid} does not belong to this build commit and tree",
                               rid=rid, expected=source, actual=provenance)
        files.update(inventory_files(rid, entry))

    built_from = next(iter(entries.values()))["source"]
    if any(entry["source"] != built_from for entry in entries.values()):
        raise ValueError("The stage parts do not share the same source provenance")

    notices = render_notices(native, domains, entries)
    expected_files = {"inventory.json", *files}
    if expected_rids == set(LIBRARIES):
        expected_files.add(NOTICE_FILE)
    expected_dirs = {parent.as_posix() for name in files for parent in PurePosixPath(name).parents} - {"."}
    actual_files = set()
    for path in stage.rglob("*"):
        relative = path.relative_to(stage).as_posix()
        if path.is_symlink() or not (path.is_file() or (path.is_dir() and relative in expected_dirs)):
            raise StageRefusal("FILE_SET", f"Unexpected stage entry: {relative}", missing=[], extra=[relative])
        if path.is_file():
            actual_files.add(relative)
    if expected_files != actual_files:
        missing, extra = sorted(expected_files - actual_files), sorted(actual_files - expected_files)
        raise StageRefusal("FILE_SET", f"Stage files differ: missing {missing}, extra {extra}",
                           missing=missing, extra=extra)
    if NOTICE_FILE in expected_files and (stage / NOTICE_FILE).read_bytes() != notices:
        raise StageRefusal("NOTICE_CONTENT", "Staged third-party notices differ from the selected domain notices",
                           path=NOTICE_FILE, domains=domains)
    for relative, asset in files.items():
        actual = describe_asset(stage, relative)
        if type(asset["size"]) is not int or asset["size"] <= 0 or asset["size"] != actual["size"]:
            raise StageRefusal("ASSET_SIZE", f"Size mismatch: {relative}", path=relative,
                               expected=asset["size"], actual=actual["size"])
        if asset != actual:
            raise StageRefusal("ASSET_DIGEST", f"SHA-256 or metadata mismatch: {relative}", path=relative,
                               expected=asset, actual=actual)
    for rid in entries:
        try:
            check_binary_identity(rid, stage / library_path(rid))
        except ValueError as error:
            raise StageRefusal("BINARY_IDENTITY", str(error), rid=rid, path=library_path(rid)) from error
    return entries

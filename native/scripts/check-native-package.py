#!/usr/bin/env python3
"""Compare the nupkg against its validated stage and report its size."""

import argparse
import hashlib
import json
from pathlib import Path
import re
import stat
import sys
import xml.etree.ElementTree as ET
from zipfile import ZipFile

from native_archive import canonical_entries
from native_notices import NOTICE_FILE
from native_source import source_identity
from native_stage import LIBRARIES, read_inventory, sha256


class PackageRefusal(ValueError):
    def __init__(self, reason, **identifiers):
        super().__init__(str(identifiers))
        self.reason = f"KHAOZ_PACKAGE_{reason}"
        self.identifiers = identifiers


def package_entries(archive):
    entries = canonical_entries(archive)
    names = [entry.filename for entry in entries]
    if len({name.casefold() for name in names}) != len(names) or any(
            entry.is_dir() or stat.S_IFMT(entry.external_attr >> 16) not in {0, stat.S_IFREG} for entry in entries):
        raise PackageRefusal("EXTRA_ASSETS", archive=Path(archive.filename).name, entries=names)
    return names


def package_metadata(archive, names):
    specs = [name for name in names if name.lower().endswith(".nuspec")]
    if len(specs) != 1:
        raise PackageRefusal("IDENTITY", archive=Path(archive.filename).name, nuspecs=specs)
    return ET.fromstring(archive.read(specs[0])).find("./{*}metadata")


def write_receipt(package, receipt, source):
    receipt.write_text(json.dumps({"archive": package.name, "sha256": sha256(package), "source": source},
                                  indent=2, sort_keys=True) + "\n", encoding="utf-8")


def verify_receipt(package, receipt, source):
    actual = json.loads(receipt.read_text(encoding="utf-8"))
    expected = {"archive": package.name, "sha256": sha256(package), "source": source}
    if actual != expected:
        raise PackageRefusal("RECEIPT", archive=package.name, expected=expected, actual=actual)


def asset_paths(names, *roots):
    return sorted(name for name in names if name.lower().startswith(roots))


def check_exact_assets(package, names, managed, native):
    expected = {*native, managed, managed.removesuffix(".dll") + ".xml", "README.md", NOTICE_FILE,
                "buildTransitive/KhaozEngine.Native.targets", "KhaozEngine.Native.nuspec", "LICENSE",
                "_rels/.rels", "[Content_Types].xml"}
    core = [name for name in names
            if re.fullmatch(r"package/services/metadata/core-properties/[A-Za-z0-9_-]+\.psmdcp", name)]
    if len(core) == 1:
        expected.update(core)
    extra, missing = sorted(set(names) - expected), sorted(expected - set(names))
    if extra or missing or len(core) != 1:
        raise PackageRefusal("EXTRA_ASSETS" if extra else "MISSING_ASSETS", archive=package.name,
                             extra=extra, missing=missing, core_properties=core)


def check(package, stage, version, *, exact=False, report=True):
    entries = read_inventory(stage)
    with ZipFile(package) as archive:
        names = package_entries(archive)
        native = {f"runtimes/{rid}/native/{library}": rid for rid, library in LIBRARIES.items()}
        managed = "lib/net10.0/KhaozEngine.Native.dll"
        if exact:
            check_exact_assets(package, names, managed, native)
        actual = asset_paths(names, "runtimes/")
        if actual != sorted(native):
            raise ValueError(f"Unexpected native package assets: {actual}")

        payload = asset_paths(names, "lib/", "ref/")
        if payload != [managed, "lib/net10.0/KhaozEngine.Native.xml"]:
            raise ValueError(f"Unexpected managed package assets: {payload}")
        nuspec = ET.fromstring(archive.read("KhaozEngine.Native.nuspec"))
        if (nuspec.findtext("./{*}metadata/{*}id") != "KhaozEngine.Native"
                or nuspec.findtext("./{*}metadata/{*}version") != version
                or nuspec.findtext("./{*}metadata/{*}readme") != "README.md"
                or nuspec.findall(".//{*}dependency")
                or "README.md" not in names):
            raise ValueError("The nuspec or managed payload does not match KhaozEngine.Native")
        if any(name.endswith((".pdb", ".debug")) or ".dSYM/" in name for name in names):
            raise ValueError("Debug symbols belong in the stage artifact")
        notices = [name for name in names if name.rsplit("/", 1)[-1] == NOTICE_FILE]
        if (notices != [NOTICE_FILE] or archive.read(NOTICE_FILE) != (stage / NOTICE_FILE).read_bytes()
                or "buildTransitive/KhaozEngine.Native.targets" not in names):
            raise PackageRefusal("NOTICE_CONTENT", archive=package.name, paths=notices)
        if report:
            print("### KhaozEngine.Native")
            print()
            print(f"- Compressed package: {package.stat().st_size:,} bytes")
            print(f"- Extracted NuGet package contents: {sum(item.file_size for item in archive.infolist()):,} bytes")
            print(f"- Managed interop: {archive.getinfo(managed).file_size:,} bytes")
            print()
            print("| RID | Native bytes | Managed and native runtime bytes |")
            print("| --- | ---: | ---: |")
        for path, rid in native.items():
            data = archive.read(path)
            asset = entries[rid]["library"]
            digest = hashlib.sha256(data).hexdigest()
            if len(data) != asset["size"] or digest != asset["sha256"]:
                raise PackageRefusal("ASSET_DIGEST", archive=package.name, rid=rid, path=path,
                                     expected_sha256=asset["sha256"], actual_sha256=digest,
                                     expected_size=asset["size"], actual_size=len(data))
            if report:
                print(f"| {rid} | {len(data):,} | {len(data) + archive.getinfo(managed).file_size:,} |")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("package", type=Path)
    parser.add_argument("stage", type=Path, nargs="?")
    parser.add_argument("version", nargs="?")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--receipt", type=Path)
    mode.add_argument("--verify-receipt", type=Path)
    args = parser.parse_args()
    try:
        if args.verify_receipt:
            verify_receipt(args.package, args.verify_receipt, source_identity())
            return
        if args.stage is None or args.version is None:
            parser.error("stage and version are required when inspecting the package")
        check(args.package, args.stage, args.version)
        if args.receipt:
            source = source_identity()
            if any(entry["source"] != source for entry in read_inventory(args.stage).values()):
                raise ValueError("The package stage was built from another checkout")
            write_receipt(args.package, args.receipt, source)
    except (OSError, ValueError, KeyError) as error:
        sys.exit(f"Native package refused: {error}")


if __name__ == "__main__":
    main()

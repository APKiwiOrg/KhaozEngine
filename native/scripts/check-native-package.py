#!/usr/bin/env python3
"""Compare the nupkg against its validated stage and report its size."""

import argparse
import hashlib
import json
from pathlib import Path
import sys
import xml.etree.ElementTree as ET
from zipfile import ZipFile

from native_archive import canonical_entries
from native_notices import NOTICE_FILE
from native_source import source_identity
from native_stage import LIBRARIES, read_inventory, sha256


def write_receipt(package, receipt, source):
    receipt.write_text(json.dumps({"archive": package.name, "sha256": sha256(package), "source": source},
                                  indent=2, sort_keys=True) + "\n", encoding="utf-8")


def verify_receipt(package, receipt, source):
    actual = json.loads(receipt.read_text(encoding="utf-8"))
    if actual != {"archive": package.name, "sha256": sha256(package), "source": source}:
        raise ValueError("The archive digest or source provenance does not match the package receipt")


def asset_paths(names, *roots):
    return sorted(name for name in names if name.lower().startswith(roots))


def check(package, stage, version):
    entries = read_inventory(stage)
    with ZipFile(package) as archive:
        names = [entry.filename for entry in canonical_entries(archive)]
        native = {f"runtimes/{rid}/native/{library}": rid for rid, library in LIBRARIES.items()}
        actual = asset_paths(names, "runtimes/")
        if actual != sorted(native):
            raise ValueError(f"Unexpected native package assets: {actual}")

        managed = "lib/net10.0/KhaozEngine.Native.dll"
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
            raise ValueError("The package does not carry the staged notices and publish target")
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
            if len(data) != asset["size"] or hashlib.sha256(data).hexdigest() != asset["sha256"]:
                raise ValueError(f"Packaged {rid} binary does not match the stage inventory")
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

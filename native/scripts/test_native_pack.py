#!/usr/bin/env python3
"""Exercise dotnet pack with isolated, synthetic stage files."""

import hashlib
import json
from pathlib import Path
import re
import runpy
import struct
import subprocess
import sys
import tempfile
import unittest
import zipfile

from native_source import source_identity
from native_build_recipe import read_recipe
from native_stage import abi_version, domain_set

ROOT = Path(__file__).resolve().parents[2]
PROJECT = ROOT / "native/KhaozEngine.Native.csproj"
NOTICE = "THIRD-PARTY-NOTICES.txt"
CORE_NOTICES = b"KhaozEngine.Native Third-Party Notices\n"
ASSETS = {
    "linux-arm64": ("libkhaoz_native.so", "libkhaoz_native.so.debug", "NEON", ["-march=armv8-a"]),
    "linux-x64": ("libkhaoz_native.so", "libkhaoz_native.so.debug", "SSE2", ["-march=x86-64"]),
    "osx-arm64": ("libkhaoz_native.dylib", "libkhaoz_native.dylib.dSYM/Contents/Resources/DWARF/libkhaoz_native.dylib",
                  "NEON", ["-arch=arm64", "-march=armv8-a", "-mmacosx-version-min=15.0"]),
    "win-x64": ("khaoz_native.dll", "khaoz_native.pdb", "SSE2", ["/arch:sse2"]),
}


def shipping_domains(repo=ROOT):
    return domain_set(subprocess.check_output(
        [sys.executable, "-B", str(ROOT / "native/scripts/check-native-abi.py"),
         "--root", str(repo), "--list-domains"], text=True,
    ).strip())


def write_asset(stage, relative, data):
    path = stage / relative
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(data)
    return {"path": relative, "sha256": hashlib.sha256(data).hexdigest(), "size": len(data)}


def fixture_library(rid):
    if rid.startswith("linux-"):
        machine = 183 if rid == "linux-arm64" else 62
        return b"\x7fELF\x02\x01\x01" + bytes(9) + struct.pack("<HHI", 3, machine, 1) + bytes(40)
    if rid == "osx-arm64":
        return struct.pack("<8I", 0xfeedfacf, 0x0100000c, 0, 6, 0, 0, 0, 0)
    dos = b"MZ" + bytes(58) + struct.pack("<I", 64)
    return dos + b"PE\x00\x00" + struct.pack("<HHIIIHHH", 0x8664, 0, 0, 0, 0, 2, 0x2002, 0x020b)


def fixture_toolchain(recipe, rid):
    values = recipe["toolchain"].copy()
    if not rid.startswith("linux-"):
        values.update(compiler_version="19.44.35222.0" if rid == "win-x64" else "1.2.3.4",
                      image="macos26 20261123.0526.1" if rid == "osx-arm64" else "win25-vs2026 20261123.321.1")
    return values


def fixture(stage, repo=ROOT, *, domains=None):
    native = repo / "native"
    source = source_identity(native)
    abi = abi_version(native)
    domains = shipping_domains(repo) if domains is None else domains
    entries = {}
    shipping = read_recipe(native)["shipping"]
    for rid, (name, symbol, isa, flags) in ASSETS.items():
        toolchain = fixture_toolchain(shipping[rid], rid)
        if rid == "win-x64" and {"worlddata", "render"} & set(domains):
            llvm = shipping[rid]["build_tools"]["clang-cl"]
            toolchain["worldmath_llvm"] = {"version": llvm["version"], "archive_sha256": llvm["sha256"]}
        facts = {
            "dependencies": {"osx-arm64": ["/usr/lib/libc++.1.dylib"], "win-x64": ["kernel32.dll"]}.get(rid, ["libc.so.6"]),
            "isa": isa,
        }
        if rid == "osx-arm64":
            facts["minimum_os"] = "15.0"
        if rid.startswith("linux-"):
            facts["highest_glibc"] = "2.28"
        symbols = [write_asset(stage, f"symbols/{rid}/{symbol}", b"fixture debug data")]
        if rid == "osx-arm64":
            bundle = f"symbols/{rid}/{name}.dSYM/Contents"
            symbols.extend([
                write_asset(stage, f"{bundle}/Info.plist", b"fixture plist"),
                write_asset(stage, f"{bundle}/Resources/Relocations/aarch64/{name}.yml", b"fixture symbol map"),
            ])
        entries[rid] = {
            "library": write_asset(stage, f"lib/{rid}/{name}", fixture_library(rid)),
            "symbols": symbols,
            "abi": abi, "domains": domains.copy(), "source": source.copy(), "runtime": facts, "notice_inputs": [],
            "reused_objects": 0,
            "toolchain": {**toolchain, "target_flags": flags,
                          "compile_database_sha256": "a" * 64, "build_library_sha256": "b" * 64},
        }
    return entries


def write_core_notices(stage):
    (stage / NOTICE).write_bytes(CORE_NOTICES)


class NativePackTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.domains = shipping_domains()
        result = subprocess.run(["dotnet", "build", str(PROJECT), "-c", "Release"],
                                cwd=ROOT, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        if result.returncode:
            raise RuntimeError(result.stdout)

    def pack(self, output, stage=None):
        domains = "%3B".join(self.domains)
        args = ["dotnet", "pack", str(PROJECT), "-c", "Release", "--no-build",
                "-o", str(output), f"-p:KhaozNativeDomains={domains}"]
        if stage is not None:
            args.append(f"-p:KhaozNativeStage={stage}")
        return subprocess.run(args, cwd=ROOT, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)

    def test_complete_stage_publishes_only_the_expected_runtime_assets(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            stage = root / "stage with spaces"
            entries = fixture(stage, domains=self.domains)
            write_core_notices(stage)
            (stage / "inventory.json").write_text(json.dumps(entries), encoding="utf-8")
            result = self.pack(root / "feed", stage)
            self.assertEqual(result.returncode, 0, result.stdout)
            packages = list((root / "feed").iterdir())
            self.assertEqual(len(packages), 1, result.stdout)
            self.assertEqual(packages[0].suffix, ".nupkg")
            with zipfile.ZipFile(packages[0]) as package:
                expected = {f"runtimes/{rid}/native/{value[0]}": fixture_library(rid) for rid, value in ASSETS.items()}
                self.assertEqual(sorted(name for name in package.namelist() if name.startswith("runtimes/")),
                                 sorted(expected))
                for name, data in expected.items():
                    self.assertEqual(package.read(name), data, name)
                self.assertIn("lib/net10.0/KhaozEngine.Native.dll", package.namelist())
                self.assertIn("README.md", package.namelist())
                self.assertEqual(package.read(NOTICE), CORE_NOTICES)
                self.assertIn("buildTransitive/KhaozEngine.Native.targets", package.namelist())
                self.assertFalse(any(name.endswith((".pdb", ".debug")) or ".dSYM/" in name
                                     for name in package.namelist()))

            package = packages[0]
            version = package.name.removeprefix("KhaozEngine.Native.").removesuffix(".nupkg")
            receipt = root / "receipt.json"
            inspector = ROOT / "native/scripts/check-native-package.py"
            for arguments in ((stage, version, "--receipt", receipt), ("--verify-receipt", receipt)):
                result = subprocess.run([sys.executable, "-B", str(inspector), str(package), *map(str, arguments)],
                                        cwd=ROOT, text=True, capture_output=True)
                self.assertEqual(result.returncode, 0, result.stderr)
            checker = runpy.run_path(str(inspector))
            checker["check"](package, stage, version, exact=True, report=False)
            extra = "tools/unexpected.dll"
            with zipfile.ZipFile(package, "a") as archive:
                archive.writestr(extra, b"extra asset")
            with self.assertRaises(checker["PackageRefusal"]) as refusal:
                checker["check"](package, stage, version, exact=True, report=False)
            self.assertEqual(refusal.exception.reason, "KHAOZ_PACKAGE_EXTRA_ASSETS")
            self.assertEqual(refusal.exception.identifiers["extra"], [extra])

    def test_invalid_stages_are_refused_before_any_package_is_published(self):
        reasons = {
            "absent": "MISSING", "missing-rid": "RID_SET", "extra-file": "FILE_SET",
            "wrong-rid": "LIBRARY_PATH", "wrong-machine": "BINARY_IDENTITY", "wrong-digest": "ASSET_DIGEST",
            "wrong-size": "ASSET_SIZE", "stale-inputs": "NATIVE_INPUTS", "wrong-abi": "ABI",
            "wrong-domains": "DOMAINS", "unmapped-component": "MISSING_VENDOR_NOTICE",
            "wrong-notices": "NOTICE_CONTENT",
            "wrong-image": "BUILD_RECIPE", "wrong-compiler": "BUILD_RECIPE",
            "faulty-msvc": "BUILD_RECIPE",
            "wrong-cmake": "BUILD_RECIPE", "wrong-ninja": "BUILD_RECIPE",
        }
        for error, reason in reasons.items():
            with self.subTest(error=error), tempfile.TemporaryDirectory() as temp:
                root = Path(temp)
                stage = root / "stage"
                entries = fixture(stage, domains=self.domains)
                write_core_notices(stage)
                rid = "linux-arm64"
                entry = entries[rid]
                library = stage / entry["library"]["path"]
                if error == "missing-rid":
                    del entries[rid]
                    library.unlink()
                    library.parent.rmdir()
                    symbol = stage / entry["symbols"][0]["path"]
                    symbol.unlink()
                    symbol.parent.rmdir()
                if error == "extra-file":
                    library.with_name("extra.so").write_bytes(b"extra")
                if error == "wrong-rid":
                    old_path = entry["library"]["path"]
                    entry["library"]["path"] = old_path.replace(rid, "linux-x64")
                if error == "wrong-machine":
                    entry["library"] = write_asset(stage, entry["library"]["path"], fixture_library("linux-x64"))
                if error == "wrong-digest":
                    entry["library"]["sha256"] = "0" * 64
                if error == "wrong-size":
                    entry["library"]["size"] += 1
                if error == "stale-inputs":
                    for candidate in entries.values():
                        candidate["source"]["native_inputs"] = "0" * 40
                if error == "wrong-abi":
                    entry["abi"] -= 1
                if error == "wrong-image":
                    entry["toolchain"]["image"] = entries["linux-x64"]["toolchain"]["image"]
                if error == "wrong-compiler":
                    entry["toolchain"]["compiler_version"] = "99.2.1"
                if error == "faulty-msvc":
                    entries["win-x64"]["toolchain"]["compiler_version"] = "19.52.37032.0"
                if error == "wrong-cmake":
                    entries["osx-arm64"]["toolchain"]["cmake_version"] = "4.3.0"
                if error == "wrong-ninja":
                    entries["win-x64"]["toolchain"]["generator_version"] = "1.12.1"
                if error == "wrong-domains":
                    entry["domains"].append("fixture-invalid")
                if error == "unmapped-component":
                    entry["notice_inputs"] = ["third_party/fixture/vendor.c"]
                if error == "wrong-notices":
                    (stage / NOTICE).write_bytes(b"Altered notice")
                (stage / "inventory.json").write_text(json.dumps(entries), encoding="utf-8")
                result = self.pack(root / "feed", None if error == "absent" else stage)
                self.assertNotEqual(result.returncode, 0, result.stdout)
                self.assertEqual(set(re.findall(r"\bKHAOZ_STAGE_[A-Z_]+\b", result.stdout)),
                                 {f"KHAOZ_STAGE_{reason}"}, result.stdout)
                self.assertEqual(list((root / "feed").glob("*")), [])


if __name__ == "__main__":
    unittest.main()

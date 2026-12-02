"""Exercise the include guard and clang-tidy source selection with CMake compile commands."""

import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest


SCRIPT = Path(__file__).with_name("check-vendored-includes.py")
NATIVE = SCRIPT.resolve().parents[1]


class VendoredPrecompiledHeaders(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory(prefix="ke-vendored-pch-")
        self.addCleanup(scratch.cleanup)
        self.build = Path(scratch.name).resolve()
        self.vendor = NATIVE / "third_party/doctest/doctest/doctest.h"
        self.core = self.build / "core.cpp"
        self.core.write_text("int core;\n", encoding="utf-8")
        self.vendor_target = self.build / "vendor" / "CMakeFiles" / "vendor.dir"
        self.core_target = self.build / "CMakeFiles" / "core.dir"
        self.entries = [
            self.compile(self.vendor, self.vendor_target / "vendor.o"),
            self.compile(self.core, self.core_target / "core.o"),
        ]

    def compile(self, source, output, flags=()):
        return {
            "directory": str(self.build),
            "file": str(source),
            "output": str(output),
            "arguments": [os.environ.get("CLANG", "clang"), *flags, "-o", str(output), "-c", str(source)],
        }

    def pch(self, target, *, source=None, output=None, extra=()):
        return self.compile(
            source or target / "cmake_pch.hxx.cxx",
            output or target / "cmake_pch.hxx.pch",
            ("-Xclang", "-emit-pch", "-Xclang", "-include", "-Xclang", str(target / "cmake_pch.hxx"), *extra),
        )

    def run_guard(self, *args):
        database = self.build / "compile_commands.json"
        database.write_text(json.dumps(self.entries), encoding="utf-8")
        return subprocess.run(
            [sys.executable, "-B", SCRIPT, "-p", self.build, *args],
            capture_output=True, text=True, check=False,
        )

    def listed_sources(self):
        result = self.run_guard("--list-first-party")
        self.assertEqual(result.returncode, 0, result.stderr)
        return set(result.stdout.rstrip("\0").split("\0"))

    def test_generated_pch_is_exempt_only_for_vendor_compilation(self):
        self.entries.append(self.pch(self.vendor_target))
        result = self.run_guard()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(self.listed_sources(), {str(self.core)})

    def test_ordinary_first_party_source_with_forwarding_is_refused(self):
        self.entries[1] = self.pch(self.core_target, source=self.core)
        result = self.run_guard()
        self.assertEqual(result.returncode, 1, result.stderr)
        self.assertIn("unsupported compiler option: -Xclang", result.stderr)
        self.assertEqual(self.listed_sources(), {str(self.core)})

    def test_unrecognized_forwarded_option_in_vendor_pch_is_refused(self):
        self.entries.append(self.pch(self.vendor_target, extra=("-Xclang", "-target-feature", "-Xclang", "test")))
        for args in ((), ("--list-first-party",)):
            with self.subTest(args=args):
                result = self.run_guard(*args)
                self.assertEqual(result.returncode, 1, result.stderr)
                self.assertIn("unexpected Clang forwarding option", result.stderr)

    def test_pch_shaped_unit_in_first_party_target_is_refused(self):
        source = self.core_target / "cmake_pch.hxx.cxx"
        self.entries.extend((self.compile(self.vendor, self.core_target / "vendor.o"), self.pch(self.core_target)))
        result = self.run_guard()
        self.assertEqual(result.returncode, 1, result.stderr)
        self.assertIn("unsupported compiler option: -Xclang", result.stderr)
        self.assertEqual(self.listed_sources(), {str(self.core), str(source)})

    def test_sdl_generated_pch_requires_valid_forwarded_options(self):
        sdl = self.build / "src" / "platform" / "sdl"
        target = sdl / "CMakeFiles" / "SDL3-static.dir"
        self.entries.append(self.compile(sdl / "generated.c", target / "generated.o"))
        for header, extension in (("cmake_pch.hxx", ".cxx"), ("cmake_pch.h", ".c")):
            pch_options = ("-Xclang", "-emit-pch", "-Xclang", "-include", "-Xclang", str(target / header))
            for extra, expected in (
                ((), 0),
                (("-Xclang", "-target-feature", "-Xclang", "test"), 1),
            ):
                for args in ((), ("--list-first-party",)):
                    with self.subTest(header=header, extra=extra, args=args):
                        self.entries.append(self.compile(
                            target / (header + extension), target / (header + ".pch"), (*pch_options, *extra)
                        ))
                        result = self.run_guard(*args)
                        self.entries.pop()
                        self.assertEqual(result.returncode, expected, result.stderr)
                        if args and expected == 0:
                            self.assertEqual(result.stdout, str(self.core) + "\0")

    def test_vendor_target_pch_with_wrong_output_is_refused(self):
        self.entries.append(self.pch(self.vendor_target, output=self.vendor_target / "other.pch"))
        for args in ((), ("--list-first-party",)):
            with self.subTest(args=args):
                result = self.run_guard(*args)
                self.assertEqual(result.returncode, 1, result.stderr)
                self.assertIn("unexpected Clang precompiled header generation", result.stderr)


if __name__ == "__main__":
    unittest.main()

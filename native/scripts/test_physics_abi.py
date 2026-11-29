"""Contracts for the source and linked export guards."""

import os
import platform
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]
GUARD = ROOT / "native/scripts/check-physics-abi.py"
AREAS = ("core", "world", "shapes", "dynamics", "cloth", "checkpoint")


class PhysicsAbiRejectsVendorHeaderOrExport(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory(prefix="ke-physics-abi-")
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.headers = self.root / "native/include/khaoz"
        self.exports = self.root / "native/exports"
        self.interop = self.root / "KhaozEngine.Physics.Jolt/Interop"
        for directory in (self.headers, self.exports, self.interop):
            directory.mkdir(parents=True)
        core = ("#include <stdint.h>\n"
                "#define KHAOZ_API __declspec(dllexport)\n"
                "#define KHAOZ_CALL __cdecl\n"
                "typedef int32_t khaoz_status;\n"
                "KHAOZ_API uint32_t KHAOZ_CALL khaoz_native_abi_version(void);\n"
                "KHAOZ_API uint32_t KHAOZ_CALL khaoz_last_error_message(char* dst, uint32_t cap);\n")
        includes = []
        for area in AREAS:
            name = f"khaoz_{area}.h"
            includes.append(f'#include "{name}"\n')
            (self.headers / name).write_text(core if area == "core" else "")
            (self.exports / f"{area}.txt").write_text(
                "khaoz_native_abi_version\nkhaoz_last_error_message\n" if area == "core" else "")
        (self.headers / "khaoz_native.h").write_text("".join(includes))
        (self.headers / "khaoz_world.h").write_text(
            "typedef uint32_t khaoz_test_count;\n"
            "typedef void (KHAOZ_CALL *khaoz_test_count_callback)(khaoz_test_count count);\n"
            "typedef enum { KHAOZ_TEST_EMPTY, KHAOZ_TEST_FULL = (1 << 2) } khaoz_test_mode;\n")
        (self.interop / "KhaozNative.Core.g.cs").write_text(
            "namespace KhaozEngine.Native.Interop;\n"
            "internal static unsafe partial class KhaozNative {\n"
            '    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]\n'
            "    internal static extern uint khaoz_native_abi_version();\n"
            '    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]\n'
            "    internal static extern uint khaoz_last_error_message(sbyte* dst, uint cap);\n}\n"
            "internal struct khaoz_test_record {\n"
            "    [InlineArray(2)] internal struct _items_e__FixedBuffer { public uint e0; }\n"
            "}\n")

    def run_guard(self, *args, clang=None):
        env = None if clang is None else {**os.environ, "CLANG": str(clang)}
        return subprocess.run(
            [sys.executable, GUARD, "--root", self.root, *args],
            text=True, capture_output=True, check=False, env=env,
        )

    def assert_passed(self, result):
        self.assertEqual(result.returncode, 0, result.stderr)

    def assert_rejected(self, result, code):
        self.assertEqual(result.returncode, 1, result.stderr)
        self.assertIn(code, result.stderr)

    def test_transitive_vendor_header(self):
        with (self.headers / "khaoz_world.h").open("a") as header:
            header.write('#include "private_bridge.h"\n')
        bridge = self.headers / "private_bridge.h"
        bridge.write_text("#include <stdint.h>\n")
        self.assert_passed(self.run_guard("--source"))
        bridge.write_text("#include <Jolt/Jolt.h>\n")
        self.assert_rejected(self.run_guard("--source"), "vendor-include")

    def test_engine_named_const_callback(self):
        with (self.headers / "khaoz_world.h").open("a") as header:
            header.write("typedef void (*const khaoz_test_callback)(void);\n")
        self.assert_passed(self.run_guard("--source"))

    def test_vendor_named_public_declaration(self):
        for surface, declaration in (
            ("c", "typedef int JPH_BodyID;"),
            ("c", "typedef int EMotionType;"),
            ("c", "typedef khaoz_status (*const EMotionType)(void);"),
            ("c", "typedef khaoz_status (*EMotionType[2])(void);"),
            ("c", "enum khaoz_test_mode { Static = 0 };"),
            ("csharp", "internal struct JoltBodyID { }"),
            ("csharp", "internal enum EMotionType { KHAOZ_MOTION_STATIC }"),
            ("csharp", "internal enum khaoz_test_mode { Static = 0 }"),
        ):
            with self.subTest(surface=surface, declaration=declaration):
                path = self.headers / "khaoz_world.h" if surface == "c" else self.interop / "KhaozNative.Core.g.cs"
                clean = path.read_text()
                self.assert_passed(self.run_guard("--source"))
                path.write_text(clean + "\n" + declaration + "\n")
                try:
                    self.assert_rejected(self.run_guard("--source"), "vendor-declaration")
                finally:
                    path.write_text(clean)

    def test_source_requires_a_clang_ast(self):
        with self.subTest("compiler missing"):
            self.assert_rejected(self.run_guard("--source", clang=self.root / "missing-clang"), "missing-clang")
        with self.subTest("compiler cannot parse a header"):
            with (self.headers / "khaoz_world.h").open("a") as header:
                header.write("#error invalid ABI header\n")
            self.assert_rejected(self.run_guard("--source"), "error:")

    def test_extra_linked_export(self):
        system = platform.system()
        arch = "arm64" if platform.machine() in {"aarch64", "arm64"} else "x64"
        rid = ("osx" if system == "Darwin" else "linux") + "-" + arch
        lib = self.root / ("fixture.dylib" if system == "Darwin" else "fixture.so")
        source = self.root / "fixture.c"
        functions = "unsigned khaoz_native_abi_version(void) {return 4u;}\n"
        functions += "unsigned khaoz_last_error_message(char* p, unsigned n) {(void)p;(void)n;return 0u;}\n"
        compiler = os.environ.get("CC", "cc")
        build = [compiler, "-dynamiclib" if system == "Darwin" else "-shared", "-fPIC", source, "-o", lib]
        source.write_text(functions)
        subprocess.run(build, check=True, capture_output=True)
        self.assert_passed(self.run_guard("--binary", rid, lib))
        source.write_text(functions + "void extra_export(void) {}\n")
        subprocess.run(build, check=True, capture_output=True)
        self.assert_rejected(self.run_guard("--binary", rid, lib), "extra_export")


if __name__ == "__main__":
    unittest.main()

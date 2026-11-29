"""Contracts for the source and linked export guards."""

import importlib.util
import os
import platform
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]
GUARD = ROOT / "native/scripts/check-physics-abi.py"
SPEC = importlib.util.spec_from_file_location("check_physics_abi", GUARD)
PHYSICS_ABI = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(PHYSICS_ABI)
AREAS = ("core", "world", "shapes", "dynamics", "cloth", "checkpoint")


def write_lf(path, text):
    path.write_bytes(text.encode("utf-8"))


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
        core = (ROOT / "native/include/khaoz/khaoz_core.h").read_text()
        includes = []
        for area in AREAS:
            name = f"khaoz_{area}.h"
            includes.append(f'#include "{name}"\n')
            write_lf(self.headers / name, core if area == "core" else "")
            (self.exports / f"{area}.txt").write_text(
                "khaoz_native_abi_version\nkhaoz_last_error_message\n" if area == "core" else "")
        write_lf(self.headers / "khaoz_native.h", "".join(includes))
        write_lf(
            self.headers / "khaoz_world.h",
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

    def test_pe_exports(self):
        with self.subTest(row="plain export"):
            output = "    ordinal hint RVA      name\n1    0 00001140 khaoz_native_abi_version\nSummary\n"
            self.assertEqual(PHYSICS_ABI.pe_exports(output, "khaoz_native.dll"), {"khaoz_native_abi_version"})
        with self.subTest(row="identity export"):
            output = "    ordinal hint RVA      name\n2    1 00001150 khaoz_last_error_message = khaoz_last_error_message\nSummary\n"
            self.assertEqual(PHYSICS_ABI.pe_exports(output, "khaoz_native.dll"), {"khaoz_last_error_message"})
        with self.subTest(row="symbol-annotated export"):
            output = "    ordinal hint RVA      name\n3    2 00001160 khaoz_native_abi_version = other_symbol\nSummary\n"
            self.assertEqual(PHYSICS_ABI.pe_exports(output, "khaoz_native.dll"), {"khaoz_native_abi_version"})
        with self.subTest(row="folded symbol annotation"):
            output = "    ordinal hint RVA      name\n2    1 00001830 khaoz_native_abi_version = ?GetSubType@DistanceConstraint@JPH@@UEBA?AW4EConstraintSubType@2@XZ (public: virtual enum JPH::EConstraintSubType __cdecl JPH::DistanceConstraint::GetSubType(void)const )\nSummary\n"
            self.assertEqual(PHYSICS_ABI.pe_exports(output, "khaoz_native.dll"), {"khaoz_native_abi_version"})
        with self.subTest(row="forwarded export"):
            output = "    ordinal hint RVA      name\n4    3          khaoz_native_abi_version (forwarded to OTHER.khaoz_native_abi_version)\nSummary\n"
            with self.assertRaises(ValueError):
                PHYSICS_ABI.pe_exports(output, "khaoz_native.dll")
        with self.subTest(row="ordinal-only export"):
            output = "    ordinal hint RVA      name\n5    4 00001170 [NONAME]\nSummary\n"
            with self.assertRaises(ValueError):
                PHYSICS_ABI.pe_exports(output, "khaoz_native.dll")

    def test_transitive_vendor_header(self):
        with (self.headers / "khaoz_world.h").open("a", newline="\n") as header:
            header.write('#include "khaoz_private_bridge.h"\n')
        bridge = self.headers / "khaoz_private_bridge.h"
        write_lf(bridge, "#include <stdint.h>\n")
        self.assert_passed(self.run_guard("--source"))
        write_lf(bridge, "#include <Jolt/Jolt.h>\n")
        self.assert_rejected(self.run_guard("--source"), "vendor-include")

    def test_engine_named_const_callback(self):
        with (self.headers / "khaoz_world.h").open("a", newline="\n") as header:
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
                write_lf(path, clean + "\n" + declaration + "\n")
                try:
                    self.assert_rejected(self.run_guard("--source"), "vendor-declaration")
                finally:
                    write_lf(path, clean)

    def test_rejects_unlisted_public_conditionals(self):
        world = self.headers / "khaoz_world.h"
        clean = world.read_text()
        bridge = self.headers / "khaoz_platform_bridge.h"
        self.assert_passed(self.run_guard("--source"))
        for opening, content, extra in (
            ("#ifdef __linux__", "typedef int EMotionType;", None),
            ("#if defined(_WIN32) /*\n*/ || defined(UNLISTED)", "typedef int khaoz_test_alias;", None),
            ("/* prefix */ %:ifde\\\nf UNLISTED", "typedef int khaoz_test_alias;", None),
            ("??=ifde??/\v\nf UNLISTED", "typedef int khaoz_test_alias;", None),
            ('#define KHAOZ_TEXT "??/"/*"\n#ifdef UNLISTED', "typedef int khaoz_test_alias; /* */", None),
            ("#ifdef __linux__", '#include "khaoz_platform_bridge.h"', "typedef int EMotionType;"),
            ("// ??/\n#ifdef UNLISTED", "typedef int khaoz_test_alias;\n// ??/", None),
            ("#ifdef KHAOZ_EXPERIMENTAL", "typedef int khaoz_test_experimental;", None),
        ):
            with self.subTest(opening=opening, content=content):
                if extra is not None:
                    write_lf(bridge, extra + "\n")
                write_lf(world, f"{clean}{opening}\n{content}\n#endif\n")
                try:
                    self.assert_rejected(self.run_guard("--source"), "public-header-line")
                finally:
                    write_lf(world, clean)
                    bridge.unlink(missing_ok=True)

    def test_refuses_lines_outside_public_header_grammar(self):
        header = self.headers / "khaoz_world.h"
        for source in (
            "#include <khaoz/bridge/*abi.h>\n#ifdef UNLISTED\n#endif\n#define KHAOZ_PROBE /* */>",
            "#pragma mark /*\n#ifdef UNLISTED\n#endif\n#pragma mark */",
            "#define KHAOZ_PROBE 1\\\n2",
            "/* first line\nsecond line */",
            "#include <stdint.h> /* comment */",
            "#define KHAOZ_PROBE 1 // comment",
            '_Pragma("pack(push, 1)")\ntypedef struct { uint32_t value; } khaoz_test_record;',
            '#define KHAOZ_PACKED _Pragma("pack(1)")\nKHAOZ_PACKED typedef struct { uint32_t value; } khaoz_test_record;',
            "__pragma(pack(push, 1)) typedef struct { uint32_t value; } khaoz_test_record;",
            "#pragma once",
            '#include "private_bridge.h"',
            "#include <stddef.h>",
            "#undef KHAOZ_PROBE",
            "#elif defined(_WIN32)",
            "#error stop",
            '#line 10 "khaoz_core.h"',
            "#include_next <stdint.h>",
            "#define KHAOZ_PROBE #",
            "/* # */",
            "// ??",
            "// %:",
        ):
            with self.subTest(source=source):
                write_lf(header, source + "\n")
                result = self.run_guard("--source")
                self.assert_rejected(result, "public-header-line")
                self.assertIn(f"{header.resolve()}:1", result.stderr)

    def test_public_header_bytes(self):
        header = self.headers / "khaoz_world.h"
        prefix = b"/* public "
        for source, offset in (
            (b"\xef\xbb\xbf#ifdef UNLISTED\ntypedef int EMotionType;\n#endif\n", 0),
            (prefix + b"\xc3\xa9 */\n", len(prefix)),
            (b"// header\r\n", 9),
            (prefix + b"\0 */\n", len(prefix)),
        ):
            with self.subTest(source=source):
                header.write_bytes(source)
                result = self.run_guard("--source")
                self.assert_rejected(result, str(header))
                self.assertRegex(result.stderr, rf"\boffset={offset}\b")

    def test_nondefault_visibility_does_not_export_core(self):
        header = self.headers / "khaoz_core.h"
        clean = header.read_text()
        world = self.headers / "khaoz_world.h"
        with world.open("a", newline="\n") as out:
            out.write('#if defined(_WIN32)\n#else\n__attribute__((visibility("hidden"))) void khaoz_private(void);\n#endif\n')
        self.assert_passed(self.run_guard("--source"))
        for visibility in ("hidden", "protected"):
            with self.subTest(visibility=visibility):
                write_lf(header, clean.replace('visibility("default")', f'visibility("{visibility}")'))
                result = self.run_guard("--source")
                self.assert_rejected(result, "khaoz_native_abi_version")

    def test_rejects_vendor_alias_in_non_windows_branch(self):
        self.assert_passed(self.run_guard("--source"))
        with (self.headers / "khaoz_world.h").open("a", newline="\n") as header:
            header.write("#if defined(_WIN32)\n#else\ntypedef int EMotionType;\n#endif\n")
        self.assert_rejected(self.run_guard("--source"), "vendor-declaration")

    def test_requires_every_header_in_each_target(self):
        self.assert_passed(self.run_guard("--source"))
        write_lf(self.headers / "khaoz_platform_bridge.h", "")
        with (self.headers / "khaoz_world.h").open("a", newline="\n") as header:
            header.write('#if defined(_WIN32)\n#else\n#include "khaoz_platform_bridge.h"\n#endif\n')
        result = self.run_guard("--source")
        self.assert_rejected(result, "win-x64")
        self.assertIn("khaoz/khaoz_platform_bridge.h", result.stderr.replace("\\", "/"))

    def test_source_requires_a_clang_ast(self):
        with self.subTest("compiler missing"):
            self.assert_rejected(self.run_guard("--source", clang=self.root / "missing-clang"), "missing-clang")
        with self.subTest("compiler cannot parse a header"):
            self.assert_passed(self.run_guard("--source"))
            with (self.headers / "khaoz_world.h").open("a", newline="\n") as header:
                header.write("typedef int khaoz_invalid[;\n")
            result = self.run_guard("--source")
            self.assertEqual(result.returncode, 1, result.stderr)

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

"""Contracts for the source and linked export guards."""

import os
import platform
import runpy
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch


ROOT = Path(__file__).resolve().parents[2]
GUARD = ROOT / "native/scripts/check-native-abi.py"
AREAS = ("core", "world")


def write_lf(path, text):
    path.write_bytes(text.encode("utf-8"))


class NativeAbiGuardTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory(prefix="ke-native-abi-")
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.headers = self.root / "native/include/khaoz"
        self.exports = self.root / "native/exports"
        self.interop = self.root / "native/managed"
        for directory in (self.headers, self.exports, self.interop):
            directory.mkdir(parents=True)
        core = (ROOT / "native/include/khaoz/khaoz_core.h").read_text()
        includes = []
        write_lf(self.root / "native/areas.txt", "core core\nworld test_domain\n")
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
        write_lf(self.interop / "KhaozNative.World.g.cs", "")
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

    def test_lists_optional_domains_once_in_stable_order(self):
        write_lf(self.root / "native/areas.txt",
                 "core core\nworld physics\nshape physics\nwindow platform\ndraw gpu\n")
        result = self.run_guard("--list-domains")
        self.assert_passed(result)
        self.assertEqual(result.stdout.strip(), "gpu;physics;platform")

    def test_candidate_preflight_matches_gpu_manifest(self):
        guard = runpy.run_path(str(GUARD))
        path = self.root / "CppNativeExports.cs"
        pipeline = "khaoz_gpu_graphics_pipeline_create"
        manifest = {"khaoz_gpu_device_create", pipeline}
        write_lf(path, f"static string[] Required = [nameof(khaoz_gpu_device_create), nameof({pipeline}),];\n")
        guard["compare"]("candidate GPU preflight", manifest, guard["candidate_gpu_exports"](path))
        write_lf(path, "static string[] Required = [nameof(khaoz_gpu_device_create),];\n")
        with self.assertRaises(ValueError):
            guard["compare"]("candidate GPU preflight", manifest, guard["candidate_gpu_exports"](path))

    def test_gpu_dynamic_offset_refusal_wire_layout(self):
        native = ROOT / "native"
        gpu_header = self.headers / "khaoz_gpu.h"
        header = (native / "include/khaoz/khaoz_gpu.h").read_text()
        write_lf(gpu_header, header)
        with (self.root / "native/areas.txt").open("a", newline="\n") as manifest:
            manifest.write("gpu gpu\n")
        with (self.headers / "khaoz_native.h").open("a", newline="\n") as umbrella:
            umbrella.write('#include "khaoz_gpu.h"\n')
        write_lf(self.exports / "gpu.txt", (native / "exports/gpu.txt").read_text())
        for name in ("KhaozNative.Gpu.g.cs", "NativeGpuApi.cs"):
            write_lf(self.interop / name, (native / "managed" / name).read_text())

        self.assert_passed(self.run_guard("--source"))
        fields = "    uint32_t range_offset;\n    uint32_t caller_offset;"
        self.assertIn(fields, header)
        for mutation in ("    uint32_t caller_offset;\n    uint32_t range_offset;",
                         "    uint64_t range_offset;\n    uint32_t caller_offset;"):
            with self.subTest(mutation=mutation):
                write_lf(gpu_header, header.replace(fields, mutation, 1))
                self.assert_rejected(self.run_guard("--source"), "gpu-refusal-layout")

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

    def test_global_vendor_names_are_rejected_in_headers_and_bindings(self):
        cases = ("JPH_Name", "VkThing", "VK_NAME", "vkCreateThing", "volkThing", "VmaThing",
                 "MTLDevice", "CAMetalLayer", "NSObject", "SDL_Event", "ma_device",
                 "stbi_load", "ogg_packet", "vorbis_info")
        paths = (self.headers / "khaoz_world.h", self.interop / "KhaozNative.World.g.cs")
        self.assert_passed(self.run_guard("--source"))
        for path in paths:
            original = path.read_text()
            for name in cases:
                with self.subTest(path=path.name, name=name):
                    write_lf(path, original + f"#define KHAOZ_TEST {name}\n")
                    try:
                        self.assert_rejected(self.run_guard("--source"), "vendor-declaration")
                    finally:
                        write_lf(path, original)

    def test_rejects_unlisted_public_conditionals(self):
        world = self.headers / "khaoz_world.h"
        clean = world.read_text()
        bridge = self.headers / "khaoz_platform_bridge.h"
        self.assert_passed(self.run_guard("--source"))
        for opening, content, extra in (
            ("#ifdef __linux__", "typedef int EMotionType;", None),
            ("#if defined(_WIN32) /*\n*/ || defined(UNLISTED)", "typedef int khaoz_test_alias;", None),
            ("/* prefix */ %:ifde\\\nf UNLISTED", "typedef int khaoz_test_alias;", None),
            ("??=ifde??/\nf UNLISTED", "typedef int khaoz_test_alias;", None),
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
            (prefix + b"\t */\n", len(prefix)),
            (prefix + b"\v */\n", len(prefix)),
        ):
            with self.subTest(source=source):
                header.write_bytes(source)
                result = self.run_guard("--source")
                self.assert_rejected(result, str(header))
                self.assertRegex(result.stderr, rf"\boffset={offset}\b")

    def test_windows_dllexport_is_fixture_only(self):
        header = self.headers / "khaoz_core.h"
        clean = header.read_text()
        self.assert_passed(self.run_guard("--source"))
        fixture = (
            "#if defined(KHAOZ_NATIVE_FIXTURE_BUILD)\n"
            "#define KHAOZ_API __declspec(dllexport)\n"
            "#else\n#define KHAOZ_API\n#endif\n"
        )
        self.assertIn(fixture, clean)
        for replacement in (
            "#define KHAOZ_API __declspec(dllexport)\n",
            fixture.replace("#else\n#define KHAOZ_API\n", "#else\n#define KHAOZ_API __declspec(dllexport)\n"),
        ):
            with self.subTest(replacement=replacement):
                write_lf(header, clean.replace(fixture, replacement))
                self.assert_rejected(self.run_guard("--source"), "public-dllexport")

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

    def test_every_token_kind_has_a_number_of_its_own(self):
        with (self.root / "native/areas.txt").open("a", newline="\n") as areas:
            areas.write("worldstore test_domain\n")
        with (self.headers / "khaoz_native.h").open("a", newline="\n") as umbrella:
            umbrella.write('#include "khaoz_worldstore.h"\n')
        for path in (self.headers / "khaoz_worldstore.h", self.exports / "worldstore.txt",
                     self.interop / "KhaozNative.Worldstore.g.cs"):
            write_lf(path, "")
        world = "native/src/abi/worldstore_tokens.hpp"
        for path in (world, "native/src/physics/world/handle_table.hpp"):
            (self.root / path).parent.mkdir(parents=True)
            write_lf(self.root / path, (ROOT / path).read_text(encoding="utf-8"))
        self.assert_passed(self.run_guard("--source"))
        source = (ROOT / world).read_text(encoding="utf-8")
        opening = "enum class token_kind : uint64_t {\n"
        for member, reason in (("copied = 0x5700008000000000ULL", "copied share 0x5700008000000000"),
                               ("in_physics = 0x5740004000000000ULL", "physics kind constraint"),
                               ("counting = 0x5740008000000001ULL", "bits 0 to 35"),
                               ("implied", "a number of its own")):
            with self.subTest(member):
                write_lf(self.root / world, source.replace(opening, f"{opening}    {member},\n"))
                result = self.run_guard("--source")
                self.assert_rejected(result, "token-kind")
                self.assertIn(reason, result.stderr)

    def test_linked_exports_match_selected_domains(self):
        system = platform.system()
        arch = "arm64" if platform.machine() in {"aarch64", "arm64"} else "x64"
        rid = ("osx" if system == "Darwin" else "linux") + "-" + arch
        lib = self.root / ("fixture.dylib" if system == "Darwin" else "fixture.so")
        source = self.root / "fixture.c"
        functions = "unsigned khaoz_native_abi_version(void) {return 6u;}\n"
        functions += "unsigned khaoz_last_error_message(char* p, unsigned n) {(void)p;(void)n;return 0u;}\n"
        compiler = os.environ.get("CC", "cc")
        build = [compiler, "-dynamiclib" if system == "Darwin" else "-shared", "-fPIC", source, "-o", lib]
        source.write_text(functions)
        subprocess.run(build, check=True, capture_output=True)
        self.assert_passed(self.run_guard("--binary", rid, lib))
        domain = ("--domains", "test_domain")
        (self.exports / "world.txt").write_text("khaoz_test_world\n")
        self.assert_rejected(self.run_guard("--binary", rid, lib, *domain), "khaoz_test_world")
        required = (*domain, "--require-domains")
        self.assert_rejected(self.run_guard("--binary", rid, lib, *required), "khaoz_test_world")

        functions += "void khaoz_test_world(void) {}\n"
        source.write_text(functions)
        subprocess.run(build, check=True, capture_output=True)
        self.assert_passed(self.run_guard("--binary", rid, lib, *domain))
        self.assert_rejected(self.run_guard("--binary", rid, lib), "khaoz_test_world")

        source.write_text(functions + "void extra_export(void) {}\n")
        subprocess.run(build, check=True, capture_output=True)
        self.assert_rejected(self.run_guard("--binary", rid, lib, *domain), "extra_export")
        self.assert_passed(self.run_guard("--binary", rid, lib, *required))

        with (self.root / "native/areas.txt").open("a", newline="\n") as manifest:
            manifest.write("canvas render\nworldmath worlddata\n")
        (self.exports / "canvas.txt").write_text("")
        (self.exports / "worldmath.txt").write_text("khaoz_worldmath_sinf\n")
        self.assert_rejected(self.run_guard("--binary", rid, lib, "--domains", "render"), "khaoz_worldmath_sinf")
        source.write_text(functions + "float khaoz_worldmath_sinf(float x) {return x;}\n")
        subprocess.run(build, check=True, capture_output=True)
        self.assert_rejected(self.run_guard("--binary", rid, lib, *domain), "khaoz_worldmath_sinf")
        for selected in ("render", "worlddata", "render;worlddata"):
            with self.subTest(selected=selected):
                self.assert_passed(self.run_guard("--binary", rid, lib, "--domains", f"{selected};test_domain"))


class WindowsExportTests(unittest.TestCase):
    def test_reads_exports_with_visual_studio_dumpbin_off_path(self):
        with tempfile.TemporaryDirectory() as scratch:
            tools = Path(scratch) / "Microsoft Visual Studio"
            installer = tools / "Installer/vswhere.exe"
            instance = tools / "2022/BuildTools"
            dumpbin = instance / "VC/Tools/MSVC/14.42.1/bin/Hostx64/x64/dumpbin.exe"
            for tool in (installer, dumpbin):
                tool.parent.mkdir(parents=True)
                tool.touch()

            def run_tool(program, *arguments):
                if Path(program) == installer:
                    pattern = arguments[arguments.index("-find") + 1].replace("\\", "/")
                    return "\n".join(str(match) for match in instance.glob(pattern))
                if Path(program) == dumpbin:
                    return "    ordinal hint RVA      name\n\n          1    0 00001000 khaoz_native_abi_version\n"
                raise FileNotFoundError(program)

            binary_exports = runpy.run_path(str(GUARD))["binary_exports"]
            windows = SimpleNamespace(name="nt", environ={"ProgramFiles(x86)": scratch})
            search_path = SimpleNamespace(which=lambda _: None)
            with patch.dict(binary_exports.__globals__, {"os": windows, "shutil": search_path, "tool_output": run_tool}):
                self.assertEqual(binary_exports("win-x64", "fixture.dll"), {"khaoz_native_abi_version"})

    def parse_row(self, row):
        binary_exports = runpy.run_path(str(GUARD))["binary_exports"]
        output = f"    ordinal hint RVA      name\n\n{row}\n\n  Summary\n"
        with patch.dict(binary_exports.__globals__, {"tool_output": lambda *_: output}):
            return binary_exports("win-x64", "fixture.dll")

    def test_accepts_named_export_with_a_symbol_annotation(self):
        direct = "          1    0 00001000 khaoz_native_abi_version"
        expected = {"khaoz_native_abi_version"}
        self.assertEqual(self.parse_row(direct), expected)
        self.assertEqual(self.parse_row(direct + " = khaoz_native_abi_version"), expected)

    def test_rejects_forwarded_export(self):
        with self.assertRaisesRegex(ValueError, "forwarded PE export"):
            self.parse_row("          1    0          khaoz_native_abi_version (forwarded to backend.version)")

    def test_rejects_ordinal_only_export(self):
        with self.assertRaisesRegex(ValueError, "ordinal-only PE export"):
            self.parse_row("          1      00001000 [NONAME]")


if __name__ == "__main__":
    unittest.main()

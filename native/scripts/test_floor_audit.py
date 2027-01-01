"""Ship baseline and refusal cases for the production ISA and ELF note checks."""

import contextlib
from pathlib import Path
import struct
import sys
import tempfile
import unittest
from unittest.mock import patch

from native_isa import audit_target_flags
from native_runtime_floor import inspect_runtime, linux, macos, tool

CASES = {
    "linux-x64": (("-march=x86-64", "-msse2", "-mfpmath=sse", "-m64"),
                  ("-msse3", "-mavx2", "-mfma", "-mbmi2", "-mxop", "-mfoo", "-march=x86-64-v2", "-mtune=znver4")),
    "linux-arm64": (("-march=armv8-a",), ("-march=armv8-a+sve", "-march=armv8.2-a", "-mcpu=neoverse-v1", "+lse")),
    "osx-arm64": (("-arch", "arm64", "-march=armv8-a", "-mmacosx-version-min=15.0"),
                  ("-march=armv8.2-a+sve", "-mcpu=apple-m4", "+sme2")),
    "win-x64": (("/arch:SSE2",), ("/arch:AVX2", "-arch:AVX512")),
}


def entry(source, options):
    return {"file": source, "arguments": ["cc", *options, "-c", source]}


class FloorAuditTests(unittest.TestCase):
    def test_runtime_audit_refusal_includes_the_binary_tool_diagnostic(self):
        diagnostic = "invalid ELF note alignment"
        script = "import os, sys; print(os.environ['KE_FLOOR_FIXTURE_STDERR'], file=sys.stderr); sys.exit(1)"
        with patch.dict("os.environ", {"KE_FLOOR_FIXTURE_STDERR": diagnostic}):
            with self.assertRaises(ValueError) as refusal:
                tool(sys.executable, "-c", script)
        self.assertIn(diagnostic, str(refusal.exception))

    def test_audits_baseline_and_refuses_above_floor_flags_in_separate_targets(self):
        for rid, (baseline, rejected) in CASES.items():
            core = entry("src/abi/core.cpp", baseline)
            vendor = entry("third_party/vendor/src/vendor.c", baseline)
            with self.subTest(rid=rid):
                audit_target_flags(rid, [core, vendor])
                for flag in rejected:
                    with self.subTest(flag=flag), self.assertRaises(ValueError):
                        audit_target_flags(rid, [core, entry(vendor["file"], (*baseline, flag))])

    def test_fails_closed_on_indirect_options(self):
        for rid, flags in (
            ("linux-x64", ("-target", "x86_64h-unknown-linux-gnu")),
            ("linux-x64", ("--target=x86_64-unknown-linux-gnu+avx",)),
            ("linux-x64", ("-Xclang=-target-feature", "-Xclang=+avx")),
            ("linux-x64", ("@target.rsp",)),
            ("osx-arm64", ("--", "@target.rsp")),
            ("osx-arm64", ("--config=x.cfg",)),
            ("osx-arm64", ("--config-user-dir", "x")),
            ("osx-arm64", ("-Xarch_arm64", "-mcpu=apple-m4")),
            ("osx-arm64", ("-Xclang", "-target-feature", "-Xclang", "+sme2")),
            ("win-x64", ("/clang:-mxop",)),
            ("win-x64", ("-clang:-mxop",)),
            ("win-x64", ("@target.rsp",)),
            ("win-x64", ("--", "/arch:AVX2")),
        ):
            baseline = CASES[rid][0]
            with self.subTest(rid=rid, flags=flags), self.assertRaises(ValueError):
                audit_target_flags(rid, [entry("domain.cpp", (*baseline, *flags))])

    def test_accepts_only_generated_macos_precompiled_header_paths(self):
        directory = Path(__file__).resolve().parent / "build"
        target = directory / "CMakeFiles" / "native.dir"
        baseline = CASES["osx-arm64"][0]
        header_path = str(target / "cmake_pch.hxx")
        header = ("-Xclang", "-include", "-Xclang", header_path)
        compiled = ("-Xclang", "-include-pch", "-Xclang", str(target / "cmake_pch.hxx.pch"))
        generator = entry(str(target / "cmake_pch.hxx.cxx"), (*baseline, "-Xclang", "-emit-pch", *header))
        generator.update(directory=str(directory), output=str(target / "cmake_pch.hxx.pch"))
        consumer = entry("library.cpp", (*baseline, *compiled, *header))
        consumer.update(directory=str(directory), output=str(target / "library.cpp.o"))
        audit_target_flags("osx-arm64", [generator, consumer])
        for folder, accepted in (("native_header_1.dir", True), ("other_header_1.dir", False), ("native_header_1.dir/CMakeFiles/native.dir", False)):
            with self.subTest(folder):
                moved = [str(argument).replace("native.dir/cmake_pch", f"{folder}/cmake_pch") for argument in consumer["arguments"]]
                with contextlib.nullcontext() if accepted else self.assertRaises(ValueError):
                    audit_target_flags("osx-arm64", [generator, {**consumer, "arguments": moved}])
        consumer["arguments"][consumer["arguments"].index(header_path)] = str(directory / "external.hpp")
        with self.assertRaises(ValueError):
            audit_target_flags("osx-arm64", [generator, consumer])

    def test_accepts_two_spellings_of_the_same_generated_pch_directory(self):
        with tempfile.TemporaryDirectory() as scratch:
            directory = Path(scratch).resolve()
            real = directory / "build"
            real.mkdir()
            alias = directory / "alias"
            alias.symlink_to(real, target_is_directory=True)
            target = alias / "CMakeFiles" / "native.dir"
            baseline = CASES["osx-arm64"][0]
            header = ("-Xclang", "-include", "-Xclang", str(target / "cmake_pch.hxx"))
            generator = entry(str(target / "cmake_pch.hxx.cxx"), (*baseline, "-Xclang", "-emit-pch", *header))
            generator.update(directory=str(real), output="CMakeFiles/native.dir/cmake_pch.hxx.pch")
            audit_target_flags("osx-arm64", [generator])

    def test_accepts_the_apple_clang_timestamp_option_for_jolt_only(self):
        directory = Path(__file__).resolve().parent / "build"
        baseline = CASES["osx-arm64"][0]
        row = entry("library.cpp", (*baseline, "-Xclang", "-fno-pch-timestamp"))
        row.update(directory=str(directory), output="CMakeFiles/Jolt.dir/library.cpp.o")
        audit_target_flags("osx-arm64", [row])
        row["output"] = "CMakeFiles/native.dir/library.cpp.o"
        with self.assertRaises(ValueError):
            audit_target_flags("osx-arm64", [row])

    def test_requires_baseline_evidence_for_each_production_rid(self):
        for rid in CASES:
            for entries in ([], [entry("baseline.cpp", ())]):
                with self.subTest(rid=rid, entries=entries), self.assertRaises(ValueError):
                    audit_target_flags(rid, entries)

    def test_tokenizes_windows_path_and_quotes_before_inspecting_options(self):
        command = r'"C:\Program Files\MSVC\cl.exe" "/arch:SSE2" /c "C:\Native Sources\core.cpp"'
        row = {"file": r"C:\Native Sources\core.cpp", "command": command}
        audit_target_flags("win-x64", [row])
        row["command"] += ' "@C:\\Native Sources\\flags.rsp"'
        with self.assertRaises(ValueError):
            audit_target_flags("win-x64", [row])

    def test_worldmath_requires_the_pinned_static_precise_x64_compiler_invocation(self):
        build = Path(__file__).resolve().parent
        clang = (build / "llvm/bin/clang-cl.exe").resolve()
        source = "third_party/core-math/src/binary32/sin/sinf.c"
        output = "CMakeFiles/khaoz_core_math.dir/source files/sinf.c.obj"
        baseline = ["/MT", "/clang:-std=gnu11", "/clang:-march=x86-64", "/clang:-fno-fast-math", "/clang:-ffp-contract=off"]
        dependency_flags = ["-clang:-MD", f"-clang:-MT{output}", f"-clang:-MF{output}.d"]
        row = {"file": source, "directory": str(build / "worldmath-core-math"), "output": output,
               "arguments": [str(clang), *baseline, *dependency_flags, "/c", "--", source]}
        self.assertEqual(audit_target_flags("win-x64", [row], clang_cl=clang), ["/arch:sse2"])
        for flag in ("/MD", "/fp:fast", "/clang:-march=x86-64-v2", "/clang:-ffp-contract=fast",
                     "-clang:-MP", "-clang:-MMD", "-clang:-std=c11", "-clang:-std=gnu17"):
            rejected = {**row, "arguments": [*row["arguments"][:-2], flag, "--", source]}
            with self.subTest(flag=flag), self.assertRaises(ValueError):
                audit_target_flags("win-x64", [rejected], clang_cl=clang)
        for index, wrong_flag in ((1, "-clang:-MTwrong.obj"), (2, "-clang:-MF../outside.d"),
                                  (2, "-clang:-MF"), (0, "-clang:-MT" + output)):
            wrong_dependencies = dependency_flags.copy()
            wrong_dependencies[index] = wrong_flag
            rejected = {**row, "arguments": [str(clang), *baseline, *wrong_dependencies, "/c", "--", source]}
            with self.subTest(flag=wrong_flag), self.assertRaises(ValueError):
                audit_target_flags("win-x64", [rejected], clang_cl=clang)
        for tail in (["--", "different.c"], ["--", source, "/arch:AVX2"]):
            rejected = {**row, "arguments": [*row["arguments"][:-2], *tail]}
            with self.subTest(tail=tail), self.assertRaises(ValueError):
                audit_target_flags("win-x64", [rejected], clang_cl=clang)
        with self.assertRaises(ValueError):
            audit_target_flags("win-x64", [row], clang_cl=build / "different/clang-cl.exe")

    def test_the_pose_sub_build_compiles_with_exactly_its_listed_options(self):
        build = Path(__file__).resolve().parent
        clang = (build / "llvm/bin/clang-cl.exe").resolve()
        source = "src/render/animation/pose_passes_fma.cpp"
        output = "CMakeFiles/khaoz_pose_passes.dir/__/pose_passes_fma.cpp.obj"
        listed = ["/DWIN32", "/D_WINDOWS", "/EHsc", "/O2", "/Ob2", "/DNDEBUG", "-std:c++20", "-MT", "-Z7", "/W4", "/WX",
                  "/permissive-", "/clang:-march=x86-64", "/clang:-fno-fast-math", "/clang:-ffp-contract=off"]
        structural = ["/nologo", "-TP", r"-IC:\build\source\native\src", "-clang:-MD", f"-clang:-MT{output}",
                      f"-clang:-MF{output}.d", "/Fdpose.pdb"]

        def row(options):
            return {"file": source, "directory": str(build / "render-pose-passes"), "output": output,
                    "arguments": [str(clang), *options, *structural, "/c", "--", source]}

        self.assertEqual(audit_target_flags("win-x64", [row(listed)], clang_cl=clang), ["/arch:sse2"])
        refused = [[*listed, option] for option in ("/arch:AVX2", "/fp:precise", "/MD", "/GL", "/DKHAOZ_OTHER",
                                                    "/clang:-std=gnu11", "/clang:-mfma", "/clang:-march=x86-64-v3")]
        refused += [[option for option in listed if option != dropped] for dropped in listed]
        for options in refused:
            with self.subTest(options=options), self.assertRaises(ValueError):
                audit_target_flags("win-x64", [row(options)], clang_cl=clang)

    def test_allows_no_elf_isa_note_or_the_baseline_x64_note(self):
        for rid, note in (("linux-x64", ""), ("linux-arm64", ""),
                          ("linux-x64", "Properties: x86 ISA needed: x86-64-baseline")):
            with self.subTest(rid=rid, note=note):
                self.inspect_linux(rid, note=note)

    def test_refuses_above_floor_elf_notes_and_runtime_requirements(self):
        for rid, note in (("linux-x64", "x86-64-v2"), ("linux-arm64", "x86-64-baseline")):
            with self.subTest(rid=rid, note=note), self.assertRaises(ValueError):
                self.inspect_linux(rid, note=f"Properties: x86 ISA needed: {note}")
        for dependency, glibc in (("libstdc++.so.6", "2.28"), ("libgcc_s.so.1", "2.28"), ("libc.so.6", "2.29")):
            with self.subTest(dependency=dependency, glibc=glibc), self.assertRaises(ValueError):
                self.inspect_linux("linux-x64", dependency=dependency, glibc=glibc)

    def test_linux_requires_libc_beside_an_allowed_extension(self):
        def imports(*names):
            return "\n".join(f"(NEEDED) Shared library: [{name}]" for name in names)

        for dependencies in (("libc.so.6", "libpthread.so.0"), ("libpthread.so.0",)):
            with self.subTest(dependencies=dependencies), patch("native_runtime_floor.tool", side_effect=[
                    imports(*dependencies), "Version needs section\n Name: GLIBC_2.28", ""]):
                if "libc.so.6" in dependencies:
                    self.assertEqual(linux("linux-x64", "fixture.so")["dependencies"], list(dependencies))
                else:
                    with self.assertRaises(ValueError):
                        linux("linux-x64", "fixture.so")

    def test_macos_requires_libsystem_beside_libcxx(self):
        system = "/usr/lib/libSystem.B.dylib"
        commands = self.macho_commands()
        with tempfile.TemporaryDirectory() as temp:
            library = Path(temp) / "fixture.dylib"
            library.write_bytes(self.macho_file(commands))
            self.assertIn(system, macos(library)["dependencies"])
            library.write_bytes(self.macho_file([commands[0], commands[-1]]))
            with self.assertRaises(ValueError):
                macos(library)

    def test_macos_gpu_accepts_its_frameworks_at_the_deployment_floor(self):
        imports = [
            "/System/Library/Frameworks/Foundation.framework/Versions/C/Foundation",
            "/System/Library/Frameworks/Metal.framework/Versions/A/Metal",
            "/usr/lib/libobjc.A.dylib",
        ]
        commands = self.macho_commands() + [self.dylib(0xc, path) for path in imports]
        with tempfile.TemporaryDirectory() as temp:
            library = Path(temp) / "fixture.dylib"
            library.write_bytes(self.macho_file(commands))
            result = inspect_runtime("osx-arm64", library, ["gpu"])
            self.assertEqual(result["minimum_os"], "15.0")
            self.assertTrue(set(imports).issubset(result["dependencies"]))
            with self.assertRaises(ValueError):
                inspect_runtime("osx-arm64", library, [])

    def test_macos_accounts_for_every_dylib_load_directive(self):
        extension = "/usr/lib/libz.1.dylib"
        commands = self.macho_commands()
        with tempfile.TemporaryDirectory() as temp:
            library = Path(temp) / "fixture.dylib"
            for command in (0x0c, 0x80000018, 0x8000001f, 0x80000023, 0x20):
                with self.subTest(command=command):
                    library.write_bytes(self.macho_file([*commands, self.dylib(command, extension)]))
                    self.assertIn(extension, macos(library)["dependencies"])
            library.write_bytes(self.macho_file([*commands, self.dylib(0x0d, "@rpath/fixture.dylib")]))
            self.assertEqual(macos(library)["dependencies"],
                             ["/usr/lib/libc++.1.dylib", "/usr/lib/libSystem.B.dylib"])
            for command in (0x10, 0x8000001c, 0xff):
                with self.subTest(command=command), self.assertRaises(ValueError):
                    library.write_bytes(self.macho_file([*commands, self.dylib(command, extension)]))
                    macos(library)

    def test_macos_checks_the_command_table_envelope(self):
        baseline = self.macho_commands()
        with tempfile.TemporaryDirectory() as temp:
            library = Path(temp) / "fixture.dylib"
            library.write_bytes(self.macho_file(baseline))
            self.assertEqual(macos(library)["minimum_os"], "15.0")
            for fault, image in (
                ("partial command header", self.macho_file(baseline + [struct.pack("<I", 0x1b)])),
                ("table beyond EOF", self.macho_file(baseline, size=sum(map(len, baseline)) + 8)),
                ("too few commands", self.macho_file(baseline, count=len(baseline) - 1)),
                ("too many commands", self.macho_file(baseline, count=len(baseline) + 1)),
                ("short command size", self.macho_file(baseline + [struct.pack("<II", 0x1b, 4)])),
                ("command beyond table", self.macho_file(baseline + [struct.pack("<II", 0x1b, 16)])),
            ):
                with self.subTest(fault=fault), self.assertRaises(ValueError):
                    library.write_bytes(image)
                    macos(library)

    def test_macos_checks_the_build_version_tool_table(self):
        baseline = self.macho_commands()
        with tempfile.TemporaryDirectory() as temp:
            library = Path(temp) / "fixture.dylib"
            library.write_bytes(self.macho_file(baseline))
            self.assertEqual(macos(library)["minimum_os"], "15.0")
            for malformed in (
                struct.pack("<4I", 0x32, 16, 1, 15 << 16),
                struct.pack("<6I", 0x32, 24, 1, 15 << 16, 0, 1),
                struct.pack("<8I", 0x32, 32, 1, 15 << 16, 0, 0, 3, 1),
            ):
                with self.subTest(command=malformed), self.assertRaises(ValueError):
                    library.write_bytes(self.macho_file([*baseline[:-1], malformed]))
                    macos(library)

    def test_macos_requires_the_dylib_name_and_nul_inside_the_command(self):
        extension = "/usr/lib/libz.1.dylib"
        baseline = self.macho_commands()
        with tempfile.TemporaryDirectory() as temp:
            library = Path(temp) / "fixture.dylib"
            library.write_bytes(self.macho_file([self.dylib(0xc, extension), *baseline]))
            self.assertIn(extension, macos(library)["dependencies"])
            for command in (
                struct.pack("<6I", 0xc, 32, 24, 0, 0, 0) + b"/usr/lib",
                struct.pack("<6I", 0xc, 24, 24, 0, 0, 0),
                struct.pack("<4I", 0xc, 16, 8, 0),
            ):
                with self.subTest(command=command), self.assertRaises(ValueError):
                    library.write_bytes(self.macho_file([command, *baseline]))
                    macos(library)

    @staticmethod
    def macho_file(commands, *, count=None, size=None):
        table = b"".join(commands)
        return struct.pack("<8I", 0xfeedfacf, 0x0100000c, 0, 6,
                           len(commands) if count is None else count,
                           len(table) if size is None else size, 0, 0) + table

    @staticmethod
    def dylib(command, name):
        payload = name.encode() + b"\0"
        payload += bytes(-len(payload) % 8)
        return struct.pack("<6I", command, 24 + len(payload), 24, 0, 0, 0) + payload

    @classmethod
    def macho_commands(cls):
        return [
            cls.dylib(0xc, "/usr/lib/libc++.1.dylib"),
            cls.dylib(0xc, "/usr/lib/libSystem.B.dylib"),
            struct.pack("<8I", 0x32, 32, 1, 15 << 16, 0, 1, 3, 1),
        ]

    @staticmethod
    def inspect_linux(rid, note="", dependency="libc.so.6", glibc="2.28"):
        dependencies = {"libc.so.6", dependency}
        with patch("native_runtime_floor.tool", side_effect=[
                "\n".join(f"(NEEDED) Shared library: [{name}]" for name in sorted(dependencies)),
                f"Version needs section\n Name: GLIBC_{glibc}", note]):
            return linux(rid, "fixture.so")


if __name__ == "__main__":
    unittest.main()

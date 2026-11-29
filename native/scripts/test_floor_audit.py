#!/usr/bin/env python3
"""Check runtime-floor decisions against platform tool output."""

import runpy
import unittest
from pathlib import Path

AUDIT = runpy.run_path(str(Path(__file__).with_name("check-runtime-floor.py")))
ELF = """\
  Class:                             ELF64
  Type:                              DYN (Shared object file)
  Machine:                           Advanced Micro Devices X86-64
 0x0000000000000001 (NEEDED)             Shared library: [libc.so.6]
 0x0010:   Name: GLIBC_2.28  Flags: none  Version: 2
      Properties: x86 ISA needed: x86-64-baseline
"""
MACH_HEADER = """\
      magic  cputype cpusubtype  caps    filetype ncmds sizeofcmds      flags
MH_MAGIC_64    ARM64        ALL  0x00       DYLIB    17       1344   NOUNDEFS
"""
MACH_LOADS = """\
      cmd LC_BUILD_VERSION
  cmdsize 32
 platform 1
    minos 15.0
      sdk 26.5
      cmd LC_ID_DYLIB
     name @rpath/libkhaoz_native.dylib (offset 24)
      cmd LC_LOAD_DYLIB
     name /usr/lib/libc++.1.dylib (offset 24)
      cmd LC_LOAD_DYLIB
     name /usr/lib/libSystem.B.dylib (offset 24)
"""
PE_HEADER = """\
FILE HEADER VALUES
            8664 machine (x64)
                     DLL
             20B magic # (PE32+)
"""
PE_DEPS = """\
  Image has the following dependencies:

    KERNEL32.dll
"""

ELF_WITHOUT_ISA_NOTE = ELF.split("      Properties:", 1)[0]
ARM_ELF = ELF_WITHOUT_ISA_NOTE.replace("Advanced Micro Devices X86-64", "AArch64")


def compile_entry(file, options):
    return {"file": file, "arguments": ["cc", *options, "-c", file]}


class FloorAuditRejectsWrongArchOrUnexpectedRuntime(unittest.TestCase):
    def test_linux_accepts_baseline_for_each_rid(self):
        for rid, metadata in [
            ("linux-x64", ELF),
            ("linux-arm64", ELF.replace("Advanced Micro Devices X86-64", "AArch64")
                             .replace("      Properties: x86 ISA needed: x86-64-baseline\n", "")),
        ]:
            with self.subTest(rid=rid):
                AUDIT["audit_linux"](rid, metadata)

    def test_linux_refuses_unsupported_metadata(self):
        for original, replacement in [
            ("Advanced Micro Devices X86-64", "AArch64"),
            ("x86-64-baseline", "x86-64-v2"),
            ("GLIBC_2.28", "GLIBC_2.29"),
            ("GLIBC_2.28", "GLIBC_ABI_DT_RELR"),
            ("[libc.so.6]", "[libc.so.6]\n (NEEDED) Shared library: [libstdc++.so.6]"),
            ("[libc.so.6]", "[libc.so.6]\n (NEEDED) Shared library: [libgcc_s.so.1]"),
        ]:
            with self.subTest(replacement=replacement), self.assertRaises(ValueError):
                AUDIT["audit_linux"]("linux-x64", ELF.replace(original, replacement))

    def test_macos_accepts_exact_deployment_and_system_runtime(self):
        AUDIT["audit_macos"](MACH_HEADER, MACH_LOADS)

    def test_macos_refuses_unsupported_metadata(self):
        for header, loads in [
            (MACH_HEADER.replace("ARM64", "X86_64"), MACH_LOADS),
            (MACH_HEADER.replace("ALL", "E"), MACH_LOADS),
            (MACH_HEADER, MACH_LOADS.replace("minos 15.0", "minos 15.1")),
            (MACH_HEADER, MACH_LOADS.replace("platform 1", "platform 2")),
            (MACH_HEADER, MACH_LOADS.replace("/usr/lib/libc++.1.dylib", "@rpath/libc++.1.dylib")),
            (MACH_HEADER, MACH_LOADS + "      cmd LC_LOAD_WEAK_DYLIB\n     name @rpath/other.dylib (offset 24)\n"),
        ]:
            with self.subTest(header=header, loads=loads), self.assertRaises(ValueError):
                AUDIT["audit_macos"](header, loads)

    def test_windows_accepts_x64_with_system_imports(self):
        AUDIT["audit_windows"](PE_HEADER, PE_DEPS)

    def test_windows_refuses_unsupported_metadata(self):
        for header, dependencies in [
            (PE_HEADER.replace("8664 machine (x64)", "AA64 machine (ARM64)"), PE_DEPS),
            (PE_HEADER, PE_DEPS + "    MSVCP140.dll\n"),
            (PE_HEADER, PE_DEPS + "    VCRUNTIME140.dll\n"),
            (PE_HEADER, PE_DEPS + "    ucrtbase.dll\n"),
            (PE_HEADER, PE_DEPS + "    api-ms-win-crt-runtime-l1-1-0.dll\n"),
            (PE_HEADER, PE_DEPS + "  Image has the following delay load dependencies:\n    private.dll\n"),
        ]:
            with self.subTest(header=header, dependencies=dependencies), self.assertRaises(ValueError):
                AUDIT["audit_windows"](header, dependencies)

    def test_compile_commands_reject_above_floor_even_with_clean_metadata(self):
        cases = [
            ("linux-x64", ("-march=x86-64", "-msse2"), ("-msse3", "-mssse3", "-msse4.2", "-mavx2",
             "-mfma", "-mbmi2", "-mf16c", "-mlzcnt", "-mpopcnt", "-mxop", "-mfoo", "-march=x86-64-v2",
             "-mtune=znver4")),
            ("linux-arm64", ("-march=armv8-a+simd",),
             ("-march=armv8-a+sve", "-march=armv8.2-a", "-mcpu=neoverse-v1", "+lse")),
            ("osx-arm64", ("-arch", "arm64"),
             ("-march=armv8.2-a+sve", "-mcpu=apple-m4", "+sme2")),
            ("win-x64", ("/arch:SSE2",), ("/arch:AVX2", "-arch:AVX512")),
        ]
        for rid, baseline, higher in cases:
            clean = compile_entry("baseline.cpp", baseline)
            with self.subTest(rid=rid, control="baseline"):
                if rid == "linux-x64":
                    AUDIT["audit_linux"](rid, ELF_WITHOUT_ISA_NOTE)
                elif rid == "linux-arm64":
                    AUDIT["audit_linux"](rid, ARM_ELF)
                elif rid == "osx-arm64":
                    AUDIT["audit_macos"](MACH_HEADER, MACH_LOADS)
                else:
                    AUDIT["audit_windows"](PE_HEADER, PE_DEPS)
                AUDIT["audit_target_flags"](rid, [clean, compile_entry("second.c", baseline)])
            for option in higher:
                with self.subTest(rid=rid, option=option), self.assertRaises(ValueError):
                    AUDIT["audit_target_flags"](rid, [clean, compile_entry("second.c", (*baseline, option))])

    def test_refuses_forwarded_x64_features_and_suffixed_targets(self):
        baseline = ("-march=x86-64", "-msse2")
        clean = compile_entry("baseline.cpp", baseline)
        AUDIT["audit_target_flags"]("linux-x64", [clean])
        for flags in (
            ("-Xclang", "-target-feature", "-Xclang", "+avx"),
            ("-Xclang=-target-feature", "-Xclang=+avx"),
            ("-target", "x86_64h-unknown-linux-gnu"),
            ("--target=x86_64-unknown-linux-gnu+avx",),
        ):
            with self.subTest(flags=flags), self.assertRaises(ValueError):
                AUDIT["audit_target_flags"]("linux-x64", [clean, compile_entry("second.c", (*baseline, *flags))])

    def test_accepts_release_x64_toolchain_options(self):
        entry = compile_entry("library.cpp", ("-march=x86-64", "-msse2", "-mfpmath=sse", "-m64"))
        AUDIT["audit_target_flags"]("linux-x64", [entry])

    def test_refuses_forwarding_and_indirection_outside_the_build_options(self):
        cases = [
            ("win-x64", ("/arch:SSE2",), (
                ("/clang:-mxop",), ("-clang:-mxop",),
            )),
            ("osx-arm64", ("-arch", "arm64", "-mmacosx-version-min=15.0"), (
                ("--config=x.cfg",), ("--config", "x.cfg"),
                ("--config-system-dir=x",), ("--config-user-dir", "x"),
                ("@missing.rsp",), ("--", "@missing.rsp"),
                ("-Xarch_arm64", "-mcpu=apple-m4"),
                ("-Xarch_arm64", "-mmacosx-version-min=15.0"),
                ("-Xclang", "-target-feature", "-Xclang", "+sme2"),
                ("-Xclang=-include", "external.hpp"),
            )),
        ]
        for rid, baseline, rejected in cases:
            AUDIT["audit_target_flags"](rid, [compile_entry("baseline.cpp", baseline)])
            for flags in rejected:
                with self.subTest(rid=rid, flags=flags), self.assertRaises(ValueError):
                    AUDIT["audit_target_flags"](rid, [compile_entry("second.cpp", (*baseline, *flags))])

    def test_accepts_only_generated_macos_precompiled_header_paths(self):
        directory = Path(__file__).resolve().parent / "build"
        target = directory / "CMakeFiles" / "native.dir"
        baseline = ("-arch", "arm64", "-mmacosx-version-min=15.0")
        header_path = str(target / "cmake_pch.hxx")
        header = ("-Xclang", "-include", "-Xclang", header_path)
        compiled = ("-Xclang", "-include-pch", "-Xclang", str(target / "cmake_pch.hxx.pch"))
        generator = compile_entry(str(target / "cmake_pch.hxx.cxx"), (*baseline, "-Xclang", "-emit-pch", *header))
        generator.update(directory=str(directory), output=str(target / "cmake_pch.hxx.pch"))
        consumer = compile_entry("library.cpp", (*baseline, *compiled, *header))
        consumer.update(directory=str(directory), output=str(target / "library.cpp.o"))
        AUDIT["audit_target_flags"]("osx-arm64", [generator, consumer])
        consumer["arguments"][consumer["arguments"].index(header_path)] = str(directory / "external.hpp")
        with self.assertRaises(ValueError):
            AUDIT["audit_target_flags"]("osx-arm64", [generator, consumer])

    def test_absent_compile_evidence_cannot_use_elf_note_as_proof(self):
        AUDIT["audit_linux"]("linux-x64", ELF)
        for entries in ([], [compile_entry("baseline.cpp", ())]):
            with self.subTest(entries=entries), self.assertRaises(ValueError):
                AUDIT["audit_target_flags"]("linux-x64", entries)


if __name__ == "__main__":
    unittest.main()

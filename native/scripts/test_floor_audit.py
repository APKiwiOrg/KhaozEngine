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


if __name__ == "__main__":
    unittest.main()

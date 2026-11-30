"""Ship baseline and refusal cases for the production ISA and ELF note checks."""

from pathlib import Path
import unittest
from unittest.mock import patch

from native_isa import audit_target_flags
from native_runtime_floor import linux, macos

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
        consumer["arguments"][consumer["arguments"].index(header_path)] = str(directory / "external.hpp")
        with self.assertRaises(ValueError):
            audit_target_flags("osx-arm64", [generator, consumer])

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
        baseline = self.macho_loads((("LC_LOAD_DYLIB", system),))
        with patch("native_runtime_floor.tool", return_value=baseline):
            self.assertIn(system, macos("fixture.dylib")["dependencies"])
        with patch("native_runtime_floor.tool", return_value=self.macho_loads(())), self.assertRaises(ValueError):
            macos("fixture.dylib")

    def test_macos_accounts_for_every_dylib_load_directive(self):
        system = ("LC_LOAD_DYLIB", "/usr/lib/libSystem.B.dylib")
        extension = "/usr/lib/libz.1.dylib"
        for command in ("LC_LOAD_DYLIB", "LC_LOAD_WEAK_DYLIB", "LC_REEXPORT_DYLIB",
                        "LC_LOAD_UPWARD_DYLIB", "LC_LAZY_LOAD_DYLIB"):
            with self.subTest(command=command), patch("native_runtime_floor.tool",
                    return_value=self.macho_loads((system, (command, extension)))):
                self.assertIn(extension, macos("fixture.dylib")["dependencies"])
        for invalid in (("LC_LOAD_FUTURE_DYLIB", extension), ("LC_LOAD_DYLIB", None)):
            with self.subTest(invalid=invalid), patch("native_runtime_floor.tool",
                    return_value=self.macho_loads((system, invalid))), self.assertRaises(ValueError):
                macos("fixture.dylib")

    @staticmethod
    def macho_loads(extra):
        commands = [("LC_LOAD_DYLIB", "/usr/lib/libc++.1.dylib"), *extra]
        loads = [
            f"Load command {index}\n    cmd {command}\ncmdsize 64\n"
            + (f"   name {name} (offset 24)\n" if name else "")
            for index, (command, name) in enumerate(commands)
        ]
        loads.append(f"Load command {len(loads)}\n    cmd LC_BUILD_VERSION\ncmdsize 32\n platform macos\n minos 15.0\n")
        return "fixture.dylib:\n" + "".join(loads)

    @staticmethod
    def inspect_linux(rid, note="", dependency="libc.so.6", glibc="2.28"):
        dependencies = {"libc.so.6", dependency}
        with patch("native_runtime_floor.tool", side_effect=[
                "\n".join(f"(NEEDED) Shared library: [{name}]" for name in sorted(dependencies)),
                f"Version needs section\n Name: GLIBC_{glibc}", note]):
            return linux(rid, "fixture.so")


if __name__ == "__main__":
    unittest.main()

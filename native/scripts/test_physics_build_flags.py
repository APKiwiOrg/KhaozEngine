#!/usr/bin/env python3
"""Check Release floating-point options on each translation unit."""

import runpy
import unittest
from pathlib import Path

AUDIT = runpy.run_path(str(Path(__file__).with_name("check-physics-build-flags.py")))
DETERMINISM = "JPH_CROSS_PLATFORM_DETERMINISTIC"


def windows_entries(extra=()):
    baseline = ('"C:\\Program Files\\MSVC\\cl.exe" -MT /fp:precise '
                f'/D"{DETERMINISM}" /c ')
    return [
        {"file": "first.cpp", "output": "jolt/CMakeFiles/Jolt.dir/first.cpp.obj",
         "command": baseline + "first.cpp"},
        {"file": "second.cpp", "output": "jolt\\CMakeFiles\\Jolt.dir\\second.cpp.obj",
         "command": baseline + "second.cpp"},
        {"file": "native.cpp", "output": "CMakeFiles/khaoz_native_physics_objects.dir/native.cpp.obj",
         "command": baseline + "native.cpp" + "".join(f" {option}" for option in extra)},
        {"file": "fixture.c", "output": "CMakeFiles/khaoz_native_objects.dir/fixture.c.obj",
         "command": "cl.exe -MT /c fixture.c"},
    ]


def linux_entries(*extra):
    return [
        {"file": "native.cpp", "output": f"CMakeFiles/{target}.dir/native.cpp.o",
         "arguments": ["clang++", f"-D{DETERMINISM}", *extra, "-c", "native.cpp"]}
        for target in ("Jolt", "khaoz_native_physics_objects")
    ]


class ReleaseFloatingPointFlags(unittest.TestCase):
    def test_accepts_precise_and_strict_modes_and_excludes_fixture_from_jolt_define(self):
        AUDIT["audit_release_fp"]("win-x64", windows_entries(("/fp:strict",)))

    def test_refuses_one_jolt_command_with_missing_or_undefined_macro(self):
        for replacement in ("", f"/U{DETERMINISM}"):
            with self.subTest(replacement=replacement), self.assertRaises(ValueError):
                entries = windows_entries()
                entries[1]["command"] = entries[1]["command"].replace(f'/D"{DETERMINISM}"', replacement)
                AUDIT["audit_release_fp"]("win-x64", entries)

    def test_refuses_explicit_msvc_contraction_even_with_precise(self):
        for option in ("/fp:contract", "-fp:contract"):
            with self.subTest(option=option), self.assertRaises(ValueError):
                AUDIT["audit_release_fp"]("win-x64", windows_entries((option,)))

    def test_linux_clang_rejects_fast_fp_model_with_explicit_contraction_off(self):
        AUDIT["audit_release_fp"]("linux-x64", linux_entries("-ffp-model=precise", "-ffp-contract=off"))
        with self.assertRaises(ValueError):
            AUDIT["audit_release_fp"]("linux-x64", linux_entries("-ffp-model=fast", "-ffp-contract=off"))

    def test_linux_clang_model_change_resets_previous_contraction_setting(self):
        AUDIT["audit_release_fp"]("linux-x64", linux_entries("-ffp-contract=off", "-ffp-model=strict"))
        with self.assertRaises(ValueError):
            AUDIT["audit_release_fp"]("linux-x64", linux_entries("-ffp-contract=off", "-ffp-model=precise"))

    def test_linux_clang_rejects_fast_optimizations_outside_the_fp_model(self):
        with self.assertRaises(ValueError):
            AUDIT["audit_release_fp"](
                "linux-x64", linux_entries("-ffp-model=precise", "-ffp-contract=off", "-funsafe-math-optimizations"),
            )

    def test_sanitized_jolt_consumers_require_only_the_vptr_exception(self):
        entries = linux_entries("-ffp-contract=off", "-fsanitize=address,undefined")
        with self.assertRaises(ValueError):
            AUDIT["audit_release_fp"]("linux-x64", entries)
        entries[1]["arguments"].append("-fno-sanitize=vptr")
        entries.append({
            "file": "ordinary.cpp",
            "output": "CMakeFiles/khaoz_native_objects.dir/ordinary.cpp.o",
            "arguments": ["clang++", "-fsanitize=address,undefined", "-c", "ordinary.cpp"],
        })
        AUDIT["audit_release_fp"]("linux-x64", entries)
        entries[-1]["arguments"].append("-fno-sanitize=vptr")
        with self.assertRaises(ValueError):
            AUDIT["audit_release_fp"]("linux-x64", entries)

    def test_refuses_broad_undefined_sanitizer_exclusion_on_jolt_consumer(self):
        entries = linux_entries("-ffp-contract=off", "-fsanitize=address,undefined")
        entries[1]["arguments"].append("-fno-sanitize=undefined")
        with self.assertRaises(ValueError):
            AUDIT["audit_release_fp"]("linux-x64", entries)

    def test_refuses_comma_list_vptr_exclusion_on_unrelated_target(self):
        entries = linux_entries("-ffp-contract=off", "-fsanitize=address,undefined")
        entries[1]["arguments"].append("-fno-sanitize=vptr")
        entries.append({
            "file": "ordinary.cpp",
            "output": "CMakeFiles/khaoz_native_objects.dir/ordinary.cpp.o",
            "arguments": ["clang++", "-fsanitize=address,undefined", "-fno-sanitize=alignment,vptr",
                          "-c", "ordinary.cpp"],
        })
        with self.assertRaises(ValueError):
            AUDIT["audit_release_fp"]("linux-x64", entries)

    def test_refuses_jolt_fp_options_on_shared_linux_test_sources(self):
        entries = linux_entries("-ffp-contract=off")
        entries.append({
            "file": "doctest_main.cpp",
            "output": "CMakeFiles/khaoz_native_tests.dir/doctest_main.cpp.o",
            "arguments": ["clang++", "-mfpmath=sse", "-c", "doctest_main.cpp"],
        })
        with self.assertRaises(ValueError):
            AUDIT["audit_release_fp"]("linux-x64", entries)

    def test_jpeg_thumbnail_allows_only_its_source_local_fp_option(self):
        candidates = (
            ("win-x64", windows_entries(), r"C:\native\src\image\jpeg_thumbnail.cpp", "/fp:strict", "/fp:precise"),
            ("linux-x64", linux_entries("-ffp-contract=off"), "/native/src/image/jpeg_thumbnail.cpp",
             "-ffp-contract=off", "-frounding-math"),
        )
        for rid, entries, source, jpeg_option, extra_fp in candidates:
            with self.subTest(rid=rid):
                thumbnail = {
                    "file": source,
                    "output": "CMakeFiles/khaoz_native_objects.dir/src/image/jpeg_thumbnail.cpp.o",
                    "arguments": ["c++", jpeg_option, "-c", source],
                }
                entries.append(thumbnail)
                AUDIT["audit_release_fp"](rid, entries)
                for extra in (extra_fp, f"-D{DETERMINISM}"):
                    thumbnail["arguments"] = ["c++", jpeg_option, extra, "-c", source]
                    with self.assertRaises(ValueError):
                        AUDIT["audit_release_fp"](rid, entries)

    def test_refuses_physics_options_on_the_shared_target(self):
        for option in ("/fp:precise", f"/D{DETERMINISM}"):
            with self.subTest(option=option), self.assertRaises(ValueError):
                entries = windows_entries()
                entries[-1]["command"] += " " + option
                AUDIT["audit_release_fp"]("win-x64", entries)


if __name__ == "__main__":
    unittest.main()

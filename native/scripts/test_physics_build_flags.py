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
        {"file": "native.cpp", "output": "CMakeFiles/khaoz_native_objects.dir/native.cpp.obj",
         "command": baseline + "native.cpp" + "".join(f" {option}" for option in extra)},
        {"file": "fixture.c", "output": "CMakeFiles/native_fixture.dir/fixture.c.obj",
         "command": "cl.exe -MT /fp:precise /c fixture.c"},
    ]


class ReleaseFloatingPointFlags(unittest.TestCase):
    def test_cost_binary_requires_release_even_with_a_matching_database(self):
        digest = "a" * 64
        with self.assertRaises(ValueError):
            AUDIT["verify_cost_binary"](11, 27, digest, digest)

    def test_cost_binary_rejects_a_different_database_with_the_same_flags(self):
        with self.assertRaises(ValueError):
            AUDIT["verify_cost_binary"](27, 27, "a" * 64, "b" * 64)
        AUDIT["verify_cost_binary"](27, 27, "a" * 64, "a" * 64)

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

    def test_applies_determinism_to_other_targets_using_jolt(self):
        entries = windows_entries()
        entries.extend(
            {**entry, "output": f"tests/CMakeFiles/jolt_consumer.dir/{entry['file']}.obj"}
            for entry in entries[:2]
        )
        AUDIT["audit_release_fp"]("win-x64", entries)
        entries[-1]["command"] += f" /U{DETERMINISM}"
        with self.assertRaises(ValueError):
            AUDIT["audit_release_fp"]("win-x64", entries)


if __name__ == "__main__":
    unittest.main()

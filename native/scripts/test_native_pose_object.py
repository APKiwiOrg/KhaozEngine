#!/usr/bin/env python3
"""Check what the object of the pose passes may show the linker and what its PDB has to resolve."""

import unittest

from native_pdb_lines import line_violations
from native_pose_object import ENTRY_POINTS, symbol_violations


def symbol(name, section=3, storage=2, value=0):
    return (f"[ 8](sec {section:2})(fl 0x00)(ty  20)(scl {storage:3}) (nx 0) "
            f"0x{value:08x} {name}")


def entry(point):
    return symbol(f"?{point}@passes@animation@render@khaoz@@YAXPEBUpose@234@@Z")


def listing(*extra, points=("sample_fast", "composite_fast", "blend_fast", "compose_fast")):
    return "\n".join(["SYMBOL TABLE:", symbol(".drectve", section=1, storage=3), "AUX scnlen 0x18",
                      *(entry(point) for point in points), *extra])


class PoseObjectSymbols(unittest.TestCase):
    def test_accepts_the_entry_points_named_constants_static_symbols_and_allowed_names(self):
        self.assertEqual(symbol_violations(listing(
            symbol("__real@3f800000"), symbol("__xmm@00000000000000000000000000000000"),
            symbol("__ymm@3ff0000000000001"), symbol("_Avx2WmemEnabledWeakValue"), symbol("cr_sinf", section=0),
            symbol("memmove", section=0),
            symbol("?to_matrix_by_products@animation@render@khaoz@@YA?AV?$array@M$0BA@@std@@AEBUpose@123@_N@Z",
                   section=0),
            symbol("?sine_fallback@slerp_trig@animation@render@khaoz@@YA?AT__m128@@T5@0I@Z", storage=3),
            symbol("table", storage=3),
        )), [])

    def test_refuses_anything_else_the_linker_could_see(self):
        for name, line in (
            ("inline header function", symbol("?normalize@kernels@animation@render@khaoz@@YA?AT__m128@@T5@@Z")),
            ("standard library inline", symbol("?data@?$array@M$03@std@@QEBAPEBMXZ")),
            ("entry name elsewhere", symbol("?sample_fast@other@animation@render@khaoz@@YAXXZ")),
            ("public data", symbol("table", section=4)),
            ("common data", symbol("shared", section=0, value=16)),
            ("thread-safe static", symbol("_Init_thread_header", section=0)),
            ("unlisted runtime name", symbol("__security_cookie", section=0)),
            ("dynamic initializer", symbol(".CRT$XCU", section=5, storage=3)),
            ("weak external", symbol("alias", section=0, storage=105)),
        ):
            with self.subTest(name):
                self.assertEqual(len(symbol_violations(listing(line))), 1)

    def test_refuses_a_missing_or_doubled_entry_point_and_a_listing_without_symbols(self):
        points = ("sample_fast", "composite_fast", "blend_fast")
        self.assertEqual(len(symbol_violations(listing(points=points))), 1)
        self.assertEqual(len(symbol_violations(listing(entry("blend_fast")))), 1)
        self.assertNotEqual(symbol_violations("file format coff-x86-64"), [])

    def test_the_pdb_has_to_give_each_pass_a_line_of_its_own_file(self):
        good = {point: (r"C:\build\source\native\src\render\animation\pose_passes_fma.cpp", 9)
                for point in ENTRY_POINTS}
        self.assertEqual(line_violations(good), [])
        for found in (None, (good["blend_fast"][0], 0), (r"C:\build\pose_loops.hpp", 9)):
            with self.subTest(found=found):
                self.assertEqual(len(line_violations(dict(good, blend_fast=found))), 1)


if __name__ == "__main__":
    unittest.main()

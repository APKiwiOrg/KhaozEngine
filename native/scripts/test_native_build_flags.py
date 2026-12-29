#!/usr/bin/env python3
"""Check Release floating-point options on each translation unit."""

import runpy
import unittest
from pathlib import Path

AUDIT = runpy.run_path(str(Path(__file__).with_name("check-native-build-flags.py")))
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


def shared_with_worlddata(compiler, *options):
    """The compile commands of the targets that render and worlddata share."""
    return [{"file": source, "output": f"CMakeFiles/{target}.dir/{source}.o", "arguments": [compiler, *options, "-c", source]}
            for target, source in (("khaoz_native_matrix_inverse_objects", "matrix_inverse.cpp"), ("khaoz_yyjson", "yyjson.c"),
                                   ("khaoz_native_json_objects", "json_reader.cpp"))]


class ReleaseFloatingPointFlags(unittest.TestCase):
    def test_worlddata_targets_require_precise_fp_without_contraction(self):
        entries = [
            {
                "file": "worlddata.cpp",
                "output": f"CMakeFiles/{target}.dir/worlddata.cpp.o",
                "arguments": ["clang++", "-ffp-contract=off", "-c", "worlddata.cpp"],
            }
            for target in ("khaoz_native_worlddata_objects", "khaoz_core_math",
                           "khaoz_yyjson", "khaoz_native_json_objects", "khaoz_native_matrix_inverse_objects",
                           "khaoz_native_worlddata_tests", "khaoz_native_tiles_allocation_tests",
                           "khaoz_native_map_seed_tests", "khaoz_native_tiles_catalog_failure_tests")
        ]
        audit = AUDIT["audit_release_fp"]
        audit("linux-x64", entries, ("worlddata",))
        for index, entry in enumerate(entries):
            for options in (["-ffp-contract=off", "-ffast-math"], ["-ffp-contract=fast"]):
                with self.subTest(target=entry["output"], options=options), self.assertRaises(ValueError):
                    changed = dict(entry, arguments=["clang++", *options, "-c", entry["file"]])
                    audit("linux-x64", [*entries[:index], changed, *entries[index + 1:]], ("worlddata",))

    def test_shipping_audit_requires_and_checks_the_separate_test_executables_from_the_full_database(self):
        for rid, compiler, options, bad_option in (
            ("linux-x64", "clang++", ["-ffp-contract=off"], "-ffp-contract=fast"),
            ("linux-arm64", "clang++", ["-ffp-contract=off"], "-ffp-contract=fast"),
            ("osx-arm64", "clang++",
             ["-ffp-contract=off", "-D_LIBCPP_HARDENING_MODE=_LIBCPP_HARDENING_MODE_EXTENSIVE"],
             "-ffp-contract=fast"),
            ("win-x64", "cl.exe", ["/MT", "/fp:precise"], "/fp:fast"),
        ):
            with self.subTest(rid=rid):
                targets = ("khaoz_native_terrain_chunk_tests.dir", "khaoz_native_tiles_allocation_tests.dir")
                tests = [{"file": "own.cpp", "output": f"CMakeFiles/{target}/own.o",
                          "arguments": [compiler, *options, "-c", "own.cpp"]} for target in targets]
                shipping_only = dict(tests[0], output="CMakeFiles/khaoz_native_worlddata_objects.dir/store.o",
                                     arguments=[compiler, bad_option, "-c", "own.cpp"])
                audit = AUDIT["audit_release_test_fp"]
                self.assertEqual(audit(rid, [shipping_only, *tests], ("worlddata",)), dict.fromkeys(targets, 1))
                for index, target in enumerate(targets):
                    others = [shipping_only, *tests[:index], *tests[index + 1:]]
                    changed = dict(tests[index], arguments=[compiler, *options, bad_option, "-c", "own.cpp"])
                    for entries in (others, [*others, changed]):
                        with self.subTest(target=target, entries=len(entries)), self.assertRaises(ValueError):
                            audit(rid, entries, ("worlddata",))

    def test_selected_worlddata_requires_core_math_from_the_windows_subbuild(self):
        store = {
            "file": "worldstore.cpp",
            "output": "CMakeFiles/khaoz_native_worlddata_objects.dir/worldstore.cpp.obj",
            "command": "cl.exe /MT /fp:precise /c worldstore.cpp",
        }
        core_math = {
            "file": "sinf.c",
            "directory": "build/worldmath-core-math",
            "output": "CMakeFiles/khaoz_core_math.dir/sinf.c.obj",
            "command": 'clang-cl.exe /MT /clang:-fno-fast-math /clang:-ffp-contract=off /c sinf.c',
        }
        yyjson = {
            "file": "yyjson.c",
            "output": "CMakeFiles/khaoz_yyjson.dir/yyjson.c.obj",
            "command": "cl.exe /MT /fp:precise /c yyjson.c",
        }
        reader = {
            "file": "json_reader.cpp",
            "output": "CMakeFiles/khaoz_native_json_objects.dir/json_reader.cpp.obj",
            "command": "cl.exe /MT /fp:precise /c json_reader.cpp",
        }
        audit = AUDIT["audit_release_fp"]
        inverse = {
            "file": "matrix_inverse.cpp",
            "output": "CMakeFiles/khaoz_native_matrix_inverse_objects.dir/matrix_inverse.cpp.obj",
            "command": "cl.exe /MT /fp:precise /c matrix_inverse.cpp",
        }
        base = [store, yyjson, reader, inverse]
        audit("win-x64", [*base, core_math], ("worlddata",))
        with self.assertRaises(ValueError):
            audit("win-x64", base, ("worlddata",))
        for option in ("/clang:-ffp-contract=fast", "/clang:-ffast-math"):
            with self.subTest(option=option), self.assertRaises(ValueError):
                changed = dict(core_math, command=f"{core_math['command']} {option}")
                audit("win-x64", [*base, changed], ("worlddata",))

    def test_render_requires_the_shared_inverse_and_json_targets(self):
        entries = shared_with_worlddata("clang++", "-ffp-contract=off")
        poses = [{"file": f"/source/native/src/render/animation/{name}",
                  "output": f"CMakeFiles/khaoz_render_objects.dir/animation/{name}.o",
                  "arguments": ["clang++", "-ffp-contract=off", "-c", name]} for name in AUDIT["POSE_PASSES"]]
        selection = ("gpu", "render")
        audit = AUDIT["audit_release_fp"]
        audit("linux-x64", [*entries, *poses], selection)
        for index, entry in enumerate(entries):
            with self.subTest(missing=entry["output"]), self.assertRaisesRegex(ValueError, "missing targets"):
                audit("linux-x64", [*entries[:index], *entries[index + 1:], *poses], selection)
        with self.assertRaisesRegex(ValueError, "compiled once"):
            audit("linux-x64", [*entries, entries[0], *poses], selection)

    def test_requires_both_pose_passes_precise_static_and_without_contraction(self):
        def row(name, target, compiler, options):
            folder = "render-pose-passes" if compiler == "clang-cl.exe" else "."
            return {"file": f"/build/source/native/src/render/animation/{name}", "directory": f"/build/{folder}",
                    "output": f"CMakeFiles/{target}.dir/animation/{name}.obj",
                    "arguments": [compiler, *options, "-c", name]}

        plain = ("pose_passes.cpp", "khaoz_render_objects")
        fast = ("pose_passes_fma.cpp", "khaoz_render_objects")
        clang = ("pose_passes_fma.cpp", "khaoz_pose_passes")
        cl_bad = (("/MT",), ("/MT", "/fp:precise", "/fp:contract"), ("/MD", "/fp:precise"), ("/MT", "/fp:fast"))
        gnu_bad = ((), ("-ffp-contract=fast",), ("-ffp-contract=off", "-ffast-math"))
        off = "/clang:-ffp-contract=off"
        clang_bad = (("/MT",), ("/MT", off, "/fp:precise"), ("/MD", off), ("/MT", off, "/clang:-ffast-math"))
        audit = AUDIT["audit_release_fp"]
        for rid, passes in (
            ("win-x64", ((plain, "cl.exe", ("/MT", "/fp:precise"), cl_bad), (clang, "clang-cl.exe", ("/MT", off), clang_bad))),
            ("linux-x64", ((plain, "c++", ("-ffp-contract=off",), gnu_bad), (fast, "c++", ("-ffp-contract=off",), gnu_bad))),
        ):
            shared = shared_with_worlddata(*(("cl.exe", "/MT", "/fp:precise") if rid == "win-x64" else ("c++", "-ffp-contract=off")))
            entries = [*(row(*names, compiler, good) for names, compiler, good, _ in passes), *shared]
            audit(rid, entries, ("render",))
            for index, (names, compiler, _, bad) in enumerate(passes):
                others = [*entries[:index], *entries[index + 1:]]
                with self.subTest(rid=rid, missing=names), self.assertRaises(ValueError):
                    audit(rid, others, ("render",))
                for options in bad:
                    with self.subTest(rid=rid, source=names, options=options), self.assertRaises(ValueError):
                        audit(rid, [*others, row(*names, compiler, options)], ("render",))

    def test_refuses_clang_cl_outside_a_listed_sub_build(self):
        stray = {"file": "stray.cpp", "directory": "build/other", "output": "CMakeFiles/other.dir/stray.cpp.obj",
                 "command": "clang-cl.exe /MT /clang:-ffp-contract=off /c stray.cpp"}
        with self.assertRaises(ValueError):
            AUDIT["audit_release_fp"]("win-x64", [*windows_entries(), stray])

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
        native = Path(__file__).resolve().parents[1]
        jpeg = "src/image/jpeg_thumbnail.cpp"
        candidates = (
            ("win-x64", windows_entries(), "cl.exe", "/fp:strict", "/fp:precise"),
            ("linux-x64", linux_entries("-ffp-contract=off"), "c++", "-ffp-contract=off", "-frounding-math"),
        )
        for rid, entries, compiler, jpeg_option, extra_fp in candidates:
            with self.subTest(rid=rid):
                source = str(native / jpeg)
                thumbnail = {
                    "file": source,
                    "output": "CMakeFiles/khaoz_native_objects.dir/src/image/jpeg_thumbnail.cpp.o",
                    "arguments": [compiler, jpeg_option, "-c", source],
                }
                audit = AUDIT["audit_release_fp"]
                audit(rid, [*entries, thumbnail])
                invalid = [
                    dict(thumbnail, arguments=[compiler, jpeg_option, extra, "-c", source])
                    for extra in (extra_fp, f"-D{DETERMINISM}")
                ]
                other = str(native / "src/other" / jpeg)
                invalid.append(dict(thumbnail, file=other, arguments=[compiler, jpeg_option, "-c", other]))
                invalid.append(dict(thumbnail, output=f"CMakeFiles/khaoz_native_tests.dir/{jpeg}.o"))
                if rid == "win-x64":
                    invalid.extend(dict(thumbnail, arguments=[compiler, option, "-c", source])
                                   for option in ("-fp:strict", "/FP:STRICT"))
                for changed in invalid:
                    with self.subTest(entry=changed), self.assertRaises(ValueError):
                        audit(rid, [*entries, changed])

    def test_refuses_physics_options_on_the_shared_target(self):
        for option in ("/fp:precise", f"/D{DETERMINISM}"):
            with self.subTest(option=option), self.assertRaises(ValueError):
                entries = windows_entries()
                entries[-1]["command"] += " " + option
                AUDIT["audit_release_fp"]("win-x64", entries)


if __name__ == "__main__":
    unittest.main()

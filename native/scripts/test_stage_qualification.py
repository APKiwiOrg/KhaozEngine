"""Exercise committed-input, build receipt and exact part assembly contracts."""

import hashlib
import json
from pathlib import Path
import platform
import runpy
import shutil
import subprocess
import tempfile
import unittest

from native_source import NATIVE, pack_source_identity
from native_notices import MissingVendorNotice, render_notices
from native_stage import LIBRARIES, StageRefusal, validate, write_inventory
from ninja_qualification import COMPILE_EVIDENCE, shipping_compile_commands, shipping_notice_inputs
from qualified_build import verify_build
from test_native_pack import fixture, shipping_domains

MERGE = runpy.run_path(str(Path(__file__).with_name("check-stage.py")))["merge"]
BUILD = runpy.run_path(str(Path(__file__).with_name("build-qualified.py")))["build_qualified"]


def git(root, *args):
    return subprocess.run(["git", "-C", str(root), "-c", "user.name=Fixture", "-c", "user.email=fixture@example.test",
                    "-c", "core.hooksPath=/dev/null", "-c", "commit.gpgSign=false", *args],
                   stdout=subprocess.PIPE, stderr=subprocess.PIPE, check=True).stdout


def native_project(root, above_floor=False):
    native = root / "native"
    native.mkdir()
    macos = platform.system() == "Darwin"
    rid = "osx-arm64" if macos else "linux-x64"
    baseline = "-march=armv8-a" if macos else "-march=x86-64"
    higher = "-march=armv8.2-a" if macos else "-march=native"
    cache = {"CMAKE_EXPORT_COMPILE_COMMANDS": True}
    if macos:
        cache.update(CMAKE_OSX_ARCHITECTURES="arm64", CMAKE_OSX_DEPLOYMENT_TARGET="15.0")
    (native / "CMakePresets.json").write_text(json.dumps({
        "version": 8, "configurePresets": [
            {"name": "fixture", "generator": "Ninja", "cacheVariables": cache},
            {"name": "fixture-dev", "inherits": "fixture",
             "cacheVariables": {"KHAOZ_NATIVE_PRECOMPILED_HEADERS": True}},
        ],
    }))
    cmake = f"""cmake_minimum_required(VERSION 3.28)
project(qualification_fixture LANGUAGES C)
set(KHAOZ_NATIVE_DOMAINS "" CACHE STRING "fixture domains")
set(CMAKE_POSITION_INDEPENDENT_CODE ON)
add_compile_options({baseline})
add_library(vendor STATIC third_party/fixture/vendor.c)
set_property(TARGET vendor PROPERTY EXPORT_COMPILE_COMMANDS OFF)
add_library(khaoz_native SHARED core.c)
target_link_libraries(khaoz_native PRIVATE vendor)
target_include_directories(khaoz_native SYSTEM PRIVATE third_party/fixture_header)
"""
    if above_floor:
        cmake += f"target_compile_options(vendor PRIVATE {higher})\n"
    (native / "CMakeLists.txt").write_text(cmake)
    for component in ("fixture", "fixture_header"):
        (native / "third_party" / component).mkdir(parents=True)
    (native / "third_party/fixture/vendor.c").write_text("int vendor(void) { return 5; }\n")
    (native / "third_party/fixture_header/vendor.h").write_text("int vendor(void);\n")
    (native / "core.c").write_text("#include <vendor.h>\nint core(void) { return vendor(); }\n")
    git(root, "init", "-q")
    git(root, "add", "native")
    git(root, "commit", "-qm", "qualified fixture")
    return native, rid


def split_fixture_parts(stage, entries, parts):
    for rid, entry in entries.items():
        part = parts / f"khaoz-native-stage-{rid}"
        for folder in ("lib", "symbols"):
            shutil.copytree(stage / folder / rid, part / folder / rid)
        (part / "inventory.json").write_text(json.dumps({rid: entry}))


class StageQualificationTests(unittest.TestCase):
    def test_pack_ignores_managed_build_outputs_and_refuses_stray_native_inputs(self):
        with tempfile.TemporaryDirectory() as temp:
            native, _ = native_project(Path(temp))
            managed = native / "tools" / "smoke"
            managed.mkdir(parents=True)
            (managed / "Smoke.csproj").write_text("<Project />\n")
            git(native.parent, "add", "native/tools/smoke/Smoke.csproj")
            git(native.parent, "commit", "-qm", "managed smoke project")
            original = pack_source_identity(native)

            for folder in ("bin", "obj"):
                output = managed / folder / "Release"
                output.mkdir(parents=True)
                (output / "Smoke.dll").touch()
            self.assertEqual(pack_source_identity(native), original)

            stray = native / "tools" / "smoke-other" / "bin"
            stray.mkdir(parents=True)
            (stray / "untracked.c").touch()
            with self.assertRaises(ValueError):
                pack_source_identity(native)

    def test_requires_clean_native_inputs_and_allows_managed_only_changes(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            native = root / "native"
            native.mkdir()
            implementation = native / "source.c"
            implementation.write_text("int value = 1;\n")
            git(root, "init", "-q")
            git(root, "add", "native/source.c")
            git(root, "commit", "-qm", "native inputs")
            original = pack_source_identity(native)
            (root / "Adapter.cs").write_text("class Adapter {}\n")
            self.assertEqual(pack_source_identity(native), original)
            git(root, "add", "Adapter.cs")
            git(root, "commit", "-qm", "managed-only change")
            same_inputs = pack_source_identity(native)
            self.assertEqual(same_inputs["native_inputs"], original["native_inputs"])
            self.assertNotEqual(same_inputs["commit"], original["commit"])
            implementation.write_text("int value = 2;\n")
            with self.assertRaises(ValueError):
                pack_source_identity(native)
            git(root, "add", "native/source.c")
            with self.assertRaises(ValueError):
                pack_source_identity(native)
            git(root, "restore", "--source=HEAD", "--staged", "--worktree", "native/source.c")
            self.assertEqual(pack_source_identity(native), same_inputs)
            (native / "untracked.h").touch()
            with self.assertRaises(ValueError):
                pack_source_identity(native)

    def test_pack_refuses_an_assume_unchanged_native_edit(self):
        with tempfile.TemporaryDirectory() as temp:
            native, _ = native_project(Path(temp))
            root = native.parent
            original = pack_source_identity(native)
            git(root, "update-index", "--assume-unchanged", "native/core.c")
            self.assertEqual(pack_source_identity(native), original)
            (native / "core.c").write_text("#error edited working tree\n")
            self.assertEqual(git(root, "status", "--porcelain", "--", "native"), b"")
            with self.assertRaises(ValueError):
                pack_source_identity(native)

    def test_snapshot_qualifies_committed_sources_even_with_a_working_tree_edit(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            native, rid = native_project(root)
            source = pack_source_identity(native)
            (native / "core.c").write_text("#error edited working tree\n")
            build = root / "build"
            BUILD(rid, "fixture", build, [], native)
            self.assertTrue((build / LIBRARIES[rid]).is_file())
            receipt = verify_build(build, rid, [], source)
            self.assertEqual(receipt["source"]["native_inputs"], source["native_inputs"])
            commands = json.loads((build / COMPILE_EVIDENCE).read_text())
            self.assertEqual({Path(command["file"]).name for command in commands}, {"core.c", "vendor.c"})
            self.assertTrue(all((build.resolve() / "source/native") in Path(command["file"]).parents
                                for command in commands))

    def test_refuses_a_linked_vendor_hidden_from_the_cmake_database(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            native, rid = native_project(root, above_floor=True)
            build = root / "build"
            with self.assertRaises(ValueError):
                BUILD(rid, "fixture", build, [], native)
            cmake_entries = json.loads((build / "compile_commands.json").read_text())
            self.assertEqual({Path(entry["file"]).name for entry in cmake_entries}, {"core.c"})
            self.assertFalse((build / LIBRARIES[rid]).exists())

    def test_shipping_closure_qualifies_only_pinned_wayland_generation(self):
        with tempfile.TemporaryDirectory() as temp:
            build = Path(temp)
            source = build / "source/native"
            protocols = source / "third_party/sdl3/wayland-protocols"
            protocols.mkdir(parents=True)
            (protocols / "demo.xml").touch()
            (source / "unreviewed.xml").touch()
            (source / "core.c").write_text("int core(void) { return 5; }\n")
            cmake = """cmake_minimum_required(VERSION 3.28)
project(wayland_qualification_fixture LANGUAGES C)
set(WAYLAND_SCANNER /usr/bin/wayland-scanner CACHE FILEPATH "")
set(build_dir "${CMAKE_BINARY_DIR}/src/platform/sdl")
set(protocol_dir "${build_dir}/wayland-generated-protocols")
set(header "${protocol_dir}/demo-client-protocol.h")
set(code "${protocol_dir}/demo-protocol.c")
set(xml "${CMAKE_CURRENT_SOURCE_DIR}/XML_INPUT")
add_custom_command(OUTPUT "${header}"
    WORKING_DIRECTORY "${build_dir}"
    COMMAND "${WAYLAND_SCANNER}" client-header "${xml}" "${header}" VERBATIM)
add_custom_command(OUTPUT "${code}" DEPENDS "${header}"
    WORKING_DIRECTORY "${build_dir}"
    COMMAND "${WAYLAND_SCANNER}" CODE_MODE "${xml}" "${code}" EXTRA_COMMAND VERBATIM)
add_library(khaoz_native SHARED core.c "${code}")
"""
            for xml, extra, accepted in [
                ("third_party/sdl3/wayland-protocols/demo.xml", "", True),
                ("unreviewed.xml", "", False),
                ("third_party/sdl3/wayland-protocols/demo.xml", "COMMAND echo extra", False),
            ]:
                with self.subTest(xml=xml, extra=extra):
                    config = cmake.replace("XML_INPUT", xml).replace("CODE_MODE", "private-code")
                    (source / "CMakeLists.txt").write_text(config.replace("EXTRA_COMMAND", extra))
                    subprocess.run(["cmake", "-S", str(source), "-B", str(build), "-G", "Ninja"],
                                   capture_output=True, check=True)
                    if accepted:
                        commands = shipping_compile_commands(build)
                        self.assertEqual({Path(command["file"]).name for command in commands},
                                         {"core.c", "demo-protocol.c"})
                    else:
                        with self.assertRaisesRegex(ValueError, "Unexpected command"):
                            shipping_compile_commands(build)

    def test_worldmath_qualification_captures_the_nested_sources_and_headers(self):
        with tempfile.TemporaryDirectory(prefix="worldmath qualification ") as temp:
            build = Path(temp).resolve()
            source = build / "source/native"
            vendor = source / "third_party/core-math"
            vendor.mkdir(parents=True)
            (vendor / "vendor.h").write_text("#define VENDOR_VALUE 3\n")
            (vendor / "vendor.c").write_text('#include "vendor.h"\nint vendor(void) { return VENDOR_VALUE; }\n')
            (source / "core.c").write_text("int vendor(void); int core(void) { return vendor(); }\n")
            (vendor / "CMakeLists.txt").write_text("""cmake_minimum_required(VERSION 3.28)
project(core_math_fixture LANGUAGES C)
add_library(khaoz_core_math STATIC vendor.c)
set_target_properties(khaoz_core_math PROPERTIES POSITION_INDEPENDENT_CODE ON PREFIX "" SUFFIX ".lib")
""")
            (source / "CMakeLists.txt").write_text("""cmake_minimum_required(VERSION 3.28)
project(worldmath_fixture LANGUAGES C)
add_library(khaoz_native_objects OBJECT core.c)
set_target_properties(khaoz_native_objects PROPERTIES POSITION_INDEPENDENT_CODE ON)
add_library(khaoz_native SHARED)
target_link_libraries(khaoz_native PRIVATE khaoz_native_objects)
add_subdirectory(math)
""")
            (source / "math").mkdir()
            (source / "math/CMakeLists.txt").write_text("""set(archive "${CMAKE_BINARY_DIR}/worldmath-core-math/khaoz_core_math.lib")
add_custom_command(OUTPUT "${archive}"
    COMMAND "${CMAKE_MAKE_PROGRAM}" -C worldmath-core-math khaoz_core_math
    WORKING_DIRECTORY "${CMAKE_BINARY_DIR}" VERBATIM)
add_custom_target(khaoz_core_math_build DEPENDS "${archive}")
add_library(khaoz_core_math STATIC IMPORTED)
set_target_properties(khaoz_core_math PROPERTIES IMPORTED_LOCATION "${archive}")
add_dependencies(khaoz_core_math khaoz_core_math_build)
target_link_libraries(khaoz_native_objects INTERFACE khaoz_core_math)
""")
            subprocess.run(["cmake", "-S", str(vendor), "-B", str(build / "worldmath-core-math"), "-G", "Ninja"],
                           capture_output=True, check=True)
            subprocess.run(["cmake", "-S", str(source), "-B", str(build), "-G", "Ninja"],
                           capture_output=True, check=True)
            commands = shipping_compile_commands(build, worldmath_subbuild=True)
            self.assertEqual({Path(entry["file"]).name for entry in commands}, {"core.c", "vendor.c"})
            subprocess.run(["cmake", "--build", str(build), "--target", "khaoz_native"],
                           capture_output=True, check=True)
            self.assertEqual(shipping_notice_inputs(build, source, commands),
                             ["third_party/core-math/vendor.c", "third_party/core-math/vendor.h"])

    def test_a_build_with_precompiled_headers_is_never_qualified(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            native, rid = native_project(root)
            with self.assertRaises(ValueError):
                BUILD(rid, "fixture-dev", root / "dev", [], native)
            self.assertFalse((root / "dev/qualified-build.json").exists())
            BUILD(rid, "fixture", root / "build", [], native)
            receipt = json.loads((root / "build/qualified-build.json").read_text())
            self.assertEqual(receipt["preset"], "fixture")

    def test_receipt_binds_the_database_and_the_built_library(self):
        with tempfile.TemporaryDirectory() as temp:
            build = Path(temp)
            rid = "linux-x64"
            source = {"commit": "a" * 40, "tree": "b" * 40, "native_inputs": "c" * 40}
            database = build / COMPILE_EVIDENCE
            library = build / LIBRARIES[rid]
            database.write_bytes(b"audited database")
            library.write_bytes(b"qualified library")
            receipt = {"rid": rid, "source": source, "domains": [],
                       "compile_database_sha256": hashlib.sha256(database.read_bytes()).hexdigest(),
                       "build_library_sha256": hashlib.sha256(library.read_bytes()).hexdigest()}
            (build / "qualified-build.json").write_text(json.dumps(receipt))
            self.assertEqual(verify_build(build, rid, [], source), receipt)
            for path in (database, library):
                with self.subTest(path=path):
                    original = path.read_bytes()
                    path.write_bytes(b"changed")
                    with self.assertRaises(ValueError):
                        verify_build(build, rid, [], source)
                    path.write_bytes(original)

    def test_assembles_exactly_four_parts_before_copying(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            stage = root / "fixture"
            domains = shipping_domains()
            entries = fixture(stage, domains=domains)
            source = entries["linux-x64"]["source"]
            parts = root / "parts"
            split_fixture_parts(stage, entries, parts)
            assembled = root / "assembled"
            MERGE(parts, assembled, domains, source)
            self.assertEqual(json.loads((assembled / "inventory.json").read_text()), entries)
            self.assertTrue((assembled / "THIRD-PARTY-NOTICES.txt").is_file())
            missing = parts / "khaoz-native-stage-linux-arm64"
            for fault, missing_names, extra_names in (
                ("partial", [missing.name], []),
                ("extra", [], ["khaoz-native-stage-linux-extra"]),
            ):
                with self.subTest(fault=fault), tempfile.TemporaryDirectory(dir=root) as temp_case:
                    case = Path(temp_case)
                    case_parts = case / "parts"
                    shutil.copytree(parts, case_parts)
                    if missing_names:
                        shutil.rmtree(case_parts / missing.name)
                    for name in extra_names:
                        (case_parts / name).mkdir()
                    refused = case / "refused"
                    with self.assertRaises(StageRefusal) as refusal:
                        MERGE(case_parts, refused, domains, source)
                    self.assertEqual(refusal.exception.reason, "KHAOZ_STAGE_PART_SET")
                    self.assertEqual(refusal.exception.identifiers, {"missing": missing_names, "extra": extra_names})
                    self.assertFalse(refused.exists())

    def test_windows_worlddata_rejects_missing_or_mismatched_llvm_provenance(self):
        with tempfile.TemporaryDirectory() as temp:
            stage = Path(temp) / "stage"
            entries = fixture(stage, domains=["worlddata"])
            entry = entries["win-x64"]
            for rid in entries.keys() - {"win-x64"}:
                shutil.rmtree(stage / "lib" / rid)
                shutil.rmtree(stage / "symbols" / rid)
            recipe = json.loads((NATIVE / "ci/build-recipe.json").read_text(encoding="utf-8"))
            llvm = recipe["shipping"]["win-x64"]["build_tools"]["clang-cl"]
            write_inventory(stage, {"win-x64": entry})
            validate(stage, ["worlddata"], {"win-x64"}, entry["source"])
            for evidence in (None, {"version": "0.0.0", "archive_sha256": llvm["sha256"]},
                             {"version": llvm["version"], "archive_sha256": "0" * 64}):
                if evidence is None:
                    entry["toolchain"].pop("worldmath_llvm", None)
                else:
                    entry["toolchain"]["worldmath_llvm"] = evidence
                write_inventory(stage, {"win-x64": entry})
                with self.subTest(evidence=evidence), self.assertRaises(StageRefusal) as mismatch:
                    validate(stage, ["worlddata"], {"win-x64"}, entry["source"])
                self.assertEqual(mismatch.exception.reason, "KHAOZ_STAGE_BUILD_RECIPE")

    def test_metal_header_input_requires_the_osx_arm64_notice(self):
        with tempfile.TemporaryDirectory() as temp:
            native = Path(temp)
            shutil.copyfile(NATIVE / "areas.txt", native / "areas.txt")
            shutil.copytree(NATIVE / "notices", native / "notices")
            vendor = native / "third_party/metal-cpp"
            vendor.mkdir(parents=True)
            shutil.copyfile(NATIVE / "third_party/metal-cpp/LICENSE.txt", vendor / "LICENSE.txt")
            rid = "osx-arm64"
            entries = {rid: {"notice_inputs": ["third_party/metal-cpp/Metal/MTLDevice.hpp"]}}
            self.assertIn(b"[osx-arm64] third_party/metal-cpp/LICENSE.txt", render_notices(native, {"gpu"}, entries))

            manifest = native / "notices/gpu.json"
            data = json.loads(manifest.read_text())
            del data["metal-cpp"]
            manifest.write_text(json.dumps(data))
            with self.assertRaises(MissingVendorNotice) as failure:
                render_notices(native, {"gpu"}, entries)
            self.assertEqual((failure.exception.rid, failure.exception.component), (rid, "metal-cpp"))

    def test_selected_domain_notices_follow_qualified_components_per_rid(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            native, rid = native_project(root)
            header = native / "include/khaoz/khaoz_core.h"
            header.parent.mkdir(parents=True)
            shutil.copyfile(NATIVE / "include/khaoz/khaoz_core.h", header)
            (native / "ci").mkdir()
            shutil.copyfile(NATIVE / "ci/build-recipe.json", native / "ci/build-recipe.json")
            (native / "areas.txt").write_text("core core\nfixture fixture\n")
            notices = native / "notices"
            notices.mkdir()
            manifest = {
                "fixture": {"all": ["notices/fixture.txt"]},
                "fixture_header": {rid: ["notices/header.txt"]},
                "fixture/generated": {rid: ["notices/generated.txt"]},
                "unused_vendor": {"all": ["notices/unused.txt"]},
            }
            manifest_file = notices / "fixture.json"
            manifest_file.write_text(json.dumps(manifest))
            (notices / "required-groups.json").write_text(json.dumps({
                "fixture/generated": ["build/generated/bundled.c"],
            }))
            (notices / "fixture.txt").write_text("Fixture source notice\n")
            (notices / "header.txt").write_text("Fixture header notice\n")
            (notices / "generated.txt").write_text("Fixture bundled notice\n")
            (notices / "unused.txt").write_text("Unused vendor notice\n")
            with (native / "CMakeLists.txt").open("a") as cmake:
                cmake.write(
                    'file(WRITE "${CMAKE_CURRENT_BINARY_DIR}/generated/bundled.c" "int bundled(void) { return 0; }")\n'
                    'target_sources(khaoz_native PRIVATE "${CMAKE_CURRENT_BINARY_DIR}/generated/bundled.c")\n'
                )
            git(root, "add", "native")
            git(root, "commit", "-qm", "fixture notice inputs")
            source = pack_source_identity(native)
            build = root / "build"
            BUILD(rid, "fixture", build, ["fixture"], native)
            receipt = verify_build(build, rid, ["fixture"], source)

            stage = root / "fixture"
            entries = fixture(stage, domains=["fixture"])
            parts = root / "parts"
            for entry in entries.values():
                entry["source"] = source
            entries[rid]["notice_inputs"] = receipt["notice_inputs"]
            split_fixture_parts(stage, entries, parts)

            assembled = root / "assembled"
            MERGE(parts, assembled, ["fixture"], source, native=native)
            document = (assembled / "THIRD-PARTY-NOTICES.txt").read_text()
            self.assertIn(f"[{rid}] notices/fixture.txt\nFixture source notice\n", document)
            self.assertIn(f"[{rid}] notices/header.txt\nFixture header notice\n", document)
            self.assertIn(f"[{rid}] notices/generated.txt\nFixture bundled notice\n", document)
            self.assertNotIn("Unused vendor notice", document)

            omitted = root / "omitted"
            manifest["fixture/generated"] = {"linux-arm64": ["notices/generated.txt"]}
            manifest_file.write_text(json.dumps(manifest))
            with self.assertRaises(MissingVendorNotice) as failure:
                MERGE(parts, omitted, ["fixture"], source, native=native)
            self.assertEqual((failure.exception.rid, failure.exception.component), (rid, "fixture/generated"))
            self.assertFalse(omitted.exists())
            manifest["fixture/generated"] = {rid: ["notices/generated.txt"]}
            manifest_file.write_text(json.dumps(manifest))

            wrong_rid = "linux-arm64"
            entries[wrong_rid]["notice_inputs"] = ["third_party/fixture_header/vendor.h"]
            inventory = parts / f"khaoz-native-stage-{wrong_rid}" / "inventory.json"
            inventory.write_text(json.dumps({wrong_rid: entries[wrong_rid]}))
            refused = root / "refused"
            with self.assertRaises(MissingVendorNotice) as failure:
                MERGE(parts, refused, ["fixture"], source, native=native)
            self.assertEqual((failure.exception.rid, failure.exception.component), (wrong_rid, "fixture_header"))
            self.assertFalse(refused.exists())


if __name__ == "__main__":
    unittest.main()

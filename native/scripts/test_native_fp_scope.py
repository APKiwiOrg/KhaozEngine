"""Contracts for auditing native floating-point environment access."""

import json
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path


GUARD = Path(__file__).with_name("check-native-fp-scope.py")
BOUNDARIES = (
    "src/physics/world/ordered_batch.cpp",
    "src/physics/world/tick_publication.cpp",
    "src/physics/world/worker_pool.cpp",
    "src/physics/world/world.cpp",
    "tests/test_physics_world.cpp",
    "tests/test_fp_scope.cpp",
)
ABI_VERSION = "src/abi/abi_version.cpp"
WORKER_POOL = "src/physics/world/worker_pool.cpp"
WORLDDATA_MATH = "src/worlddata/math/portable_math.cpp"
ENVIRONMENT_HEADER = "src/common/fp_environment.hpp"


class NativeFpScopeTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory(prefix="ke-native-fp-scope-")
        self.addCleanup(scratch.cleanup)
        self.native = Path(scratch.name) / "native fixture"
        self.guard = self.native / "scripts" / GUARD.name
        self.guard.parent.mkdir(parents=True)
        shutil.copyfile(GUARD, self.guard)
        shutil.copy(GUARD.with_name("compile_commands.py"), self.guard.parent)
        shutil.copy(GUARD.with_name("native_fp_exceptions.py"), self.guard.parent)
        shutil.copy(GUARD.with_name("native_separate_tests.py"), self.guard.parent)
        self.write_source("areas.txt", "core core\nworld physics\nworldmath worlddata\ntiles worlddata\n")

        self.write_source("src/common/fp_scope.hpp", 'asm volatile("msr fpcr, %0" : : "r"(value));\n')
        self.entries = {}
        for source in (*BOUNDARIES, ABI_VERSION):
            contents = '#include "common/fp_scope.hpp"\n' if source.startswith("src/physics/world/") else "\n"
            self.write_source(source, contents)
            flags = ["-frounding-math"] if source in BOUNDARIES else []
            self.entries[source] = {
                "directory": str(self.native),
                "file": source,
                "command": " ".join(["clang++", *flags, "-c", source]),
            }
        self.write_source(ENVIRONMENT_HEADER, "#pragma fenv_access(on)\n")

    def write_source(self, source, content):
        path = self.native / source
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(content, encoding="utf-8")

    def run_guard(self, *selection):
        database = self.native / "compile_commands.json"
        database.write_text(json.dumps(list(self.entries.values())), encoding="utf-8")
        return subprocess.run(
            [sys.executable, self.guard, database, *selection], text=True, capture_output=True, check=False,
        )

    def assert_passed(self, result):
        self.assertEqual(result.returncode, 0, result.stderr)

    def assert_rejected(self, result, source):
        self.assertEqual(result.returncode, 1, result.stderr)
        self.assertIn(source, result.stderr.replace("\\", "/"))

    def test_inline_assembly_in_shared_guard_is_allowed(self):
        self.assert_passed(self.run_guard())

    def test_worlddata_only_does_not_require_physics_boundaries(self):
        self.write_source(WORLDDATA_MATH, '#include "common/fp_scope.hpp"\n')
        self.entries = {
            WORLDDATA_MATH: {
                "directory": str(self.native),
                "file": WORLDDATA_MATH,
                "command": f"clang++ -I src -frounding-math -c {WORLDDATA_MATH}",
            },
            ABI_VERSION: self.entries[ABI_VERSION],
        }
        self.assert_passed(self.run_guard("--domains=worlddata", "--tests"))
        del self.entries[WORLDDATA_MATH]
        self.assert_rejected(self.run_guard("--domains=worlddata", "--tests"), WORLDDATA_MATH)

    def test_split_tiles_sources_use_worlddata_flags_only_in_selected_domain(self):
        physics = self.entries.copy()
        for source in ("src/abi/tiles_admission_abi.cpp", "tests/measure_tiles_channels.cpp"):
            with self.subTest(source=source):
                self.write_source(source, '#include "common/fp_scope.hpp"\n')
                command = f"clang++ -I src -c {source}"
                self.entries = {
                    ABI_VERSION: physics[ABI_VERSION],
                    source: {"directory": str(self.native), "file": source, "command": command + " -frounding-math"},
                }
                self.assert_passed(self.run_guard("--domains=worlddata", "--tests"))
                self.entries[source]["command"] = command
                self.assert_rejected(self.run_guard("--domains=worlddata", "--tests"), source)
                del self.entries[source]
                self.assert_rejected(self.run_guard("--domains=worlddata", "--tests"), source)
                self.entries = physics
                self.assert_passed(self.run_guard("--domains=physics", "--tests"))
                self.write_source(source, "\n")

    def test_only_the_tests_of_a_domain_that_another_job_builds_may_be_missing(self):
        source, test = "src/abi/tiles_admission_abi.cpp", "tests/measure_tiles_channels.cpp"
        for path in (source, test):
            self.write_source(path, '#include "common/fp_scope.hpp"\n')
        self.entries[source] = {"directory": str(self.native), "file": source,
                                "command": f"clang++ -I src -frounding-math -c {source}"}
        selection = ("--domains=physics;worlddata", "--tests")
        self.assert_rejected(self.run_guard(*selection), test)
        self.assert_passed(self.run_guard(*selection, "--without-tests", "worlddata"))
        self.assertEqual(self.run_guard(*selection, "--without-tests", "physics").returncode, 2)
        for missing in (source, "tests/test_physics_world.cpp"):
            with self.subTest(missing=missing):
                entry = self.entries.pop(missing)
                self.assert_rejected(self.run_guard(*selection, "--without-tests", "worlddata"), missing)
                self.entries[missing] = entry

    def test_worlddata_msvc_precise_requires_the_shared_forced_header_at_the_boundary(self):
        source = "src/worlddata/json/json_reader.cpp"
        self.write_source(source, '#include "common/fp_scope.hpp"\n')
        command = f"cl.exe /fp:precise /I src /c {source}"
        self.entries = {
            source: {
                "directory": str(self.native),
                "file": source,
                "command": f"{command} /FIcommon/fp_environment.hpp",
            },
            ABI_VERSION: self.entries[ABI_VERSION],
        }
        selection = ("--domains=worlddata", "--no-tests")
        self.assert_passed(self.run_guard(*selection))
        self.entries[source]["command"] = command
        self.assert_rejected(self.run_guard(*selection), source)

    def test_shared_inverse_and_json_reader_are_required_for_either_consumer(self):
        sources = ("src/common/matrix_inverse.cpp", "src/worlddata/json/json_reader.cpp")
        entries = {}
        for source in sources:
            self.write_source(source, '#include "common/fp_scope.hpp"\n')
            entries[source] = {
                "directory": str(self.native),
                "file": source,
                "command": f"clang++ -frounding-math -c {source}",
            }
        self.assert_passed(self.run_guard("--domains=physics", "--tests"))
        for domains in ("gpu;render", "worlddata", "render;worlddata"):
            selection = (f"--domains={domains}", "--no-tests")
            self.entries.update(entries)
            self.assert_passed(self.run_guard(*selection))
            for source in sources:
                with self.subTest(domains=domains, missing=source):
                    del self.entries[source]
                    self.assert_rejected(self.run_guard(*selection), source)
                    self.entries[source] = entries[source]

    def test_a_render_source_over_world_data_is_required_only_with_both_domains(self):
        areas = (self.native / "areas.txt").read_text(encoding="utf-8")
        self.write_source("areas.txt", areas + "assets render\n")
        self.write_source("src/render/producers/chunk.hpp", '#include "khaoz/worlddata/terrain_read.hpp"\n')
        reader, other = "src/render/producers/chunk.cpp", "src/render/producers/patches.cpp"
        self.write_source(reader, '#include "chunk.hpp"\n#include "common/fp_scope.hpp"\n')
        self.write_source(other, '#include "common/fp_scope.hpp"\n')
        entry = {source: {"directory": str(self.native), "file": source,
                          "command": f"clang++ -frounding-math -c {source}"} for source in (reader, other)}
        self.entries[other] = entry[other]
        self.assert_passed(self.run_guard("--domains=render", "--no-tests"))
        self.assert_rejected(self.run_guard("--domains=render;worlddata", "--no-tests"), reader)
        self.entries[reader] = entry[reader]
        self.assert_passed(self.run_guard("--domains=render;worlddata", "--no-tests"))
        del self.entries[other]
        self.assert_rejected(self.run_guard("--domains=render", "--no-tests"), other)

    def test_physics_without_testing_does_not_require_test_boundaries(self):
        self.entries = {source: entry for source, entry in self.entries.items() if not source.startswith("tests/")}
        self.assert_passed(self.run_guard("--domains=physics", "--no-tests"))

    def test_new_source_including_scope_requires_access(self):
        for source, include in (
            ("src/physics/shapes/geometry.cpp", '#include "common/fp_scope.hpp"\n'),
            (WORLDDATA_MATH, '#include "common/fp_\\\nscope.hpp"\n'),
        ):
            with self.subTest(source=source):
                self.write_source(source, include)
                self.entries[source] = {
                    "directory": str(self.native),
                    "file": source,
                    "command": f"clang++ -I src -c {source}",
                }
                self.assert_rejected(self.run_guard(), source)
                self.entries[source]["command"] += " -frounding-math"
                self.assert_passed(self.run_guard())

    def test_opening_scope_requires_a_direct_include(self):
        self.write_source("src/forwarded_scope.hpp", '#include "common/fp_scope.hpp"\n')
        self.entries[WORLDDATA_MATH] = {
            "directory": str(self.native),
            "file": WORLDDATA_MATH,
            "command": f"clang++ -I src -c {WORLDDATA_MATH}",
        }
        for statement in ("const khaoz::fp::FpScope scope;", "khaoz::fp::FpScope{};"):
            with self.subTest(statement=statement):
                self.write_source(WORLDDATA_MATH, f'#include "forwarded_scope.hpp"\nvoid work() {{ {statement} }}\n')
                self.assert_rejected(self.run_guard(), f"{WORLDDATA_MATH}:2:")

    def test_taking_scope_by_reference_does_not_require_a_direct_include(self):
        self.write_source("src/forwarded_scope.hpp", '#include "common/fp_scope.hpp"\n')
        self.write_source(
            WORLDDATA_MATH,
            '#include "forwarded_scope.hpp"\n'
            'void work(const khaoz::fp::FpScope& scope) {}\n'
            '// const khaoz::fp::FpScope scope;\n'
            'const char* example = "khaoz::fp::FpScope{};";\n',
        )
        self.entries[WORLDDATA_MATH] = {
            "directory": str(self.native),
            "file": WORLDDATA_MATH,
            "command": f"clang++ -I src -c {WORLDDATA_MATH}",
        }
        self.assert_passed(self.run_guard())

    def test_worlddata_cannot_change_rounding_outside_the_guard(self):
        source = "src/worlddata/math/portable_math.cpp"
        self.write_source(source, "#include <cfenv>\nvoid change_rounding() { std::fesetround(FE_UPWARD); }\n")
        self.entries[source] = {
            "directory": str(self.native),
            "file": source,
            "command": f"clang++ -c {source}",
        }
        self.assert_rejected(self.run_guard(), source)
        del self.entries[source]
        self.assert_rejected(self.run_guard("--domains=physics", "--tests"), source)

    def test_fp_domains_cannot_use_inline_assembly_outside_the_guard(self):
        for source, statement in (
            (WORLDDATA_MATH, 'asm("nop");'),
            (WORLDDATA_MATH, 'asm volatile(".Lset%=: msr fpcr, %0" : : "r"(value));'),
            ("src/physics/shapes/geometry.cpp", '__asm__ /* note */ __volatile__("nop");'),
            ("tests/test_fp_scope.cpp", '__asm("nop");'),
            ("tests/test_physics_shapes.cpp", 'asm goto("b %l[done]" : : : : done); done:;'),
            ("tests/test_worldmath.cpp", 'asm(".ascii \\"note; instruction\\"");'),
        ):
            with self.subTest(source=source, statement=statement):
                self.write_source(source, f"void probe(unsigned long value) {{ {statement} }}\n")
                try:
                    self.assert_rejected(self.run_guard(), source)
                finally:
                    self.write_source(source, "\n")

    def test_inline_assembly_spelling_in_comments_and_strings_is_allowed(self):
        self.write_source(WORLDDATA_MATH, r'''
// asm volatile("nop");
/* __asm__("nop"); */
const char* example = "asm(\"nop\");";
const char* raw_example = R"cpp()CPP" __asm("nop");)cpp";
const char* spliced_raw = R"tag()ta\
g" asm("nop"); )tag";
''')
        self.assert_passed(self.run_guard())

    def test_spliced_assembly_keyword_reports_its_physical_line(self):
        self.write_source(WORLDDATA_MATH, 'void probe() {\n\\\n  a\\\nsm volatile("nop");\n}\n')
        result = self.run_guard()
        self.assert_rejected(result, WORLDDATA_MATH)
        self.assertIn(f"/{WORLDDATA_MATH}:3:", result.stderr.replace("\\", "/"))

    def test_inline_assembly_between_digit_separated_numbers_is_refused(self):
        for number in ("1'000", "0x1'ab", "0b1'001", ".5'0e+1'0", "0x1.abP-1'0"):
            with self.subTest(number=number):
                fixture = (
                    f"void probe() {{ auto left = {number};\n"
                    '  asm("nop");\n'
                    "  auto right = 2'000; }\n"
                )
                self.write_source(WORLDDATA_MATH, fixture)
                self.assert_rejected(self.run_guard(), WORLDDATA_MATH)

    def test_spliced_line_comment_can_mention_inline_assembly(self):
        self.write_source(WORLDDATA_MATH, '// An example continues below. \\\nasm("nop");\n')
        self.assert_passed(self.run_guard())

    def test_inline_assembly_in_core_is_allowed(self):
        self.write_source(ABI_VERSION, 'void probe() { asm("nop"); }\n')
        self.assert_passed(self.run_guard())

    def test_quoted_option_leaks_to_non_boundary(self):
        self.entries[ABI_VERSION]["command"] += ' "-frounding-math"'
        self.assert_rejected(self.run_guard(), ABI_VERSION)

    def test_later_option_disables_boundary_access(self):
        self.entries[WORKER_POOL]["command"] += " -fno-rounding-math"
        self.assert_rejected(self.run_guard(), WORKER_POOL)

    def test_fp_model_overrides_earlier_options(self):
        self.entries[WORKER_POOL]["command"] += " -ffp-model=precise"
        self.assert_rejected(self.run_guard(), WORKER_POOL)
        self.entries[WORKER_POOL]["command"] += " -ffp-model=strict"
        self.assert_passed(self.run_guard())

    def test_posix_escaped_quote_does_not_use_windows_quoting(self):
        self.entries[WORKER_POOL]["command"] += r' -I include\"local'
        self.assert_passed(self.run_guard())

    def test_arguments_take_precedence_without_flattening_operands(self):
        entry = self.entries[ABI_VERSION]
        entry["command"] += " -frounding-math"
        entry["arguments"] = ["clang++", "-DPROBE_LABEL=has spaces -frounding-math ", "-c", ABI_VERSION]
        self.assert_passed(self.run_guard())
        entry["arguments"].append("-frounding-math")
        self.assert_rejected(self.run_guard(), ABI_VERSION)

    def test_msvc_strict_exception_is_bound_to_the_jpeg_source_target_and_option(self):
        jpeg = "src/image/jpeg_thumbnail.cpp"
        shared = "khaoz_native_objects.dir"
        command = r'"C:\Program Files\MSVC\cl.exe" /MT'
        for source, target, option, accepted in (
            (jpeg, shared, "/fp:strict", True),
            ("src/image/image_abi.cpp", shared, "/fp:strict", False),
            (f"src/other/{jpeg}", shared, "/fp:strict", False),
            (jpeg, "khaoz_native_tests.dir", "/fp:strict", False),
            (jpeg, shared, "-fp:strict", False),
            (jpeg, shared, "/FP:STRICT", False),
        ):
            with self.subTest(source=source, target=target, option=option):
                self.write_source(source, "\n")
                self.entries[source] = {
                    "directory": str(self.native),
                    "file": source,
                    "output": f"CMakeFiles\\{target}\\jpeg_thumbnail.cpp.obj",
                    "command": f'{command} {option} /c "{source}"',
                }
                result = self.run_guard()
                if accepted:
                    self.assert_passed(result)
                else:
                    self.assert_rejected(result, source)
                self.entries.pop(source)

    def test_msvc_force_include_preserves_backslashes_and_spaces(self):
        cl = r'"C:\Program Files\MSVC\cl.exe" /fp:precise'
        header = str(self.native / ENVIRONMENT_HEADER).replace("/", "\\")
        for source, entry in self.entries.items():
            include = f' /FI"{header}"' if source in BOUNDARIES else ""
            entry["command"] = f"{cl}{include} /c {source}"
        self.assert_passed(self.run_guard())

        self.entries[ABI_VERSION]["command"] += f' /FI "{header}"'
        self.assert_rejected(self.run_guard(), ABI_VERSION)

    def test_numeric_header_is_refused_only_with_fp_environment_access(self):
        self.write_source(ABI_VERSION, "#include <numeric>\n")
        self.write_source(WORKER_POOL, '#include "common/fp_scope.hpp"\n// #include <numeric>\n')
        self.assert_passed(self.run_guard())
        self.write_source(WORKER_POOL, '#include "common/fp_scope.hpp"\n#include <numeric>\n')
        self.assert_rejected(self.run_guard(), WORKER_POOL)

    def test_numeric_in_nested_headers_follows_only_reachable_includes(self):
        leaf = "src/physics/world/detail/order.hpp"
        self.write_source(leaf, '#include "../batch.hpp"\n#include <numeric>\n')
        self.write_source("src/physics/world/batch.hpp", '#include "detail/order.hpp"\n')
        self.write_source(ABI_VERSION, '#include "physics/world/batch.hpp"\n')
        self.write_source(WORKER_POOL, '#include "common/fp_scope.hpp"\n// #include "batch.hpp"\n')
        self.assert_passed(self.run_guard())
        self.write_source(WORKER_POOL, '#include "common/fp_scope.hpp"\n#include "batch.hpp"\n')
        result = self.run_guard()
        self.assert_rejected(result, WORKER_POOL)
        self.assertIn(leaf, result.stderr.replace("\\", "/"))

    def test_numeric_in_an_include_directory_of_the_build_is_refused(self):
        root = "src/worlddata/include"
        header = f"{root}/khaoz/worlddata/read.hpp"
        self.write_source(header, "#include <numeric>\n")
        self.write_source(WORKER_POOL, '#include "common/fp_scope.hpp"\n#include "khaoz/worlddata/read.hpp"\n')
        self.assert_passed(self.run_guard())
        for option in (f"-I{root}", f"-I {root}", f'-I "{self.native / root}"'):
            with self.subTest(option=option):
                self.entries[ABI_VERSION]["command"] = f"clang++ {option} -c {ABI_VERSION}"
                result = self.run_guard()
                self.assert_rejected(result, WORKER_POOL)
                self.assertIn(header, result.stderr.replace("\\", "/"))
        self.write_source(header, "\n")
        self.assert_passed(self.run_guard())

    def test_msvc_force_include_by_include_path_leaks(self):
        self.entries[ABI_VERSION]["command"] = (
            r'"C:\Program Files\MSVC\cl.exe" /fp:precise /I src '
            f"/FIcommon/fp_environment.hpp /c {ABI_VERSION}"
        )
        self.assertEqual(self.run_guard().returncode, 1)

    def test_msvc_relative_forced_header_resolves_from_the_command_directory(self):
        self.entries[WORKER_POOL]["command"] = (
            f"cl.exe /fp:precise /FI{ENVIRONMENT_HEADER} /c {WORKER_POOL}"
        )
        self.assert_passed(self.run_guard())

    def test_msvc_external_and_regular_include_paths_share_search_order(self):
        shadow = "shadow"
        self.write_source(f"{shadow}/fp_environment.hpp", "")
        command = f"cl.exe /fp:precise /FIfp_environment.hpp /c {WORKER_POOL}"
        self.entries[WORKER_POOL]["command"] = f"{command} /external:I src/common /I {shadow}"
        self.assert_passed(self.run_guard())
        self.entries[WORKER_POOL]["command"] = f"{command} /I{shadow} /external:Isrc/common"
        self.assert_rejected(self.run_guard(), WORKER_POOL)

    def test_msvc_unresolved_forced_header_fails_even_with_strict_fp(self):
        self.entries[WORKER_POOL]["command"] = (
            f"cl.exe /fp:strict /FImissing/fp_environment.hpp /c {WORKER_POOL}"
        )
        self.assert_rejected(self.run_guard(), WORKER_POOL)

    def test_msvc_force_include_absolute_path_ignores_case(self):
        header = str(self.native / ENVIRONMENT_HEADER).replace("/", "\\").upper()
        self.entries[WORKER_POOL]["command"] = (
            r'"C:\Program Files\MSVC\cl.exe" /fp:precise '
            f'/FI"{header}" /c {WORKER_POOL}'
        )
        self.assertEqual(self.run_guard().returncode, 0)

    def test_msvc_force_include_upper_case_by_include_path_leaks(self):
        self.entries[ABI_VERSION]["command"] = (
            r'"C:\Program Files\MSVC\cl.exe" /fp:precise /I src '
            f"/FIcommon/FP_ENVIRONMENT.HPP /c {ABI_VERSION}"
        )
        self.assertEqual(self.run_guard().returncode, 1)

    def test_msvc_force_include_same_name_different_header_fails(self):
        other_header = self.native / "scratch" / "fp_environment.hpp"
        other_header.parent.mkdir(parents=True)
        other_header.write_text("\n", encoding="utf-8")
        self.entries[WORKER_POOL]["command"] = (
            r'"C:\Program Files\MSVC\cl.exe" /fp:precise '
            f'/FI"{other_header}" /c {WORKER_POOL}'
        )
        self.assertEqual(self.run_guard().returncode, 1)

    def test_pragma_in_public_header_leaks(self):
        self.write_source("include/khaoz/khaoz_core.h", "#pragma STDC FENV_ACCESS ON\n")
        self.assertEqual(self.run_guard().returncode, 1)

    def test_pragma_spelling_inside_comment_is_allowed(self):
        self.write_source(ABI_VERSION, "/*\n#pragma STDC FENV_ACCESS ON\n*/\n")
        self.assert_passed(self.run_guard())

    def test_stray_pragma_in_first_party_source_or_header(self):
        for source, pragma in (
            (ABI_VERSION, "#pragma STDC FENV_ACCESS ON\n"),
            ("tests/stray_fp.hpp", "#pragma fenv_access(on)\n"),
            ("src/abi/stray_fp.hpp", '_Pragma("STDC FENV_ACCESS ON")\n'),
            ("src/abi/stray_fp.hpp", "__pragma(fenv_access(on))\n"),
        ):
            with self.subTest(source=source):
                self.write_source(source, pragma)
                self.assert_rejected(self.run_guard(), source)
                self.write_source(source, "\n")


if __name__ == "__main__":
    unittest.main()

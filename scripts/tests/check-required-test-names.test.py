#!/usr/bin/env python3
"""Listed xUnit cases keep the method and parameter names the runner writes."""

import json
from pathlib import Path
import runpy
import subprocess
import sys
import tempfile
import unittest

SCRIPTS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SCRIPTS))
from csharp_test_source import tracked
from native_test_skips import system_skips
from required_test_lists import (Entry, METAL, ORACLE, REQUIRED, RUNNER, TILES, VULKAN, WORLD_DATA, WORLD_PROJECT, metal_entries,
                                 required_entries, vulkan_entries)

CHECKER = runpy.run_path(str(SCRIPTS / "check-required-test-names.py"))
CHECK = CHECKER["check"]
PROJECT_SOURCES = CHECKER["project_sources"]
PROJECT = "Engine.Tests"
METHOD = "Engine.CacheTests.Reads"
ROW = METHOD + '(first: "value, with (delimiters) and \\"quotes\\"", second: [1, 2])'
THEORY = """
namespace Engine;
public class CacheTests
{
    [Theory, MemberData(nameof(Rows))]
    public void Reads(string first, Dictionary<string, List<int>> second) { }
}
"""


class RequiredNamesTests(unittest.TestCase):
    def check(self, sources, *names):
        return CHECK([(PROJECT, f"Fixture{number}.cs", source) for number, source in enumerate(sources)], [Entry("fixture roster", name, PROJECT) for name in names])

    def test_method_and_parameter_names_follow_the_declarations(self):
        for old, new, present in (
            ("void Reads", "void Loads", "Loads"),
            ("string first", "string renamed", "renamed"),
            ("string first, Dictionary<string, List<int>> second", "Dictionary<string, List<int>> second, string first", "second, first"),
            ("class CacheTests", "class OtherTests", None),
            ("[Theory, MemberData(nameof(Rows))]", "[MemberData(nameof(Rows))]", None),
        ):
            with self.subTest(source_change=new):
                self.assertEqual([], self.check([THEORY], ROW)[1])
                counts, errors = self.check([THEORY.replace(old, new)], ROW)
                self.assertEqual({"fixture roster": 1}, counts)
                self.assertEqual([("fixture roster", ROW)], [(where, name) for where, name, _ in errors])
                if present:
                    self.assertIn(present, errors[0][2])

    def test_a_library_using_xunit_does_not_count_as_a_test_project(self):
        name = ROW
        project = f"{PROJECT}/{PROJECT}.csproj"
        sdk = '<PackageReference Include="Microsoft.NET.Test.Sdk" />'
        for definition, errors in (("", [name]), (sdk, []), (sdk + "<IsTestProject>false</IsTestProject>", [name])):
            with self.subTest(definition=definition):
                files = {f"{PROJECT}/Cache.cs": THEORY, project: f'<Project>{definition}<PackageReference Include="xunit" /></Project>'}
                _, problems = CHECK(PROJECT_SOURCES(files), [Entry("fixture roster", name)])
                self.assertEqual(errors, [listed for _, listed, _ in problems])

    def test_unreadable_entries_are_counted_and_rejected(self):
        for name in ("not a name", METHOD + "(first=value)", METHOD + "(first:", ""):
            with self.subTest(name=name):
                counts, errors = self.check([THEORY], name)
                self.assertEqual({"fixture roster": 1}, counts)
                self.assertEqual([("fixture roster", name)], [(where, name) for where, name, _ in errors])

    def test_facts_have_no_suffix_and_successful_theory_rows_have_one(self):
        fact = THEORY.replace("[Theory, MemberData(nameof(Rows))]", "[Fact]").replace(
            "string first, Dictionary<string, List<int>> second", "")
        theory = fact.replace("[Fact]", "[Theory, InlineData()]")
        for source, valid, invalid in ((fact, METHOD, METHOD + "()"), (theory, METHOD + "()", METHOD), (THEORY, ROW, METHOD)):
            with self.subTest(valid=valid):
                self.assertEqual([], self.check([source], valid)[1])
                self.assertEqual([invalid], [name for _, name, _ in self.check([source], invalid)[1]])

    def test_partial_nested_class_inherits_a_theory_from_its_generic_base(self):
        base = """
            namespace Engine {
                abstract class GenericBase<T, TKey> {
                    [Contract]
                    public void Runs(T value) => Do(value);
                }
                public class ContractAttribute : ParentAttribute { }
                public class ParentAttribute : Xunit.TheoryAttribute { }
            }
        """
        part = """
            namespace Engine;
            public partial class Outer {
                public partial class Child : GenericBase<List<int>, string> { }
            }
        """
        other = """
            namespace Engine;
            public partial class Outer {
                public partial class Child {
                    [Xunit.Fact] void Local() { }
                }
            }
        """
        inherited, local = "Engine.Outer+Child.Runs(value: 4)", "Engine.Outer+Child.Local"
        self.assertEqual([], self.check([base, part, other], inherited, local)[1])
        errors = self.check([base, part.replace(": GenericBase<List<int>, string>", ""), other], inherited, local)[1]
        self.assertEqual([inherited], [name for _, name, _ in errors])

    def test_a_base_class_counts_in_whichever_part_of_a_partial_class_it_stands(self):
        parts = [THEORY.replace("class CacheTests", "abstract class Base"), "namespace Engine; public partial class Child : Base { }",
                 "namespace Engine; public partial class Child : IDisposable { }"]
        name = ROW.replace("CacheTests", "Child")
        for order in (parts, parts[::-1]):
            self.assertEqual([], self.check(order, name)[1])

    def test_an_attribute_counts_in_whichever_part_its_base_class_stands(self):
        parts = [THEORY.replace("[Theory,", "[Rows,"), "partial class RowsAttribute : TheoryAttribute { }", "partial class RowsAttribute : ITraitAttribute { }"]
        for order in (parts, parts[::-1]):
            self.assertEqual([], self.check(order, ROW)[1])

    def test_a_required_test_does_not_stand_behind_a_preprocessor_condition(self):
        for source, listed in (
            (THEORY.replace("    [Theory", "#if DEBUG\n    [Theory").replace("{ }\n", "{ }\n#endif\n"), False),
            ("#if DEBUG" + THEORY + "#else" + THEORY.replace("first", "renamed") + "#endif\n", False),
            ("#if DEBUG" + THEORY + "#if TRACE\n#endif\n#endif\n", False),
            ("#if DEBUG\n#if TRACE\n#endif" + THEORY + "#endif\n", False),
            (THEORY.replace("    [Theory, MemberData(nameof(Rows))]\n", "#if DEBUG\n    [Theory, MemberData(nameof(Rows))]\n#endif\n"), False),
            (THEORY.replace("class CacheTests", "abstract class Base") + "#if DEBUG\npublic class CacheTests : Base { }\n#endif\n", False),
            ("#if DEBUG\nusing System;\n#endif" + THEORY, True),
        ):
            with self.subTest(source=source):
                self.assertEqual([] if listed else [ROW], [name for _, name, _ in self.check([source], ROW)[1]])
                for mode in ("selector", "fragment"):
                    problems = CHECK([(PROJECT, "Fixture.cs", source)], [Entry("fixture roster", METHOD, PROJECT, mode)])[1]
                    self.assertEqual(listed, not problems)

    def test_display_name_is_the_result_base_and_keeps_the_argument_names(self):
        display = "Read (with cache)"
        source = THEORY.replace("[Theory,", f'[Theory(DisplayName = "{display}"),')
        self.assertEqual([], self.check([source], ROW.replace(METHOD, display))[1])
        self.assertEqual([ROW], [name for _, name, _ in self.check([source], ROW)[1]])
        other = "namespace Engine; class OtherTests { [Fact(DisplayName = nameof(Other))] public void Other() { } }"
        unread = ["Engine.OtherTests.Other", "nameof(Other)"]
        self.assertEqual(unread, [name for _, name, _ in self.check([THEORY, other], ROW, *unread)[1]])

    def test_a_roster_names_the_method_of_a_theory_without_rows(self):
        lists = dict.fromkeys(("required", "candidate_required", "stock_hosts", "control_required", "timestamp_cases", "device_free_cases",
                               "control_only_cases", "known_control_failures", "sample_profile_cases"), {})
        lists |= dict.fromkeys(("windows_required", "positive", "known_control_findings", "skips", "candidate_positive", "window_qualification",
                                "window_capture", "candidate_methods", "candidate_prefixes"), ())
        row = {"assembly": PROJECT, "method": METHOD, "suffixes": []}
        self.assertEqual([Entry(f"{VULKAN} [required_theory_rows]", METHOD, PROJECT, "method")],
                         list(vulkan_entries(VULKAN, lists | {"required_theory_rows": {"leg": [row]}})))
        self.assertEqual([Entry(f"{METAL} [required_theory_rows]", METHOD, None, "method")],
                         list(metal_entries(METAL, lists | {"required_theory_rows": {METHOD: []}})))

    def test_native_tables_classify_by_suite_even_when_a_managed_name_is_unreadable(self):
        data = {
            TILES: json.dumps({"companions": {"managed": {"case": "CacheTests.Reads"}}, "pending": []}),
            ORACLE: 'var manifest = new { companions = new { managed = new { restored = "CacheTests.Reads" } } };',
        }
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            checker = root / REQUIRED
            checker.parent.mkdir(parents=True)
            checker.write_text(
                'name = "Unreadable"' '\n'
                'REQUIRED = {"loader": {name}, "managed-gpu": {name}, "gpu-suite": {name}, "ctest": {"raw.NativeCase"}}' '\n'
                'FAULT_PARTS = {}' '\n'
                'CTEST_SUITES = {"ctest"}' '\n'
                'TILE_FQN = "Engine.CacheTests.Reads"' '\n'
                'TILE_COMPANIONS = {"managed": {"case": "CacheTests.Reads"}}' '\n'
                'distinct_keys = dict' '\n'
                'def tile_witness_companions(inventory): return {}' '\n',
                encoding="utf-8",
            )
            (root / RUNNER).write_text(f'REQUIRED_SUITES = {{"{PROJECT}/{PROJECT}.csproj": "loader"}}\nWINDOWS_SUITES = {{}}\n', encoding="utf-8")
            entries = required_entries(root, data)
            for suite, project in (("loader", PROJECT), ("managed-gpu", "KhaozEngine.Gpu.Vulkan.Tests"), ("gpu-suite", "KhaozEngine.Render.Tests")):
                self.assertEqual(Entry(f"{REQUIRED} [{suite}]", "Unreadable", project), next(entries))
            self.assertEqual([
                Entry(f"{REQUIRED} [TILE_FQN]", METHOD, WORLD_PROJECT),
                Entry(f"{REQUIRED} [TILE_COMPANIONS.managed].case", WORLD_DATA + "CacheTests.Reads", WORLD_PROJECT),
                Entry(f"{TILES} [companions.managed].case", WORLD_DATA + "CacheTests.Reads", WORLD_PROJECT),
                Entry(f"{ORACLE} [companions.managed].restored", WORLD_DATA + "CacheTests.Reads", WORLD_PROJECT),
            ], [next(entries) for _ in range(4)])


    def test_sources_come_from_the_index_or_from_the_working_copy_that_differs(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            git = lambda *args: subprocess.run(["git", "-C", temp, *args], check=True, capture_output=True)
            git("init", "-q")
            for name in ("Same.cs", "Changed.cs", "Deleted.cs"):
                (root / name).write_text("indexed", encoding="utf-8")
            git("add", ".")
            (root / "Changed.cs").write_text("on disk", encoding="utf-8")
            (root / "Deleted.cs").unlink()
            for name in ("Announced.cs", "Untracked.cs"):
                (root / name).write_text("new", encoding="utf-8")
            git("add", "-N", "Announced.cs")
            self.assertEqual({"Same.cs": "indexed", "Changed.cs": "on disk", "Announced.cs": "new"},
                             dict(tracked(root, "*.cs", working=True)))
            self.assertEqual({"Same.cs", "Changed.cs", "Deleted.cs", "Announced.cs"}, set(dict(tracked(root, "*.cs"))))

    def test_a_native_test_does_not_skip_by_operating_system_alone(self):
        attribute = """
            [TraitDiscoverer("KhaozEngine.Tests.Native.NativeTraitDiscoverer", "KhaozEngine.TestSupport.Native")]
            sealed class PosixFactAttribute : FactAttribute
            {
                public PosixFactAttribute() => Skip = OperatingSystem.IsWindows() ? "Needs POSIX." : null;
            }
        """
        ordinary = attribute.replace("NativeTraitDiscoverer", "OtherTraitDiscoverer")
        test = "namespace Engine; public class FileTests { [PosixFact] public void Opens() { } }"
        trait = '[Trait("Category", "Native")] '
        for name, source, uses, refused in (
            ("its attribute gives the category", attribute, test, True),
            ("the method has the category", ordinary, test.replace("[PosixFact]", trait + "[PosixFact]"), True),
            ("the class has the category", ordinary, test.replace("public class", trait + "public class"), True),
            ("its rows skip", ordinary.replace(": FactAttribute", ": DataAttribute"), test.replace("[PosixFact]", trait + "[Theory, PosixFact]"), True),
            ("the method has the physics category", ordinary, test.replace("[PosixFact]", trait.replace("Native", "NativePhysics") + "[PosixFact]"), True),
            ("it runs on two systems only", attribute.replace("OperatingSystem.IsWindows()", "!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()"), test, True),
            ("another category", ordinary, test, False),
            ("the skip needs a missing right as well", attribute.replace("IsWindows()", "IsWindows() && !Environment.IsPrivilegedProcess"), test, False),
            ("the missing right comes first", attribute.replace("OperatingSystem", "!Environment.IsPrivilegedProcess && OperatingSystem"), test, False),
            ("the skip has another reason", attribute.replace("OperatingSystem.IsWindows()", "Missing()"), test, False),
        ):
            with self.subTest(name):
                found = system_skips({"A/PosixFactAttribute.cs": source, "A/FileTests.cs": uses})
                self.assertEqual([("A/FileTests.cs", "Engine.FileTests.Opens")] if refused else [], [each[:2] for each in found])


if __name__ == "__main__":
    unittest.main()

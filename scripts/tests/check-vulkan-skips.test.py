#!/usr/bin/env python3
"""Every test that can skip on the hosted Vulkan legs needs its row in the roster."""
import json
import os
import pathlib
import runpy
import subprocess
import sys
import tempfile
import unittest

SCRIPT = pathlib.Path(__file__).resolve().parents[1] / "check-vulkan-skips.py"
sys.path.insert(0, str(SCRIPT.parent))
CHECK = runpy.run_path(str(SCRIPT))["check"]
SOLUTION = '<Solution><Project Path="Engine.Tests/Engine.Tests.csproj" /></Solution>'
SOURCE = "Engine.Tests/Gpu/CacheTests.cs"
TEST = "Engine.Tests.Gpu.CacheTests.StartsWarm"
ROW = {"assembly": "Engine.Tests", "reason": "Runs on Linux.", "methods": [TEST]}
COMPILER = "LLVM 21.1.4"


def source(attributes, *, on_class="", method="public async Task StartsWarm(string home)"):
    return f"namespace Engine.Tests.Gpu;\n{on_class}\npublic sealed class CacheTests : IDisposable\n{{\n    {attributes}\n    {method}\n    {{\n    }}\n}}\n"


class CheckVulkanSkipsTests(unittest.TestCase):
    def missing(self, text, rows=(ROW,), extra=None, solution=SOLUTION):
        return [name for _, name, _ in CHECK({"skips": rows}, solution, COMPILER, {SOURCE: text, **(extra or {})}.items())[1]]

    def test_a_skipping_test_needs_its_row(self):
        for attributes in ("[LinuxTheory]\n    [InlineData(\"home\",\n        Kind.Second)] // two lines\n    [InlineData(\"data\")]", "[Trait(\"Issue\", \"1\"), NativeFact]", "[Fact(Skip = \"later\")]",
                           "[Xunit.Fact(Skip = \"r\")]", "[FactAttribute(Skip = \"r\")]", "[global::Engine.NativeFact]", "[Fact(\n        Skip = \"r\")]",
                           "[method: LinuxFact]", "[Theory]\n    [InlineData(1, Skip = \"r\")]", "[\n        LinuxFact\n    ]",
                           "[LinuxFact] // [Trait(\"VulkanFixture\", \"Required\")]", "/* [Fact] */ [LinuxFact]",
                           "[Fact(/* why */ Skip = \"r\")]", "[Fact(Skip /* why */ = \"r\")]",
                           "[LinuxFact]\n#if DEBUG\n    [Trait(\"VulkanFixture\", \"Required\")]\n#endif",
                           "#if DEBUG\n    [Fact]\n#else\n    [LinuxFact]\n#endif"):
            with self.subTest(attributes=attributes):
                self.assertEqual([TEST], self.missing(source(attributes), rows=()))
                self.assertEqual([], self.missing(source(attributes)))

    def test_a_row_for_another_project_or_an_old_name_does_not_count(self):
        for row in ({**ROW, "assembly": "Render.Tests"}, {**ROW, "methods": [TEST + "LikeTheControl"]}):
            with self.subTest(row=row):
                self.assertEqual([TEST], self.missing(source("[LinuxTheory]"), rows=(row,)))

    def test_a_test_that_runs_there_or_is_not_selected_needs_none(self):
        for attributes, on_class in (("[Fact]", ""), ("[GpuFact]", ""), ("[NativeFact]\n    [Trait(\"VulkanFixture\", \"Required\")]", ""),
                                     ("[MetalFact]", "[Trait(\"NativeRendererGpu\", \"Required\")]"),
                                     ("// [LinuxTheory]\n    [Fact]", ""), ("/* [LinuxTheory] */ [Fact]", ""),
                                     ("[Fact]\n    [Trait(\"Note\", \"[LinuxFact(Skip = 1)] { class\")]", ""),
                                     ("#if DEBUG\n    [NativeFact]\n    [Trait(\"VulkanFixture\", \"Required\")]", "")):
            with self.subTest(attributes=attributes, on_class=on_class):
                self.assertEqual([], self.missing(source(attributes, on_class=on_class), rows=()))

    def test_a_class_trait_reaches_the_other_part_of_the_class_only(self):
        traited = source("[Fact]", on_class='[Trait("VulkanFixture", "Required")]', method="public void Runs()")
        other = traited.replace("class CacheTests", "class OtherTests")
        self.assertEqual([], self.missing(source("[NativeFact]"), rows=(), extra={"Engine.Tests/Gpu/CacheTests.Part.cs": traited}))
        self.assertEqual([TEST], self.missing(source("[NativeFact]"), rows=(), extra={"Engine.Tests/Gpu/OtherTests.cs": other}))

    def test_a_nested_class_has_its_runtime_name(self):
        for inner in ("    public sealed class Inner\n    {\n        [LinuxFact]\n        public void Runs() { }\n    }\n",
                      "public class Inner { string brace = \"{\"; char other = '{'; [LinuxFact] public void Runs() => Do(() => { }); }\n"):
            with self.subTest(inner=inner):
                self.assertEqual(["Engine.Tests.Gpu.CacheTests+Inner.Runs"], self.missing(source("[Fact]").replace("    [Fact]", inner + "    [Fact]")))

    def test_a_generic_class_is_not_its_plain_namesake(self):
        generic = source("[Fact]", on_class='[Trait("VulkanFixture", "Required")]').replace("class CacheTests", "class CacheTests<TStore>")
        self.assertEqual([TEST], self.missing(source("[NativeFact]"), rows=(), extra={"Engine.Tests/Gpu/Generic.cs": generic}))

    def test_a_row_of_data_needs_the_approval_the_receipt_accepts_for_it(self):
        def attribute(name):
            return {f"Engine.Tests/Gpu/{name}Attribute.cs": f'class {name}Attribute : DataAttribute {{ const string Reason = "Runs "\n    + "on Linux."; bool on = name == "llvmpipe"; }}'}

        compiler = source("[GpuTheory]\n    [LavapipeEntryRuleData(Upscale.Native)]\n    [LavapipeEntryRuleData(Upscale.Quality)]\n    [InlineData(Upscale.Performance)]",
                          method="public void StartsWarm(Upscale preset)")
        cases = [f"{TEST}(preset: {name})" for name in ("Native", "Quality")]
        row = {"assembly": "Engine.Tests", "reason": ROW["reason"], "windows_compiler": COMPILER, "cases": cases}
        renamed = [case.replace("StartsWarm", "StartsCold") for case in cases]
        for expected, text, approval in (([], compiler, row), (cases[1:], compiler, {**row, "cases": cases[:1]}),
                                         (renamed, compiler.replace("StartsWarm", "StartsCold"), row),
                                         (cases, compiler, {**row, "windows_compiler": "LLVM 22.1.8"}),
                                         (cases, compiler, {**row, "reason": "Runs on Windows."}), (cases, compiler, {**row, "reason": "llvmpipe"}),
                                         (cases, compiler, {**row, "cases": [TEST]}), (cases, compiler, ROW)):
            with self.subTest(approval=approval):
                self.assertEqual(expected, self.missing(text, rows=(approval,), extra=attribute("LavapipeEntryRuleData")))

        provider, case = source("[Theory]\n    [UploadBlocksData(1)]", method="public void StartsWarm(int count)"), f"{TEST}(count: 1)"
        for expected, approval in (([], {**ROW, "provider": "control"}), ([case], {**ROW, "provider": "candidate"}), ([case], ROW),
                                   ([case], {**ROW, "provider": "control", "reason": "Runs on Windows."}),
                                   ([case], {**ROW, "provider": "control", "methods": [case]}), ([case], {**row, "cases": [case]})):
            with self.subTest(approval=approval):
                self.assertEqual(expected, self.missing(provider, rows=(approval,), extra=attribute("UploadBlocksData")))
        self.assertEqual([TEST], self.missing(source("[LinuxTheory]"), rows=({**ROW, "provider": "control"},)))

    def test_an_approved_case_does_not_approve_the_method(self):
        row = {"assembly": "Engine.Tests", "reason": "r", "windows_compiler": COMPILER, "cases": [f"{TEST}(home: a)"]}
        self.assertEqual([TEST], self.missing(source("[LinuxTheory]"), rows=(row,)))

    def test_a_method_the_check_cannot_read_is_reported(self):
        self.assertEqual([f"{SOURCE}: public int Value"], self.missing(source("[LinuxTheory]", method="public int Value")))
        self.assertEqual([], self.missing(source("[LinuxTheory]\n#pragma warning disable xUnit1026", method="public void\n        StartsWarm()")))

    def test_a_file_the_check_cannot_follow_is_reported(self):
        self.assertEqual([f"{SOURCE}: a bracket has no partner"], self.missing(source("[LinuxTheory]").rstrip().removesuffix("}")))
        for alias in ("using Paused = Xunit.FactAttribute;", "global using Fact = Engine.LinuxFactAttribute;", "using Paused = Xunit . FactAttribute ;"):
            with self.subTest(alias=alias):
                self.assertEqual([f"{SOURCE}: {alias.removeprefix('global ')}"], self.missing(f"{alias}\n{source('[Paused]')}"))
        for declared in ("class RowsAttribute(int count) : DataAttribute", "class Paused : Xunit.FactAttribute"):
            with self.subTest(declared=declared):
                self.assertEqual([f"Engine.TestKit/Rows.cs: {declared}"],
                                 self.missing(source("[Fact]"), extra={"Engine.TestKit/Rows.cs": f"public sealed {declared}\n{{\n}}\n"}))

        self.assertEqual([f"{SOURCE}: using Paused = Xunit /* unit */ . FactAttribute;"],
                         self.missing("using Paused = Xunit /* unit */ . FactAttribute;\n" + source("[Paused]")))
        for inert in ("// using Paused = Xunit.FactAttribute;", 'class Text { string text = "class RowsAttribute : DataAttribute"; }'):
            with self.subTest(inert=inert):
                self.assertEqual([], self.missing(source("[Fact]"), extra={"Engine.TestKit/Rows.cs": inert}))

    def test_a_bracket_inside_a_string_hides_no_test(self):
        for text in ('$"{string.Join("[", items)}"', '$@"{string.Join("[", items)}"', '""""three """ [ """"', '$$"""{ [ {{x}} """', '@"""["', '"\\"["'):
            with self.subTest(text=text):
                self.assertEqual([TEST], self.missing(source(f"string Text => {text};\n    [LinuxTheory]"), rows=()))

    def test_only_the_projects_of_the_solution_count(self):
        self.assertEqual([], self.missing(source("[LinuxTheory]"), rows=(), solution="<Solution></Solution>"))

    def test_the_script_reads_the_staged_tree_and_fails_when_it_finds_no_approved_skip(self):
        def run(text):
            pathlib.Path(folder, SOURCE).write_text(text, encoding="utf-8")
            subprocess.run([*git, "add", "."], env=env, check=True)
            return subprocess.run([sys.executable, "-B", str(SCRIPT), folder], capture_output=True, text=True)

        with tempfile.TemporaryDirectory() as folder:
            env, git = dict(os.environ, GIT_CONFIG_GLOBAL=os.devnull, GIT_CONFIG_SYSTEM=os.devnull), ["git", "-C", folder]
            for name, content in (("scripts/vulkan-suite-roster.json", json.dumps({"skips": [ROW]})), ("KhaozEngine.slnx", SOLUTION),
                                  ("scripts/windows-vulkan-leg-driver.json", json.dumps({"compiler": COMPILER})), (SOURCE, "")):
                pathlib.Path(folder, name).parent.mkdir(parents=True, exist_ok=True)
                pathlib.Path(folder, name).write_text(content, encoding="utf-8")
            subprocess.run([*git, "init", "-q"], env=env, check=True)

            self.assertEqual(0, run(source("[LinuxTheory]")).returncode)
            renamed = run(source("[LinuxTheory]", method="public void StartsCold()"))
            self.assertEqual(1, renamed.returncode)
            self.assertIn("Engine.Tests.Gpu.CacheTests.StartsCold [LinuxTheory]", renamed.stderr)
            self.assertEqual(1, run(source("[Fact]")).returncode)


if __name__ == "__main__":
    unittest.main()

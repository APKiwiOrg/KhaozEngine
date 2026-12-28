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
CHECK = runpy.run_path(str(SCRIPT))["check"]
SOLUTION = '<Solution><Project Path="Engine.Tests/Engine.Tests.csproj" /></Solution>'
SOURCE = "Engine.Tests/Gpu/CacheTests.cs"
TEST = "Engine.Tests.Gpu.CacheTests.StartsWarm"
ROW = {"assembly": "Engine.Tests", "reason": "Runs on Linux.", "methods": [TEST]}


def source(attributes, *, on_class="", method="public async Task StartsWarm(string home)"):
    return f"namespace Engine.Tests.Gpu;\n{on_class}\npublic sealed class CacheTests : IDisposable\n{{\n    {attributes}\n    {method}\n    {{\n    }}\n}}\n"


class CheckVulkanSkipsTests(unittest.TestCase):
    def missing(self, text, rows=(ROW,), extra=None, solution=SOLUTION):
        return [name for _, name, _ in CHECK({"skips": rows}, solution, {SOURCE: text, **(extra or {})}.items())[1]]

    def test_a_skipping_test_needs_its_row(self):
        for attributes in ("[LinuxTheory]\n    [InlineData(\"home\",\n        Kind.Second)] // two lines\n    [InlineData(\"data\")]", "[Trait(\"Issue\", \"1\"), NativeFact]", "[Fact(Skip = \"later\")]",
                           "[Xunit.Fact(Skip = \"r\")]", "[FactAttribute(Skip = \"r\")]", "[global::Engine.NativeFact]", "[Fact(\n        Skip = \"r\")]",
                           "[method: LinuxFact]", "[Theory]\n    [InlineData(1, Skip = \"r\")]", "[\n        LinuxFact\n    ]",
                           "[LinuxFact] // [Trait(\"VulkanFixture\", \"Required\")]", "/* [Fact] */ [LinuxFact]"):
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
                                     ("[Fact]\n    [Trait(\"Note\", \"[LinuxFact(Skip = 1)] { class\")]", "")):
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

    def test_a_row_of_data_that_can_skip_needs_its_case(self):
        text = source("[GpuTheory]\n    [CompilerData(Upscale.Native)]\n    [CompilerData(Upscale.Quality)]\n    [InlineData(Upscale.Performance)]",
                      method="public void StartsWarm(Upscale preset)")
        cases = [f"{TEST}(preset: {name})" for name in ("Native", "Quality")]
        row = {"assembly": "Engine.Tests", "reason": "r", "windows_compiler": "LLVM 21.1.4"}
        self.assertEqual([], self.missing(text, rows=({**row, "cases": cases},)))
        self.assertEqual(cases[1:], self.missing(text, rows=({**row, "cases": cases[:1]},)))
        renamed = self.missing(text.replace("StartsWarm", "StartsCold"), rows=({**row, "cases": cases},))
        self.assertEqual([case.replace("StartsWarm", "StartsCold") for case in cases], renamed)

    def test_an_approved_case_does_not_approve_the_method(self):
        row = {"assembly": "Engine.Tests", "reason": "r", "windows_compiler": "LLVM 21.1.4", "cases": [f"{TEST}(home: a)"]}
        self.assertEqual([TEST], self.missing(source("[LinuxTheory]"), rows=(row,)))

    def test_a_method_the_check_cannot_read_is_reported(self):
        self.assertEqual([f"{SOURCE}: public int Value"], self.missing(source("[LinuxTheory]", method="public int Value")))
        self.assertEqual([], self.missing(source("[LinuxTheory]\n#pragma warning disable xUnit1026", method="public void\n        StartsWarm()")))

    def test_only_the_projects_of_the_solution_count(self):
        self.assertEqual([], self.missing(source("[LinuxTheory]"), rows=(), solution="<Solution></Solution>"))

    def test_the_script_reads_the_staged_tree_and_fails_when_it_finds_no_approved_skip(self):
        def run(text):
            pathlib.Path(folder, SOURCE).write_text(text, encoding="utf-8")
            subprocess.run([*git, "add", "."], env=env, check=True)
            return subprocess.run([sys.executable, "-B", str(SCRIPT), folder], capture_output=True, text=True)

        with tempfile.TemporaryDirectory() as folder:
            env, git = dict(os.environ, GIT_CONFIG_GLOBAL=os.devnull, GIT_CONFIG_SYSTEM=os.devnull), ["git", "-C", folder]
            for name, content in (("scripts/vulkan-suite-roster.json", json.dumps({"skips": [ROW]})), ("KhaozEngine.slnx", SOLUTION), (SOURCE, "")):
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

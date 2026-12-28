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
        for attributes in ("[LinuxTheory]\n    [InlineData(\"home\",\n        Kind.Second)] // two lines\n    [InlineData(\"data\")]", "[Trait(\"Issue\", \"1\"), NativeFact]", "[Fact(Skip = \"later\")]"):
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
                                     ("// [LinuxTheory]\n    [Fact]", "")):
            with self.subTest(attributes=attributes, on_class=on_class):
                self.assertEqual([], self.missing(source(attributes, on_class=on_class), rows=()))

    def test_a_class_trait_reaches_the_other_part_of_the_class_only(self):
        traited = source("[Fact]", on_class='[Trait("VulkanFixture", "Required")]', method="public void Runs()")
        other = traited.replace("class CacheTests", "class OtherTests")
        self.assertEqual([], self.missing(source("[NativeFact]"), rows=(), extra={"Engine.Tests/Gpu/CacheTests.Part.cs": traited}))
        self.assertEqual([TEST], self.missing(source("[NativeFact]"), rows=(), extra={"Engine.Tests/Gpu/OtherTests.cs": other}))

    def test_a_nested_class_has_its_runtime_name(self):
        nested = source("[Fact]").replace("    [Fact]", "    public sealed class Inner\n    {\n        [LinuxFact]\n        public void Runs() { }\n    }\n    [Fact]")
        self.assertEqual(["Engine.Tests.Gpu.CacheTests+Inner.Runs"], self.missing(nested))

    def test_a_method_the_check_cannot_read_is_reported(self):
        split = source("[LinuxTheory]", method="public void\n        StartsWarm()")
        self.assertEqual([f"{SOURCE}.public void"], self.missing(split))
        self.assertEqual([], self.missing(source("[LinuxTheory]\n#pragma warning disable xUnit1026")))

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

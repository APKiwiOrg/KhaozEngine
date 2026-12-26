#!/usr/bin/env python3
"""Exercise the break runner on a small C# library and its test project."""

import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

from native_break_fixture import ROOT, Tree

sys.path.insert(0, str(ROOT / "scripts"))
import native_break_csharp
from native_break_faults import Fault, Record

FRAMEWORK = "net10.0"
PACKAGES = ("Microsoft.NET.Test.Sdk", "xunit", "xunit.runner.visualstudio", "Microsoft.Data.Sqlite",
            "SQLitePCLRaw.lib.e_sqlite3")
PROJECT = """<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>{framework}</TargetFramework>
    <PathMap>$(MSBuildProjectDirectory)/=/_1/</PathMap></PropertyGroup>
  <ItemGroup>{items}</ItemGroup>
</Project>
"""
# The tests use Rows and Shelf, Shelf uses Rows and compiles one of its files too, and Tool only helps to build them.
SOURCES = {
    "Directory.Build.targets": """<Project>
  <PropertyGroup Condition="'$(MSBuildProjectName)' == 'Rows'">
    <PrepareResourcesDependsOn>PrepareBundle;$(PrepareResourcesDependsOn)</PrepareResourcesDependsOn>
  </PropertyGroup>
  <Target Name="PrepareBundle" Inputs="bundle.txt" Outputs="$(IntermediateOutputPath)prepared.bin">
    <Error Condition="'$(SkipCompilerExecution)' == 'true'" Text="The bundle must not be prepared again" />
    <Copy SourceFiles="bundle.txt" DestinationFiles="$(IntermediateOutputPath)prepared.bin" />
  </Target>
  <Target Name="IncludeBundle" AfterTargets="PrepareBundle">
    <ItemGroup>
      <EmbeddedResource Include="$(IntermediateOutputPath)prepared.bin" LogicalName="Rows.Prepared"
                        WithCulture="false" Type="Non-Resx" />
    </ItemGroup>
  </Target>
</Project>
""",
    "Rows/bundle.txt": "ready",
    "Rows/Data/Limit.txt": "four",
    "Rows/Embedded.cs": "namespace Rows; public class Embedded { public int Value => 3; }",
    "Rows/Row.cs": """[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Rows.Tests")]
namespace Rows;
public static class Row
{
    internal const int Hidden = 7;
    // The first of the rows.
    public const int Limit = 4;
    public static int LimitNow() => Limit;
    public static int First(int[] rows) => rows[0];
    public static int Last(int[] rows) => rows.Length > 0 ? rows[^1] : 0;
    public static int Width(int columns) => columns * 2;
    public static int Step(int step = 2) => step;
    public static int Stride() => Strides.Value();
    public static int Unused() => 1;
    public static string Caller() => PathOf();
    static string PathOf([System.Runtime.CompilerServices.CallerFilePath] string file = "") => file;
}
""",
    "Rows/Strides.cs": "namespace Rows;\ninternal static class Strides { internal static int Value() => 3; }\n",
    "Rows/Names.cs": "namespace Rows;\ninternal static class Names { internal const string First = \"first\"; }\n",
    "Lost/Lost.cs": "namespace Lost;\ninternal static class Lost { internal const int Limit = 4; }\n",
    "Shelf/Board.cs": """namespace Shelf;
public static class Board
{
    public const int Limit = Rows.Row.Limit + 1;
    public static int Stride() => Rows.Strides.Value();
}
""",
    "Rows.Tests/RowTests.cs": """using Shelf;
using Xunit;
using System.IO;
using System.Threading;
using Microsoft.Data.Sqlite;
using System.Linq;
using System.Collections.Generic;
namespace Rows.Tests;
public class Alphabetical : Xunit.Sdk.ITestCaseOrderer
{
    public IEnumerable<T> OrderTestCases<T>(IEnumerable<T> cases) where T : Xunit.Abstractions.ITestCase
        => cases.OrderBy(item => item.DisplayName);
}
[TestCaseOrderer("Rows.Tests.Alphabetical", "Rows.Tests")]
public class RowTests
{
    public static bool Shared;
    [Fact] public void A_fresh_process() { Assert.False(Shared); Shared = true; }
    [Fact] public void Caller_is_mapped() => Assert.Equal("/_1/Row.cs", Row.Caller());
    [Theory, InlineData(3)] public void Identified(int input) => Assert.Equal(3, input);
    [Fact] public void Resources_are_usable()
    {
        var assembly = typeof(Row).Assembly;
        string Read(string name)
        {
            using var stream = new StreamReader(assembly.GetManifestResourceStream(name));
            return stream.ReadToEnd();
        }
        Assert.Equal("ready", Read("Rows.Prepared"));
        Assert.Equal("four", Read("Rows.Data.Limit.txt"));
        Assert.Equal(3, Row.First([3, 5]));
    }
    [Fact] public void Bad_input() => throw new InvalidDataException("missing row 109");
    [Fact] public void Native_query()
    {
        using var database = new SqliteConnection("Data Source=:memory:");
        database.Open();
        using var query = database.CreateCommand();
        query.CommandText = "SELECT 3";
        Assert.Equal((long)Row.First([3, 5]), (long)query.ExecuteScalar());
    }
    [Fact] public void Worker_finishes()
    {
        var ready = new ManualResetEventSlim();
        var release = new ManualResetEventSlim(Row.First([3, 5]) == 3);
        var worker = new Thread(() => { ready.Set(); release.Wait(); });
        worker.Start();
        ready.Wait();
        Assert.True(worker.Join(500));
    }
    [Fact] public void Output_is_not_a_crash()
    {
        System.Console.WriteLine("Test host process crashed");
        Assert.Equal(3, Row.First([3, 5]));
    }
    [Fact] public void First_is_first() => Assert.Equal(3, Row.First([3, 5]));
    [Fact] public void Last_is_last() => Assert.Equal(5, Row.Last([3, 5]));
    [Fact] public void Limit_is_four() { int limit = Row.Limit; Assert.Equal(4, limit); }
    [Fact] public void Limit_is_one_more_on_a_board() { int limit = Board.Limit; Assert.Equal(5, limit); }
    [Fact] public void Limit_is_the_same_everywhere() { int limit = Row.Limit; Assert.Equal(limit, Row.LimitNow()); }
    [Fact] public void Hidden_is_seven() { int hidden = Row.Hidden; Assert.Equal(7, hidden); }
    [Fact] public void Step_is_two() => Assert.Equal(2, Row.Step());
    [Fact] public void Stride_is_three() => Assert.Equal(3, Row.Stride());
    [Fact] public void Stride_is_three_on_a_board() => Assert.Equal(3, Board.Stride());
    [Theory, InlineData(1, 2), InlineData(3, 6)]
    public void Width_is_double(int columns, int width) => Assert.Equal(width, Row.Width(columns));
    private static bool ready;
    [Fact] public void Prepare()
    {
        ready = true;
        if (Row.First([3, 5]) != 3) File.WriteAllText("left", "changed");
        Assert.Equal(3, Row.First([3, 5]));
    }
    [Fact] public void Requires_prepare() => Assert.True(ready);
    [Fact] public void Starts_clean() => Assert.False(File.Exists("left"));
    [Fact] public void Exclusive()
    {
        using var held = File.Open(System.Environment.GetEnvironmentVariable("RESOURCE"),
                                   FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        using var child = System.Diagnostics.Process.Start("dotnet", "--version");
        child.WaitForExit();
        Assert.Equal(3, Row.First([3, 5]));
    }
    [Fact] public void Failing() => Assert.Equal(4, Row.First([3, 5]));
}
public class OtherTests
{
    [Fact] public void Another_process() { Assert.False(RowTests.Shared); RowTests.Shared = true; }
}
""",
}


def package_references():
    known = dict(re.findall(r'<PackageVersion Include="([^"]+)" Version="([^"]+)"',
                            (ROOT / "Directory.Packages.props").read_text(encoding="utf-8")))
    return "".join(f'<PackageReference Include="{name}" Version="{known[name]}" />' for name in PACKAGES)


def fault(name, file, old, new, *tests, **more):
    named = [test if test.startswith("~") else f"Rows.Tests.RowTests.{test}" for test in tests]
    return {"name": name, "file": file, "old": old, "new": new, "tests": named, **more}


def row_fault(name, old, new, *tests, **more):
    return fault(name, "Rows/Row.cs", old, new, *tests, **more)


FIRST = row_fault("first-is-second", "rows[0]", "rows[1]", "First_is_first")
STOPS = ("=> rows[0];", "{ System.Environment.Exit(0); return 0; }", "First_is_first")
OUTCOMES = [
    (FIRST, "caught"),
    (row_fault("bundle", "rows[0]", "rows[1]", "Resources_are_usable"), "caught"),
    (row_fault("diagnostic", "rows[0]", "rows[1]", "Bad_input"), "unclear"),
    (row_fault("native-query", "rows[0]", "rows[1]", "Native_query"), "caught"),
    (row_fault("join", "rows[0]", "rows[1]", "Worker_finishes"), "caught"),
    (row_fault("only-first", "rows[0]", "rows[1]", "First_is_first", "Last_is_last"), "caught"),
    (row_fault("printed", "Unused() => 1", "Unused() => 2", "Output_is_not_a_crash"), "survived"),
    (row_fault("separate", "Unused() => 1", "Unused() => 2", "A_fresh_process", "~Another_process"), "survived"),
    (row_fault("mapped", "Unused() => 1", "Unused() => 2", "Caller_is_mapped"), "survived"),
    (fault("different-row", "Rows.Tests/RowTests.cs", "InlineData(3)", "InlineData(4)", "Identified"), "unclear"),
    (row_fault("FOLD", "rows[0]", "rows[1]", "First_is_first"), "caught"),
    (row_fault("fold", "rows[0]", "rows[1]", "First_is_first"), "caught"),
    (row_fault("writes", "rows[0]", "rows[1]", "Prepare"), "caught"),
    (row_fault("clean", "Unused() => 1", "Unused() => 2", "Starts_clean"), "survived"),
    (row_fault("order", "Unused() => 1", "Unused() => 2", "Requires_prepare"), "unclear"),
    *((row_fault(name, "Unused() => 1", "Unused() => 2", "Exclusive"), "survived")
      for name in ("one", "two", "three")),
    *((row_fault(name, "rows[0]", "rows[1]", "First_is_first", name), "unclear")
      for name in ("Failing", "Absent")),
    # Only the second row of the theory can see this one.
    (row_fault("width-stops-at-four", "columns * 2", "System.Math.Min(columns * 2, 4)",
               "~Width_is_double(columns: 3"), "caught"),
    # The compiler puts these four into the projects that use them.
    (row_fault("limit-is-five", "Limit = 4", "Limit = 5", "Limit_is_four"), "caught"),
    (row_fault("limit-is-five-on-a-board", "Limit = 4", "Limit = 5", "Limit_is_one_more_on_a_board"), "caught"),
    (row_fault("hidden-is-eight", "Hidden = 7", "Hidden = 8", "Hidden_is_seven"), "caught"),
    (row_fault("step-is-three", "step = 2", "step = 3", "Step_is_two"), "caught"),
    (fault("stride-is-four", "Rows/Strides.cs", "3", "4", "Stride_is_three_on_a_board"), "caught"),
    (row_fault("crash-as-expected", *STOPS, expect="crash"), "caught"),
    (row_fault("limit-is-five-everywhere", "Limit = 4", "Limit = 5", "Limit_is_the_same_everywhere"), "survived"),
    (row_fault("width-is-long", "int Width(int columns)", "long Width(long columns)", "Width_is_double"), "survived"),
    (row_fault("last-takes-more", "rows.Length > 0", "rows.Length > 1", "Last_is_last"), "survived"),
    (row_fault("unused-is-two", "Unused() => 1", "Unused() => 2", "First_is_first"), "survived"),
    (row_fault("another-comment", "The first of the rows.", "The row that comes first.", "First_is_first"),
     "same code"),
    (row_fault("first-is-text", "rows[0]", '"text"', "First_is_first"), "not built"),
    (row_fault("last-of-text", "Last(int[] rows)", "Last(string rows)", "Last_is_last"), "not built"),
    (row_fault("first-ends-the-host", *STOPS), "unclear"),
]


class NativeStage(unittest.TestCase):
    def test_a_refusal_keeps_the_full_msbuild_error_and_names_the_release_build(self):
        with tempfile.TemporaryDirectory() as scratch:
            root = Path(scratch)
            project = root / "Rows.Tests/Rows.Tests.csproj"
            project.parent.mkdir()
            problem = "Missing khaoz_native at " + "nested/" * 50 + "missing-library"
            project.write_text(f"""<Project>
  <Target Name="Build">
    <Error Text="{problem}" />
  </Target>
</Project>""")
            with patch.object(native_break_csharp, "ROOT", root), self.assertRaises(ValueError) as refusal:
                native_break_csharp.Graph("Rows.Tests", root)
            self.assertIn(problem, str(refusal.exception))
            self.assertIn("sh scripts/build-release-tests.sh Rows.Tests/Rows.Tests.csproj", str(refusal.exception))

    def test_only_changed_native_assets_count_as_work_left(self):
        with tempfile.TemporaryDirectory() as scratch:
            folder = Path(scratch)
            output = folder / "out"
            project = folder / "stage.proj"
            targets = ROOT / "KhaozEngine.TestSupport.Native/StageNativeTestAssets.targets"
            project.write_text(f"""<Project>
  <PropertyGroup>
    <TargetDir>{output}/</TargetDir>
    <RuntimeIdentifier>linux-x64</RuntimeIdentifier>
    <KhaozNativeLibPath>{folder}</KhaozNativeLibPath>
    <KhaozNativeLibraryOnly>false</KhaozNativeLibraryOnly>
    <StageImageCodecAbiFixture>true</StageImageCodecAbiFixture>
    <StagePlatformFixture>true</StagePlatformFixture>
  </PropertyGroup>
  <Import Project="{targets}" />
</Project>""")
            library = "libkhaoz_native.so"
            fixture = "libkhaoz_native_stale_abi_fixture.so"
            (folder / library).write_bytes(b"library")
            (folder / fixture).write_bytes(b"fixture")
            command = ["dotnet", "msbuild", project, "-nodeReuse:false", "-nologo", "-t:StageNativeAssets"]
            subprocess.run(command, cwd=folder, check=True, capture_output=True)
            for directory, name in (("", library), ("runtimes/linux-x64/native", library),
                                    ("ImageCodecTestAssets", fixture), ("PlatformTestAssets", fixture)):
                with self.subTest(directory=directory):
                    self.assertEqual((output / directory / name).read_bytes(), (folder / name).read_bytes())
            question = [*command, "-question"]
            unchanged = subprocess.run(question, cwd=folder, capture_output=True, text=True)
            self.assertEqual(unchanged.returncode, 0, unchanged.stdout + unchanged.stderr)
            (folder / library).write_bytes(b"replacement")
            self.assertEqual(subprocess.run(question, cwd=folder, capture_output=True).returncode, 1)
            self.assertEqual((output / library).read_bytes(), b"library")


class CSharpRuns(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        scratch = tempfile.TemporaryDirectory(prefix="ke-break-csharp-")
        cls.addClassCleanup(scratch.cleanup)
        runsettings = "test-shared/ManagedImageCodec.runsettings"
        def project(items=""):
            return PROJECT.format(framework=FRAMEWORK, items=items)

        rows = '<ProjectReference Include="../Rows/Rows.csproj" />'
        shelf = '<ProjectReference Include="../Shelf/Shelf.csproj" />'
        tool = '<ProjectReference Include="../Tool/Tool.csproj" ReferenceOutputAssembly="false" />'
        cls.tree = Tree(scratch.name, {
            **SOURCES,
            "Rows/Rows.csproj": project('<EmbeddedResource Include="Data/Limit.txt" />'
                                        '<EmbeddedResource Include="Embedded.cs" LogicalName="Rows.Code" />'),
            "Shelf/Shelf.csproj": project(f'{rows}<Compile Include="../Rows/Strides.cs" />'),
            "Tool/Tool.csproj": project('<Compile Include="../Rows/Names.cs" />'),
            "Rows.Tests/Rows.Tests.csproj": project(f"{package_references()}{rows}{shelf}{tool}"),
            runsettings: (ROOT / runsettings).read_text(encoding="utf-8"),
            "nuget.config": '<configuration><packageSources><clear /><add key="nuget.org" '
                            'value="https://api.nuget.org/v3/index.json" /></packageSources></configuration>',
        })
        cls.tree.tool("dotnet", "build", "Rows.Tests", "-c", "Release", "-nodeReuse:false",
                      "-p:UseSharedCompilation=false")
        cls.before = cls.tree.state()

    def test_every_fault_gets_its_outcome_and_the_tree_stays_as_it_was(self):
        self.addCleanup(self.tree.remove_work)
        faults = self.tree.write_list("list", [fault for fault, _ in OUTCOMES], project="Rows.Tests")
        status, outcomes, output = self.tree.run(faults, RESOURCE=str(self.tree.scratch / "resource"))
        self.assertEqual(status, 1, output)
        self.assertEqual(set(outcomes), {fault["name"] for fault, _ in OUTCOMES}, output)
        for item, known in OUTCOMES:
            with self.subTest(fault=item["name"]):
                self.assertEqual(outcomes[item["name"]], known, output)
        with self.subTest(fault="diagnostic"):
            evidence = next(line for line in output.splitlines() if " diagnostic: " in line)
            self.assertIn("System.IO.InvalidDataException", evidence)
            self.assertIn("missing row 109", evidence)
            self.assertIn("at Rows.Tests.RowTests.Bad_input()", evidence)
        self.assertIn("pass, fail, pass, fail", output)
        self.assertIn("pass, pass, pass, pass", output)
        evidence = next(line for line in output.splitlines() if " only-first: " in line)
        self.assertIn("First_is_first [pass, fail, pass, fail]", evidence)
        self.assertIn("Last_is_last [pass, pass, pass, pass] did not fail", evidence)
        self.assertEqual(self.tree.state(), self.before)

    def test_a_source_or_an_output_that_cannot_show_a_fault_is_refused(self):
        with patch.multiple(native_break_csharp, ROOT=self.tree.root), \
                patch("native_break_faults.ROOT", self.tree.root):
            graph = native_break_csharp.Graph("Rows.Tests", self.tree.scratch)
            graph.require_whole(self.known(FIRST))
            embedded = row_fault("embedded", "Value => 3", "Value => 4", "Resources_are_usable")
            with self.subTest(resource="source"):
                with self.assertRaises(ValueError) as refusal:
                    graph.require_whole(self.known({**embedded, "file": "Rows/Embedded.cs"}))
                self.assertIn("Rows/Embedded.cs", str(refusal.exception))
            resource = self.tree.root / "Rows/Data/Limit.txt"
            times = resource.parent.stat()
            held = self.tree.scratch / "held"
            with self.subTest(resource="missing"):
                resource.rename(held)
                try:
                    with self.assertRaises(ValueError) as refusal:
                        graph.stamp()
                    self.assertIn("Rows/Data/Limit.txt", str(refusal.exception))
                finally:
                    held.rename(resource)
                    os.utime(resource.parent, ns=(times.st_atime_ns, times.st_mtime_ns))
            self.check_stamp(graph)
            for reason, file in (("also in a tool of the build", "Rows/Names.cs"), ("in no project", "Lost/Lost.cs")):
                with self.subTest(reason), self.assertRaises(ValueError):
                    graph.require_whole(self.known({**FIRST, "file": file}))
            source = self.tree.root / "Shelf/Board.cs"
            times = source.stat()
            self.addCleanup(os.utime, source, ns=(times.st_atime_ns, times.st_mtime_ns))
            os.utime(source)
            with self.assertRaises(ValueError):
                native_break_csharp.Graph("Rows.Tests", self.tree.scratch)

    def check_stamp(self, graph):
        source = self.tree.root / "Rows/Row.cs"
        output = graph.folder / "Rows.dll"
        for file in (source, output):
            with self.subTest(changed=file.name), tempfile.TemporaryDirectory() as scratch:
                run = Path(scratch)
                original = file.stat()
                def replace_during_compile(_):
                    os.utime(file, ns=(original.st_atime_ns, original.st_mtime_ns + 1000000000))
                    return {}
                try:
                    with patch.object(native_break_csharp, "Graph", return_value=graph), \
                            patch.object(native_break_csharp, "Builder") as builder:
                        builder.return_value.libraries.side_effect = replace_during_compile
                        with self.assertRaises(ValueError):
                            native_break_csharp.build_faults(run, [self.known(FIRST)], 1, Record(run / "result"))
                finally:
                    os.utime(file, ns=(original.st_atime_ns, original.st_mtime_ns))

    @staticmethod
    def known(fault):
        return Fault(**{**fault, "tests": tuple(fault["tests"])}, project="Rows.Tests", own_build=False,
                     expect="failure")


class Endings(unittest.TestCase):
    def test_only_a_failed_case_with_a_matching_exit_is_a_failure(self):
        good = [("A.Named", "A.Named", "Passed", ""), ("A.Rows", "A.rows(1)", "Passed", ""),
                ("A.Rows", "A.rows(2)", "Passed", "")]
        failed = [("A.Rows", "A.rows(2)", "Failed", "error")]
        for rows, status, interrupted, expected in (
                (good, 0, False, "passed"), (failed, 1, False, "failure"), (good[:2], 1, False, "lost"),
                ([], 0, False, "lost"), ([], None, False, "hang"), (good[:1], 1, True, "crash"),
                (failed, None, False, "hang"), (failed, 1, True, "crash"), (failed, 0, False, "lost")):
            with self.subTest(rows=rows, status=status, interrupted=interrupted):
                self.assertEqual(native_break_csharp.test_ending(rows, status, interrupted)[0], expected)


if __name__ == "__main__":
    unittest.main()

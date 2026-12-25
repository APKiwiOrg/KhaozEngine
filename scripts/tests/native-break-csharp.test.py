#!/usr/bin/env python3
"""Exercise the break runner on a small C# library and its test project."""

import os
from pathlib import Path
import re
import sys
import tempfile
import unittest
from unittest.mock import patch

from native_break_fixture import ROOT, Tree

sys.path.insert(0, str(ROOT / "scripts"))
import native_break_csharp
from native_break_csharp import HOST_CRASH, TestRun
from native_break_faults import ControlFailure, Fault, Record

FRAMEWORK = "net10.0"
PACKAGES = ("Microsoft.NET.Test.Sdk", "xunit", "xunit.runner.visualstudio")
PROJECT = """<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>{framework}</TargetFramework></PropertyGroup>
  <ItemGroup>{items}</ItemGroup>
</Project>
"""
# The tests use Rows and Shelf, Shelf uses Rows and compiles one of its files too, and Tool only helps to build them.
SOURCES = {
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
namespace Rows.Tests;
public class RowTests
{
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
    [Fact] public void Failing() => Assert.Equal(4, Row.First([3, 5]));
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
            "Rows/Rows.csproj": project(),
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
        status, outcomes, output = self.tree.run(faults)
        self.assertEqual((status, outcomes), (1, {fault["name"]: known for fault, known in OUTCOMES}), output)
        self.assertEqual(self.tree.state(), self.before)

    def test_the_run_stops_when_a_named_test_does_not_pass_without_a_fault(self):
        output, = self.tree.root.glob("Rows.Tests/bin/Release/*")
        built = {"folders": {"Rows.Tests": str(output)}, "controls": {"Rows.Tests": {}}}
        for name in ("Failing", "Absent"):
            with self.subTest(name), tempfile.TemporaryDirectory(prefix="ke-break-control-") as run:
                run = Path(run).resolve()
                tests = [*FIRST["tests"], f"Rows.Tests.RowTests.{name}"]
                with self.assertRaises(ControlFailure):
                    native_break_csharp.run_project(run, "Rows.Tests", [self.known({**FIRST, "tests": tests})], built,
                                                    1, Record(run / "results"))

    def test_a_source_or_an_output_that_cannot_show_a_fault_is_refused(self):
        with patch.multiple(native_break_csharp, ROOT=self.tree.root), \
                patch("native_break_faults.ROOT", self.tree.root):
            graph = native_break_csharp.Graph("Rows.Tests", self.tree.scratch)
            graph.require_whole(self.known(FIRST))
            for reason, file in (("also in a tool of the build", "Rows/Names.cs"), ("in no project", "Lost/Lost.cs")):
                with self.subTest(reason), self.assertRaises(ValueError):
                    graph.require_whole(self.known({**FIRST, "file": file}))
            source = self.tree.root / "Shelf/Board.cs"
            times = source.stat()
            self.addCleanup(os.utime, source, ns=(times.st_atime_ns, times.st_mtime_ns))
            os.utime(source)
            with self.assertRaises(ValueError):
                native_break_csharp.Graph("Rows.Tests", self.tree.scratch)

    @staticmethod
    def known(fault):
        return Fault(**{**fault, "tests": tuple(fault["tests"])}, project="Rows.Tests", own_build=False,
                     expect="failure")


class Endings(unittest.TestCase):
    def test_only_a_failed_test_of_the_list_is_a_failure(self):
        expected = {"A.Named": 1, "~rows(": 2}
        good = [("A.Named", "A.Named", "Passed"), ("A.Rows", "A.rows(1)", "Passed"), ("A.Rows", "A.rows(2)", "Passed")]
        cases = {
            "passed": (good, 0, ""),
            "failure": ([("A.Rows", "A.rows(2)", "Failed")], 1, ""),
            "hang": ([], None, ""),
            "crash": (good[:1], 1, f"Reason: {HOST_CRASH} : process"),
            "lost": (good[:2], 1, ""),
        }
        for ending, (rows, status, output) in cases.items():
            with self.subTest(ending):
                self.assertEqual(TestRun(rows, status, 60, 1, output).ending(expected)[0], ending)
        with self.subTest("another test failed"):
            self.assertEqual(TestRun([("B.Other", "B.Other", "Failed")], 1, 60, 1, "").ending(expected)[0], "lost")


if __name__ == "__main__":
    unittest.main()

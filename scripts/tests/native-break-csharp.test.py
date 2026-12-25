#!/usr/bin/env python3
"""Exercise the break runner on a small C# library and its test project."""

import os
import re
import tempfile
import unittest

from native_break_fixture import ROOT, Tree

FRAMEWORK = "net10.0"
PACKAGES = ("Microsoft.NET.Test.Sdk", "xunit", "xunit.runner.visualstudio")
PROJECT = """<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>{framework}</TargetFramework></PropertyGroup>
  <ItemGroup>{items}</ItemGroup>
</Project>
"""
ROWS = """namespace Rows;
public static class Row
{
    // The first of the rows.
    public static int First(int[] rows) => rows[0];
    public static int Last(int[] rows) => rows.Length > 0 ? rows[^1] : 0;
    public static int Limit => 4;
    public static int Width(int columns) => columns * 2;
}
"""
TESTS = """using Xunit;
namespace Rows.Tests;
public class RowTests
{
    [Fact] public void First_is_first() => Assert.Equal(3, Row.First([3, 5]));
    [Fact] public void Last_is_last() => Assert.Equal(5, Row.Last([3, 5]));
    [Fact] public void Limit_is_four() => Assert.Equal(4, Row.Limit);
    [Theory, InlineData(1, 2), InlineData(3, 6)]
    public void Width_is_double(int columns, int width) => Assert.Equal(width, Row.Width(columns));
    [Fact] public void Failing() => Assert.Equal(4, Row.First([3, 5]));
}
"""


def package_references():
    known = dict(re.findall(r'<PackageVersion Include="([^"]+)" Version="([^"]+)"',
                            (ROOT / "Directory.Packages.props").read_text(encoding="utf-8")))
    return "".join(f'<PackageReference Include="{name}" Version="{known[name]}" />' for name in PACKAGES)


def fault(name, old, new, *tests):
    named = [test if test.startswith("~") else f"Rows.Tests.RowTests.{test}" for test in tests]
    return {"name": name, "file": "Rows/Row.cs", "old": old, "new": new, "tests": named}


FIRST = fault("first-is-second", "rows[0]", "rows[1]", "First_is_first")
OUTCOMES = [
    (FIRST, "caught"),
    # Only the second row of the theory can see this one.
    (fault("width-stops-at-four", "columns * 2", "System.Math.Min(columns * 2, 4)", "~Width_is_double(columns: 3"),
     "caught"),
    (fault("last-takes-more", "rows.Length > 0", "rows.Length > 1", "Last_is_last"), "survived"),
    (fault("another-comment", "The first of the rows.", "The row that comes first.", "First_is_first"), "same library"),
    (fault("limit-is-text", "Limit => 4", 'Limit => "text"', "Limit_is_four"), "not built"),
    (fault("first-ends-the-host", "=> rows[0];", "{ System.Environment.Exit(0); return 0; }", "First_is_first"),
     "host stopped"),
]


class CSharpRuns(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        scratch = tempfile.TemporaryDirectory(prefix="ke-break-csharp-")
        cls.addClassCleanup(scratch.cleanup)
        runsettings = "test-shared/ManagedImageCodec.runsettings"
        reference = '<ProjectReference Include="../Rows/Rows.csproj" />'
        cls.tree = Tree(scratch.name, {
            "Rows/Rows.csproj": PROJECT.format(framework=FRAMEWORK, items=""),
            "Rows/Row.cs": ROWS,
            "Rows.Tests/Rows.Tests.csproj": PROJECT.format(framework=FRAMEWORK, items=package_references() + reference),
            "Rows.Tests/RowTests.cs": TESTS,
            runsettings: (ROOT / runsettings).read_text(encoding="utf-8"),
            "nuget.config": '<configuration><packageSources><clear /><add key="nuget.org" '
                            'value="https://api.nuget.org/v3/index.json" /></packageSources></configuration>',
        })
        cls.tree.tool("dotnet", "build", "Rows.Tests", "-c", "Release", "-nodeReuse:false",
                      "-p:UseSharedCompilation=false")
        cls.before = cls.tree.state()

    def run_faults(self, faults):
        self.addCleanup(self.tree.remove_work)
        return self.tree.run(self.tree.write_list("list", faults, project="Rows.Tests"))

    def test_every_fault_gets_its_outcome_and_the_tree_stays_as_it_was(self):
        status, outcomes, output = self.run_faults([fault for fault, _ in OUTCOMES])
        self.assertEqual((status, outcomes), (1, {fault["name"]: known for fault, known in OUTCOMES}), output)
        self.assertEqual(self.tree.state(), self.before)

    def test_the_run_stops_when_a_named_test_does_not_pass_without_a_fault(self):
        for name in ("Failing", "Absent"):
            with self.subTest(name):
                faults = [{**FIRST, "tests": [*FIRST["tests"], f"Rows.Tests.RowTests.{name}"]}]
                status, outcomes, output = self.run_faults(faults)
                self.assertEqual((status, outcomes), (1, {FIRST["name"]: "no result"}), output)

    def test_a_test_output_that_is_older_than_a_source_is_refused(self):
        source = self.tree.root / "Rows/Row.cs"
        times = source.stat()
        self.addCleanup(os.utime, source, ns=(times.st_atime_ns, times.st_mtime_ns))
        os.utime(source)
        self.assertEqual(self.run_faults([FIRST])[0], 2)


if __name__ == "__main__":
    unittest.main()

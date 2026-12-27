"""A small C# library and its test project, on which the break runner is exercised."""

from concurrent.futures import ThreadPoolExecutor
import re
import shutil
import tempfile
import unittest

from native_break_fixture import ROOT, Tree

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

class SampleCase(unittest.TestCase):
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

    def check_outcomes(self, *lists):
        """Run each list of faults in a runner of its own, side by side, and return what they printed.

        A runner proves one fault after another, which takes over three minutes for all of them.
        """
        def run(number, expected):
            work = self.tree.scratch / f"work-{number}"
            self.addCleanup(shutil.rmtree, work, ignore_errors=True)
            faults = self.tree.write_list(f"list-{number}", [fault for fault, _ in expected], project="Rows.Tests")
            return self.tree.run(faults, "--jobs", 2, work=work, RESOURCE=str(self.tree.scratch / f"resource-{number}"))

        with ThreadPoolExecutor(len(lists)) as pool:
            results = list(pool.map(run, range(len(lists)), lists))
        for expected, (status, outcomes, output) in zip(lists, results):
            self.assertEqual(status, int(any(known != "caught" for _, known in expected)), output)
            self.assertEqual(set(outcomes), {fault["name"] for fault, _ in expected}, output)
            for item, known in expected:
                with self.subTest(fault=item["name"]):
                    self.assertEqual(outcomes[item["name"]], known, output)
        output = "\n".join(printed for _, _, printed in results)
        self.assertIn("pass, fail, pass, fail", output)
        self.assertIn("pass, pass, pass, pass", output)
        self.assertEqual(self.tree.state(), self.before)
        return output

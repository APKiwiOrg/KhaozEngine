using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace KhaozEngine.Tests;

public partial class ArchitectureTests
{
    const string Harness = "KhaozEngine.MapDoc.OracleHarness.Tests";

    [Fact]
    public void OracleHarness_IsOutsideTheSolutionAndBothCiTestSelections()
    {
        string root = RepoRoot();
        var slnxPaths = Regex.Matches(File.ReadAllText(Path.Combine(root, "KhaozEngine.slnx")), "Path=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.DoesNotContain(slnxPaths, p => p.Contains(Harness, StringComparison.Ordinal));                     // full path builds and tests the slnx
        Assert.Equal(new[] { "KhaozEngine.slnx" }, Directory.EnumerateFiles(root, "*.sln*").Select(Path.GetFileName)); // bare dotnet resolves to it
        Assert.Empty(Directory.EnumerateFiles(root, "*.csproj"));
        string selective = File.ReadAllText(Path.Combine(root, "scripts", "ci-selective-test.sh"));
        Assert.Contains("SLNX=\"KhaozEngine.slnx\"", selective);                                                   // selective intersects with slnx test paths
        Assert.Contains("grep -oE 'Path=\"[^\"]+\"' \"$SLNX\"", selective);
        Assert.DoesNotContain(Harness, selective);
        Assert.DoesNotContain(Harness, File.ReadAllText(Path.Combine(root, ".github", "workflows", "ci.yml")));
        Assert.True(File.Exists(Path.Combine(root, Harness, Harness + ".csproj")));
    }

    [Fact]
    public void OracleHarness_IsUnreferencedAndNotPackable()
    {
        IReadOnlyDictionary<string, Project> graph = LoadGraph();
        Assert.DoesNotContain(graph.Values, p => p.ProjectRefs.Contains(Harness));
        Assert.False(graph[Harness].IsPackableLibrary);
        // The legacy and native render edges belong only to this device-free comparison harness.
        List<string> harnessDirectEngineReferences = graph[Harness].ProjectRefs.OrderBy(name => name, StringComparer.Ordinal).ToList();
        Assert.Equal(9, harnessDirectEngineReferences.Count);
        Assert.Equal(new[]
        {
            "KhaozEngine.MapDoc", "KhaozEngine.MapDoc.Physics", "KhaozEngine.MapDoc.Render3D", "KhaozEngine.Physics.Bepu",
            "KhaozEngine.Physics.Jolt",
            "KhaozEngine.TileWorld", "KhaozEngine.TileWorld.Netcode", "KhaozEngine.TileWorld.Physics",
            "KhaozEngine.TileWorld.Render3D",
        }, harnessDirectEngineReferences);
        Assert.Contains(XDocument.Load(Path.Combine(RepoRoot(), Harness, Harness + ".csproj")).Root!.Descendants("IsPackable"),
            e => string.Equals((string?)e, "false", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void TileWorld_ReachesMapDocProjectsOnlyThroughTheTwoOracleTestProjects()
    {
        IReadOnlyDictionary<string, Project> graph = LoadGraph();
        string[] allowed = { "KhaozEngine.MapDoc.Compatibility.Tests", Harness };
        var dependants = graph.Values.Where(p =>
                (p.Name.StartsWith("KhaozEngine.MapDoc", StringComparison.Ordinal) || p.Name.StartsWith("KhaozEngine.MapEdit", StringComparison.Ordinal))
                && TransitiveClosure(p.Name, graph).Contains("KhaozEngine.TileWorld"))
            .Select(p => p.Name).Order(StringComparer.Ordinal);
        Assert.Equal(allowed.Order(StringComparer.Ordinal), dependants);
    }
}

using System;
using System.Linq;
using Xunit;

namespace KhaozEngine.Tests;

public partial class ArchitectureTests
{
    [Fact]
    public void MapDocPhysics_ReferencesOnlyMapDocLocomotionMovementAndPhysics()
    {
        // The seams only: no renderer, no physics backend, no TileWorld and no third-party package.
        Project mapPhysics = LoadGraph()["KhaozEngine.MapDoc.Physics"];
        Assert.True(mapPhysics.IsPackableLibrary);
        Assert.Equal(new[] { "Locomotion", "MapDoc", "Movement", "Physics" },
            mapPhysics.ProjectRefs.Select(Short).OrderBy(name => name, StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain(mapPhysics.PackageRefs, package => !IgnoredInfraPackages.Contains(package));
    }

    [Fact]
    public void MapDocPhysics_ClosureStaysFreeOfTheMapEditor()
    {
        // The editor defines the placement bounds seam and ke-mapedit implements it, so the package never needs the editor.
        Assert.DoesNotContain("KhaozEngine.MapEditor", TransitiveClosure("KhaozEngine.MapDoc.Physics", LoadGraph()));
    }

    [Fact]
    public void MapDocPhysics_IsAnExplicitReferenceOutsideEveryUmbrella()
    {
        var graph = LoadGraph();
        Assert.Contains("MapDoc.Physics", OptInBackends);
        foreach (string umbrella in Umbrellas)
            Assert.DoesNotContain("KhaozEngine.MapDoc.Physics", TransitiveClosure(umbrella, graph));
    }

    [Fact]
    public void MapDocPhysicsTests_ReferenceThePhysicsAndPresentationParitySeams()
    {
        Project tests = LoadGraph()["KhaozEngine.MapDoc.Physics.Tests"];
        Assert.False(tests.IsPackableLibrary);
        Assert.Equal(new[] { "MapDoc.Physics", "MapDoc.Render3D", "Physics.Bepu", "Physics.Jolt", "Sharding" },
            tests.ProjectRefs.Select(Short).OrderBy(name => name, StringComparer.Ordinal).ToArray());
    }
}
